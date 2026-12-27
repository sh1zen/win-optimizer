using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinOptimizer.Infrastructure.Features.Cleaner;

/// <summary>Records the handoff before the Windows call so an interrupted request cannot be replayed blindly.</summary>
internal static class RegistryRestart
{
    private sealed record Receipt(string Boot, string Backup, long Before, long Prepared);
    internal sealed record Status(bool Pending, string Message, string Backup);

    private static string Marker(ICleanerBackupVault vault, string path)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        return Path.Combine(vault.RootDirectory, $"restart-{id}.json");
    }

    internal static Status? Read(ICleanerBackupVault vault, IRegistryHiveOperations native, string path, long length)
    {
        var marker = Marker(vault, path);
        if (!File.Exists(marker)) return null;
        vault.ValidateDirectory(vault.RootDirectory);
        CleanerPaths.ValidateDescendant(vault.RootDirectory, marker);
        Receipt receipt;
        try
        {
            receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(marker))
                ?? throw new IOException("Missing registry replacement receipt.");
        }
        catch (JsonException ex) { throw new IOException("Invalid registry replacement receipt.", ex); }
        if (string.IsNullOrEmpty(receipt.Boot) || string.IsNullOrEmpty(receipt.Backup) ||
            receipt.Prepared < 8192 || receipt.Prepared >= receipt.Before)
            throw new IOException("Incomplete registry replacement receipt.");
        CleanerPaths.ValidateDescendant(vault.RootDirectory, receipt.Backup);
        if (receipt.Boot == native.BootId)
            return new(true, $"A replacement was requested during this session. Restart Windows. Backup: {receipt.Backup}", receipt.Backup);
        var result = length < receipt.Before ? "The hive is smaller after restart." : "No size reduction confirmed after restart.";
        return new(false, $"{result} Before: {receipt.Before} bytes. Current: {length} bytes. Backup: {receipt.Backup}", receipt.Backup);
    }

    internal static string CompareAfterBoot(Status status, IRegistryHiveOperations native, string current, CancellationToken ct)
    {
        var backup = status.Backup;
        CleanerPaths.ValidateDescendant(Path.GetDirectoryName(backup)!, backup + ".sha256");
        string digest;
        using (var stream = File.OpenRead(backup))
            digest = Convert.ToHexString(SHA256.HashData(stream));
        if (File.ReadAllText(backup + ".sha256") != $"{digest}  {Path.GetFileName(backup)}")
            throw new IOException("Registry backup checksum mismatch. Keep the original and investigate before retrying.");
        try
        {
            native.VerifyExports(backup, current, ct);
            return "Current registry data and permissions match the verified backup.";
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return $"Could not confirm an exact match to the backup. Windows may have written changes. {ex.Message}";
        }
    }

    internal static void Schedule(ICleanerBackupVault vault, IRegistryHiveOperations native, CleanerRegistryHive hive,
        long original, string backup, CancellationToken ct)
    {
        if (!string.Equals(Path.GetPathRoot(backup), Path.GetPathRoot(hive.FilePath), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Windows registry replacement requires a backup on the same volume.");
        var candidate = backup + ".next";
        var previous = backup + ".previous";
        var marker = Marker(vault, hive.FilePath);
        var boot = native.BootId;
        if (string.IsNullOrEmpty(boot)) throw new IOException("Cannot identify the Windows boot session.");
        native.Save(hive.KeyPath, candidate);
        var size = new FileInfo(candidate).Length;
        if (size < 8192 || original - size <= 4096) throw new IOException("No significant savings remain. Scan again.");
        // Compare independent exports to catch changes made while preparing the replacement.
        native.VerifyExports(backup, candidate, ct);
        ct.ThrowIfCancellationRequested();
        lock (Gate)
        {
            if (Read(vault, native, hive.FilePath, original) is { Pending: true })
                throw new IOException("A registry replacement is already pending.");
            CleanerPaths.ValidateDescendant(vault.RootDirectory, marker);
            var temp = backup + ".receipt";
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new Receipt(boot, backup, original, size));
                stream.Flush(true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, marker, overwrite: true);
            try { native.ScheduleReplacement(hive.KeyPath, candidate, previous); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or UnauthorizedAccessException or IOException)
            {
                File.Delete(marker);
                throw;
            }
        }
    }

    private static readonly object Gate = new();
}
