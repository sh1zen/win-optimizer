using System.Buffers.Binary;
using System.ComponentModel;
using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Utilities;
using Xunit;
using WinOptimizer.Infrastructure.Features.Hardware;
using WinOptimizer.Infrastructure.Features.Hardware.Microsoft;

namespace WinOptimizer.Infrastructure.Tests.Utilities;

public sealed class SurfaceBatteryFirmwareTests
{
    [Fact]
    public async Task SwitchesFromAdaptiveToFixed80AndConfirmsTheActualMode()
    {
        var firmware = new DeviceFake();
        var service = Service(firmware);
        var state = await service.ReadAsync();

        Assert.Equal([80], state.SupportedLimits);
        Assert.Null(state.ActiveLimit);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(100));
        Assert.Empty(firmware.Writes);
        Assert.Equal(80, (await service.SetLimitAsync(80)).ActiveLimit);
        Assert.Equal(80, (await service.SetLimitAsync(80)).ActiveLimit);
        var request = Assert.Single(firmware.Writes);
        Assert.Equal(new byte[] { 30, 3, 0, 15, 0, 1, 80 }, request[..7]);
        Assert.Equal(30, request.Length);
        Assert.All(request[7..], value => Assert.Equal(0, value));
    }

    [Theory]
    [InlineData(false, 0, 3u, 7, BatteryControlIssue.InterfaceUnavailable)]
    [InlineData(true, 0, 1u, 7, BatteryControlIssue.FirmwareUnsupported)]
    [InlineData(true, 50, 3u, 7, BatteryControlIssue.FirmwareUnsupported)]
    [InlineData(true, 5, 3u, 7, BatteryControlIssue.AccessDenied)]
    [InlineData(true, 0, 3u, 6, BatteryControlIssue.DetectionFailed)]
    public async Task MissingDeniedAndUnsupportedInterfacesCannotWrite(bool hasPath, int error, uint modes, int responseLength, BatteryControlIssue issue)
    {
        var firmware = new DeviceFake { HasPath = hasPath, Error = error, Modes = modes, ResponseLength = responseLength };
        var service = Service(firmware);

        var state = await service.ReadAsync();
        Assert.Equal(issue, state.Issue);
        Assert.NotNull(state.Setup);
        Assert.False(state.CanApply);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80));
        Assert.Empty(firmware.Writes);
    }

    [Theory]
    [InlineData(0, "has not confirmed")]
    [InlineData(2, "code 2")]
    [InlineData(null, "no charge-mode status")]
    public async Task IgnoredAndRejectedWritesRemainVisible(int? status, string diagnostic)
    {
        var firmware = new DeviceFake { Apply = false, SetStatus = status };
        var error = await Assert.ThrowsAsync<UtilityOperationException>(() => Service(firmware).SetLimitAsync(80));
        Assert.Contains(diagnostic, error.Message);
        Assert.Single(firmware.Writes);
    }

    private static BatteryChargeService Service(DeviceFake firmware)
    {
        var applicationMode = new Mock<IApplicationModeService>();
        applicationMode.Setup(value => value.BeginSystemOperation()).Returns(Mock.Of<IDisposable>());
        return new(new BatteryInventoryFake("Microsoft Corporation", "Surface Pro"),
            new BatteryModelCatalog([new SurfaceBatteryFirmware(firmware)]), applicationMode.Object);
    }

    private sealed class DeviceFake : ISurfaceChargeDevice
    {
        public bool HasPath { get; init; } = true;
        public int Error { get; init; }
        public uint Modes { get; init; } = 3;
        public int ResponseLength { get; init; } = 7;
        public bool Apply { get; init; } = true;
        public int? SetStatus { get; init; } = 0;
        public List<byte[]> Writes { get; } = [];
        private byte _mode;
        private byte _threshold;

        public string? FindPath() => HasPath ? "surface-battery" : null;

        public ReadOnlyMemory<byte> Send(string path, byte[] request)
        {
            Assert.Equal("surface-battery", path);
            if (Error != 0) throw new Win32Exception(Error);
            if (request[3] == 16)
            {
                Assert.Equal(new byte[] { 5, 3, 0, 16, 0 }, request);
                var response = new byte[7];
                BinaryPrimitives.WriteUInt32LittleEndian(response, Modes);
                response[4] = _mode;
                response[6] = _threshold;
                return response.AsMemory(0, ResponseLength);
            }

            Assert.Equal(15, request[3]);
            Writes.Add(request);
            if (Apply)
            {
                _mode = request[5];
                _threshold = request[6];
            }
            return SetStatus is { } status ? new byte[] { (byte)status } : ReadOnlyMemory<byte>.Empty;
        }
    }
}
