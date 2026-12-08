using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using NoCodeMotion.Services.WebHmi;

namespace NoCodeMotion.Views
{
    /// <summary>WPF 外壳：内嵌 WebBrowser，打开即自动连接内置 Web HMI 服务并显示自定义页面内容。</summary>
    public partial class WebHmiWindow : Window
    {
        private readonly string _endPoint;
        private readonly string _url;

        static WebHmiWindow()
        {
            // WebBrowser 默认按 IE7 渲染，这里在 HKCU 里声明本进程用 IE11，保证页面脚本可用（无需管理员权限）
            try
            {
                string exe = Path.GetFileName(Process.GetCurrentProcess().MainModule?.FileName ?? "NoCodeMotion.exe");
                using var key = Registry.CurrentUser.CreateSubKey(
                    @"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_BROWSER_EMULATION");
                key?.SetValue(exe, 11000, RegistryValueKind.DWord);
            }
            catch { }
        }

        public WebHmiWindow(string endPoint, string url)
        {
            InitializeComponent();
            _endPoint = endPoint;
            _url = url;
            UrlText.Text = "自动连接 " + url;
            Title = "Web HMI - " + endPoint;
            Browser.Navigate(url);
        }

        private void Refresh_Click(object sender, RoutedEventArgs e) => Browser.Refresh();

        private void BrowserOpen_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(_url) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, "打开浏览器失败：" + ex.Message, "Web HMI", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        private void Generate_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                Title = "生成独立 Web HMI 外壳项目（WPF）",
                FileName = "WebHmiShell.csproj",
                Filter = "C# 项目 (*.csproj)|*.csproj",
                OverwritePrompt = true
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                var dir = Path.GetDirectoryName(dlg.FileName)!;
                WebHmiShellExporter.Export(dir, _endPoint);
                MessageBox.Show(this,
                    $"已在「{dir}」生成独立 WPF 外壳项目。\n\n"
                    + "用 Visual Studio 打开 WebHmiShell.csproj 编译即可得到独立 exe；\n"
                    + $"IP 和端口写在 hmi-endpoint.txt（当前：{_endPoint}），打开即自动连接。\n"
                    + "注意：外壳只负责显示与操作，需保持本机 NoCodeMotion 运行并提供 Web HMI 服务。",
                    "生成完成", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "生成失败：" + ex.Message, "Web HMI", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Stop_Click(object sender, RoutedEventArgs e)
        {
            WebHmiServer.Instance.Stop();
            UrlText.Text = "服务已停止";
        }

        protected override void OnClosed(EventArgs e)
        {
            WebHmiServer.Instance.Stop();
            base.OnClosed(e);
        }
    }
}
