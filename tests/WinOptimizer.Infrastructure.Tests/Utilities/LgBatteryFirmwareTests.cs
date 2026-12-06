using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Utilities;
using Xunit;
using WinOptimizer.Infrastructure.Features.Hardware;
using WinOptimizer.Infrastructure.Features.Hardware.Lg;

namespace WinOptimizer.Infrastructure.Tests.Utilities;

public sealed class LgBatteryFirmwareTests
{
    [Fact]
    public async Task AppliesAndVerifiesBothThresholdsAtTheBatteryOffset()
    {
        var firmware = new FirmwareFake();
        var service = Service(firmware);

        var state = await service.ReadAsync();
        Assert.Equal([80, 100], state.SupportedLimits);
        Assert.Equal(100, state.ActiveLimit);
        Assert.Equal(80, (await service.SetLimitAsync(80)).ActiveLimit);
        Assert.Equal(100, (await service.SetLimitAsync(100)).ActiveLimit);
        Assert.Equal([80u, 100u], firmware.Writes);
    }

    [Theory]
    [InlineData("ROOT\\LGEX0820\\0000_0", true, 0u, 100, BatteryControlIssue.InterfaceUnavailable)]
    [InlineData(FirmwareFake.Hardware, false, 0u, 100, BatteryControlIssue.InterfaceUnavailable)]
    [InlineData(FirmwareFake.Hardware, true, 0x80000000u, 100, BatteryControlIssue.FirmwareUnsupported)]
    [InlineData(FirmwareFake.Hardware, true, 0u, 85, BatteryControlIssue.FirmwareUnsupported)]
    public async Task UnsupportedFirmwareAndOtherDevicesCannotWrite(string instance, bool active, uint status, int limit, BatteryControlIssue issue)
    {
        var firmware = new FirmwareFake { Instance = instance, Active = active, ReadStatus = status, Limit = (uint)limit };
        var service = Service(firmware);

        var state = await service.ReadAsync();
        Assert.Equal(issue, state.Issue);
        Assert.NotNull(state.Setup);
        Assert.False(state.CanApply);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80));
        Assert.Empty(firmware.Writes);
    }

    [Fact]
    public async Task MultipleActiveEndpointsFailDetection()
    {
        var firmware = new FirmwareFake { HasSecondEndpoint = true };
        var service = Service(firmware);

        Assert.Equal(BatteryControlIssue.DetectionFailed, (await service.ReadAsync()).Issue);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80));
        Assert.Empty(firmware.Writes);
    }

    [Theory]
    [InlineData(0u, "has not confirmed")]
    [InlineData(5u, "0x00000005")]
    public async Task IgnoredAndRejectedWritesRemainVisible(uint status, string diagnostic)
    {
        var firmware = new FirmwareFake { WriteStatus = status, Apply = false };
        var error = await Assert.ThrowsAsync<UtilityOperationException>(() => Service(firmware).SetLimitAsync(80));
        Assert.Contains(diagnostic, error.Message);
        Assert.Equal(80u, Assert.Single(firmware.Writes));
    }

    private static BatteryChargeService Service(FirmwareFake firmware)
    {
        var applicationMode = new Mock<IApplicationModeService>();
        applicationMode.Setup(value => value.BeginSystemOperation()).Returns(Mock.Of<IDisposable>());
        return new(firmware, new BatteryModelCatalog([new LgBatteryFirmware(firmware)]), applicationMode.Object);
    }

    private sealed class FirmwareFake : IBatteryWmi
    {
        public const string Hardware = @"ACPI\LGEX0820\1_0";
        private readonly BatteryInventoryFake _inventory = new("LG Electronics", "gram");
        public string Instance { get; init; } = Hardware;
        public bool Active { get; init; } = true;
        public bool HasSecondEndpoint { get; init; }
        public uint Limit { get; set; } = 100;
        public uint ReadStatus { get; init; }
        public uint WriteStatus { get; init; }
        public bool Apply { get; init; } = true;
        public List<uint> Writes { get; } = [];

        public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string scope, string query)
        {
            if ((scope, query) != (@"root\wmi", "SELECT * FROM Method_ULong2 WHERE Active=TRUE"))
                return _inventory.Query(scope, query);

            var endpoint = new Dictionary<string, object?> { ["Active"] = Active, ["InstanceName"] = Instance };
            return HasSecondEndpoint ? [endpoint, new Dictionary<string, object?>
            {
                ["Active"] = true, ["InstanceName"] = @"ACPI\LGEX0820\2_0"
            }] : [endpoint];
        }

        public IReadOnlyDictionary<string, object?> Invoke(string scope, string className, string method,
            IReadOnlyDictionary<string, object> arguments, string? resultProperty, string? instanceName = null)
        {
            Assert.Equal(@"root\wmi", scope);
            Assert.Equal("Method_ULong2", className);
            Assert.Equal(Hardware, instanceName);
            Assert.Equal(0x10Cu, arguments["InOffset"]);
            if (method == "GetULong")
            {
                Assert.Single(arguments);
                return new Dictionary<string, object?> { ["OutStatus"] = ReadStatus, ["OutData"] = 0x00000100u | Limit };
            }

            Assert.Equal("SetULong", method);
            Assert.Equal(3, arguments.Count);
            Assert.Equal(0u, arguments["Flags"]);
            var limit = Assert.IsType<uint>(arguments["InData"]);
            Writes.Add(limit);
            if (Apply) Limit = limit;
            return new Dictionary<string, object?> { ["OutStatus"] = WriteStatus };
        }

        public IReadOnlyDictionary<string, object?> InvokeWithStringArgument(string scope, string className, string method,
            string argument, string instanceName) => throw new InvalidOperationException("Unexpected positional WMI method.");
    }
}
