using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Common.Services;
using WinOptimizer.Infrastructure.Features.Management;
using Xunit;

namespace WinOptimizer.Infrastructure.Tests.Utilities;

/// <summary>Exercises native table layouts and open-file results with owned fixtures.</summary>
public sealed class ProcessPortsAndFilesTests
{
    [Fact]
    public void ProcessSampleReadsTheCurrentExecutablePath()
    {
        var source = new WindowsProcessSource(new WindowsProcessPorts());
        var current = Assert.Single(source.Read().Processes, process => process.Identity.Pid == Environment.ProcessId);
        Assert.Equal(Environment.ProcessPath, current.ImagePath, ignoreCase: true);
    }

    [Fact]
    public void TcpV4ReadsNetworkOrderPortsAndOwningPid()
    {
        var bytes = new byte[28]; Write(bytes, 0, 1); Write(bytes, 4, 5);
        IPAddress.Parse("192.0.2.10").GetAddressBytes().CopyTo(bytes, 8);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(12), 55000);
        IPAddress.Parse("198.51.100.20").GetAddressBytes().CopyTo(bytes, 16);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(20), 443); Write(bytes, 24, 42);
        var port = Assert.Single(WindowsProcessPorts.Parse(bytes, false, true, 42));
        Assert.Equal("192.0.2.10", port.LocalAddress); Assert.Equal(55000, port.LocalPort);
        Assert.Equal("198.51.100.20", port.RemoteAddress); Assert.Equal(443, port.RemotePort); Assert.Equal("Established", port.State);
        Assert.Empty(WindowsProcessPorts.Parse(bytes, false, true, 99));
    }

    [Fact]
    public void TcpV6KeepsScopesAndRemotePorts()
    {
        var bytes = new byte[60]; Write(bytes, 0, 1);
        IPAddress.Parse("fe80::1").GetAddressBytes().CopyTo(bytes, 4); Write(bytes, 20, 7);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(24), 1234);
        IPAddress.Parse("fe80::2").GetAddressBytes().CopyTo(bytes, 28); Write(bytes, 44, 7);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(48), 443); Write(bytes, 52, 5); Write(bytes, 56, 42);
        var port = Assert.Single(WindowsProcessPorts.Parse(bytes, true, true, 42));
        Assert.Equal("fe80::1%7", port.LocalAddress); Assert.Equal("fe80::2%7", port.RemoteAddress); Assert.Equal(443, port.RemotePort);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void UdpBindingsNeverInventARemoteEndpoint(bool ipv6)
    {
        var bytes = new byte[ipv6 ? 32 : 16]; Write(bytes, 0, 1);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(ipv6 ? 24 : 8), 5353);
        Write(bytes, ipv6 ? 28 : 12, 42);
        var port = Assert.Single(WindowsProcessPorts.Parse(bytes, ipv6, false, 42));
        Assert.Equal(5353, port.LocalPort); Assert.Empty(port.RemoteAddress); Assert.Null(port.RemotePort); Assert.Equal("Bound", port.State);
    }

    [Fact]
    public void TruncatedNativeTablesFailBeforeReadingAnInvalidRow()
    {
        Assert.Throws<InvalidDataException>(() => WindowsProcessPorts.Parse([1, 0], false, true, 42));
        Assert.Throws<InvalidDataException>(() => WindowsProcessPorts.Parse([255, 255, 255, 255], true, true, 42));
    }

    [Fact]
    public void EndpointReadRetriesGrowthAndExposesOnlyTheBytesReportedByWindows()
    {
        var bytes = new byte[16];
        Write(bytes, 0, 1);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(8), 5353);
        Write(bytes, 12, 42);
        var offeredSizes = new List<int>();
        uint Query(IntPtr buffer, ref int size)
        {
            offeredSizes.Add(size);
            if (buffer == IntPtr.Zero) { size = 4; return 122; }
            if (size < bytes.Length) { size = 24; return 122; }
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            size = bytes.Length;
            return 0;
        }

        var ports = WindowsProcessPorts.ReadTable(Query, table =>
        {
            Assert.Equal(bytes.Length, table.Length);
            return WindowsProcessPorts.Parse(table, false, false, 42);
        });

        Assert.Equal(new[] { 0, 4, 24 }, offeredSizes);
        Assert.Equal(5353, Assert.Single(ports).LocalPort);
    }

    [Fact]
    public async Task NativeSnapshotReportsAnOpenFileAndRejectsADifferentLifetime()
    {
        var directory = Directory.CreateTempSubdirectory("WinOptimizerOpenFiles-");
        try
        {
            var path = Path.Combine(directory.FullName, "File, test.txt");
            using var stream = File.Open(path, FileMode.CreateNew);
            using var process = Process.GetCurrentProcess();
            var identity = new ProcessIdentity(process.Id, process.StartTime.ToUniversalTime().Ticks);
            var files = new WindowsProcessFiles(new ProcessExecutor(), directory.FullName);

            var result = await files.ReadAsync(identity, default);

            Assert.Equal(identity, result.Identity);
            Assert.Contains(result.Files, file => file.Path.EndsWith(path, StringComparison.OrdinalIgnoreCase));
            var stale = await Assert.ThrowsAsync<UtilityOperationException>(() =>
                files.ReadAsync(identity with { StartedAtUtcTicks = identity.StartedAtUtcTicks - 1 }, default));
            Assert.Contains("changed identity", stale.Message, StringComparison.OrdinalIgnoreCase);
            stream.WriteByte(0x2A);
            Assert.Equal(1, stream.Length);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"Files":[{"Handle":"1A","ObjectType":"File"}],"Diagnostic":""}""")]
    public void InvalidNativeOutputDoesNotReportAnEmptySnapshot(string output) =>
        Assert.Throws<UtilityOperationException>(() => WindowsProcessFiles.ParseSnapshot(output, new(42, 100)));

    [Fact]
    public async Task FileUsageFindsExactFilesAndFolderDescendantsWithoutIncludingSiblingPrefixes()
    {
        var directory = Directory.CreateTempSubdirectory("WinOptimizerFileUsage-");
        try
        {
            var folder = directory.CreateSubdirectory("Reports");
            var sibling = directory.CreateSubdirectory("Reports-old");
            var path = Path.Combine(folder.FullName, "Draft, notes.txt");
            var siblingPath = Path.Combine(sibling.FullName, "Draft, notes.txt");
            using var first = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite);
            using var second = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var other = File.Open(siblingPath, FileMode.CreateNew);
            // Reproduce the self-contained application's assembly names in the worker's working directory.
            foreach (var assembly in new[] { "System.dll", "System.Core.dll" })
                File.Copy(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), assembly),
                    Path.Combine(directory.FullName, assembly));
            var executor = new Mock<IProcessExecutor>();
            executor.Setup(value => value.ExecuteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string executable, string arguments, CancellationToken token) =>
                    ProcessExecutor.ExecuteCapturedAsync(new ProcessStartInfo(executable, arguments)
                    {
                        WorkingDirectory = directory.FullName
                    }, token));
            var files = new WindowsProcessFiles(executor.Object, directory.FullName);

            var exact = await files.FindAsync(path, folder: false, default);
            var exactOwner = Assert.Single(exact.Processes, process => process.Pid == Environment.ProcessId);
            Assert.True(exact.HandlesChecked >= 2);
            Assert.Equal(2, exactOwner.Files.Length);
            Assert.All(exactOwner.Files, file => Assert.Equal(path, file.Path, ignoreCase: true));

            var descendants = await files.FindAsync(folder.FullName, folder: true, default);
            var folderOwner = Assert.Single(descendants.Processes, process => process.Pid == Environment.ProcessId);
            Assert.Equal(exactOwner.StartedAtUtcTicks, folderOwner.StartedAtUtcTicks);
            Assert.Equal(2, folderOwner.Files.Length);
            Assert.All(folderOwner.Files, file => Assert.Equal(path, file.Path, ignoreCase: true));

            var exclusive = await files.FindAsync(siblingPath, folder: false, default);
            var owner = Assert.Single(exclusive.Processes, process => process.Pid == Environment.ProcessId);
            Assert.Equal(siblingPath, Assert.Single(owner.Files).Path, ignoreCase: true);

            other.Dispose();
            var released = await files.FindAsync(siblingPath, folder: false, default);
            Assert.Empty(released.Processes);
            Assert.Equal(0, released.HandlesChecked);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"Processes":[null],"HandlesChecked":1,"UnavailableProcesses":0,"UnavailablePaths":0}""")]
    public void InvalidFileUsageOutputDoesNotReportAnEmptyScan(string output) =>
        Assert.Throws<UtilityOperationException>(() => WindowsProcessFiles.ParseUsage(output));

    [Fact]
    public async Task EndTaskRejectsAnotherLifetimeBeforeEndingTheOwnedTestProcess()
    {
        var executable = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        using var child = Process.Start(new ProcessStartInfo(executable, "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        try
        {
            var mode = new Mock<IApplicationModeService>(MockBehavior.Strict);
            mode.Setup(service => service.BeginNormalModeSystemOperation()).Returns(Mock.Of<IDisposable>());
            var usage = new WindowsFileUsageService(new WindowsProcessFiles(new ProcessExecutor()), mode.Object);
            var identity = new ProcessIdentity(child.Id, child.StartTime.ToUniversalTime().Ticks);
            await Assert.ThrowsAsync<UtilityOperationException>(() => usage.EndTaskAsync(
                identity with { StartedAtUtcTicks = identity.StartedAtUtcTicks - 1 }, default));
            Assert.False(child.HasExited);
            if (child.SessionId == 0)
            {
                await Assert.ThrowsAsync<UtilityOperationException>(() => usage.EndTaskAsync(identity, default));
                Assert.False(child.HasExited);
                return;
            }
            await usage.EndTaskAsync(identity, default);
            Assert.True(child.HasExited);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    private static void Write(byte[] bytes, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
}
