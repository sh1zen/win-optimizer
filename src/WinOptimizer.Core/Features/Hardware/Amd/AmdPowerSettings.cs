using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Models;

namespace WinOptimizer.Core.Features.Hardware.Amd;

internal static class AmdPowerSettings
{
    internal static readonly ComboBoxMetadata PowerModeOverlayOptions = new()
    {
        Options = new[]
        {
            new ComboBoxOption
            {
                DisplayName = "Template_AmdPowerSlider_Option_0",
                ValueMappings = new Dictionary<string, object?> { ["PowerCfgValue"] = 0 },
            },
            new ComboBoxOption
            {
                DisplayName = "Template_AmdPowerSlider_Option_1",
                ValueMappings = new Dictionary<string, object?> { ["PowerCfgValue"] = 1 },
            },
            new ComboBoxOption
            {
                DisplayName = "Template_AmdPowerSlider_Option_2",
                ValueMappings = new Dictionary<string, object?> { ["PowerCfgValue"] = 2 },
            },
            new ComboBoxOption
            {
                DisplayName = "Template_AmdPowerSlider_Option_3",
                ValueMappings = new Dictionary<string, object?> { ["PowerCfgValue"] = 3 },
            },
        },
    };

    internal static readonly ComboBoxMetadata LegacyGraphicsPowerOptions = new()
    {
        Options = new[]
        {
            new ComboBoxOption
            {
                DisplayName = "Template_AtiPowerPlay_Option_0",
                ValueMappings = new Dictionary<string, object?> { ["PowerCfgValue"] = 0 },
            },
            new ComboBoxOption
            {
                DisplayName = "Template_AtiPowerPlay_Option_1",
                ValueMappings = new Dictionary<string, object?> { ["PowerCfgValue"] = 1 },
            },
            new ComboBoxOption
            {
                DisplayName = "Template_AtiPowerPlay_Option_2",
                ValueMappings = new Dictionary<string, object?> { ["PowerCfgValue"] = 2 },
            },
        },
    };

    internal static SettingDefinition PowerModeOverlay() => new()
    {
        Id = "amd-power-slider-overlay",
        Name = "Overlay",
        Description = "Balance AMD laptop performance and battery life with quick power mode selection",
        GroupName = "AMD Power Slider",
        Icon = "ExpansionCard",
        InputType = InputType.Selection,
        PowerCfgSettings = new List<PowerCfgSetting>
        {
            new PowerCfgSetting
            {
                SubgroupGuid = "c763b4ec-0e50-4b6b-9bed-2b92a6ee884e",
                SettingGuid = "7ec1751b-60ed-4588-afb5-9819d3d77d90",
                PowerModeSupport = PowerModeSupport.Separate,
                RecommendedValueAC = 3,
                RecommendedValueDC = 1,
                DefaultValueAC = 2,
                DefaultValueDC = 2
            }
        },
        ComboBox = PowerModeOverlayOptions,
        Recommendation = new PowerRecommendation { RecommendedOptionAC = "Best Performance", RecommendedOptionDC = "Better Battery" }
    };

    internal static SettingDefinition LegacyGraphicsPowerPlan() => new()
    {
        Id = "ati-powerplay-setting",
        Name = "ATI PowerPlay Setting",
        Description = "Control power management for older AMD Radeon graphics cards",
        GroupName = "ATI PowerPlay",
        Icon = "ExpansionCard",
        ValidateExistence = true,
        InputType = InputType.Selection,
        PowerCfgSettings = new List<PowerCfgSetting>
        {
            new PowerCfgSetting
            {
                SubgroupGuid = "f693fb01-e858-4f00-b20f-f30e12ac06d6",
                SettingGuid = "191f65b5-d45c-4a4f-8aae-1ab8bfd980e6",
                PowerModeSupport = PowerModeSupport.Separate,
                RecommendedValueAC = 2,
                RecommendedValueDC = 1,
                DefaultValueAC = 1,
                DefaultValueDC = 1
            }
        },
        ComboBox = LegacyGraphicsPowerOptions,
        Recommendation = new PowerRecommendation { RecommendedOptionAC = "Maximum Performance", RecommendedOptionDC = "Balanced" }
    };
}
