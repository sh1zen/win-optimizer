using FluentAssertions;
using Moq;
using DeskMole.Core.Features.Common.Events;
using DeskMole.Core.Features.Common.Events.Settings;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.Core.Features.Common.Models;
using DeskMole.UI.Features.Common.Interfaces;
using DeskMole.UI.Features.Common.Services;
using Xunit;

namespace DeskMole.UI.Tests.Services;

public class ThemeServiceTests
{
    private readonly Mock<IUserPreferencesService> _mockUserPreferences = new();
    private readonly Mock<IWindowsRegistryService> _mockRegistryService = new();
    private readonly Mock<IInteractiveUserService> _mockInteractiveUserService = new();
    private readonly Mock<IEventBus> _mockEventBus = new();
    private readonly Mock<IMainWindowProvider> _mockMainWindowProvider = new();

    public ThemeServiceTests()
    {
        // Default: not OTS elevation so constructor does not subscribe to SettingAppliedEvent
        _mockInteractiveUserService.Setup(s => s.IsOtsElevation).Returns(false);
        // Default: no main window (avoids WinUI framework calls in tests)
        _mockMainWindowProvider.Setup(p => p.MainWindow).Returns((Microsoft.UI.Xaml.Window?)null);
    }

    private ThemeService CreateService()
    {
        return new ThemeService(
            _mockUserPreferences.Object,
            _mockRegistryService.Object,
            _mockInteractiveUserService.Object,
            _mockEventBus.Object,
            _mockMainWindowProvider.Object);
    }

    [Theory]
    [InlineData(DeskMoleTheme.System)]
    [InlineData(DeskMoleTheme.LightNative)]
    [InlineData(DeskMoleTheme.DarkNative)]
    public void SetTheme_SetsCorrectThemeForEachOption(DeskMoleTheme theme)
    {
        _mockUserPreferences
            .Setup(u => u.SetPreferenceAsync("Theme", It.IsAny<string>()))
            .ReturnsAsync(OperationResult.Succeeded());

        var service = CreateService();

        service.SetTheme(theme);

        service.CurrentTheme.Should().Be(theme);
        _mockUserPreferences.Verify(
            u => u.SetPreferenceAsync("Theme", theme.ToString()),
            Times.Once);
    }

    [Theory]
    [InlineData("DarkNative", DeskMoleTheme.DarkNative)]
    [InlineData("LightNative", DeskMoleTheme.LightNative)]
    public void LoadSavedTheme_WithValidPreference_SetsCurrentTheme(string savedTheme, DeskMoleTheme theme)
    {
        var service = CreateService();

        service.LoadSavedTheme(new UserPreferencesSnapshot(new Dictionary<string, object> { ["Theme"] = savedTheme }, Mock.Of<ILogService>()));

        service.CurrentTheme.Should().Be(theme);
    }

    [Fact]
    public void Constructor_WhenOtsElevation_SubscribesToSettingAppliedEvent()
    {
        _mockInteractiveUserService.Setup(s => s.IsOtsElevation).Returns(true);

        var service = CreateService();

        _mockEventBus.Verify(
            e => e.Subscribe(It.IsAny<Action<SettingAppliedEvent>>()),
            Times.Once);
    }

    [Fact]
    public void Constructor_WhenNotOtsElevation_DoesNotSubscribeToSettingAppliedEvent()
    {
        _mockInteractiveUserService.Setup(s => s.IsOtsElevation).Returns(false);

        var service = CreateService();

        _mockEventBus.Verify(
            e => e.Subscribe(It.IsAny<Action<SettingAppliedEvent>>()),
            Times.Never);
    }

    [Fact]
    public void SetTheme_MultipleTimes_FiresEventEachTime()
    {
        var service = CreateService();
        var receivedThemes = new List<DeskMoleTheme>();
        service.ThemeChanged += (_, theme) => receivedThemes.Add(theme);

        service.SetTheme(DeskMoleTheme.LightNative);
        service.SetTheme(DeskMoleTheme.DarkNative);
        service.SetTheme(DeskMoleTheme.System);

        receivedThemes.Should().HaveCount(3);
        receivedThemes[0].Should().Be(DeskMoleTheme.LightNative);
        receivedThemes[1].Should().Be(DeskMoleTheme.DarkNative);
        receivedThemes[2].Should().Be(DeskMoleTheme.System);
    }
}
