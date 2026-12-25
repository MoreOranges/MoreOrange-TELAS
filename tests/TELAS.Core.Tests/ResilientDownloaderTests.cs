using System.Net;
using System.Text;
using TELAS.Core.Dependencies;
using TELAS.Core.Downloads;
using Xunit;

namespace TELAS.Core.Tests;

public class ResilientDownloaderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "telas-dl-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    private sealed class HangingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    [Fact]
    public async Task DownloadsSuccessfullyFromPrimarySource()
    {
        var payload = Encoding.UTF8.GetBytes("hello-telas-installer");
        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            }));

        var downloader = new ResilientDownloader(client);
        string dest = Path.Combine(_tempDir, "ok.bin");
        var sources = new[] { new DownloadSource("Official", "https://example.test/ok.bin", false) };

        var result = await downloader.DownloadAsync(sources, dest, "https://example.test/manual");
        Assert.True(result.Succeeded);
        Assert.False(result.ManualDownloadChosen);
        Assert.Equal("Official", result.UsedSource?.Label);
        Assert.Equal(payload, await File.ReadAllBytesAsync(dest));
    }

    [Fact]
    public async Task SwitchesToMirrorWhenPrimaryStalls()
    {
        var payload = Encoding.UTF8.GetBytes("from-mirror");
        using var client = new HttpClient(new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.Host == "slow.test")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new HangingStream())
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        }));

        var downloader = new ResilientDownloader(client);
        string dest = Path.Combine(_tempDir, "mirrored.bin");
        var sources = new[]
        {
            new DownloadSource("Official", "https://slow.test/file.bin", false),
            new DownloadSource("Mirror", "https://fast.test/file.bin", true)
        };

        var options = new DownloadOptions
        {
            SampleInterval = TimeSpan.FromMilliseconds(40),
            SwitchMirrorAfter = TimeSpan.FromMilliseconds(120),
            OfferManualAfter = TimeSpan.FromSeconds(5)
        };

        var result = await downloader.DownloadAsync(sources, dest, "https://example.test/manual", options: options);
        Assert.True(result.Succeeded);
        Assert.True(result.UsedSource?.IsMirror);
        Assert.Equal(payload, await File.ReadAllBytesAsync(dest));
    }

    [Fact]
    public async Task PromptsManualDownloadWhenZeroSpeedExceedsThreshold()
    {
        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new HangingStream())
            }));

        var downloader = new ResilientDownloader(client);
        string dest = Path.Combine(_tempDir, "stalled.bin");
        var sources = new[] { new DownloadSource("Official", "https://slow.test/file.bin", false) };

        bool prompted = false;
        var options = new DownloadOptions
        {
            SampleInterval = TimeSpan.FromMilliseconds(40),
            SwitchMirrorAfter = TimeSpan.FromMilliseconds(80),
            OfferManualAfter = TimeSpan.FromMilliseconds(160)
        };

        var result = await downloader.DownloadAsync(
            sources,
            dest,
            "https://example.test/manual-download",
            onStalled: ctx =>
            {
                prompted = true;
                Assert.Equal("https://example.test/manual-download", ctx.ManualPageUrl);
                return Task.FromResult(StallResolution.AbortForManualDownload);
            },
            options: options);

        Assert.True(prompted);
        Assert.False(result.Succeeded);
        Assert.True(result.ManualDownloadChosen);
        Assert.False(File.Exists(dest));
        Assert.False(File.Exists(dest + ".part"));
    }
}
