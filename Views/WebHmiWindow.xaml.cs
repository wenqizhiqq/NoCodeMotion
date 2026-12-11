using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NoCodeMotion.Services.WebHmi;

namespace NoCodeMotion.Views
{
    /// <summary>
    /// 远程交互软件外壳：默认显示自定义页面（2026-12-11 用户），顶部按钮切换操作员 / 工程师页面。
    /// 页面实例缓存复用，内容区拉伸填满窗口，随窗口最大化自适应。
    /// 内置 Web HMI 服务仍在后台提供浏览器访问（关闭本窗口时停止）。
    /// </summary>
    public partial class WebHmiWindow : Window
    {
        private readonly Dictionary<string, UserControl> _pages = new();
        private readonly string _endPoint;

        // F11 全屏：记下进入前的窗口样式，退出时原样还原
        private bool _fullScreen;
        private WindowStyle _prevStyle;
        private WindowState _prevState;
        private ResizeMode _prevResize;

        public WebHmiWindow(string endPoint, string url)
        {
            InitializeComponent();
            _endPoint = endPoint;
            Title = "远程交互软件 - " + endPoint;
            ShowPage("Custom");
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.F11) return;
            e.Handled = true;
            ToggleFullScreen();
        }

        private void FullScreenHint_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
            => ToggleFullScreen();

        /// <summary>F11 全屏切换（2026-12-11 用户）：无边框铺满屏幕，再按一次回到普通窗口。</summary>
        private void ToggleFullScreen()
        {
            if (!_fullScreen)
            {
                _prevStyle = WindowStyle;
                _prevState = WindowState;
                _prevResize = ResizeMode;

                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                // 先还原再最大化，否则部分机器上边框不会立刻消失
                if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
                WindowState = WindowState.Maximized;
            }
            else
            {
                WindowStyle = _prevStyle;
                ResizeMode = _prevResize;
                WindowState = _prevState;
            }

            _fullScreen = !_fullScreen;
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
