using Microsoft.Extensions.DependencyInjection;
using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Extensions.DI;
using WinOptimizer.Infrastructure.Features.Utilities;
using Xunit;
using WinOptimizer.Infrastructure.Features.Hardware;
using WinOptimizer.Infrastructure.Features.Hardware.Acer;
using WinOptimizer.Infrastructure.Features.Hardware.Asus;
using WinOptimizer.Infrastructure.Features.Hardware.Dell;
using WinOptimizer.Infrastructure.Features.Hardware.Dynabook;
using WinOptimizer.Infrastructure.Features.Hardware.Framework;
using WinOptimizer.Infrastructure.Features.Hardware.Hp;
using WinOptimizer.Infrastructure.Features.Hardware.Lenovo;
using WinOptimizer.Infrastructure.Features.Hardware.Lg;
using WinOptimizer.Infrastructure.Features.Hardware.Microsoft;
using WinOptimizer.Infrastructure.Features.Hardware.Msi;

namespace WinOptimizer.Infrastructure.Tests.Utilities;

public sealed class UtilityCompositionTests
{
    [Fact]
    public void ProductionRegistrationsConstructAllToolsWithoutStartingOperations()
    {
        var user = new Mock<IInteractiveUserService>(MockBehavior.Strict);
        var mode = new Mock<IApplicationModeService>(MockBehavior.Strict);
        var services = new ServiceCollection();
        services.AddInfrastructureServices();
        services.AddSingleton(user.Object);
        services.AddSingleton(mode.Object);
        using var provider = services.BuildServiceProvider();
        Assert.IsType<EnvironmentEditorService>(provider.GetRequiredService<IEnvironmentEditorService>());
        Assert.IsType<WindowsEnvironmentVariableStore>(provider.GetRequiredService<IEnvironmentVariableStore>());
        Assert.IsType<HostsEditorService>(provider.GetRequiredService<IHostsEditorService>());
        Assert.IsType<BatteryChargeService>(provider.GetRequiredService<IBatteryChargeService>());
        Assert.IsType<ConnectionService>(provider.GetRequiredService<IConnectionService>());
        Assert.IsType<SavedWifiService>(provider.GetRequiredService<ISavedWifiService>());
        Assert.IsType<WindowsSavedWifi>(provider.GetRequiredService<ISavedWifiSource>());
        Assert.IsType<WindowsConnectionAdapters>(provider.GetRequiredService<IConnectionAdapterSource>());
        Assert.IsType<WindowsConnectionHistory>(provider.GetRequiredService<IConnectionHistorySource>());
        Assert.IsType<LenovoChargeDriver>(provider.GetRequiredService<ILenovoChargeDriver>());
        Assert.IsType<FrameworkChargeDevice>(provider.GetRequiredService<IFrameworkChargeDevice>());
        Assert.IsType<SurfaceChargeDevice>(provider.GetRequiredService<ISurfaceChargeDevice>());
        Assert.IsType<ConnectionTrafficService>(provider.GetRequiredService<IConnectionTrafficService>());
        Assert.IsType<ConnectionHistoryCache>(provider.GetRequiredService<IConnectionHistoryCache>());
        Assert.Collection(provider.GetServices<IBatteryFirmwareProvider>(),
            item => Assert.IsType<DellBatteryFirmware>(item), item => Assert.IsType<HpBatteryFirmware>(item),
            item => Assert.IsType<AsusBatteryFirmware>(item), item => Assert.IsType<AcerBatteryFirmware>(item),
            item => Assert.IsType<LenovoBatteryFirmware>(item), item => Assert.IsType<MsiBatteryFirmware>(item),
            item => Assert.IsType<FrameworkBatteryFirmware>(item), item => Assert.IsType<LgBatteryFirmware>(item),
            item => Assert.IsType<SurfaceBatteryFirmware>(item), item => Assert.IsType<DynabookBatteryFirmware>(item));
        user.VerifyNoOtherCalls(); mode.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("ASUSTeK COMPUTER INC.", "Laptop", typeof(AsusBatteryFirmware), true)]
    [InlineData(" Acer ", "Predator", typeof(AcerBatteryFirmware), true)]
    [InlineData("Dell Inc.", "Laptop", typeof(DellBatteryFirmware), true)]
    [InlineData("Hewlett-Packard", "Laptop", typeof(HpBatteryFirmware), true)]
    [InlineData(" HP ", "Laptop", null, true)]
    [InlineData("Lenovo", "ThinkPad", typeof(LenovoBatteryFirmware), true)]
    [InlineData("Micro-Star International", "Claw", typeof(MsiBatteryFirmware), true)]
    [InlineData("Framework Computer Inc.", "Laptop 16", typeof(FrameworkBatteryFirmware), true)]
    [InlineData("LG Electronics", "gram", typeof(LgBatteryFirmware), true)]
    [InlineData("TOSHIBA", "Portégé", typeof(DynabookBatteryFirmware), true)]
    [InlineData("Microsoft Corporation", "Surface Laptop", typeof(SurfaceBatteryFirmware), true)]
    [InlineData("Microsoft Corporation", "Virtual Machine", typeof(SurfaceBatteryFirmware), false)]
    [InlineData("Samsung Electronics", "Galaxy Book", null, true)]
    [InlineData("Unknown", "Laptop", null, false)]
    public void CatalogResolvesTheRegisteredProviderAndSetupIndependently(string manufacturer, string model,
        Type? providerType, bool hasSetup)
    {
        var services = new ServiceCollection();
        services.AddInfrastructureServices();
        using var provider = services.BuildServiceProvider();
        var (firmware, setup) = provider.GetRequiredService<BatteryModelCatalog>().Resolve(manufacturer, model);
        Assert.Equal(providerType, firmware?.GetType());
        Assert.Equal(hasSetup, setup != null);
    }
}
