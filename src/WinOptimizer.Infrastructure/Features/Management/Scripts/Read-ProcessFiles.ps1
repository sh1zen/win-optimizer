param([Parameter(Mandatory=$true)][string]$RequestBase64)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = New-Object Text.UTF8Encoding($false)
try {
    $request = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($RequestBase64)) | ConvertFrom-Json
    # Resolve System.dll and System.Core.dll from Windows PowerShell, even beside the app's .NET runtime.
    $references = @(
        [System.Diagnostics.Process].Assembly.Location
        [System.Collections.Generic.HashSet[int]].Assembly.Location
    )
    Add-Type -ReferencedAssemblies $references -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

public static class ProcessFileReferences
{
    private const uint ProcessQueryInformation = 0x0400;
    private const uint ProcessDuplicateHandle = 0x0040;
    private const uint CaptureHandles = 0x04;
    private const uint CaptureHandleNames = 0x08;
    private const uint WalkHandles = 2;
    private const uint NoMoreItems = 259;
    private const uint DuplicateSameAccess = 2;
    private const uint FileTypeDisk = 1;
    private const uint FileNameOpened = 8;
    private const uint VolumeNameNt = 2;
    private const int PathNotFound = 3;
    private const int FileProcessIdsUsingFileInformation = 47;
    private const uint FileReadAttributes = 0x80;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public IntPtr Status, Information;
    }

    // Windows PowerShell compiles against .NET Framework. Own the process handle
    // using the public safe-handle base type available to Add-Type.
    private sealed class SnapshotProcessHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SnapshotProcessHandle() : base(true) { }

        protected override bool ReleaseHandle() { return CloseHandle(handle); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HandleEntry
    {
        public IntPtr Handle;
        public uint Flags, ObjectType;
        public System.Runtime.InteropServices.ComTypes.FILETIME CaptureTime;
        public uint Attributes, GrantedAccess, HandleCount, PointerCount, PagedPoolCharge, NonPagedPoolCharge;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public ushort TypeNameLength;
        public IntPtr TypeName;
        public ushort ObjectNameLength;
        public IntPtr ObjectName;
        public TypeSpecificInformation TypeSpecific;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct TypeSpecificInformation
    {
        // Thread determines the union size. Section contains a LARGE_INTEGER that also aligns it on x86.
        [FieldOffset(0)] public ThreadInformation Thread;
        [FieldOffset(0)] public long SectionAlignment;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadInformation
    {
        public uint ExitStatus;
        public IntPtr TebBaseAddress;
        public uint ProcessId, ThreadId;
        public IntPtr AffinityMask;
        public int Priority, BasePriority;
        public IntPtr Win32StartAddress;
    }

    public sealed class FileReference
    {
        public string Handle { get; set; }
        public string ObjectType { get; set; }
        public string Path { get; set; }
    }

    public sealed class Result
    {
        public List<FileReference> Files { get; private set; }
        public string Diagnostic { get; set; }
        public int HandlesChecked { get; set; }
        public int UnavailablePaths { get; set; }

        public Result()
        {
            Files = new List<FileReference>();
            Diagnostic = "";
        }
    }

    public sealed class UsageProcess
    {
        public int Pid { get; set; }
        public long StartedAtUtcTicks { get; set; }
        public string Name { get; set; }
        public List<FileReference> Files { get; set; }
    }

    public sealed class UsageResult
    {
        public List<UsageProcess> Processes { get; private set; }
        public long HandlesChecked { get; set; }
        public int UnavailableProcesses { get; set; }
        public int UnavailablePaths { get; set; }

        public UsageResult() { Processes = new List<UsageProcess>(); }
    }

    // A directory query cannot identify owners of its descendants. For a single
    // file, use Windows' owner list only to narrow the snapshots we must verify.
    private static HashSet<int> FindOwners(string path)
    {
        using (var file = CreateFile(@"\\?\" + path, FileReadAttributes, 7, IntPtr.Zero,
            OpenExisting, OpenReparsePoint, IntPtr.Zero))
        {
            if (file.IsInvalid) return null;
            // FILE_PROCESS_IDS_USING_FILE_INFORMATION starts with a ULONG count
            // followed by a pointer-aligned array of ULONG_PTR process IDs.
            for (int size = 4096; size <= 1024 * 1024; size *= 2)
            {
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    IoStatusBlock io;
                    uint status = NtQueryInformationFile(file, out io, buffer, size, FileProcessIdsUsingFileInformation);
                    if (status == 0x80000005 || status == 0xC0000004 || status == 0xC0000023) continue;
                    if (status != 0) return null;
                    long bytes = io.Information.ToInt64();
                    if (bytes < sizeof(int) || bytes > size) return null;
                    int count = Marshal.ReadInt32(buffer);
                    if (count < 0 || count > bytes / IntPtr.Size - 1) return null;
                    var owners = new HashSet<int>();
                    for (int i = 1; i <= count; i++)
                        owners.Add(Marshal.ReadIntPtr(buffer, i * IntPtr.Size).ToInt32());
                    // The query handle belongs to this isolated worker.
                    using (var worker = Process.GetCurrentProcess()) owners.Remove(worker.Id);
                    return owners;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            return null;
        }
    }

    public static UsageResult Find(string path, bool folder)
    {
        var target = path.TrimEnd('\\');
        var prefix = folder ? target + "\\" : null;
        var result = new UsageResult();
        var owners = folder ? null : FindOwners(path);
        if (owners != null && owners.Count == 0) return result;
        foreach (var candidate in Process.GetProcesses())
        {
            using (candidate)
            {
                if (candidate.Id == 0 || (owners != null && !owners.Contains(candidate.Id))) continue;
                try
                {
                    using (var process = OpenProcess(ProcessQueryInformation | ProcessDuplicateHandle, false, candidate.Id))
                    {
                        if (process.IsInvalid)
                            Check((uint)Marshal.GetLastWin32Error(), "Open the process for file inspection");
                        var started = ReadLifetime(process);
                        var reading = Capture(process, started, target, prefix);
                        result.HandlesChecked += reading.HandlesChecked;
                        result.UnavailablePaths += reading.UnavailablePaths;
                        if (reading.Files.Count != 0)
                            result.Processes.Add(new UsageProcess
                            {
                                Pid = candidate.Id,
                                StartedAtUtcTicks = started,
                                Name = candidate.ProcessName,
                                Files = reading.Files
                            });
                    }
                }
                catch (Win32Exception) { result.UnavailableProcesses++; }
                catch (InvalidOperationException) { result.UnavailableProcesses++; }
            }
        }
        return result;
    }

    public static Result Read(int pid, long startedAtUtcTicks)
    {
        if (pid <= 0 || startedAtUtcTicks <= 0)
            throw new ArgumentException("Select an accessible process.");

        using (var process = OpenProcess(ProcessQueryInformation | ProcessDuplicateHandle, false, pid))
        {
            if (process.IsInvalid)
                Check((uint)Marshal.GetLastWin32Error(), "Open the selected process for file inspection");
            return Capture(process, startedAtUtcTicks, null, null);
        }
    }

    private static Result Capture(SnapshotProcessHandle process, long startedAtUtcTicks, string target, string prefix)
    {
        AssertCurrent(process, startedAtUtcTicks);
        IntPtr snapshot;
        Check(PssCaptureSnapshot(process, CaptureHandles | CaptureHandleNames, 0, out snapshot), "Capture process file references");
        try
        {
            var result = ReadSnapshot(process, snapshot, target, prefix);
            AssertCurrent(process, startedAtUtcTicks);
            return result;
        }
        finally
        {
            PssFreeSnapshot(GetCurrentProcess(), snapshot);
        }
    }

    private static Result ReadSnapshot(SnapshotProcessHandle process, IntPtr snapshot, string target, string prefix)
    {
        IntPtr marker;
        Check(PssWalkMarkerCreate(IntPtr.Zero, out marker), "Create the file snapshot reader");
        try
        {
            var result = new Result();
            var size = (uint)Marshal.SizeOf(typeof(HandleEntry));
            var pathBuffer = new StringBuilder(512);
            while (true)
            {
                HandleEntry entry;
                uint status = PssWalkSnapshot(snapshot, WalkHandles, marker, out entry, size);
                if (status == NoMoreItems)
                    break;
                Check(status, "Read the process file snapshot");
                result.HandlesChecked++;
                if (entry.TypeName == IntPtr.Zero || (entry.TypeNameLength != 8 &&
                    (entry.TypeNameLength != 10 || Marshal.ReadInt16(entry.TypeName, 8) != 0)) ||
                    Marshal.PtrToStringUni(entry.TypeName, 4) != "File")
                    continue;

                SafeFileHandle reference;
                bool duplicated = DuplicateHandle(process, entry.Handle, GetCurrentProcess(), out reference,
                    0, false, DuplicateSameAccess);
                using (reference)
                {
                    if (!duplicated)
                    {
                        result.UnavailablePaths++;
                        continue;
                    }
                    if (GetFileType(reference) != FileTypeDisk)
                        continue;
                    string path = ReadPath(reference, pathBuffer);
                    if (path == null)
                    {
                        result.UnavailablePaths++;
                        continue;
                    }
                    if (target != null)
                    {
                        // Win32 returns an extended DOS path for local volumes.
                        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
                        var comparedPath = path.TrimEnd('\\');
                        if (!String.Equals(comparedPath, target, StringComparison.OrdinalIgnoreCase) &&
                            (prefix == null || !comparedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                            continue;
                    }
                    result.Files.Add(new FileReference
                    {
                        Handle = entry.Handle.ToInt64().ToString("X", CultureInfo.InvariantCulture),
                        ObjectType = "File",
                        Path = path
                    });
                }
            }
            if (result.UnavailablePaths > 0)
                result.Diagnostic = "Windows could not read the path for " + result.UnavailablePaths + " file references.";
            return result;
        }
        finally
        {
            PssWalkMarkerFree(marker);
        }
    }

    private static string ReadPath(SafeFileHandle reference, StringBuilder buffer)
    {
        uint flags = FileNameOpened;
        uint length = GetFinalPathNameByHandle(reference, buffer, (uint)buffer.Capacity, flags);
        if (length == 0 && Marshal.GetLastWin32Error() == PathNotFound)
        {
            flags |= VolumeNameNt;
            length = GetFinalPathNameByHandle(reference, buffer, (uint)buffer.Capacity, flags);
        }
        while (length >= buffer.Capacity && length <= 32768)
        {
            buffer.EnsureCapacity((int)length + 1);
            length = GetFinalPathNameByHandle(reference, buffer, (uint)buffer.Capacity, flags);
        }
        return length > 0 && length < buffer.Capacity ? buffer.ToString() : null;
    }

    private static void AssertCurrent(SnapshotProcessHandle process, long startedAtUtcTicks)
    {
        if (ReadLifetime(process) != startedAtUtcTicks)
            throw new InvalidOperationException("The selected process has exited or changed identity. Refresh the process list.");
    }

    private static long ReadLifetime(SnapshotProcessHandle process)
    {
        long created, exited, kernel, user;
        if (!GetProcessTimes(process, out created, out exited, out kernel, out user))
            Check((uint)Marshal.GetLastWin32Error(), "Read the selected process lifetime");
        if (exited != 0)
            throw new InvalidOperationException("The selected process has exited or changed identity. Refresh the process list.");
        return DateTime.FromFileTimeUtc(created).Ticks;
    }

    private static void Check(uint status, string operation)
    {
        if (status != 0)
            throw new Win32Exception((int)status, operation + ": " + new Win32Exception((int)status).Message);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SnapshotProcessHandle OpenProcess(uint access, bool inheritHandle, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("ntdll.dll")]
    private static extern uint NtQueryInformationFile(SafeFileHandle file, out IoStatusBlock io,
        IntPtr information, int length, int informationClass);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(SnapshotProcessHandle process, out long created, out long exited, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool DuplicateHandle(SnapshotProcessHandle sourceProcess, IntPtr sourceHandle,
        IntPtr targetProcess, out SafeFileHandle targetHandle, uint access, bool inheritHandle, uint options);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(SafeFileHandle file);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint size, uint flags);

    [DllImport("kernel32.dll")]
    private static extern uint PssCaptureSnapshot(SnapshotProcessHandle process, uint flags, uint threadContextFlags, out IntPtr snapshot);

    [DllImport("kernel32.dll")]
    private static extern uint PssFreeSnapshot(IntPtr process, IntPtr snapshot);

    [DllImport("kernel32.dll")]
    private static extern uint PssWalkMarkerCreate(IntPtr allocator, out IntPtr marker);

    [DllImport("kernel32.dll")]
    private static extern uint PssWalkMarkerFree(IntPtr marker);

    [DllImport("kernel32.dll")]
    private static extern uint PssWalkSnapshot(IntPtr snapshot, uint informationClass, IntPtr marker, out HandleEntry entry, uint size);
}
"@
    if ($null -ne $request.Path) {
        [ProcessFileReferences]::Find([string]$request.Path, [bool]$request.Folder) | ConvertTo-Json -Depth 6 -Compress
    } else {
        [ProcessFileReferences]::Read([int]$request.Pid, [long]$request.StartedAtUtcTicks) | ConvertTo-Json -Depth 4 -Compress
    }
} catch {
    [Console]::Error.WriteLine($_.Exception.GetBaseException().Message)
    exit 1
}
