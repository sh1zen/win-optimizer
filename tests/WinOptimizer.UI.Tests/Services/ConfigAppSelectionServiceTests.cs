using FluentAssertions;
using Microsoft.UI.Xaml;
using Moq;
using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.SoftwareApps.Models;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Common.Services;
using WinOptimizer.UI.Features.SoftwareApps.ViewModels;
using System.Collections.ObjectModel;
using Xunit;

namespace WinOptimizer.UI.Tests.Services;

public class ConfigAppSelectionServiceTests
{
    private readonly Mock<ILogService> _mockLogService = new();
    private readonly Mock<IWindowsAppsItemsProvider> _mockWindowsAppsVM = new();
    private readonly Mock<IExternalAppsItemsProvider> _mockExternalAppsVM = new();
    private readonly Mock<ILocalizationService> _mockLocalizationService = new();
    private readonly Mock<IDispatcherService> _mockDispatcher = new();
    private readonly Mock<IThemeService> _mockThemeService = new();

    public ConfigAppSelectionServiceTests()
    {
        _mockDispatcher
            .Setup(d => d.RunOnUIThread(It.IsAny<Action>()))
            .Callback<Action>(action => action());

        _mockLocalizationService
            .Setup(l => l.GetString(It.IsAny<string>()))
            .Returns((string key) => key);

        _mockThemeService
            .Setup(t => t.GetEffectiveTheme())
            .Returns(ElementTheme.Dark);
    }

    private ConfigAppSelectionService CreateService()
    {
        return new ConfigAppSelectionService(
            _mockLogService.Object,
            _mockWindowsAppsVM.Object,
            _mockExternalAppsVM.Object);
    }

    private AppItemViewModel CreateAppItemViewModel(
        string id, string name,
        string[]? appxPackageName = null,
        string? capabilityName = null,
        string? optionalFeatureName = null,
        string[]? winGetPackageId = null)
    {
        var definition = new ItemDefinition
        {
            Id = id,
            Name = name,
            Description = "Test",
            AppxPackageName = appxPackageName,
            CapabilityName = capabilityName,
            OptionalFeatureName = optionalFeatureName,
            WinGetPackageId = winGetPackageId
        };

        return new AppItemViewModel(
            definition,
            _mockLocalizationService.Object,
            _mockDispatcher.Object,
            _mockThemeService.Object);
    }

    // -------------------------------------------------------
    // SelectWindowsAppsFromConfigAsync
    // -------------------------------------------------------

    [Fact]
    public async Task SelectWindowsAppsFromConfigAsync_LoadsItemsIfNotInitialized()
    {
        _mockWindowsAppsVM.Setup(v => v.IsInitialized).Returns(false);
        _mockWindowsAppsVM.Setup(v => v.Items).Returns(new ObservableCollection<AppItemViewModel>());

        var service = CreateService();
        await service.SelectWindowsAppsFromConfigAsync(new ConfigSection());

        _mockWindowsAppsVM.Verify(v => v.LoadItemsAsync(), Times.Once);
    }

    [Fact]
    public async Task SelectWindowsAppsFromConfigAsync_SkipsLoadIfAlreadyInitialized()
    {
        _mockWindowsAppsVM.Setup(v => v.IsInitialized).Returns(true);
        _mockWindowsAppsVM.Setup(v => v.Items).Returns(new ObservableCollection<AppItemViewModel>());

        var service = CreateService();
        await service.SelectWindowsAppsFromConfigAsync(new ConfigSection());

        _mockWindowsAppsVM.Verify(v => v.LoadItemsAsync(), Times.Never);
    }

    [Fact]
    public async Task SelectWindowsAppsFromConfigAsync_ClearsAllSelectionsFirst()
    {
        var app1 = CreateAppItemViewModel("app1", "App 1", appxPackageName: ["Package1"]);
        app1.IsSelected = true;
        var app2 = CreateAppItemViewModel("app2", "App 2", appxPackageName: ["Package2"]);
        app2.IsSelected = true;

        _mockWindowsAppsVM.Setup(v => v.IsInitialized).Returns(true);
        _mockWindowsAppsVM.Setup(v => v.Items)
            .Returns(new ObservableCollection<AppItemViewModel> { app1, app2 });

        var emptyConfig = new ConfigSection();
        var service = CreateService();
        await service.SelectWindowsAppsFromConfigAsync(emptyConfig);

        app1.IsSelected.Should().BeFalse();
        app2.IsSelected.Should().BeFalse();
    }

    [Fact]
    public async Task SelectWindowsAppsFromConfigAsync_MatchesByAppxPackageName()
    {
        var app = CreateAppItemViewModel("app1", "App 1", appxPackageName: ["Microsoft.TestApp"]);

        _mockWindowsAppsVM.Setup(v => v.IsInitialized).Returns(true);
        _mockWindowsAppsVM.Setup(v => v.Items)
            .Returns(new ObservableCollection<AppItemViewModel> { app });

        var configSection = new ConfigSection
        {
            Items = new List<ConfigurationItem>
            {
                new ConfigurationItem
                {
                    Id = "different-id",
                    Name = "Different Name",
                    AppxPackageName = new[] { "Microsoft.TestApp" },
                    IsSelected = true
                }
            }
        };

        var service = CreateService();
        await service.SelectWindowsAppsFromConfigAsync(configSection);

        app.IsSelected.Should().BeTrue();
    }

    [Fact]
    public async Task SelectWindowsAppsFromConfigAsync_MatchesByCapabilityName()
    {
        var app = CreateAppItemViewModel("app1", "App 1", capabilityName: "TestCapability");

        _mockWindowsAppsVM.Setup(v => v.IsInitialized).Returns(true);
        _mockWindowsAppsVM.Setup(v => v.Items)
            .Returns(new ObservableCollection<AppItemViewModel> { app });

        var configSection = new ConfigSection
        {
            Items = new List<ConfigurationItem>
            {
                new ConfigurationItem
                {
                    Id = "other-id",
                    Name = "Other Name",
                    CapabilityName = "TestCapability",
                    IsSelected = true
                }
            }
        };

        var service = CreateService();
        await service.SelectWindowsAppsFromConfigAsync(configSection);

        app.IsSelected.Should().BeTrue();
    }

    [Fact]
    public async Task SelectWindowsAppsFromConfigAsync_MatchesByOptionalFeatureName()
    {
        var app = CreateAppItemViewModel("app1", "App 1", optionalFeatureName: "TestFeature");

        _mockWindowsAppsVM.Setup(v => v.IsInitialized).Returns(true);
        _mockWindowsAppsVM.Setup(v => v.Items)
            .Returns(new ObservableCollection<AppItemViewModel> { app });

        var configSection = new ConfigSection
        {
            Items = new List<ConfigurationItem>
            {
                new ConfigurationItem
                {
                    Id = "other-id",
                    Name = "Other Name",
                    OptionalFeatureName = "TestFeature",
                    IsSelected = true
                }
            }
        };

        var service = CreateService();
        await service.SelectWindowsAppsFromConfigAsync(configSection);

        app.IsSelected.Should().BeTrue();
    }

    [Fact]
    public async Task SelectWindowsAppsFromConfigAsync_AppliesExplicitSelectionsToMatchingIds()
    {
        var included = CreateAppItemViewModel("included", "Installed App 1");
        var excluded = CreateAppItemViewModel("excluded", "Installed App 2");
        var unspecified = CreateAppItemViewModel("unspecified", "Installed App 3");
        excluded.IsSelected = true;

        _mockWindowsAppsVM.Setup(v => v.IsInitialized).Returns(true);
        _mockWindowsAppsVM.Setup(v => v.Items)
            .Returns(new ObservableCollection<AppItemViewModel> { included, excluded, unspecified });

        var section = new ConfigSection
        {
            Items =
            [
                new ConfigurationItem { Id = included.Id, Name = "Config App 1", IsSelected = true },
                new ConfigurationItem { Id = excluded.Id, Name = "Config App 2", IsSelected = false },
                new ConfigurationItem { Id = unspecified.Id, Name = "Config App 3" }
            ]
        };

        await CreateService().SelectWindowsAppsFromConfigAsync(section);

        included.IsSelected.Should().BeTrue();
        excluded.IsSelected.Should().BeFalse();
        unspecified.IsSelected.Should().BeFalse();
    }

    // -------------------------------------------------------
    // ConfirmWindowsAppsRemovalAsync
    // -------------------------------------------------------

    [Fact]
    public async Task ConfirmWindowsAppsRemovalAsync_WhenNoAppsSelected_ReturnsTrueWithSaveScripts()
    {
        _mockWindowsAppsVM.Setup(v => v.Items).Returns(new ObservableCollection<AppItemViewModel>());

        var service = CreateService();
        var (shouldContinue, saveScripts) = await service.ConfirmWindowsAppsRemovalAsync();

        shouldContinue.Should().BeTrue();
        saveScripts.Should().BeTrue();
    }

    [Fact]
    public async Task ConfirmWindowsAppsRemovalAsync_WhenAppsSelected_DelegatesToProvider()
    {
        var app = CreateAppItemViewModel("app1", "App 1");
        app.IsSelected = true;

        _mockWindowsAppsVM.Setup(v => v.Items)
            .Returns(new ObservableCollection<AppItemViewModel> { app });
        _mockWindowsAppsVM
            .Setup(v => v.ShowRemovalSummaryAndConfirm())
            .ReturnsAsync((true, false));

        var service = CreateService();
        var (shouldContinue, saveScripts) = await service.ConfirmWindowsAppsRemovalAsync();

        shouldContinue.Should().BeTrue();
        saveScripts.Should().BeFalse();
        _mockWindowsAppsVM.Verify(v => v.ShowRemovalSummaryAndConfirm(), Times.Once);
    }

    // -------------------------------------------------------
    // ClearWindowsAppsSelectionAsync
    // -------------------------------------------------------

    [Fact]
    public async Task ClearWindowsAppsSelectionAsync_UnselectsAllApps()
    {
        var app1 = CreateAppItemViewModel("app1", "App 1");
        app1.IsSelected = true;
        var app2 = CreateAppItemViewModel("app2", "App 2");
        app2.IsSelected = true;

        _mockWindowsAppsVM.Setup(v => v.Items)
            .Returns(new ObservableCollection<AppItemViewModel> { app1, app2 });

        var service = CreateService();
        await service.ClearWindowsAppsSelectionAsync();

        app1.IsSelected.Should().BeFalse();
        app2.IsSelected.Should().BeFalse();
    }

    // -------------------------------------------------------
    // SelectExternalAppsFromConfigAsync
    // -------------------------------------------------------

    [Fact]
    public async Task SelectExternalAppsFromConfigAsync_LoadsItemsIfNotInitialized()
    {
        _mockExternalAppsVM.Setup(v => v.IsInitialized).Returns(false);
        _mockExternalAppsVM.Setup(v => v.Items).Returns(new ObservableCollection<AppItemViewModel>());

        var service = CreateService();
        await service.SelectExternalAppsFromConfigAsync(new ConfigSection());

        _mockExternalAppsVM.Verify(v => v.LoadItemsAsync(), Times.Once);
    }

    [Fact]
    public async Task SelectExternalAppsFromConfigAsync_MatchesByWinGetPackageId()
    {
        var app = CreateAppItemViewModel("ext1", "External App 1",
            winGetPackageId: new[] { "Publisher.AppName" });

        _mockExternalAppsVM.Setup(v => v.IsInitialized).Returns(true);
        _mockExternalAppsVM.Setup(v => v.Items)
            .Returns(new ObservableCollection<AppItemViewModel> { app });

        var configSection = new ConfigSection
        {
            Items = new List<ConfigurationItem>
            {
                new ConfigurationItem
                {
                    Id = "different-id",
                    Name = "Different Name",
                    WinGetPackageId = "Publisher.AppName",
                    IsSelected = true
                }
            }
        };

        var service = CreateService();
        await service.SelectExternalAppsFromConfigAsync(configSection);

        app.IsSelected.Should().BeTrue();
    }

    [Fact]
    public async Task SelectExternalAppsFromConfigAsync_MatchesById()
    {
        var app = CreateAppItemViewModel("ext1", "External App 1");

        _mockExternalAppsVM.Setup(v => v.IsInitialized).Returns(true);
        _mockExternalAppsVM.Setup(v => v.Items)
            .Returns(new ObservableCollection<AppItemViewModel> { app });

        var configSection = new ConfigSection
        {
            Items = new List<ConfigurationItem>
            {
                new ConfigurationItem { Id = "ext1", Name = "External App", IsSelected = true }
            }
        };

        var service = CreateService();
        await service.SelectExternalAppsFromConfigAsync(configSection);

        app.IsSelected.Should().BeTrue();
    }

    // -------------------------------------------------------
    // ProcessExternalAppsRemovalAsync
    // -------------------------------------------------------

    [Fact]
    public async Task ProcessExternalAppsRemovalAsync_UninstallsOnlyExplicitSelections()
    {
        var items = new ObservableCollection<AppItemViewModel>
        {
            CreateAppItemViewModel("keep", "Keep"),
            CreateAppItemViewModel("remove", "Remove"),
            CreateAppItemViewModel("unspecified", "Unspecified")
        };
        items[0].IsSelected = true;
        _mockExternalAppsVM.SetupGet(provider => provider.IsInitialized).Returns(true);
        _mockExternalAppsVM.SetupGet(provider => provider.Items).Returns(items);
        string?[]? removal = null;
        _mockExternalAppsVM.Setup(provider => provider.UninstallAppsAsync()).Callback(() =>
        {
            removal = items.Where(item => item.IsSelected).Select(item => item.Id).ToArray();
        }).Returns(Task.CompletedTask);

        await CreateService().ProcessExternalAppsRemovalAsync(new ConfigSection
        {
            Items = [new() { Id = "keep", IsSelected = false }, new() { Id = "remove", IsSelected = true }, new() { Id = "unspecified" }]
        });

        Assert.Equal(new[] { "remove" }, removal);
        Assert.False(items[0].IsSelected);
        _mockExternalAppsVM.Verify(provider => provider.UninstallAppsAsync(), Times.Once);
    }

    [Fact]
    public async Task RemoveSelectedExternalAppsAsync_SelectsByIdList()
    {
        var app1 = CreateAppItemViewModel("ext1", "App 1");
        var app2 = CreateAppItemViewModel("ext2", "App 2");

        _mockExternalAppsVM.Setup(v => v.IsInitialized).Returns(true);
        _mockExternalAppsVM.Setup(v => v.Items)
            .Returns(new ObservableCollection<AppItemViewModel> { app1, app2 });

        var service = CreateService();
        await service.RemoveSelectedExternalAppsAsync(new List<string> { "ext1" });

        app1.IsSelected.Should().BeTrue();
        app2.IsSelected.Should().BeFalse();
        _mockExternalAppsVM.Verify(v => v.UninstallAppsAsync(), Times.Once);
    }

    [Fact]
    public async Task RemoveSelectedExternalAppsAsync_WhenNoMatch_DoesNotUninstall()
    {
        var app1 = CreateAppItemViewModel("ext1", "App 1");

        _mockExternalAppsVM.Setup(v => v.IsInitialized).Returns(true);
        _mockExternalAppsVM.Setup(v => v.Items)
            .Returns(new ObservableCollection<AppItemViewModel> { app1 });

        var service = CreateService();
        await service.RemoveSelectedExternalAppsAsync(new List<string> { "nonexistent" });

        app1.IsSelected.Should().BeFalse();
        _mockExternalAppsVM.Verify(v => v.UninstallAppsAsync(), Times.Never);
    }
}
