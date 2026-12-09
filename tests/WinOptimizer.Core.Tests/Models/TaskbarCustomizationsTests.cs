using FluentAssertions;
using Microsoft.Win32;
using WinOptimizer.Core.Features.Common.Constants;
using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Customize.Models;
using Xunit;

namespace WinOptimizer.Core.Tests.Models;

public class TaskbarCustomizationsTests
{
    [Fact]
    public void ShowWidgets_UsesTheCurrentUserTaskbarPreference()
    {
        var widgets = TaskbarCustomizations.GetTaskbarCustomizations()
            .Settings.Single(setting => setting.Id == SettingIds.TaskbarWidgets);

        widgets.InputType.Should().Be(InputType.Toggle);
        widgets.IsWindows11Only.Should().BeTrue();
        var preference = widgets.RegistrySettings.Should().ContainSingle().Subject;
        preference.KeyPath.Should().Be(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        preference.ValueName.Should().Be("TaskbarDa");
        preference.ValueType.Should().Be(RegistryValueKind.DWord);
        preference.EnabledValue.Should().Equal(1, null);
        preference.DisabledValue.Should().Equal(0);
        preference.RecommendedValue.Should().Be(0);
        preference.DefaultValue.Should().Be(1);
        preference.IsGroupPolicy.Should().BeFalse();
    }

    [Fact]
    public void TaskbarClean_DeclaresFavoritesBinaryRegistrySetting_AsAction()
    {
        var clean = TaskbarCustomizations.GetTaskbarCustomizations()
            .Settings.Single(s => s.Id == SettingIds.TaskbarClean);

        clean.InputType.Should().Be(InputType.Action);
        clean.RestartProcess.Should().Be("Explorer");
        clean.RequiresConfirmation.Should().BeTrue();

        var reg = clean.RegistrySettings.Should().ContainSingle().Subject;
        reg.KeyPath.Should().EndWith(@"Explorer\Taskband");
        reg.ValueName.Should().Be("Favorites");
        reg.ValueType.Should().Be(RegistryValueKind.Binary);
        reg.EnabledValue.Should().ContainSingle().Which.Should().BeOfType<byte[]>()
            .Which.Should().BeEmpty();
        reg.RecommendedValue.Should().BeNull();
        reg.DefaultValue.Should().BeNull();
    }
}
