using System.Text;
using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Utilities;
using Xunit;
using WinOptimizer.Infrastructure.Features.Hardware;
using WinOptimizer.Infrastructure.Features.Hardware.Msi;

namespace WinOptimizer.Infrastructure.Tests.Utilities;

public sealed class MsiBatteryFirmwareTests
{
    [Theory]
    [InlineData("MS-1T91", "Set_AP", 5)]
    [InlineData("MS-17S1", "Set_Data", 1)]
    public async Task SupportedHardwareWritesOnlyItsBatterySettingAndRequiresReadback(string board, string setter, int limitOffset)
    {
        var wmi = new FirmwareFake(board);
        var service = Service(wmi);

        var initial = await service.ReadAsync();
        Assert.Equal([60, 80, 100], initial.SupportedLimits);
        Assert.Equal(100, initial.ActiveLimit);
        Assert.Empty(wmi.Writes);
        Assert.Equal(80, (await service.SetLimitAsync(80)).ActiveLimit);
        Assert.Equal(100, (await service.SetLimitAsync(100)).ActiveLimit);

        Assert.All(wmi.Writes, actual => Assert.Equal(setter, actual.Method));
        Assert.Equal(new byte[] { 0xd0, 0xe4 }, wmi.Writes.Select(write => write.Bytes[limitOffset]));
        foreach (var (_, bytes) in wmi.Writes)
        {
            var expected = new byte[32];
            expected[limitOffset] = bytes[limitOffset];
            if (board == "MS-1T91")
            {
                expected[3] = 0xc6;
                expected[4] = 0x80;
                expected[31] = 0xab;
            }
            else
            {
                expected[0] = 0xd7;
            }
            Assert.Equal(expected, bytes);
        }
    }

    [Theory]
    [InlineData("MS-1234", "17S1IMS1.114", true, 1, BatteryControlIssue.FirmwareUnsupported, 0)]
    [InlineData("MS-17S1", "17S1IMS1.115", true, 1, BatteryControlIssue.FirmwareUnsupported, 2)]
    [InlineData("MS-1T91", "", false, 1, BatteryControlIssue.InterfaceUnavailable, 0)]
    [InlineData("MS-1T91", "", true, 2, BatteryControlIssue.DetectionFailed, 0)]
    public async Task UnsupportedFirmwareAndUnavailableEndpointsCannotWrite(string board, string version,
        bool available, int instances, BatteryControlIssue issue, int calls)
    {
        var wmi = new FirmwareFake(board) { Version = version, Available = available, Instances = instances };
        var service = Service(wmi);

        var state = await service.ReadAsync();
        Assert.Equal(issue, state.Issue);
        Assert.NotNull(state.Setup);
        Assert.False(state.CanApply);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80));
        Assert.Empty(wmi.Writes);
        Assert.Equal(calls, wmi.Calls);
    }

    [Theory]
    [InlineData(0x50, 32, 0x80)]
    [InlineData(0xff, 32, 0x80)]
    [InlineData(0xd0, 6, 0x80)]
    [InlineData(0xd0, 32, 0x00)]
    public async Task MalformedResponsesDoNotAdvertiseSupport(byte charge, int length, byte marker)
    {
        var wmi = new FirmwareFake("MS-1T91") { Charge = charge, ResponseLength = length, ClawMarker = marker };
        var service = Service(wmi);
        Assert.Equal(BatteryControlIssue.DetectionFailed, (await service.ReadAsync()).Issue);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80));
        Assert.Empty(wmi.Writes);
    }

    [Fact]
    public async Task FailedReadbackIsNotReportedAsAnAppliedLimit()
    {
        var wmi = new FirmwareFake("MS-1T91") { Apply = false };
        await Assert.ThrowsAsync<UtilityOperationException>(() => Service(wmi).SetLimitAsync(80));
        Assert.Single(wmi.Writes);
    }

    private static BatteryChargeService Service(FirmwareFake wmi)
    {
        var mode = new Mock<IApplicationModeService>();
        mode.Setup(value => value.BeginSystemOperation()).Returns(Mock.Of<IDisposable>());
        return new(wmi, new BatteryModelCatalog([new MsiBatteryFirmware(wmi)]), mode.Object);
    }

    private sealed class FirmwareFake(string board) : IBatteryWmi
    {
        public IReadOnlyDictionary<string, object?> InvokeWithStringArgument(string scope, string className, string method,
            string argument, string instanceName) => throw new InvalidOperationException("Unexpected positional WMI method.");

        private const string Endpoint = @"ACPI\PNP0C14\0_0";
        public string Version { get; init; } = "17S1IMS1.114 10/16/2025";
        public bool Available { get; init; } = true;
        public int Instances { get; init; } = 1;
        public bool Apply { get; init; } = true;
        public byte Charge { get; set; } = 0xe4;
        public int ResponseLength { get; init; } = 32;
        public byte ClawMarker { get; init; } = 0x80;
        public int Calls { get; private set; }
        public List<(string Method, byte[] Bytes)> Writes { get; } = [];

        public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string scope, string query) => (scope, query) switch
        {
            (@"root\cimv2", "SELECT Manufacturer, Model FROM Win32_ComputerSystem") =>
                [new Dictionary<string, object?> { ["Manufacturer"] = "Micro-Star International Co., Ltd.", ["Model"] = "Test laptop" }],
            (@"root\cimv2", "SELECT EstimatedChargeRemaining FROM Win32_Battery") =>
                [new Dictionary<string, object?> { ["EstimatedChargeRemaining"] = 72 }],
            (@"root\cimv2", "SELECT Product FROM Win32_BaseBoard") => [new Dictionary<string, object?> { ["Product"] = board }],
            (@"root\wmi", "SELECT * FROM MSI_ACPI") => Available
                ? Enumerable.Repeat<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?> { ["InstanceName"] = Endpoint }, Instances).ToArray() : [],
            (@"root\wmi", "SELECT * FROM BatteryStaticData WHERE Active=TRUE" or "SELECT * FROM BatteryFullChargedCapacity WHERE Active=TRUE" or
                "SELECT * FROM BatteryStatus WHERE Active=TRUE" or "SELECT * FROM BatteryCycleCount WHERE Active=TRUE" or
                "SELECT * FROM BatteryTemperature WHERE Active=TRUE") => [],
            _ => throw new InvalidOperationException($"Unexpected query {scope}: {query}")
        };

        public IReadOnlyDictionary<string, object?> Invoke(string scope, string className, string method,
            IReadOnlyDictionary<string, object> arguments, string? resultProperty, string? instanceName = null)
        {
            Calls++;
            Assert.Equal(@"root\wmi", scope);
            Assert.Equal("MSI_ACPI", className);
            Assert.Equal(Endpoint, instanceName);
            Assert.Null(resultProperty);
            var response = new byte[32];
            response[0] = 1;
            if (method == "Get_EC")
            {
                Assert.Empty(arguments);
                Encoding.ASCII.GetBytes(Version, response.AsSpan(2));
                return Output(response);
            }

            var request = Assert.IsType<BatteryWmiBytePackage>(Assert.Single(arguments).Value);
            Assert.Equal("Package_32", request.ClassName);
            Assert.Equal("Bytes", request.PropertyName);
            Assert.Equal(32, request.Bytes.Length);
            switch (method)
            {
                case "Get_AP":
                    Assert.All(request.Bytes, value => Assert.Equal(0, value));
                    response[3] = 0xc6;
                    response[4] = ClawMarker;
                    response[5] = Charge;
                    response[31] = 0xab;
                    break;
                case "Get_Data":
                    Assert.Equal(0xd7, request.Bytes[0]);
                    Assert.All(request.Bytes.Skip(1), value => Assert.Equal(0, value));
                    response[1] = Charge;
                    break;
                case "Set_AP":
                case "Set_Data":
                    Writes.Add((method, request.Bytes));
                    if (Apply) Charge = request.Bytes[method == "Set_AP" ? 5 : 1];
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected WMI method: {method}");
            }
            return Output(response[..ResponseLength]);
        }

        private static Dictionary<string, object?> Output(byte[] bytes) => new()
        {
            ["Data"] = new Dictionary<string, object?> { ["Bytes"] = bytes }
        };
    }
}
