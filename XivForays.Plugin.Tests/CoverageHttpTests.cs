using System.Diagnostics;
using System.Net;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;
using Xunit;

namespace XivForays.Plugin.Tests;

public class CoverageHttpTests
{
    /// <summary>A body of unannounced length: some bytes, then the end or nothing any more.</summary>
    private sealed class Body(long bytes, bool stalls) : Stream
    {
        public long Read_ { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Read_ < bytes)
            {
                var n = (int)Math.Min(buffer.Length, bytes - Read_);
                Read_ += n;
                return n;
            }
            if (stalls) await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class Server(Stream body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
    }

    private static Task<CoverageResponse> Get(Body body, CancellationToken stop = default)
    {
        var fetcher = new HttpCoverageFetcher("1", new Server(body), TimeSpan.FromMilliseconds(200));
        return fetcher.Get("https://example.invalid/coverage.json", null, null, stop).WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task AServerThatStopsInTheMiddleIsGivenUp()
    {
        var answer = await Get(new Body(1000, stalls: true));
        Assert.Equal((0, null), (answer.Status, answer.Body)); // like no connection: the feed tries again
    }

    [Fact]
    public async Task ABodyOfUnannouncedLengthStopsAtTheLimit()
    {
        var body = new Body(10L * CoverageParser.MaxBytes, stalls: false);
        var answer = await Get(body);
        Assert.Equal((413, null), (answer.Status, answer.Body));
        Assert.InRange(body.Read_, CoverageParser.MaxBytes, CoverageParser.MaxBytes + 1_000_000);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100_000)]
    [InlineData(CoverageParser.MaxBytes)]
    public async Task ABodyUpToTheLimitArrivesWhole(int bytes)
    {
        var answer = await Get(new Body(bytes, stalls: false));
        Assert.Equal((200, bytes), (answer.Status, answer.Body!.Length));
    }

    [Fact]
    public async Task AStopByThePluginStaysAStop() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Get(new Body(1000, stalls: true), new CancellationToken(true)));
}
