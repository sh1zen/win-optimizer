using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FluentAssertions;
using WinOptimizer.Core.Features.Common.Constants;
using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Models;
using Xunit;

namespace WinOptimizer.Core.Tests.Validation;

public class SettingCatalogValidatorTests
{
    private static readonly Regex UserHiveHeader = new(@"^\s*\[HKEY_CURRENT_USER\\", RegexOptions.Multiline | RegexOptions.IgnoreCase);
    private static readonly Regex SystemHiveHeader = new(@"^\s*\[(HKEY_LOCAL_MACHINE|HKEY_CLASSES_ROOT|HKEY_USERS|HKEY_CURRENT_CONFIG)\\", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    [Fact]
    public void SettingProvidersCoverAllCustomizeAndOptimizeFeatures()
    {
        FeatureDefinitions.SettingProviders.Keys.Should().BeEquivalentTo(
            FeatureDefinitions.CustomizeFeatures.Concat(FeatureDefinitions.OptimizeFeatures));
    }

    public static IEnumerable<object[]> AllGroups()
    {
        foreach (var (featureId, provider) in FeatureDefinitions.SettingProviders)
            yield return new object[] { featureId, provider() };
    }

    [Theory]
    [MemberData(nameof(AllGroups))]
    public void Settings_satisfy_catalog_invariants(string featureName, SettingGroup group)
    {
        group.FeatureId.Should().Be(featureName);
        foreach (var setting in group.Settings)
            AssertAuthoredSetting(setting);
    }

    /// <summary>Checks selection flags, registry metadata and export routing.</summary>
    private static void AssertAuthoredSetting(SettingDefinition setting)
    {
        if (setting.InputType == InputType.Selection)
        {
            if (setting.Recommendation is not { LoadDynamicOptions: true })
            {
                setting.ComboBox.Should().NotBeNull($"{setting.Id} requires selection metadata");
                setting.ComboBox!.Options.Should().NotBeNullOrEmpty($"{setting.Id} requires static options");
            }
            if (setting.ComboBox?.Options is { } options)
                options.Select(option => option.DisplayName).Should().OnlyHaveUniqueItems($"{setting.Id} has duplicate option names");

            if (setting.Recommendation is not { LoadDynamicOptions: true } && setting.ComboBox is { } selection)
            {
                var recommended = selection.Options.Count(option => option.IsRecommended);
                var defaults = selection.Options.Count(option => option.IsDefault);
                if (setting.PowerCfgSettings is { Count: > 0 })
                {
                    recommended.Should().Be(0, $"{setting.Id} uses separate AC and DC recommendations");
                    defaults.Should().Be(0, $"{setting.Id} uses separate AC and DC defaults");
                }
                else if (setting.IsSubjectivePreference)
                {
                    recommended.Should().BeLessThanOrEqualTo(1, $"{setting.Id} allows one recommended preference");
                    defaults.Should().BeLessThanOrEqualTo(1, $"{setting.Id} allows one default preference");
                }
                else
                {
                    recommended.Should().Be(1, $"{setting.Id} requires one recommended option");
                    defaults.Should().Be(1, $"{setting.Id} requires one default option");
                }
            }

            if (setting.PowerCfgSettings is not { Count: > 0 })
            {
                foreach (var registry in setting.RegistrySettings)
                    registry.RecommendedValue.Should().BeNull($"{setting.Id} selection recommendations belong to option mappings");
            }
        }

        if (setting.InputType is InputType.Toggle or InputType.CheckBox
            && setting.RegistrySettings.Count > 0 && !setting.IsSubjectivePreference)
        {
            (setting.RecommendedToggleState.HasValue || setting.RegistrySettings.Any(registry => registry.RecommendedValue is not null))
                .Should().BeTrue($"{setting.Id} requires a toggle recommendation");
        }

        foreach (var content in setting.RegContents.SelectMany(registry => new[] { registry.EnabledContent, registry.DisabledContent }))
        {
            if (string.IsNullOrEmpty(content)) continue;
            (UserHiveHeader.IsMatch(content) && SystemHiveHeader.IsMatch(content)).Should().BeFalse(
                $"{setting.Id} must split user and system registry hives into separate export blocks");
        }
        foreach (var script in setting.PowerShellScripts)
        foreach (var content in new[] { script.EnabledScript, script.DisabledScript, script.Script })
        {
            if (string.IsNullOrEmpty(content)) continue;
            if (content.Contains("HKCU:", System.StringComparison.OrdinalIgnoreCase)
                || content.Contains("HKEY_CURRENT_USER", System.StringComparison.OrdinalIgnoreCase))
                script.RunContext.Should().Be(RunContext.User, $"{setting.Id} must export HKCU scripts in the user's context");
        }
    }
}
