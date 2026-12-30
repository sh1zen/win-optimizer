using FluentAssertions;
using Moq;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.Core.Features.SoftwareApps.Interfaces;
using DeskMole.Infrastructure.Features.SoftwareApps.Services.WinGet;
using Xunit;

namespace DeskMole.Infrastructure.Tests.Services;

/// <summary>
/// Checks pre-cancelled WinGet installation.
/// </summary>
public class WinGetBootstrapperTests
{
    private readonly Mock<ILogService> _mockLogService = new();
    private readonly Mock<ILocalizationService> _mockLocalization = new();
    private readonly Mock<IInteractiveUserService> _mockInteractiveUserService = new();
    private readonly Mock<IPowerShellRunner> _mockPowerShellRunner = new();
    private readonly Mock<IFileSystemService> _mockFileSystemService = new();
    private readonly Mock<ITaskProgressService> _mockTaskProgressService = new();
    private readonly WinGetComSession _comSession;
    private readonly WinGetBootstrapper _sut;

    public WinGetBootstrapperTests()
    {
        _comSession = new WinGetComSession(_mockLogService.Object);

        _sut = new WinGetBootstrapper(
            _comSession,
            _mockLogService.Object,
            _mockLocalization.Object,
            _mockInteractiveUserService.Object,
            _mockPowerShellRunner.Object,
            _mockFileSystemService.Object,
            _mockTaskProgressService.Object,
            new System.Net.Http.HttpClient());
    }

    [Fact]
    public async Task InstallWinGetAsync_WhenCancelled_ReturnsFalse()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Act - the method catches OperationCanceledException internally
        var result = await _sut.InstallWinGetAsync(cts.Token);

        // Assert
        result.Should().BeFalse();
    }

}
