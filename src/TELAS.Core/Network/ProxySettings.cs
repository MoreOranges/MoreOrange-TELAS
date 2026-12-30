using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace TELAS.Core.Network;

public sealed record ProxyConfig(
    bool Enabled,
    string Protocol = "http",
    string Host = "127.0.0.1",
    int Port = 7890)
{
    public static ProxyConfig Default => new(false, "http", "127.0.0.1", 7890);

    public Uri? BuildProxyUri()
    {
        if (!Enabled) return null;
        string proto = NormalizeProtocol(Protocol);
        string host = (Host ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(host) || Port is < 1 or > 65535) return null;
        return new Uri($"{proto}://{host}:{Port}");
    }

    public (bool Valid, string? Error) Validate()
    {
        if (!Enabled) return (true, null);
        string proto = (Protocol ?? string.Empty).Trim().ToLowerInvariant();
        if (proto is not ("http" or "socks5"))
            return (false, "代理协议仅支持 http 或 socks5。");
        if (string.IsNullOrWhiteSpace(Host))
            return (false, "请输入代理主机地址（通常为 127.0.0.1）。");
        if (Port is < 1 or > 65535)
            return (false, "代理端口必须在 1–65535 之间。");
        return (true, null);
    }

    public static string NormalizeProtocol(string? raw) =>
        string.Equals(raw?.Trim(), "socks5", StringComparison.OrdinalIgnoreCase) ? "socks5" : "http";
}

public sealed record ConnectivityProbeItem(
    string Name,
    string Url,
    bool Ok,
    long LatencyMs,
    string Message);

public static class ProxySettings
{
    public const string FileName = "launcher-proxy.json";

    public static string GetConfigPath(string dataDir) => Path.Combine(dataDir, FileName);

    public static ProxyConfig LoadFromDataDir(string dataDir)
    {
        try
        {
            string path = GetConfigPath(dataDir);
            if (!File.Exists(path)) return ProxyConfig.Default;
            string json = File.ReadAllText(path, Encoding.UTF8);
            var parsed = JsonSerializer.Deserialize<ProxyConfig>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            return parsed is null
                ? ProxyConfig.Default
                : parsed with { Protocol = ProxyConfig.NormalizeProtocol(parsed.Protocol) };
        }
        catch
        {
            return ProxyConfig.Default;
        }
    }

    public static void SaveToDataDir(string dataDir, ProxyConfig config)
    {
        var (valid, err) = config.Validate();
        if (!valid) throw new ArgumentException(err ?? "代理配置无效。");
        Directory.CreateDirectory(dataDir);
        string path = GetConfigPath(dataDir);
        string json = JsonSerializer.Serialize(
            config with { Protocol = ProxyConfig.NormalizeProtocol(config.Protocol), Host = config.Host.Trim() },
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }

    public static HttpClient CreateHttpClient(ProxyConfig config, TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            UseProxy = config.Enabled && config.BuildProxyUri() is not null
        };

        var proxyUri = config.BuildProxyUri();
        if (proxyUri is not null)
        {
            handler.Proxy = new WebProxy(proxyUri);
        }

        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TELAS-Launcher/2.0");
        return client;
    }

    public static void ApplyToProcessEnvironment(ProcessStartInfo startInfo, ProxyConfig config)
    {
        var uri = config.BuildProxyUri();
        if (uri is not null)
        {
            string val = uri.ToString().TrimEnd('/');
            startInfo.Environment["HTTP_PROXY"] = val;
            startInfo.Environment["HTTPS_PROXY"] = val;
            startInfo.Environment["ALL_PROXY"] = val;
            startInfo.Environment["http_proxy"] = val;
            startInfo.Environment["https_proxy"] = val;
            startInfo.Environment["all_proxy"] = val;
            startInfo.Environment["NO_PROXY"] = "localhost,127.0.0.1,::1";
        }
        else
        {
            startInfo.Environment.Remove("HTTP_PROXY");
            startInfo.Environment.Remove("HTTPS_PROXY");
            startInfo.Environment.Remove("ALL_PROXY");
            startInfo.Environment.Remove("http_proxy");
            startInfo.Environment.Remove("https_proxy");
            startInfo.Environment.Remove("all_proxy");
        }
    }

    public static async Task<IReadOnlyList<ConnectivityProbeItem>> ProbeConnectivityAsync(
        ProxyConfig config,
        CancellationToken ct = default)
    {
        var targets = new (string Name, string Url)[]
        {
            ("GitHub", "https://github.com"),
            ("Hugging Face（国外）", "https://huggingface.co/api/models?limit=1"),
            ("hf-mirror（国内）", "https://hf-mirror.com/api/models?limit=1"),
        };

        using var client = CreateHttpClient(config, TimeSpan.FromSeconds(10));
        var tasks = targets.Select(async target =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, target.Url);
                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                sw.Stop();
                bool ok = (int)resp.StatusCode < 500;
                return new ConnectivityProbeItem(target.Name, target.Url, ok, sw.ElapsedMilliseconds,
                    ok ? $"连通正常（HTTP {(int)resp.StatusCode} · {sw.ElapsedMilliseconds} ms）"
                       : $"服务异常（HTTP {(int)resp.StatusCode}）");
            }
            catch (Exception ex)
            {
                sw.Stop();
                return new ConnectivityProbeItem(target.Name, target.Url, false, sw.ElapsedMilliseconds,
                    $"无法连接：{ex.Message}");
            }
        });

        return await Task.WhenAll(tasks);
    }
}
