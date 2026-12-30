using FluentAssertions;
using Moq;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.UI.Features.Common.Utilities;
using Xunit;

namespace DeskMole.UI.Tests.Services;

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
