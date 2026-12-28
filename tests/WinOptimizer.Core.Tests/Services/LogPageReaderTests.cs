using System.Text;
using System.Text.Json;
using WinOptimizer.Core.Features.Common.Services;
using Xunit;

namespace WinOptimizer.Core.Tests.Services;

/// <summary>Exercises real cursor-based streaming without filesystem or provider dependencies.</summary>
public sealed class LogPageReaderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewestPagesCrossBlocksAndUnicodeWithoutRepeatingOrSkipping(bool trailingNewline)
    {
        var values = new[] { "first — 漢字", new string('x', 20000), "embedded\nnewline", "last" };
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("\uFEFF" + string.Join("\r\n", values.Select(value => JsonSerializer.Serialize(value))) + (trailingNewline ? "\r\n" : "")));
        long? cursor = null;
        foreach (var expected in values.Reverse())
        {
            var page = await LogPageReader.ReadNewestAsync(stream, cursor, stream.Length, 1,
                line => JsonSerializer.Deserialize<string>(line)!, CancellationToken.None);
            Assert.Equal(expected, Assert.Single(page.Entries));
            Assert.True(page.NextOffset < (cursor ?? stream.Length));
            cursor = page.NextOffset;
        }
        Assert.Equal(0, cursor);
    }

    [Fact]
    public async Task NewestReadsCountMalformedOversizedAndInvalidUtf8_AndRetainValidRows()
    {
        var content = Encoding.UTF8.GetBytes("\"old\"\ninvalid\n" + new string('x', 1024 * 1024 + 1) + "\n\"new\"\n");
        using var stream = new MemoryStream(content.Concat(new byte[] { 0xff, 0x0a }).ToArray());
        var page = await LogPageReader.ReadNewestAsync(stream, null, stream.Length, 10,
            line => JsonSerializer.Deserialize<string>(line)!, CancellationToken.None);
        Assert.Equal(new[] { "new", "old" }, page.Entries);
        Assert.Equal(3, page.UnreadableEntries);
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task NewestReadsRejectTruncationAndCancellation()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("one\ntwo\n"));
        await Assert.ThrowsAsync<IOException>(() => LogPageReader.ReadNewestAsync(stream, 100, stream.Length, 1, line => line, CancellationToken.None));
        await Assert.ThrowsAsync<EndOfStreamException>(() => LogPageReader.ReadNewestAsync(stream, null, 100, 1, line => line, CancellationToken.None));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LogPageReader.ReadNewestAsync(stream, null, stream.Length, 1, line => line, cancellation.Token));
    }

    [Fact]
    public async Task CursorsLandOnRecordBoundariesAcrossBlocks()
    {
        const int block = 16 * 1024;
        var first = new string('a', block - 1);
        var last = new string('b', block - 2);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(first + "\n\n漢字\r\n" + last + "\n"));
        var secondStart = block + 1L;
        var lastStart = secondStart + Encoding.UTF8.GetByteCount("漢字\r\n");

        var newest = await LogPageReader.ReadNewestAsync(stream, null, stream.Length, 1, text => text, default);
        Assert.Equal(last, Assert.Single(newest.Entries));
        Assert.Equal(lastStart, newest.NextOffset);
        var previous = await LogPageReader.ReadNewestAsync(stream, newest.NextOffset, stream.Length, 1, text => text, default);
        Assert.Equal("漢字", Assert.Single(previous.Entries));
        Assert.Equal(secondStart, previous.NextOffset);
        var oldest = await LogPageReader.ReadNewestAsync(stream, previous.NextOffset, stream.Length, 1, text => text, default);
        Assert.Equal(first, Assert.Single(oldest.Entries));
        Assert.Equal(0, oldest.NextOffset);
    }
}
