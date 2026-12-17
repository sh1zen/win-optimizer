using WinOptimizer.Core.Features.Common.Constants;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WinOptimizer.Core.Features.Common.Interfaces;

namespace WinOptimizer.Infrastructure.Features.Common.Services;

/// <summary>
/// Default implementation that delegates to System.IO static methods.
/// </summary>
public class FileSystemService : IFileSystemService
{
    // File operations
    public bool FileExists(string path) => File.Exists(path);
    public Stream OpenRead(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
    public Stream OpenReadShared(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    public async Task<Stream> OpenExclusiveFileAsync(string path)
    {
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && waiting.Elapsed < TimeSpan.FromSeconds(15))
            { await Task.Delay(40).ConfigureAwait(false); }
        }
    }
    public string ReadAllText(string path) => File.ReadAllText(path);
    public Task<string> ReadAllTextAsync(string path, CancellationToken ct = default) => File.ReadAllTextAsync(path, ct);
    public void WriteAllText(string path, string contents) => File.WriteAllText(path, contents);
    public void AppendAllText(string path, string contents, System.Text.Encoding encoding) =>
        File.AppendAllText(path, contents, encoding);
    public Task WriteAllTextAsync(string path, string contents, CancellationToken ct = default) => File.WriteAllTextAsync(path, contents, ct);
    public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default) => File.ReadAllBytesAsync(path, ct);
    public Task WriteAllBytesAsync(string path, byte[] bytes, CancellationToken ct = default) => File.WriteAllBytesAsync(path, bytes, ct);
    public void DeleteFile(string path) => File.Delete(path);
    public void CopyFile(string source, string destination, bool overwrite = false) => File.Copy(source, destination, overwrite);
    public void MoveFile(string source, string destination) => File.Move(source, destination);
    public void ReplaceFile(string source, string destination) => File.Replace(source, destination, null);
    public string ReadAllText(string path, System.Text.Encoding encoding) => File.ReadAllText(path, encoding);
    public long GetFileSize(string path) => new FileInfo(path).Length;
    public void SetFileAttributes(string path, FileAttributes attributes) => new FileInfo(path).Attributes = attributes;
    public DateTime GetLastWriteTime(string path) => File.GetLastWriteTime(path);

    // Directory operations
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public bool HasEntries(string path) => Directory.EnumerateFileSystemEntries(path).Any();

    public void MoveDirectory(string source, string destination) => Directory.Move(source, destination);

    public IEnumerable<string> EnumerateFiles(string path, string pattern, string? excludedDirectory, CancellationToken token)
    {
        var excluded = string.IsNullOrEmpty(excludedDirectory) ? null :
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(excludedDirectory));
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(path));
        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            if (excluded is not null)
            {
                var relative = Path.GetRelativePath(excluded, folder);
                if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(@"..\", StringComparison.Ordinal))
                    continue;
            }
            foreach (var file in Directory.EnumerateFiles(folder, pattern))
            {
                token.ThrowIfCancellationRequested();
                yield return file;
            }
            foreach (var child in Directory.EnumerateDirectories(folder))
            {
                token.ThrowIfCancellationRequested();
                if (!File.GetAttributes(child).HasFlag(FileAttributes.ReparsePoint)) pending.Push(child);
            }
        }
    }

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
    public void DeleteDirectory(string path, bool recursive = false) => Directory.Delete(path, recursive);
    public string[] GetFiles(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly)
        => Directory.GetFiles(path, searchPattern, searchOption);
    public string[] GetDirectories(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly)
        => Directory.GetDirectories(path, searchPattern, searchOption);

    /// <summary>Sums lengths from the directory enumeration metadata.</summary>
    public long GetDirectoryFileSize(string path) =>
        new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);

    /// <summary>Uses directory-entry metadata to classify each entry without enumerating the directory twice.</summary>
    public (IReadOnlyList<string> Directories, IReadOnlyList<string> Files) ReadDirectoryContents(string path)
    {
        var directories = new List<string>();
        var files = new List<string>();
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            var destination = entry is DirectoryInfo ? directories : files;
            destination.Add(Path.Join(path, entry.Name));
        }
        return (directories, files);
    }

    // Path operations
    /// <summary>Returns the application workspace prepared during storage initialization.</summary>
    public string GetTempPath() => AppDataPaths.Temp;
    public string CombinePath(params string[] paths) => Path.Combine(paths);
    public string GetFileName(string path) => Path.GetFileName(path);
    public string? GetDirectoryName(string path) => Path.GetDirectoryName(path);
    public string GetExtension(string path) => Path.GetExtension(path);
    public string GetFileNameWithoutExtension(string path) => Path.GetFileNameWithoutExtension(path);
    public string GetPathRoot(string path) => Path.GetPathRoot(path)!;
}
