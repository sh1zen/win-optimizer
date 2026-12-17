using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WinOptimizer.Core.Features.AdvancedTools.Interfaces;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Infrastructure.Features.Hardware;

namespace WinOptimizer.Infrastructure.Features.AdvancedTools.Helpers;

public class DriverCategorizer(ILogService logService, IFileSystemService fileSystemService) : IDriverCategorizer
{
    private static readonly HashSet<string> StorageClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "SCSIAdapter",
        "hdc",
        "HDC"
    };

    public bool IsStorageDriver(string infPath)
    {
        try
        {
            var fileName = fileSystemService.GetFileName(infPath);

            if (StorageDriverNames.Matches(fileName))
            {
                logService.LogInformation($"Storage driver detected (filename): {fileSystemService.GetFileName(infPath)}");
                return true;
            }

            // StreamReader detects UTF-16 BOMs; ANSI/UTF-8 INF class tokens are ASCII-compatible.
            var fileContent = fileSystemService.ReadAllText(infPath, Encoding.UTF8);

            using var reader = new StringReader(fileContent);
            bool version = false;
            while (reader.ReadLine() is { } line)
            {
                var text = line.Split(';', 2)[0].Trim();
                if (text.StartsWith('['))
                    version = text.Equals("[Version]", StringComparison.OrdinalIgnoreCase);
                else if (version && text.IndexOf('=') is > 0 and var separator &&
                    text[..separator].Trim().Equals("Class", StringComparison.OrdinalIgnoreCase))
                    return StorageClasses.Contains(text[(separator + 1)..].Trim().Trim('"'));
            }

            return false;
        }
        catch (Exception ex)
        {
            logService.LogWarning($"Could not categorize driver {fileSystemService.GetFileName(infPath)}: {ex.Message}");
            return false;
        }
    }

    public int CategorizeAndCopyDrivers(
        string sourceDirectory,
        string winpeDriverPath,
        string oemDriverPath,
        string? workingDirectoryToExclude = null,
        CancellationToken cancellationToken = default)
    {
        var packages = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        int excluded = 0;
        foreach (var inf in fileSystemService.EnumerateFiles(sourceDirectory, "*.inf", workingDirectoryToExclude, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrEmpty(workingDirectoryToExclude))
            {
                var relative = Path.GetRelativePath(workingDirectoryToExclude, inf);
                if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(@"..\", StringComparison.Ordinal))
                {
                    excluded++;
                    continue;
                }
            }
            var directory = fileSystemService.GetDirectoryName(inf)!;
            packages[directory] = packages.GetValueOrDefault(directory) || IsStorageDriver(inf);
        }
        if (excluded > 0) logService.LogInformation($"Excluded {excluded} driver(s) from working directory");
        if (packages.Count == 0)
        {
            logService.LogWarning(excluded > 0 ? "No valid drivers found after filtering" : $"No .inf files found in: {sourceDirectory}");
            return 0;
        }

        var completed = new List<string>();
        try
        {
            foreach (var (source, storage) in packages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var root = storage ? winpeDriverPath : oemDriverPath;
                var name = fileSystemService.GetFileName(source);
                var target = Path.Combine(root, name);
                for (int suffix = 1; fileSystemService.DirectoryExists(target) || fileSystemService.FileExists(target); suffix++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    target = Path.Combine(root, $"{name}_{suffix}");
                }

                // Publish only complete packages. MoveDirectory fails if another writer took the name.
                var staging = Path.Combine(root, $".driver-{Guid.NewGuid():N}");
                fileSystemService.CreateDirectory(staging);
                completed.Add(staging);
                var hasInf = false;
                foreach (var file in fileSystemService.EnumerateFiles(source, "*", workingDirectoryToExclude, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var relative = Path.GetRelativePath(source, file);
                    if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(@"..\", StringComparison.Ordinal))
                        throw new IOException("A driver payload is outside its package directory.");
                    var destination = Path.Combine(staging, relative);
                    var parent = Path.GetDirectoryName(destination)!;
                    if (parent != staging) fileSystemService.CreateDirectory(parent);
                    fileSystemService.CopyFile(file, destination, overwrite: false);
                    hasInf |= Path.GetExtension(relative).Equals(".inf", StringComparison.OrdinalIgnoreCase);
                }
                if (!hasInf) throw new IOException($"No INF file remains in {source}.");
                cancellationToken.ThrowIfCancellationRequested();
                fileSystemService.MoveDirectory(staging, target);
                completed[^1] = target;
            }
            return completed.Count;
        }
        catch (Exception ex)
        {
            foreach (var directory in completed)
            {
                try { fileSystemService.DeleteDirectory(directory, recursive: true); }
                catch (Exception cleanup) { logService.LogError($"Could not remove driver folder {directory}", cleanup); }
            }
            if (ex is OperationCanceledException) throw;
            logService.LogError($"Failed to copy driver package: {ex.Message}", ex);
            return 0;
        }
    }
}
