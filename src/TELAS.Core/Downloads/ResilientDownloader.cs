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
        DateTimeOffset lastProgressTick = DateTimeOffset.UtcNow;
        var nextManualPromptAt = options.OfferManualAfter;

        for (int sourceIndex = 0; sourceIndex < sources.Count; sourceIndex++)
        {
            var source = sources[sourceIndex];
            bool hasNextSource = sourceIndex + 1 < sources.Count;
            var sourceZeroSpeed = TimeSpan.Zero;
            bool switchRequested = false;
            bool abortForManual = false;
            long abortBytes = 0;

            progress?.Report(new DownloadProgress(
                source.Label, source.Url, source.IsMirror,
                0, null, 0, TimeSpan.Zero,
                sourceIndex == 0 ? $"正在连接 {source.Label}…" : $"网速过低，已切换到 {source.Label}…"));

            try
            {
                using var response = await _httpClient.GetAsync(
                    source.Url,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    progress?.Report(new DownloadProgress(
                        source.Label, source.Url, source.IsMirror,
                        0, null, 0, overallZeroSpeed,
                        $"{source.Label} 返回 HTTP {(int)response.StatusCode}，准备切换源…"));
                    if (!hasNextSource)
                    {
                        var resolution = await AskStallAsync(onStalled, source, sources, manualPageUrl, overallZeroSpeed);
                        if (resolution == StallResolution.AbortForManualDownload)
                        {
                            return new DownloadResult(false, true, null, source, 0, $"下载失败（HTTP {(int)response.StatusCode}），已转为手动下载。");
                        }
                    }
                    continue;
                }

                long? totalBytes = response.Content.Headers.ContentLength;
                long bytesDownloaded = 0;
                long bytesSinceLastSample = 0;
                var lastSampleAt = DateTimeOffset.UtcNow;
                var lastNonZeroAt = DateTimeOffset.UtcNow;
                lastProgressTick = lastNonZeroAt;

                await using (var remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    var buffer = new byte[81920];
                    while (true)
                    {
                        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        readCts.CancelAfter(options.SampleInterval);

                        int read = 0;
                        bool timedOut = false;
                        try
                        {
                            read = await remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token);
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            timedOut = true;
                        }

                        var now = DateTimeOffset.UtcNow;
                        if (!timedOut)
                        {
                            if (read == 0)
                            {
                                // Completed cleanly.
                                break;
                            }

                            await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                            bytesDownloaded += read;
                            bytesSinceLastSample += read;
                            lastNonZeroAt = now;
                            sourceZeroSpeed = TimeSpan.Zero;
                            overallZeroSpeed = TimeSpan.Zero;
                            nextManualPromptAt = options.OfferManualAfter;
                        }
                        else
                        {
                            var delta = now - lastProgressTick;
                            if (delta > TimeSpan.Zero)
                            {
                                sourceZeroSpeed = now - lastNonZeroAt;
                                overallZeroSpeed += delta;
                            }
                        }

                        lastProgressTick = now;

                        var sampleElapsed = (now - lastSampleAt).TotalSeconds;
                        if (timedOut || sampleElapsed >= options.SampleInterval.TotalSeconds)
                        {
                            double speed = sampleElapsed > 0 ? bytesSinceLastSample / sampleElapsed : 0;
                            bytesSinceLastSample = 0;
                            lastSampleAt = now;

                            progress?.Report(new DownloadProgress(
                                source.Label, source.Url, source.IsMirror,
                                bytesDownloaded, totalBytes, speed, overallZeroSpeed));
                        }

                        if (overallZeroSpeed >= nextManualPromptAt)
                        {
                            var resolution = await AskStallAsync(onStalled, source, sources, manualPageUrl, overallZeroSpeed);
                            if (resolution == StallResolution.AbortForManualDownload)
                            {
                                abortForManual = true;
                                abortBytes = bytesDownloaded;
                                break;
                            }
                            nextManualPromptAt = overallZeroSpeed + options.OfferManualAfter;
                        }

                        if (hasNextSource && sourceZeroSpeed >= options.SwitchMirrorAfter)
                        {
                            switchRequested = true;
                            progress?.Report(new DownloadProgress(
                                source.Label, source.Url, source.IsMirror,
                                bytesDownloaded, totalBytes, 0, overallZeroSpeed,
                                $"{source.Label} 连续 {options.SwitchMirrorAfter.TotalSeconds:F0} 秒无速度，正在切换到下一个源…"));
                            break;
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
                    continue;
                }

                File.Move(partPath, fullDest, overwrite: true);
                progress?.Report(new DownloadProgress(
                    source.Label, source.Url, source.IsMirror,
                    bytesDownloaded, totalBytes, 0, TimeSpan.Zero, "下载完成"));
                return new DownloadResult(true, false, fullDest, source, bytesDownloaded, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                TryDelete(partPath);
                throw;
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
