using DeskMole.Core.Features.Common.Enums;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.Core.Features.Common.Models;
using DeskMole.Core.Features.Common.Native;
using DeskMole.Core.Features.Optimize.Models;
using System.Runtime.InteropServices;

namespace DeskMole.Infrastructure.Features.Common.Services;

public class PowerSettingsQueryService(ILogService logService, IPowerSchemeOperations schemeOperations) : IPowerSettingsQueryService
{
    private volatile List<PowerPlan>? _cachedPlans;
    private DateTime _cacheTime;
    private readonly TimeSpan _cacheTimeout = TimeSpan.FromSeconds(2);
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, (int? min, int? max)> _capabilityCache = new();

    public async Task<List<PowerPlan>> GetAvailablePowerPlansAsync()
    {
        var cached = _cachedPlans;
        if (cached != null)
        {
            lock (_cacheLock)
            {
                if (DateTime.UtcNow - _cacheTime < _cacheTimeout)
                {
                    logService.Log(LogLevel.Debug, $"[PowerSettingsQueryService] Using cached power plans ({cached.Count} plans)");
                    return cached;
                }
            }
        }

        try
        {
            logService.Log(LogLevel.Info, "[PowerSettingsQueryService] Enumerating power plans via Native API");
            
            var sortedPlans = await Task.Run(() =>
            {
                var activeGuid = GetActivePowerSchemeGuid();
                return EnumerateGuids("schemes", (uint index, IntPtr buffer, ref uint size) =>
                        PowerProf.PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, PowerProf.ACCESS_SCHEME, index, buffer, ref size))
                    .Select(guid => new PowerPlan
                    {
                        Guid = guid.ToString(),
                        Name = GetPowerPlanName(guid),
                        IsActive = guid == activeGuid
                    })
                    .OrderByDescending(plan => plan.IsActive).ThenBy(plan => plan.Name).ToList();
            }).ConfigureAwait(false);

            lock (_cacheLock)
            {
                _cachedPlans = sortedPlans;
                _cacheTime = DateTime.UtcNow;
            }

            var activePlan = sortedPlans.FirstOrDefault(p => p.IsActive);
            logService.Log(LogLevel.Info, $"[PowerSettingsQueryService] Discovered {sortedPlans.Count} system power plans. Active: {activePlan?.Name ?? "None"} ({activePlan?.Guid ?? "N/A"})");

            return sortedPlans;
        }
        catch (Exception ex)
        {
            logService.Log(LogLevel.Warning, $"[PowerSettingsQueryService] Error getting available power plans: {ex.Message}");
            return new List<PowerPlan>();
        }
    }

    internal delegate uint ReadPowerGuid(uint index, IntPtr buffer, ref uint size);

    // Advance only after a complete GUID. Windows can return the same error at every index.
    internal static IEnumerable<Guid> EnumerateGuids(string scope, ReadPowerGuid read)
    {
        int capacity = Marshal.SizeOf<Guid>();
        var buffer = Marshal.AllocHGlobal(capacity);
        try
        {
            for (uint index = 0; ; index++)
            {
                uint size = (uint)capacity;
                uint status = read(index, buffer, ref size);
                if (status == PowerProf.ERROR_NO_MORE_ITEMS) yield break;
                if (status != PowerProf.ERROR_SUCCESS)
                    throw new System.ComponentModel.Win32Exception((int)status,
                        $"PowerEnumerate failed for {scope} at index {index} (Windows error {status}).");
                if (size != capacity)
                    throw new InvalidDataException($"PowerEnumerate returned {size} bytes for {scope} at index {index}. Expected {capacity}.");

                yield return Marshal.PtrToStructure<Guid>(buffer);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private Guid GetActivePowerSchemeGuid() =>
        schemeOperations.GetActiveScheme(out var scheme) == PowerProf.ERROR_SUCCESS ? scheme : Guid.Empty;

    private string GetPowerPlanName(Guid schemeGuid)
    {
        uint bufferSize = 0;
        // First call to get size
        PowerProf.PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref bufferSize);

        if (bufferSize == 0) return "Unknown Power Plan";

        IntPtr buffer = Marshal.AllocHGlobal((int)bufferSize);
        try
        {
            uint ret = PowerProf.PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, buffer, ref bufferSize);
            if (ret == PowerProf.ERROR_SUCCESS)
            {
                return Marshal.PtrToStringUni(buffer) ?? "Unknown Power Plan";
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return "Unknown Power Plan";
    }

    public void InvalidateCache()
    {
        lock (_cacheLock)
        {
            _cachedPlans = null;
            _capabilityCache.Clear();
        }
    }

    public async Task<PowerPlan> GetActivePowerPlanAsync()
    {
        try
        {
            var activeGuid = GetActivePowerSchemeGuid();
            if (activeGuid == Guid.Empty)
            {
                return new PowerPlan { Guid = "", Name = "Unknown", IsActive = true };
            }

            var name = GetPowerPlanName(activeGuid);
            return new PowerPlan
            {
                Guid = activeGuid.ToString(),
                Name = name,
                IsActive = true
            };
        }
        catch (Exception ex)
        {
            logService.Log(LogLevel.Warning, $"Error getting active power plan: {ex.Message}");
            return new PowerPlan { Guid = "", Name = "Unknown", IsActive = true };
        }
    }

    public async Task<(int? acValue, int? dcValue)> GetPowerSettingACDCValuesAsync(PowerCfgSetting powerCfgSetting)
    {
        try
        {
            return await Task.Run(() =>
            {
                var schemeGuid = GetActivePowerSchemeGuid();
                if (schemeGuid == Guid.Empty) return (null, null);

                var subGuid = Guid.Parse(powerCfgSetting.SubgroupGuid);
                var setGuid = Guid.Parse(powerCfgSetting.SettingGuid);

                uint acIndex, dcIndex;
                int? ac = null, dc = null;

                if (PowerProf.PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGuid, ref setGuid, out acIndex) == PowerProf.ERROR_SUCCESS)
                    ac = (int)acIndex;

                if (PowerProf.PowerReadDCValueIndex(IntPtr.Zero, ref schemeGuid, ref subGuid, ref setGuid, out dcIndex) == PowerProf.ERROR_SUCCESS)
                    dc = (int)dcIndex;

                return (ac, dc);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logService.Log(LogLevel.Error, $"Error getting power setting AC/DC values: {ex.Message}");
            return (null, null);
        }
    }

    public async Task<Dictionary<string, (int? acValue, int? dcValue)>> GetAllPowerSettingsACDCAsync(string powerPlanGuid = "SCHEME_CURRENT")
    {
        try
        {
            return await Task.Run(() =>
            {
                var results = new Dictionary<string, (int? acValue, int? dcValue)>();

                Guid schemeGuid;
                if (string.Equals(powerPlanGuid, "SCHEME_CURRENT", StringComparison.OrdinalIgnoreCase))
                {
                    schemeGuid = GetActivePowerSchemeGuid();
                }
                else if (!Guid.TryParse(powerPlanGuid, out schemeGuid))
                {
                     return results;
                }

                if (schemeGuid == Guid.Empty) return results;

                foreach (var subgroup in EnumerateGuids("subgroups", (uint index, IntPtr buffer, ref uint size) =>
                    PowerProf.PowerEnumerate(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, PowerProf.ACCESS_SUBGROUP, index, buffer, ref size)))
                {
                    var subGuid = subgroup;
                    foreach (var setting in EnumerateGuids("settings", (uint index, IntPtr buffer, ref uint size) =>
                        PowerProf.PowerEnumerate(IntPtr.Zero, ref schemeGuid, ref subGuid, PowerProf.ACCESS_INDIVIDUAL_SETTING, index, buffer, ref size)))
                    {
                        var setGuid = setting;
                        int? ac = null, dc = null;
                        if (PowerProf.PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGuid, ref setGuid, out uint acIndex) == PowerProf.ERROR_SUCCESS)
                            ac = (int)acIndex;
                        if (PowerProf.PowerReadDCValueIndex(IntPtr.Zero, ref schemeGuid, ref subGuid, ref setGuid, out uint dcIndex) == PowerProf.ERROR_SUCCESS)
                            dc = (int)dcIndex;

                        if (ac.HasValue || dc.HasValue)
                            results[setGuid.ToString()] = (ac, dc);
                    }
                }

                return results;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logService.Log(LogLevel.Error, $"Error in GetAllPowerSettingsACDCAsync: {ex.Message}");
            return new Dictionary<string, (int?, int?)>();
        }
    }

    private async Task<(int? minValue, int? maxValue)> GetPowerSettingCapabilitiesAsync(PowerCfgSetting powerCfgSetting)
    {
        var cacheKey = powerCfgSetting.SettingGuid;

        lock (_cacheLock)
        {
            if (_capabilityCache.TryGetValue(cacheKey, out var cached))
            {
                logService.Log(LogLevel.Debug, $"Using cached capabilities for {powerCfgSetting.SettingGUIDAlias ?? cacheKey}");
                return cached;
            }
        }

        try
        {
            var capabilities = await Task.Run(() =>
            {
                var subGuid = Guid.Parse(powerCfgSetting.SubgroupGuid);
                var setGuid = Guid.Parse(powerCfgSetting.SettingGuid);

                int? min = null, max = null;

                if (PowerProf.PowerReadValueMin(IntPtr.Zero, ref subGuid, ref setGuid, out uint minVal) == PowerProf.ERROR_SUCCESS)
                    min = (int)minVal;

                if (PowerProf.PowerReadValueMax(IntPtr.Zero, ref subGuid, ref setGuid, out uint maxVal) == PowerProf.ERROR_SUCCESS)
                    max = (int)maxVal;

                return (min, max);
            }).ConfigureAwait(false);

            lock (_cacheLock)
            {
                _capabilityCache[cacheKey] = capabilities;
            }

            logService.Log(LogLevel.Info,
                $"Power setting '{powerCfgSetting.SettingGUIDAlias ?? cacheKey}' capabilities: Min={capabilities.min}, Max={capabilities.max}");

            return capabilities;
        }
        catch (Exception ex)
        {
            logService.Log(LogLevel.Error,
                $"Error querying capabilities for {powerCfgSetting.SettingGuid}: {ex.Message}");
            return (null, null);
        }
    }

    public async Task<bool> IsSettingHardwareControlledAsync(PowerCfgSetting powerCfgSetting)
    {
        var (minValue, maxValue) = await GetPowerSettingCapabilitiesAsync(powerCfgSetting).ConfigureAwait(false);

        bool isHardwareControlled = minValue == 0 && maxValue == 0;

        if (isHardwareControlled)
        {
            logService.Log(LogLevel.Info,
                $"Setting '{powerCfgSetting.SettingGUIDAlias ?? powerCfgSetting.SettingGuid}' is hardware-controlled (Min=0, Max=0)");
        }

        return isHardwareControlled;
    }

}
