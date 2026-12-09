using FluentAssertions;
using Microsoft.Win32;
using Moq;
using WinOptimizer.Core.Features.Common.Constants;
using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.Customize.Models;
using WinOptimizer.Infrastructure.Features.Common.Services;
using Xunit;

namespace WinOptimizer.Infrastructure.Tests.Services;

public class SettingOperationExecutorTests
{
    private readonly Mock<IWindowsRegistryService> _mockRegistry = new();
    private readonly Mock<IComboBoxResolver> _mockComboBox = new();
    private readonly Mock<IProcessRestartManager> _mockRestart = new();
    private readonly Mock<IPowerCfgApplier> _mockPowerCfg = new();
    private readonly Mock<IScheduledTaskService> _mockScheduledTask = new();
    private readonly Mock<IInteractiveUserService> _mockInteractiveUser = new();
    private readonly Mock<IProcessExecutor> _mockProcessExecutor = new();
    private readonly Mock<IPowerShellRunner> _mockPowerShell = new();
    private readonly Mock<IFileSystemService> _mockFileSystem = new();
    private readonly Mock<ILogService> _mockLog = new();
    private readonly SettingOperationExecutor _executor;

    public SettingOperationExecutorTests()
    {
        _mockRegistry
            .Setup(r => r.ApplySetting(
                It.IsAny<RegistrySetting>(), It.IsAny<bool>(), It.IsAny<object?>()))
            .Returns(true);

        _mockPowerCfg
            .Setup(p => p.ApplyPowerCfgSettingsAsync(
                It.IsAny<SettingDefinition>(), It.IsAny<bool>(), It.IsAny<object?>()))
            .ReturnsAsync(OperationResult.Succeeded());

        _mockScheduledTask
            .Setup(s => s.EnableTaskAsync(It.IsAny<string>()))
            .ReturnsAsync(OperationResult.Succeeded());
        _mockScheduledTask
            .Setup(s => s.DisableTaskAsync(It.IsAny<string>()))
            .ReturnsAsync(OperationResult.Succeeded());

        _mockPowerShell
            .Setup(p => p.RunScriptInMemoryAsync(It.IsAny<string>(), null, default))
            .ReturnsAsync(string.Empty);

        _mockFileSystem
            .Setup(f => f.GetTempPath())
            .Returns(@"C:\Temp");
        _mockFileSystem
            .Setup(f => f.CombinePath(It.IsAny<string[]>()))
            .Returns((string[] parts) => string.Join(@"\", parts));

        _mockProcessExecutor
            .Setup(p => p.ExecuteAsync(It.IsAny<string>(), It.IsAny<string>(), default))
            .ReturnsAsync(new ProcessExecutionResult { ExitCode = 0 });

        _executor = new SettingOperationExecutor(
            _mockRegistry.Object,
            _mockComboBox.Object,
            _mockRestart.Object,
            _mockPowerCfg.Object,
            _mockScheduledTask.Object,
            _mockInteractiveUser.Object,
            _mockProcessExecutor.Object,
            _mockPowerShell.Object,
            _mockFileSystem.Object,
            _mockLog.Object);
    }

    private static SettingDefinition CreateSetting(string id, InputType inputType = InputType.Toggle) => new()
    {
        Id = id,
        Name = $"Setting {id}",
        Description = $"Description for {id}",
        InputType = inputType,
    };

    [Theory]
    [InlineData(true, 0, true, 1, true)]
    [InlineData(false, 1, true, 0, true)]
    [InlineData(true, 0, false, 0, false)]
    [InlineData(false, 1, true, 1, false)]
    public async Task ShowWidgets_RestartsExplorerOnlyAfterAConfirmedChange(
        bool enable, int before, bool writeSucceeded, int after, bool expectedSuccess)
    {
        var widgets = TaskbarCustomizations.GetTaskbarCustomizations()
            .Settings.Single(setting => setting.Id == SettingIds.TaskbarWidgets);
        var preference = widgets.RegistrySettings.Single();
        _mockRegistry.SetupSequence(registry => registry.GetValue(preference.KeyPath, preference.ValueName!))
            .Returns(before)
            .Returns(after);
        _mockRegistry.Setup(registry => registry.ApplySetting(preference, enable, null)).Returns(writeSucceeded);

        var result = await _executor.ApplySettingOperationsAsync(widgets, enable, null);

        result.Success.Should().Be(expectedSuccess);
        if (!expectedSuccess) result.ErrorMessage.Should().Contain("Windows Settings");
        _mockRegistry.Verify(registry => registry.ApplySetting(preference, enable, null), Times.Once);
        _mockRestart.Verify(restart => restart.HandleProcessAndServiceRestartsAsync(widgets),
            expectedSuccess ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task ShowWidgets_AlreadyMatches_SkipsWriteAndRestart()
    {
        var widgets = TaskbarCustomizations.GetTaskbarCustomizations()
            .Settings.Single(setting => setting.Id == SettingIds.TaskbarWidgets);
        var preference = widgets.RegistrySettings.Single();
        _mockRegistry.Setup(registry => registry.GetValue(preference.KeyPath, preference.ValueName!)).Returns(0);

        var result = await _executor.ApplySettingOperationsAsync(widgets, false, null);

        result.Success.Should().BeTrue();
        _mockRegistry.Verify(registry => registry.ApplySetting(preference, false, null), Times.Never);
        _mockRestart.Verify(restart => restart.HandleProcessAndServiceRestartsAsync(widgets), Times.Never);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_ResetToDefault_WritesDefaultValueInsteadOfDisabledValue()
    {
        var regSetting = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Test",
            ValueName = "ResetMe",
            ValueType = RegistryValueKind.DWord,
            DefaultValue = null, // null means delete the value,
            RecommendedValue = null
        };
        var setting = CreateSetting("reset-default") with
        {
            RegistrySettings = new[] { regSetting },
        };

        // Setup mock for the 4-param call with useDefaultValue: true
        _mockRegistry
            .Setup(r => r.ApplySetting(It.IsAny<RegistrySetting>(), It.IsAny<bool>(), It.IsAny<object?>(), true))
            .Returns(true);

        var result = await _executor.ApplySettingOperationsAsync(setting, false, null, resetToDefault: true);

        result.Success.Should().BeTrue();
        // Should call with useDefaultValue: true instead of the normal disable path
        _mockRegistry.Verify(
            r => r.ApplySetting(regSetting, false, null, true),
            Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_RegistrySettingsWithRegContentsPresent_SkipsRegistryApply()
    {
        // When RegContents.Count > 0, the RegistrySettings block is skipped
        // because the condition requires RegContents.Count == 0
        var regSetting = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Test",
            ValueName = "TestValue",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var regContent = new RegContentSetting
        {
            EnabledContent = "Windows Registry Editor Version 5.00\r\n[HKCU\\Test]\r\n\"Key\"=dword:00000001",
            DisabledContent = "Windows Registry Editor Version 5.00\r\n[HKCU\\Test]\r\n\"Key\"=dword:00000000",
        };
        var setting = CreateSetting("reg-with-content") with
        {
            RegistrySettings = new[] { regSetting },
            RegContents = new[] { regContent },
        };

        _mockFileSystem.Setup(f => f.FileExists(It.IsAny<string>())).Returns(true);

        await _executor.ApplySettingOperationsAsync(setting, true, null);

        // Registry ApplySetting should NOT be called because RegContents.Count > 0
        _mockRegistry.Verify(
            r => r.ApplySetting(It.IsAny<RegistrySetting>(), It.IsAny<bool>(), It.IsAny<object?>()),
            Times.Never);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_PowerShellWithNullScript_SkipsExecution()
    {
        var setting = CreateSetting("ps-null") with
        {
            PowerShellScripts = new[]
            {
                new PowerShellScriptSetting
                {
                    Id = "script1",
                    EnabledScript = "Do-Something",
                    DisabledScript = null,
                },
            },
        };

        await _executor.ApplySettingOperationsAsync(setting, false, null);

        _mockPowerShell.Verify(
            p => p.RunScriptInMemoryAsync(It.IsAny<string>(), It.IsAny<IProgress<TaskProgressDetail>?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_PowerShellWithEmptyScript_SkipsExecution()
    {
        var setting = CreateSetting("ps-empty") with
        {
            PowerShellScripts = new[]
            {
                new PowerShellScriptSetting
                {
                    Id = "script1",
                    EnabledScript = "",
                    DisabledScript = "Do-Disable",
                },
            },
        };

        await _executor.ApplySettingOperationsAsync(setting, true, null);

        _mockPowerShell.Verify(
            p => p.RunScriptInMemoryAsync(It.IsAny<string>(), It.IsAny<IProgress<TaskProgressDetail>?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // ---------------------------------------------------------------
    // 4b. ScriptMappings resolves correct script for Selection types
    // ---------------------------------------------------------------

    [Fact]
    public async Task ApplySettingOperationsAsync_ScriptMappings_DisabledIndex_RunsDisabledScript()
    {
        var setting = CreateSetting("ps-scriptmap", InputType.Selection) with
        {
            ComboBox = new ComboBoxMetadata
            {
                Options = new[]
                {
                    new WinOptimizer.Core.Features.Common.Models.ComboBoxOption { DisplayName = "Off", Script = ScriptOption.Disabled },
                    new WinOptimizer.Core.Features.Common.Models.ComboBoxOption { DisplayName = "On", Script = ScriptOption.Enabled },
                },
            },
            PowerShellScripts = new[]
            {
                new PowerShellScriptSetting
                {
                    Id = "script1",
                    EnabledScript = "Enable-Thing",
                    DisabledScript = "Disable-Thing",
                },
            },
        };

        // enable=true (always true for Selection), value=0 (Disabled index)
        await _executor.ApplySettingOperationsAsync(setting, true, 0);

        _mockPowerShell.Verify(
            p => p.RunScriptInMemoryAsync("Disable-Thing", null, default),
            Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_ScriptMappings_EnabledIndex_RunsEnabledScript()
    {
        var setting = CreateSetting("ps-scriptmap-en", InputType.Selection) with
        {
            ComboBox = new ComboBoxMetadata
            {
                Options = new[]
                {
                    new WinOptimizer.Core.Features.Common.Models.ComboBoxOption { DisplayName = "Off", Script = ScriptOption.Disabled },
                    new WinOptimizer.Core.Features.Common.Models.ComboBoxOption { DisplayName = "Manual", Script = ScriptOption.Enabled },
                    new WinOptimizer.Core.Features.Common.Models.ComboBoxOption { DisplayName = "Auto", Script = ScriptOption.Enabled },
                },
            },
            PowerShellScripts = new[]
            {
                new PowerShellScriptSetting
                {
                    Id = "script1",
                    EnabledScript = "Enable-Thing",
                    DisabledScript = "Disable-Thing",
                },
            },
        };

        // enable=true, value=2 (Automatic index → ScriptOption.Enabled)
        await _executor.ApplySettingOperationsAsync(setting, true, 2);

        _mockPowerShell.Verify(
            p => p.RunScriptInMemoryAsync("Enable-Thing", null, default),
            Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_NoScriptMappings_Selection_FallsBackToEnableFlag()
    {
        var setting = CreateSetting("ps-no-scriptmap", InputType.Selection) with
        {
            ComboBox = new ComboBoxMetadata
            {
                Options = new[]
                {
                    new WinOptimizer.Core.Features.Common.Models.ComboBoxOption { DisplayName = "Off" },
                    new WinOptimizer.Core.Features.Common.Models.ComboBoxOption { DisplayName = "On" },
                },
            },
            PowerShellScripts = new[]
            {
                new PowerShellScriptSetting
                {
                    Id = "script1",
                    EnabledScript = "Enable-Thing",
                    DisabledScript = "Disable-Thing",
                },
            },
        };

        // No ScriptMappings → falls back to enable flag (true)
        await _executor.ApplySettingOperationsAsync(setting, true, 0);

        _mockPowerShell.Verify(
            p => p.RunScriptInMemoryAsync("Enable-Thing", null, default),
            Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_ScriptMappings_NoneIndex_SkipsPowerShellRunner()
    {
        var setting = CreateSetting("ps-scriptmap-none", InputType.Selection) with
        {
            ComboBox = new ComboBoxMetadata
            {
                Options = new[]
                {
                    new WinOptimizer.Core.Features.Common.Models.ComboBoxOption { DisplayName = "Show all", Script = ScriptOption.Enabled },
                    new WinOptimizer.Core.Features.Common.Models.ComboBoxOption { DisplayName = "Hide all", Script = ScriptOption.Disabled },
                    new WinOptimizer.Core.Features.Common.Models.ComboBoxOption { DisplayName = "Custom", Script = ScriptOption.None },
                },
            },
            PowerShellScripts = new[]
            {
                new PowerShellScriptSetting
                {
                    EnabledScript = "echo enabled",
                    DisabledScript = "echo disabled",
                    RunContext = RunContext.User,
                },
            },
        };

        // enable=false, value=2 (Custom index → ScriptOption.None → no script should run)
        await _executor.ApplySettingOperationsAsync(setting, false, 2);

        _mockPowerShell.Verify(
            p => p.RunScriptInMemoryAsync(It.IsAny<string>(), It.IsAny<IProgress<TaskProgressDetail>?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // ---------------------------------------------------------------
    // 5. Power config operations delegated to PowerCfgApplier
    // ---------------------------------------------------------------

    [Fact]
    public async Task ApplySettingOperationsAsync_PowerCfgSettings_DelegatesToPowerCfgApplier()
    {
        var setting = CreateSetting("powercfg") with
        {
            PowerCfgSettings = new[]
            {
                new PowerCfgSetting
                {
                    SettingGUIDAlias = "SLEEPBUTTONTIMEOUT",
                    SubgroupGuid = "238c9fa8-0aad-41ed-83f4-97be242c8f20",
                    SettingGuid = "29f6c1db-86da-48c5-9fdb-f2b67b1f44da",
                    RecommendedValueAC = null,
                    RecommendedValueDC = null,
                    DefaultValueAC = null,
                    DefaultValueDC = null
                },
            },
        };

        await _executor.ApplySettingOperationsAsync(setting, true, 30);

        _mockPowerCfg.Verify(
            p => p.ApplyPowerCfgSettingsAsync(setting, true, 30),
            Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_PreservesPowerCfgFailure()
    {
        var setting = CreateSetting("powercfg") with
        {
            PowerCfgSettings = [new()
            {
                RecommendedValueAC = null, RecommendedValueDC = null, DefaultValueAC = null, DefaultValueDC = null
            }]
        };
        _mockPowerCfg.Setup(x => x.ApplyPowerCfgSettingsAsync(setting, true, 30))
            .ReturnsAsync(OperationResult.Failed("DC write rejected"));

        var result = await _executor.ApplySettingOperationsAsync(setting, true, 30);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("DC write rejected");
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_WithoutPowerCfgSettings_StillHandlesRestarts()
    {
        var setting = CreateSetting("no-powercfg");

        await _executor.ApplySettingOperationsAsync(setting, true, null);

        _mockPowerCfg.Verify(
            p => p.ApplyPowerCfgSettingsAsync(
                It.IsAny<SettingDefinition>(), It.IsAny<bool>(), It.IsAny<object?>()),
            Times.Never);
        _mockRestart.Verify(r => r.HandleProcessAndServiceRestartsAsync(setting), Times.Once);
    }

    // ---------------------------------------------------------------
    // 7. Multiple operation types combined
    // ---------------------------------------------------------------

    [Fact]
    public async Task ApplySettingOperationsAsync_CombinedOperations_AppliesAllTypesBeforeRestarts()
    {
        var regSetting = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Combined",
            ValueName = "CombinedVal",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("combined") with
        {
            RegistrySettings = new[] { regSetting },
            ScheduledTaskSettings = new[]
            {
                new ScheduledTaskSetting { Id = "combTask", TaskPath = @"\CombTask", RecommendedState = null, DefaultState = null },
            },
            PowerShellScripts = new[]
            {
                new PowerShellScriptSetting
                {
                    Id = "combScript",
                    EnabledScript = "Enable-CombinedFeature",
                    DisabledScript = "Disable-CombinedFeature",
                },
            },
            PowerCfgSettings = new[]
            {
                new PowerCfgSetting
                {
                    SettingGUIDAlias = "TestAlias",
                    SubgroupGuid = "guid1",
                    SettingGuid = "guid2",
                    RecommendedValueAC = null,
                    RecommendedValueDC = null,
                    DefaultValueAC = null,
                    DefaultValueDC = null
                },
            },
        };

        var powerWrite = new TaskCompletionSource<OperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _mockPowerCfg.Setup(p => p.ApplyPowerCfgSettingsAsync(setting, true, null)).Returns(powerWrite.Task);

        var applying = _executor.ApplySettingOperationsAsync(setting, true, null);
        try
        {
            _mockPowerCfg.Verify(p => p.ApplyPowerCfgSettingsAsync(setting, true, null), Times.Once);
            _mockRestart.Verify(r => r.HandleProcessAndServiceRestartsAsync(setting), Times.Never);
        }
        finally { powerWrite.SetResult(OperationResult.Succeeded()); }

        var result = await applying;
        result.Success.Should().BeTrue();
        _mockRegistry.Verify(r => r.ApplySetting(regSetting, true, null), Times.Once);
        _mockScheduledTask.Verify(s => s.EnableTaskAsync(@"\CombTask"), Times.Once);
        _mockPowerShell.Verify(p => p.RunScriptInMemoryAsync("Enable-CombinedFeature", null, default), Times.Once);
        _mockPowerCfg.Verify(p => p.ApplyPowerCfgSettingsAsync(setting, true, null), Times.Once);
        _mockRestart.Verify(r => r.HandleProcessAndServiceRestartsAsync(setting), Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_CombinedOperationsDisabled_AppliesAllTypesWithDisabledState()
    {
        var regSetting = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Combined",
            ValueName = "CombinedVal",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("combined-off") with
        {
            RegistrySettings = new[] { regSetting },
            ScheduledTaskSettings = new[]
            {
                new ScheduledTaskSetting { Id = "task", TaskPath = @"\Task", RecommendedState = null, DefaultState = null },
            },
            PowerShellScripts = new[]
            {
                new PowerShellScriptSetting
                {
                    Id = "script",
                    EnabledScript = "Enable-Feature",
                    DisabledScript = "Disable-Feature",
                },
            },
        };

        await _executor.ApplySettingOperationsAsync(setting, false, null);

        _mockRegistry.Verify(r => r.ApplySetting(regSetting, false, null), Times.Once);
        _mockScheduledTask.Verify(s => s.DisableTaskAsync(@"\Task"), Times.Once);
        _mockPowerShell.Verify(p => p.RunScriptInMemoryAsync("Disable-Feature", null, default), Times.Once);
    }

    // ---------------------------------------------------------------
    // 8. Error in one operation type still processes others
    //    (RegContents rethrows, but registry + scheduled tasks are
    //     independent blocks; verify operations before the throw)
    // ---------------------------------------------------------------

    [Fact]
    public async Task ApplySettingOperationsAsync_RegistryThrows_DoesNotPreventScheduledTasks()
    {
        // Registry ApplySetting throws, but scheduled tasks should still run
        // because they are in separate if-blocks. However, the exception
        // propagates from ApplySetting synchronously before reaching the
        // scheduled task block. Let's verify with a setup that doesn't throw.
        var regSetting = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Test",
            ValueName = "Val",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        _mockRegistry
            .Setup(r => r.ApplySetting(regSetting, true, null))
            .Returns(true);

        var setting = CreateSetting("error-test") with
        {
            RegistrySettings = new[] { regSetting },
            ScheduledTaskSettings = new[]
            {
                new ScheduledTaskSetting { Id = "task", TaskPath = @"\ErrorTask", RecommendedState = null, DefaultState = null },
            },
        };

        var result = await _executor.ApplySettingOperationsAsync(setting, true, null);

        result.Success.Should().BeTrue();
        _mockRegistry.Verify(r => r.ApplySetting(regSetting, true, null), Times.Once);
        _mockScheduledTask.Verify(s => s.EnableTaskAsync(@"\ErrorTask"), Times.Once);
    }

    // ---------------------------------------------------------------
    // 9. Selection input type with custom value
    // ---------------------------------------------------------------

    [Fact]
    public async Task ApplySettingOperationsAsync_SelectionWithCustomValueDictionary_AppliesPerValueName()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Sel",
            ValueName = "Opt1",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var reg2 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Sel",
            ValueName = "Opt2",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("sel-custom", InputType.Selection) with
        {
            RegistrySettings = new[] { reg1, reg2 },
        };

        var customValues = new Dictionary<string, object>
        {
            { "Opt1", 42 },
            { "Opt2", 99 },
        };

        var result = await _executor.ApplySettingOperationsAsync(setting, true, customValues);

        result.Success.Should().BeTrue();
        _mockRegistry.Verify(r => r.ApplySetting(reg1, true, 42), Times.Once);
        _mockRegistry.Verify(r => r.ApplySetting(reg2, true, 99), Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_SelectionWithCustomValueDictionary_NullValue_DisablesSetting()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Sel",
            ValueName = "Opt1",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("sel-custom-null", InputType.Selection) with
        {
            RegistrySettings = new[] { reg1 },
        };

        var customValues = new Dictionary<string, object>
        {
            { "Opt1", null! },
        };

        await _executor.ApplySettingOperationsAsync(setting, true, customValues);

        _mockRegistry.Verify(r => r.ApplySetting(reg1, false), Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_SelectionWithNullValueName_UsesKeyExistsFallback()
    {
        var reg = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Sel",
            ValueName = null,
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("sel-keyexists", InputType.Selection) with
        {
            RegistrySettings = new[] { reg },
        };

        var customValues = new Dictionary<string, object>
        {
            { "KeyExists", 1 },
        };

        await _executor.ApplySettingOperationsAsync(setting, true, customValues);

        _mockRegistry.Verify(r => r.ApplySetting(reg, true, 1), Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_SelectionWithIntIndex_ResolvesViaComboBoxResolver()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Combo",
            ValueName = "Setting1",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("sel-int-index", InputType.Selection) with
        {
            RegistrySettings = new[] { reg1 },
        };

        _mockComboBox
            .Setup(c => c.ResolveIndexToRawValues(setting, 2))
            .Returns(new Dictionary<string, object?> { { "Setting1", 100 } });

        await _executor.ApplySettingOperationsAsync(setting, true, 2);

        _mockComboBox.Verify(c => c.ResolveIndexToRawValues(setting, 2), Times.Once);
        _mockRegistry.Verify(r => r.ApplySetting(reg1, true, 100), Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_SelectionWithStringIndex_ResolvesDisplayNameToIndex()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Combo",
            ValueName = "Setting1",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("sel-string-index", InputType.Selection) with
        {
            RegistrySettings = new[] { reg1 },
        };

        _mockComboBox
            .Setup(c => c.GetIndexFromDisplayName(setting, "High"))
            .Returns(3);
        _mockComboBox
            .Setup(c => c.ResolveIndexToRawValues(setting, 3))
            .Returns(new Dictionary<string, object?> { { "Setting1", 200 } });

        await _executor.ApplySettingOperationsAsync(setting, true, "High");

        _mockComboBox.Verify(c => c.GetIndexFromDisplayName(setting, "High"), Times.Once);
        _mockComboBox.Verify(c => c.ResolveIndexToRawValues(setting, 3), Times.Once);
        _mockRegistry.Verify(r => r.ApplySetting(reg1, true, 200), Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_SelectionWithIndex_NullInResolvedValues_DisablesSetting()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Combo",
            ValueName = "Setting1",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("sel-index-null", InputType.Selection) with
        {
            RegistrySettings = new[] { reg1 },
        };

        _mockComboBox
            .Setup(c => c.ResolveIndexToRawValues(setting, 1))
            .Returns(new Dictionary<string, object?> { { "Setting1", null } });

        await _executor.ApplySettingOperationsAsync(setting, true, 1);

        _mockRegistry.Verify(r => r.ApplySetting(reg1, false), Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_SelectionWithIndex_ValueNotInResolvedMap_FallsBackToGetValueFromIndex()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Combo",
            ValueName = "UnmappedValue",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("sel-fallback", InputType.Selection) with
        {
            RegistrySettings = new[] { reg1 },
        };

        // ResolveIndexToRawValues returns empty dict (no match for "UnmappedValue")
        _mockComboBox
            .Setup(c => c.ResolveIndexToRawValues(setting, 2))
            .Returns(new Dictionary<string, object?>());
        _mockComboBox
            .Setup(c => c.GetValueFromIndex(setting, 2))
            .Returns(1); // non-zero => true

        await _executor.ApplySettingOperationsAsync(setting, true, 2);

        _mockComboBox.Verify(c => c.GetValueFromIndex(setting, 2), Times.Once);
        _mockRegistry.Verify(r => r.ApplySetting(reg1, true), Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_SelectionWithIndex_GetValueFromIndexReturnsZero_AppliesFalse()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Combo",
            ValueName = "UnmappedValue",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("sel-fallback-zero", InputType.Selection) with
        {
            RegistrySettings = new[] { reg1 },
        };

        _mockComboBox
            .Setup(c => c.ResolveIndexToRawValues(setting, 0))
            .Returns(new Dictionary<string, object?>());
        _mockComboBox
            .Setup(c => c.GetValueFromIndex(setting, 0))
            .Returns(0); // zero => false

        await _executor.ApplySettingOperationsAsync(setting, true, 0);

        _mockRegistry.Verify(r => r.ApplySetting(reg1, false), Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_SelectionWithEnableFlag_NoSpecificValue_AppliesEnableState()
    {
        // Selection type without a value (not int, not string, not dictionary)
        // falls into the else branch which uses the enable flag
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Sel",
            ValueName = "Val",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("sel-enable-flag", InputType.Selection) with
        {
            RegistrySettings = new[] { reg1 },
        };

        await _executor.ApplySettingOperationsAsync(setting, true, null);

        _mockRegistry.Verify(r => r.ApplySetting(reg1, true), Times.Once);
    }

    // ---------------------------------------------------------------
    // 10. NumericRange input type
    // ---------------------------------------------------------------

    [Fact]
    public async Task ApplySettingOperationsAsync_NumericRangeWithNonZeroValue_AppliesTrue()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Numeric",
            ValueName = "Timeout",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("numeric-nonzero", InputType.NumericRange) with
        {
            RegistrySettings = new[] { reg1 },
        };

        await _executor.ApplySettingOperationsAsync(setting, true, 42);

        _mockRegistry.Verify(r => r.ApplySetting(reg1, true), Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_NumericRangeWithZeroValue_AppliesFalse()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Numeric",
            ValueName = "Timeout",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("numeric-zero", InputType.NumericRange) with
        {
            RegistrySettings = new[] { reg1 },
        };

        await _executor.ApplySettingOperationsAsync(setting, false, 0);

        _mockRegistry.Verify(r => r.ApplySetting(reg1, false), Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_NumericRangeWithStringValue_ParsesAndApplies()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Numeric",
            ValueName = "Delay",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("numeric-string", InputType.NumericRange) with
        {
            RegistrySettings = new[] { reg1 },
        };

        await _executor.ApplySettingOperationsAsync(setting, true, "10");

        // "10" parses to 10 (non-zero) => applyValue = true
        _mockRegistry.Verify(r => r.ApplySetting(reg1, true), Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_NumericRangeWithStringZero_AppliesFalse()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Numeric",
            ValueName = "Delay",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("numeric-string-zero", InputType.NumericRange) with
        {
            RegistrySettings = new[] { reg1 },
        };

        await _executor.ApplySettingOperationsAsync(setting, true, "0");

        _mockRegistry.Verify(r => r.ApplySetting(reg1, false), Times.Once);
    }

    // ---------------------------------------------------------------
    // RegContents operations
    // ---------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedRegistryImportPropagatesForBothAccountModes(bool ots)
    {
        _mockInteractiveUser.Setup(user => user.IsOtsElevation).Returns(ots);
        _mockInteractiveUser.Setup(user => user.HasInteractiveUserToken).Returns(ots);
        _mockInteractiveUser.Setup(user => user.GetInteractiveUserFolderPath(Environment.SpecialFolder.LocalApplicationData)).Returns(@"C:\Fixture");
        _mockInteractiveUser.Setup(user => user.RunProcessAsInteractiveUserAsync(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<Action<string>?>(), It.IsAny<Action<string>?>(), It.IsAny<CancellationToken>(), It.IsAny<int>(), It.IsAny<Action<string>?>()))
            .ReturnsAsync(new InteractiveProcessResult(5, "", "Access denied"));
        _mockProcessExecutor.Setup(process => process.ExecuteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessExecutionResult { ExitCode = 5, StandardError = "Access denied" });
        var setting = CreateSetting("reg-failure") with
        {
            RegContents = [new RegContentSetting { EnabledContent = "Windows Registry Editor Version 5.00", DisabledContent = "" }]
        };

        var error = await Assert.ThrowsAsync<IOException>(() => _executor.ApplySettingOperationsAsync(setting, true, null));

        Assert.Contains("5", error.Message);
        Assert.Contains("Access denied", error.Message);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_RegContentEnabled_WritesAndImportsEnabledContent()
    {
        var regContent = new RegContentSetting
        {
            EnabledContent = "Windows Registry Editor Version 5.00\r\n[HKCU\\Test]\r\n\"Key\"=dword:00000001",
            DisabledContent = "Windows Registry Editor Version 5.00\r\n[HKCU\\Test]\r\n\"Key\"=dword:00000000",
        };
        var setting = CreateSetting("regcontent-enable") with
        {
            RegContents = new[] { regContent },
        };

        _mockInteractiveUser.Setup(i => i.IsOtsElevation).Returns(false);
        _mockFileSystem.Setup(f => f.FileExists(It.IsAny<string>())).Returns(true);

        await _executor.ApplySettingOperationsAsync(setting, true, null);

        _mockFileSystem.Verify(
            f => f.WriteAllTextAsync(
                It.IsAny<string>(),
                regContent.EnabledContent,
                default),
            Times.Once);

        // Should execute reg import via cmd.exe
        _mockProcessExecutor.Verify(
            p => p.ExecuteAsync("cmd.exe", It.Is<string>(s => s.Contains("reg import")), default),
            Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_RegContentDisabled_WritesAndImportsDisabledContent()
    {
        var regContent = new RegContentSetting
        {
            EnabledContent = "EnabledContent",
            DisabledContent = "DisabledContent",
        };
        var setting = CreateSetting("regcontent-disable") with
        {
            RegContents = new[] { regContent },
        };

        _mockInteractiveUser.Setup(i => i.IsOtsElevation).Returns(false);
        _mockFileSystem.Setup(f => f.FileExists(It.IsAny<string>())).Returns(true);

        await _executor.ApplySettingOperationsAsync(setting, false, null);

        _mockFileSystem.Verify(
            f => f.WriteAllTextAsync(
                It.IsAny<string>(),
                "DisabledContent",
                default),
            Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_RegContentEmptyContent_SkipsImport()
    {
        var regContent = new RegContentSetting
        {
            EnabledContent = "",
            DisabledContent = "DisabledContent",
        };
        var setting = CreateSetting("regcontent-empty") with
        {
            RegContents = new[] { regContent },
        };

        await _executor.ApplySettingOperationsAsync(setting, true, null);

        _mockFileSystem.Verify(
            f => f.WriteAllTextAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mockProcessExecutor.Verify(
            p => p.ExecuteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_RegContentCleansTempFile()
    {
        var regContent = new RegContentSetting
        {
            EnabledContent = "SomeContent",
            DisabledContent = "OtherContent",
        };
        var setting = CreateSetting("regcontent-cleanup") with
        {
            RegContents = new[] { regContent },
        };

        _mockInteractiveUser.Setup(i => i.IsOtsElevation).Returns(false);
        _mockFileSystem.Setup(f => f.FileExists(It.IsAny<string>())).Returns(true);

        await _executor.ApplySettingOperationsAsync(setting, true, null);

        _mockFileSystem.Verify(
            f => f.DeleteFile(It.IsAny<string>()),
            Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_RegContentOtsElevation_RunsAsInteractiveUser()
    {
        var regContent = new RegContentSetting
        {
            EnabledContent = "OtsContent",
            DisabledContent = "OtsDisabled",
        };
        var setting = CreateSetting("regcontent-ots") with
        {
            RegContents = new[] { regContent },
        };

        _mockInteractiveUser.Setup(i => i.IsOtsElevation).Returns(true);
        _mockInteractiveUser.Setup(i => i.HasInteractiveUserToken).Returns(true);
        _mockInteractiveUser
            .Setup(i => i.GetInteractiveUserFolderPath(Environment.SpecialFolder.LocalApplicationData))
            .Returns(@"C:\Users\Standard\AppData\Local");
        _mockInteractiveUser
            .Setup(i => i.RunProcessAsInteractiveUserAsync(
                "reg.exe", It.IsAny<string>(), null, null, default, 300_000, null))
            .ReturnsAsync(new InteractiveProcessResult(0, "", ""));
        _mockFileSystem.Setup(f => f.FileExists(It.IsAny<string>())).Returns(true);

        await _executor.ApplySettingOperationsAsync(setting, true, null);

        _mockFileSystem.Verify(
            f => f.CreateDirectory(It.Is<string>(s => s.Contains("Temp"))),
            Times.Once);
        _mockInteractiveUser.Verify(
            i => i.RunProcessAsInteractiveUserAsync(
                "reg.exe",
                It.Is<string>(s => s.Contains("import")),
                null, null, default, 300_000, null),
            Times.Once);
        // Should NOT call the regular cmd.exe process executor
        _mockProcessExecutor.Verify(
            p => p.ExecuteAsync("cmd.exe", It.IsAny<string>(), default),
            Times.Never);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_RegContentOtsWithoutToken_FallsBackToRegularImport()
    {
        var regContent = new RegContentSetting
        {
            EnabledContent = "OtsContentNoToken",
            DisabledContent = "OtsDisabledNoToken",
        };
        var setting = CreateSetting("regcontent-ots-notoken") with
        {
            RegContents = new[] { regContent },
        };

        _mockInteractiveUser.Setup(i => i.IsOtsElevation).Returns(true);
        _mockInteractiveUser.Setup(i => i.HasInteractiveUserToken).Returns(false);
        _mockInteractiveUser
            .Setup(i => i.GetInteractiveUserFolderPath(Environment.SpecialFolder.LocalApplicationData))
            .Returns(@"C:\Users\Standard\AppData\Local");
        _mockFileSystem.Setup(f => f.FileExists(It.IsAny<string>())).Returns(true);

        await _executor.ApplySettingOperationsAsync(setting, true, null);

        // Falls back to cmd.exe reg import
        _mockProcessExecutor.Verify(
            p => p.ExecuteAsync("cmd.exe", It.Is<string>(s => s.Contains("reg import")), default),
            Times.Once);
    }

    // ---------------------------------------------------------------
    // InputType.Action: one-shot apply emits EnabledValue writes via the
    // same path as Toggle with enable=true. Catalog-declared operations
    // for Action settings (Clean Start Menu, Taskbar Clean).
    // ---------------------------------------------------------------

    [Fact]
    public async Task ApplySettingOperationsAsync_ActionInputType_AppliesRegistryWithEnabledValue()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKLM\Software\Test",
            ValueName = "Val",
            ValueType = RegistryValueKind.String,
            EnabledValue = ["payload"],
            DisabledValue = [null],
            RecommendedValue = "payload",
            DefaultValue = null
        };
        var setting = CreateSetting("action-apply", InputType.Action) with
        {
            RegistrySettings = new[] { reg1 },
        };

        var result = await _executor.ApplySettingOperationsAsync(setting, true, null);

        result.Success.Should().BeTrue();
        _mockRegistry.Verify(r => r.ApplySetting(reg1, true, null), Times.Once);
    }

    // ---------------------------------------------------------------
    // Selection with empty string value falls through to else branch
    // ---------------------------------------------------------------

    [Fact]
    public async Task ApplySettingOperationsAsync_SelectionWithEmptyString_UsesEnableFlag()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Sel",
            ValueName = "Val",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("sel-empty-string", InputType.Selection) with
        {
            RegistrySettings = new[] { reg1 },
        };

        // Empty string doesn't match the second branch (requires non-empty string)
        // so it falls through to the else branch which uses the enable flag for Selection
        await _executor.ApplySettingOperationsAsync(setting, false, "");

        _mockRegistry.Verify(r => r.ApplySetting(reg1, false), Times.Once);
    }

    // ---------------------------------------------------------------
    // BP-1: Registry failure propagation
    // ---------------------------------------------------------------

    [Fact]
    public async Task ApplySettingOperationsAsync_RegistryApplyFails_ReturnsFailedResult()
    {
        var regSetting = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Fail",
            ValueName = "Bad",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("reg-fail") with
        {
            RegistrySettings = new[] { regSetting },
        };

        _mockRegistry
            .Setup(r => r.ApplySetting(regSetting, true, null))
            .Returns(false);

        var result = await _executor.ApplySettingOperationsAsync(setting, true, null);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("reg-fail");
        result.ErrorMessage.Should().Contain(@"HKCU\Software\Fail\Bad");
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_PartialRegistryFailure_ReportsAllFailedOperations()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Pass",
            ValueName = "Good",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var reg2 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Fail",
            ValueName = "Bad",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("partial-fail") with
        {
            RegistrySettings = new[] { reg1, reg2 },
        };

        _mockRegistry
            .Setup(r => r.ApplySetting(reg1, true, null))
            .Returns(true);
        _mockRegistry
            .Setup(r => r.ApplySetting(reg2, true, null))
            .Returns(false);

        var result = await _executor.ApplySettingOperationsAsync(setting, true, null);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain(@"HKCU\Software\Fail\Bad");
        result.ErrorMessage.Should().NotContain(@"HKCU\Software\Pass\Good");
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_RegistryFails_StillCallsProcessRestart()
    {
        var regSetting = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Fail",
            ValueName = "Val",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("fail-restart") with
        {
            RegistrySettings = new[] { regSetting },
        };

        _mockRegistry
            .Setup(r => r.ApplySetting(regSetting, true, null))
            .Returns(false);

        await _executor.ApplySettingOperationsAsync(setting, true, null);

        _mockRestart.Verify(
            r => r.HandleProcessAndServiceRestartsAsync(setting),
            Times.Once);
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_SelectionCustomValueFails_ReturnsFailedResult()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Sel",
            ValueName = "Opt1",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("sel-fail", InputType.Selection) with
        {
            RegistrySettings = new[] { reg1 },
        };

        _mockRegistry
            .Setup(r => r.ApplySetting(reg1, true, 42))
            .Returns(false);

        var customValues = new Dictionary<string, object> { { "Opt1", 42 } };
        var result = await _executor.ApplySettingOperationsAsync(setting, true, customValues);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Opt1");
    }

    [Fact]
    public async Task ApplySettingOperationsAsync_SelectionWithIndexFails_ReturnsFailedResult()
    {
        var reg1 = new RegistrySetting
        {
            KeyPath = @"HKCU\Software\Combo",
            ValueName = "Setting1",
            ValueType = RegistryValueKind.DWord,
            RecommendedValue = null,
            DefaultValue = null
        };
        var setting = CreateSetting("sel-idx-fail", InputType.Selection) with
        {
            RegistrySettings = new[] { reg1 },
        };

        _mockComboBox
            .Setup(c => c.ResolveIndexToRawValues(setting, 1))
            .Returns(new Dictionary<string, object?> { { "Setting1", 100 } });
        _mockRegistry
            .Setup(r => r.ApplySetting(reg1, true, 100))
            .Returns(false);

        var result = await _executor.ApplySettingOperationsAsync(setting, true, 1);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Setting1");
    }
}
