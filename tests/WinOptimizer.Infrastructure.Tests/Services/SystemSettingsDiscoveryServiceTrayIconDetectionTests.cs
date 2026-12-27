using FluentAssertions;
using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Customize.Models;
using WinOptimizer.Infrastructure.Features.Common.Services;
using Xunit;

namespace WinOptimizer.Infrastructure.Tests.Services;

public class SystemSettingsDiscoveryServiceTrayIconDetectionTests
{
    private const string TrayKeyPath = @"HKEY_CURRENT_USER\Control Panel\NotifyIconSettings";

    private readonly Mock<IWindowsRegistryService> _registry = new();
    private readonly Mock<ILogService> _log = new();
    private readonly Mock<IPowerSettingsQueryService> _powerQuery = new();
    private readonly Mock<ISpecialDiscoveryRegistry> _discoveryRegistry = new();
    private readonly Mock<IScheduledTaskService> _scheduledTask = new();
    private readonly Mock<ISystemRestoreService> _systemRestore = new();

    private SystemSettingsDiscoveryService NewService()
    {
        _discoveryRegistry.Setup(r => r.All).Returns(Array.Empty<ISpecialSettingHandler>());
        return new SystemSettingsDiscoveryService(
            _registry.Object,
            _log.Object,
            _powerQuery.Object,
            _discoveryRegistry.Object,
            _scheduledTask.Object,
            _systemRestore.Object);
    }

    [Theory]
    [InlineData(new int[] { 1, 1 }, 0)]
    [InlineData(new int[] { 0, 0 }, 1)]
    [InlineData(new int[] { 1, 0 }, 2)]
    [InlineData(new int[] { }, 2)]
    public async Task TraySelectionReflectsPromotedIcons(int[] promoted, int expectedIndex)
    {
        var setting = TaskbarCustomizations.GetTaskbarCustomizations().Settings
            .Single(item => item.Id == "taskbar-system-tray-icons-11");
        var names = Enumerable.Range(0, promoted.Length).Select(i => i.ToString()).ToArray();
        _registry.Setup(r => r.GetSubKeyNames(TrayKeyPath)).Returns(names);
        for (int i = 0; i < names.Length; i++)
        {
            var path = $@"{TrayKeyPath}\{names[i]}";
            _registry.Setup(r => r.GetValue(path, "IsPromoted")).Returns((object)promoted[i]);
        }

        var result = await NewService().GetSettingStatesAsync([setting]);

        result[setting.Id].CurrentValue.Should().Be(expectedIndex);
    }
}
