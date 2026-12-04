using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using WinOptimizer.Core.Features.Disks;

namespace WinOptimizer.Infrastructure.Features.Disks;

/// <summary>Publishes complete files to a new directory under the selected destination.</summary>
internal sealed class RecoveryDestination : IDisposable
{
    private const int AlreadyExists = 183;
    private readonly List<SafeFileHandle> _pinned = [];
    private readonly Dictionary<string, string> _directories = new(StringComparer.Ordinal);
    private string? _unknownDirectory;
    private bool _published;

    public string? Folder { get; private set; }

    public RecoveryDestination(string destination)
    {
        var root = Path.GetPathRoot(destination)!;
        try
        {
            Pin(root);
            var current = root;
            foreach (var component in destination[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Join(current, component);
                Pin(current);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
        Destination = destination;
    }

    private string Destination { get; }

    public void Write(DiskRecoveryItem item, Action<FileStream> write)
    {
        if (Folder is null)
        {
            var name = $"Recovered-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
            Folder = CreatePinnedDirectory(Destination, name);
            _directories[""] = Folder;
        }
        DiskPaths.ValidateName(item.Name);
        var temporary = Path.Join(Folder, "." + Guid.NewGuid().ToString("N") + ".tmp");
        var ownsTemporary = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                write(stream);
                if (stream.Length != item.Size) throw new IOException("The recovered file's size does not match the scan.");
                if (item.Modified is { } modified)
                {
                    stream.Flush();
                    File.SetLastWriteTime(stream.SafeFileHandle, modified);
                }
            }
            var parent = item.Folder is null
                ? _unknownDirectory ??= CreatePinnedDirectory(Folder, "_Unknown location")
                : GetDirectory(item.Folder);
            var extension = Path.GetExtension(item.Name);
            var stem = Path.GetFileNameWithoutExtension(item.Name);
            for (var attempt = 0; ; attempt++)
            {
                var name = attempt == 0 ? item.Name : Suffixed(stem, extension, attempt);
                var output = Path.Join(parent, name);
                try
                {
                    File.Move(temporary, output);
                    ownsTemporary = false;
                    _published = true;
                    return;
                }
                catch (IOException) when (File.Exists(output) || Directory.Exists(output)) { }
            }
        }
        finally
        {
            if (ownsTemporary) File.Delete(temporary);
        }
    }

    private string GetDirectory(string relative)
    {
        if (_directories.TryGetValue(relative, out var existing)) return existing;
        var path = Folder!;
        var prefix = "";
        foreach (var part in relative.Split('\\'))
        {
            DiskPaths.ValidateName(part);
            prefix = Path.Join(prefix, part);
            if (!_directories.TryGetValue(prefix, out var directory))
            {
                directory = CreatePinnedDirectory(path, part);
                _directories.Add(prefix, directory);
            }
            path = directory;
        }
        return path;
    }

    private string CreatePinnedDirectory(string parent, string name)
    {
        for (var attempt = 0; ; attempt++)
        {
            var path = Path.Join(parent, attempt == 0 ? name : Suffixed(name, "", attempt));
            if (CreateDirectory(path, IntPtr.Zero))
            {
                Pin(path);
                return path;
            }
            var error = Marshal.GetLastWin32Error();
            if (error != AlreadyExists && error != 80)
                throw new Win32Exception(error, $"Could not create the recovery directory {path}.");
        }
    }

    private static string Suffixed(string stem, string extension, int index)
    {
        var suffix = $" ({index + 1})";
        if (extension.Length > 255 - suffix.Length) extension = extension[..(255 - suffix.Length)];
        var length = Math.Min(stem.Length, 255 - extension.Length - suffix.Length);
        if (length > 0 && char.IsHighSurrogate(stem[length - 1])) length--;
        return stem[..length] + suffix + extension;
    }

    private void Pin(string directory)
    {
        const uint readAttributes = 0x80;
        const uint shareReadWrite = 3; // Exclude delete sharing to prevent ancestor renames during publication.
        const uint directoryNoFollow = 0x02200000;
        var handle = CreateFile(directory, readAttributes, shareReadWrite, IntPtr.Zero, 3, directoryNoFollow, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, 9, out var info, 8))
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, $"Could not open the recovery destination {directory}.");
        }
        if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
        {
            handle.Dispose();
            throw new IOException($"Select an existing folder without links or junctions: {directory}");
        }
        _pinned.Add(handle);
    }

    public void Dispose()
    {
        for (var index = _pinned.Count - 1; index >= 0; index--) _pinned[index].Dispose();
        _pinned.Clear();
        if (!_published && Folder is not null)
        {
            // An empty output directory can remain when the first copy fails.
            if (Directory.Exists(Folder) && !Directory.EnumerateFileSystemEntries(Folder).Any())
                Directory.Delete(Folder);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag
    {
        public FileAttributes Attributes;
        public uint ReparseTag;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateDirectory(string path, IntPtr security);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass, out AttributeTag info, uint size);
}
