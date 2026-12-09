using System.IO;
using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Interfaces;

namespace WinOptimizer.Infrastructure.Features.Common.Services;

/// <summary>Clears policies owned by current and previous catalogue settings.</summary>
public class PolicyCleanupService(
    ICompatibleSettingsRegistry compatibleSettingsRegistry,
    IWindowsRegistryService registryService,
    ILogService logService) : IPolicyCleanupService
{
    public int CleanupPolicyValues()
    {
        var seen = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<string>();
        var cleared = 0;
        var policyValues = compatibleSettingsRegistry.GetAllBypassedSettings().Values
            .SelectMany(group => group)
            .SelectMany(setting => setting.RegistrySettings)
            .Where(value => value.IsGroupPolicy && !string.IsNullOrWhiteSpace(value.KeyPath) && value.ValueName != null)
            .Select(value => (value.KeyPath, Name: value.ValueName!))
            .Concat([
                // Older versions used these values for the Widgets taskbar button.
                (@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Dsh", "AllowNewsAndInterests"),
                (@"HKEY_LOCAL_MACHINE\Software\Policies\Microsoft\Dsh", "AllowNewsAndInterests")
            ]);
        foreach (var (keyPath, name) in policyValues)
        {
            if (!seen.TryGetValue(keyPath, out var names))
                seen[keyPath] = names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!names.Add(name)) continue;

            if (registryService.DeleteValue(keyPath, name))
            {
                cleared++;
                continue;
            }

            var target = $@"{keyPath}\{name}";
            failures.Add(target);
            logService.Log(LogLevel.Warning, $"[PolicyCleanup] Could not clear managed policy '{target}'");
        }

        if (failures.Count > 0)
            throw new IOException($"Could not clear the following managed policies: {string.Join(", ", failures)}.");

        logService.Log(LogLevel.Info, $"[PolicyCleanup] Verified cleanup of {cleared} managed policy values.");
        return cleared;
    }
}
