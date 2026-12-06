using Microsoft.Win32;
using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Models;

namespace WinOptimizer.Core.Features.Hardware.Nvidia;

internal static class NvidiaGraphicsSettings
{
    internal static SettingDefinition LegacyImageSharpening() => new()
    {
        Id = "gaming-nvidia-sharpening",
        IsSubjectivePreference = true,
        Name = "Legacy NVIDIA Sharpening",
        Description = "Enable legacy NVIDIA image sharpening filter for enhanced visual clarity. Only works on older NVIDIA drivers; newer drivers should use NVIDIA Control Panel sharpening instead",
        GroupName = "Graphics",
        Icon = "ImageFilterHdr",
        InputType = InputType.Toggle,
        RegistrySettings = new List<RegistrySetting>
        {
            new RegistrySetting
            {
                KeyPath = @"HKEY_LOCAL_MACHINE\Software\NVIDIA Corporation\Global\FTS",
                ValueName = "EnableGR535",
                RecommendedValue = 0,
                EnabledValue = [0],
                DisabledValue = [1],
                DefaultValue = 1,
                ValueType = RegistryValueKind.DWord,
            },
        },
    };
}
