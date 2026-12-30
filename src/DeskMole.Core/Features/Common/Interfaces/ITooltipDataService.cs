using DeskMole.Core.Features.Common.Models;

namespace DeskMole.Core.Features.Common.Interfaces;

/// <summary>Reads technical details for a setting after its state changes.</summary>
public interface ITooltipDataService
{
    Task<SettingTooltipData?> RefreshTooltipDataAsync(string settingId, SettingDefinition setting);
}
