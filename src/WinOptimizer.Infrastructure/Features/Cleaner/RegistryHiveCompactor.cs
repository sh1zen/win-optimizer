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
}

/// <summary>Measures recoverable hive space and resolves reviewed targets for offline compaction.</summary>
public sealed class RegistryHiveCompactor(ICleanerRegistrySessions accounts, ICleanerBackupVault vault,
    IRegistryHiveOperations native, IRegistryDefragBoot boot)
{
    // The boot worker accepts only SOFTWARE, SYSTEM and profile NTUSER.DAT files.
    private static readonly (string KeyPath, string FileName, bool CanCompact)[] SystemHives =
    [
        (@"HKEY_LOCAL_MACHINE\SOFTWARE", "SOFTWARE", true),
        (@"HKEY_LOCAL_MACHINE\SYSTEM", "SYSTEM", true),
        (@"HKEY_LOCAL_MACHINE\SAM", "SAM", false),
        (@"HKEY_LOCAL_MACHINE\SECURITY", "SECURITY", false),
        (@"HKEY_USERS\.DEFAULT", "DEFAULT", false)
    ];
    private readonly string _systemDirectory = Environment.SystemDirectory;

    internal RegistryHiveCompactor(ICleanerRegistrySessions accounts, ICleanerBackupVault vault,
        IRegistryHiveOperations native, IRegistryDefragBoot boot, string systemDirectory)
        : this(accounts, vault, native, boot) => _systemDirectory = systemDirectory;

    private string SystemHiveFile(string fileName) => Path.Combine(_systemDirectory, "config", fileName);

    internal static bool IsSystemHive(string keyPath) => SystemHives.Any(hive => hive.KeyPath == keyPath);

    public CleanerScanResult Scan(CleanerOptions options, CancellationToken ct, IProgress<CleanerProgress>? progress = null)
    {
        List<CleanerFinding> findings = [];
        List<string> notices = [];
        if (boot.GetStatusNotice() is { } status) notices.Add(status);
        options.Validate();
        int total = (options.RegistryAccountSids?.Distinct(StringComparer.Ordinal).Count() ?? 1) * 2 + SystemHives.Length;
        int completed = 0;
        foreach (var (keyPath, fileName, canCompact) in SystemHives)
            Analyze(keyPath, canCompact, () => new(keyPath, SystemHiveFile(fileName)));
        foreach (var (_, account) in CleanerAccounts.OpenSelected(accounts, options.RegistryAccountSids, notices, ct))
        {
            Analyze(account.UserPrefix, true, account.GetUserHive);
            Analyze(account.UserClassesPath, false, account.GetUserClassesHive);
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
                analysis = Path.Combine(vault.RootDirectory, $"analysis-{Guid.NewGuid():N}.hiv");
                CleanerPaths.ValidateDescendant(vault.RootDirectory, analysis);
                vault.EnsureDirectory(vault.RootDirectory);
                native.Save(hive.KeyPath, analysis);
                long savings = original - new FileInfo(analysis).Length;
                findings.Add(new(Guid.NewGuid(), CleanerArea.RegistryDefrag, "Cleaner_RegistryDefrag", identity,
                    savings > 4096 ? savings : 0, canCompact && savings > 4096,
                    new CleanerHiveTarget(identity) { SourcePath = hive.FilePath }));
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

    /// <summary>Re-resolves every reviewed hive before handing one job to the boot scheduler.</summary>
    public Task ScheduleAsync(IReadOnlyList<CleanerHiveTarget> targets, CancellationToken ct)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            var machineFile = SystemHives.FirstOrDefault(hive => hive.CanCompact &&
                string.Equals(hive.KeyPath, target.KeyPath, StringComparison.OrdinalIgnoreCase)).FileName;
            var path = machineFile is null ? ResolveProfileHive(target.KeyPath) : SystemHiveFile(machineFile);
            if (!string.Equals(target.SourcePath, path, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The registered account hive changed. Scan again.");
            paths.Add(path);
        }
        return boot.ScheduleAsync(paths.ToArray(), ct);
    }

    private string ResolveProfileHive(string keyPath)
    {
        const string usersPrefix = @"HKEY_USERS\";
        var sid = keyPath == "HKEY_CURRENT_USER" ? null :
            keyPath.StartsWith(usersPrefix, StringComparison.Ordinal) && CleanerOptions.IsAccountSid(keyPath[usersPrefix.Length..])
            ? keyPath[usersPrefix.Length..] : throw new IOException("Unsupported registry hive.");
        using var account = accounts.Open(sid);
        if (account.UserPrefix != keyPath) throw new IOException("The selected account changed. Scan again.");
        return account.GetUserHive().FilePath;
    }
}

/// <summary>Exports a hive with scoped backup privileges for the read-only space estimate.</summary>
public sealed class WindowsRegistryHiveOperations : IRegistryHiveOperations
{
    public void Save(string keyPath, string destination)
    {
        using var backup = new RegistryPrivilegeScope("SeBackupPrivilege");
        using var key = OpenHive(keyPath);
        int status = RegSaveKeyEx(key.Handle, destination, IntPtr.Zero, 2);
        if (status != 0) throw new Win32Exception(status, "Unable to save registry hive: " + new Win32Exception(status).Message);
    }

    private static RegistryKey OpenHive(string keyPath)
    {
        if (keyPath is "HKEY_CURRENT_USER" or @"HKEY_CURRENT_USER\Software\Classes")
        {
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            return user.OpenSubKey(keyPath == "HKEY_CURRENT_USER" ? "" : @"Software\Classes")
                ?? throw new IOException("User hive is unavailable.");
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

