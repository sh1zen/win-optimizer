using System.Security.Cryptography;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using WinOptimizer.Core.Features.Cleaner.Models;

namespace WinOptimizer.Infrastructure.Features.Cleaner;

/// <summary>Native Windows boundary, replaceable in isolated compaction tests.</summary>
public interface IRegistryHiveOperations
{
    void Save(string keyPath, string destination);
    void ScheduleReplacement(string keyPath, string candidate, string previous);
    void VerifyExports(string original, string candidate, CancellationToken ct);
    string BootId { get; }
    void ExportAndVerify(string source, string destination, CancellationToken ct);
}

/// <summary>Measures recoverable hive space and resolves reviewed targets for native compaction.</summary>
public sealed class RegistryHiveCompactor(ICleanerRegistrySessions accounts, ICleanerBackupVault vault,
    IRegistryHiveOperations native)
{
    // Never schedule separate replacements of the account and security databases.
    private static readonly (string KeyPath, string FileName, bool CanCompact)[] SystemHives =
    [
        (@"HKEY_LOCAL_MACHINE\SOFTWARE", "SOFTWARE", true),
        (@"HKEY_LOCAL_MACHINE\SYSTEM", "SYSTEM", true),
        (@"HKEY_LOCAL_MACHINE\SAM", "SAM", false),
        (@"HKEY_LOCAL_MACHINE\SECURITY", "SECURITY", false),
        (@"HKEY_USERS\.DEFAULT", "DEFAULT", true)
    ];
    private readonly string _systemDirectory = Environment.SystemDirectory;

    internal RegistryHiveCompactor(ICleanerRegistrySessions accounts, ICleanerBackupVault vault,
        IRegistryHiveOperations native, string systemDirectory)
        : this(accounts, vault, native) => _systemDirectory = systemDirectory;

    private string SystemHiveFile(string fileName) => Path.Combine(_systemDirectory, "config", fileName);

    internal static bool IsSystemHive(string keyPath) => SystemHives.Any(hive => hive.KeyPath == keyPath);

    internal static bool CanSchedule(string keyPath) =>
        SystemHives.Any(h => h.CanCompact && h.KeyPath == keyPath) || TryProfile(keyPath, out _, out _);

    private static bool TryProfile(string path, out string? sid, out bool classes)
    {
        const string prefix = @"HKEY_USERS\";
        const string suffix = "_Classes";
        sid = null;
        classes = path == @"HKEY_CURRENT_USER\Software\Classes";
        if (classes || path == "HKEY_CURRENT_USER") return true;
        if (!path.StartsWith(prefix, StringComparison.Ordinal)) return false;
        classes = path.EndsWith(suffix, StringComparison.Ordinal);
        sid = classes ? path[prefix.Length..^suffix.Length] : path[prefix.Length..];
        return CleanerOptions.IsAccountSid(sid);
    }

    public CleanerScanResult Scan(CleanerOptions options, CancellationToken ct, IProgress<CleanerProgress>? progress = null)
    {
        List<CleanerFinding> findings = [];
        List<string> notices = [];
        options.Validate();
        int total = (options.RegistryAccountSids?.Distinct(StringComparer.Ordinal).Count() ?? 1) * 2 + SystemHives.Length;
        int completed = 0;
        foreach (var (keyPath, fileName, canCompact) in SystemHives)
            Analyze(keyPath, canCompact, () => new(keyPath, SystemHiveFile(fileName)));
        foreach (var (_, account) in CleanerAccounts.OpenSelected(accounts, options.RegistryAccountSids, notices, ct))
        {
            Analyze(account.UserPrefix, true, account.GetUserHive);
            Analyze(account.UserClassesPath, true, account.GetUserClassesHive);
        }
        progress?.Report(new("Cleaner_RegistryDefrag", total, total));
        return new(findings.AsReadOnly(), notices.AsReadOnly()) { CheckedItems = findings.Count };

        void Analyze(string identity, bool canCompact, Func<CleanerRegistryHive?> resolve)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new("Cleaner_RegistryDefrag", completed, total));
            string? analysis = null;
            CleanerRegistryHive? hive = null;
            try
            {
                hive = resolve();
                if (hive is null) return;
                if (!CleanerPaths.IsLocalPath(hive.FilePath)) throw new IOException("The registry hive file is not on a local path.");
                CleanerPaths.ValidateDescendant(Path.GetPathRoot(hive.FilePath)!, hive.FilePath);
                long original = new FileInfo(hive.FilePath).Length;
                var restart = canCompact ? RegistryRestart.Read(vault, native, hive.FilePath, original) : null;
                if (restart is not null)
                {
                    notices.Add($"{identity}: {restart.Message}");
                    if (restart.Pending) throw new IOException("An earlier request is pending. Restart Windows and scan again.");
                }
                analysis = Path.Combine(vault.RootDirectory, $"analysis-{Guid.NewGuid():N}.hiv");
                CleanerPaths.ValidateDescendant(vault.RootDirectory, analysis);
                vault.EnsureDirectory(vault.RootDirectory);
                native.Save(hive.KeyPath, analysis);
                if (restart is not null)
                    notices.Add($"{identity}: {RegistryRestart.CompareAfterBoot(restart, native, analysis, ct)}");
                long savings = original - new FileInfo(analysis).Length;
                findings.Add(new(Guid.NewGuid(), CleanerArea.RegistryDefrag, "Cleaner_RegistryDefrag", identity,
                    savings > 4096 ? savings : 0, canCompact && savings > 4096,
                    new CleanerHiveTarget(identity) { SourcePath = hive.FilePath, RequiresRestart = !hive.MountedBySession }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or SecurityException)
            {
                findings.Add(new(Guid.NewGuid(), CleanerArea.RegistryDefrag, "Cleaner_RegistryDefrag", identity,
                    0, false, new CleanerHiveTarget(identity) { SourcePath = hive?.FilePath })
                    { UnavailableReason = ex.Message });
                notices.Add($"{identity}: {ex.Message}");
            }
            finally
            {
                // Only this generated analysis file is temporary; durable backups are retained.
                if (analysis is not null && File.Exists(analysis)) File.Delete(analysis);
                completed++;
                progress?.Report(new("Cleaner_RegistryDefrag", completed, total));
            }
        }
    }

    /// <summary>Revalidates the reviewed hive and distinguishes active from session-owned mounts.</summary>
    public string Compact(CleanerHiveTarget target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var machine in SystemHives)
            if (machine.CanCompact && machine.KeyPath == target.KeyPath)
                return CompactResolved(new(machine.KeyPath, SystemHiveFile(machine.FileName)), target, ct);

        if (!TryProfile(target.KeyPath, out var sid, out var classes))
            throw new IOException("Unsupported registry hive.");
        CleanerRegistryHive profile;
        using (var account = accounts.Open(sid))
        {
            if ((classes ? account.UserClassesPath : account.UserPrefix) != target.KeyPath) throw new IOException("The selected account changed. Scan again.");
            profile = classes
                ? account.GetUserClassesHive() ?? throw new IOException("The classes hive is unavailable. Scan again.")
                : account.GetUserHive();
            if (!profile.MountedBySession) return CompactResolved(profile, target, ct);
        }
        // Only a mount owned and successfully released by this session is eligible for file replacement.
        return CompactResolved(profile, target, ct);
    }

    private string CompactResolved(CleanerRegistryHive hive, CleanerHiveTarget target, CancellationToken ct)
    {
        if (!string.Equals(target.SourcePath, hive.FilePath, StringComparison.OrdinalIgnoreCase) ||
            !CleanerPaths.IsLocalPath(hive.FilePath))
            throw new IOException("The reviewed hive path changed. Scan again.");
        CleanerPaths.ValidateDescendant(Path.GetPathRoot(hive.FilePath)!, hive.FilePath);
        var original = new FileInfo(hive.FilePath).Length;
        if (target.RequiresRestart == hive.MountedBySession)
            throw new IOException("The hive's active state changed. Scan again before confirming.");
        if (RegistryRestart.Read(vault, native, hive.FilePath, original) is { Pending: true })
            throw new IOException("Registry replacement already requested. Restart Windows and scan again.");
        var directory = Path.Combine(vault.RootDirectory, $"hive-{Guid.NewGuid():N}");
        vault.EnsureDirectory(directory);
        var backup = Path.Combine(directory, Path.GetFileName(hive.FilePath) + ".hiv");
        if (hive.MountedBySession)
        {
            CompactOffline(hive.FilePath, target.KeyPath, backup, native, ct);
            return backup;
        }
        native.Save(hive.KeyPath, backup);
        string digest;
        using (var stream = File.OpenRead(backup))
        {
            ValidateExport(stream);
            if (original - stream.Length <= 4096)
                throw new IOException($"No significant savings remain. Scan again. Backup: {backup}");
            stream.Position = 0;
            digest = Convert.ToHexString(SHA256.HashData(stream));
        }
        File.WriteAllText(backup + ".sha256", $"{digest}  {Path.GetFileName(backup)}");
        File.WriteAllText(backup + ".source", target.KeyPath + Environment.NewLine + hive.FilePath);
        ct.ThrowIfCancellationRequested();
        try
        {
            RegistryRestart.Schedule(vault, native, hive, original, backup, ct);
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or SecurityException)
        { throw new IOException($"{ex.Message} Backup: {backup}", ex); }
        return backup;
    }

    private static void ValidateExport(FileStream stream)
    {
        Span<byte> header = stackalloc byte[4096];
        stream.ReadExactly(header);
        if (stream.Length < 8192 || !header[..4].SequenceEqual("regf"u8) ||
            !header[4..8].SequenceEqual(header[8..12]) || BitConverter.ToUInt32(header[40..44]) != stream.Length - 4096)
            throw new IOException($"The saved hive is incomplete. Compaction stopped. Check {stream.Name}.");
    }

    /// <summary>Hold the clean original against writers. Windows preserves the destination ACL during replacement.</summary>
    internal static void CompactOffline(string path, string identity, string backup, IRegistryHiveOperations operations, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(Path.GetPathRoot(path), Path.GetPathRoot(backup), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Offline compaction requires a backup on the same volume.");
        CleanerPaths.ValidateDescendant(Path.GetPathRoot(path)!, path);
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var original = source.Length;
        Span<byte> header = stackalloc byte[4096];
        source.ReadExactly(header);
        if (!header[..4].SequenceEqual("regf"u8) || !header[4..8].SequenceEqual(header[8..12]))
            throw new IOException("The original hive needs recovery. Compaction stopped.");
        var workspace = backup + "." + Guid.NewGuid().ToString("N");
        var copy = workspace + ".work";
        var export = workspace + ".compact";
        if (File.Exists(backup)) throw new IOException("The backup path is already occupied.");
        try
        {
            source.Position = 0;
            var digest = SHA256.HashData(source);
            source.Position = 0;
            using (var work = new FileStream(copy, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                source.CopyTo(work);
                work.Position = 0;
                if (!digest.SequenceEqual(SHA256.HashData(work)))
                    throw new IOException("Cannot verify the private working copy.");
            }
            operations.ExportAndVerify(copy, export, ct);
            byte[] expected;
            using (var candidate = File.OpenRead(export))
            {
                ValidateExport(candidate);
                if (original - candidate.Length <= 4096) throw new IOException("No significant savings remain. Scan again.");
                candidate.Position = 0;
                expected = SHA256.HashData(candidate);
            }

            File.WriteAllText(backup + ".sha256", $"{Convert.ToHexString(digest)}  {Path.GetFileName(backup)}");
            File.WriteAllText(backup + ".source", identity + Environment.NewLine + path);
            ct.ThrowIfCancellationRequested();
            using var check = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (!SHA256.HashData(check).SequenceEqual(digest)) throw new IOException("The original hive changed. Scan again.");
            ct.ThrowIfCancellationRequested();
            File.Replace(export, path, backup);
            using var saved = File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (!SHA256.HashData(saved).SequenceEqual(digest))
                throw new IOException($"The original hive changed during replacement. Check {backup} before recovery.");
            using var installed = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (installed.Length >= original || !SHA256.HashData(installed).SequenceEqual(expected))
            {
                File.Replace(backup, path, backup + ".rejected");
                throw new IOException("Verification failed. The original hive was restored.");
            }
        }
        finally
        {
            foreach (var suffix in new[] { "", ".LOG", ".LOG1", ".LOG2" })
            {
                File.Delete(copy + suffix);
                File.Delete(export + suffix);
            }
        }
    }
}

/// <summary>Exports registry data and delegates confirmed live replacements to Windows.</summary>
public sealed class WindowsRegistryHiveOperations : IRegistryHiveOperations
{
    public void Save(string keyPath, string destination)
    {
        using var backup = new RegistryPrivilegeScope("SeBackupPrivilege");
        using var key = OpenHive(keyPath);
        SaveKey(key, destination);
    }

    private static void SaveKey(RegistryKey key, string destination)
    {
        int status = RegSaveKeyEx(key.Handle, destination, IntPtr.Zero, 2);
        if (status != 0) throw new Win32Exception(status, "Unable to save registry hive: " + new Win32Exception(status).Message);
    }

    public void ExportAndVerify(string source, string destination, CancellationToken ct) =>
        OfflineHive.Verify(source, destination, ct, export: true);

    public void VerifyExports(string original, string candidate, CancellationToken ct) =>
        OfflineHive.Verify(original, candidate, ct, export: false);

    public string BootId
    {
        get
        {
            try
            {
                using var query = new System.Management.ManagementObjectSearcher("SELECT LastBootUpTime FROM Win32_OperatingSystem");
                query.Options.Timeout = TimeSpan.FromSeconds(5);
                using var results = query.Get();
                foreach (System.Management.ManagementObject row in results)
                    using (row)
                        if (row["LastBootUpTime"] is string boot && boot.Length >= 14) return System.Management.ManagementDateTimeConverter.ToDateTime(boot).ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (ex is System.Management.ManagementException or COMException or ArgumentOutOfRangeException)
            { throw new IOException("Cannot check the Windows boot time.", ex); }
            throw new IOException("Windows boot time is unavailable.");
        }
    }

    public void ScheduleReplacement(string keyPath, string candidate, string previous)
    {
        if (!RegistryHiveCompactor.CanSchedule(keyPath))
            throw new IOException("Unsupported registry replacement target.");
        using var backup = new RegistryPrivilegeScope("SeBackupPrivilege");
        using var restore = new RegistryPrivilegeScope("SeRestorePrivilege");
        using var key = OpenHive(keyPath);
        int status = RegReplaceKeyW(key.Handle, null, candidate, previous);
        if (status != 0) throw new Win32Exception(status);
    }

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegReplaceKeyW(SafeRegistryHandle key, string? subKey, string candidate, string previous);

    private static RegistryKey OpenHive(string keyPath)
    {
        if (keyPath == @"HKEY_CURRENT_USER\Software\Classes")
        {
            // Use the physical hive root. RegReplaceKey walks up from a subkey to its enclosing hive.
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var sid = identity.User?.Value;
            if (!CleanerOptions.IsAccountSid(sid)) throw new IOException("The current user SID is unavailable.");
            keyPath = @"HKEY_USERS\" + sid + "_Classes";
        }
        if (keyPath == "HKEY_CURRENT_USER")
        {
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            return user.OpenSubKey("") ?? throw new IOException("User hive is unavailable.");
        }
        const string machinePrefix = @"HKEY_LOCAL_MACHINE\";
        if (RegistryHiveCompactor.IsSystemHive(keyPath))
        {
            var root = keyPath.StartsWith(machinePrefix, StringComparison.Ordinal) ? RegistryHive.LocalMachine : RegistryHive.Users;
            using var system = RegistryKey.OpenBaseKey(root, RegistryView.Registry64);
            return system.OpenSubKey(keyPath[(keyPath.IndexOf('\\') + 1)..]) ?? throw new IOException("System hive is unavailable.");
        }
        const string usersPrefix = @"HKEY_USERS\";
        if (keyPath.StartsWith(usersPrefix, StringComparison.Ordinal))
        {
            var name = keyPath[usersPrefix.Length..];
            const string mounted = "WinOptimizer_Cleaner_";
            const string classesSuffix = "_Classes";
            if (CleanerOptions.IsAccountSid(name) ||
                name.EndsWith(classesSuffix, StringComparison.Ordinal) && CleanerOptions.IsAccountSid(name[..^classesSuffix.Length]) ||
                name.StartsWith(mounted, StringComparison.Ordinal) && Guid.TryParseExact(name[mounted.Length..], "N", out _))
            {
                using var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
                return users.OpenSubKey(name) ?? throw new IOException("Registry hive is unavailable.");
            }
        }
        throw new IOException("Unsupported registry hive.");
    }

    [DllImport("advapi32.dll", EntryPoint = "RegSaveKeyExW", CharSet = CharSet.Unicode)]
    private static extern int RegSaveKeyEx(SafeRegistryHandle key, string file, IntPtr security, uint flags);
}

