using System.Net;
using System.Net.Sockets;
using System.Text;
using TELAS.Core.Dependencies;
using TELAS.Core.Downloads;
using Xunit;

namespace TELAS.Core.Tests;

/// <summary>
/// Uses a real loopback TCP HTTP server so the test exercises the real SocketsHttpHandler
/// stream semantics (stub HttpMessageHandlers hide connection-abort-on-cancel behavior).
/// </summary>
public class ResilientDownloaderRealSocketTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "telas-dl-sock-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    /// <summary>
    /// Serves one or more requests. Body is sent in chunks with a pause between them.
    /// Supports "Range: bytes=N-" so resume can be verified.
    /// </summary>
    private static (TcpListener Listener, Task ServerTask, Func<int> RequestCount, Func<string?> LastRange) StartServer(
        byte[] body, int chunkSize, TimeSpan pause, int dropAfterBytesOnFirstRequest = -1, int maxRequests = 4)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int requests = 0;
        string? lastRange = null;

        var task = Task.Run(async () =>
        {
            for (int r = 0; r < maxRequests; r++)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(); }
                catch { return; }

                using (client)
                {
                    var stream = client.GetStream();
                    var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                    string? line;
                    long start = 0;
                    while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                    {
                        if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                        {
                            lastRange = line;
                            var spec = line.Split('=')[1].TrimEnd('-');
                            start = long.Parse(spec);
                        }
                    }
                    int reqIndex = Interlocked.Increment(ref requests);

                    long remaining = body.Length - start;
                    string header = start > 0
                        ? $"HTTP/1.1 206 Partial Content\r\nContent-Length: {remaining}\r\nContent-Range: bytes {start}-{body.Length - 1}/{body.Length}\r\nConnection: close\r\n\r\n"
                        : $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n";
                    var hb = Encoding.ASCII.GetBytes(header);
                    try
                    {
                        await stream.WriteAsync(hb);
                        long sent = 0;
                        for (long off = start; off < body.Length; off += chunkSize)
                        {
                            int n = (int)Math.Min(chunkSize, body.Length - off);
                            await stream.WriteAsync(body.AsMemory((int)off, n));
                            await stream.FlushAsync();
                            sent += n;
                            if (reqIndex == 1 && dropAfterBytesOnFirstRequest > 0 && sent >= dropAfterBytesOnFirstRequest)
                            {
                                client.Client.LingerState = new LingerOption(true, 0);
                                break; // abrupt drop mid-body
                            }
                            await Task.Delay(pause);
                        }
                    }
                    catch
                    {
                        // client went away
                    }
                }
            }
        });

        return (listener, task, () => Volatile.Read(ref requests), () => lastRange);
    }

    [Fact]
    public async Task SurvivesDataGapsLongerThanSampleInterval()
    {
        var body = Enumerable.Range(0, 64 * 1024).Select(i => (byte)(i % 251)).ToArray();
        var (listener, _, requestCount, _) = StartServer(body, chunkSize: 16 * 1024, pause: TimeSpan.FromMilliseconds(250));
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            var downloader = new ResilientDownloader(client);
            string dest = Path.Combine(_tempDir, "gappy.bin");

            var result = await downloader.DownloadAsync(
                [new DownloadSource("Loopback", $"http://127.0.0.1:{port}/gappy.bin", false)],
                dest,
                "https://example.test/manual",
                options: new DownloadOptions
                {
                    SampleInterval = TimeSpan.FromMilliseconds(50),     // gaps (250ms) are 5x the sample interval
                    SwitchMirrorAfter = TimeSpan.FromSeconds(10),
                    OfferManualAfter = TimeSpan.FromSeconds(20)
                });

            Assert.True(result.Succeeded, result.ErrorMessage);
            Assert.Equal(body, await File.ReadAllBytesAsync(dest));
            Assert.Equal(1, requestCount()); // no reconnects needed
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ResumesWithRangeAfterConnectionDrop()
    {
        var body = Enumerable.Range(0, 96 * 1024).Select(i => (byte)(i % 239)).ToArray();
        var (listener, _, requestCount, lastRange) = StartServer(
            body, chunkSize: 16 * 1024, pause: TimeSpan.FromMilliseconds(20), dropAfterBytesOnFirstRequest: 32 * 1024);
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            var downloader = new ResilientDownloader(client);
            string dest = Path.Combine(_tempDir, "resume.bin");

            var result = await downloader.DownloadAsync(
                [new DownloadSource("Loopback", $"http://127.0.0.1:{port}/resume.bin", false)],
                dest,
                "https://example.test/manual",
                options: new DownloadOptions
                {
                    SampleInterval = TimeSpan.FromMilliseconds(50),
                    SwitchMirrorAfter = TimeSpan.FromSeconds(10),
                    OfferManualAfter = TimeSpan.FromSeconds(20),
                    RetryDelay = TimeSpan.FromMilliseconds(50)
                });

            Assert.True(result.Succeeded, result.ErrorMessage);
            Assert.Equal(body, await File.ReadAllBytesAsync(dest));
            Assert.Equal(2, requestCount());
            Assert.NotNull(lastRange());
            Assert.Contains("bytes=", lastRange());
        }
        finally
        {
            listener.Stop();
        }
    }
}
