using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Moq;
using Moq.Protected;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Infrastructure.Features.Common.Services;
using Xunit;

namespace WinOptimizer.Infrastructure.Tests.Services;

public class VersionServiceTests
{
    private const string InstallerName = "win-optimizer.Installer.exe";
    private const string ReleaseTag = "v99.12.31";
    private const string ReleaseApiUrl = "https://api.github.com/repos/sh1zen/win-optimizer/releases/latest";
    private const string InstallerUrl = $"https://github.com/sh1zen/win-optimizer/releases/download/{ReleaseTag}/{InstallerName}";

    private readonly Mock<ILogService> _mockLogService = new();
    private readonly Mock<IProcessExecutor> _mockProcessExecutor = new();
    private readonly Mock<IFileSystemService> _mockFileSystemService = new();
    private readonly Mock<HttpMessageHandler> _mockHttpHandler = new();
    private readonly HttpClient _httpClient;
    private readonly VersionService _service;

    public VersionServiceTests()
    {
        _httpClient = new HttpClient(_mockHttpHandler.Object);
        _service = new VersionService(
            _mockLogService.Object,
            _mockProcessExecutor.Object,
            _mockFileSystemService.Object,
            _httpClient);
    }

    #region CheckForUpdateAsync

    [Fact]
    public async Task CheckForUpdateAsync_NewerVersionAvailable_ReturnsUpdateAvailable()
    {
        // Arrange — simulate a GitHub API response with a very new version
        var releaseJson = JsonSerializer.Serialize(new
        {
            tag_name = "v99.12.31",
            html_url = "https://github.com/sh1zen/win-optimizer/releases/tag/v99.12.31",
            published_at = "2099-12-31T00:00:00Z",
            prerelease = false,
            draft = false
        });

        SetupHttpResponse(HttpStatusCode.OK, releaseJson);

        // Act
        var result = await _service.CheckForUpdateAsync(CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.IsUpdateAvailable.Should().BeTrue();
        result.Version.Should().Be("v99.12.31");
    }

    [Fact]
    public async Task CheckForUpdateAsync_SameOrOlderVersion_ReturnsNoUpdate()
    {
        // Arrange — In the test runner, GetCurrentVersion() returns a VersionInfo with
        // ReleaseDate = DateTime.MinValue (because the assembly version "0.0.0" doesn't
        // parse into a valid date). A version whose ReleaseDate is also DateTime.MinValue
        // (or any invalid date tag) will NOT be "newer", so IsUpdateAvailable = false.
        // We use an invalid tag format that VersionInfo.FromTag will reject, yielding default dates.
        var releaseJson = JsonSerializer.Serialize(new
        {
            tag_name = "v0.0.0",
            html_url = "https://github.com/sh1zen/win-optimizer/releases/tag/v0.0.0",
            published_at = "2000-01-01T00:00:00Z"
        });

        SetupHttpResponse(HttpStatusCode.OK, releaseJson);

        // Act
        var result = await _service.CheckForUpdateAsync(CancellationToken.None);

        // Assert — v0.0.0 has month=0 which is an invalid DateTime, so FromTag returns
        // a default VersionInfo. Both current and latest have the same (default) ReleaseDate,
        // so IsNewerThan returns false, and IsUpdateAvailable is false.
        result.Should().NotBeNull();
        result.IsUpdateAvailable.Should().BeFalse();
    }

    [Fact]
    public async Task CheckForUpdateAsync_CancellationRequested_ThrowsOperationCanceledException()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // The handler will throw OperationCanceledException when the token is already cancelled
        _mockHttpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => _service.CheckForUpdateAsync(cts.Token));
    }

    [Fact]
    public async Task CheckForUpdateAsync_HttpErrorPropagatesInsteadOfClaimingNoUpdate()
    {
        // Arrange — simulate a non-transient HTTP error (404)
        SetupHttpResponse(HttpStatusCode.NotFound, "Not Found");

        // Act
        await Assert.ThrowsAsync<HttpRequestException>(() => _service.CheckForUpdateAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData("invalid JSON", typeof(JsonException))]
    [InlineData("{}", typeof(KeyNotFoundException))]
    public async Task InvalidReleaseResponsesPropagateAnError(string response, Type expected)
    {
        SetupHttpResponse(HttpStatusCode.OK, response);
        var error = await Record.ExceptionAsync(() => _service.CheckForUpdateAsync());
        Assert.IsAssignableFrom(expected, error);
    }

    [Theory]
    [InlineData("v99.06.15-beta", false, false)]
    [InlineData("v99.06.15", true, false)]
    [InlineData("v99.06.15", false, true)]
    public async Task CheckForUpdateAsync_UnsupportedRelease_IsNotOffered(string tag, bool prerelease, bool draft)
    {
        SetupHttpResponse(HttpStatusCode.OK, JsonSerializer.Serialize(new
        {
            tag_name = tag,
            html_url = "https://github.com/sh1zen/win-optimizer/releases",
            published_at = "2099-06-15T00:00:00Z",
            prerelease,
            draft
        }));

        var result = await _service.CheckForUpdateAsync(CancellationToken.None);

        result.Version.Should().BeEmpty();
        result.IsUpdateAvailable.Should().BeFalse();
    }

    #endregion

    #region DownloadAndInstallUpdateAsync

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DownloadAndInstallUpdateAsync_StagesInstallerAndReportsProgressWhenLengthIsKnown(bool hasLength)
    {
        var directory = Path.Combine(Path.GetTempPath(), "WinOptimizerStorageTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, InstallerName);
        _mockFileSystemService.Setup(files => files.CombinePath(It.IsAny<string[]>())).Returns(path);
        byte[] payload = await File.ReadAllBytesAsync(Environment.ProcessPath!);
        Array.Resize(ref payload, Math.Max(payload.Length, 512 * 1024));
        SetupInstallerDownload(payload, hasLength: hasLength);
        var progress = new List<int>();
        var reporter = new Mock<IProgress<int>>(MockBehavior.Strict);
        reporter.Setup(value => value.Report(It.IsAny<int>())).Callback<int>(progress.Add);
        try
        {
            await _service.DownloadAndInstallUpdateAsync(CancellationToken.None, reporter.Object);
            (await File.ReadAllBytesAsync(path)).Should().Equal(payload);
            if (hasLength)
            {
                Assert.Equal(0, progress[0]);
                Assert.Equal(100, progress[^1]);
                Assert.Contains(progress, percent => percent is > 0 and < 100);
                Assert.Equal(progress.Distinct().Order(), progress);
            }
            else
            {
                Assert.Empty(progress);
            }
            _mockHttpHandler.Protected().Verify("SendAsync", Times.Once(),
                ItExpr.Is<HttpRequestMessage>(request => request.RequestUri!.AbsoluteUri == ReleaseApiUrl),
                ItExpr.IsAny<CancellationToken>());
            _mockHttpHandler.Protected().Verify("SendAsync", Times.Once(),
                ItExpr.Is<HttpRequestMessage>(request => request.RequestUri!.AbsoluteUri == InstallerUrl),
                ItExpr.IsAny<CancellationToken>());
            _mockFileSystemService.Verify(files => files.CreateDirectory(
                WinOptimizer.Core.Features.Common.Constants.AppDataPaths.Downloads), Times.Once);
            _mockFileSystemService.Verify(files => files.CombinePath(It.Is<string[]>(parts =>
                parts.Length == 2 && parts[0] == WinOptimizer.Core.Features.Common.Constants.AppDataPaths.Downloads &&
                parts[1] == InstallerName)), Times.Once);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("")]
    [InlineData("MZ")]
    public async Task SuccessfulHttpWithInvalidPayloadDoesNotStageOrExposeAnInstaller(string body)
    {
        var directory = Directory.CreateTempSubdirectory("WinOptimizerInstaller");
        try
        {
            var path = Path.Combine(directory.FullName, InstallerName);
            byte[] previous = [1, 2, 3];
            await File.WriteAllBytesAsync(path, previous);
            _mockFileSystemService.Setup(files => files.CombinePath(It.IsAny<string[]>())).Returns(path);
            SetupInstallerDownload(Encoding.UTF8.GetBytes(body));

            var error = await Assert.ThrowsAsync<InvalidDataException>(() => _service.DownloadAndInstallUpdateAsync());
            Assert.Contains("complete Windows installer", error.Message);

            Assert.Equal(previous, await File.ReadAllBytesAsync(path));
            Assert.Single(Directory.GetFiles(directory.FullName));
            Assert.Throws<InvalidOperationException>(_service.LaunchInstallerAndRestart);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task InstallerWithWrongDigestLeavesExistingFileAndNoPendingUpdate()
    {
        var directory = Directory.CreateTempSubdirectory("WinOptimizerInstaller");
        try
        {
            var path = Path.Combine(directory.FullName, InstallerName);
            byte[] previous = [1, 2, 3];
            await File.WriteAllBytesAsync(path, previous);
            _mockFileSystemService.Setup(files => files.CombinePath(It.IsAny<string[]>())).Returns(path);
            byte[] payload = await File.ReadAllBytesAsync(Environment.ProcessPath!);
            SetupInstallerDownload(payload, InstallerDigest(previous));

            var error = await Assert.ThrowsAsync<InvalidDataException>(() => _service.DownloadAndInstallUpdateAsync());

            Assert.Contains("does not match the SHA-256 digest", error.Message);
            Assert.Equal(previous, await File.ReadAllBytesAsync(path));
            Assert.Single(Directory.GetFiles(directory.FullName));
            Assert.Throws<InvalidOperationException>(_service.LaunchInstallerAndRestart);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("[]", "installer asset")]
    [InlineData("[{\"name\":\"win-optimizer.Installer.exe\"}]", "valid SHA-256 digest")]
    [InlineData("[{\"name\":\"win-optimizer.Installer.exe\",\"digest\":\"sha256:abcd\"}]", "valid SHA-256 digest")]
    public async Task MissingOrInvalidDigestPreventsAnInstallerDownload(string assets, string expectedMessage)
    {
        SetupHttpResponse(HttpStatusCode.OK, $$"""{"tag_name":"{{ReleaseTag}}","assets":{{assets}}}""");

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => _service.DownloadAndInstallUpdateAsync());

        Assert.Contains(expectedMessage, error.Message);
        _mockHttpHandler.Protected().Verify("SendAsync", Times.Never(),
            ItExpr.Is<HttpRequestMessage>(request => request.RequestUri!.AbsoluteUri != ReleaseApiUrl),
            ItExpr.IsAny<CancellationToken>());
        _mockFileSystemService.Verify(files => files.CreateDirectory(It.IsAny<string>()), Times.Never);
        Assert.Throws<InvalidOperationException>(_service.LaunchInstallerAndRestart);
    }

    #endregion

    #region BuildInstallerArgs (issue #649 — silent-mode install location)

    [Theory]
    [InlineData(@"D:\win-optimizer", false)]
    [InlineData(@"D:\Windows Tweaks\win-optimizer", false)]
    [InlineData(@"D:\My Portable\win-optimizer\", true)]
    public void BuildInstallerArgs_AlwaysIncludesDirArgPinnedToAppDir(string appDir, bool isPortable)
    {
        // Act
        var args = VersionService.BuildInstallerArgs(appDir, isPortable);

        // Assert — /DIR= must be present, quoted, and equal to the appDir
        // with any trailing path separator stripped. See issue #649: without
        // /DIR=, Inno's silent-install resolution lands {app} at Program Files
        // (regular) or ~\Desktop\win-optimizer (portable) regardless of where the
        // running app actually lives.
        var expectedDirArg = $"/DIR=\"{appDir.TrimEnd('\\', '/')}\"";
        args.Should().Contain(expectedDirArg);
        args.Should().Contain("/SILENT");
        args.Should().Contain("/SUPPRESSMSGBOXES");
    }

    [Fact]
    public void BuildInstallerArgs_Portable_SelectsPortableInstallTaskOnly()
    {
        // Act
        var args = VersionService.BuildInstallerArgs(@"D:\Portable\win-optimizer", isPortable: true);

        // Assert
        args.Should().Contain(@"/MERGETASKS=""portableinstall""");
        args.Should().NotContain("regularinstall");
    }

    [Fact]
    public void BuildInstallerArgs_Regular_SelectsRegularInstallTaskWithShortcuts()
    {
        // Act
        var args = VersionService.BuildInstallerArgs(@"C:\Program Files\win-optimizer", isPortable: false);

        // Assert
        args.Should().Contain(@"/MERGETASKS=""regularinstall\desktopicon,regularinstall\startmenuicon""");
        args.Should().NotContain("portableinstall");
    }

    #endregion

    #region Helpers

    // Use a real PE fixture with deterministic GitHub metadata and fake HTTP responses.
    private void SetupInstallerDownload(byte[] payload, string? digest = null, bool hasLength = true)
    {
        SetupHttpResponse(HttpStatusCode.OK, JsonSerializer.Serialize(new
        {
            tag_name = ReleaseTag,
            assets = new[] { new { name = InstallerName, digest = digest ?? InstallerDigest(payload) } }
        }));
        _mockHttpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.Is<HttpRequestMessage>(request => request.RequestUri!.AbsoluteUri == InstallerUrl),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = hasLength ? new ByteArrayContent(payload) : new UnknownLengthInstallerContent(payload)
            });
    }

    private sealed class UnknownLengthInstallerContent(byte[] payload) : ByteArrayContent(payload)
    {
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static string InstallerDigest(byte[] payload) => $"sha256:{Convert.ToHexStringLower(SHA256.HashData(payload))}";

    private void SetupHttpResponse(HttpStatusCode statusCode, string content)
    {
        _mockHttpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(content)
            });
    }

    #endregion
}
