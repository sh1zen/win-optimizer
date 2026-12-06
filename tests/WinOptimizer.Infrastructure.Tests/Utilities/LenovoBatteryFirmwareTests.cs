using System.ComponentModel;
using Moq;
using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Utilities;
using Xunit;
using WinOptimizer.Infrastructure.Features.Hardware;
using WinOptimizer.Infrastructure.Features.Hardware.Lenovo;

namespace WinOptimizer.Infrastructure.Tests.Utilities;

public sealed class LenovoBatteryFirmwareTests
{
    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(89, 95, true)]
    public async Task ThinkPadAppliesAndClearsBothThresholds(int start, int stop, bool startFirst)
    {
        var driver = new DriverFake(LenovoChargeEndpoint.PowerManager) { Start = (uint)start, Stop = (uint)stop };
        var service = Service(driver);

        var initial = await service.ReadAsync();
        Assert.Equal([80, 100], initial.SupportedLimits);
        Assert.Equal(stop == 0 ? 100 : stop, initial.ActiveLimit);
        Assert.Empty(driver.Writes);

        var applied = await service.SetLimitAsync(80);
        Assert.Equal(80, applied.ActiveLimit);
        Assert.Equal(75, applied.ActiveResumeThreshold);
        (uint, uint) setStart = (0x222630, 0x14a);
        (uint, uint) setStop = (0x222638, 0x150);
        Assert.Equal([startFirst ? setStart : setStop, startFirst ? setStop : setStart, (0x22261cu, 0x101u)], driver.Writes);

        driver.Writes.Clear();
        var restored = await service.SetLimitAsync(100);
        Assert.Equal(100, restored.ActiveLimit);
        Assert.Null(restored.ActiveResumeThreshold);
        Assert.Equal([(0x222638u, 0x100u), (0x222630u, 0x100u), (0x22261cu, 0u)], driver.Writes);
        Assert.Equal(driver.Opens, driver.Closes);
    }

    [Theory]
    [InlineData(" 82ya0000us ", "Legion Slim 5 16IRH8", false)]
    [InlineData("83DF", "Legion Pro 5 16IRX9", false)]
    [InlineData("83DV", "LOQ 15IRX9", true)]
    [InlineData("83AG", "Legion 9 16IRX8", false)]
    [InlineData("83DE", "Legion Pro 7 16IRX9H", true)]
    [InlineData("83F0", "Legion 5 15IAX10", false)]
    [InlineData("83JG", "LOQ 15AHP10", false)]
    public async Task KnownLenovoConservationModeAppliesAndClearsTheLimit(string model, string version, bool rapid)
    {
        var driver = new DriverFake(LenovoChargeEndpoint.EnergyManagement) { ChargeMode = rapid ? 0x204u : 0x200u };
        var service = Service(driver, model, version);

        var initial = await service.ReadAsync();
        Assert.Equal(100, initial.ActiveLimit);
        Assert.Equal([80, 100], initial.SupportedLimits);
        Assert.Empty(driver.Writes);

        Assert.Equal(80, (await service.SetLimitAsync(80)).ActiveLimit);
        Assert.Equal(rapid ? [(0x831020f8u, 8u), (0x831020f8u, 3u)] : [(0x831020f8u, 3u)], driver.Writes);
        driver.Writes.Clear();
        Assert.Equal(100, (await service.SetLimitAsync(100)).ActiveLimit);
        Assert.Equal([(0x831020f8u, 5u)], driver.Writes);
        Assert.Equal(driver.Opens, driver.Closes);
    }

    [Theory]
    [InlineData("82JW", "Legion 5 15ACH6", 1, "LENOVO")]
    [InlineData("21HD", "ThinkPad T14 Gen 4", 2, "LENOVO")]
    [InlineData("21HD", "ThinkPad T14 Gen 4", 0, "LENOVO")]
    [InlineData("82YA", "Legion Slim 5 16IRH8", 1, "ASUS")]
    public async Task UnsupportedConfigurationsNeverOpenTheDriver(string model, string version, int batteries, string manufacturer)
    {
        var driver = new DriverFake(LenovoChargeEndpoint.PowerManager);
        var service = Service(driver, model, version, batteries, manufacturer);
        var state = await service.ReadAsync();
        Assert.False(state.CanApply);
        if (manufacturer == "LENOVO") Assert.NotNull(state.Setup);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80));
        Assert.Equal(0, driver.Opens);
    }

    [Fact]
    public async Task MissingDriverCanBeDetectedOnRecheckAndAccessDenialRemainsDistinct()
    {
        var driver = new DriverFake(LenovoChargeEndpoint.PowerManager) { Available = false };
        var service = Service(driver);
        Assert.Equal(BatteryControlIssue.InterfaceUnavailable, (await service.ReadAsync()).Issue);
        driver.Available = true;
        driver.OpenError = 5;
        Assert.Equal(BatteryControlIssue.AccessDenied, (await service.ReadAsync()).Issue);
        driver.OpenError = null;
        Assert.True((await service.ReadAsync()).CanApply);
        Assert.Empty(driver.Writes);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(uint.MaxValue)]
    public async Task UnknownEnergyDriverResponseDoesNotEnableWrites(uint response)
    {
        var driver = new DriverFake(LenovoChargeEndpoint.EnergyManagement) { ChargeMode = response };
        var service = Service(driver, "82XV", "LOQ 15IRH8");
        Assert.Equal(BatteryControlIssue.DetectionFailed, (await service.ReadAsync()).Issue);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80));
        Assert.Empty(driver.Writes);
    }

    [Fact]
    public async Task FailedThresholdWriteStopsBeforeEnablingTheMode()
    {
        var driver = new DriverFake(LenovoChargeEndpoint.PowerManager) { RejectedCommand = 0x222630 };
        var service = Service(driver);
        var error = await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80));
        Assert.Contains("rejected the charging request", error.Message);
        Assert.Equal([(0x222638u, 0x150u), (0x222630u, 0x14au)], driver.Writes);
        Assert.Equal(driver.Opens, driver.Closes);
    }

    [Fact]
    public async Task MatchingStopWithoutMatchingStartDoesNotConfirmTheChange()
    {
        var driver = new DriverFake(LenovoChargeEndpoint.PowerManager) { IgnoredCommand = 0x222630 };
        var error = await Assert.ThrowsAsync<UtilityOperationException>(() => Service(driver).SetLimitAsync(80));
        Assert.Contains("did not confirm both charging thresholds", error.Message);
    }

    [Fact]
    public async Task ConservationWriteRequiresMatchingReadback()
    {
        var driver = new DriverFake(LenovoChargeEndpoint.EnergyManagement) { IgnoredCommand = 0x831020f8 };
        var error = await Assert.ThrowsAsync<UtilityOperationException>(() => Service(driver, "82XV", "LOQ 15IRH8").SetLimitAsync(80));
        Assert.Contains("has not confirmed", error.Message);
        Assert.Equal([(0x831020f8u, 3u)], driver.Writes);
    }

    [Fact]
    public async Task LenovoUsesTheExistingModeAndLimitGuards()
    {
        var driver = new DriverFake(LenovoChargeEndpoint.PowerManager);
        var readOnly = Service(driver, mode: WinOptimizerMode.Builder);
        await Assert.ThrowsAsync<InvalidOperationException>(() => readOnly.SetLimitAsync(80));
        Assert.Equal(0, driver.Opens);

        var service = Service(driver);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(70));
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80, 60));
        Assert.Empty(driver.Writes);
    }

    private static BatteryChargeService Service(DriverFake driver, string model = "21HD", string version = "ThinkPad T14 Gen 4",
        int batteries = 1, string manufacturer = "LENOVO", WinOptimizerMode mode = WinOptimizerMode.Normal)
    {
        var wmi = new InventoryFake(model, version, batteries, manufacturer);
        var applicationMode = new Mock<IApplicationModeService>();
        applicationMode.SetupGet(value => value.CurrentMode).Returns(mode);
        applicationMode.Setup(value => value.BeginSystemOperation()).Returns(Mock.Of<IDisposable>());
        return new(wmi, new BatteryModelCatalog([new LenovoBatteryFirmware(wmi, driver)]), applicationMode.Object);
    }

    private sealed class InventoryFake(string model, string version, int batteries, string manufacturer) : IBatteryWmi
    {
        public IReadOnlyDictionary<string, object?> InvokeWithStringArgument(string scope, string className, string method,
            string argument, string instanceName) => throw new InvalidOperationException("Unexpected positional WMI method.");

        public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string scope, string query) => (scope, query) switch
        {
            (@"root\cimv2", "SELECT Manufacturer, Model FROM Win32_ComputerSystem") =>
                [new Dictionary<string, object?> { ["Manufacturer"] = manufacturer, ["Model"] = model }],
            (@"root\cimv2", "SELECT Name, Version FROM Win32_ComputerSystemProduct") =>
                [new Dictionary<string, object?> { ["Name"] = model, ["Version"] = version }],
            (@"root\cimv2", "SELECT EstimatedChargeRemaining FROM Win32_Battery") =>
                Enumerable.Repeat<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?> { ["EstimatedChargeRemaining"] = 67 }, batteries).ToArray(),
            (@"root\cimv2", "SELECT DeviceID FROM Win32_Battery") =>
                Enumerable.Range(1, batteries).Select<int, IReadOnlyDictionary<string, object?>>(id => new Dictionary<string, object?> { ["DeviceID"] = id.ToString() }).ToArray(),
            (@"root\wmi", "SELECT * FROM BatteryStaticData WHERE Active=TRUE" or "SELECT * FROM BatteryFullChargedCapacity WHERE Active=TRUE" or
                "SELECT * FROM BatteryStatus WHERE Active=TRUE" or "SELECT * FROM BatteryCycleCount WHERE Active=TRUE" or
                "SELECT * FROM BatteryTemperature WHERE Active=TRUE") => [],
            _ => throw new InvalidOperationException($"Unexpected query {scope}: {query}")
        };

        public IReadOnlyDictionary<string, object?> Invoke(string scope, string className, string method,
            IReadOnlyDictionary<string, object> arguments, string? resultProperty, string? instanceName = null) =>
            throw new InvalidOperationException("Unexpected WMI invocation.");
    }

    private sealed class DriverFake(LenovoChargeEndpoint expected) : ILenovoChargeDriver, ILenovoChargeSession
    {
        public bool Available { get; set; } = true;
        public int? OpenError { get; set; }
        public uint Start { get; set; }
        public uint Stop { get; set; }
        public uint ChargeMode { get; set; } = 0x200;
        public uint? RejectedCommand { get; init; }
        public uint? IgnoredCommand { get; init; }
        public int Opens { get; private set; }
        public int Closes { get; private set; }
        public List<(uint Code, uint Argument)> Writes { get; } = [];

        public ILenovoChargeSession? Open(LenovoChargeEndpoint endpoint)
        {
            Assert.Equal(expected, endpoint);
            if (OpenError is { } code) throw new Win32Exception(code);
            if (!Available) return null;
            Opens++;
            Assert.Equal(Closes + 1, Opens);
            return this;
        }

        public uint Send(uint controlCode, uint request)
        {
            Assert.Equal(Closes + 1, Opens);
            if ((controlCode, request) == (0x831020f8u, 0xffu)) return ChargeMode;
            if ((controlCode, request) == (0x22262cu, 1u)) return 0x100 | Start;
            if ((controlCode, request) == (0x222634u, 1u)) return 0x100 | Stop;

            Writes.Add((controlCode, request));
            if (controlCode == RejectedCommand) return 0x80000000;
            if (controlCode == IgnoredCommand) return 0;
            switch (controlCode, request)
            {
                case (0x831020f8, 3): ChargeMode |= 0x20; break;
                case (0x831020f8, 5): ChargeMode &= ~0x20u; break;
                case (0x831020f8, 8): ChargeMode &= ~0x04u; break;
                case (0x222630, >= 0x100 and < 0x164): Start = request & 0xff; break;
                case (0x222638, >= 0x100 and < 0x164): Stop = request & 0xff; break;
                case (0x22261c, 0 or 0x101): break;
                default: throw new InvalidOperationException("Unexpected driver request.");
            }
            return 0;
        }

        public void Dispose() => Closes++;
    }
}
