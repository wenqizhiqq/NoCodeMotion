// ◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓​⁣​
// ◆温​启‍志​◆⁠编‍写‍◇‌微‌信‍﹕‌1⁠8‌7​◆‌1‍9​3‌6‌◇‌1‌3⁠9‌9‌　⁠※‌保‌留‍所‍有‌权‍利⁠请‍勿‌删‌除‍◇​⁣​
// ◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓​⁣​
using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NoCodeMotion.Services.WebHmi;
using NoCodeMotion.ViewModels;

namespace NoCodeMotion.Views
{
    /// <summary>
    /// 自定义页面（可视化设计器）：
    /// 左侧工具箱（拖控件）→ 中间画布（拖位置 / 右下角手柄拖大小）→ 右侧属性面板（配动作）。
    /// 设计模式只摆布局；运行模式按钮 / 输入框生效，显示框由 250ms 定时器读回真实值。
    /// </summary>
    public partial class CustomDesignerPage : UserControl
    {
        private readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromMilliseconds(250) };

        // 拖动 / 缩放状态（同一时刻只有一个控件在被拖）
        private DesignerWidgetVM? _drag;
        private bool _dragMove, _dragSize;
        private Point _start;
        private double _startX, _startY, _startW, _startH;

        private CustomDesignerViewModel? VM => DataContext as CustomDesignerViewModel;

        public CustomDesignerPage()
        {
            InitializeComponent();
            DataContext = new CustomDesignerViewModel();

            // 显示框实时读回（页面可见时才跑，Unloaded 停止——页面被 MainWindow 缓存）
            _live.Tick += (_, _) => VM?.RefreshLive();
            Loaded += (_, _) => _live.Start();
            Unloaded += (_, _) => _live.Stop();

            // Delete 删除选中控件（正在输入框里编辑时不拦截）
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Delete) return;
                if (Keyboard.FocusedElement is TextBox) return;
                if (VM != null && VM.IsDesign && VM.SelectedWidget != null)
                {
                    VM.DeleteSelected();
                    e.Handled = true;
                }
            };
        }

        // ===== 工具箱拖拽 =====

        private void ToolboxItem_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            if (sender is FrameworkElement { Tag: string type } fe && !string.IsNullOrEmpty(type))
                DragDrop.DoDragDrop(fe, new DataObject("designer-widget-type", type), DragDropEffects.Copy);
        }

        private void Canvas_Drop(object sender, DragEventArgs e)
        {
            var vm = VM;
            if (vm == null || !vm.IsDesign) return;
            if (!e.Data.GetDataPresent("designer-widget-type")) return;
            var type = e.Data.GetData("designer-widget-type") as string;
            if (string.IsNullOrEmpty(type)) return;

            var p = e.GetPosition(DesignerCanvas);
            // 让控件以鼠标点为中心放置，位置取整避免拖出 0.5px 的模糊边界
            double x = System.Math.Max(0, System.Math.Round(p.X - 65));
            double y = System.Math.Max(0, System.Math.Round(p.Y - 18));
            var added = vm.AddWidget(type, x, y);
            // 落点在某分页的内容区里 → 直接挂到该分页的当前页
            if (added.Model.WidgetType != "分页")
                AssignTabAt(added.Model, p, vm, exclude: added.Model);
        }

        // ===== 控件拖动 / 缩放 =====

        private void Widget_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var vm = VM;
            if (vm == null || sender is not FrameworkElement fe) return;
            if (fe.DataContext is not DesignerWidgetVM wvm) return;

            vm.SelectedWidget = wvm;              // 点击即选中（运行模式也允许选中看属性）
            if (!vm.IsDesign) return;             // 运行模式不拖拽，按钮 / 输入框自己接管

            _drag = wvm; _dragMove = true; _dragSize = false;
            _start = e.GetPosition(DesignerCanvas);
            _startX = wvm.Model.X; _startY = wvm.Model.Y;
            fe.CaptureMouse();
            e.Handled = true;
        }

        private void Grip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var vm = VM;
            if (vm == null || !vm.IsDesign) return;
            if (sender is not FrameworkElement fe) return;
            if (fe.DataContext is not DesignerWidgetVM wvm) return;

            vm.SelectedWidget = wvm;
            _drag = wvm; _dragSize = true; _dragMove = false;
            _start = e.GetPosition(DesignerCanvas);
            _startW = wvm.Model.Width; _startH = wvm.Model.Height;
            fe.CaptureMouse();
            e.Handled = true;
        }

        private void Widget_MouseMove(object sender, MouseEventArgs e)
        {
            if (_drag == null) return;
            var vm = VM;
            if (vm == null || !vm.IsDesign) return;
            var p = e.GetPosition(DesignerCanvas);

            if (_dragMove)
            {
                _drag.Model.X = System.Math.Max(0, System.Math.Round(_startX + p.X - _start.X));
                _drag.Model.Y = System.Math.Max(0, System.Math.Round(_startY + p.Y - _start.Y));
            }
            else if (_dragSize)
            {
                _drag.Model.Width = System.Math.Max(40, System.Math.Round(_startW + p.X - _start.X));
                _drag.Model.Height = System.Math.Max(24, System.Math.Round(_startH + p.Y - _start.Y));
            }
        }

        private void Widget_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            var vm = VM;
            if (vm != null && _dragMove && _drag != null && _drag.Model.WidgetType != "分页")
            {
                // 拖动结束：落点在某分页内容区 → 挂到该分页当前页；否则回主画布
                AssignTabAt(_drag.Model, e.GetPosition(DesignerCanvas), vm, exclude: _drag.Model);
            }
            if (sender is FrameworkElement fe) fe.ReleaseMouseCapture();
            _drag = null;
            _dragMove = _dragSize = false;
        }

        /// <summary>
        /// 把控件的分页归属按落点重新指派：落点在某分页内容区（页头以下）→ TabName=该分页、PageName=其当前页；
        /// 落点不在任何分页里 → 归属清空（主画布）。分页控件本身不参与。
        /// </summary>
        private static void AssignTabAt(Models.DesignerWidget model, Point p, CustomDesignerViewModel vm, Models.DesignerWidget exclude)
        {
            Models.DesignerWidget? hit = null;
            // 从上层往下找（集合后面的画在上层）
            for (int i = vm.Widgets.Count - 1; i >= 0; i--)
            {
                var w = vm.Widgets[i].Model;
                if (w.WidgetType != "分页" || ReferenceEquals(w, exclude)) continue;
                // 内容区：页头约 38px 高，命中判定排除页头
                if (p.X >= w.X && p.X <= w.X + w.Width && p.Y >= w.Y + 38 && p.Y <= w.Y + w.Height) { hit = w; break; }
            }

            if (hit != null)
            {
                var tabVm = vm.Widgets.FirstOrDefault(w => ReferenceEquals(w.Model, hit));
                model.TabName = hit.Name ?? "";
                model.PageName = tabVm?.SelectedPage ?? "";
            }
            else
            {
                model.TabName = "";
                model.PageName = "";
            }
            vm.UpdateTabVisibility();
        }

        // ===== 运行时：按钮 / 输入框 =====

        private void WidgetButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is DesignerWidgetVM wvm)
                VM?.Execute(wvm.Model);
        }

        /// <summary>顶部工具栏按钮：启动内置 Web HMI 服务，并用系统默认浏览器打开当前自定义页面。</summary>
        private void WebHmiToolbar_Click(object sender, RoutedEventArgs e)
        {
            var vm = VM;
            if (vm == null) return;
            try
            {
                var server = WebHmiServer.Instance;
                if (!server.Start(WebHmiServer.LocalEndPoint(), vm))
                {
                    MessageBox.Show(server.LastError, "Web HMI 启动失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (server.AutoPortFallback)
                    NoCodeMotion.Services.StatusBarService.ReportInfo($"[Web HMI] 原端口不可用，已自动改用 {server.BoundEndPoint}。");
                Process.Start(new ProcessStartInfo(server.Url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show("用浏览器打开失败：" + ex.Message, "Web HMI", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>兼容旧工程里拖出的 WebHMI 控件按钮：仍按其名称打开。</summary>
        private void WebHmiButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is DesignerWidgetVM wvm)
                OpenWebHmi(wvm.Model.Name);
        }

        /// <summary>
        /// 按 IP:端口启动内置 Web 服务，并打开 WPF 外壳的 Web HMI 窗口。
        /// Web 页的点击 / 输入会经 API 回到 VM.Execute / VM.CommitInput，与本机操作完全等效。
        /// </summary>
        private void OpenWebHmi(string? name)
        {
            var vm = VM;
            if (vm == null) return;

            string endpoint = (name ?? "").Trim();
            if (endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                try { var u = new Uri(endpoint); endpoint = $"{u.Host}:{u.Port}"; }
                catch { }
            }
            var server = WebHmiServer.Instance;
            if (!server.Start(endpoint, vm))
            {
                MessageBox.Show(server.LastError, "Web HMI 启动失败",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (server.AutoPortFallback)
                NoCodeMotion.Services.StatusBarService.ReportInfo($"[WebHMI] 原端口不可用，已自动改用 {server.BoundEndPoint}。");
            var win = new WebHmiWindow(server.BoundEndPoint, server.Url) { Owner = Window.GetWindow(this) };
            win.Show();
        }

        private void InputBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            CommitInput(sender);
            e.Handled = true;
        }

        private void InputBox_LostFocus(object sender, RoutedEventArgs e) => CommitInput(sender);

        private void CommitInput(object sender)
        {
            if (sender is TextBox tb && tb.DataContext is DesignerWidgetVM wvm)
                VM?.CommitInput(wvm.Model, tb.Text);
        }

        // ===== 运行时：滑块 / 下拉框（选值写进变量） =====

        /// <summary>滑块拖动结束：把滑块值写进绑定的变量。</summary>
        private void Slider_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            if (sender is System.Windows.Controls.Slider s && s.DataContext is DesignerWidgetVM wvm)
                VM?.CommitInput(wvm.Model, s.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>下拉框选中项变化：把选中值（数字）写进绑定的变量（仅运行模式）。</summary>
        private void Combo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var vm = VM;
            if (vm == null || !vm.IsRunMode) return;
            if (sender is System.Windows.Controls.ComboBox cb && cb.DataContext is DesignerWidgetVM wvm && cb.SelectedItem is string item)
                vm.CommitInput(wvm.Model, item);
        }
    }

    /// <summary>字符串相等 → Visible（否则 Collapsed）。用于按控件类型切换模板内容。</summary>
    public class StringEqualsToVisibilityConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => string.Equals(value as string, parameter as string, StringComparison.Ordinal)
                ? Visibility.Visible
                : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>true（设计模式）→ 参数指定的像素列宽；false（运行模式）→ 0。用于收起工具箱 / 属性列。</summary>
    public class BoolToColWidthConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            var design = value is bool b && b;
            if (!design) return new GridLength(0);
            var w = 170d;
            if (parameter != null && double.TryParse(parameter.ToString(), out var p) && p > 0) w = p;
            return new GridLength(w);
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>null → Collapsed（否则 Visible）；ConverterParameter="inv" 反转：null → Visible（否则 Collapsed）。</summary>
    public class NullToVisConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            var isNull = value == null;
            var inv = string.Equals(parameter as string, "inv", StringComparison.OrdinalIgnoreCase);
            return (isNull ^ inv) ? Visibility.Collapsed : Visibility.Visible;
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>两段字符串相等 → true（用于分页页头高亮当前页：页名 == 控件 SelectedPage）。</summary>
    public class StrEqBoolConverter : System.Windows.Data.IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => values.Length >= 2
                && string.Equals(values[0] as string, values[1] as string, StringComparison.Ordinal);

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Param「最小值|最大值」（如 0|100）→ 数值。ConverterParameter="max" 取最大值（默认 100），否则取最小值（默认 0）。
    /// 滑块的 Minimum / Maximum 与进度条的量程共用。
    /// </summary>
    public class RangeValueConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            var parts = (value as string ?? "").Split('|', StringSplitOptions.TrimEntries);
            bool wantMax = string.Equals(parameter as string, "max", StringComparison.OrdinalIgnoreCase);
            string s = wantMax ? (parts.Length > 1 ? parts[1] : "") : (parts.Length > 0 ? parts[0] : "");
            double fallback = wantMax ? 100 : 0;
            return double.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v)
                ? v : fallback;
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>Param「a|b|c」（下拉框选项）→ string[]；空 Param → 空数组。</summary>
    public class ParamListConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => (value as string ?? "")
                .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }
}
// ◇作者保留所有权利　请勿删除※​⁣​
// ◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓​⁣​
