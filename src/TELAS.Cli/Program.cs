using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using TELAS.Core.Dependencies;
using TELAS.Core.Runtime;
using TELAS.Core.SystemCheck;
using TELAS.Core.Updates;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

var jsonOptions = new JsonSerializerOptions
{
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
};

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        name = "telas-cli",
        version = "1.0.0",
        commands = new[]
        {
            "status [--dir <installDir>]",
            "check-system [--path <dir>] [--include-models]",
            "check-deps",
            "list-updates [--dir <installDir>]",
            "update --version <tag> [--dir <installDir>]",
            "rollback [--dir <installDir>]",
            "open-models [--dir <installDir>]",
            "open-outputs [--dir <installDir>]",
            "mcp [--dir <installDir>]"
        }
    }, jsonOptions));
    return 0;
}

string GetArgValue(string name, string defaultValue)
{
    for (int i = 1; i < args.Length - 1; i++)
    {
        if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
    }
    return defaultValue;
}

string installDir = GetArgValue("--dir", AppContext.BaseDirectory);

switch (args[0].ToLowerInvariant())
{
    case "status":
    {
        var paths = WebUiProcessManager.ResolveConfiguredPaths(installDir);
        using var mgr = new WebUiProcessManager(installDir);
        var status = await mgr.GetStatusAsync();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            paths,
            engineVersion = TelaEngineUpdater.ReadInstalledVersion(installDir),
            hasEngineBackup = TelaEngineUpdater.HasBackup(installDir),
            webUi = status
        }, jsonOptions));
        return 0;
    }

    case "check-system":
    {
        string targetPath = GetArgValue("--path", installDir);
        bool includeModels = args.Any(a => a.Equals("--include-models", StringComparison.OrdinalIgnoreCase));
        var probe = new WindowsHardwareProbe();
        var snapshot = probe.Capture(targetPath);
        var result = SystemEvaluator.Evaluate(snapshot, new SystemCheckOptions(targetPath, includeModels));
        Console.WriteLine(JsonSerializer.Serialize(result, jsonOptions));
        return result.CanProceed ? 0 : 2;
    }

    case "check-deps":
    {
        var result = DependencyChecker.CheckAll();
        Console.WriteLine(JsonSerializer.Serialize(result, jsonOptions));
        return result.HasBlockingIssues ? 2 : 0;
    }

    case "list-updates":
    {
        var updater = new TelaEngineUpdater();
        var list = await updater.FetchVersionListAsync(installDir, previousCount: 2);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            currentVersion = TelaEngineUpdater.ReadInstalledVersion(installDir),
            releases = list
        }, jsonOptions));
        return 0;
    }

    case "update":
    {
        string version = GetArgValue("--version", "");
        if (string.IsNullOrWhiteSpace(version))
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { error = "请通过 --version <tag> 指定目标版本。" }, jsonOptions));
            return 1;
        }
        var updater = new TelaEngineUpdater();
        var list = await updater.FetchVersionListAsync(installDir, previousCount: 2);
        var target = list.FirstOrDefault(r =>
            TelaEngineUpdater.NormalizeTag(r.TagName).Equals(TelaEngineUpdater.NormalizeTag(version), StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { error = $"未在可切换列表中找到版本：{version}" }, jsonOptions));
            return 1;
        }
        var res = await updater.InstallReleaseAsync(installDir, target);
        Console.WriteLine(JsonSerializer.Serialize(res, jsonOptions));
        return res.Succeeded ? 0 : 2;
    }

    case "rollback":
    {
        var res = TelaEngineUpdater.RollbackPrevious(installDir);
        Console.WriteLine(JsonSerializer.Serialize(res, jsonOptions));
        return res.Succeeded ? 0 : 2;
    }

    case "open-models":
    {
        var dir = WebUiProcessManager.ResolveConfiguredPaths(installDir).ModelsDir;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, path = dir }, jsonOptions));
        return 0;
    }

    case "open-outputs":
    {
        var dir = WebUiProcessManager.ResolveConfiguredPaths(installDir).OutputsDir;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, path = dir }, jsonOptions));
        return 0;
    }

    case "pack-zip":
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { error = "用法: telas-cli pack-zip <sourceDir> <destZip>" }, jsonOptions));
            return 1;
        }
        string srcDir = Path.GetFullPath(args[1]);
        string destZip = Path.GetFullPath(args[2]);
        if (File.Exists(destZip)) File.Delete(destZip);
        ZipFile.CreateFromDirectory(srcDir, destZip, CompressionLevel.Optimal, includeBaseDirectory: false);
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, zip = destZip, sizeBytes = new FileInfo(destZip).Length }, jsonOptions));
        return 0;
    }

    case "mcp":
        await RunMcpServerAsync(installDir, jsonOptions);
        return 0;

    default:
        Console.Error.WriteLine(JsonSerializer.Serialize(new { error = $"Unknown command: {args[0]}" }, jsonOptions));
        return 1;
}

static async Task RunMcpServerAsync(string defaultDir, JsonSerializerOptions jsonOptions)
{
    var compactJson = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    var toolDefs = new object[]
    {
        new { name = "telas_status", description = "查看 TELAS 安装状态、引擎版本、备份状态与 WebUI 健康状态。", inputSchema = new { type = "object", properties = new { dir = new { type = "string" } } } },
        new { name = "telas_check_system", description = "检测电脑配置（内存、显卡、显存、驱动/CUDA、磁盘）。", inputSchema = new { type = "object", properties = new { path = new { type = "string" }, includeModels = new { type = "boolean" } } } },
        new { name = "telas_check_deps", description = "检测 TELA 环境依赖（Node 26+、FFmpeg/ffprobe、Git、VC++、NVIDIA 驱动）。", inputSchema = new { type = "object", properties = new { } } },
        new { name = "telas_list_updates", description = "拉取 sfumato-ai/tela GitHub Releases（当前版本往前 2 个至最新版）。", inputSchema = new { type = "object", properties = new { dir = new { type = "string" } } } },
        new { name = "telas_update_engine", description = "下载并切换 sfumato-ai/tela 引擎版本（自动校验、备份旧版、失败自动回滚）。", inputSchema = new { type = "object", required = new[] { "version" }, properties = new { version = new { type = "string" }, dir = new { type = "string" } } } },
        new { name = "telas_rollback_engine", description = "一键回滚到上一版 TELA 引擎备份。", inputSchema = new { type = "object", properties = new { dir = new { type = "string" } } } },
        new { name = "telas_get_paths", description = "获取 modelsDir、outputsDir、dataDir 等目录路径。", inputSchema = new { type = "object", properties = new { dir = new { type = "string" } } } }
    };

    string? line;
    while ((line = await Console.In.ReadLineAsync()) is not null)
    {
        if (string.IsNullOrWhiteSpace(line)) continue;
        JsonNode? req;
        try { req = JsonNode.Parse(line); } catch { continue; }
        if (req is null) continue;

        string? method = req["method"]?.GetValue<string>();
        var idNode = req["id"];

        if (method == "initialize")
        {
            WriteRpcResult(idNode, new
            {
                protocolVersion = "2024-11-05",
                capabilities = new { tools = new { } },
                serverInfo = new { name = "telas-mcp", version = "1.0.0" }
            }, compactJson);
        }
        else if (method == "ping")
        {
            WriteRpcResult(idNode, new { }, compactJson);
        }
        else if (method == "tools/list")
        {
            WriteRpcResult(idNode, new { tools = toolDefs }, compactJson);
        }
        else if (method == "tools/call")
        {
            string? toolName = req["params"]?["name"]?.GetValue<string>();
            var toolArgs = req["params"]?["arguments"];
            string dir = toolArgs?["dir"]?.GetValue<string>() ?? defaultDir;

            try
            {
                object payload = toolName switch
                {
                    "telas_status" => await GetStatusPayloadAsync(dir),
                    "telas_check_system" => SystemEvaluator.Evaluate(
                        new WindowsHardwareProbe().Capture(toolArgs?["path"]?.GetValue<string>() ?? dir),
                        new SystemCheckOptions(
                            toolArgs?["path"]?.GetValue<string>() ?? dir,
                            toolArgs?["includeModels"]?.GetValue<bool>() ?? false)),
                    "telas_check_deps" => DependencyChecker.CheckAll(),
                    "telas_list_updates" => await new TelaEngineUpdater().FetchVersionListAsync(dir, 2),
                    "telas_update_engine" => await UpdateEngineToolAsync(dir, toolArgs?["version"]?.GetValue<string>() ?? ""),
                    "telas_rollback_engine" => TelaEngineUpdater.RollbackPrevious(dir),
                    "telas_get_paths" => WebUiProcessManager.ResolveConfiguredPaths(dir),
                    _ => throw new InvalidOperationException($"未知工具：{toolName}")
                };

                WriteRpcResult(idNode, new
                {
                    content = new[] { new { type = "text", text = JsonSerializer.Serialize(payload, jsonOptions) } }
                }, compactJson);
            }
            catch (Exception ex)
            {
                WriteRpcResult(idNode, new
                {
                    isError = true,
                    content = new[] { new { type = "text", text = ex.Message } }
                }, compactJson);
            }
        }
    }
}

static async Task<object> GetStatusPayloadAsync(string dir)
{
    using var mgr = new WebUiProcessManager(dir);
    return new
    {
        paths = WebUiProcessManager.ResolveConfiguredPaths(dir),
        engineVersion = TelaEngineUpdater.ReadInstalledVersion(dir),
        hasEngineBackup = TelaEngineUpdater.HasBackup(dir),
        webUi = await mgr.GetStatusAsync()
    };
}

static async Task<object> UpdateEngineToolAsync(string dir, string version)
{
    var updater = new TelaEngineUpdater();
    var list = await updater.FetchVersionListAsync(dir, 2);
    var target = list.FirstOrDefault(r =>
        TelaEngineUpdater.NormalizeTag(r.TagName).Equals(TelaEngineUpdater.NormalizeTag(version), StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"未在可切换列表中找到版本：{version}");
    return await updater.InstallReleaseAsync(dir, target);
}

static void WriteRpcResult(JsonNode? id, object result, JsonSerializerOptions options)
{
    var envelope = new
    {
        jsonrpc = "2.0",
        id,
        result
    };
    Console.WriteLine(JsonSerializer.Serialize(envelope, options));
    Console.Out.Flush();
}
