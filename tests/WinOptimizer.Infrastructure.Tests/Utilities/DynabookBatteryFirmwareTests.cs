using Moq;
using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Utilities;
using Xunit;
using WinOptimizer.Infrastructure.Features.Hardware;
using WinOptimizer.Infrastructure.Features.Hardware.Dynabook;

namespace WinOptimizer.Infrastructure.Tests.Utilities;

public sealed class DynabookBatteryFirmwareTests
{
    [Theory]
    [InlineData("Dynabook Inc.", "Disabled", "Enabled", "ecoChargeMode,Disable,Enable")]
    [InlineData("TOSHIBA", "Disable", "Enable", "ecoChargeMode,Enable,Disable")]
    public async Task AppliesAndVerifiesTheFirmwareAdvertisedEcoMode(string manufacturer, string before, string after, string choices)
    {
        var firmware = new FirmwareFake(manufacturer)
        {
            Current = $"ecoChargeMode,RW,{before}",
            Enabled = after,
            Choices = choices
        };
        var service = Service(firmware);

        var initial = await service.ReadAsync();
        Assert.Equal([80], initial.SupportedLimits);
        Assert.Null(initial.ActiveLimit);
        Assert.Empty(firmware.Writes);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(100));
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80, 75));
        Assert.Empty(firmware.Writes);

        Assert.Equal(80, (await service.SetLimitAsync(80)).ActiveLimit);
        Assert.Equal(80, (await service.SetLimitAsync(80)).ActiveLimit);
        Assert.Equal("ecoChargeMode,Enable;", Assert.Single(firmware.Writes));
    }

    [Theory]
    [InlineData(null, "ecoChargeMode,Disable,Enable", true, BatteryControlIssue.InterfaceUnavailable)]
    [InlineData("ChargeMode,RW,Auto", "ChargeMode,70%,80%,100%", true, BatteryControlIssue.FirmwareUnsupported)]
    [InlineData("ecoChargeMode,RW,Disabled", "ecoChargeMode,Enable,Disable,Auto", true, BatteryControlIssue.FirmwareUnsupported)]
    [InlineData("ecoChargeMode,RW,Disabled", "ecoChargeMode,Enable,Disable", false, BatteryControlIssue.InterfaceUnavailable)]
    [InlineData("ecoChargeMode,RO,Enabled", "ecoChargeMode,Enable,Disable", true, BatteryControlIssue.FirmwareLocked)]
    [InlineData("ecoChargeMode,RW,Unknown", "ecoChargeMode,Enable,Disable", true, BatteryControlIssue.DetectionFailed)]
    public async Task MissingLockedAndDifferentBiosSettingsCannotWrite(string? current, string choices, bool hasEndpoint, BatteryControlIssue issue)
    {
        var firmware = new FirmwareFake("Dynabook") { Current = current, Choices = choices, HasEndpoint = hasEndpoint };
        var service = Service(firmware);

        var state = await service.ReadAsync();
        Assert.Equal(issue, state.Issue);
        Assert.NotNull(state.Setup);
        Assert.Empty(state.SupportedLimits);
        Assert.False(state.CanApply);
        await Assert.ThrowsAsync<UtilityOperationException>(() => service.SetLimitAsync(80));
        Assert.Empty(firmware.Writes);
    }

    [Fact]
    public async Task AnAcknowledgedWriteWithoutChangedReadbackIsReportedAsUnconfirmed()
    {
        var firmware = new FirmwareFake("Dynabook") { Apply = false };
        var error = await Assert.ThrowsAsync<UtilityOperationException>(() => Service(firmware).SetLimitAsync(80));
        Assert.Contains("has not confirmed", error.Message);
        Assert.Single(firmware.Writes);
    }

    [Theory]
    [InlineData(0, -2147217405, "80041003")]
    [InlineData(0, "2147749986", "80041062")]
    [InlineData(5, 0, "00000005")]
    [InlineData(0, "unexpected", "no usable charge-limit status")]
    public async Task FirmwareRejectionsAndInvalidOutParametersRemainVisible(int returnValue, object status, string diagnostic)
    {
        var firmware = new FirmwareFake("Dynabook") { Apply = false, Return = returnValue, Status = status };
        var error = await Assert.ThrowsAsync<UtilityOperationException>(() => Service(firmware).SetLimitAsync(80));
        Assert.Contains(diagnostic, error.Message);
        Assert.Single(firmware.Writes);
    }

    [Fact]
    public async Task TestModeBlocksTheFirmwareWrite()
    {
        var firmware = new FirmwareFake("Toshiba");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(firmware, WinOptimizerMode.Builder).SetLimitAsync(80));
        Assert.Empty(firmware.Writes);
    }

    private static BatteryChargeService Service(FirmwareFake firmware, WinOptimizerMode mode = WinOptimizerMode.Normal)
    {
        var applicationMode = new Mock<IApplicationModeService>();
        applicationMode.Setup(value => value.BeginSystemOperation()).Returns(Mock.Of<IDisposable>());
        applicationMode.SetupGet(value => value.CurrentMode).Returns(mode);
        return new(firmware, new BatteryModelCatalog([new DynabookBatteryFirmware(firmware)]), applicationMode.Object);
    }

    private sealed class FirmwareFake(string manufacturer) : IBatteryWmi
    {
        private readonly BatteryInventoryFake _inventory = new(manufacturer, "Portégé");
        public string? Current { get; set; } = "ecoChargeMode,RW,Disabled";
        public string Enabled { get; init; } = "Enabled";
        public string Choices { get; init; } = "ecoChargeMode,Disable,Enable";
        public bool HasEndpoint { get; init; } = true;
        public bool Apply { get; init; } = true;
        public int Return { get; init; }
        public object Status { get; init; } = 0u;
        public List<string> Writes { get; } = [];

        public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string scope, string query) => (scope, query) switch
        {
            (@"root\wmi", "SELECT * FROM QueryBiosSettings") => Current == null ? [] :
                [new Dictionary<string, object?> { ["CurrentSetting"] = Current }],
            (@"root\wmi", "SELECT * FROM QueryBiosSettingsParameter") =>
                [new Dictionary<string, object?> { ["ItemInformation"] = Choices }],
            (@"root\wmi", "SELECT * FROM BiosSetting") => HasEndpoint ?
                [new Dictionary<string, object?> { ["InstanceName"] = @"ACPI\PNP0C14\0_0" }] : [],
            _ => _inventory.Query(scope, query)
        };

        public IReadOnlyDictionary<string, object?> InvokeWithStringArgument(string scope, string className, string method,
            string argument, string instanceName)
        {
            Assert.Equal(@"root\wmi", scope);
            Assert.Equal("BiosSetting", className);
            Assert.Equal("SetBiosSetting", method);
            Assert.Equal(@"ACPI\PNP0C14\0_0", instanceName);
            Writes.Add(argument);
            if (Apply) Current = $"ecoChargeMode,RW,{Enabled}";
            return new Dictionary<string, object?> { ["ReturnValue"] = Return, ["OutParam"] = Status };
        }

        public IReadOnlyDictionary<string, object?> Invoke(string scope, string className, string method,
            IReadOnlyDictionary<string, object> arguments, string? resultProperty, string? instanceName = null) =>
            throw new InvalidOperationException("Unexpected named WMI method.");
    }
}
