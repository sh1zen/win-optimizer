using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Models;

namespace WinOptimizer.Core.Features.Hardware.Intel;

internal static class IntelPowerSettings
{
    internal static readonly ComboBoxMetadata IntegratedGraphicsPowerOptions = new()
    {
        Options = new[]
        {
            new ComboBoxOption
            {
                DisplayName = "Template_IntelGraphics_Option_0",
                ValueMappings = new Dictionary<string, object?> { ["PowerCfgValue"] = 0 },
            },
            new ComboBoxOption
            {
                DisplayName = "Template_IntelGraphics_Option_1",
                ValueMappings = new Dictionary<string, object?> { ["PowerCfgValue"] = 1 },
            },
            new ComboBoxOption
            {
                DisplayName = "Template_IntelGraphics_Option_2",
                ValueMappings = new Dictionary<string, object?> { ["PowerCfgValue"] = 2 },
            },
        },
    };

    internal static SettingDefinition IntegratedGraphicsPowerPlan() => new()
    {
        Id = "intel-graphics-power-plan",
        Name = "Intel(R) Graphics Power Plan",
        Description = "Balance Intel integrated graphics performance with power consumption and battery life",
        GroupName = "Intel(R) Graphics Settings",
        Icon = "ExpansionCard",
        ValidateExistence = true,
        InputType = InputType.Selection,
        PowerCfgSettings = new List<PowerCfgSetting>
        {
            new PowerCfgSetting
            {
                SubgroupGuid = "44f3beca-a7c0-460e-9df2-bb8b99e0cba6",
                SettingGuid = "3619c3f2-afb2-4afc-b0e9-e7fef372de36",
                PowerModeSupport = PowerModeSupport.Separate,
                RecommendedValueAC = 2,
                RecommendedValueDC = 1,
                DefaultValueAC = 1,
                DefaultValueDC = 1
            }
        },
        ComboBox = IntegratedGraphicsPowerOptions,
        Recommendation = new PowerRecommendation { RecommendedOptionAC = "Maximum Performance", RecommendedOptionDC = "Balanced" }
    };
}
