using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TELAS.Core.Dependencies;
using TELAS.Core.Downloads;
using TELAS.Core.EnvironmentConfig;
using TELAS.Core.Models;
using TELAS.Core.Network;
using TELAS.Core.Runtime;
using TELAS.Core.SystemCheck;
using TELAS.Core.Updates;

namespace TELAS.Launcher;

public sealed record CheckRow(
    string Title, string Requirement, string DetectedValue, string Message,
    string BadgeText, Brush BadgeBg, Brush BadgeFg);

public sealed record DepRow(
    string DisplayName, string Requirement, string VersionText, string Message,
    string BadgeText, Brush BadgeBg, Brush BadgeFg);

public sealed record ReleaseRow(
    TelaReleaseInfo Info, string TagName, string PublishedDateText, string ArchiveLabel,
    string Relation, Brush BadgeBg, Brush BadgeFg);

public partial class MainWindow : Window
{
    private static Brush PassBg => ThemeManager.GetBrush("PassBg");
    private static Brush PassFg => ThemeManager.GetBrush("PassFg");
    private static Brush WarnBg => ThemeManager.GetBrush("WarnBg");
    private static Brush WarnFg => ThemeManager.GetBrush("WarnFg");
    private static Brush FailBg => ThemeManager.GetBrush("FailBg");
    private static Brush FailFg => ThemeManager.GetBrush("FailFg");
    private static Brush NeutralBg => ThemeManager.GetBrush("NeutralBg");
    private static Brush AccentBg => ThemeManager.GetBrush("ActiveNavBg");
    private static Brush AccentFg => ThemeManager.GetBrush("ActiveNavFg");
    private static Brush MutedFg => ThemeManager.GetBrush("TextMuted");

    private UIElement? _activePage;
    private Button? _activeNavBtn;
    private WebUiStatus? _lastStatus;

    private readonly WebUiProcessManager _webUi;
    private readonly DispatcherTimer _memTimer;
    private readonly Queue<string> _consoleLines = new();
    private const int MaxConsoleLines = 150;
    private DependencyCheckResult? _depsResult;
    private SystemCheckResult? _systemResult;
    private bool _systemChecked;
    private bool _depsChecked;
    private bool _loadingConfig;
    private bool _modelsLoaded;
    private bool _proxyLoaded;
    private CancellationTokenSource? _modelDownloadCts;

    public MainWindow()
    {
        InitializeComponent();
        _webUi = new WebUiProcessManager(AppContext.BaseDirectory);
        _webUi.LogReceived += line => Dispatcher.InvokeAsync(() => AppendConsoleLine(line));
        _webUi.StatusChanged += status => Dispatcher.InvokeAsync(() => ApplyStatus(status));

        _memTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _memTimer.Tick += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) UpdateClientMemoryText();
        };

        Loaded += async (_, _) =>
        {
            SetActiveNav(PageHome, NavHomeBtn);
            LoadConfigToUi();
            UpdateClientMemoryText();
            _memTimer.Start();

            CardEngineText.Text = TelaEngineUpdater.ReadInstalledVersion(_webUi.GetPaths().BaseDir) ?? "未检测到";
            var statusTask = _webUi.GetStatusAsync();
            var sysTask = RunSystemCheckAsync();
            ApplyStatus(await statusTask);
            await sysTask;
        };
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) UpdateClientMemoryText();
        };
        Closing += (_, _) =>
        {
            _modelDownloadCts?.Cancel();
            _modelDownloadCts?.Dispose();
            _modelDownloadCts = null;
            _memTimer.Stop();
            _webUi.Dispose();
        };
    }

    private static SolidColorBrush CreateBrush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));

    private void LoadConfigToUi()
    {
        _loadingConfig = true;
        try
        {
            string configPath = Path.Combine(_webUi.GetPaths().DataDir, "config.json");
            string budget = "16gb";
            string theme = "system";
            bool resident = true;
            if (File.Exists(configPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(configPath, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("defaultVramBudget", out var b) && !string.IsNullOrWhiteSpace(b.GetString()))
                {
                    budget = b.GetString()!;
                }
                if (doc.RootElement.TryGetProperty("launcherTheme", out var th) && !string.IsNullOrWhiteSpace(th.GetString()))
                {
                    theme = th.GetString()!;
                }
                if (doc.RootElement.TryGetProperty("residentEngine", out var r) && r.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    resident = r.GetBoolean();
                }
            }

            ThemeManager.Apply(ThemeManager.Parse(theme));
            foreach (ComboBoxItem item in ThemeCombo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), theme, StringComparison.OrdinalIgnoreCase))
                {
                    ThemeCombo.SelectedItem = item;
                    break;
                }
            }
            if (ThemeCombo.SelectedItem is null) ThemeCombo.SelectedIndex = 0;

            foreach (ComboBoxItem item in VramBudgetCombo.Items)
            {
                if (string.Equals(item.Content?.ToString(), budget, StringComparison.OrdinalIgnoreCase))
                {
                    VramBudgetCombo.SelectedItem = item;
                    break;
                }
            }
            if (VramBudgetCombo.SelectedItem is null) VramBudgetCombo.SelectedIndex = 7; // 16gb
            ResidentEngineCheck.IsChecked = resident;
        }
        catch
        {
            ThemeManager.Apply(AppThemeMode.System);
            ThemeCombo.SelectedIndex = 0;
            VramBudgetCombo.SelectedIndex = 7; // 16gb
            ResidentEngineCheck.IsChecked = true;
        }
        finally
        {
            _loadingConfig = false;
        }
    }

    private void ThemeCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingConfig || !IsLoaded) return;
        string raw = (ThemeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "system";
        ThemeManager.Apply(ThemeManager.Parse(raw));
        SaveConfigField("launcherTheme", raw);

        // Re-apply dynamic semantic colors across active nav, status pill, and visible items.
        if (_activePage is not null && _activeNavBtn is not null) SetActiveNav(_activePage, _activeNavBtn);
        if (_lastStatus is not null) ApplyStatus(_lastStatus);
        if (_systemResult is not null) RenderSystemResult(_systemResult);
        if (_depsResult is not null) RenderDepsResult(_depsResult);
        UpdateUpgradeHeader();
    }

    private void SaveConfigField(string key, string value)
    {
        try
        {
            string dataDir = _webUi.GetPaths().DataDir;
            Directory.CreateDirectory(dataDir);
            string configPath = Path.Combine(dataDir, "config.json");
            JsonObject obj = File.Exists(configPath)
                ? (JsonNode.Parse(File.ReadAllText(configPath, Encoding.UTF8)) as JsonObject ?? new JsonObject())
                : new JsonObject();
            obj[key] = value;
            File.WriteAllText(configPath, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", Encoding.UTF8);
        }
        catch
        {
            // Non-fatal.
        }
    }

    private void ConfigControl_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingConfig || !IsLoaded) return;
        try
        {
            string dataDir = _webUi.GetPaths().DataDir;
            Directory.CreateDirectory(dataDir);
            string configPath = Path.Combine(dataDir, "config.json");

            JsonObject obj = File.Exists(configPath)
                ? (JsonNode.Parse(File.ReadAllText(configPath, Encoding.UTF8)) as JsonObject ?? new JsonObject())
                : new JsonObject();

            if (VramBudgetCombo.SelectedItem is ComboBoxItem item)
            {
                obj["defaultVramBudget"] = item.Content?.ToString() ?? "16gb";
            }
            obj["residentEngine"] = ResidentEngineCheck.IsChecked == true;

            File.WriteAllText(configPath, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", Encoding.UTF8);
        }
        catch
        {
            // Non-fatal; user can edit config.json directly.
        }
    }

    private void AppendConsoleLine(string line)
    {
        _consoleLines.Enqueue(line);
        while (_consoleLines.Count > MaxConsoleLines)
        {
            _consoleLines.Dequeue();
        }
        ConsoleBox.Text = string.Join(Environment.NewLine, _consoleLines);
        ConsoleBox.ScrollToEnd();
    }

    private void UpdateClientMemoryText()
    {
        double mb = MemoryOptimizer.GetCurrentWorkingSetMb();
        ClientMemText.Text = $"客户端内存: {mb:F1} MB";
    }

    private void SetActiveNav(UIElement activePage, Button activeBtn)
    {
        _activePage = activePage;
        _activeNavBtn = activeBtn;
        foreach (var page in new[] { PageHome, PageConsole, PageSystem, PageDeps, PageUpgrade, PageModels, PageProxy })
        {
            page.Visibility = page == activePage ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var btn in new[] { NavHomeBtn, NavConsoleBtn, NavSystemBtn, NavDepsBtn, NavUpgradeBtn, NavModelsBtn, NavProxyBtn })
        {
            btn.Background = btn == activeBtn ? AccentBg : Brushes.Transparent;
            btn.Foreground = btn == activeBtn ? AccentFg : MutedFg;
        }
    }

    private void ApplyStatus(WebUiStatus status)
    {
        _lastStatus = status;
        StatusText.Text = status.Message ?? (status.IsHealthy ? "运行中" : "已停止");
        if (status.IsHealthy)
        {
            StatusPill.Background = PassBg;
            StatusText.Foreground = PassFg;
            StartBtn.Content = "打开 WebUI 网页";
            StartBtn.IsEnabled = true;
            StopBtn.IsEnabled = true;
        }
        else if (status.IsRunning)
        {
            StatusPill.Background = WarnBg;
            StatusText.Foreground = WarnFg;
            StartBtn.Content = "启动中…";
            StartBtn.IsEnabled = false;
            StopBtn.IsEnabled = true;
        }
        else
        {
            StatusPill.Background = NeutralBg;
            StatusText.Foreground = MutedFg;
            StartBtn.Content = "一键启动";
            StartBtn.IsEnabled = true;
            StopBtn.IsEnabled = false;
        }
    }

    private void NavHome_Click(object sender, RoutedEventArgs e) => SetActiveNav(PageHome, NavHomeBtn);
    private void NavConsole_Click(object sender, RoutedEventArgs e) => SetActiveNav(PageConsole, NavConsoleBtn);

    private async void NavSystem_Click(object sender, RoutedEventArgs e)
    {
        SetActiveNav(PageSystem, NavSystemBtn);
        if (!_systemChecked) await RunSystemCheckAsync();
    }

    private async void NavDeps_Click(object sender, RoutedEventArgs e)
    {
        SetActiveNav(PageDeps, NavDepsBtn);
        if (!_depsChecked) await RunDepsCheckAsync();
    }

    private void NavUpgrade_Click(object sender, RoutedEventArgs e)
    {
        SetActiveNav(PageUpgrade, NavUpgradeBtn);
        UpdateUpgradeHeader();
    }

    private void NavModels_Click(object sender, RoutedEventArgs e)
    {
        SetActiveNav(PageModels, NavModelsBtn);
        if (!_modelsLoaded)
        {
            _modelsLoaded = true;
            TargetSubdirCombo.ItemsSource = ModelHubService.AllowedTargetSubdirs;
            TargetSubdirCombo.SelectedIndex = 0;
            ScanLocalModels();
        }
    }

    private void NavProxy_Click(object sender, RoutedEventArgs e)
    {
        SetActiveNav(PageProxy, NavProxyBtn);
        if (!_proxyLoaded)
        {
            _proxyLoaded = true;
            LoadProxyToUi();
        }
    }

    // ==================== Models Scan, Search & Download ====================

    private ModelSourceRegion GetSelectedModelRegion()
    {
        string tag = (ModelSourceCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "domestic";
        return string.Equals(tag, "foreign", StringComparison.OrdinalIgnoreCase)
            ? ModelSourceRegion.Foreign
            : ModelSourceRegion.Domestic;
    }

    private void ScanLocalModels_Click(object sender, RoutedEventArgs e) => ScanLocalModels();

    private void ScanLocalModels()
    {
        string modelsDir = _webUi.GetPaths().ModelsDir;
        LocalModelsDirText.Text = modelsDir;
        var assets = ModelHubService.ScanLocalModels(modelsDir);
        LocalModelsList.ItemsSource = assets;
        LocalModelsHeader.Text = $"本地已安装模型（白名单 · 共 {assets.Count} 个）";
        RefreshModelMatrix();
    }

    private void RefreshModelMatrix()
    {
        string modelsDir = _webUi.GetPaths().ModelsDir;
        var gpu = _systemResult?.Snapshot.Gpus.FirstOrDefault(g => g.IsNvidia)
                  ?? _systemResult?.Snapshot.Gpus.FirstOrDefault();
        int vramMiB = gpu?.VramMiB ?? 0;
        var tier = ModelMatrix.GetVramTier(vramMiB);
        var evals = ModelMatrix.Evaluate(modelsDir, vramMiB);
        ModelMatrixList.ItemsSource = evals;
        ModelMatrixTierText.Text = ModelMatrix.GetTierLabel(tier);
        int readyCount = evals.Count(e => e.Status == ModelMatrixStatus.Ready);
        int missingCount = evals.Count(e => e.Status == ModelMatrixStatus.Missing);
        int skippedCount = evals.Count(e => e.Status == ModelMatrixStatus.NotRecommended);
        string gpuName = gpu is null ? "未检测到显卡（按 8GB 档估算）"
            : $"{gpu.Name.Replace("NVIDIA GeForce ", "")} · {gpu.VramMiB / 1024.0:F1} GB";
        ModelMatrixSummaryText.Text = $"{gpuName}  |  已就绪 {readyCount} · 缺少 {missingCount} · 不推荐 {skippedCount}";
    }

    private async void MatrixDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not ModelMatrixEvaluation eval) return;
        if (string.IsNullOrWhiteSpace(eval.Entry.RepoId) || string.IsNullOrWhiteSpace(eval.Entry.UpstreamPath)) return;

        var repo = new HubModelSummary(eval.Entry.RepoId, 0, 0, "");
        var file = new HubRepoFile(eval.Entry.UpstreamPath, eval.Entry.FileName, eval.Entry.ApproxBytes, null, eval.Entry.TargetSubdir);
        await RunModelDownloadAsync(repo, file, eval.Entry.TargetSubdir);
    }

    private void QuickSearchH3_Click(object sender, RoutedEventArgs e) { ModelSearchBox.Text = "minimax-h3"; SearchModels_Click(sender, e); }
    private void QuickSearchSfumato_Click(object sender, RoutedEventArgs e) { ModelSearchBox.Text = "sfumato-ai"; SearchModels_Click(sender, e); }
    private void QuickSearchPika_Click(object sender, RoutedEventArgs e) { ModelSearchBox.Text = "pika h3"; SearchModels_Click(sender, e); }

    private async void SearchModels_Click(object sender, RoutedEventArgs e)
    {
        SearchModelsBtn.IsEnabled = false;
        HubReposList.ItemsSource = null;
        HubFilesList.ItemsSource = null;
        var region = GetSelectedModelRegion();
        var proxy = ProxySettings.LoadFromDataDir(_webUi.GetPaths().DataDir);
        string srcLabel = region == ModelSourceRegion.Domestic ? "国内源 (hf-mirror.com)" : "国外源 (huggingface.co)";
        ModelSearchStatusText.Text = $"正在从 {srcLabel} 搜索 \"{ModelSearchBox.Text.Trim()}\"…";
        try
        {
            var results = await ModelHubService.SearchModelsAsync(ModelSearchBox.Text, region, proxy);
            HubReposList.ItemsSource = results;
            ModelSearchStatusText.Text = results.Count > 0
                ? $"已找到 {results.Count} 个仓库（点击左侧仓库查看其中的 .safetensors 文件）。"
                : "未找到匹配仓库，可尝试更换关键词或切换国内/国外源。";
        }
        catch (Exception ex)
        {
            ModelSearchStatusText.Text = $"搜索失败：{ex.Message}（可切换国内/国外源或在「网络代理设置」中配置代理）。";
        }
        finally
        {
            SearchModelsBtn.IsEnabled = true;
        }
    }

    private async void HubReposList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HubReposList.SelectedItem is not HubModelSummary repo) return;
        HubFilesList.ItemsSource = null;
        var region = GetSelectedModelRegion();
        var proxy = ProxySettings.LoadFromDataDir(_webUi.GetPaths().DataDir);
        ModelSearchStatusText.Text = $"正在读取 {repo.RepoId} 的文件列表…";
        try
        {
            var files = await ModelHubService.ListRepoFilesAsync(repo.RepoId, region, proxy);
            HubFilesList.ItemsSource = files;
            ModelSearchStatusText.Text = files.Count > 0
                ? $"{repo.RepoId} 中共有 {files.Count} 个 .safetensors 模型文件。"
                : $"{repo.RepoId} 中未找到 .safetensors 文件。";
        }
        catch (Exception ex)
        {
            ModelSearchStatusText.Text = $"读取仓库文件失败：{ex.Message}";
        }
    }

    private void HubFilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HubFilesList.SelectedItem is not HubRepoFile file) return;
        TargetSubdirCombo.SelectedItem = ModelHubService.AllowedTargetSubdirs
            .FirstOrDefault(d => string.Equals(d, file.SuggestedSubdir, StringComparison.OrdinalIgnoreCase))
            ?? ModelHubService.AllowedTargetSubdirs[0];
    }

    private async void DownloadModel_Click(object sender, RoutedEventArgs e)
    {
        if (HubReposList.SelectedItem is not HubModelSummary repo ||
            HubFilesList.SelectedItem is not HubRepoFile file)
        {
            ModelDlStatusText.Text = "请先在上方选择一个模型仓库和具体的 .safetensors 文件。";
            return;
        }

        string subdir = TargetSubdirCombo.SelectedItem?.ToString() ?? ModelHubService.AllowedTargetSubdirs[0];
        await RunModelDownloadAsync(repo, file, subdir);
    }

    private async Task RunModelDownloadAsync(HubModelSummary repo, HubRepoFile file, string subdir)
    {
        var region = GetSelectedModelRegion();
        var paths = _webUi.GetPaths();
        var proxy = ProxySettings.LoadFromDataDir(paths.DataDir);

        _modelDownloadCts?.Cancel();
        _modelDownloadCts = new CancellationTokenSource();
        DownloadModelBtn.IsEnabled = false;
        ModelDlProgressBar.Value = 0;
        ModelDlStatusText.Text = $"正在下载：{file.FileName}";
        ModelDlDetailText.Text = $"目标目录：{Path.Combine(paths.ModelsDir, subdir)}";

        try
        {
            var result = await ModelHubService.DownloadAndVerifyAsync(
                repo.RepoId,
                file,
                paths.ModelsDir,
                subdir,
                region,
                proxy,
                progress => Dispatcher.InvokeAsync(() =>
                {
                    if (progress.TotalBytes > 0)
                    {
                        ModelDlProgressBar.Value = Math.Clamp(progress.BytesReceived * 100.0 / progress.TotalBytes, 0, 100);
                        ModelDlDetailText.Text = $"{LocalModelAsset.FormatBytes(progress.BytesReceived)} / {LocalModelAsset.FormatBytes(progress.TotalBytes)} · {progress.StatusText}";
                    }
                    else
                    {
                        ModelDlDetailText.Text = $"{LocalModelAsset.FormatBytes(progress.BytesReceived)} · {progress.StatusText}";
                    }
                    ModelDlSpeedText.Text = progress.BytesPerSecond > 0
                        ? $"{LocalModelAsset.FormatBytes((long)progress.BytesPerSecond)}/s"
                        : "";
                }),
                _modelDownloadCts.Token);

            ModelDlSpeedText.Text = "";
            if (result.Success)
            {
                ModelDlProgressBar.Value = 100;
                ModelDlStatusText.Text = result.HashVerified ? "下载完成 · SHA-256 校验通过" : "下载完成";
                ModelDlDetailText.Text = $"{result.Message}\n路径：{result.LocalPath}";
                ScanLocalModels();
            }
            else
            {
                ModelDlStatusText.Text = "下载或校验未通过";
                ModelDlDetailText.Text = result.Message;
            }
        }
        catch (Exception ex)
        {
            ModelDlSpeedText.Text = "";
            ModelDlStatusText.Text = "下载中断";
            ModelDlDetailText.Text = ex.Message;
        }
        finally
        {
            DownloadModelBtn.IsEnabled = true;
        }
    }

    // ==================== Network Proxy Settings ====================

    private void LoadProxyToUi()
    {
        var cfg = ProxySettings.LoadFromDataDir(_webUi.GetPaths().DataDir);
        ProxyEnabledCheck.IsChecked = cfg.Enabled;
        ProxyHostBox.Text = string.IsNullOrWhiteSpace(cfg.Host) ? "127.0.0.1" : cfg.Host;
        ProxyPortBox.Text = cfg.Port > 0 ? cfg.Port.ToString() : "7890";
        foreach (ComboBoxItem item in ProxyProtocolCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), cfg.Protocol, StringComparison.OrdinalIgnoreCase))
            {
                ProxyProtocolCombo.SelectedItem = item;
                break;
            }
        }
        UpdateProxyInputsEnabled();
    }

    private void ProxyEnabledCheck_Changed(object sender, RoutedEventArgs e) => UpdateProxyInputsEnabled();

    private void UpdateProxyInputsEnabled()
    {
        bool enabled = ProxyEnabledCheck.IsChecked == true;
        ProxyProtocolCombo.IsEnabled = enabled;
        ProxyHostBox.IsEnabled = enabled;
        ProxyPortBox.IsEnabled = enabled;
    }

    private ProxyConfig? ReadProxyFromUi(out string? error)
    {
        error = null;
        bool enabled = ProxyEnabledCheck.IsChecked == true;
        string proto = (ProxyProtocolCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "http";
        string host = ProxyHostBox.Text.Trim();
        int port = 7890;
        if (enabled)
        {
            if (!int.TryParse(ProxyPortBox.Text.Trim(), out port))
            {
                error = "代理端口必须是 1–65535 的整数。";
                return null;
            }
        }
        var cfg = new ProxyConfig(enabled, proto, host, port);
        var (valid, validationErr) = cfg.Validate();
        if (!valid)
        {
            error = validationErr;
            return null;
        }
        return cfg;
    }

    private void SaveProxy_Click(object sender, RoutedEventArgs e)
    {
        var cfg = ReadProxyFromUi(out var err);
        if (cfg is null)
        {
            ProxyStatusText.Text = $"保存失败：{err}";
            return;
        }
        try
        {
            ProxySettings.SaveToDataDir(_webUi.GetPaths().DataDir, cfg);
            ProxyStatusText.Text = cfg.Enabled
                ? $"已开启并保存代理：{cfg.BuildProxyUri()}（模型搜索/下载已立即生效，WebUI 重启后自动继承）。"
                : "已关闭代理并保存（全部走本机直连）。";
        }
        catch (Exception ex)
        {
            ProxyStatusText.Text = $"保存失败：{ex.Message}";
        }
    }

    private async void TestProxy_Click(object sender, RoutedEventArgs e)
    {
        var cfg = ReadProxyFromUi(out var err);
        if (cfg is null)
        {
            ProxyStatusText.Text = $"无法测试：{err}";
            return;
        }
        TestProxyBtn.IsEnabled = false;
        ProxyStatusText.Text = cfg.Enabled
            ? $"正在通过代理 {cfg.BuildProxyUri()} 测试连通性…"
            : "正在使用本机直连测试连通性…";
        try
        {
            var results = await ProxySettings.ProbeConnectivityAsync(cfg);
            ProxyProbeList.ItemsSource = results;
            int okCount = results.Count(r => r.Ok);
            ProxyStatusText.Text = $"测试完成：{okCount} / {results.Count} 个站点连通正常。";
        }
        catch (Exception ex)
        {
            ProxyStatusText.Text = $"测试失败：{ex.Message}";
        }
        finally
        {
            TestProxyBtn.IsEnabled = true;
        }
    }

    private void UpdateUpgradeHeader()
    {
        string baseDir = _webUi.GetPaths().BaseDir;
        string? ver = TelaEngineUpdater.ReadInstalledVersion(baseDir);
        CardEngineText.Text = ver ?? "未检测到";
        bool hasBackup = TelaEngineUpdater.HasBackup(baseDir);
        RollbackBtn.IsEnabled = hasBackup;
        UpgradeBannerText.Text =
            $"当前引擎版本：{ver ?? "未检测到"}  |  {(hasBackup ? "存在上一版备份，可随时一键回滚" : "暂无上一版备份")}";
    }

    private EngineSourceMode GetSelectedEngineSourceMode()
    {
        var tag = (EngineSourceCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        return tag switch
        {
            "mirror" => EngineSourceMode.Mirror,
            "official" => EngineSourceMode.Official,
            _ => EngineSourceMode.Auto
        };
    }

    private void OpenTelaOfficialUrl_Click(object sender, RoutedEventArgs e) => OpenUrl(TelaEngineUpdater.ReleasesWebUrl);
    private void OpenTelaMirrorUrl_Click(object sender, RoutedEventArgs e) => OpenUrl(TelaEngineUpdater.ReleasesMirrorWebUrl);

    private async void RefreshReleases_Click(object sender, RoutedEventArgs e)
    {
        RefreshReleasesBtn.IsEnabled = false;
        UpgradeBanner.Background = NeutralBg;
        UpgradeBannerText.Foreground = MutedFg;
        var mode = GetSelectedEngineSourceMode();
        UpgradeBannerText.Text = mode == EngineSourceMode.Mirror
            ? "正在通过国内镜像 (gh-proxy.com) 拉取版本列表…"
            : "正在从 GitHub 拉取 sfumato-ai/tela 版本列表（遇限流将自动切换备用源）…";

        try
        {
            var proxy = ProxySettings.LoadFromDataDir(_webUi.GetPaths().DataDir);
            using var http = ProxySettings.CreateHttpClient(proxy, TimeSpan.FromSeconds(30));
            var updater = new TelaEngineUpdater(http, new ResilientDownloader(http));
            var list = await updater.FetchVersionListAsync(_webUi.GetPaths().BaseDir, previousCount: 2, sourceMode: mode);
            ReleasesList.ItemsSource = list.Select(r =>
            {
                var (bg, fg) = r.Relation switch
                {
                    "当前版本" => (PassBg, PassFg),
                    "可升级" => (AccentBg, AccentFg),
                    "可降级" => (WarnBg, WarnFg),
                    _ => (NeutralBg, MutedFg)
                };
                return new ReleaseRow(r, r.TagName, r.PublishedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                    TelaEngineUpdater.Cu134ArchiveName, r.Relation, bg, fg);
            }).ToList();

            if (list.Count > 0) ReleasesList.SelectedIndex = 0;
            UpgradeBanner.Background = PassBg;
            UpgradeBannerText.Foreground = PassFg;
            UpdateUpgradeHeader();
        }
        catch (Exception ex)
        {
            UpgradeBanner.Background = FailBg;
            UpgradeBannerText.Foreground = FailFg;
            UpgradeBannerText.Text = $"拉取版本列表失败：{ex.Message}";
        }
        finally
        {
            RefreshReleasesBtn.IsEnabled = true;
        }
    }

    private async void InstallRelease_Click(object sender, RoutedEventArgs e)
    {
        if (ReleasesList.SelectedItem is not ReleaseRow selected)
        {
            MessageBox.Show(this, "请先在列表中选择一个版本。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        InstallReleaseBtn.IsEnabled = false;
        RefreshReleasesBtn.IsEnabled = false;
        RollbackBtn.IsEnabled = false;

        var proxy = ProxySettings.LoadFromDataDir(_webUi.GetPaths().DataDir);
        using var http = ProxySettings.CreateHttpClient(proxy, Timeout.InfiniteTimeSpan);
        var updater = new TelaEngineUpdater(http, new ResilientDownloader(http));
        var progress = new Progress<EngineUpdateProgress>(p =>
        {
            UpgradeStageText.Text = p.Stage;
            if (p.Percent is double pct) { UpgradeProgressBar.IsIndeterminate = false; UpgradeProgressBar.Value = Math.Clamp(pct, 0, 100); }
            else UpgradeProgressBar.IsIndeterminate = true;
            UpgradeSpeedText.Text = p.BytesPerSecond > 0
                ? (p.BytesPerSecond >= 1024 * 1024 ? $"{p.BytesPerSecond / (1024 * 1024):F2} MB/s" : $"{p.BytesPerSecond / 1024:F1} KB/s")
                : "";
            UpgradeDetailText.Text = p.Message;
        });

        try
        {
            var result = await updater.InstallReleaseAsync(
                _webUi.GetPaths().BaseDir,
                selected.Info,
                progress,
                onStalled: ctx => Dispatcher.InvokeAsync(() =>
                {
                    var answer = MessageBox.Show(this,
                        $"下载源 {ctx.CurrentSource.Label} 已连续 {ctx.ZeroSpeedDuration.TotalSeconds:F0} 秒无速度。\n\n网址：{ctx.ManualPageUrl}\n\n点击「是」打开网页自行下载，点击「否」继续等待。",
                        "下载速度为 0", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (answer == MessageBoxResult.Yes) { OpenUrl(ctx.ManualPageUrl); return StallResolution.AbortForManualDownload; }
                    return StallResolution.ContinueWaiting;
                }).Task,
                sourceMode: GetSelectedEngineSourceMode());

            UpgradeBanner.Background = result.Succeeded ? PassBg : (result.RolledBack ? WarnBg : FailBg);
            UpgradeBannerText.Foreground = result.Succeeded ? PassFg : (result.RolledBack ? WarnFg : FailFg);
            UpgradeBannerText.Text = result.Message;
            UpgradeDetailText.Text = result.Message;
        }
        finally
        {
            InstallReleaseBtn.IsEnabled = true;
            RefreshReleasesBtn.IsEnabled = true;
            UpdateUpgradeHeader();
        }
    }

    private void RollbackEngine_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(this, "确定将 TELA 引擎一键回滚到上一版备份吗？", "确认回滚",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var res = TelaEngineUpdater.RollbackPrevious(_webUi.GetPaths().BaseDir);
        UpgradeBanner.Background = res.Succeeded ? PassBg : FailBg;
        UpgradeBannerText.Foreground = res.Succeeded ? PassFg : FailFg;
        UpgradeBannerText.Text = res.Message;
        UpgradeDetailText.Text = res.Message;
        UpdateUpgradeHeader();
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_lastStatus?.IsHealthy == true)
        {
            OpenUrl(WebUiProcessManager.DefaultUrl);
            return;
        }

        StartBtn.Content = "启动中…";
        StartBtn.IsEnabled = false;
        StopBtn.IsEnabled = true;
        var status = await _webUi.StartAsync();
        if (status.IsHealthy)
        {
            if (AutoOpenBrowserCheck.IsChecked == true)
            {
                OpenUrl(WebUiProcessManager.DefaultUrl);
            }
            if (LowMemoryModeCheck.IsChecked == true)
            {
                WindowState = WindowState.Minimized;
                var trim = MemoryOptimizer.TrimWorkingSet();
                AppendConsoleLine($"[MEM] 已进入低内存模式：客户端内存 {trim.BeforeMb:F1} MB → {trim.AfterMb:F1} MB");
                UpdateClientMemoryText();
            }
        }
    }

    private void TrimMem_Click(object sender, RoutedEventArgs e)
    {
        var trim = MemoryOptimizer.TrimWorkingSet();
        AppendConsoleLine($"[MEM] 手动释放客户端内存：{trim.BeforeMb:F1} MB → {trim.AfterMb:F1} MB");
        UpdateClientMemoryText();
    }

    private async void FreeVram_Click(object sender, RoutedEventArgs e)
    {
        FreeVramBtn.IsEnabled = false;
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var resp = await client.PostAsync($"{WebUiProcessManager.DefaultUrl}/api/vram/free", null);
            string msg = resp.IsSuccessStatusCode ? "已向 TELA-WebUI 发送释放显存请求。" : $"释放显存返回 HTTP {(int)resp.StatusCode}。";
            AppendConsoleLine($"[VRAM] {msg}");
            MessageBox.Show(this, msg, "释放显存", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch
        {
            MessageBox.Show(this, "当前 TELA-WebUI 服务未运行，无需释放显存。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            FreeVramBtn.IsEnabled = true;
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _webUi.Stop();
    private void OpenBrowser_Click(object sender, RoutedEventArgs e) => OpenUrl(WebUiProcessManager.DefaultUrl);
    private void ClearLogs_Click(object sender, RoutedEventArgs e) { _consoleLines.Clear(); ConsoleBox.Clear(); }
    private void CopyLogs_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(ConsoleBox.Text);
        MessageBox.Show(this, "已复制控制台日志到剪贴板。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OpenModels_Click(object sender, RoutedEventArgs e) => OpenFolder(_webUi.GetPaths().ModelsDir);
    private void OpenOutputs_Click(object sender, RoutedEventArgs e) => OpenFolder(_webUi.GetPaths().OutputsDir);
    private void OpenUserGuide_Click(object sender, RoutedEventArgs e)
    {
        string guide = Path.Combine(_webUi.GetPaths().BaseDir, "docs", "USER_GUIDE.md");
        if (File.Exists(guide)) OpenUrl(guide);
        else MessageBox.Show(this, $"未找到手册文件：{guide}", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OpenConfigFile_Click(object sender, RoutedEventArgs e)
    {
        string cfg = Path.Combine(_webUi.GetPaths().DataDir, "config.json");
        if (File.Exists(cfg)) OpenUrl(cfg);
        else OpenFolder(_webUi.GetPaths().DataDir);
    }

    private async void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (!_systemChecked) await RunSystemCheckAsync();
        if (!_depsChecked) await RunDepsCheckAsync();

        var sb = new StringBuilder();
        sb.AppendLine("=== TELAS 诊断摘要 ===");
        sb.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"安装目录：{_webUi.GetPaths().BaseDir}");
        sb.AppendLine($"引擎版本：{TelaEngineUpdater.ReadInstalledVersion(_webUi.GetPaths().BaseDir) ?? "未检测到"}");
        sb.AppendLine($"客户端内存：{MemoryOptimizer.GetCurrentWorkingSetMb():F1} MB");
        if (_systemResult is not null)
        {
            sb.AppendLine("\n[系统配置]");
            foreach (var i in _systemResult.Items) sb.AppendLine($"- {i.Title}: {i.DetectedValue} ({i.Status})");
        }
        if (_depsResult is not null)
        {
            sb.AppendLine("\n[环境依赖]");
            foreach (var i in _depsResult.Items) sb.AppendLine($"- {i.DisplayName}: {i.DetectedVersion ?? "缺失"} ({i.Status})");
        }
        Clipboard.SetText(sb.ToString());
        MessageBox.Show(this, "诊断摘要已复制到剪贴板，可直接发给团队排查问题。", "已复制", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OpenFolder(string path)
    {
        try { Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, $"无法打开文件夹：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, $"无法打开：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void RecheckSystem_Click(object sender, RoutedEventArgs e) => await RunSystemCheckAsync();
    private async void RecheckDeps_Click(object sender, RoutedEventArgs e) => await RunDepsCheckAsync();

    private async Task RunSystemCheckAsync()
    {
        SysBanner.Background = NeutralBg;
        SysBannerText.Foreground = MutedFg;
        SysBannerText.Text = "正在检测电脑配置…";
        var result = await Task.Run(() =>
        {
            var target = _webUi.GetPaths().BaseDir;
            var snap = new WindowsHardwareProbe().Capture(target);
            return SystemEvaluator.Evaluate(snap, new SystemCheckOptions(target, IncludeModels: false));
        });
        _systemResult = result;
        _systemChecked = true;
        RenderSystemResult(result);
    }

    private void RenderSystemResult(SystemCheckResult result)
    {
        var gpu = result.Snapshot.Gpus.FirstOrDefault(g => g.IsNvidia) ?? result.Snapshot.Gpus.FirstOrDefault();
        CardGpuText.Text = gpu?.Name.Replace("NVIDIA GeForce ", "") ?? "未检测到";
        CardVramText.Text = gpu is { VramMiB: > 0 } ? $"{gpu.VramMiB / 1024.0:F1} GB" : "未知";
        CardRamText.Text = result.Snapshot.TotalRamMiB > 0 ? $"{result.Snapshot.TotalRamMiB / 1024.0:F1} GB" : "未知";
        if (_modelsLoaded) RefreshModelMatrix();

        SysList.ItemsSource = result.Items.Select(i =>
        {
            var (t, bg, fg) = i.Status switch
            {
                CheckStatus.Pass => ("通过", PassBg, PassFg),
                CheckStatus.Warn => ("提醒", WarnBg, WarnFg),
                _ => ("不达标", FailBg, FailFg)
            };
            return new CheckRow(i.Title, i.Requirement, i.DetectedValue, i.Message, t, bg, fg);
        }).ToList();

        (SysBanner.Background, SysBannerText.Foreground) = result.Verdict switch
        {
            SystemVerdict.Pass => (PassBg, PassFg),
            SystemVerdict.PassWithWarnings => (WarnBg, WarnFg),
            _ => (FailBg, FailFg)
        };
        SysBannerText.Text = result.Summary;
    }

    private async Task RunDepsCheckAsync()
    {
        DepsBanner.Background = NeutralBg;
        DepsBannerText.Foreground = MutedFg;
        DepsBannerText.Text = "正在检测环境依赖…";
        _depsResult = await Task.Run(() =>
        {
            SystemPathManager.RefreshCurrentProcessPath();
            return DependencyChecker.CheckAll();
        });
        _depsChecked = true;
        RenderDepsResult(_depsResult);
    }

    private void RenderDepsResult(DependencyCheckResult deps)
    {
        DepsList.ItemsSource = deps.Items.Select(i =>
        {
            var (t, bg, fg) = i.Status switch
            {
                DependencyStatus.Installed => ("已就绪", PassBg, PassFg),
                DependencyStatus.Warning => (i.IsRequired ? "提醒" : "可选", WarnBg, WarnFg),
                DependencyStatus.Outdated => ("版本过低", WarnBg, WarnFg),
                _ => i.AutoInstallable ? ("缺失", FailBg, FailFg) : ("需手动", WarnBg, WarnFg)
            };
            return new DepRow(i.DisplayName, i.Requirement, i.DetectedVersion ?? "未检测到", i.Message, t, bg, fg);
        }).ToList();

        bool missing = deps.Items.Any(i =>
            i.IsRequired && i.AutoInstallable && i.Status is DependencyStatus.Missing or DependencyStatus.Outdated);
        InstallDepsBtn.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        DepsBanner.Background = missing ? WarnBg : PassBg;
        DepsBannerText.Foreground = missing ? WarnFg : PassFg;
        DepsBannerText.Text = deps.Summary;
    }

    private async void InstallDeps_Click(object sender, RoutedEventArgs e)
    {
        if (_depsResult is null) return;
        InstallDepsBtn.IsEnabled = false;
        DepsDownloadPanel.Visibility = Visibility.Visible;
        var installer = new DependencyInstaller();
        var progress = new Progress<InstallStepProgress>(p =>
        {
            DepsDlTitle.Text = $"{p.DisplayName} · {p.Stage}";
            if (p.Percent is double pct) { DepsDlBar.IsIndeterminate = false; DepsDlBar.Value = Math.Clamp(pct, 0, 100); }
            else DepsDlBar.IsIndeterminate = true;
            DepsDlSpeed.Text = p.BytesPerSecond >= 1024 * 1024
                ? $"{p.BytesPerSecond / (1024 * 1024):F2} MB/s"
                : $"{p.BytesPerSecond / 1024:F1} KB/s";
            DepsDlDetail.Text = p.Message;
        });

        try
        {
            await installer.InstallMissingAsync(
                _depsResult.Items,
                progress,
                onStalled: ctx => Dispatcher.InvokeAsync(() =>
                {
                    var answer = MessageBox.Show(this,
                        $"下载源 {ctx.CurrentSource.Label} 已连续 {ctx.ZeroSpeedDuration.TotalSeconds:F0} 秒无速度。\n\n网址：{ctx.ManualPageUrl}\n\n点击「是」打开网页自行下载安装，点击「否」继续等待。",
                        "下载速度为 0", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (answer == MessageBoxResult.Yes) { OpenUrl(ctx.ManualPageUrl); return StallResolution.AbortForManualDownload; }
                    return StallResolution.ContinueWaiting;
                }).Task);

            await RunDepsCheckAsync();
        }
        finally
        {
            InstallDepsBtn.IsEnabled = true;
        }
    }
}
