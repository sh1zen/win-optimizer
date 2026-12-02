using WinOptimizer.Core.Features.Common.Models;

namespace WinOptimizer.Core.Features.Common.Localization;

/// <summary>
/// Pure, dependency-free builder for the localization-key strings a
/// <see cref="SettingDefinition"/> resolves at runtime. The key formats here MUST stay
/// byte-identical to the inline construction in
/// <c>WinOptimizer.UI.Features.Common.Services.SettingLocalizationService</c> — that service
/// delegates to this class, and the integration tests reuse it to assert that every key a
/// setting requests actually exists in <c>en.json</c>.
///
/// All key bases use <c>LocalizationId ?? Id</c> (NOT <c>Id</c> alone) so OS-gated setting
/// variants can share one set of localization entries.
/// </summary>
public static class SettingLocalizationKeys
{
    /// <summary>
    /// Generic localized "Custom" state key used by every Selection setting on a state mismatch
    /// when no per-setting override key exists.
    /// </summary>
    public const string CommonCustomState = "Common_CustomState";

    private static string Base(SettingDefinition setting) => setting.LocalizationId ?? setting.Id;

    /// <summary><c>Setting_{LocalizationId ?? Id}_Name</c></summary>
    public static string Name(SettingDefinition setting) => $"Setting_{Base(setting)}_Name";

    /// <summary><c>Setting_{LocalizationId ?? Id}_Description</c></summary>
    public static string Description(SettingDefinition setting) => $"Setting_{Base(setting)}_Description";

    /// <summary><c>Setting_{LocalizationId ?? Id}_Option_{index}</c></summary>
    public static string OptionDisplay(SettingDefinition setting, int index) => $"Setting_{Base(setting)}_Option_{index}";

    /// <summary><c>Setting_{LocalizationId ?? Id}_OptionTooltip_{index}</c></summary>
    public static string OptionTooltip(SettingDefinition setting, int index) => $"Setting_{Base(setting)}_OptionTooltip_{index}";

    /// <summary><c>Setting_{LocalizationId ?? Id}_OptionWarning_{index}</c></summary>
    public static string OptionWarning(SettingDefinition setting, int index) => $"Setting_{Base(setting)}_OptionWarning_{index}";

    /// <summary><c>Setting_{LocalizationId ?? Id}_Option_Custom</c> — per-setting Custom-state override.</summary>
    public static string OptionCustom(SettingDefinition setting) => $"Setting_{Base(setting)}_Option_Custom";

    /// <summary>
    /// Compacted group key, e.g. group name "Privacy &amp; Security" -&gt; <c>SettingGroup_PrivacySecurity</c>.
    /// Spaces and ampersands are removed.
    /// </summary>
    public static string GroupCompact(string groupName) =>
        $"SettingGroup_{groupName.Replace(" ", "").Replace("&", "")}";

    /// <summary>
    /// Snake-case group key, e.g. "Content Delivery &amp; Advertising" -&gt;
    /// <c>SettingGroup_Content_Delivery_Advertising</c>. " &amp; " and " " become "_", "&amp;" becomes "_",
    /// and runs of "__" collapse to a single "_".
    /// </summary>
    public static string GroupSnake(string groupName)
    {
        var snakeCaseName = groupName
            .Replace(" & ", "_")
            .Replace(" ", "_")
            .Replace("&", "_");

        while (snakeCaseName.Contains("__"))
        {
            snakeCaseName = snakeCaseName.Replace("__", "_");
        }

        return $"SettingGroup_{snakeCaseName}";
    }

    /// <summary>
    /// True when <paramref name="value"/> is already a localization key (and so should be used
    /// verbatim as a lookup key rather than having a per-setting option key constructed for it).
    /// </summary>
    public static bool IsLocalizationKey(string value)
    {
        return value.StartsWith("Template_") ||
               value.StartsWith("Setting_") ||
               value.StartsWith("PowerPlan_") ||
               value.StartsWith("ServiceOption_");
    }
}
