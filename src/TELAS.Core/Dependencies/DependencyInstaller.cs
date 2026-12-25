using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using TELAS.Core.Downloads;
using TELAS.Core.EnvironmentConfig;

namespace TELAS.Core.Dependencies;

public sealed record InstallStepProgress(
    DependencyId DependencyId,
    string DisplayName,
    string Stage,
    double? Percent,
    double BytesPerSecond,
    string? SourceLabel,
    TimeSpan ZeroSpeedDuration,
    string Message);

public sealed record DependencyInstallSummary(
    bool AllSucceeded,
    bool CancelledOrManual,
    IReadOnlyList<string> InstalledNames,
    IReadOnlyList<string> ManualUrls,
    IReadOnlyList<string> AddedPathEntries,
    string? ErrorMessage);

/// <summary>
/// Resolves concrete installer URLs, downloads with <see cref="ResilientDownloader"/>,
/// installs silently, and registers tool directories in the machine-level PATH.
/// Shared by TELAS.Setup and TELAS.Launcher.
/// </summary>
public sealed partial class DependencyInstaller
{
    private readonly ResilientDownloader _downloader;
    private readonly HttpClient _httpClient;

    [GeneratedRegex(@"^Git-[\d.]+-64-bit\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GitExeRegex();

    public DependencyInstaller(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        _downloader = new ResilientDownloader();
    }

    public async Task<DependencyInstallSummary> InstallMissingAsync(
        IEnumerable<DependencyCheckItem> missingItems,
        IProgress<InstallStepProgress>? progress = null,
        Func<StallPromptContext, Task<StallResolution>>? onStalled = null,
        CancellationToken cancellationToken = default)
    {
        var targets = missingItems
            .Where(i => i.AutoInstallable && i.Status is DependencyStatus.Missing or DependencyStatus.Outdated)
            .ToList();

        if (targets.Count == 0)
        {
            return new DependencyInstallSummary(true, false, [], [], [], null);
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), "telas-deps-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        var installed = new List<string>();
        var manualUrls = new List<string>();
        var pathDirsToAdd = new List<string>();

        try
        {
            foreach (var item in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();

                progress?.Report(new InstallStepProgress(
                    item.Id, item.DisplayName, "解析下载源", null, 0, null, TimeSpan.Zero,
                    $"正在获取 {item.DisplayName} 最新下载链接…"));

                var resolvedSources = await ResolveSourcesAsync(item.Id, cancellationToken);
                string localFile = Path.Combine(tempRoot, GetDownloadFileName(item.Id));

                var dlProgress = new Progress<DownloadProgress>(p =>
                {
                    double? pct = p.TotalBytes is > 0 ? p.BytesDownloaded * 100.0 / p.TotalBytes.Value : null;
                    string msg = !string.IsNullOrWhiteSpace(p.StatusMessage)
                        ? p.StatusMessage
                        : $"正在下载 {item.DisplayName}…";
                    progress?.Report(new InstallStepProgress(
                        item.Id, item.DisplayName, "下载中", pct, p.BytesPerSecond,
                        p.SourceLabel, p.ZeroSpeedDuration, msg));
                });

                var dlResult = await _downloader.DownloadAsync(
                    resolvedSources,
                    localFile,
                    item.ManualPageUrl,
                    dlProgress,
                    onStalled,
                    cancellationToken: cancellationToken);

                if (!dlResult.Succeeded || string.IsNullOrWhiteSpace(dlResult.DestinationPath))
                {
                    manualUrls.Add(item.ManualPageUrl);
                    progress?.Report(new InstallStepProgress(
                        item.Id, item.DisplayName, "需要手动下载", null, 0, null, TimeSpan.Zero,
                        $"{item.DisplayName} 未自动完成，请访问 {item.ManualPageUrl} 手动下载安装。"));
                    return new DependencyInstallSummary(false, true, installed, manualUrls, [], dlResult.ErrorMessage);
                }

                progress?.Report(new InstallStepProgress(
                    item.Id, item.DisplayName, "安装中", 100, 0, dlResult.UsedSource?.Label, TimeSpan.Zero,
                    $"正在静默安装 {item.DisplayName}，请稍候…"));

                var addedDir = await ExecuteInstallAsync(item.Id, dlResult.DestinationPath, cancellationToken);
                if (!string.IsNullOrWhiteSpace(addedDir))
                {
                    pathDirsToAdd.Add(addedDir);
                }

                installed.Add(item.DisplayName);
                progress?.Report(new InstallStepProgress(
                    item.Id, item.DisplayName, "完成", 100, 0, dlResult.UsedSource?.Label, TimeSpan.Zero,
                    $"{item.DisplayName} 安装完成。"));
            }

            IReadOnlyList<string> addedPathEntries = [];
            if (OperatingSystem.IsWindows() && pathDirsToAdd.Count > 0)
            {
                try
                {
                    var (_, added) = SystemPathManager.EnsureInMachinePath(pathDirsToAdd);
                    addedPathEntries = added;
                }
                catch
                {
                    // Caller can warn if elevation is unavailable.
                }
            }

            SystemPathManager.RefreshCurrentProcessPath();
            return new DependencyInstallSummary(true, false, installed, manualUrls, addedPathEntries, null);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Best effort temp cleanup.
            }
        }
    }

    private static string GetDownloadFileName(DependencyId id) => id switch
    {
        DependencyId.NodeJs => "node-v26-x64.msi",
        DependencyId.FFmpeg => "ffmpeg-win64.zip",
        DependencyId.Git => "Git-64-bit.exe",
        DependencyId.VcRedist => "vc_redist.x64.exe",
        _ => "dependency.bin"
    };

    private async Task<IReadOnlyList<DownloadSource>> ResolveSourcesAsync(DependencyId id, CancellationToken ct) =>
        id switch
        {
            DependencyId.NodeJs => await ResolveNodeSourcesAsync(ct),
            DependencyId.Git => await ResolveGitSourcesAsync(ct),
            _ => DependencyCatalog.Get(id).Sources
        };

    private async Task<IReadOnlyList<DownloadSource>> ResolveNodeSourcesAsync(CancellationToken ct)
    {
        var result = new List<DownloadSource>();
        string? officialMsi = await TryFindNode26MsiUrlAsync("https://nodejs.org/dist/index.json", "https://nodejs.org/dist", ct);
        if (!string.IsNullOrWhiteSpace(officialMsi))
        {
            result.Add(new DownloadSource("官方源 (nodejs.org)", officialMsi, IsMirror: false));
        }

        string? mirrorMsi = await TryFindNode26MsiUrlAsync("https://npmmirror.com/mirrors/node/index.json", "https://npmmirror.com/mirrors/node", ct);
        if (!string.IsNullOrWhiteSpace(mirrorMsi))
        {
            result.Add(new DownloadSource("国内镜像 (npmmirror)", mirrorMsi, IsMirror: true));
        }
        else if (!string.IsNullOrWhiteSpace(officialMsi))
        {
            result.Add(new DownloadSource("国内镜像 (npmmirror)",
                officialMsi.Replace("https://nodejs.org/dist", "https://npmmirror.com/mirrors/node", StringComparison.OrdinalIgnoreCase),
                IsMirror: true));
        }

        return result.Count > 0 ? result : DependencyCatalog.Get(DependencyId.NodeJs).Sources;
    }

    private async Task<string?> TryFindNode26MsiUrlAsync(string indexUrl, string baseUrl, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, indexUrl);
            req.Headers.UserAgent.ParseAdd("TELAS-Setup/1.0");
            using var resp = await _httpClient.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                string? ver = elem.TryGetProperty("version", out var v) ? v.GetString() : null;
                if (string.IsNullOrWhiteSpace(ver)) continue;
                int? major = DependencyChecker.ParseMajorVersion(ver);
                if (major >= DependencyCatalog.RequiredNodeMajor)
                {
                    return $"{baseUrl}/{ver}/node-{ver}-x64.msi";
                }
            }
        }
        catch
        {
            // Fall through to mirror or catalog fallback.
        }
        return null;
    }

    private async Task<IReadOnlyList<DownloadSource>> ResolveGitSourcesAsync(CancellationToken ct)
    {
        var result = new List<DownloadSource>();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/git-for-windows/git/releases/latest");
            req.Headers.UserAgent.ParseAdd("TELAS-Setup/1.0");
            using var resp = await _httpClient.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (doc.RootElement.TryGetProperty("assets", out var assets))
                {
                    foreach (var asset in assets.EnumerateArray())
                    {
                        string? name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                        string? url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                        if (name is not null && url is not null && GitExeRegex().IsMatch(name))
                        {
                            result.Add(new DownloadSource("官方源 (GitHub)", url, IsMirror: false));
                            result.Add(new DownloadSource("国内代理 (gh-proxy.com)", "https://gh-proxy.com/" + url, IsMirror: true));
                            break;
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall back to npmmirror resolution below.
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://registry.npmmirror.com/-/binary/git-for-windows/");
            req.Headers.UserAgent.ParseAdd("TELAS-Setup/1.0");
            using var resp = await _httpClient.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                var stableDir = doc.RootElement.EnumerateArray()
                    .Where(e => e.TryGetProperty("type", out var t) && t.GetString() == "dir")
                    .Select(e => (
                        Name: e.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                        Date: e.TryGetProperty("date", out var d) ? d.GetString() ?? "" : ""))
                    .Where(x => !x.Name.Contains("rc", StringComparison.OrdinalIgnoreCase) &&
                                !x.Name.Contains("beta", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(x => x.Date, StringComparer.Ordinal)
                    .LastOrDefault();

                if (!string.IsNullOrWhiteSpace(stableDir.Name))
                {
                    using var dirResp = await _httpClient.GetAsync($"https://registry.npmmirror.com/-/binary/git-for-windows/{stableDir.Name}", ct);
                    if (dirResp.IsSuccessStatusCode)
                    {
                        await using var dirStream = await dirResp.Content.ReadAsStreamAsync(ct);
                        using var dirDoc = await JsonDocument.ParseAsync(dirStream, cancellationToken: ct);
                        foreach (var f in dirDoc.RootElement.EnumerateArray())
                        {
                            string? name = f.TryGetProperty("name", out var n) ? n.GetString() : null;
                            string? url = f.TryGetProperty("url", out var u) ? u.GetString() : null;
                            if (name is not null && url is not null && GitExeRegex().IsMatch(name))
                            {
                                result.Add(new DownloadSource("国内镜像 (npmmirror)", url, IsMirror: true));
                                break;
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            // Ignore; caller will use whatever was resolved.
        }

        return result.Count > 0 ? result : DependencyCatalog.Get(DependencyId.Git).Sources;
    }

    private static async Task<string?> ExecuteInstallAsync(DependencyId id, string installerPath, CancellationToken ct) =>
        id switch
        {
            DependencyId.NodeJs => await RunInstallerAsync("msiexec.exe", $"/i \"{installerPath}\" /qn /norestart",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs"), ct),
            DependencyId.Git => await RunInstallerAsync(installerPath, "/VERYSILENT /NORESTART /NOCANCEL /SP-",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd"), ct),
            DependencyId.VcRedist => await RunInstallerAsync(installerPath, "/install /quiet /norestart", null, ct),
            DependencyId.FFmpeg => InstallFFmpegZip(installerPath),
            _ => null
        };

    private static async Task<string?> RunInstallerAsync(string fileName, string args, string? pathDir, CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        if (!proc.Start()) throw new InvalidOperationException($"无法启动安装程序：{fileName}");
        await proc.WaitForExitAsync(ct);
        if (proc.ExitCode is not (0 or 3010 or 1638))
        {
            throw new InvalidOperationException($"安装程序 {Path.GetFileName(fileName)} 退出码为 {proc.ExitCode}");
        }
        return pathDir;
    }

    private static string InstallFFmpegZip(string zipPath)
    {
        string targetRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FFmpeg");
        string extractTemp = Path.Combine(Path.GetTempPath(), "telas-ffmpeg-" + Guid.NewGuid().ToString("N"));
        try
        {
            ZipFile.ExtractToDirectory(zipPath, extractTemp, overwriteFiles: true);
            string? ffmpegExe = Directory.EnumerateFiles(extractTemp, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault()
                                ?? throw new InvalidOperationException("压缩包中未找到 ffmpeg.exe。");

            string srcBin = Path.GetDirectoryName(ffmpegExe)!;
            string destBin = Path.Combine(targetRoot, "bin");
            Directory.CreateDirectory(destBin);

            foreach (var file in Directory.EnumerateFiles(srcBin))
            {
                File.Copy(file, Path.Combine(destBin, Path.GetFileName(file)), overwrite: true);
            }
            return destBin;
        }
        finally
        {
            try
            {
                if (Directory.Exists(extractTemp)) Directory.Delete(extractTemp, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup failures.
            }
        }
    }
}
