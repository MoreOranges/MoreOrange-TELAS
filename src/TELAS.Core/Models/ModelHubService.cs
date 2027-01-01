using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using TELAS.Core.Network;

namespace TELAS.Core.Models;

public enum ModelSourceRegion
{
    Domestic,
    Foreign
}

public sealed record LocalModelAsset(
    string Category,
    string RelativePath,
    string FullPath,
    long SizeBytes)
{
    public string FileName => Path.GetFileName(FullPath);
    public string SizeText => FormatBytes(SizeBytes);

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:F0} KB";
        return $"{bytes} B";
    }
}

public sealed record HubModelSummary(
    string RepoId,
    long Downloads,
    long Likes,
    string PipelineTag);

public sealed record HubRepoFile(
    string Path,
    string FileName,
    long SizeBytes,
    string? Sha256,
    string SuggestedSubdir)
{
    public string SizeText => LocalModelAsset.FormatBytes(SizeBytes);
}

public sealed record ModelDownloadProgress(
    long BytesReceived,
    long TotalBytes,
    double BytesPerSecond,
    string StatusText);

public sealed record ModelDownloadResult(
    bool Success,
    string LocalPath,
    bool HashVerified,
    string? ExpectedSha256,
    string? ActualSha256,
    string Message);

public static class ModelHubService
{
    public static readonly string[] AllowedTargetSubdirs =
    [
        @"diffusion_models\minimax_h3",
        @"diffusion_models\H3-IMAGE",
        @"diffusion_models",
        @"text_encoders",
        @"vae\minimax",
        @"vae\H3-IMAGE",
        @"vae",
        @"loras\MiniMaxH3",
        @"loras\Pika_H3",
        @"loras\H3-IMAGE",
    ];

    public static string GetBaseUrl(ModelSourceRegion region) =>
        region == ModelSourceRegion.Domestic ? "https://hf-mirror.com" : "https://huggingface.co";

    public static IReadOnlyList<LocalModelAsset> ScanLocalModels(string modelsDir)
    {
        var results = new List<LocalModelAsset>();
        if (string.IsNullOrWhiteSpace(modelsDir) || !Directory.Exists(modelsDir)) return results;

        var rules = new (string Category, string RelDir, Func<string, bool>? Filter)[]
        {
            ("DiT 视频底模", @"diffusion_models\minimax_h3", null),
            ("DiT 生图底模", @"diffusion_models\H3-IMAGE", null),
            ("超分模型", @"diffusion_models", name =>
                name.Contains("relayvsr", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("seedvr2", StringComparison.OrdinalIgnoreCase)),
            ("文本编码器", @"text_encoders", name =>
                name.Contains("minimax_h3", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("qwen3vl", StringComparison.OrdinalIgnoreCase)),
            ("视频/音频 VAE", @"vae\minimax", null),
            ("图像 VAE", @"vae\H3-IMAGE", null),
            ("超分 VAE", @"vae", name =>
                name.Contains("relayvsr", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("seedvr2", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("ema_vae", StringComparison.OrdinalIgnoreCase)),
            ("LoRA (MiniMaxH3)", @"loras\MiniMaxH3", null),
            ("LoRA (Pika_H3)", @"loras\Pika_H3", null),
            ("LoRA (H3-IMAGE)", @"loras\H3-IMAGE", null),
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (category, relDir, filter) in rules)
        {
            string fullDir = Path.Combine(modelsDir, relDir);
            if (!Directory.Exists(fullDir)) continue;
            foreach (string file in Directory.EnumerateFiles(fullDir, "*.safetensors", SearchOption.AllDirectories))
            {
                string name = Path.GetFileName(file);
                if (filter is not null && !filter(name)) continue;
                if (!seen.Add(file)) continue;
                var info = new FileInfo(file);
                string rel = Path.GetRelativePath(modelsDir, file);
                results.Add(new LocalModelAsset(category, rel, file, info.Length));
            }
        }

        return results
            .OrderBy(a => a.Category, StringComparer.Ordinal)
            .ThenBy(a => a.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string SuggestTargetSubdir(string repoPath)
    {
        string lower = (repoPath ?? string.Empty).Replace('/', '\\').ToLowerInvariant();
        if (lower.Contains("relayvsr") || lower.Contains("seedvr2") || lower.Contains("ema_vae"))
            return lower.Contains("vae") ? @"vae" : @"diffusion_models";
        if (lower.Contains("image_vae") || (lower.Contains("vae") && lower.Contains("h3-image")))
            return @"vae\H3-IMAGE";
        if (lower.Contains("vae"))
            return @"vae\minimax";
        if (lower.Contains("qwen3vl") || lower.Contains("text_encoder"))
            return @"text_encoders";
        if (lower.Contains("pika"))
            return @"loras\Pika_H3";
        if (lower.Contains("lora") && lower.Contains("h3-image"))
            return @"loras\H3-IMAGE";
        if (lower.Contains("lora"))
            return @"loras\MiniMaxH3";
        if (lower.Contains("h3-image") || lower.Contains("h3_image"))
            return @"diffusion_models\H3-IMAGE";
        return @"diffusion_models\minimax_h3";
    }

    public static async Task<IReadOnlyList<HubModelSummary>> SearchModelsAsync(
        string query,
        ModelSourceRegion region,
        ProxyConfig proxy,
        CancellationToken ct = default)
    {
        string q = string.IsNullOrWhiteSpace(query) ? "minimax-h3" : query.Trim();
        string baseUrl = GetBaseUrl(region);
        string url = $"{baseUrl}/api/models?search={Uri.EscapeDataString(q)}&limit=20&sort=downloads&direction=-1";

        using var client = ProxySettings.CreateHttpClient(proxy, TimeSpan.FromSeconds(20));
        using var resp = await client.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var list = new List<HubModelSummary>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            string? id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(id)) continue;
            long downloads = item.TryGetProperty("downloads", out var dlEl) && dlEl.TryGetInt64(out var dl) ? dl : 0;
            long likes = item.TryGetProperty("likes", out var lkEl) && lkEl.TryGetInt64(out var lk) ? lk : 0;
            string tag = item.TryGetProperty("pipeline_tag", out var ptEl) ? (ptEl.GetString() ?? "") : "";
            list.Add(new HubModelSummary(id, downloads, likes, tag));
        }

        return list;
    }

    public static async Task<IReadOnlyList<HubRepoFile>> ListRepoFilesAsync(
        string repoId,
        ModelSourceRegion region,
        ProxyConfig proxy,
        CancellationToken ct = default)
    {
        string baseUrl = GetBaseUrl(region);
        string url = $"{baseUrl}/api/models/{repoId.Trim()}/tree/main?recursive=true";

        using var client = ProxySettings.CreateHttpClient(proxy, TimeSpan.FromSeconds(20));
        using var resp = await client.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var files = new List<HubRepoFile>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return files;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            string? type = item.TryGetProperty("type", out var tEl) ? tEl.GetString() : null;
            string? path = item.TryGetProperty("path", out var pEl) ? pEl.GetString() : null;
            if (type != "file" || string.IsNullOrWhiteSpace(path)) continue;
            if (!path.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase)) continue;

            long size = item.TryGetProperty("size", out var sEl) && sEl.TryGetInt64(out var s) ? s : 0;
            string? sha256 = null;
            if (item.TryGetProperty("lfs", out var lfsEl) && lfsEl.ValueKind == JsonValueKind.Object)
            {
                if (lfsEl.TryGetProperty("oid", out var oidEl))
                    sha256 = oidEl.GetString()?.ToLowerInvariant();
                if (size == 0 && lfsEl.TryGetProperty("size", out var lsEl) && lsEl.TryGetInt64(out var ls))
                    size = ls;
            }

            files.Add(new HubRepoFile(
                path,
                Path.GetFileName(path),
                size,
                sha256,
                SuggestTargetSubdir(path)));
        }

        return files.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, useAsync: true);
        using var sha = SHA256.Create();
        byte[] hash = await sha.ComputeHashAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task<ModelDownloadResult> DownloadAndVerifyAsync(
        string repoId,
        HubRepoFile file,
        string modelsDir,
        string targetSubdir,
        ModelSourceRegion region,
        ProxyConfig proxy,
        Action<ModelDownloadProgress>? onProgress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetSubdir) || targetSubdir.Contains(".."))
            return new ModelDownloadResult(false, "", false, file.Sha256, null, "目标子目录不合法。");

        string destDir = Path.GetFullPath(Path.Combine(modelsDir, targetSubdir));
        string modelsFull = Path.GetFullPath(modelsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string destDirNorm = destDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!destDirNorm.StartsWith(modelsFull, StringComparison.OrdinalIgnoreCase))
            return new ModelDownloadResult(false, "", false, file.Sha256, null, "目标目录必须位于模型根目录内。");

        Directory.CreateDirectory(destDir);
        string destPath = Path.Combine(destDir, Path.GetFileName(file.FileName));
        string baseUrl = GetBaseUrl(region);
        string encodedPath = string.Join('/', file.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
        string url = $"{baseUrl}/{repoId.Trim()}/resolve/main/{encodedPath}";

        long existingBytes = File.Exists(destPath) ? new FileInfo(destPath).Length : 0;
        if (file.SizeBytes > 0 && existingBytes == file.SizeBytes)
        {
            onProgress?.Invoke(new ModelDownloadProgress(existingBytes, file.SizeBytes, 0, "文件已完整存在，正在校验 SHA-256…"));
            return await VerifyDownloadedFileAsync(destPath, file.Sha256, ct);
        }

        using var client = ProxySettings.CreateHttpClient(proxy, Timeout.InfiniteTimeSpan);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (existingBytes > 0 && (file.SizeBytes == 0 || existingBytes < file.SizeBytes))
        {
            req.Headers.Range = new RangeHeaderValue(existingBytes, null);
        }
        else
        {
            existingBytes = 0;
        }

        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            return new ModelDownloadResult(false, destPath, false, file.Sha256, null,
                $"下载失败：HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})");
        }

        bool resumed = resp.StatusCode == System.Net.HttpStatusCode.PartialContent && existingBytes > 0;
        long totalBytes = file.SizeBytes > 0
            ? file.SizeBytes
            : (resp.Content.Headers.ContentLength ?? 0) + (resumed ? existingBytes : 0);

        await using (var remote = await resp.Content.ReadAsStreamAsync(ct))
        await using (var local = new FileStream(destPath, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1024 * 256, useAsync: true))
        {
            byte[] buffer = new byte[1024 * 128];
            long received = resumed ? existingBytes : 0;
            long windowBytes = 0;
            var windowStart = DateTimeOffset.UtcNow;

            while (true)
            {
                int read = await remote.ReadAsync(buffer, ct);
                if (read == 0) break;
                await local.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;
                windowBytes += read;

                double elapsed = (DateTimeOffset.UtcNow - windowStart).TotalSeconds;
                if (elapsed >= 0.4)
                {
                    double speed = windowBytes / elapsed;
                    windowBytes = 0;
                    windowStart = DateTimeOffset.UtcNow;
                    onProgress?.Invoke(new ModelDownloadProgress(received, totalBytes, speed, "下载中…"));
                }
            }
            onProgress?.Invoke(new ModelDownloadProgress(received, totalBytes, 0, "下载完成，正在自动校验 SHA-256…"));
        }

        return await VerifyDownloadedFileAsync(destPath, file.Sha256, ct);
    }

    public static async Task<ModelDownloadResult> VerifyDownloadedFileAsync(
        string filePath,
        string? expectedSha256,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256))
        {
            return new ModelDownloadResult(true, filePath, false, null, null,
                "下载完成（该仓库未提供 LFS SHA-256，已跳过哈希比对）。");
        }

        string actual = await ComputeSha256Async(filePath, ct);
        string expected = expectedSha256.Trim().ToLowerInvariant();
        bool match = string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

        return match
            ? new ModelDownloadResult(true, filePath, true, expected, actual,
                $"下载并校验通过！SHA-256 完全一致（{actual[..12]}…）")
            : new ModelDownloadResult(false, filePath, false, expected, actual,
                $"SHA-256 校验失败！预期 {expected[..12]}…，实际 {actual[..12]}…（建议重新下载或检查网络）。");
    }
}
