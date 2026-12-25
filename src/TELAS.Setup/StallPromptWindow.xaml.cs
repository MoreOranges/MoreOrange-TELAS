using System.Diagnostics;
using System.Windows;
using TELAS.Core.Downloads;

namespace TELAS.Setup;

public partial class StallPromptWindow : Window
{
    public StallResolution Resolution { get; private set; } = StallResolution.ContinueWaiting;
    private readonly string _url;

    public StallPromptWindow(StallPromptContext context)
    {
        InitializeComponent();
        _url = context.ManualPageUrl;
        MessageText.Text =
            $"当前下载源（{context.CurrentSource.Label}）已连续 {context.ZeroSpeedDuration.TotalSeconds:F0} 秒下载速度为 0。" +
            "您可以打开下方官方网址自行下载安装，或者让安装程序继续等待。";
        UrlBox.Text = _url;
    }

    private void OpenUrl_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(_url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"无法打开浏览器：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        Resolution = StallResolution.ContinueWaiting;
        DialogResult = true;
    }

    private void Manual_Click(object sender, RoutedEventArgs e)
    {
        Resolution = StallResolution.AbortForManualDownload;
        DialogResult = true;
    }
}
