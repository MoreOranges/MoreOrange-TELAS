using System.Net;
using System.Net.Http.Headers;
using TELAS.Core.Dependencies;

namespace TELAS.Core.Downloads;

public enum StallResolution
{
    ContinueWaiting,
    AbortForManualDownload
}

public sealed record DownloadProgress(
    string SourceLabel,
    string SourceUrl,
    bool IsMirror,
    long BytesDownloaded,
    long? TotalBytes,
    double BytesPerSecond,
    TimeSpan ZeroSpeedDuration,
    string? StatusMessage = null);

public sealed record DownloadOptions
{
    public TimeSpan SwitchMirrorAfter { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan OfferManualAfter { get; init; } = TimeSpan.FromSeconds(90);
    public TimeSpan SampleInterval { get; init; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);
    public int MaxRetriesPerSource { get; init; } = 3;
}

public sealed record DownloadResult(
    bool Succeeded,
    bool ManualDownloadChosen,
    string? DestinationPath,
    DownloadSource? UsedSource,
    long BytesDownloaded,
    string? ErrorMessage);

public sealed record StallPromptContext(
    DownloadSource CurrentSource,
    IReadOnlyList<DownloadSource> AllSources,
    string ManualPageUrl,
    TimeSpan ZeroSpeedDuration);

/// <summary>
/// Downloads a file from an ordered list of sources with live speed monitoring:
/// - Monitors speed using a non-destructive read timer (never aborts the socket per sample tick).
/// - Supports HTTP Range resume after transient mid-body drops.
/// - Zero speed &gt; 30s (configurable): switches to the next source (domestic mirror).
/// - Zero speed &gt; 90s (configurable): invokes <paramref name="onStalled"/> so the user can choose
///   manual download or continue waiting.
/// </summary>
public sealed class ResilientDownloader
{
    private readonly HttpClient _httpClient;

    public ResilientDownloader(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public async Task<DownloadResult> DownloadAsync(
        IReadOnlyList<DownloadSource> sources,
        string destinationPath,
        string manualPageUrl,
        IProgress<DownloadProgress>? progress = null,
        Func<StallPromptContext, Task<StallResolution>>? onStalled = null,
        DownloadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (sources.Count == 0)
        {
            return new DownloadResult(false, true, null, null, 0, "没有可用的下载源，请手动下载。");
        }

        options ??= new DownloadOptions();
        string fullDest = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest)!);
        string partPath = fullDest + ".part";

        var overallZeroSpeed = TimeSpan.Zero;
        var nextManualPromptAt = options.OfferManualAfter;

        for (int sourceIndex = 0; sourceIndex < sources.Count; sourceIndex++)
        {
            var source = sources[sourceIndex];
            bool hasNextSource = sourceIndex + 1 < sources.Count;
            var sourceZeroSpeed = TimeSpan.Zero;

            progress?.Report(new DownloadProgress(
                source.Label, source.Url, source.IsMirror,
                0, null, 0, TimeSpan.Zero,
                sourceIndex == 0 ? $"正在连接 {source.Label}…" : $"网速过低，已切换到 {source.Label}…"));

            // Start fresh on a new source (different mirrors might not have identical chunk metadata).
            TryDelete(partPath);
            long existingBytes = 0;
            int attempt = 0;

            while (attempt <= options.MaxRetriesPerSource)
            {
                attempt++;
                bool switchRequested = false;
                bool abortForManual = false;
                bool retrySameSource = false;
                long abortBytes = existingBytes;

                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
                    if (existingBytes > 0)
                    {
                        request.Headers.Range = new RangeHeaderValue(existingBytes, null);
                    }

                    using var response = await _httpClient.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        attemptCts.Token);

                    if (!response.IsSuccessStatusCode &&
                        !(existingBytes > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable))
                    {
                        progress?.Report(new DownloadProgress(
                            source.Label, source.Url, source.IsMirror,
                            existingBytes, null, 0, overallZeroSpeed,
                            $"{source.Label} 返回 HTTP {(int)response.StatusCode}，准备切换源…"));

                        if (!hasNextSource)
                        {
                            var resolution = await AskStallAsync(onStalled, source, sources, manualPageUrl, overallZeroSpeed);
                            if (resolution == StallResolution.AbortForManualDownload)
                            {
                                TryDelete(partPath);
                                return new DownloadResult(false, true, null, source, existingBytes,
                                    $"下载失败（HTTP {(int)response.StatusCode}），已转为手动下载。");
                            }
                        }
                        break; // move to next source
                    }

                    bool isPartial = response.StatusCode == HttpStatusCode.PartialContent && existingBytes > 0;
                    if (existingBytes > 0 && !isPartial)
                    {
                        // Server ignored Range header; restart from 0 cleanly.
                        existingBytes = 0;
                    }

                    long? totalBytes = response.Content.Headers.ContentRange?.Length
                                       ?? (response.Content.Headers.ContentLength is long cl ? existingBytes + cl : null);
                    long bytesDownloaded = existingBytes;
                    long bytesSinceLastSample = 0;
                    var lastSampleAt = DateTimeOffset.UtcNow;
                    var lastNonZeroAt = DateTimeOffset.UtcNow;
                    var lastTickAt = lastNonZeroAt;

                    var fileMode = isPartial ? FileMode.Append : FileMode.Create;
                    await using (var remoteStream = await response.Content.ReadAsStreamAsync(attemptCts.Token))
                    await using (var fileStream = new FileStream(partPath, fileMode, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    {
                        var buffer = new byte[81920];
                        while (true)
                        {
                            // Keep a single in-flight read task; sample progress using Task.WhenAny
                            // so a temporary pause longer than SampleInterval never aborts the TCP socket.
                            var readTask = remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length), attemptCts.Token).AsTask();

                            while (!readTask.IsCompleted)
                            {
                                var delayTask = Task.Delay(options.SampleInterval, cancellationToken);
                                var completed = await Task.WhenAny(readTask, delayTask);
                                var nowTick = DateTimeOffset.UtcNow;

                                if (completed == readTask) break;

                                var delta = nowTick - lastTickAt;
                                if (delta > TimeSpan.Zero)
                                {
                                    sourceZeroSpeed = nowTick - lastNonZeroAt;
                                    overallZeroSpeed += delta;
                                }
                                lastTickAt = nowTick;

                                var elapsed = (nowTick - lastSampleAt).TotalSeconds;
                                double speed = elapsed > 0 ? bytesSinceLastSample / elapsed : 0;
                                bytesSinceLastSample = 0;
                                lastSampleAt = nowTick;

                                progress?.Report(new DownloadProgress(
                                    source.Label, source.Url, source.IsMirror,
                                    bytesDownloaded, totalBytes, speed, overallZeroSpeed));

                                if (overallZeroSpeed >= nextManualPromptAt)
                                {
                                    var resolution = await AskStallAsync(onStalled, source, sources, manualPageUrl, overallZeroSpeed);
                                    if (resolution == StallResolution.AbortForManualDownload)
                                    {
                                        abortForManual = true;
                                        abortBytes = bytesDownloaded;
                                        attemptCts.Cancel();
                                        break;
                                    }
                                    nextManualPromptAt = overallZeroSpeed + options.OfferManualAfter;
                                }

                                if (hasNextSource && sourceZeroSpeed >= options.SwitchMirrorAfter)
                                {
                                    switchRequested = true;
                                    attemptCts.Cancel();
                                    progress?.Report(new DownloadProgress(
                                        source.Label, source.Url, source.IsMirror,
                                        bytesDownloaded, totalBytes, 0, overallZeroSpeed,
                                        $"{source.Label} 连续 {options.SwitchMirrorAfter.TotalSeconds:F0} 秒无速度，正在切换到下一个源…"));
                                    break;
                                }
                            }

                            if (abortForManual || switchRequested)
                            {
                                // Drain cancelled readTask cleanly so we don't leak unobserved exceptions.
                                try { await readTask; } catch { /* expected cancellation */ }
                                break;
                            }

                            int read = await readTask;
                            var now = DateTimeOffset.UtcNow;
                            lastTickAt = now;

                            if (read == 0)
                            {
                                // EOF reached. Check Content-Length if known to detect premature drops.
                                if (totalBytes is long expected && bytesDownloaded < expected)
                                {
                                    throw new IOException($"连接提前断开（已下载 {bytesDownloaded}/{expected} 字节）。");
                                }
                                break;
                            }

                            await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                            bytesDownloaded += read;
                            existingBytes = bytesDownloaded;
                            bytesSinceLastSample += read;
                            lastNonZeroAt = now;
                            sourceZeroSpeed = TimeSpan.Zero;
                            overallZeroSpeed = TimeSpan.Zero;
                            nextManualPromptAt = options.OfferManualAfter;

                            var sampleElapsed = (now - lastSampleAt).TotalSeconds;
                            if (sampleElapsed >= options.SampleInterval.TotalSeconds)
                            {
                                double speed = sampleElapsed > 0 ? bytesSinceLastSample / sampleElapsed : 0;
                                bytesSinceLastSample = 0;
                                lastSampleAt = now;

                                progress?.Report(new DownloadProgress(
                                    source.Label, source.Url, source.IsMirror,
                                    bytesDownloaded, totalBytes, speed, overallZeroSpeed));
                            }
                        }
                    }

                    if (abortForManual)
                    {
                        TryDelete(partPath);
                        return new DownloadResult(false, true, null, source, abortBytes,
                            "下载速度为 0 超过阈值，用户选择自行手动下载。");
                    }

                    if (switchRequested)
                    {
                        TryDelete(partPath);
                        break; // switch to next source
                    }

                    File.Move(partPath, fullDest, overwrite: true);
                    progress?.Report(new DownloadProgress(
                        source.Label, source.Url, source.IsMirror,
                        existingBytes, totalBytes, 0, TimeSpan.Zero, "下载完成"));
                    return new DownloadResult(true, false, fullDest, source, existingBytes, null);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    TryDelete(partPath);
                    throw;
                }
                catch (Exception ex) when (attempt <= options.MaxRetriesPerSource && existingBytes > 0)
                {
                    // Transient mid-body drop: keep .part and resume with Range header.
                    retrySameSource = true;
                    progress?.Report(new DownloadProgress(
                        source.Label, source.Url, source.IsMirror,
                        existingBytes, null, 0, overallZeroSpeed,
                        $"{source.Label} 连接中断（{ex.Message}），正在断点续传（第 {attempt}/{options.MaxRetriesPerSource} 次）…"));
                }
                catch (Exception ex)
                {
                    TryDelete(partPath);
                    progress?.Report(new DownloadProgress(
                        source.Label, source.Url, source.IsMirror,
                        0, null, 0, overallZeroSpeed,
                        $"{source.Label} 下载异常：{ex.Message}"));

                    if (!hasNextSource)
                    {
                        return new DownloadResult(false, true, null, source, 0, ex.Message);
                    }
                    break; // switch to next source
                }

                if (retrySameSource)
                {
                    await Task.Delay(options.RetryDelay, cancellationToken);
                }
            }
        }

        return new DownloadResult(false, true, null, null, 0, "所有下载源均失败，请手动下载。");
    }

    private static async Task<StallResolution> AskStallAsync(
        Func<StallPromptContext, Task<StallResolution>>? onStalled,
        DownloadSource current,
        IReadOnlyList<DownloadSource> all,
        string manualPageUrl,
        TimeSpan zeroSpeed)
    {
        if (onStalled is null) return StallResolution.AbortForManualDownload;
        return await onStalled(new StallPromptContext(current, all, manualPageUrl, zeroSpeed));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup of temp .part file.
        }
    }
}
