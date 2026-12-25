using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using TELAS.Core.Dependencies;
using TELAS.Core.Downloads;
using TELAS.Core.EnvironmentConfig;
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
    private static readonly Brush PassBg = CreateBrush("#123524");
    private static readonly Brush PassFg = CreateBrush("#4ADE80");
    private static readonly Brush WarnBg = CreateBrush("#3B290C");
    private static readonly Brush WarnFg = CreateBrush("#FBBF24");
    private static readonly Brush FailBg = CreateBrush("#3B1518");
    private static readonly Brush FailFg = CreateBrush("#F87171");
    private static readonly Brush NeutralBg = CreateBrush("#1E222E");
    private static readonly Brush AccentBg = CreateBrush("#163244");
    private static readonly Brush AccentFg = CreateBrush("#38BDF8");
    private static readonly Brush MutedFg = CreateBrush("#9CA3AF");

    private readonly WebUiProcessManager _webUi;
    private DependencyCheckResult? _depsResult;
    private bool _systemChecked;
    private bool _depsChecked;

    public MainWindow()
    {
        InitializeComponent();
        _webUi = new WebUiProcessManager(AppContext.BaseDirectory);
        _webUi.LogReceived += line => Dispatcher.InvokeAsync(() =>
        {
            ConsoleBox.AppendText(line + Environment.NewLine);
            ConsoleBox.ScrollToEnd();
        });
        _webUi.StatusChanged += status => Dispatcher.InvokeAsync(() => ApplyStatus(status));

        Loaded += async (_, _) =>
        {
            SetActiveNav(PageHome, NavHomeBtn);
            var status = await _webUi.GetStatusAsync();
            ApplyStatus(status);
        };
        Closing += (_, _) => _webUi.Dispose();
    }

    private static SolidColorBrush CreateBrush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));

    private void SetActiveNav(UIElement activePage, System.Windows.Controls.Button activeBtn)
    {
        foreach (var page in new[] { PageHome, PageSystem, PageDeps, PageUpgrade })
        {
            page.Visibility = page == activePage ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var btn in new[] { NavHomeBtn, NavSystemBtn, NavDepsBtn, NavUpgradeBtn })
        {
            btn.Background = btn == activeBtn ? AccentBg : Brushes.Transparent;
            btn.Foreground = btn == activeBtn ? AccentFg : MutedFg;
        }
    }

    private void ApplyStatus(WebUiStatus status)
    {
        StatusText.Text = status.Message ?? (status.IsHealthy ? "运行中" : "已停止");
        if (status.IsHealthy)
        {
            StatusPill.Background = PassBg;
            StatusText.Foreground = PassFg;
            StartBtn.IsEnabled = false;
            StopBtn.IsEnabled = true;
        }
        else if (status.IsRunning)
        {
            StatusPill.Background = WarnBg;
            StatusText.Foreground = WarnFg;
            StartBtn.IsEnabled = false;
            StopBtn.IsEnabled = true;
        }
        else
        {
            StatusPill.Background = NeutralBg;
            StatusText.Foreground = MutedFg;
            StartBtn.IsEnabled = true;
            StopBtn.IsEnabled = false;
        }
    }

    private void NavHome_Click(object sender, RoutedEventArgs e) => SetActiveNav(PageHome, NavHomeBtn);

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

    private void UpdateUpgradeHeader()
    {
        string baseDir = _webUi.GetPaths().BaseDir;
        string? ver = TelaEngineUpdater.ReadInstalledVersion(baseDir);
        bool hasBackup = TelaEngineUpdater.HasBackup(baseDir);
        RollbackBtn.IsEnabled = hasBackup;
        UpgradeBannerText.Text =
            $"当前引擎版本：{ver ?? "未检测到"}  |  {(hasBackup ? "存在上一版备份，可随时一键回滚" : "暂无上一版备份")}";
    }

    private async void RefreshReleases_Click(object sender, RoutedEventArgs e)
    {
        RefreshReleasesBtn.IsEnabled = false;
        UpgradeBanner.Background = NeutralBg;
        UpgradeBannerText.Foreground = MutedFg;
        UpgradeBannerText.Text = "正在从 GitHub 拉取 sfumato-ai/tela 版本列表…";

        try
        {
            var updater = new TelaEngineUpdater();
            var list = await updater.FetchVersionListAsync(_webUi.GetPaths().BaseDir, previousCount: 2);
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

        var updater = new TelaEngineUpdater();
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
                }).Task);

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
        StartBtn.IsEnabled = false;
        StopBtn.IsEnabled = true;
        var status = await _webUi.StartAsync();
        if (status.IsHealthy)
        {
            OpenUrl(WebUiProcessManager.DefaultUrl);
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _webUi.Stop();
    private void OpenBrowser_Click(object sender, RoutedEventArgs e) => OpenUrl(WebUiProcessManager.DefaultUrl);
    private void ClearLogs_Click(object sender, RoutedEventArgs e) => ConsoleBox.Clear();

    private void OpenModels_Click(object sender, RoutedEventArgs e) => OpenFolder(_webUi.GetPaths().ModelsDir);
    private void OpenOutputs_Click(object sender, RoutedEventArgs e) => OpenFolder(_webUi.GetPaths().OutputsDir);

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"无法打开文件夹：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"无法打开浏览器：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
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
        _systemChecked = true;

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

        DepsList.ItemsSource = _depsResult.Items.Select(i =>
        {
            var (t, bg, fg) = i.Status switch
            {
                DependencyStatus.Installed => ("已就绪", PassBg, PassFg),
                DependencyStatus.Warning => ("提醒", WarnBg, WarnFg),
                DependencyStatus.Outdated => ("版本过低", WarnBg, WarnFg),
                _ => i.AutoInstallable ? ("缺失", FailBg, FailFg) : ("需手动", WarnBg, WarnFg)
            };
            return new DepRow(i.DisplayName, i.Requirement, i.DetectedVersion ?? "未检测到", i.Message, t, bg, fg);
        }).ToList();

        bool missing = _depsResult.Items.Any(i =>
            i.AutoInstallable && i.Status is DependencyStatus.Missing or DependencyStatus.Outdated);
        InstallDepsBtn.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        DepsBanner.Background = missing ? WarnBg : PassBg;
        DepsBannerText.Foreground = missing ? WarnFg : PassFg;
        DepsBannerText.Text = _depsResult.Summary;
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
                    if (answer == MessageBoxResult.Yes)
                    {
                        OpenUrl(ctx.ManualPageUrl);
                        return StallResolution.AbortForManualDownload;
                    }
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
