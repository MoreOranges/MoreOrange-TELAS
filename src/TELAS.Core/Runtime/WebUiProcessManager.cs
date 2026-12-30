using System.Diagnostics;
using System.Text;
using System.Text.Json;

using TELAS.Core.Network;

namespace TELAS.Core.Runtime;

public sealed record TelasPaths(
    string BaseDir,
    string ModelsDir,
    string OutputsDir,
    string DataDir,
    string ServerEntryPath);

public sealed record WebUiStatus(
    bool IsRunning,
    bool IsHealthy,
    int? ProcessId,
    string Url,
    string? Message);

/// <summary>
/// Manages the lifecycle of the local Tela WebUI Node.js server (port 3001),
/// replacing 启动 Tela WebUI.bat. Reused by both TELAS.Launcher and telas-cli.
/// </summary>
public sealed class WebUiProcessManager : IDisposable
{
    public const int DefaultPort = 3001;
    public const string DefaultUrl = "http://127.0.0.1:3001";

    private readonly string _baseDir;
    private readonly HttpClient _httpClient;
    private readonly object _logLock = new();
    private readonly Queue<string> _recentLogs = new();
    private const int MaxLogLines = 200;

    private Process? _process;

    public event Action<string>? LogReceived;
    public event Action<WebUiStatus>? StatusChanged;

    public WebUiProcessManager(string baseDir, HttpClient? httpClient = null)
    {
        _baseDir = Path.GetFullPath(baseDir);
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
    }

    public static TelasPaths ResolveConfiguredPaths(string baseDir)
    {
        string fullBase = Path.GetFullPath(baseDir);
        string dataDir = Path.Combine(fullBase, "data");
        string modelsDir = Path.Combine(fullBase, "models");
        string outputsDir = Path.Combine(fullBase, "outputs");
        string serverEntry = Path.Combine(fullBase, "server", "dist", "src", "index.js");

        string configPath = Path.Combine(dataDir, "config.json");
        if (File.Exists(configPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(configPath, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("modelsDir", out var m) && !string.IsNullOrWhiteSpace(m.GetString()))
                {
                    modelsDir = m.GetString()!;
                }
                if (doc.RootElement.TryGetProperty("outputsDir", out var o) && !string.IsNullOrWhiteSpace(o.GetString()))
                {
                    outputsDir = o.GetString()!;
                }
            }
            catch
            {
                // Fall back to default installDir subpaths if config.json is malformed.
            }
        }

        return new TelasPaths(fullBase, modelsDir, outputsDir, dataDir, serverEntry);
    }

    public TelasPaths GetPaths() => ResolveConfiguredPaths(_baseDir);

    public IReadOnlyList<string> GetRecentLogs()
    {
        lock (_logLock)
        {
            return _recentLogs.ToList();
        }
    }

    public void ClearLogs()
    {
        lock (_logLock)
        {
            _recentLogs.Clear();
        }
    }

    public async Task<bool> IsHealthyAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _httpClient.GetAsync($"{DefaultUrl}/api/health", ct);
            if (!resp.IsSuccessStatusCode) return false;
            string body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean();
        }
        catch
        {
            return false;
        }
    }

    public async Task<WebUiStatus> GetStatusAsync(CancellationToken ct = default)
    {
        bool healthy = await IsHealthyAsync(ct);
        bool running = _process is { HasExited: false } || healthy;
        int? pid = _process is { HasExited: false } ? _process.Id : null;
        string msg = healthy ? "运行中" : running ? "启动中…" : "已停止";
        return new WebUiStatus(running, healthy, pid, DefaultUrl, msg);
    }

    public async Task<WebUiStatus> StartAsync(CancellationToken ct = default)
    {
        if (await IsHealthyAsync(ct))
        {
            EmitLog("[TELAS] 检测到 Tela WebUI 已在运行。");
            var existing = new WebUiStatus(true, true, _process is { HasExited: false } ? _process.Id : null, DefaultUrl, "运行中");
            StatusChanged?.Invoke(existing);
            return existing;
        }

        var paths = GetPaths();
        if (!File.Exists(paths.ServerEntryPath))
        {
            string msg = $"未找到后端入口文件：{paths.ServerEntryPath}";
            EmitLog($"[ERROR] {msg}");
            var failed = new WebUiStatus(false, false, null, DefaultUrl, msg);
            StatusChanged?.Invoke(failed);
            return failed;
        }

        Directory.CreateDirectory(paths.DataDir);
        EmitLog($"[TELAS] 正在启动 Tela WebUI ({paths.ServerEntryPath})…");

        var startInfo = new ProcessStartInfo
        {
            FileName = "node.exe",
            Arguments = $"\"{paths.ServerEntryPath}\"",
            WorkingDirectory = paths.BaseDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.Environment["PORT"] = DefaultPort.ToString();
        var proxy = ProxySettings.LoadFromDataDir(paths.DataDir);
        ProxySettings.ApplyToProcessEnvironment(startInfo, proxy);
        if (proxy.BuildProxyUri() is { } proxyUri)
        {
            EmitLog($"[TELAS] 已为 WebUI/引擎注入代理：{proxyUri}");
        }

        var proc = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) EmitLog(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) EmitLog($"[STDERR] {e.Data}"); };
        proc.Exited += (_, _) =>
        {
            EmitLog($"[TELAS] 服务已退出，退出码：{proc.ExitCode}");
            StatusChanged?.Invoke(new WebUiStatus(false, false, null, DefaultUrl, $"已退出 ({proc.ExitCode})"));
        };

        try
        {
            if (!proc.Start())
            {
                throw new InvalidOperationException("无法启动 node.exe 进程。");
            }
        }
        catch (Exception ex)
        {
            string msg = $"启动失败：{ex.Message}";
            EmitLog($"[ERROR] {msg}");
            var failed = new WebUiStatus(false, false, null, DefaultUrl, msg);
            StatusChanged?.Invoke(failed);
            return failed;
        }

        _process = proc;
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        StatusChanged?.Invoke(new WebUiStatus(true, false, proc.Id, DefaultUrl, "启动中…"));

        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (DateTimeOffset.UtcNow < deadline && !proc.HasExited)
        {
            ct.ThrowIfCancellationRequested();
            if (await IsHealthyAsync(ct))
            {
                EmitLog($"[TELAS] 服务已就绪：{DefaultUrl}");
                var ready = new WebUiStatus(true, true, proc.Id, DefaultUrl, "运行中");
                StatusChanged?.Invoke(ready);
                return ready;
            }
            await Task.Delay(400, ct);
        }

        Stop();
        var timeout = new WebUiStatus(false, false, null, DefaultUrl, "启动超时，请查看控制台日志。");
        StatusChanged?.Invoke(timeout);
        return timeout;
    }

    public void Stop()
    {
        var proc = _process;
        _process = null;
        if (proc is null) return;

        try
        {
            if (!proc.HasExited)
            {
                EmitLog("[TELAS] 正在停止 Tela WebUI 服务…");
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(5000);
            }
        }
        catch (Exception ex)
        {
            EmitLog($"[WARN] 停止服务时出现提示：{ex.Message}");
        }
        finally
        {
            proc.Dispose();
            StatusChanged?.Invoke(new WebUiStatus(false, false, null, DefaultUrl, "已停止"));
        }
    }

    private void EmitLog(string line)
    {
        string timestamped = $"[{DateTime.Now:HH:mm:ss}] {line}";
        lock (_logLock)
        {
            _recentLogs.Enqueue(timestamped);
            while (_recentLogs.Count > MaxLogLines) _recentLogs.Dequeue();
        }
        LogReceived?.Invoke(timestamped);
    }

    public void Dispose()
    {
        Stop();
        _httpClient.Dispose();
    }
}
