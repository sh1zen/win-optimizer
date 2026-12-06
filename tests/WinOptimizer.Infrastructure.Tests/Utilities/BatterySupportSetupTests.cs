using System.ComponentModel;
using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Utilities;
using Xunit;
using WinOptimizer.Infrastructure.Features.Hardware;
using WinOptimizer.Infrastructure.Features.Hardware.Asus;

namespace WinOptimizer.Infrastructure.Tests.Utilities;

public sealed class BatterySupportSetupTests
{
    [Theory]
    [InlineData("ASUSTeK COMPUTER INC.", "Laptop", "www.asus.com", BatterySupportSetupKind.DriverAndUtility)]
    [InlineData(" Acer ", "Predator", "www.acer.com", BatterySupportSetupKind.DriverAndUtility)]
    [InlineData("Dell Inc.", "Laptop", "www.dell.com", BatterySupportSetupKind.OemUtility)]
    [InlineData("HP", "Laptop", "support.hp.com", BatterySupportSetupKind.Firmware)]
    [InlineData("Hewlett-Packard", "Laptop", "support.hp.com", BatterySupportSetupKind.Firmware)]
    [InlineData("LENOVO", "Laptop", "pcsupport.lenovo.com", BatterySupportSetupKind.DriverAndUtility)]
    [InlineData("Micro-Star International Co., Ltd.", "Laptop", "www.msi.com", BatterySupportSetupKind.OemUtility)]
    [InlineData("MSI", "Laptop", "www.msi.com", BatterySupportSetupKind.OemUtility)]
    [InlineData("Framework", "Laptop 13", "frame.work", BatterySupportSetupKind.DriverAndUtility)]
    [InlineData("Framework Computer Inc.", "Laptop 16", "frame.work", BatterySupportSetupKind.DriverAndUtility)]
    [InlineData("SAMSUNG ELECTRONICS CO., LTD.", "Galaxy Book", "www.samsung.com", BatterySupportSetupKind.OemUtility)]
    [InlineData("LG Electronics", "gram", "www.lg.com", BatterySupportSetupKind.OemUtility)]
    [InlineData("Dynabook Inc.", "Tecra", "support.dynabook.com", BatterySupportSetupKind.OemUtility)]
    [InlineData("TOSHIBA", "Portégé", "support.dynabook.com", BatterySupportSetupKind.OemUtility)]
    [InlineData("Microsoft Corporation", "Surface Laptop", "support.microsoft.com", BatterySupportSetupKind.OemUtility)]
    public void OfficialSetupRoutesDoNotClaimHardwareCapability(string manufacturer, string model, string host, BatterySupportSetupKind kind)
    {
        var catalog = new BatteryModelCatalog([]);
        var setup = Assert.IsType<BatterySupportSetup>(catalog.Resolve(manufacturer, model).Setup);
        Assert.Equal("https", setup.InstallUri.Scheme);
        Assert.Equal(host, setup.InstallUri.Host);
        Assert.Equal("https", setup.HelpUri.Scheme);
        Assert.Equal(kind, setup.Kind);
        Assert.NotEmpty(setup.PackageName);
    }

    [Theory]
    [InlineData("Unknown manufacturer", "Laptop")]
    [InlineData("Microsoft Corporation", "Virtual Machine")]
    public void UnverifiedMachinesHaveNoSuggestedPackage(string manufacturer, string model) =>
        Assert.Null(new BatteryModelCatalog([]).Resolve(manufacturer, model).Setup);

    [Theory]
    [InlineData(2, BatteryControlIssue.InterfaceUnavailable)]
    [InlineData(3, BatteryControlIssue.InterfaceUnavailable)]
    [InlineData(5, BatteryControlIssue.AccessDenied)]
    [InlineData(6, BatteryControlIssue.DetectionFailed)]
    public async Task AsusMissingDriverIsDistinctFromPermissionAndDeviceErrors(int code, BatteryControlIssue expected)
    {
        var device = new ChargeDeviceFake { ReadError = new Win32Exception(code) };
        var state = await Service("ASUSTeK", "Laptop", new AsusBatteryFirmware(device)).ReadAsync();
        Assert.Equal(expected, state.Issue);
        Assert.False(state.CanApply);
        Assert.NotNull(state.Setup);
        Assert.Equal(0, device.Writes);
    }

    [Fact]
    public async Task ExistingDriverWithNoChargeEndpointIsFirmwareUnsupported()
    {
        var device = new ChargeDeviceFake();
        var state = await Service("ASUS", "Laptop", new AsusBatteryFirmware(device)).ReadAsync();
        Assert.Equal(BatteryControlIssue.FirmwareUnsupported, state.Issue);
    }

    [Fact]
    public async Task RecheckDetectsSupportAfterADriverBecomesAvailableWithoutApplyingALimit()
    {
        var device = new ChargeDeviceFake { ReadError = new Win32Exception(2) };
        var service = Service("ASUS", "Laptop", new AsusBatteryFirmware(device));
        Assert.Equal(BatteryControlIssue.InterfaceUnavailable, (await service.ReadAsync()).Issue);
        device.ReadError = null;
        device.Limit = 80;
        var restored = await service.ReadAsync();
        Assert.True(restored.CanApply);
        Assert.Equal(BatteryControlIssue.None, restored.Issue);
        Assert.Equal(80, restored.ActiveLimit);
        Assert.Equal(0, device.Writes);
    }

    [Theory]
    [InlineData("Samsung", "Galaxy Book")]
    public async Task OemAppGuidanceDoesNotInventDirectControl(string manufacturer, string model)
    {
        var service = Service(manufacturer, model);
        var state = await service.ReadAsync();
        Assert.Equal(BatteryControlIssue.NoProvider, state.Issue);
        Assert.NotNull(state.Setup);
        Assert.False(state.CanApply);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80));
    }

    [Fact]
    public async Task ProviderFailurePreservesItsDiagnosticInsteadOfClaimingAMissingDriver()
    {
        var provider = new ProviderFake(BatteryManufacturer.Acer) { ReadError = new UtilityOperationException("Invalid firmware reply.") };
        var state = await Service("Acer", "Laptop", provider).ReadAsync();
        Assert.Equal(BatteryControlIssue.DetectionFailed, state.Issue);
        Assert.Equal("Invalid firmware reply.", state.Diagnostic);
    }

    [Theory]
    [InlineData(BatteryControlIssue.FirmwareLocked)]
    [InlineData(BatteryControlIssue.FirmwareUnsupported)]
    [InlineData(BatteryControlIssue.InterfaceUnavailable)]
    public async Task ProviderIssueSurvivesServiceDiscovery(BatteryControlIssue issue)
    {
        var provider = new ProviderFake(BatteryManufacturer.Dell) { State = new("Dell BIOS WMI", [], null, issue) };
        Assert.Equal(issue, (await Service("Dell", "Laptop", provider).ReadAsync()).Issue);
    }

    /// <summary>Supplies deterministic inventory while exercising the production discovery and mode guard.</summary>
    private static BatteryChargeService Service(string manufacturer, string model, params IBatteryFirmwareProvider[] providers)
    {
        var mode = new Mock<IApplicationModeService>();
        mode.Setup(value => value.BeginSystemOperation()).Returns(Mock.Of<IDisposable>());
        return new(new BatteryInventoryFake(manufacturer, model), new BatteryModelCatalog(providers), mode.Object);
    }

    /// <summary>Models driver availability without opening a device or issuing IOCTLs.</summary>
    private sealed class ChargeDeviceFake : IAsusChargeDevice
    {
        public Exception? ReadError { get; set; }
        public int? Limit { get; set; }
        public int Writes { get; private set; }
        public int? ReadLimit() => ReadError == null ? Limit : throw ReadError;
        public void SetLimit(int percentage) { Writes++; Limit = percentage; }
    }

    /// <summary>Supplies provider outcomes to verify the service's public classification.</summary>
    private sealed class ProviderFake(BatteryManufacturer manufacturer) : IBatteryFirmwareProvider
    {
        public Exception? ReadError { get; init; }
        public FirmwareChargeState State { get; init; } = new("OEM", [], null);
        public BatteryManufacturer Manufacturer => manufacturer;
        public FirmwareChargeState Read() => ReadError == null ? State : throw ReadError;
        public void SetLimit(int percentage, int? resumeThreshold = null) => throw new InvalidOperationException("Unexpected firmware write.");
    }
}

/// <summary>Supplies computer and battery inventory. Rejects unexpected firmware calls.</summary>
internal sealed class BatteryInventoryFake(string manufacturer, string model) : IBatteryWmi
{
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string scope, string query) => (scope, query) switch
    {
        (@"root\cimv2", "SELECT Manufacturer, Model FROM Win32_ComputerSystem") =>
            [new Dictionary<string, object?> { ["Manufacturer"] = manufacturer, ["Model"] = model }],
        (@"root\cimv2", "SELECT EstimatedChargeRemaining FROM Win32_Battery") =>
            [new Dictionary<string, object?> { ["EstimatedChargeRemaining"] = 70 }],
        (@"root\wmi", "SELECT * FROM BatteryStaticData WHERE Active=TRUE" or "SELECT * FROM BatteryFullChargedCapacity WHERE Active=TRUE" or
            "SELECT * FROM BatteryStatus WHERE Active=TRUE" or "SELECT * FROM BatteryCycleCount WHERE Active=TRUE" or
            "SELECT * FROM BatteryTemperature WHERE Active=TRUE") => [],
        _ => throw new InvalidOperationException($"Unexpected query {scope}: {query}")
    };

    public IReadOnlyDictionary<string, object?> Invoke(string scope, string className, string method,
        IReadOnlyDictionary<string, object> arguments, string? resultProperty, string? instanceName = null) =>
        throw new InvalidOperationException("Unexpected hardware method: " + method);

    public IReadOnlyDictionary<string, object?> InvokeWithStringArgument(string scope, string className, string method,
        string argument, string instanceName) => throw new InvalidOperationException("Unexpected positional WMI method.");
}
