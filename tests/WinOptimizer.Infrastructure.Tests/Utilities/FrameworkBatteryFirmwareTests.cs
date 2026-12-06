using System.ComponentModel;
using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Utilities;
using Xunit;
using WinOptimizer.Infrastructure.Features.Hardware;
using WinOptimizer.Infrastructure.Features.Hardware.Framework;

namespace WinOptimizer.Infrastructure.Tests.Utilities;

public sealed class FrameworkBatteryFirmwareTests
{
    [Fact]
    public async Task CompatibleDriverAppliesBothChoicesAndPreservesTheExistingMinimum()
    {
        var device = new DeviceFake { Limits = (40, 100) };
        var service = Service(device);

        var initial = await service.ReadAsync();
        Assert.Equal([80, 100], initial.SupportedLimits);
        Assert.Empty(device.Writes);
        Assert.Equal(80, (await service.SetLimitAsync(80)).ActiveLimit);
        Assert.Equal(100, (await service.SetLimitAsync(100)).ActiveLimit);
        Assert.Equal([(40, 80), (40, 100)], device.Writes);
    }

    [Fact]
    public async Task ExistingMinimumAboveEightyLeavesOnlyFullChargeAvailable()
    {
        var device = new DeviceFake { Limits = (85, 95) };
        var service = Service(device);
        Assert.Equal([100], (await service.ReadAsync()).SupportedLimits);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80));
        Assert.Empty(device.Writes);
    }

    [Theory]
    [InlineData(2, BatteryControlIssue.InterfaceUnavailable)]
    [InlineData(5, BatteryControlIssue.AccessDenied)]
    [InlineData(null, BatteryControlIssue.FirmwareUnsupported)]
    public async Task MissingDriverAndUnsupportedFirmwareKeepTheirDistinctStatus(int? error, BatteryControlIssue issue)
    {
        var device = new DeviceFake { ReadError = error };
        var service = Service(device);
        var state = await service.ReadAsync();
        Assert.Equal(issue, state.Issue);
        Assert.False(state.CanApply);
        Assert.NotNull(state.Setup);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80));
        Assert.Empty(device.Writes);
    }

    [Theory]
    [InlineData(false, 40)]
    [InlineData(true, 50)]
    public async Task UnexpectedStopOrMinimumReadbackRejectsTheChange(bool acceptMaximum, byte minimum)
    {
        var device = new DeviceFake { Limits = (40, 100), AcceptMaximum = acceptMaximum, ChangedMinimum = minimum };
        var error = await Assert.ThrowsAsync<UtilityOperationException>(() => Service(device).SetLimitAsync(80));
        Assert.Contains("did not confirm both charging limits", error.Message);
        Assert.Single(device.Writes);
    }

    private static BatteryChargeService Service(DeviceFake device)
    {
        var mode = new Mock<IApplicationModeService>();
        mode.Setup(value => value.BeginSystemOperation()).Returns(Mock.Of<IDisposable>());
        return new(new BatteryInventoryFake("Framework", "Laptop 13 (AMD Ryzen 7040Series)"),
            new BatteryModelCatalog([new FrameworkBatteryFirmware(device)]), mode.Object);
    }

    private sealed class DeviceFake : IFrameworkChargeDevice
    {
        public (byte Minimum, byte Maximum)? Limits { get; set; }
        public int? ReadError { get; init; }
        public bool AcceptMaximum { get; init; } = true;
        public byte? ChangedMinimum { get; init; }
        public List<(byte Minimum, byte Maximum)> Writes { get; } = [];

        public (byte Minimum, byte Maximum)? ReadLimits() => ReadError is { } error ? throw new Win32Exception(error) : Limits;

        public void SetLimits(byte minimum, byte maximum)
        {
            Writes.Add((minimum, maximum));
            Limits = (ChangedMinimum ?? minimum, AcceptMaximum ? maximum : Limits!.Value.Maximum);
        }
    }
}
