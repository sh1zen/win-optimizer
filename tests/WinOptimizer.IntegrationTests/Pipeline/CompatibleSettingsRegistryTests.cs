using FluentAssertions;
using Moq;
using WinOptimizer.Core.Features.Common.Constants;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Infrastructure.Features.Common.Services;
using Xunit;

namespace WinOptimizer.IntegrationTests.Pipeline;

[Trait("Category", "Integration")]
public class CompatibleSettingsRegistryTests
{
    private readonly Mock<IWindowsVersionService> _versionService = new();
    private readonly Mock<IHardwareDetectionService> _hardwareDetection = new();
    private readonly Mock<IPowerSettingsValidationService> _powerValidation = new();
    private readonly Mock<ILogService> _logService = new();

    private CompatibleSettingsRegistry CreateRegistry(int buildNumber = 22631, bool isWindows11 = true)
    {
        _versionService.Setup(v => v.GetWindowsBuildNumber()).Returns(buildNumber);
        _versionService.Setup(v => v.IsWindows11()).Returns(isWindows11);
        _versionService.Setup(v => v.IsWindowsServer()).Returns(false);

        _hardwareDetection.Setup(h => h.HasBatteryAsync()).ReturnsAsync(false);
        _hardwareDetection.Setup(h => h.HasLidAsync()).ReturnsAsync(false);
        _hardwareDetection.Setup(h => h.SupportsBrightnessControlAsync()).ReturnsAsync(false);
        _hardwareDetection.Setup(h => h.SupportsHybridSleepAsync()).ReturnsAsync(true);

        _powerValidation
            .Setup(p => p.FilterSettingsByExistenceAsync(It.IsAny<IEnumerable<SettingDefinition>>()))
            .Returns<IEnumerable<SettingDefinition>>(settings => Task.FromResult(settings));

        // Use real filter instances with mocked leaf services
        var windowsFilter = new WindowsCompatibilityFilter(_versionService.Object, _logService.Object);
        var hardwareFilter = new HardwareCompatibilityFilter(_hardwareDetection.Object, _logService.Object);

        return new CompatibleSettingsRegistry(
            windowsFilter,
            hardwareFilter,
            _powerValidation.Object,
            _logService.Object);
    }

    [Fact]
    public async Task InitializeAsync_RegistersDistinctIndependentlyAddressableFeatures()
    {
        // Arrange
        var registry = CreateRegistry(buildNumber: 22631, isWindows11: true);

        // Act
        await registry.InitializeAsync();

        var allSettings = registry.GetAllFilteredSettings();
        allSettings.Should().NotBeEmpty("at least some features should have compatible settings");
        allSettings.Keys.Should().HaveCountGreaterThan(1, "multiple features should be registered");
        foreach (var (featureId, settings) in allSettings)
        {
            settings.Select(s => s.Id).Should().OnlyHaveUniqueItems(
                $"feature '{featureId}' should not have duplicate setting IDs");
            registry.GetFilteredSettings(featureId).Should().NotBeNull(
                $"feature '{featureId}' should return non-null settings");
        }
    }

    [Fact]
    public async Task GetFilteredSettings_IncompatibleOS_FiltersOut()
    {
        const int windowsBuild = 10240;
        var registry = CreateRegistry(buildNumber: windowsBuild, isWindows11: false);

        await registry.InitializeAsync();

        var unfiltered = registry.GetAllBypassedSettings().Values.SelectMany(settings => settings);
        Assert.Contains(unfiltered, setting => setting.MinimumBuildNumber > windowsBuild);
        var filtered = registry.GetAllFilteredSettings().Values.SelectMany(settings => settings).ToArray();
        Assert.NotEmpty(filtered);
        Assert.DoesNotContain(filtered, setting => setting.MinimumBuildNumber > windowsBuild);
    }

    [Fact]
    public async Task GetFilteredSettings_IncompatibleHardware_FiltersOut()
    {
        var registry = CreateRegistry();

        await registry.InitializeAsync();

        Assert.Contains(registry.GetBypassedSettings(FeatureIds.Power), setting => setting.RequiresBattery);
        var powerSettings = registry.GetFilteredSettings(FeatureIds.Power).ToArray();
        Assert.NotEmpty(powerSettings);
        Assert.DoesNotContain(powerSettings, setting => setting.RequiresBattery || setting.RequiresLid);
    }
}
