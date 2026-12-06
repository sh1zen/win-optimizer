using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Models;

namespace WinOptimizer.Core.Features.Hardware;

internal static class HybridGraphicsSettings
{
    internal static readonly ComboBoxMetadata SwitchableGraphicsOptions = new()
    {
        Options = new[]
        {
            new ComboBoxOption
            {
                DisplayName = "Template_SwitchableGraphics_Option_0",
                ValueMappings = new Dictionary<string, object?> { ["PowerCfgValue"] = 0 },
            },
            new ComboBoxOption
            {
                DisplayName = "Template_SwitchableGraphics_Option_1",
                ValueMappings = new Dictionary<string, object?> { ["PowerCfgValue"] = 1 },
            },
            new ComboBoxOption
            {
                DisplayName = "Template_SwitchableGraphics_Option_2",
                ValueMappings = new Dictionary<string, object?> { ["PowerCfgValue"] = 2 },
            },
        },
    };

    internal static SettingDefinition SwitchableGraphicsPreference() => new()
    {
        Id = "switchable-graphics-gpu-preference",
        Name = "GPU Preference",
        Description = "Choose between integrated GPU for battery life or dedicated GPU for performance in hybrid graphics laptops",
        GroupName = "Switchable Graphics",
        Icon = "SwapHorizontal",
        ValidateExistence = true,
        InputType = InputType.Selection,
        PowerCfgSettings = new List<PowerCfgSetting>
        {
            new PowerCfgSetting
            {
                SubgroupGuid = "e276e160-7cb0-43c6-b20b-73f5dce39954",
                SettingGuid = "a1662ab2-9d34-4e53-ba8b-2639b9e20857",
                PowerModeSupport = PowerModeSupport.Separate,
                RecommendedValueAC = 2,
                RecommendedValueDC = 1,
                DefaultValueAC = 1,
                DefaultValueDC = 1
            }
        },
        ComboBox = SwitchableGraphicsOptions,
        Recommendation = new PowerRecommendation { RecommendedOptionAC = "Maximize Performance", RecommendedOptionDC = "Optimize Power Savings" }
    };
}
