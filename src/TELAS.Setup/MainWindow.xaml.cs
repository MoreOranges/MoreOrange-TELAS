using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using TELAS.Core.Dependencies;
using TELAS.Core.Downloads;
using TELAS.Core.EnvironmentConfig;
using TELAS.Core.Install;
using TELAS.Core.Models;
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

public sealed class OptionalModelItemViewModel
{
    public required ModelAsset Asset { get; init; }
    public required string Label { get; init; }
    public bool IsSelected { get; set; }
}

public partial class MainWindow : Window
{
    private static readonly Brush PassBg = CreateBrush("#DCFCE7");
    private static readonly Brush PassFg = CreateBrush("#15803D");
    private static readonly Brush WarnBg = CreateBrush("#FEF3C7");
    private static readonly Brush WarnFg = CreateBrush("#B45309");
    private static readonly Brush FailBg = CreateBrush("#FEE2E2");
    private static readonly Brush FailFg = CreateBrush("#B91C1C");
    private static readonly Brush ActiveBadgeBg = CreateBrush("#E0F2FE");
    private static readonly Brush InactiveBadgeBg = CreateBrush("#E2E8F0");
    private static readonly Brush AccentFg = CreateBrush("#0369A1");
    private static readonly Brush MutedFg = CreateBrush("#64748B");

    private int _currentStep = 1;
    private SystemCheckResult? _systemResult;
    private DependencyCheckResult? _depsResult;
    private bool _isBusy;
    private bool _installFinished;
    private CancellationTokenSource? _installCts;
    private readonly List<OptionalModelItemViewModel> _optionalModels;
    private readonly string _setupSourceDir;

    public MainWindow()
    {
        InitializeComponent();
        _setupSourceDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        _optionalModels = ModelCatalog.Optional.Select(m => new OptionalModelItemViewModel
        {
            Asset = m,
            Label = $"{m.DisplayName}（约 {m.ApproxBytes / (1024.0 * 1024.0 * 1024.0):F2} GB）",
            IsSelected = false
        }).ToList();
        OptionalModelsList.ItemsSource = _optionalModels;

        string defaultDrive = GetLargestFreeFixedDrive() ?? Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        InstallDirBox.Text = Path.Combine(defaultDrive, "TELAS");

        int localRequired = ModelCatalog.CountLocalMatches(_setupSourceDir, ModelCatalog.Required);
        if (localRequired > 0)
        {
            InstallRequiredModelsCheck.IsChecked = true;
            LocalModelHintText.Text = $"检测到安装目录同级的 models 文件夹中已有 {localRequired}/{ModelCatalog.Required.Count} 个必装模型，将优先本地导入。";
            LocalModelHintText.Visibility = Visibility.Visible;
        }

        Loaded += async (_, _) =>
        {
            UpdateStepUI();
            await RunSystemCheckAsync();
        };
    }

    private static string? GetLargestFreeFixedDrive()
    {
        try
        {
            return DriveInfo.GetDrives()
                .Where(d => d.IsReady && d.DriveType == DriveType.Fixed)
                .OrderByDescending(d => d.AvailableFreeSpace)
                .Select(d => d.Name)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static SolidColorBrush CreateBrush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));

    private void UpdateStepUI()
    {
        TabSystemCheck.Visibility = _currentStep == 1 ? Visibility.Visible : Visibility.Collapsed;
        TabDependencies.Visibility = _currentStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        TabInstallOptions.Visibility = _currentStep == 3 ? Visibility.Visible : Visibility.Collapsed;

        SetBadge(StepBadge1, StepLabel1, "1. 系统检测", _currentStep == 1, _currentStep > 1);
        SetBadge(StepBadge2, StepLabel2, "2. 环境依赖", _currentStep == 2, _currentStep > 2);
        SetBadge(StepBadge3, StepLabel3, "3. 安装设置", _currentStep == 3, _installFinished);

        BackBtn.IsEnabled = !_isBusy && _currentStep > 1;
        CancelBtn.Content = _currentStep == 3 ? "退出" : "取消";
        OpenInstallDirBtn.Visibility = _installFinished ? Visibility.Visible : Visibility.Collapsed;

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
                i.IsRequired && i.AutoInstallable && i.Status is DependencyStatus.Missing or DependencyStatus.Outdated) == true;
            NextBtn.IsEnabled = !_isBusy && _depsResult is not null && !blocking;
            NextBtn.Content = "下一步";
            InstallDepsBtn.Visibility = blocking ? Visibility.Visible : Visibility.Collapsed;
            InstallDepsBtn.IsEnabled = !_isBusy && blocking;
        }
        else
        {
            ExitSuggestBtn.Visibility = Visibility.Collapsed;
            InstallDirBox.IsEnabled = !_isBusy && !_installFinished;
            BrowseDirBtn.IsEnabled = !_isBusy && !_installFinished;
            InstallClientCheck.IsEnabled = !_isBusy && !_installFinished;
            InstallRequiredModelsCheck.IsEnabled = !_isBusy && !_installFinished;
            OptionalModelsList.IsEnabled = !_isBusy && !_installFinished;

            if (_installFinished)
            {
                BackBtn.IsEnabled = false;
                NextBtn.IsEnabled = true;
                NextBtn.Content = "退出";
                CancelBtn.Visibility = Visibility.Collapsed;
            }
            else
            {
                CancelBtn.Visibility = Visibility.Visible;
                bool hasSelection = InstallClientCheck.IsChecked == true ||
                                    InstallRequiredModelsCheck.IsChecked == true ||
                                    _optionalModels.Any(m => m.IsSelected);
                NextBtn.IsEnabled = !_isBusy && hasSelection && !string.IsNullOrWhiteSpace(InstallDirBox.Text);
                NextBtn.Content = "确定安装";
            }
            UpdateDiskFreeHint();
        }
    }

    private static void SetBadge(System.Windows.Controls.Border badge, System.Windows.Controls.TextBlock label,
        string baseText, bool active, bool completed)
    {
        if (completed)
        {
            badge.Background = PassBg;
            label.Foreground = PassFg;
            label.Text = "✓ " + baseText;
        }
        else if (active)
        {
            badge.Background = ActiveBadgeBg;
            label.Foreground = AccentFg;
            label.Text = baseText;
        }
        else
        {
            badge.Background = InactiveBadgeBg;
            label.Foreground = MutedFg;
            label.Text = baseText;
        }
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
                    DependencyStatus.Warning => (item.IsRequired ? "提醒" : "可选", WarnBg, WarnFg),
                    DependencyStatus.Outdated => ("版本过低", WarnBg, WarnFg),
                    _ => item.AutoInstallable ? ("缺失", FailBg, FailFg) : ("需手动", WarnBg, WarnFg)
                };
                string versionText = string.IsNullOrWhiteSpace(item.DetectedVersion) ? "未检测到" : item.DetectedVersion;
                return new DepRowViewModel(item.DisplayName, item.Requirement, versionText, item.Message, text, bg, fg);
            }).ToList();

            bool autoMissing = _depsResult.Items.Any(i =>
                i.IsRequired && i.AutoInstallable && i.Status is DependencyStatus.Missing or DependencyStatus.Outdated);

            if (autoMissing)
            {
                DepsBanner.Background = WarnBg;
                DepsBannerText.Foreground = WarnFg;
                DepsBannerText.Text = "检测到缺少或过期的环境依赖。点击右上角「确认下载并安装依赖」，将自动下载、静默安装并写入系统级 PATH。";
            }
            else if (_depsResult.Items.Any(i => i.Id == DependencyId.NvidiaDriver && i.Status == DependencyStatus.Warning))
            {
                DepsBanner.Background = WarnBg;
                DepsBannerText.Foreground = WarnFg;
                DepsBannerText.Text = "必需依赖已就绪，但 NVIDIA 驱动低于内置引擎要求的 CUDA 13.0（升级驱动前无法生成视频），点击「下一步」可继续安装。";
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
                    i.IsRequired && i.AutoInstallable && i.Status is DependencyStatus.Missing or DependencyStatus.Outdated) == false)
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
        else if (_currentStep == 3)
        {
            if (_installFinished)
            {
                Close();
                return;
            }
            await RunFinalInstallAsync();
        }
    }

    private void InstallDirBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateDiskFreeHint();
        if (_currentStep == 3) UpdateStepUI();
    }

    private void BrowseDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择 TELAS 安装目录",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
        {
            string picked = dialog.FolderName;
            string trimmed = picked.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string leaf = Path.GetFileName(trimmed);
            InstallDirBox.Text = string.Equals(leaf, "TELAS", StringComparison.OrdinalIgnoreCase)
                ? picked
                : Path.Combine(picked, "TELAS");
        }
    }

    private void OptionCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _currentStep != 3) return;
        UpdateStepUI();
    }

    private void OptionalModelCheck_Click(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _currentStep != 3) return;
        UpdateStepUI();
    }

    private void UpdateDiskFreeHint()
    {
        if (DiskFreeText is null || InstallDirBox is null) return;
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(InstallDirBox.Text.Trim()));
            if (string.IsNullOrWhiteSpace(root))
            {
                DiskFreeText.Text = "请输入有效的绝对路径。";
                DiskFreeText.Foreground = FailFg;
                return;
            }

            var drive = new DriveInfo(root);
            double freeGiB = drive.IsReady ? drive.AvailableFreeSpace / (double)SystemEvaluator.GiB : 0;
            bool includeModels = InstallRequiredModelsCheck.IsChecked == true;
            double needGiB = includeModels ? 33.0 : 3.0;
            needGiB += _optionalModels.Where(m => m.IsSelected).Sum(m => m.Asset.ApproxBytes / (double)SystemEvaluator.GiB);

            bool ok = freeGiB >= needGiB;
            string allDrivesSummary = string.Join("  ·  ",
                DriveInfo.GetDrives()
                    .Where(d => d.IsReady && d.DriveType == DriveType.Fixed)
                    .Select(d => $"{d.Name} {d.AvailableFreeSpace / (double)SystemEvaluator.GiB:F1} GB"));
            string targetHint = ok
                ? $"目标盘 {root} 可用 {freeGiB:F1} GB（预计需要约 {needGiB:F1} GB）"
                : $"空间不足：目标盘 {root} 仅剩 {freeGiB:F1} GB，预计需要约 {needGiB:F1} GB";
            DiskFreeText.Text = string.IsNullOrWhiteSpace(allDrivesSummary)
                ? targetHint
                : $"{targetHint}\n全部磁盘可用：{allDrivesSummary}";
            DiskFreeText.Foreground = ok ? PassFg : FailFg;
            if (DiskUsageBar is not null)
            {
                DiskUsageBar.Value = drive.IsReady && drive.TotalSize > 0
                    ? Math.Clamp((drive.TotalSize - drive.AvailableFreeSpace) * 100.0 / drive.TotalSize, 0, 100)
                    : 0;
                DiskUsageBar.Foreground = ok ? AccentFg : FailFg;
            }
        }
        catch
        {
            DiskFreeText.Text = "无法读取目标盘可用空间。";
            DiskFreeText.Foreground = WarnFg;
        }
    }

    private async Task RunFinalInstallAsync()
    {
        _isBusy = true;
        InstallProgressPanel.Visibility = Visibility.Visible;
        InstallProgressBar.IsIndeterminate = false;
        InstallProgressBar.Value = 0;
        UpdateStepUI();

        _installCts = new CancellationTokenSource();
        var installer = new TelasInstaller();

        var request = new InstallRequest(
            SetupSourceDir: _setupSourceDir,
            InstallDir: InstallDirBox.Text.Trim(),
            InstallClientAndWebUi: InstallClientCheck.IsChecked == true,
            InstallRequiredModels: InstallRequiredModelsCheck.IsChecked == true,
            OptionalModels: _optionalModels.Where(m => m.IsSelected).Select(m => m.Asset).ToList());

        var progress = new Progress<InstallProgressReport>(p =>
        {
            InstallProgressBar.Value = Math.Clamp(p.Percent, 0, 100);
            InstallStageText.Text = $"{p.Stage}（{p.Percent:F0}%）";
            InstallSpeedText.Text = p.BytesPerSecond > 0 ? FormatSpeed(p.BytesPerSecond) : "";
            InstallDetailText.Text = p.Detail;
        });

        try
        {
            var outcome = await installer.InstallAsync(
                request,
                progress,
                onStalled: ctx => Dispatcher.InvokeAsync(() =>
                {
                    var dialog = new StallPromptWindow(ctx) { Owner = this };
                    dialog.ShowDialog();
                    return dialog.Resolution;
                }).Task,
                cancellationToken: _installCts.Token);

            if (!outcome.Succeeded)
            {
                InstallStageText.Text = "安装失败";
                InstallDetailText.Text = outcome.ErrorMessage ?? "未知错误。";
                MessageBox.Show(this, InstallDetailText.Text, "安装失败", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            _installFinished = true;
            InstallProgressBar.Value = 100;
            InstallStageText.Text = outcome.HasManualModelsPending ? "安装完成（部分模型待手动下载）" : "安装完成！";
            InstallSpeedText.Text = "";
            string summary = $"安装目录：{outcome.InstallDir}";
            if (outcome.ImportedModels.Count > 0) summary += $"\n本地导入模型：{outcome.ImportedModels.Count} 个";
            if (outcome.DownloadedModels.Count > 0) summary += $"\n在线下载模型：{outcome.DownloadedModels.Count} 个";
            if (outcome.ManualModelUrls.Count > 0) summary += $"\n需手动下载：{string.Join("；", outcome.ManualModelUrls)}";
            InstallDetailText.Text = summary;
        }
        catch (OperationCanceledException)
        {
            InstallStageText.Text = "已取消安装";
            InstallDetailText.Text = "用户已取消安装操作。";
        }
        catch (Exception ex)
        {
            InstallStageText.Text = "安装异常";
            InstallDetailText.Text = ex.Message;
        }
        finally
        {
            _installCts?.Dispose();
            _installCts = null;
            _isBusy = false;
            UpdateStepUI();
        }
    }

    private void OpenInstallDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string dir = InstallDirBox.Text.Trim();
            if (Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"无法打开目录：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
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
