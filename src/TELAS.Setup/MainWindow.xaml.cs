using System.IO;
using System.Windows;
using System.Windows.Media;
using TELAS.Core.Dependencies;
using TELAS.Core.Downloads;
using TELAS.Core.EnvironmentConfig;
using TELAS.Core.SystemCheck;

namespace TELAS.Setup;

public sealed record CheckRowViewModel(
    string Title,
    string Requirement,
    string DetectedValue,
    string Message,
    string BadgeText,
    Brush BadgeBg,
    Brush BadgeFg);

public sealed record DepRowViewModel(
    string DisplayName,
    string Requirement,
    string VersionText,
    string Message,
    string BadgeText,
    Brush BadgeBg,
    Brush BadgeFg);

public partial class MainWindow : Window
{
    private static readonly Brush PassBg = CreateBrush("#123524");
    private static readonly Brush PassFg = CreateBrush("#4ADE80");
    private static readonly Brush WarnBg = CreateBrush("#3B290C");
    private static readonly Brush WarnFg = CreateBrush("#FBBF24");
    private static readonly Brush FailBg = CreateBrush("#3B1518");
    private static readonly Brush FailFg = CreateBrush("#F87171");
    private static readonly Brush ActiveBadgeBg = CreateBrush("#163244");
    private static readonly Brush InactiveBadgeBg = CreateBrush("#1E222E");
    private static readonly Brush AccentFg = CreateBrush("#38BDF8");
    private static readonly Brush MutedFg = CreateBrush("#9CA3AF");

    private int _currentStep = 1;
    private SystemCheckResult? _systemResult;
    private DependencyCheckResult? _depsResult;
    private bool _isBusy;
    private CancellationTokenSource? _installCts;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            UpdateStepUI();
            await RunSystemCheckAsync();
        };
    }

    private static SolidColorBrush CreateBrush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));

    private void UpdateStepUI()
    {
        TabSystemCheck.Visibility = _currentStep == 1 ? Visibility.Visible : Visibility.Collapsed;
        TabDependencies.Visibility = _currentStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        TabInstallOptions.Visibility = _currentStep == 3 ? Visibility.Visible : Visibility.Collapsed;

        SetBadge(StepBadge1, StepLabel1, _currentStep == 1);
        SetBadge(StepBadge2, StepLabel2, _currentStep == 2);
        SetBadge(StepBadge3, StepLabel3, _currentStep == 3);

        BackBtn.IsEnabled = !_isBusy && _currentStep > 1;
        CancelBtn.Content = _currentStep == 3 ? "退出" : "取消";

        if (_currentStep == 1)
        {
            bool canProceed = !_isBusy && _systemResult?.CanProceed == true;
            NextBtn.IsEnabled = canProceed;
            NextBtn.Content = "下一步";
            ExitSuggestBtn.Visibility = _systemResult?.Verdict == SystemVerdict.Fail
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        else if (_currentStep == 2)
        {
            ExitSuggestBtn.Visibility = Visibility.Collapsed;
            bool blocking = _depsResult?.Items.Any(i =>
                i.AutoInstallable && i.Status is DependencyStatus.Missing or DependencyStatus.Outdated) == true;
            NextBtn.IsEnabled = !_isBusy && _depsResult is not null && !blocking;
            NextBtn.Content = "下一步";
            InstallDepsBtn.Visibility = blocking ? Visibility.Visible : Visibility.Collapsed;
            InstallDepsBtn.IsEnabled = !_isBusy && blocking;
        }
        else
        {
            ExitSuggestBtn.Visibility = Visibility.Collapsed;
            NextBtn.IsEnabled = false;
            NextBtn.Content = "完成";
        }
    }

    private static void SetBadge(System.Windows.Controls.Border badge, System.Windows.Controls.TextBlock label, bool active)
    {
        badge.Background = active ? ActiveBadgeBg : InactiveBadgeBg;
        label.Foreground = active ? AccentFg : MutedFg;
    }

    private async Task RunSystemCheckAsync()
    {
        _isBusy = true;
        RecheckSystemBtn.IsEnabled = false;
        SystemBanner.Background = InactiveBadgeBg;
        SystemBannerText.Text = "正在检测电脑配置，请稍候…";
        SystemBannerText.Foreground = MutedFg;
        UpdateStepUI();

        try
        {
            string targetPath = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            _systemResult = await Task.Run(() =>
            {
                var probe = new WindowsHardwareProbe();
                var snapshot = probe.Capture(targetPath);
                return SystemEvaluator.Evaluate(snapshot, new SystemCheckOptions(targetPath, IncludeModels: false));
            });

            SystemItemsList.ItemsSource = _systemResult.Items.Select(item =>
            {
                var (text, bg, fg) = item.Status switch
                {
                    CheckStatus.Pass => ("通过", PassBg, PassFg),
                    CheckStatus.Warn => ("提醒", WarnBg, WarnFg),
                    _ => ("不达标", FailBg, FailFg)
                };
                return new CheckRowViewModel(item.Title, item.Requirement, item.DetectedValue, item.Message, text, bg, fg);
            }).ToList();

            (SystemBanner.Background, SystemBannerText.Foreground) = _systemResult.Verdict switch
            {
                SystemVerdict.Pass => (PassBg, PassFg),
                SystemVerdict.PassWithWarnings => (WarnBg, WarnFg),
                _ => (FailBg, FailFg)
            };
            SystemBannerText.Text = _systemResult.Summary;
        }
        catch (Exception ex)
        {
            SystemBanner.Background = FailBg;
            SystemBannerText.Foreground = FailFg;
            SystemBannerText.Text = $"系统检测出错：{ex.Message}";
        }
        finally
        {
            _isBusy = false;
            RecheckSystemBtn.IsEnabled = true;
            UpdateStepUI();
        }
    }

    private async Task RunDepsCheckAsync()
    {
        _isBusy = true;
        RecheckDepsBtn.IsEnabled = false;
        DepsBanner.Background = InactiveBadgeBg;
        DepsBannerText.Foreground = MutedFg;
        DepsBannerText.Text = "正在检测本机环境依赖…";
        UpdateStepUI();

        try
        {
            _depsResult = await Task.Run(() =>
            {
                SystemPathManager.RefreshCurrentProcessPath();
                return DependencyChecker.CheckAll();
            });

            DepsItemsList.ItemsSource = _depsResult.Items.Select(item =>
            {
                var (text, bg, fg) = item.Status switch
                {
                    DependencyStatus.Installed => ("已就绪", PassBg, PassFg),
                    DependencyStatus.Warning => ("提醒", WarnBg, WarnFg),
                    DependencyStatus.Outdated => ("版本过低", WarnBg, WarnFg),
                    _ => item.AutoInstallable ? ("缺失", FailBg, FailFg) : ("需手动", WarnBg, WarnFg)
                };
                string versionText = string.IsNullOrWhiteSpace(item.DetectedVersion) ? "未检测到" : item.DetectedVersion;
                return new DepRowViewModel(item.DisplayName, item.Requirement, versionText, item.Message, text, bg, fg);
            }).ToList();

            bool autoMissing = _depsResult.Items.Any(i =>
                i.AutoInstallable && i.Status is DependencyStatus.Missing or DependencyStatus.Outdated);

            if (autoMissing)
            {
                DepsBanner.Background = WarnBg;
                DepsBannerText.Foreground = WarnFg;
                DepsBannerText.Text = "检测到缺少或过期的环境依赖。点击右上角「确认下载并安装依赖」，将自动下载、静默安装并写入系统级 PATH。";
            }
            else if (_depsResult.Items.Any(i => i.Status == DependencyStatus.Warning))
            {
                DepsBanner.Background = WarnBg;
                DepsBannerText.Foreground = WarnFg;
                DepsBannerText.Text = "必要依赖已就绪，但 NVIDIA 驱动存在版本提醒，点击「下一步」可继续安装。";
            }
            else
            {
                DepsBanner.Background = PassBg;
                DepsBannerText.Foreground = PassFg;
                DepsBannerText.Text = "所有环境依赖已就绪，点击「下一步」继续安装。";
            }
        }
        catch (Exception ex)
        {
            DepsBanner.Background = FailBg;
            DepsBannerText.Foreground = FailFg;
            DepsBannerText.Text = $"依赖检测出错：{ex.Message}";
        }
        finally
        {
            _isBusy = false;
            RecheckDepsBtn.IsEnabled = true;
            UpdateStepUI();
        }
    }

    private async void RecheckSystem_Click(object sender, RoutedEventArgs e) => await RunSystemCheckAsync();
    private async void RecheckDeps_Click(object sender, RoutedEventArgs e) => await RunDepsCheckAsync();

    private async void InstallDeps_Click(object sender, RoutedEventArgs e)
    {
        if (_depsResult is null) return;
        _isBusy = true;
        InstallDepsBtn.IsEnabled = false;
        RecheckDepsBtn.IsEnabled = false;
        DownloadPanel.Visibility = Visibility.Visible;
        DownloadProgressBar.IsIndeterminate = true;
        UpdateStepUI();

        _installCts = new CancellationTokenSource();
        var installer = new DependencyInstaller();

        var progress = new Progress<InstallStepProgress>(p =>
        {
            DownloadTitleText.Text = $"{p.DisplayName} · {p.Stage}";
            if (p.Percent is double pct)
            {
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = Math.Clamp(pct, 0, 100);
            }
            else
            {
                DownloadProgressBar.IsIndeterminate = true;
            }

            string speed = FormatSpeed(p.BytesPerSecond);
            string stall = p.ZeroSpeedDuration >= TimeSpan.FromSeconds(3)
                ? $"（无速度 {p.ZeroSpeedDuration.TotalSeconds:F0} 秒）"
                : "";
            DownloadSpeedText.Text = $"{speed}{stall}";
            string sourceSuffix = string.IsNullOrWhiteSpace(p.SourceLabel) ? "" : $" [{p.SourceLabel}]";
            DownloadDetailText.Text = p.Message + sourceSuffix;
        });

        try
        {
            var summary = await installer.InstallMissingAsync(
                _depsResult.Items,
                progress,
                onStalled: ctx => Dispatcher.InvokeAsync(() =>
                {
                    var dialog = new StallPromptWindow(ctx) { Owner = this };
                    dialog.ShowDialog();
                    return dialog.Resolution;
                }).Task,
                cancellationToken: _installCts.Token);

            await RunDepsCheckAsync();

            if (summary.AllSucceeded && _depsResult?.Items.Any(i =>
                    i.AutoInstallable && i.Status is DependencyStatus.Missing or DependencyStatus.Outdated) == false)
            {
                DownloadDetailText.Text = "所有依赖已安装并写入系统级 PATH，即将进入下一步。";
                _currentStep = 3;
                UpdateStepUI();
            }
            else if (summary.CancelledOrManual)
            {
                DownloadDetailText.Text = summary.ErrorMessage ?? "请手动完成依赖安装后点击「重新检测」。";
            }
        }
        catch (OperationCanceledException)
        {
            DownloadDetailText.Text = "已取消依赖安装。";
        }
        catch (Exception ex)
        {
            DownloadDetailText.Text = $"安装失败：{ex.Message}";
        }
        finally
        {
            _installCts?.Dispose();
            _installCts = null;
            _isBusy = false;
            RecheckDepsBtn.IsEnabled = true;
            UpdateStepUI();
        }
    }

    private static string FormatSpeed(double bytesPerSecond)
    {
        if (bytesPerSecond <= 0) return "0 KB/s";
        if (bytesPerSecond >= 1024 * 1024) return $"{bytesPerSecond / (1024 * 1024):F2} MB/s";
        return $"{bytesPerSecond / 1024:F1} KB/s";
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _currentStep <= 1) return;
        _currentStep--;
        UpdateStepUI();
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        if (_currentStep == 1)
        {
            _currentStep = 2;
            UpdateStepUI();
            if (_depsResult is null)
            {
                await RunDepsCheckAsync();
            }
        }
        else if (_currentStep == 2)
        {
            _currentStep = 3;
            UpdateStepUI();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            var answer = MessageBox.Show(this, "正在执行下载或安装，确定要取消并退出吗？", "确认退出",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
            _installCts?.Cancel();
        }
        Close();
    }
}
