using FluentAssertions;
using Microsoft.Win32;
using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Infrastructure.Features.Common.Services;
using Xunit;

namespace WinOptimizer.Infrastructure.Tests.Services;

public class TooltipDataServiceTests
{
    private readonly Mock<IWindowsRegistryService> _mockRegistry = new();
    private readonly Mock<ILogService> _mockLog = new();
    private readonly Mock<IPowerSettingsQueryService> _mockPowerSettings = new();
    private readonly TooltipDataService _service;

    public TooltipDataServiceTests()
    {
        _service = new TooltipDataService(_mockRegistry.Object, _mockLog.Object, _mockPowerSettings.Object);
    }

    private static SettingDefinition CreateSetting(
        string id,
        IReadOnlyList<RegistrySetting>? registrySettings = null,
        IReadOnlyList<ScheduledTaskSetting>? scheduledTaskSettings = null,
        IReadOnlyList<PowerCfgSetting>? powerCfgSettings = null,
        bool disableTooltip = false)
    {
        var setting = new SettingDefinition
        {
            Id = id,
            Name = $"Setting {id}",
            Description = $"Description for {id}",
            DisableTooltip = disableTooltip,
        };

        if (registrySettings != null)
            setting = setting with { RegistrySettings = registrySettings };
        if (scheduledTaskSettings != null)
            setting = setting with { ScheduledTaskSettings = scheduledTaskSettings };
        if (powerCfgSettings != null)
            setting = setting with { PowerCfgSettings = powerCfgSettings };

        return setting;
    }

    private static RegistrySetting CreateRegistrySetting(
        string keyPath = @"HKLM\SOFTWARE\Test",
        string valueName = "TestValue",
        int? binaryByteIndex = null,
        byte? bitMask = null,
        bool applyPerNetworkInterface = false,
        string? compositeStringKey = null) => new()
    {
        KeyPath = keyPath,
        ValueName = valueName,
        ValueType = RegistryValueKind.DWord,
        BinaryByteIndex = binaryByteIndex,
        BitMask = bitMask,
        ApplyPerNetworkInterface = applyPerNetworkInterface,
        CompositeStringKey = compositeStringKey,
        RecommendedValue = null,
        DefaultValue = null,
    };

    [Fact]
    public async Task RefreshTooltipDataAsync_RegistryValueNull_DisplaysNotSet()
    {
        var regSetting = CreateRegistrySetting();
        var setting = CreateSetting("null-val", registrySettings: new[] { regSetting });

        _mockRegistry
            .Setup(r => r.GetValue(regSetting.KeyPath, regSetting.ValueName!))
            .Returns((object?)null);

        var result = await _service.RefreshTooltipDataAsync(setting.Id, setting);
        result.Should().NotBeNull();

        result!.DisplayValue.Should().BeEmpty();
    }

    [Fact]
    public async Task RefreshTooltipDataAsync_SettingWithScheduledTasks_ReturnsTooltipWithTasks()
    {
        var tasks = new[]
        {
            new ScheduledTaskSetting { Id = "task1", TaskPath = @"\Microsoft\Windows\Test", RecommendedState = null, DefaultState = null }
        };
        var setting = CreateSetting("task-setting", scheduledTaskSettings: tasks);

        var result = await _service.RefreshTooltipDataAsync(setting.Id, setting);
        result.Should().NotBeNull();

        result!.ScheduledTaskSettings.Should().HaveCount(1);
        result!.DisplayValue.Should().BeEmpty();
    }

    [Fact]
    public async Task RefreshTooltipDataAsync_SettingWithPowerCfg_ReturnsTooltipWithPowerCfg()
    {
        var powerSettings = new[]
        {
            new PowerCfgSetting { SettingGUIDAlias = "test-guid", RecommendedValueAC = null, RecommendedValueDC = null, DefaultValueAC = null, DefaultValueDC = null }
        };
        var setting = CreateSetting("power-setting", powerCfgSettings: powerSettings);

        var result = await _service.RefreshTooltipDataAsync(setting.Id, setting);
        result.Should().NotBeNull();

        result!.PowerCfgSettings.Should().HaveCount(1);
    }

    // ---------------------------------------------------------------
    // Binary value with byte index
    // ---------------------------------------------------------------

    [Fact]
    public async Task RefreshTooltipDataAsync_BinaryValueWithByteIndex_ReturnsTargetByte()
    {
        var regSetting = CreateRegistrySetting(binaryByteIndex: 2);
        var setting = CreateSetting("binary-setting", registrySettings: new[] { regSetting });

        _mockRegistry
            .Setup(r => r.GetValue(regSetting.KeyPath, regSetting.ValueName!))
            .Returns(new byte[] { 0x00, 0x01, 0xAB, 0xFF });

        var result = await _service.RefreshTooltipDataAsync(setting.Id, setting);
        result.Should().NotBeNull();

        // 0xAB = 171 in decimal
        result!.DisplayValue.Should().Be("171");
    }

    [Fact]
    public async Task RefreshTooltipDataAsync_BinaryValueWithByteIndexAndBitMask_ReturnsOneOrZero()
    {
        var regSetting = CreateRegistrySetting(binaryByteIndex: 0, bitMask: 0x04);
        var setting = CreateSetting("bitmask-setting", registrySettings: new[] { regSetting });

        // byte[0] = 0x07 => 0x07 & 0x04 = 0x04 != 0 => "1"
        _mockRegistry
            .Setup(r => r.GetValue(regSetting.KeyPath, regSetting.ValueName!))
            .Returns(new byte[] { 0x07, 0x00 });

        var result = await _service.RefreshTooltipDataAsync(setting.Id, setting);
        result.Should().NotBeNull();

        result!.DisplayValue.Should().Be("1");
    }

    [Fact]
    public async Task RefreshTooltipDataAsync_BinaryValueWithBitMaskNotSet_ReturnsZero()
    {
        var regSetting = CreateRegistrySetting(binaryByteIndex: 0, bitMask: 0x08);
        var setting = CreateSetting("bitmask-zero", registrySettings: new[] { regSetting });

        // byte[0] = 0x07 => 0x07 & 0x08 = 0 => "0"
        _mockRegistry
            .Setup(r => r.GetValue(regSetting.KeyPath, regSetting.ValueName!))
            .Returns(new byte[] { 0x07, 0x00 });

        var result = await _service.RefreshTooltipDataAsync(setting.Id, setting);
        result.Should().NotBeNull();

        result!.DisplayValue.Should().Be("0");
    }

    [Fact]
    public async Task RefreshTooltipDataAsync_BinaryValueEmptyArray_ReturnsEmpty()
    {
        var regSetting = CreateRegistrySetting(binaryByteIndex: 0);
        var setting = CreateSetting("empty-binary", registrySettings: new[] { regSetting });

        _mockRegistry
            .Setup(r => r.GetValue(regSetting.KeyPath, regSetting.ValueName!))
            .Returns(new byte[] { });

        var result = await _service.RefreshTooltipDataAsync(setting.Id, setting);
        result.Should().NotBeNull();

        result!.DisplayValue.Should().Be("(empty)");
    }

    [Fact]
    public async Task RefreshTooltipDataAsync_BinaryValueNoBinaryByteIndex_ReturnsSpaceJoined()
    {
        var regSetting = CreateRegistrySetting(); // no BinaryByteIndex
        var setting = CreateSetting("raw-binary", registrySettings: new[] { regSetting });

        _mockRegistry
            .Setup(r => r.GetValue(regSetting.KeyPath, regSetting.ValueName!))
            .Returns(new byte[] { 0x0A, 0x0B, 0x0C });

        var result = await _service.RefreshTooltipDataAsync(setting.Id, setting);
        result.Should().NotBeNull();

        result!.DisplayValue.Should().Be("10 11 12");
    }

    // ---------------------------------------------------------------
    // ApplyPerNetworkInterface
    // ---------------------------------------------------------------

    [Fact]
    public async Task RefreshTooltipDataAsync_PerNetworkInterface_ReadsFromFirstSubKey()
    {
        var regSetting = CreateRegistrySetting(
            keyPath: @"HKLM\SYSTEM\Interfaces",
            applyPerNetworkInterface: true);
        var setting = CreateSetting("nic-setting", registrySettings: new[] { regSetting });

        _mockRegistry
            .Setup(r => r.GetSubKeyNames(@"HKLM\SYSTEM\Interfaces"))
            .Returns(new[] { "{GUID-1}", "{GUID-2}" });
        _mockRegistry
            .Setup(r => r.GetValue(@"HKLM\SYSTEM\Interfaces\{GUID-1}", "TestValue"))
            .Returns(1);

        var result = await _service.RefreshTooltipDataAsync(setting.Id, setting);
        result.Should().NotBeNull();

        result!.DisplayValue.Should().Be("1");
    }

    [Fact]
    public async Task RefreshTooltipDataAsync_PerNetworkInterface_NoSubKeys_DisplaysNotSet()
    {
        var regSetting = CreateRegistrySetting(
            keyPath: @"HKLM\SYSTEM\Interfaces",
            applyPerNetworkInterface: true);
        var setting = CreateSetting("nic-empty", registrySettings: new[] { regSetting });

        _mockRegistry
            .Setup(r => r.GetSubKeyNames(@"HKLM\SYSTEM\Interfaces"))
            .Returns(Array.Empty<string>());

        var result = await _service.RefreshTooltipDataAsync(setting.Id, setting);
        result.Should().NotBeNull();

        result!.DisplayValue.Should().BeEmpty();
    }

    [Fact]
    public async Task RefreshTooltipDataAsync_NoRegistrySettings_ReturnsNull()
    {
        var setting = CreateSetting("no-ops");

        var result = await _service.RefreshTooltipDataAsync("no-ops", setting);

        result.Should().BeNull();
    }

    [Fact]
    public async Task RefreshTooltipDataAsync_DisableTooltip_ReturnsNull()
    {
        var regSetting = CreateRegistrySetting();
        var setting = CreateSetting("disabled",
            registrySettings: new[] { regSetting },
            disableTooltip: true);

        var result = await _service.RefreshTooltipDataAsync("disabled", setting);

        result.Should().BeNull();
    }


    [Fact]
    public async Task TooltipMetadata_IsASnapshotWithItsOriginalDefinition()
    {
        var scripts = new List<PowerShellScriptSetting> { new() { Script = "Write-Output 'test'" } };
        var setting = CreateSetting("script") with { PowerShellScripts = scripts };
        var result = await _service.RefreshTooltipDataAsync(setting.Id, setting);

        scripts.Clear();
        result.Should().NotBeNull();
        result!.PowerShellScripts.Should().ContainSingle();
        result.SettingDefinition.Should().BeSameAs(setting);
    }

    [Fact]
    public async Task TooltipMetadata_IsCapturedBeforePowerObservations()
    {
        var scripts = new List<PowerShellScriptSetting> { new() { Script = "Write-Output 'test'" } };
        var power = new PowerCfgSetting
        {
            SettingGuid = "power", RecommendedValueAC = null, RecommendedValueDC = null,
            DefaultValueAC = null, DefaultValueDC = null
        };
        var setting = CreateSetting("power", powerCfgSettings: [power]) with { PowerShellScripts = scripts };
        _mockPowerSettings.Setup(p => p.GetPowerSettingACDCValuesAsync(power))
            .Callback(() => scripts.Clear()).ReturnsAsync((10, 20));

        var result = await _service.RefreshTooltipDataAsync(setting.Id, setting);

        result.Should().NotBeNull();
        result!.PowerShellScripts.Should().ContainSingle();
        result.CurrentPowerValues[power].Should().Be((10, 20));
    }

    // IndividualRegistryValues tracking
    // ---------------------------------------------------------------

    [Fact]
    public async Task RefreshTooltipDataAsync_MultipleRegistrySettings_TracksIndividualValues()
    {
        var reg1 = CreateRegistrySetting(keyPath: @"HKLM\SOFTWARE\A", valueName: "Val1");
        var reg2 = CreateRegistrySetting(keyPath: @"HKLM\SOFTWARE\B", valueName: "Val2");
        var setting = CreateSetting("multi-reg", registrySettings: new[] { reg1, reg2 });

        _mockRegistry.Setup(r => r.GetValue(@"HKLM\SOFTWARE\A", "Val1")).Returns(100);
        _mockRegistry.Setup(r => r.GetValue(@"HKLM\SOFTWARE\B", "Val2")).Returns(200);

        var result = await _service.RefreshTooltipDataAsync(setting.Id, setting);
        result.Should().NotBeNull();

        var data = result!;
        data.IndividualRegistryValues.Should().HaveCount(2);
        data.IndividualRegistryValues[reg1].Should().Be("100");
        data.IndividualRegistryValues[reg2].Should().Be("200");
        // DisplayValue should match the primary (first) registry setting
        data.DisplayValue.Should().Be("100");
    }
}
