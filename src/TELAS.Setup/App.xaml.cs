using System.Windows;
using TELAS.Core.Install;

namespace TELAS.Setup;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length >= 2 && e.Args[0].Equals("--uninstall", StringComparison.OrdinalIgnoreCase))
        {
            string installDir = e.Args[1];
            var confirm = MessageBox.Show(
                $"确定要卸载位于以下目录的 TELAS 吗？\n\n{installDir}",
                "卸载 TELAS",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm == MessageBoxResult.Yes)
            {
                var removeData = MessageBox.Show(
                    "是否同时删除模型文件夹（models）和已生成的作品（outputs）？\n\n选择「否」将保留您的模型与视频作品。",
                    "保留数据",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                TelasInstaller.Uninstall(installDir, removeData == MessageBoxResult.Yes);
                MessageBox.Show("TELAS 已完成卸载。", "卸载完成", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            Shutdown(0);
            return;
        }

        base.OnStartup(e);
    }
}
