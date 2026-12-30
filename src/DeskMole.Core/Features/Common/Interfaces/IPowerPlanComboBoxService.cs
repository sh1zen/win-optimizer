using DeskMole.Core.Features.Common.Models;

namespace DeskMole.Core.Features.Common.Interfaces;

public interface IPowerPlanComboBoxService
{
    Task<ComboBoxSetupResult> SetupPowerPlanComboBoxAsync(SettingDefinition setting, object? currentValue);
    Task<List<PowerPlanComboBoxOption>> GetPowerPlanOptionsAsync();
    Task<PowerPlanResolutionResult> ResolvePowerPlanByIndexAsync(int index);
    void InvalidateCache();
}
