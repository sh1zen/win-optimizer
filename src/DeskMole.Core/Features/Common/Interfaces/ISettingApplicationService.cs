using DeskMole.Core.Features.Common.Models;

namespace DeskMole.Core.Features.Common.Interfaces;

public interface ISettingApplicationService
{
    Task<OperationResult> ApplySettingAsync(ApplySettingRequest request);
    Task ApplyRecommendedSettingsForFeatureAsync(string settingId);
}
