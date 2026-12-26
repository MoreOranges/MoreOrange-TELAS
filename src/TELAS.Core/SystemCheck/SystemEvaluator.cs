using System.Globalization;
using System.Text.RegularExpressions;

namespace TELAS.Core.SystemCheck;

/// <summary>
/// Evaluates a hardware snapshot against TELAS minimum &amp; recommended requirements.
/// Pure logic with no I/O so it can be unit-tested cleanly.
/// </summary>
public static partial class SystemEvaluator
{
    public const long GiB = 1024L * 1024L * 1024L;
    public const long MinBaseDiskBytes = 3L * GiB;
    public const long MinWithModelsDiskBytes = 33L * GiB;

    // Slight tolerance so 8 GB laptop GPUs (~8188 MiB) and 32 GB laptops (~31.7 GiB usable) are not falsely warned.
    public const int RecommendedVramMiB = 8000;
    public const long RecommendedRamMiB = 31L * 1024L;

    public static readonly Version MinCudaVersion = new(12, 8);
    public static readonly Version PackagedEngineCudaVersion = new(13, 0);

    [GeneratedRegex(@"\bRTX\s*(30|40|50)\d{2}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SupportedRtxRegex();

    public static SystemCheckResult Evaluate(HardwareSnapshot snapshot, SystemCheckOptions? options = null)
    {
        options ??= new SystemCheckOptions(TargetPath: snapshot.TargetPath);
        var items = new List<SystemCheckItem>();

        items.Add(EvaluateOs(snapshot));

        var primaryNvidia = SelectPrimaryNvidiaGpu(snapshot.Gpus);
        items.Add(EvaluateGpu(snapshot.Gpus, primaryNvidia));
        items.Add(EvaluateDriverCuda(primaryNvidia));
        items.Add(EvaluateVram(primaryNvidia));
        items.Add(EvaluateRam(snapshot.TotalRamMiB));
        items.Add(EvaluateDisk(snapshot.TargetPath, snapshot.FreeDiskBytes, options.IncludeModels, snapshot.AllDrives));

        bool hasFail = items.Any(i => i.Status == CheckStatus.Fail);
        bool hasWarn = items.Any(i => i.Status == CheckStatus.Warn);

        var verdict = hasFail
            ? SystemVerdict.Fail
            : hasWarn
                ? SystemVerdict.PassWithWarnings
                : SystemVerdict.Pass;

        string summary = verdict switch
        {
            SystemVerdict.Fail => "当前电脑未达到 TELA 的最低运行要求，建议退出安装。",
            SystemVerdict.PassWithWarnings => "当前电脑达到最低要求，可以继续安装，但存在需要关注的提醒。",
            _ => "当前电脑满足 TELA 全部运行要求，可以继续安装。"
        };

        return new SystemCheckResult(
            Verdict: verdict,
            CanProceed: !hasFail,
            Summary: summary,
            Snapshot: snapshot,
            Items: items,
            CheckedAtUtc: DateTimeOffset.UtcNow);
    }

    private static GpuInfo? SelectPrimaryNvidiaGpu(IReadOnlyList<GpuInfo> gpus) =>
        gpus.Where(g => g.IsNvidia)
            .OrderByDescending(g => IsSupportedRtxSeries(g.Name))
            .ThenByDescending(g => g.VramMiB)
            .FirstOrDefault();

    public static bool IsSupportedRtxSeries(string gpuName) =>
        !string.IsNullOrWhiteSpace(gpuName) && SupportedRtxRegex().IsMatch(gpuName);

    private static SystemCheckItem EvaluateOs(HardwareSnapshot snapshot)
    {
        if (snapshot.IsWindows64Bit)
        {
            return new SystemCheckItem(
                Key: "os",
                Title: "操作系统",
                Status: CheckStatus.Pass,
                DetectedValue: snapshot.OsDescription,
                Requirement: "Windows x86_64",
                Message: "满足 64 位 Windows 运行要求。");
        }

        return new SystemCheckItem(
            Key: "os",
            Title: "操作系统",
            Status: CheckStatus.Fail,
            DetectedValue: snapshot.OsDescription,
            Requirement: "Windows x86_64",
            Message: "TELA 仅支持 64 位 Windows 系统，建议退出安装。");
    }

    private static SystemCheckItem EvaluateGpu(IReadOnlyList<GpuInfo> gpus, GpuInfo? primaryNvidia)
    {
        if (primaryNvidia is null)
        {
            string detected = gpus.Count > 0
                ? string.Join(" / ", gpus.Select(g => g.Name))
                : "未检测到显卡";

            return new SystemCheckItem(
                Key: "gpu",
                Title: "显卡型号",
                Status: CheckStatus.Fail,
                DetectedValue: detected,
                Requirement: "NVIDIA RTX 30 / 40 / 50 系列",
                Message: "未检测到 NVIDIA 独立显卡，建议退出安装。");
        }

        if (!IsSupportedRtxSeries(primaryNvidia.Name))
        {
            return new SystemCheckItem(
                Key: "gpu",
                Title: "显卡型号",
                Status: CheckStatus.Fail,
                DetectedValue: primaryNvidia.Name,
                Requirement: "NVIDIA RTX 30 / 40 / 50 系列",
                Message: "TELA 预编译引擎仅支持 RTX 30 / 40 / 50 系列显卡，当前型号不受支持，建议退出安装。");
        }

        return new SystemCheckItem(
            Key: "gpu",
            Title: "显卡型号",
            Status: CheckStatus.Pass,
            DetectedValue: primaryNvidia.Name,
            Requirement: "NVIDIA RTX 30 / 40 / 50 系列",
            Message: "显卡型号受 TELA 预编译引擎支持。");
    }

    private static SystemCheckItem EvaluateDriverCuda(GpuInfo? primaryNvidia)
    {
        if (primaryNvidia is null)
        {
            return new SystemCheckItem(
                Key: "driver",
                Title: "NVIDIA 驱动 / CUDA",
                Status: CheckStatus.Fail,
                DetectedValue: "未检测到 NVIDIA 驱动",
                Requirement: "CUDA 12.8 及以上（内置引擎推荐 13.0+）",
                Message: "未检测到可用 NVIDIA 驱动，请先安装驱动后再试。");
        }

        var driverText = string.IsNullOrWhiteSpace(primaryNvidia.DriverVersion) ? "未知" : primaryNvidia.DriverVersion;
        if (!TryParseCudaVersion(primaryNvidia.CudaVersion, out var cudaVersion))
        {
            return new SystemCheckItem(
                Key: "driver",
                Title: "NVIDIA 驱动 / CUDA",
                Status: CheckStatus.Fail,
                DetectedValue: $"驱动 {driverText} / CUDA 未知",
                Requirement: "CUDA 12.8 及以上（内置引擎推荐 13.0+）",
                Message: "无法读取驱动支持的 CUDA 版本，请更新至最新 NVIDIA 驱动。");
        }

        string detected = $"驱动 {driverText} / CUDA {cudaVersion.Major}.{cudaVersion.Minor}";
        if (cudaVersion < MinCudaVersion)
        {
            return new SystemCheckItem(
                Key: "driver",
                Title: "NVIDIA 驱动 / CUDA",
                Status: CheckStatus.Fail,
                DetectedValue: detected,
                Requirement: "CUDA 12.8 及以上（内置引擎推荐 13.0+）",
                Message: "当前驱动支持的 CUDA 版本低于 12.8，不满足最低要求，建议升级驱动或退出安装。");
        }

        if (cudaVersion < PackagedEngineCudaVersion)
        {
            return new SystemCheckItem(
                Key: "driver",
                Title: "NVIDIA 驱动 / CUDA",
                Status: CheckStatus.Warn,
                DetectedValue: detected,
                Requirement: "CUDA 13.0 及以上（内置引擎）",
                Message: "当前驱动高于最低要求（12.8），但低于内置引擎要求的 CUDA 13.0。您可以继续安装，但升级驱动前无法生成视频。");
        }

        return new SystemCheckItem(
            Key: "driver",
            Title: "NVIDIA 驱动 / CUDA",
            Status: CheckStatus.Pass,
            DetectedValue: detected,
            Requirement: "CUDA 12.8 及以上（内置引擎推荐 13.0+）",
            Message: "驱动与 CUDA 版本满足内置引擎运行要求。");
    }

    private static SystemCheckItem EvaluateVram(GpuInfo? primaryNvidia)
    {
        if (primaryNvidia is null || primaryNvidia.VramMiB <= 0)
        {
            return new SystemCheckItem(
                Key: "vram",
                Title: "显存容量",
                Status: primaryNvidia is null ? CheckStatus.Fail : CheckStatus.Warn,
                DetectedValue: "未知",
                Requirement: "建议 8 GB 及以上（最低可流式运行）",
                Message: primaryNvidia is null
                    ? "未检测到 NVIDIA 显卡显存信息。"
                    : "未能读取显存容量，请确认 NVIDIA 驱动工作正常。");
        }

        double vramGiB = primaryNvidia.VramMiB / 1024.0;
        string detected = $"{vramGiB:F1} GB ({primaryNvidia.VramMiB} MiB)";

        if (primaryNvidia.VramMiB < RecommendedVramMiB)
        {
            return new SystemCheckItem(
                Key: "vram",
                Title: "显存容量",
                Status: CheckStatus.Warn,
                DetectedValue: detected,
                Requirement: "建议 8 GB 及以上",
                Message: "显存低于 8 GB，虽然可以继续安装并尝试低显存流式运行，但生成速度和分辨率可能受限。");
        }

        return new SystemCheckItem(
            Key: "vram",
            Title: "显存容量",
            Status: CheckStatus.Pass,
            DetectedValue: detected,
            Requirement: "建议 8 GB 及以上",
            Message: "显存容量充足。");
    }

    private static SystemCheckItem EvaluateRam(long totalRamMiB)
    {
        double ramGiB = totalRamMiB / 1024.0;
        string detected = totalRamMiB > 0 ? $"{ramGiB:F1} GB" : "未知";

        if (totalRamMiB <= 0)
        {
            return new SystemCheckItem(
                Key: "ram",
                Title: "系统内存",
                Status: CheckStatus.Warn,
                DetectedValue: detected,
                Requirement: "建议 32 GB 及以上",
                Message: "未能读取内存容量，建议确保至少有 32 GB 物理内存。");
        }

        if (totalRamMiB < RecommendedRamMiB)
        {
            return new SystemCheckItem(
                Key: "ram",
                Title: "系统内存",
                Status: CheckStatus.Warn,
                DetectedValue: detected,
                Requirement: "建议 32 GB 及以上",
                Message: "内存低于 32 GB，可以继续安装，但加载大模型时可能较慢或触发虚拟内存交换。");
        }

        return new SystemCheckItem(
            Key: "ram",
            Title: "系统内存",
            Status: CheckStatus.Pass,
            DetectedValue: detected,
            Requirement: "建议 32 GB 及以上",
            Message: "系统内存充足。");
    }

    private static SystemCheckItem EvaluateDisk(
        string targetPath,
        long freeDiskBytes,
        bool includeModels,
        IReadOnlyList<DriveSpaceInfo>? allDrives = null)
    {
        long requiredBytes = includeModels ? MinWithModelsDiskBytes : MinBaseDiskBytes;
        double requiredGiB = requiredBytes / (double)GiB;
        string reqText = includeModels
            ? $"至少 {requiredGiB:F0} GB（含 MiniMax H3 模型）"
            : $"至少 {requiredGiB:F0} GB（仅本体；加模型约 33 GB）";

        if (allDrives is { Count: > 0 })
        {
            string summary = string.Join("  ·  ", allDrives.Select(d =>
                $"{d.Name} 可用 {d.FreeBytes / (double)GiB:F1} GB"));
            var best = allDrives.OrderByDescending(d => d.FreeBytes).First();
            bool anyEnough = best.FreeBytes >= requiredBytes;
            bool anyModels = best.FreeBytes >= MinWithModelsDiskBytes;

            if (!anyEnough)
            {
                return new SystemCheckItem(
                    Key: "disk",
                    Title: "磁盘剩余空间",
                    Status: CheckStatus.Fail,
                    DetectedValue: summary,
                    Requirement: reqText,
                    Message: $"所有磁盘可用空间均不足 {requiredGiB:F0} GB（最大可用：{best.Name} {best.FreeBytes / (double)GiB:F1} GB），请清理空间后再安装。");
            }

            string okMsg = !includeModels && !anyModels
                ? $"可用空间足够安装本体（建议装到 {best.Name}）；若后续加模型需预留约 33 GB。"
                : $"空间充足（共检测 {allDrives.Count} 个磁盘，推荐安装到剩余最大的 {best.Name}，可用 {best.FreeBytes / (double)GiB:F1} GB）。";

            return new SystemCheckItem(
                Key: "disk",
                Title: "磁盘剩余空间",
                Status: CheckStatus.Pass,
                DetectedValue: summary,
                Requirement: reqText,
                Message: okMsg);
        }

        double freeGiB = freeDiskBytes / (double)GiB;
        string rootLabel = string.IsNullOrWhiteSpace(targetPath) ? "目标盘" : targetPath;
        string detected = $"{freeGiB:F1} GB 可用（{rootLabel}）";

        if (freeDiskBytes < requiredBytes)
        {
            return new SystemCheckItem(
                Key: "disk",
                Title: "磁盘剩余空间",
                Status: CheckStatus.Fail,
                DetectedValue: detected,
                Requirement: reqText,
                Message: $"可用空间不足 {requiredGiB:F0} GB，请清理空间或更换安装盘。");
        }

        string message = !includeModels && freeDiskBytes < MinWithModelsDiskBytes
            ? "足够安装 TELAS 本体；若后续下载 MiniMax H3 模型，需预留约 33 GB 可用空间。"
            : "磁盘剩余空间充足。";

        return new SystemCheckItem(
            Key: "disk",
            Title: "磁盘剩余空间",
            Status: CheckStatus.Pass,
            DetectedValue: detected,
            Requirement: reqText,
            Message: message);
    }

    public static bool TryParseCudaVersion(string? raw, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var match = Regex.Match(raw, @"(\d+)\.(\d+)", RegexOptions.CultureInvariant);
        if (!match.Success) return false;

        if (int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int major) &&
            int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minor))
        {
            version = new Version(major, minor);
            return true;
        }
        return false;
    }
}
