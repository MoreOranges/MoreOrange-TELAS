using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TELAS.Core.Dependencies;
using TELAS.Core.Downloads;

namespace TELAS.Core.Updates;

public enum EngineSourceMode
{
    Auto,
    Official,
    Mirror
}

public sealed record TelaReleaseInfo(
    string TagName,
    DateTimeOffset PublishedAt,
    string? ArchiveUrl,
    string? ChecksumsUrl,
    string HtmlUrl,
    bool IsCurrent = false,
    string Relation = "可切换");

public sealed record EngineUpdateProgress(
    string Stage,
    double? Percent,
    double BytesPerSecond,
    string Message);

public sealed record EngineUpdateResult(
    bool Succeeded,
    bool RolledBack,
    string? InstalledVersion,
    string? PreviousVersion,
    string Message);

/// <summary>
/// Manages sfumato-ai/tela engine version discovery, SHA256-verified downloads,
/// automatic backup, post-install verification, and one-click rollback.
/// </summary>
public sealed partial class TelaEngineUpdater
{
    public const string ReleasesApiUrl = "https://api.github.com/repos/sfumato-ai/tela/releases?per_page=30";
    public const string ReleasesWebUrl = "https://github.com/sfumato-ai/tela/releases";
    public const string ReleasesAtomUrl = "https://github.com/sfumato-ai/tela/releases.atom";
    public const string MirrorProxyPrefix = "https://gh-proxy.com/";
    public const string ReleasesMirrorAtomUrl = MirrorProxyPrefix + ReleasesAtomUrl;
    public const string ReleasesMirrorWebUrl = MirrorProxyPrefix + ReleasesWebUrl;
    public const string Cu134ArchiveName = "tela-windows-x86_64-cu134.zip";
    public const string ChecksumsFileName = "SHA256SUMS.txt";

    private readonly HttpClient _httpClient;
    private readonly ResilientDownloader _downloader;

    public TelaEngineUpdater(HttpClient? httpClient = null, ResilientDownloader? downloader = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        _downloader = downloader ?? new ResilientDownloader();
    }

    public static string GetEngineDir(string installDir)
    {
        string fullBase = Path.GetFullPath(installDir);
        string configPath = Path.Combine(fullBase, "data", "config.json");
        if (File.Exists(configPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
                if (doc.RootElement.TryGetProperty("telaPath", out var tp))
                {
                    string? configured = tp.GetString();
                    if (!string.IsNullOrWhiteSpace(configured))
                    {
                        string? dir = Path.GetDirectoryName(configured);
                        if (!string.IsNullOrWhiteSpace(dir)) return dir;
                    }
                }
            }
            catch
            {
                // Fall back to default <installDir>\bin\tela.
            }
        }
        return Path.Combine(fullBase, "bin", "tela");
    }
    public static string GetBackupDir(string installDir)
    {
        string engineDir = GetEngineDir(installDir);
        string? parent = Path.GetDirectoryName(engineDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(parent)
            ? Path.Combine(Path.GetFullPath(installDir), "bin", "tela_backup_prev")
            : Path.Combine(parent, "tela_backup_prev");
    }
    public static bool HasBackup(string installDir) => File.Exists(Path.Combine(GetBackupDir(installDir), "tela.exe"));

    public static string? ParseVersionOutput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var match = Regex.Match(raw, @"\bv?(\d+\.\d+\.\d+)\b", RegexOptions.CultureInvariant);
        if (match.Success) return "v" + match.Groups[1].Value;
        return NormalizeTag(raw);
    }

    public static string? ReadInstalledVersion(string installDir)
    {
        string engineDir = GetEngineDir(installDir);
        string versionFile = Path.Combine(engineDir, "tela.version");
        if (File.Exists(versionFile))
        {
            string? parsed = ParseVersionOutput(File.ReadAllText(versionFile).Trim());
            if (!string.IsNullOrWhiteSpace(parsed)) return parsed;
        }

        string exePath = Path.Combine(engineDir, "tela.exe");
        if (!File.Exists(exePath)) return null;

        return ParseVersionOutput(RunTelaVersion(exePath));
    }

    public static string NormalizeTag(string raw)
    {
        string t = raw.Trim();
        return t.StartsWith('v') ? t : "v" + t;
    }

    /// <summary>
    /// Selects releases from (current - previousCount) up to the latest release, newest first.
    /// If currentTag is null or not found, returns the latest (previousCount + 1) releases.
    /// </summary>
    public static IReadOnlyList<TelaReleaseInfo> SelectVersionWindow(
        IReadOnlyList<TelaReleaseInfo> allReleases,
        string? currentTag,
        int previousCount = 2)
    {
        var ordered = allReleases
            .OrderByDescending(r => r.PublishedAt)
            .ToList();

        if (ordered.Count == 0) return [];

        string? normCurrent = string.IsNullOrWhiteSpace(currentTag) ? null : NormalizeTag(currentTag);
        int currentIndex = normCurrent is null
            ? -1
            : ordered.FindIndex(r => NormalizeTag(r.TagName).Equals(normCurrent, StringComparison.OrdinalIgnoreCase));

        int endExclusive = currentIndex >= 0
            ? Math.Min(ordered.Count, currentIndex + previousCount + 1)
            : Math.Min(ordered.Count, previousCount + 1);

        return ordered.Take(endExclusive).Select((r, idx) =>
        {
            bool isCurrent = currentIndex >= 0 && idx == currentIndex;
            string relation = isCurrent
                ? "当前版本"
                : currentIndex < 0
                    ? "可安装"
                    : idx < currentIndex ? "可升级" : "可降级";
            return r with { IsCurrent = isCurrent, Relation = relation };
        }).ToList();
    }

    public static string? ParseSha256Sums(string sumsContent, string archiveName)
    {
        string pattern = $@"^([A-Fa-f0-9]{{64}})\s+\*?{Regex.Escape(archiveName)}\s*$";
        foreach (var line in sumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Regex.Match(line.Trim(), pattern, RegexOptions.CultureInvariant);
            if (match.Success) return match.Groups[1].Value.ToLowerInvariant();
        }
        return null;
    }

    public static IReadOnlyList<TelaReleaseInfo> ParseReleasesAtom(string xml)
    {
        var doc = XDocument.Parse(xml);
        XNamespace atom = "http://www.w3.org/2005/Atom";
        var result = new List<TelaReleaseInfo>();

        foreach (var entry in doc.Descendants(atom + "entry"))
        {
            string? link = entry.Elements(atom + "link")
                .FirstOrDefault(l => (string?)l.Attribute("rel") == "alternate")
                ?.Attribute("href")?.Value;
            string? tag = null;
            if (!string.IsNullOrWhiteSpace(link))
            {
                var idx = link.LastIndexOf('/');
                if (idx >= 0 && idx + 1 < link.Length) tag = link[(idx + 1)..].Trim();
            }
            if (string.IsNullOrWhiteSpace(tag))
            {
                tag = entry.Element(atom + "title")?.Value?.Trim();
            }
            if (string.IsNullOrWhiteSpace(tag)) continue;

            var updatedText = entry.Element(atom + "updated")?.Value;
            DateTimeOffset publishedAt = DateTimeOffset.TryParse(updatedText, out var dt) ? dt : DateTimeOffset.MinValue;
            string baseDownload = $"https://github.com/sfumato-ai/tela/releases/download/{tag}";
            result.Add(new TelaReleaseInfo(
                TagName: tag,
                PublishedAt: publishedAt,
                ArchiveUrl: $"{baseDownload}/{Cu134ArchiveName}",
                ChecksumsUrl: $"{baseDownload}/{ChecksumsFileName}",
                HtmlUrl: link ?? $"{ReleasesWebUrl}/tag/{tag}"));
        }

        return result;
    }

    public async Task<IReadOnlyList<TelaReleaseInfo>> FetchVersionListAsync(
        string installDir,
        int previousCount = 2,
        EngineSourceMode sourceMode = EngineSourceMode.Auto,
        CancellationToken ct = default)
    {
        string? currentTag = ReadInstalledVersion(installDir);
        IReadOnlyList<TelaReleaseInfo>? parsed = null;
        Exception? lastError = null;

        var attempts = sourceMode switch
        {
            EngineSourceMode.Mirror => new[] { "mirror-atom", "official-atom", "official-api" },
            EngineSourceMode.Official => new[] { "official-api", "official-atom" },
            _ => new[] { "official-api", "official-atom", "mirror-atom" }
        };

        foreach (var step in attempts)
        {
            try
            {
                parsed = step switch
                {
                    "official-api" => await FetchFromApiAsync(ct),
                    "official-atom" => await FetchFromAtomAsync(ReleasesAtomUrl, ct),
                    "mirror-atom" => await FetchFromAtomAsync(ReleasesMirrorAtomUrl, ct),
                    _ => null
                };
                if (parsed is { Count: > 0 }) break;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        if (parsed is null || parsed.Count == 0)
        {
            string hint = lastError?.Message.Contains("403", StringComparison.OrdinalIgnoreCase) == true
                ? "GitHub API 触发 403 限流，且备用源也未连接成功。可切换「国内镜像」或直接点击下方官方/镜像地址手动下载。"
                : $"拉取失败（{lastError?.Message ?? "无可用版本"}）。可切换「国内镜像」或点击下方地址手动下载。";
            throw new InvalidOperationException(hint, lastError);
        }

        return SelectVersionWindow(parsed, currentTag, previousCount);
    }

    private async Task<IReadOnlyList<TelaReleaseInfo>> FetchFromApiAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, ReleasesApiUrl);
        req.Headers.UserAgent.ParseAdd("TELAS-Launcher/1.0");

        using var resp = await _httpClient.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        var parsed = new List<TelaReleaseInfo>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.TryGetProperty("draft", out var d) && d.GetBoolean()) continue;
            string? tag = item.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag)) continue;

            DateTimeOffset publishedAt = item.TryGetProperty("published_at", out var p) &&
                                         DateTimeOffset.TryParse(p.GetString(), out var dt)
                ? dt
                : DateTimeOffset.MinValue;
            string htmlUrl = item.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";

            string? archiveUrl = null;
            string? sumsUrl = null;
            if (item.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string? name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                    string? url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (string.Equals(name, Cu134ArchiveName, StringComparison.OrdinalIgnoreCase)) archiveUrl = url;
                    else if (string.Equals(name, ChecksumsFileName, StringComparison.OrdinalIgnoreCase)) sumsUrl = url;
                }
            }

            if (archiveUrl is not null)
            {
                parsed.Add(new TelaReleaseInfo(tag, publishedAt, archiveUrl, sumsUrl, htmlUrl));
            }
        }

        return parsed;
    }

    private async Task<IReadOnlyList<TelaReleaseInfo>> FetchFromAtomAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("TELAS-Launcher/1.0");
        using var resp = await _httpClient.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        string xml = await resp.Content.ReadAsStringAsync(ct);
        return ParseReleasesAtom(xml);
    }

    public async Task<EngineUpdateResult> InstallReleaseAsync(
        string installDir,
        TelaReleaseInfo release,
        IProgress<EngineUpdateProgress>? progress = null,
        Func<StallPromptContext, Task<StallResolution>>? onStalled = null,
        EngineSourceMode sourceMode = EngineSourceMode.Auto,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.ArchiveUrl))
        {
            return new EngineUpdateResult(false, false, ReadInstalledVersion(installDir), null,
                $"版本 {release.TagName} 不包含 Windows cu134 安装包。");
        }

        string? previousVersion = ReadInstalledVersion(installDir);
        string tempDir = Path.Combine(Path.GetTempPath(), "telas-engine-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string archivePath = Path.Combine(tempDir, Cu134ArchiveName);
            var officialArchive = new DownloadSource("GitHub 官方", release.ArchiveUrl, IsMirror: false);
            var mirrorArchive = new DownloadSource("国内代理 (gh-proxy.com)", MirrorProxyPrefix + release.ArchiveUrl, IsMirror: true);
            DownloadSource[] archiveSources = sourceMode == EngineSourceMode.Mirror
                ? [mirrorArchive, officialArchive]
                : [officialArchive, mirrorArchive];

            var dlProgress = new Progress<DownloadProgress>(p =>
            {
                double? pct = p.TotalBytes is > 0 ? p.BytesDownloaded * 80.0 / p.TotalBytes.Value : null;
                string msg = p.StatusMessage ?? $"正在下载 tela {release.TagName} [{p.SourceLabel}]";
                progress?.Report(new EngineUpdateProgress("下载引擎", pct, p.BytesPerSecond, msg));
            });

            var dlResult = await _downloader.DownloadAsync(archiveSources, archivePath, release.HtmlUrl, dlProgress, onStalled, cancellationToken: ct);
            if (!dlResult.Succeeded)
            {
                return new EngineUpdateResult(false, false, previousVersion, previousVersion,
                    dlResult.ErrorMessage ?? "下载失败，已中止升级。");
            }

            // SHA256 verification when SHA256SUMS.txt is published
            if (!string.IsNullOrWhiteSpace(release.ChecksumsUrl))
            {
                progress?.Report(new EngineUpdateProgress("校验文件", 82, 0, "正在校验 SHA256…"));
                string sumsPath = Path.Combine(tempDir, ChecksumsFileName);
                var officialSums = new DownloadSource("GitHub 官方", release.ChecksumsUrl, IsMirror: false);
                var mirrorSums = new DownloadSource("国内代理 (gh-proxy.com)", MirrorProxyPrefix + release.ChecksumsUrl, IsMirror: true);
                DownloadSource[] sumsSources = sourceMode == EngineSourceMode.Mirror
                    ? [mirrorSums, officialSums]
                    : [officialSums, mirrorSums];
                var sumsResult = await _downloader.DownloadAsync(sumsSources, sumsPath, release.HtmlUrl, cancellationToken: ct);
                if (sumsResult.Succeeded)
                {
                    string expected = ParseSha256Sums(await File.ReadAllTextAsync(sumsPath, ct), Cu134ArchiveName) ?? "";
                    if (!string.IsNullOrWhiteSpace(expected))
                    {
                        await using var fs = File.OpenRead(archivePath);
                        string actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
                        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                        {
                            return new EngineUpdateResult(false, false, previousVersion, previousVersion,
                                "下载文件 SHA256 校验不匹配，已中止升级（未修改现有引擎）。");
                        }
                    }
                }
            }

            progress?.Report(new EngineUpdateProgress("解压新版本", 88, 0, "正在解压安装包…"));
            string extractedDir = Path.Combine(tempDir, "extracted");
            ZipFile.ExtractToDirectory(archivePath, extractedDir, overwriteFiles: true);

            string? newTelaExe = Directory.EnumerateFiles(extractedDir, "tela.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (newTelaExe is null)
            {
                return new EngineUpdateResult(false, false, previousVersion, previousVersion,
                    "压缩包中未找到 tela.exe，已中止升级。");
            }

            string engineDir = GetEngineDir(installDir);
            string backupDir = GetBackupDir(installDir);

            progress?.Report(new EngineUpdateProgress("备份旧版本", 92, 0, "正在备份当前引擎到 tela_backup_prev…"));
            bool hadBackup = BackupDirectory(engineDir, backupDir);

            try
            {
                progress?.Report(new EngineUpdateProgress("替换引擎", 95, 0, $"正在写入 {release.TagName}…"));
                InstallExtractedEngine(extractedDir, Path.GetDirectoryName(newTelaExe)!, engineDir, release.TagName);

                progress?.Report(new EngineUpdateProgress("自检验证", 98, 0, "正在验证新引擎可执行性…"));
                string? verifiedVer = RunTelaVersion(Path.Combine(engineDir, "tela.exe"));
                if (string.IsNullOrWhiteSpace(verifiedVer))
                {
                    throw new InvalidOperationException("新引擎无法正常执行 --version 自检。");
                }

                progress?.Report(new EngineUpdateProgress("完成", 100, 0, $"已成功切换至 {release.TagName}。"));
                return new EngineUpdateResult(true, false, release.TagName, previousVersion,
                    $"已成功安装 tela {release.TagName}（旧版已备份，可随时一键回滚）。");
            }
            catch (Exception ex)
            {
                if (hadBackup)
                {
                    RestoreDirectory(backupDir, engineDir);
                    return new EngineUpdateResult(false, true, previousVersion, previousVersion,
                        $"升级验证失败（{ex.Message}），已自动回滚至上一版。");
                }
                return new EngineUpdateResult(false, false, previousVersion, previousVersion,
                    $"升级失败：{ex.Message}");
            }
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    public static EngineUpdateResult RollbackPrevious(string installDir)
    {
        string engineDir = GetEngineDir(installDir);
        string backupDir = GetBackupDir(installDir);
        if (!HasBackup(installDir))
        {
            return new EngineUpdateResult(false, false, ReadInstalledVersion(installDir), null,
                "未找到上一版备份（bin\\tela_backup_prev），无法回滚。");
        }

        string? currentBefore = ReadInstalledVersion(installDir);
        RestoreDirectory(backupDir, engineDir);
        string? restored = ReadInstalledVersion(installDir);
        return new EngineUpdateResult(true, true, restored, currentBefore,
            $"已回滚至上一版：{restored ?? "未知版本"}。");
    }

    public static bool BackupDirectory(string sourceDir, string backupDir)
    {
        if (!Directory.Exists(sourceDir)) return false;
        if (Directory.Exists(backupDir)) Directory.Delete(backupDir, recursive: true);
        CopyDirectoryRecursive(sourceDir, backupDir);
        return true;
    }

    public static void RestoreDirectory(string backupDir, string targetDir)
    {
        if (!Directory.Exists(backupDir)) throw new DirectoryNotFoundException("备份目录不存在。");
        if (Directory.Exists(targetDir)) Directory.Delete(targetDir, recursive: true);
        CopyDirectoryRecursive(backupDir, targetDir);
    }

    private static void InstallExtractedEngine(string extractedRoot, string exeDir, string engineDir, string tagName)
    {
        if (Directory.Exists(engineDir)) Directory.Delete(engineDir, recursive: true);
        Directory.CreateDirectory(engineDir);

        CopyDirectoryRecursive(exeDir, engineDir);

        foreach (var extra in new[] { "assets", "presets", "LICENSE", "THIRD_PARTY_NOTICES.txt" })
        {
            string src = Path.Combine(extractedRoot, extra);
            if (Directory.Exists(src)) CopyDirectoryRecursive(src, Path.Combine(engineDir, extra));
            else if (File.Exists(src)) File.Copy(src, Path.Combine(engineDir, extra), overwrite: true);
        }

        File.WriteAllText(Path.Combine(engineDir, "tela.version"), tagName.TrimStart('v') + "\n");
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
        {
            CopyDirectoryRecursive(dir, Path.Combine(destDir, Path.GetFileName(dir)));
        }
    }

    private static string? RunTelaVersion(string telaExePath)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = telaExePath,
                    Arguments = "--version",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            if (!proc.Start()) return null;
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(10000)) { try { proc.Kill(true); } catch { /* ignore */ } return null; }
            string combined = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
            return proc.ExitCode == 0 ? combined.Trim() : null;
        }
        catch
        {
            return null;
        }
    }
}
