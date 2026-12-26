using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using TELAS.Core.SystemCheck;

namespace TELAS.Core.Dependencies;

public interface IDependencyProbe
{
    string? GetCommandVersion(string fileName, string arguments = "--version");
    bool IsVcRedistX64Installed(out string? version);
    GpuInfo? GetPrimaryNvidiaGpu();
}

public sealed partial class WindowsDependencyProbe : IDependencyProbe
{
    public string? GetCommandVersion(string fileName, string arguments = "--version")
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            if (!process.Start()) return null;
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(5000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return null;
            }
            if (process.ExitCode != 0) return null;
            string combined = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
            return combined.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        }
        catch
        {
            return null;
        }
    }

    public bool IsVcRedistX64Installed(out string? version)
    {
        version = null;
        if (!OperatingSystem.IsWindows()) return false;
        return CheckVcRedistKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64", out version) ||
               CheckVcRedistKey(@"SOFTWARE\WOW6432Node\Microsoft\VisualStudio\14.0\VC\Runtimes\x64", out version);
    }

    [SupportedOSPlatform("windows")]
    private static bool CheckVcRedistKey(string subKeyPath, out string? version)
    {
        version = null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(subKeyPath);
            if (key is null) return false;
            var installed = key.GetValue("Installed");
            if (installed is int flag && flag == 1)
            {
                version = key.GetValue("Version")?.ToString();
                return true;
            }
        }
        catch
        {
            // Ignore registry access failures and report not found.
        }
        return false;
    }

    public GpuInfo? GetPrimaryNvidiaGpu()
    {
        var snapshot = new WindowsHardwareProbe().Capture(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
        return snapshot.Gpus.FirstOrDefault(g => g.IsNvidia);
    }
}

public static partial class DependencyChecker
{
    [GeneratedRegex(@"v?(\d+)\.(\d+)(?:\.(\d+))?", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    public static DependencyCheckResult CheckAll(IDependencyProbe? probe = null)
    {
        probe ??= new WindowsDependencyProbe();

        var items = new List<DependencyCheckItem>
        {
            CheckNodeJs(probe),
            CheckFFmpeg(probe),
            CheckVcRedist(probe),
            CheckNvidiaDriver(probe)
        };

        bool hasBlocking = items.Any(i => i.IsRequired && i.Status is DependencyStatus.Missing or DependencyStatus.Outdated);
        bool allReady = items.All(i => i.Status == DependencyStatus.Installed || !i.IsRequired);

        string summary = hasBlocking
            ? "检测到缺少或过期的必需环境依赖，建议点击确认自动下载并安装。"
            : allReady
                ? "TELA 所需环境依赖已全部就绪。"
                : "必需依赖已就绪，存在可选或版本提醒。";

        return new DependencyCheckResult(
            AllReady: allReady,
            HasBlockingIssues: hasBlocking,
            Summary: summary,
            Items: items,
            CheckedAtUtc: DateTimeOffset.UtcNow);
    }

    public static int? ParseMajorVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var match = VersionRegex().Match(raw);
        if (!match.Success) return null;
        return int.TryParse(match.Groups[1].Value, out int major) ? major : null;
    }

    private static DependencyCheckItem CheckNodeJs(IDependencyProbe probe)
    {
        var def = DependencyCatalog.Get(DependencyId.NodeJs);
        string? raw = probe.GetCommandVersion("node.exe", "--version");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new DependencyCheckItem(def.Id, def.DisplayName, DependencyStatus.Missing,
                null, def.Requirement, def.AutoInstallable,
                "未检测到 Node.js，需要安装 26.x 或更高版本。", def.ManualPageUrl, def.Sources);
        }

        int? major = ParseMajorVersion(raw);
        if (major is null || major < DependencyCatalog.RequiredNodeMajor)
        {
            return new DependencyCheckItem(def.Id, def.DisplayName, DependencyStatus.Outdated,
                raw, def.Requirement, def.AutoInstallable,
                $"当前版本 {raw} 低于要求的 Node.js {DependencyCatalog.RequiredNodeMajor}+。", def.ManualPageUrl, def.Sources);
        }

        return new DependencyCheckItem(def.Id, def.DisplayName, DependencyStatus.Installed,
            raw, def.Requirement, def.AutoInstallable,
            "Node.js 版本满足要求。", def.ManualPageUrl, def.Sources);
    }

    private static DependencyCheckItem CheckFFmpeg(IDependencyProbe probe)
    {
        var def = DependencyCatalog.Get(DependencyId.FFmpeg);
        string? ffmpeg = probe.GetCommandVersion("ffmpeg.exe", "-version");
        string? ffprobe = probe.GetCommandVersion("ffprobe.exe", "-version");

        if (string.IsNullOrWhiteSpace(ffmpeg) || string.IsNullOrWhiteSpace(ffprobe))
        {
            string missing = string.IsNullOrWhiteSpace(ffmpeg) && string.IsNullOrWhiteSpace(ffprobe)
                ? "ffmpeg 和 ffprobe"
                : string.IsNullOrWhiteSpace(ffmpeg) ? "ffmpeg" : "ffprobe";
            return new DependencyCheckItem(def.Id, def.DisplayName, DependencyStatus.Missing,
                null, def.Requirement, def.AutoInstallable,
                $"未在系统 PATH 中检测到 {missing}。", def.ManualPageUrl, def.Sources);
        }

        string shortVer = ffmpeg.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(2).FirstOrDefault() ?? ffmpeg;
        return new DependencyCheckItem(def.Id, def.DisplayName, DependencyStatus.Installed,
            shortVer, def.Requirement, def.AutoInstallable,
            "FFmpeg 与 ffprobe 已就绪。", def.ManualPageUrl, def.Sources);
    }

    private static DependencyCheckItem CheckGit(IDependencyProbe probe)
    {
        var def = DependencyCatalog.Get(DependencyId.Git);
        string? raw = probe.GetCommandVersion("git.exe", "--version");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new DependencyCheckItem(def.Id, def.DisplayName, DependencyStatus.Warning,
                null, def.Requirement, def.AutoInstallable,
                "未检测到 Git（可选组件，普通使用无需安装；仅开发者拉取源码时需要）。", def.ManualPageUrl, def.Sources, IsRequired: false);
        }

        return new DependencyCheckItem(def.Id, def.DisplayName, DependencyStatus.Installed,
            raw, def.Requirement, def.AutoInstallable,
            "Git 已就绪。", def.ManualPageUrl, def.Sources, IsRequired: false);
    }

    private static DependencyCheckItem CheckVcRedist(IDependencyProbe probe)
    {
        var def = DependencyCatalog.Get(DependencyId.VcRedist);
        if (!probe.IsVcRedistX64Installed(out string? version))
        {
            return new DependencyCheckItem(def.Id, def.DisplayName, DependencyStatus.Missing,
                null, def.Requirement, def.AutoInstallable,
                "未检测到 VC++ 2015-2022 x64 运行库。", def.ManualPageUrl, def.Sources);
        }

        return new DependencyCheckItem(def.Id, def.DisplayName, DependencyStatus.Installed,
            string.IsNullOrWhiteSpace(version) ? "已安装" : version, def.Requirement, def.AutoInstallable,
            "VC++ 运行库已就绪。", def.ManualPageUrl, def.Sources);
    }

    private static DependencyCheckItem CheckNvidiaDriver(IDependencyProbe probe)
    {
        var def = DependencyCatalog.Get(DependencyId.NvidiaDriver);
        var gpu = probe.GetPrimaryNvidiaGpu();
        if (gpu is null || !SystemEvaluator.TryParseCudaVersion(gpu.CudaVersion, out var cuda))
        {
            return new DependencyCheckItem(def.Id, def.DisplayName, DependencyStatus.Missing,
                gpu?.DriverVersion, def.Requirement, def.AutoInstallable,
                "未检测到可用 NVIDIA 驱动，请前往官网手动下载安装。", def.ManualPageUrl, def.Sources);
        }

        string verLabel = $"驱动 {gpu.DriverVersion ?? "未知"} / CUDA {cuda.Major}.{cuda.Minor}";
        if (cuda < SystemEvaluator.MinCudaVersion)
        {
            return new DependencyCheckItem(def.Id, def.DisplayName, DependencyStatus.Outdated,
                verLabel, def.Requirement, def.AutoInstallable,
                "驱动支持的 CUDA 版本低于 12.8，请前往 NVIDIA 官网手动更新驱动。", def.ManualPageUrl, def.Sources);
        }

        if (cuda < SystemEvaluator.PackagedEngineCudaVersion)
        {
            return new DependencyCheckItem(def.Id, def.DisplayName, DependencyStatus.Warning,
                verLabel, def.Requirement, def.AutoInstallable,
                "当前驱动高于 12.8 但低于内置引擎要求的 CUDA 13.0，升级驱动前无法生成视频。", def.ManualPageUrl, def.Sources);
        }

        return new DependencyCheckItem(def.Id, def.DisplayName, DependencyStatus.Installed,
            verLabel, def.Requirement, def.AutoInstallable,
            "NVIDIA 驱动满足运行要求。", def.ManualPageUrl, def.Sources);
    }
}
