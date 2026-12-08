using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using NoCodeMotion.Services.WebHmi;

namespace NoCodeMotion.Views
{
    /// <summary>
    /// 远程交互软件外壳：默认显示操作员页面，顶部按钮切换工程师页面 / 自定义页面。
    /// 页面实例缓存复用，内容区拉伸填满窗口，随窗口最大化自适应。
    /// 内置 Web HMI 服务仍在后台提供浏览器访问（关闭本窗口时停止）。
    /// </summary>
    public partial class WebHmiWindow : Window
    {
        private readonly Dictionary<string, UserControl> _pages = new();
        private readonly string _endPoint;

        public WebHmiWindow(string endPoint, string url)
        {
            InitializeComponent();
            _endPoint = endPoint;
            Title = "远程交互软件 - " + endPoint;
            ShowPage("Operator");
        }

        private void PageButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is string key)
                ShowPage(key);
        }

        private void ShowPage(string key)
        {
            if (!_pages.TryGetValue(key, out var page))
            {
                page = key switch
                {
                    "Engineer" => new EngineerPage(),
                    "Custom" => new CustomDesignerPage(),
                    _ => new OperatorPage(),
                };
                // 覆盖设计时的固定尺寸，让页面跟随窗口自适应最大化
                page.HorizontalAlignment = HorizontalAlignment.Stretch;
                page.VerticalAlignment = VerticalAlignment.Stretch;
                page.Width = double.NaN;
                page.Height = double.NaN;
                _pages[key] = page;
            }
            PageHost.Content = page;
        }

        protected override void OnClosed(EventArgs e)
        {
            WebHmiServer.Instance.Stop();
            base.OnClosed(e);
        }
    }
}
