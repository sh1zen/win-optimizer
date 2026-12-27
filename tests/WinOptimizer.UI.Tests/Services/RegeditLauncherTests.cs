using FluentAssertions;
using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Common.Utilities;
using Xunit;

namespace WinOptimizer.UI.Tests.Services;

public class RegeditLauncherTests
{
    [Theory]
    [InlineData("HKLM")]
    [InlineData("")]
    [InlineData(@"HKEY_INVALID\SOFTWARE\Test")]
    [InlineData(@"HKLM\SOFTWARE\NonExistentKeyThatShouldNeverExist_12345")]
    public void KeyExists_RejectsInvalidOrMissingKeys(string path)
    {
        var launcher = new RegeditLauncher(Mock.Of<IInteractiveUserService>(), Mock.Of<IProcessExecutor>(), Mock.Of<ILogService>());

        launcher.KeyExists(path).Should().BeFalse();
    }
}
