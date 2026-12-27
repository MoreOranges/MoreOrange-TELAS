using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using TELAS.Core.Downloads;
using TELAS.Core.Models;
using TELAS.Core.Runtime;
using TELAS.Core.SystemCheck;

namespace TELAS.Core.Install;

public sealed record InstallRequest(
    string SetupSourceDir,
    string InstallDir,
    bool InstallClientAndWebUi,
    bool InstallRequiredModels,
    IReadOnlyList<ModelAsset> OptionalModels);

public sealed record InstallProgressReport(
    double Percent,
    string Stage,
    string Detail,
    double BytesPerSecond = 0);

public sealed record InstallOutcome(
    bool Succeeded,
    bool HasManualModelsPending,
    string InstallDir,
    IReadOnlyList<string> ImportedModels,
    IReadOnlyList<string> DownloadedModels,
    IReadOnlyList<string> ManualModelUrls,
    string? ErrorMessage);

public sealed class TelasInstaller
{
    private const string UninstallRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\TELAS";
    private readonly ResilientDownloader _downloader;

    public TelasInstaller(ResilientDownloader? downloader = null)
    {
        _downloader = downloader ?? new ResilientDownloader();
    }

    public static string BuildDefaultConfigJson(string installDir, int? detectedVramMiB = null)
    {
        string full = Path.GetFullPath(installDir);
        var config = new
        {
            modelsDir = Path.Combine(full, "models"),
            outputsDir = Path.Combine(full, "outputs"),
            uploadsDir = Path.Combine(full, "uploads"),
            telaPath = Path.Combine(full, "bin", "tela", "tela.exe"),
            engineMode = "auto",
            servePort = 8765,
            residentEngine = true,
            defaultVramBudget = MemoryOptimizer.RecommendVramBudget(detectedVramMiB)
        };
        return JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    public async Task<InstallOutcome> InstallAsync(
        InstallRequest request,
        IProgress<InstallProgressReport>? progress = null,
        Func<StallPromptContext, Task<StallResolution>>? onStalled = null,
        CancellationToken cancellationToken = default)
    {
        string installDir = Path.GetFullPath(request.InstallDir);
        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(Path.Combine(installDir, "models"));
        Directory.CreateDirectory(Path.Combine(installDir, "outputs"));
        Directory.CreateDirectory(Path.Combine(installDir, "uploads"));
        Directory.CreateDirectory(Path.Combine(installDir, "data"));

        var importedModels = new List<string>();
        var downloadedModels = new List<string>();
        var manualUrls = new List<string>();

        var modelsToInstall = new List<ModelAsset>();
        if (request.InstallRequiredModels) modelsToInstall.AddRange(ModelCatalog.Required);
        modelsToInstall.AddRange(request.OptionalModels);

        double clientShare = request.InstallClientAndWebUi
            ? (modelsToInstall.Count > 0 ? 35.0 : 95.0)
            : 0.0;
        double modelShare = modelsToInstall.Count > 0 ? (95.0 - clientShare) : 0.0;

        try
        {
            if (request.InstallClientAndWebUi)
            {
                string payloadZip = Path.Combine(request.SetupSourceDir, "payload.zip");
                if (!File.Exists(payloadZip))
                {
                    return new InstallOutcome(false, false, installDir, importedModels, downloadedModels, manualUrls,
                        $"未在安装目录找到 payload.zip：{payloadZip}");
                }

                await ExtractPayloadAsync(payloadZip, installDir, clientShare, progress, cancellationToken);

                // Write clean default config pointing modelsDir to <installDir>\models (no hardcoded E:\ComfyUI-aki-v3)
                // and auto-selecting defaultVramBudget from the detected NVIDIA GPU VRAM.
                int? detectedVramMiB = TryDetectPrimaryNvidiaVramMiB(installDir);
                string configPath = Path.Combine(installDir, "data", "config.json");
                await File.WriteAllTextAsync(configPath, BuildDefaultConfigJson(installDir, detectedVramMiB), cancellationToken);
            }

            if (modelsToInstall.Count > 0)
            {
                string localModelsRoot = Path.Combine(request.SetupSourceDir, "models");
                double perModel = modelShare / modelsToInstall.Count;

                for (int i = 0; i < modelsToInstall.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var model = modelsToInstall[i];
                    double basePct = clientShare + i * perModel;

                    string localSource = Path.Combine(localModelsRoot, model.RelativePath);
                    string destPath = Path.Combine(installDir, "models", model.RelativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

                    if (File.Exists(localSource))
                    {
                        if (string.Equals(Path.GetFullPath(localSource), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
                        {
                            progress?.Report(new InstallProgressReport(basePct + perModel, "导入本地模型",
                                $"模型已在目标目录，跳过复制：{model.DisplayName}"));
                        }
                        else
                        {
                            await CopyFileWithProgressAsync(localSource, destPath, model.DisplayName, basePct, perModel, progress, cancellationToken);
                        }
                        importedModels.Add(model.DisplayName);
                        continue;
                    }

                    var dlProgress = new Progress<DownloadProgress>(p =>
                    {
                        double ratio = p.TotalBytes is > 0 ? (double)p.BytesDownloaded / p.TotalBytes.Value : 0;
                        string msg = !string.IsNullOrWhiteSpace(p.StatusMessage)
                            ? p.StatusMessage
                            : $"正在下载 {model.DisplayName} [{p.SourceLabel}]";
                        progress?.Report(new InstallProgressReport(basePct + ratio * perModel, "下载模型", msg, p.BytesPerSecond));
                    });

                    var dlResult = await _downloader.DownloadAsync(
                        model.Sources,
                        destPath,
                        model.ManualPageUrl,
                        dlProgress,
                        onStalled,
                        cancellationToken: cancellationToken);

                    if (dlResult.Succeeded)
                    {
                        downloadedModels.Add(model.DisplayName);
                    }
                    else
                    {
                        manualUrls.Add($"{model.DisplayName}: {model.ManualPageUrl}");
                    }
                }
            }

            if (request.InstallClientAndWebUi && OperatingSystem.IsWindows())
            {
                progress?.Report(new InstallProgressReport(97, "创建快捷方式与卸载信息", "正在注册卸载入口…"));
                TryRegisterUninstaller(request.SetupSourceDir, installDir);
            }

            progress?.Report(new InstallProgressReport(100, "完成",
                manualUrls.Count > 0 ? "安装完成，部分模型需手动下载。" : "安装完成！"));

            return new InstallOutcome(true, manualUrls.Count > 0, installDir, importedModels, downloadedModels, manualUrls, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new InstallOutcome(false, false, installDir, importedModels, downloadedModels, manualUrls, ex.Message);
        }
    }

    private static int? TryDetectPrimaryNvidiaVramMiB(string installDir)
    {
        try
        {
            var snap = new WindowsHardwareProbe().Capture(installDir);
            return snap.Gpus.FirstOrDefault(g => g.IsNvidia)?.VramMiB;
        }
        catch
        {
            return null;
        }
    }

    private static async Task ExtractPayloadAsync(
        string payloadZip,
        string installDir,
        double weightPct,
        IProgress<InstallProgressReport>? progress,
        CancellationToken ct)
    {
        await Task.Run(() =>
        {
            using var archive = ZipFile.OpenRead(payloadZip);
            int total = Math.Max(archive.Entries.Count, 1);
            int done = 0;

            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                string targetPath = Path.GetFullPath(Path.Combine(installDir, entry.FullName));
                if (!targetPath.StartsWith(Path.GetFullPath(installDir), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"压缩包包含非法路径：{entry.FullName}");
                }

                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(targetPath);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                    entry.ExtractToFile(targetPath, overwrite: true);
                }

                done++;
                if (done % 25 == 0 || done == total)
                {
                    double pct = done * weightPct / total;
                    progress?.Report(new InstallProgressReport(pct, "安装 TELAS 本体", $"正在解压 ({done}/{total})：{entry.FullName}"));
                }
            }
        }, ct);
    }

    private static async Task CopyFileWithProgressAsync(
        string sourcePath,
        string destPath,
        string displayName,
        double basePct,
        double weightPct,
        IProgress<InstallProgressReport>? progress,
        CancellationToken ct)
    {
        var fi = new FileInfo(sourcePath);
        long total = Math.Max(fi.Length, 1);
        long copied = 0;
        var buffer = new byte[4 * 1024 * 1024]; // 4 MiB copy buffer for fast multi-GB model import
        var started = DateTimeOffset.UtcNow;

        await using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, useAsync: true);
        await using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, useAsync: true);

        int read;
        while ((read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
        {
            await dst.WriteAsync(buffer.AsMemory(0, read), ct);
            copied += read;
            double elapsed = Math.Max((DateTimeOffset.UtcNow - started).TotalSeconds, 0.05);
            double speed = copied / elapsed;
            double pct = basePct + (copied * weightPct / total);
            progress?.Report(new InstallProgressReport(pct, "导入本地模型",
                $"正在导入 {displayName}（{copied / (1024.0 * 1024.0 * 1024.0):F2}/{total / (1024.0 * 1024.0 * 1024.0):F2} GB）",
                speed));
        }
    }

    [SupportedOSPlatform("windows")]
    private static void TryRegisterUninstaller(string setupSourceDir, string installDir)
    {
        try
        {
            string setupExeSrc = Path.Combine(setupSourceDir, "TELAS-Setup.exe");
            string uninstallerCopy = Path.Combine(installDir, "TELAS-Uninstall.exe");
            if (File.Exists(setupExeSrc))
            {
                File.Copy(setupExeSrc, uninstallerCopy, overwrite: true);
            }

            using var key = Registry.LocalMachine.CreateSubKey(UninstallRegPath);
            key.SetValue("DisplayName", "TELAS AI 视频工作台");
            key.SetValue("DisplayVersion", "1.0.0");
            key.SetValue("Publisher", "TELAS Team");
            key.SetValue("InstallLocation", installDir);
            key.SetValue("UninstallString", $"\"{uninstallerCopy}\" --uninstall \"{installDir}\"");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        catch
        {
            // Non-fatal if registry write is unavailable in restricted environments.
        }
    }

    [SupportedOSPlatform("windows")]
    public static void Uninstall(string installDir, bool removeModelsAndOutputs)
    {
        try
        {
            Registry.LocalMachine.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false);
        }
        catch
        {
            // Ignore.
        }

        if (!Directory.Exists(installDir)) return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(installDir))
        {
            string name = Path.GetFileName(entry);
            if (!removeModelsAndOutputs &&
                (name.Equals("models", StringComparison.OrdinalIgnoreCase) ||
                 name.Equals("outputs", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            // Skip self if running from inside installDir; Windows deletes on reboot or user removes folder.
            if (name.Equals("TELAS-Uninstall.exe", StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true);
                else File.Delete(entry);
            }
            catch
            {
                // Best effort.
            }
        }
    }
}
