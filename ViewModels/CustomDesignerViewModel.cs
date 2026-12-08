// ◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓​⁣​
// ◆温​启‎志‌◆‌编‌写‍◇‍微‍信⁠﹕⁠1‌8​7⁠◆‌1‌9‌3‌6‌◇⁣1‌3‌9⁠9⁠　‌※‍保‍留‍所⁣有⁣权⁠利⁠请⁣勿‍删‌除‍◇​⁣​
// ◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓​⁣​
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Input;
using Microsoft.Win32;
using NoCodeMotion.Models;
using NoCodeMotion.Services;
using NoCodeMotion.Services.WebHmi;

namespace NoCodeMotion.ViewModels
{
    /// <summary>设计器中一个控件的包装：Model 是落盘数据；LiveText 只是显示框的运行时文本（不落盘）。</summary>
    public class DesignerWidgetVM : ViewModelBase
    {
        public DesignerWidget Model { get; }

        private bool _isSelected;
        /// <summary>是否被选中（画布上的高亮框、右侧属性面板跟着它）。</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetField(ref _isSelected, value);
        }

        private string _liveText = string.Empty;
        /// <summary>显示框的实时文本（250ms 定时刷新；不落盘）。</summary>
        public string LiveText
        {
            get => _liveText;
            set => SetField(ref _liveText, value);
        }

        private double _liveProgress;
        /// <summary>进度条的实时值（已按 Param 的 min|max 归一夹取；不落盘）。</summary>
        public double LiveProgress
        {
            get => _liveProgress;
            set => SetField(ref _liveProgress, value);
        }

        private double _liveGaugeAngle = -120;
        /// <summary>仪表盘指针角度（-120°~+120°，按 Param 量程归一；不落盘）。</summary>
        public double LiveGaugeAngle
        {
            get => _liveGaugeAngle;
            private set => SetField(ref _liveGaugeAngle, value);
        }

        private System.Windows.Media.PointCollection _trendPoints = new();
        /// <summary>趋势图曲线点（按 Param 量程归一到控件大小；不落盘）。</summary>
        public System.Windows.Media.PointCollection TrendPoints
        {
            get => _trendPoints;
            private set => SetField(ref _trendPoints, value);
        }

        private System.Windows.Media.ImageSource? _imageSource;
        /// <summary>图片框显示的图片（Param = 图片文件完整路径；不落盘）。</summary>
        public System.Windows.Media.ImageSource? ImageSource
        {
            get => _imageSource;
            private set => SetField(ref _imageSource, value);
        }

        private string _selectedPage = string.Empty;
        /// <summary>分页控件当前显示的页名（视图状态，不落盘；默认第一页）。</summary>
        public string SelectedPage
        {
            get => _selectedPage;
            set
            {
                if (!SetField(ref _selectedPage, value)) return;
                Owner?.UpdateTabVisibility();
            }
        }

        private bool _isTabActive = true;
        /// <summary>该控件当前是否可见：主画布控件恒 true；挂在分页下的控件只在对应页被选中时 true。</summary>
        public bool IsTabActive
        {
            get => _isTabActive;
            set => SetField(ref _isTabActive, value);
        }

        /// <summary>分页控件的页名列表（来自 Param，用「|」分隔；空则默认 页1|页2）。</summary>
        public List<string> TabPageList
        {
            get
            {
                var pages = (Model.Param ?? "")
                    .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(p => p.Length > 0).Distinct().ToList();
                if (pages.Count == 0) pages.AddRange(new[] { "页1", "页2" });
                return pages;
            }
        }

        private ICommand? _selectPageCommand;
        /// <summary>点分页页头切页（页头按钮 CommandParameter = 页名）。</summary>
        public ICommand SelectPageCommand => _selectPageCommand ??=
            new RelayCommand(o => { if (o is string p && TabPageList.Contains(p)) SelectedPage = p; });

        // ===== 分页的页面管理（属性面板：添加 / 删除 / 重命名页标签） =====

        private ICommand? _addPageCommand;
        /// <summary>添加一页（页名自动取 页N，不与现有页重名）。</summary>
        public ICommand AddPageCommand => _addPageCommand ??= new RelayCommand(_ =>
        {
            if (Model.WidgetType != "分页") return;
            var pages = TabPageList;
            int n = pages.Count + 1;
            while (pages.Contains($"页{n}")) n++;
            pages.Add($"页{n}");
            Model.Param = string.Join("|", pages);
            SelectedPage = TabPageList[^1];
        });

        private ICommand? _deletePageCommand;
        /// <summary>删除一页（CommandParameter = PageTabVM）；挂在被删页上的子控件改为每页都显示。</summary>
        public ICommand DeletePageCommand => _deletePageCommand ??= new RelayCommand(o =>
        {
            if (o is PageTabVM p) DeletePage(p.Name);
        });

        /// <summary>重命名一页：改 Param，并同步更新挂在旧页名上的子控件。</summary>
        public void RenamePage(string oldName, string newName)
        {
            var pages = TabPageList;
            int idx = pages.IndexOf(oldName);
            if (idx < 0) return;
            pages[idx] = newName;
            Model.Param = string.Join("|", pages);
            if (SelectedPage == oldName) SelectedPage = newName;
            if (Owner != null)
            {
                foreach (var vm in Owner.Widgets)
                    if (vm.Model.TabName == Model.Name && vm.Model.PageName == oldName)
                        vm.Model.PageName = newName;
                Owner.UpdateTabVisibility();
            }
        }

        /// <summary>删除一页：改 Param（至少保留一页），并清掉挂在该页上的子控件的页面归属。</summary>
        public void DeletePage(string name)
        {
            var pages = TabPageList;
            if (!pages.Remove(name)) return;
            if (pages.Count == 0) pages.Add("页1");
            Model.Param = string.Join("|", pages);
            if (SelectedPage == name || !TabPageList.Contains(SelectedPage))
                SelectedPage = TabPageList[0];
            if (Owner != null)
            {
                foreach (var vm in Owner.Widgets)
                    if (vm.Model.TabName == Model.Name && vm.Model.PageName == name)
                        vm.Model.PageName = "";
                Owner.UpdateTabVisibility();
            }
        }

        /// <summary>所属页面 VM（用于切页联动显隐）；ReloadFromStore / AddWidget 时回填。</summary>
        public CustomDesignerViewModel? Owner { get; set; }

        public DesignerWidgetVM(DesignerWidget model)
        {
            Model = model;
            if (model.WidgetType == "时钟") LiveText = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            if (model.WidgetType == "图片框") ReloadImage();
            // 分页控件默认停在第一页；Param（页名表）改动 → 刷新页列表并收敛当前页
            if (model.WidgetType == "分页")
            {
                _selectedPage = TabPageList[0];
                RebuildTabPages();
                _lastX = model.X; _lastY = model.Y; _lastW = model.Width; _lastH = model.Height;
            }
            model.PropertyChanged += (_, e) =>
            {
                // 分页容器几何变化 → 里面的子控件跟着动 / 跟着缩放（类似 VS2022 设计器容器联动）
                if (model.WidgetType == "分页" && Owner != null)
                {
                    switch (e.PropertyName)
                    {
                        case nameof(DesignerWidget.X):
                            MoveTabChildren(Model.X - _lastX, 0); _lastX = Model.X; break;
                        case nameof(DesignerWidget.Y):
                            MoveTabChildren(0, Model.Y - _lastY); _lastY = Model.Y; break;
                        case nameof(DesignerWidget.Width):
                            ScaleTabChildren(Model.Width / _lastW, 1); _lastW = Model.Width; break;
                        case nameof(DesignerWidget.Height):
                            ScaleTabChildren(1, Model.Height / _lastH); _lastH = Model.Height; break;
                    }
                }

                if (e.PropertyName == nameof(DesignerWidget.Param))
                {
                    OnPropertyChanged(nameof(TabPageList));
                    RebuildTabPages();
                    var pages = TabPageList;
                    if (!pages.Contains(_selectedPage)) SelectedPage = pages[0];
                    if (Model.WidgetType == "趋势图") RebuildTrendPoints();
                    else if (Model.WidgetType == "图片框") ReloadImage();
                }
                else if (Model.WidgetType == "趋势图"
                         && e.PropertyName is nameof(DesignerWidget.Width) or nameof(DesignerWidget.Height))
                {
                    RebuildTrendPoints();
                }
            };
        }

        // 分页容器的上次几何（用于算位移 / 缩放比例）
        private double _lastX, _lastY, _lastW, _lastH;

        /// <summary>分页被拖动：名下全部子控件（所有页）跟着平移同样的距离。</summary>
        private void MoveTabChildren(double dx, double dy)
        {
            if (Owner == null || (dx == 0 && dy == 0)) return;
            foreach (var vm in Owner.Widgets)
            {
                var m = vm.Model;
                if (m.WidgetType == "分页" || m.TabName != Model.Name) continue;
                if (dx != 0) m.X = System.Math.Max(0, System.Math.Round(m.X + dx));
                if (dy != 0) m.Y = System.Math.Max(0, System.Math.Round(m.Y + dy));
            }
        }

        /// <summary>分页被缩放：名下全部子控件按比例缩放位置和大小（锚点 = 分页左上角）。</summary>
        private void ScaleTabChildren(double sx, double sy)
        {
            if (Owner == null) return;
            if (sx <= 0 || !double.IsFinite(sx)) sx = 1;
            if (sy <= 0 || !double.IsFinite(sy)) sy = 1;
            if (sx == 1 && sy == 1) return;
            foreach (var vm in Owner.Widgets)
            {
                var m = vm.Model;
                if (m.WidgetType == "分页" || m.TabName != Model.Name) continue;
                if (sx != 1)
                {
                    m.X = System.Math.Max(0, System.Math.Round(Model.X + (m.X - Model.X) * sx));
                    m.Width = System.Math.Max(40, System.Math.Round(m.Width * sx));
                }
                if (sy != 1)
                {
                    m.Y = System.Math.Max(0, System.Math.Round(Model.Y + (m.Y - Model.Y) * sy));
                    m.Height = System.Math.Max(24, System.Math.Round(m.Height * sy));
                }
            }
        }

        /// <summary>分页控件的页列表（属性面板「页面管理」用，可改名/删除）。</summary>
        public ObservableCollection<PageTabVM> TabPages { get; } = new();

        private void RebuildTabPages()
        {
            TabPages.Clear();
            foreach (var p in TabPageList)
                TabPages.Add(new PageTabVM(this, p));
        }

        // ===== 趋势图 / 仪表盘 / 图片框的运行时支持（Live 数据，不落盘） =====

        private const int TrendCapacity = 120;   // 趋势图最多保留 120 个采样点（约 30 秒 @250ms 刷新）
        private readonly List<double> _trend = new();

        /// <summary>趋势图追加一个采样点（文本不是数字则忽略），并重算曲线。</summary>
        public void PushTrendPoint(string text)
        {
            if (!double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) return;
            _trend.Add(v);
            if (_trend.Count > TrendCapacity)
                _trend.RemoveRange(0, _trend.Count - TrendCapacity);
            RebuildTrendPoints();
        }

        /// <summary>按 Param「最小值|最大值」把历史采样映射成控件内的曲线点。</summary>
        private void RebuildTrendPoints()
        {
            var parts = (Model.Param ?? "").Split('|', StringSplitOptions.TrimEntries);
            double min = parts.Length > 0 && double.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out var a) ? a : 0;
            double max = parts.Length > 1 && double.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out var b) ? b : 100;
            if (max <= min) max = min + 100;
            double w = Math.Max(8, Model.Width), h = Math.Max(8, Model.Height), pad = 4;
            var pts = new System.Windows.Media.PointCollection();
            int n = _trend.Count;
            for (int i = 0; i < n; i++)
            {
                double norm = Math.Clamp((_trend[i] - min) / (max - min), 0, 1);
                double x = n == 1 ? w / 2 : pad + (w - 2 * pad) * i / (TrendCapacity - 1);
                pts.Add(new System.Windows.Point(x, pad + (1 - norm) * (h - 2 * pad)));
            }
            TrendPoints = pts;
        }

        /// <summary>仪表盘：按 Param 量程把实时值归一成指针角度（-120°~+120°）。</summary>
        public void UpdateGauge(string text)
        {
            var parts = (Model.Param ?? "").Split('|', StringSplitOptions.TrimEntries);
            double min = parts.Length > 0 && double.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out var a) ? a : 0;
            double max = parts.Length > 1 && double.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out var b) ? b : 100;
            if (max <= min) max = min + 100;
            if (!double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) return;
            LiveGaugeAngle = -120 + 240 * Math.Clamp((v - min) / (max - min), 0, 1);
        }

        /// <summary>重新加载图片框的图片（Param = 图片文件完整路径；失败则显示占位提示）。</summary>
        public void ReloadImage()
        {
            System.Windows.Media.ImageSource? img = null;
            var path = Model.Param?.Trim();
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(path, UriKind.Absolute);
                    bmp.EndInit();
                    img = bmp;
                }
                catch { /* 路径无效 / 不是图片文件 → 保持空，显示占位提示 */ }
            }
            ImageSource = img;
        }
    }

    /// <summary>分页控件属性面板里的一行页名（TextBox 改名 → 同步 Param 与子控件归属）。</summary>
    public class PageTabVM : ViewModelBase
    {
        private readonly DesignerWidgetVM _w;
        private string _name;

        public PageTabVM(DesignerWidgetVM w, string name) { _w = w; _name = name; }

        public string Name
        {
            get => _name;
            set
            {
                var n = (value ?? "").Trim();
                var old = _name;
                if (n.Length == 0 || n == old) { OnPropertyChanged(nameof(Name)); return; }
                if (_w.TabPageList.Contains(n)) { OnPropertyChanged(nameof(Name)); return; }  // 与其它页重名 → 忽略
                _name = n;
                _w.RenamePage(old, n);
                OnPropertyChanged(nameof(Name));
            }
        }
    }

    /// <summary>
    /// 自定义页面（可视化设计器）ViewModel：左侧工具箱拖控件 → 中间画布摆位置/大小 →
    /// 右侧属性面板配动作（写 IO / 气缸 / 轴移动 / 变量…）。控件随工程存进 xlsx 的「自定义」表。
    /// <para>运行时动作全部经 <see cref="HardwareBridge.Current"/> 真实下发，显示框由页面定时器读回真实值。</para>
    /// </summary>
    public class CustomDesignerViewModel : ViewModelBase, IWebHmiHost
    {
        /// <summary>画布上的控件（与 <see cref="ProjectStore.Data"/>.DesignerWidgets 同步维护）。</summary>
        public ObservableCollection<DesignerWidgetVM> Widgets { get; } = new();

        /// <summary>左侧工具箱可拖出的控件类型。</summary>
        public ObservableCollection<string> ToolboxTypes { get; } = new()
            { "按钮", "输入框", "显示框", "标签", "分页", "面板", "指示灯", "开关", "复选框",
              "滑块", "进度条", "仪表盘", "趋势图", "数字显示", "时钟", "图片框", "下拉框" };

        /// <summary>按钮可用的动作。</summary>
        public static readonly string[] ButtonActions =
            { "无", "写输出IO", "气缸", "轴移动(绝对)", "轴移动(相对)", "轴回原", "轴停止", "写变量" };

        /// <summary>输入框可用的动作。</summary>
        public static readonly string[] InputActions = { "无", "写变量" };

        /// <summary>显示框可显示的内容。</summary>
        public static readonly string[] DisplayActions =
            { "显示IO", "显示气缸", "显示变量", "显示轴位置", "显示轴参数", "无" };

        /// <summary>指示灯可显示的内容（按状态亮/灭）。</summary>
        public static readonly string[] LampActions = { "无", "显示IO", "显示气缸", "显示变量" };

        /// <summary>开关 / 复选框可执行的动作（点击按「切换」语义执行）。</summary>
        public static readonly string[] SwitchActions = { "无", "写输出IO", "气缸", "写变量" };

        /// <summary>滑块 / 下拉框的动作（把选值写进变量）。</summary>
        public static readonly string[] ValueInputActions = { "写变量" };

        /// <summary>进度条 / 仪表盘 / 趋势图 / 数字显示可显示的内容。</summary>
        public static readonly string[] ProgressActions = { "无", "显示变量", "显示轴位置" };

        /// <summary>「显示轴参数」的参数取值。</summary>
        public static readonly string[] AxisParamNames =
            { "速度", "加速时间", "减速时间", "点动距离", "手动速度" };

        private DesignerWidgetVM? _selected;
        /// <summary>当前选中的控件（画布高亮 + 右侧属性面板）。</summary>
        public DesignerWidgetVM? SelectedWidget
        {
            get => _selected;
            set
            {
                var old = _selected;
                if (!SetField(ref _selected, value)) return;
                if (old?.Model != null) old.Model.PropertyChanged -= OnSelectedModelChanged;
                if (value?.Model != null) value.Model.PropertyChanged += OnSelectedModelChanged;
                foreach (var w in Widgets)
                    w.IsSelected = ReferenceEquals(w, value);
                OnPropertyChanged(nameof(ActionOptions));
                OnPropertyChanged(nameof(TargetOptions));
                OnPropertyChanged(nameof(ParamOptions));
                OnPropertyChanged(nameof(ShowTabPageProps));
                OnPropertyChanged(nameof(ShowPageEditor));
                OnPropertyChanged(nameof(ShowParamInput));
                OnPropertyChanged(nameof(TabOptions));
                OnPropertyChanged(nameof(TabPageOptions));
            }
        }

        /// <summary>选中控件的属性变化 → 联动刷新参数候选 / 目标候选 / 分页显隐，不合候选的旧参数收敛成默认值。</summary>
        private void OnSelectedModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            var m = SelectedWidget?.Model;
            if (e.PropertyName == nameof(DesignerWidget.Action))
            {
                var opts = ParamOptions;
                if (m != null && opts != null && !opts.Contains(m.Param))
                    m.Param = opts[0];
                OnPropertyChanged(nameof(ParamOptions));
                OnPropertyChanged(nameof(TargetOptions));
            }
            else if (e.PropertyName is nameof(DesignerWidget.TabName) or nameof(DesignerWidget.Name)
                     or nameof(DesignerWidget.Param))
            {
                OnPropertyChanged(nameof(TabPageOptions));
                UpdateTabVisibility();
            }
        }

        /// <summary>重算所有控件的分页显隐：挂在分页下的控件只在其对应页被选中时可见（分页控件本身与主画布控件恒可见）。</summary>
        public void UpdateTabVisibility()
        {
            foreach (var vm in Widgets)
            {
                var m = vm.Model;
                if (m.WidgetType == "分页") { vm.IsTabActive = true; continue; }
                if (string.IsNullOrEmpty(m.TabName)) { vm.IsTabActive = true; continue; }
                var tab = Widgets.FirstOrDefault(w => w.Model.WidgetType == "分页" && w.Model.Name == m.TabName);
                // 分页控件不存在（已删/改名）→ 回落为可见，避免控件凭空消失
                vm.IsTabActive = tab == null || string.IsNullOrEmpty(m.PageName) || tab.SelectedPage == m.PageName;
            }
        }

        private bool _isDesign = true;
        /// <summary>true = 设计模式（拖拽摆布局，控件本身不可点）；false = 运行模式（按钮可点、输入框可输）。</summary>
        public bool IsDesign
        {
            get => _isDesign;
            set { if (SetField(ref _isDesign, value)) OnPropertyChanged(nameof(IsRunMode)); }
        }

        /// <summary>运行模式（给 XAML 绑 IsHitTestVisible 用）。</summary>
        public bool IsRunMode => !_isDesign;

        /// <summary>属性面板「动作」下拉的候选项（按选中控件的类型切换）。</summary>
        public IReadOnlyList<string> ActionOptions
        {
            get
            {
                var t = SelectedWidget?.Model.WidgetType;
                if (t == "输入框") return InputActions;
                if (t == "显示框") return DisplayActions;
                if (t == "指示灯") return LampActions;
                if (t == "开关" || t == "复选框") return SwitchActions;
                if (t == "滑块" || t == "下拉框") return ValueInputActions;
                if (t == "进度条" || t == "仪表盘" || t == "趋势图" || t == "数字显示") return ProgressActions;
                if (t == "标签" || t == "分页" || t == "时钟" || t == "图片框" || t == "面板" || t == "WebHMI")
                    return new[] { "无" };   // 标签纯显示、分页/面板是容器底板、时钟/图片框/WebHMI 均无动作
                return ButtonActions;
            }
        }

        /// <summary>属性面板「目标」下拉的候选名（按动作切换：IO 名 / 气缸名 / 变量名 / 轴名）。</summary>
        public IReadOnlyList<string> TargetOptions
        {
            get
            {
                var data = ProjectStore.Data;
                var m = SelectedWidget?.Model;
                if (data == null || m == null) return Array.Empty<string>();
                switch (m.Action)
                {
                    case "写输出IO":
                        return data.Outputs.Select(i => i.Name).Where(n => !string.IsNullOrEmpty(n)).ToList();
                    case "显示IO":
                        return data.Outputs.Concat(data.Inputs).Select(i => i.Name).Where(n => !string.IsNullOrEmpty(n)).ToList();
                    case "气缸":
                    case "显示气缸":
                        return data.Cylinders.Select(i => i.Name).Where(n => !string.IsNullOrEmpty(n)).ToList();
                    case "写变量":
                    case "显示变量":
                        return data.Variables.SelectMany(r => r.Names()).Distinct().ToList();
                    case "轴移动(绝对)":
                    case "轴移动(相对)":
                    case "轴回原":
                    case "轴停止":
                    case "显示轴位置":
                    case "显示轴参数":
                        return data.Axes.Select(i => i.Name).Where(n => !string.IsNullOrEmpty(n)).ToList();
                    default:
                        return Array.Empty<string>();
                }
            }
        }

        /// <summary>
        /// 属性面板「参数」的固定候选（按动作）；<c>null</c> = 该动作参数自由输入（显示输入框）。
        /// 写输出IO → 开/关/切换；气缸 → 伸出/缩回/切换；显示轴参数 → 速度/加速时间/…；分页 → 页名用「|」分隔。
        /// </summary>
        public IReadOnlyList<string>? ParamOptions
        {
            get
            {
                return SelectedWidget?.Model.WidgetType == "分页"
                    ? null
                    : SelectedWidget?.Model.Action switch
                    {
                        "写输出IO" => new[] { "开", "关", "切换" },
                        "气缸" => new[] { "伸出", "缩回", "切换" },
                        "显示轴参数" => AxisParamNames,
                        _ => null,
                    };
            }
        }

        /// <summary>非分页控件才有「所属分页/页面」属性（分页本身直接放主画布）。</summary>
        public bool ShowTabPageProps => SelectedWidget?.Model.WidgetType != "分页";

        /// <summary>选中分页控件 → 显示「页面管理」（添加/删除/重命名页标签）。</summary>
        public bool ShowPageEditor => SelectedWidget?.Model.WidgetType == "分页";

        /// <summary>分页（页名表由页面管理维护）与 WebHMI（只需名称栏 IP:端口）不显示「参数」行。</summary>
        public bool ShowParamInput => SelectedWidget?.Model.WidgetType is not ("分页" or "WebHMI");

        /// <summary>「所属分页」候选：空串（主画布）+ 画布上全部分页控件名。</summary>
        public IReadOnlyList<string> TabOptions
        {
            get
            {
                var names = Widgets.Where(w => w.Model.WidgetType == "分页")
                    .Select(w => w.Model.Name).Where(n => !string.IsNullOrEmpty(n)).ToList();
                names.Insert(0, "");
                return names;
            }
        }

        /// <summary>「所属页面」候选：所属分页控件的页名列表。</summary>
        public IReadOnlyList<string> TabPageOptions
        {
            get
            {
                var m = SelectedWidget?.Model;
                if (m == null || string.IsNullOrEmpty(m.TabName)) return Array.Empty<string>();
                var tab = Widgets.FirstOrDefault(w => w.Model.WidgetType == "分页" && w.Model.Name == m.TabName);
                return tab?.TabPageList.ToArray() ?? Array.Empty<string>();
            }
        }

        public ICommand DeleteSelectedCommand { get; }
        public ICommand ClearAllCommand { get; }
        public ICommand ExportCommand { get; }
        public ICommand ImportCommand { get; }

        public CustomDesignerViewModel()
        {
            // ★ 自定义页面控件增删改都自动保存（400ms 防抖写盘）：
            //   - Widgets 集合的 Add/Remove → ScheduleSave
            //   - 每个 Widget 的 Model 属性变更（位置/大小/文本/动作/参数…）→ ScheduleSave
            Widgets.CollectionChanged += (_, e) =>
            {
                if (e.NewItems != null)
                    foreach (DesignerWidgetVM vm in e.NewItems)
                        if (vm.Model != null) vm.Model.PropertyChanged += OnWidgetModelChanged;
                if (e.OldItems != null)
                    foreach (DesignerWidgetVM vm in e.OldItems)
                        if (vm.Model != null) vm.Model.PropertyChanged -= OnWidgetModelChanged;
                ProjectStore.ScheduleSave();
            };
            ReloadFromStore();
            // 初始加载的控件也需要订阅（CollectionChanged 在订阅前已触发过一次，不会再进上面的回调）
            foreach (var vm in Widgets)
                if (vm.Model != null) vm.Model.PropertyChanged += OnWidgetModelChanged;
            DeleteSelectedCommand = new RelayCommand(_ => DeleteSelected());
            ClearAllCommand = new RelayCommand(_ => ClearAll());
            ExportCommand = new RelayCommand(_ => ExportWidgets());
            ImportCommand = new RelayCommand(_ => ImportWidgets());
        }

        private static void OnWidgetModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            => ProjectStore.ScheduleSave();

        /// <summary>从工程数据重建包装列表（页面构造 / 清空 / 导入后重载时调用）。</summary>
        private void ReloadFromStore()
        {
            Widgets.Clear();
            foreach (var m in ProjectStore.Data.DesignerWidgets)
                if (m != null) Widgets.Add(new DesignerWidgetVM(m) { Owner = this });
            UpdateTabVisibility();
        }

        // ===== 增删 =====

        /// <summary>在指定位置添加一个控件（工具箱拖入画布时调用），返回新控件。</summary>
        public DesignerWidgetVM AddWidget(string type, double x, double y)
        {
            var data = ProjectStore.Data;
            int n = data.DesignerWidgets.Count(w => w != null && w.WidgetType == type) + 1;
            var m = new DesignerWidget
            {
                Name = $"{type}{n}",
                WidgetType = type,
                X = Math.Max(0, x),
                Y = Math.Max(0, y),
                Text = $"{type}{n}",
            };
            switch (type)
            {
                case "输入框":
                    m.Action = "写变量"; m.Width = 150; m.Height = 34; break;
                case "显示框":
                    m.Action = "显示变量"; m.Width = 180; m.Height = 40; break;
                case "标签":
                    m.Action = "无"; m.Text = $"标签{n}"; m.Width = 120; m.Height = 30; break;
                case "指示灯":
                    m.Action = "显示IO"; m.Text = $"灯{n}"; m.Width = 60; m.Height = 60; break;
                case "开关":
                    m.Action = "写输出IO"; m.Param = "切换"; m.Width = 90; m.Height = 44; break;
                case "滑块":
                    m.Action = "写变量"; m.Param = "0|100"; m.Width = 180; m.Height = 36; break;
                case "进度条":
                    m.Action = "显示变量"; m.Param = "0|100"; m.Width = 180; m.Height = 26; break;
                case "下拉框":
                    m.Action = "写变量"; m.Param = "1|2|3"; m.Width = 150; m.Height = 34; break;
                case "复选框":
                    m.Action = "写输出IO"; m.Param = "切换"; m.Width = 110; m.Height = 28; break;
                case "仪表盘":
                    m.Action = "显示变量"; m.Param = "0|100"; m.Width = 140; m.Height = 140; break;
                case "趋势图":
                    m.Action = "显示变量"; m.Param = "0|100"; m.Width = 260; m.Height = 120; break;
                case "数字显示":
                    m.Action = "显示变量"; m.Width = 160; m.Height = 48; break;
                case "时钟":
                    m.Action = "无"; m.Width = 190; m.Height = 36; break;
                case "图片框":
                    m.Action = "无"; m.Width = 160; m.Height = 120; break;
                case "面板":
                    m.Action = "无"; m.Text = $"面板{n}"; m.Width = 300; m.Height = 200; break;
                case "WebHMI":
                    // 名称栏就是 Web HMI 服务的 IP:端口（用户可随时改）；按钮文字只是按钮上的标签
                    m.Action = "无";
                    m.Name = $"127.0.0.1:{8080 + n - 1}";
                    m.Text = $"打开 Web HMI（{m.Name}）";
                    m.Width = 190; m.Height = 48;
                    break;
                case "分页":
                    m.Action = "无"; m.Param = "页1|页2"; m.Width = 420; m.Height = 320; break;
                default:
                    m.Action = "写输出IO"; m.Width = 130; m.Height = 40; break;
            }
            data.DesignerWidgets.Add(m);
            var vm = new DesignerWidgetVM(m) { Owner = this };
            if (type == "分页" || type == "面板")
            {
                // 分页 / 面板是底板：插到最底层（先加入先画在下层），避免盖住已拖入的控件
                var idx = data.DesignerWidgets.IndexOf(m);
                data.DesignerWidgets.Move(idx, 0);
                Widgets.Insert(0, vm);
            }
            else
            {
                Widgets.Add(vm);
            }
            SelectedWidget = vm;
            UpdateTabVisibility();
            return vm;
        }

        /// <summary>删除当前选中控件（画布 Delete 键 / 属性面板「删除」按钮）。</summary>
        public void DeleteSelected()
        {
            var vm = SelectedWidget;
            if (vm == null) return;
            ProjectStore.Data.DesignerWidgets.Remove(vm.Model);
            Widgets.Remove(vm);
            SelectedWidget = null;
        }

        /// <summary>清空画布。</summary>
        public void ClearAll()
        {
            ProjectStore.Data.DesignerWidgets.Clear();
            Widgets.Clear();
            SelectedWidget = null;
        }

        // ===== 导入 / 导出（控件布局存 JSON 文件，便于跨工程复用） =====

        private static readonly JsonSerializerOptions _jsonOpt = new() { WriteIndented = true };

        /// <summary>导出当前画布全部控件为 JSON 文件（SaveFileDialog 选择保存位置）。</summary>
        private void ExportWidgets()
        {
            try
            {
                var items = ProjectStore.Data.DesignerWidgets.Where(w => w != null).ToList();
                if (items.Count == 0) { Warn("画布上没有控件，先拖几个再导出。"); return; }

                var dlg = new SaveFileDialog
                {
                    Title = "导出自定义页面",
                    Filter = "自定义页面 (*.json)|*.json|所有文件 (*.*)|*.*",
                    FileName = "自定义页面.json",
                    OverwritePrompt = true,
                    AddExtension = true
                };
                if (dlg.ShowDialog() != true) return;

                File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(items, _jsonOpt));
                StatusBarService.ReportInfo($"[自定义] 已导出 {items.Count} 个控件到 {Path.GetFileName(dlg.FileName)}。");
            }
            catch (Exception ex)
            {
                StatusBarService.ReportException($"[自定义] 导出失败：{ex.Message}");
            }
        }

        /// <summary>从 JSON 文件导入控件布局（替换当前画布全部控件）。</summary>
        private void ImportWidgets()
        {
            try
            {
                var dlg = new OpenFileDialog
                {
                    Title = "导入自定义页面",
                    Filter = "自定义页面 (*.json)|*.json|所有文件 (*.*)|*.*"
                };
                if (dlg.ShowDialog() != true) return;

                var imported = JsonSerializer.Deserialize<List<DesignerWidget>>(File.ReadAllText(dlg.FileName));
                if (imported == null || imported.Count == 0) { Warn($"[自定义] 文件「{Path.GetFileName(dlg.FileName)}」里没有控件。"); return; }

                var store = ProjectStore.Data.DesignerWidgets;
                store.Clear();
                foreach (var w in imported)
                    if (w != null) store.Add(w);

                ReloadFromStore();
                StatusBarService.ReportInfo($"[自定义] 已从 {Path.GetFileName(dlg.FileName)} 导入 {store.Count} 个控件（原画布内容已被替换）。");
            }
            catch (Exception ex)
            {
                StatusBarService.ReportException($"[自定义] 导入失败：{ex.Message}（请确认选择的是「导出」生成的 JSON 文件）");
            }
        }

        // ===== 运行时：按钮 / 输入框动作（真实下发硬件） =====

        /// <summary>执行按钮动作（按钮 Click 时调用）。</summary>
        public void Execute(DesignerWidget? m)
        {
            if (m == null || m.Action == "无") return;
            var bridge = HardwareBridge.Current;
            try
            {
                switch (m.Action)
                {
                    case "写输出IO":
                    {
                        var io = FindIo(m.Target);
                        if (io == null) { Warn($"输出「{m.Target}」不存在，请检查属性面板的目标名。"); return; }
                        // 开关 / 复选框：始终按当前状态取反（Param 不参与）
                        int value = m.WidgetType is "开关" or "复选框"
                            ? ((int)bridge.ReadOutput(io) != 0 ? 0 : 1)
                            : m.Param switch
                            {
                                "关" => 0,
                                "切换" => ((int)bridge.ReadOutput(io) != 0) ? 0 : 1,
                                _ => 1,
                            };
                        bridge.WriteOutput(io, value);
                        SimRuntime.SetOutput(io.Name, value);
                        StatusBarService.ReportInfo($"[自定义] 输出「{io.Name}」→ {(value != 0 ? "开" : "关")}");
                        break;
                    }
                    case "气缸":
                    {
                        var cyl = ProjectStore.Data.Cylinders.FirstOrDefault(c => c.Name == m.Target);
                        if (cyl == null) { Warn($"气缸「{m.Target}」不存在，请检查属性面板的目标名。"); return; }
                        int state = m.WidgetType is "开关" or "复选框" ? (SimRuntime.GetCylinder(cyl.Name) != 0 ? 0 : 1)
                                  : m.Param == "缩回" ? 0
                                  : m.Param == "切换" ? (SimRuntime.GetCylinder(cyl.Name) != 0 ? 0 : 1)
                                  : 1;
                        bridge.CylinderMove(cyl, state);
                        SimRuntime.SetCylinder(cyl.Name, state);
                        cyl.CurrentState = state != 0 ? "伸出" : "缩回";
                        StatusBarService.ReportInfo($"[自定义] 气缸「{cyl.Name}」→ {(state != 0 ? "伸出" : "缩回")}");
                        break;
                    }
                    case "轴移动(绝对)":
                    {
                        var axis = FindAxis(m.Target);
                        if (axis == null) { Warn($"轴「{m.Target}」不存在。"); return; }
                        if (!TryNum(m.Param, out double pos)) { Warn($"轴「{axis.Name}」目标位置「{m.Param}」不是数字。"); return; }
                        bridge.MoveAxisAbs(axis, pos);
                        StatusBarService.ReportInfo($"[自定义] 轴「{axis.Name}」绝对移动 → {pos:0.###}");
                        break;
                    }
                    case "轴移动(相对)":
                    {
                        var axis = FindAxis(m.Target);
                        if (axis == null) { Warn($"轴「{m.Target}」不存在。"); return; }
                        if (!TryNum(m.Param, out double dist)) { Warn($"轴「{axis.Name}」移动距离「{m.Param}」不是数字。"); return; }
                        bridge.MoveAxisRel(axis, dist);
                        StatusBarService.ReportInfo($"[自定义] 轴「{axis.Name}」相对移动 {dist:0.###}");
                        break;
                    }
                    case "轴回原":
                    {
                        var axis = FindAxis(m.Target);
                        if (axis == null) { Warn($"轴「{m.Target}」不存在。"); return; }
                        bridge.HomeAxis(axis);
                        StatusBarService.ReportInfo($"[自定义] 轴「{axis.Name}」回原已下发");
                        break;
                    }
                    case "轴停止":
                    {
                        var axis = FindAxis(m.Target);
                        if (axis == null) { Warn($"轴「{m.Target}」不存在。"); return; }
                        bridge.StopAxis(axis);
                        StatusBarService.ReportInfo($"[自定义] 轴「{axis.Name}」已停止");
                        break;
                    }
                    case "写变量":
                    {
                        if (string.IsNullOrWhiteSpace(m.Target)) { Warn("请先在属性面板选择要写的变量。"); return; }
                        double v;
                        if (m.WidgetType is "开关" or "复选框")
                        {
                            // 开关 / 复选框写变量：Param 形如「开值|关值」，当前等于开值 → 写关值，否则写开值
                            var parts = (m.Param ?? "").Split('|', StringSplitOptions.TrimEntries);
                            if (!TryNum(parts.Length > 0 ? parts[0] : "1", out double on))
                                { Warn($"开关「{m.Name}」的开值「{(parts.Length > 0 ? parts[0] : "")}」不是数字。"); return; }
                            double off = parts.Length > 1 && TryNum(parts[1], out double o2) ? o2 : 0;
                            v = Math.Abs(SimRuntime.GetVariableResolved(m.Target) - on) < 1e-9 ? off : on;
                        }
                        else if (!TryNum(m.Param, out v)) { Warn($"变量「{m.Target}」的写入值「{m.Param}」不是数字。"); return; }
                        SimRuntime.SetVariable(m.Target, v);
                        StatusBarService.ReportInfo($"[自定义] 变量「{m.Target}」= {v:0.###}");
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                StatusBarService.ReportException($"[自定义] 「{m.Name}」动作失败：{ex.Message}");
            }
        }

        /// <summary>输入框提交（回车 / 失焦）：把输入值写进绑定的变量。</summary>
        public void CommitInput(DesignerWidget? m, string text)
        {
            if (m == null || m.Action != "写变量") return;
            if (string.IsNullOrWhiteSpace(m.Target)) { Warn("请先在属性面板选择要写的变量。"); return; }
            if (!TryNum(text, out double v)) { Warn($"变量「{m.Target}」的输入值「{text}」不是数字。"); return; }
            try
            {
                SimRuntime.SetVariable(m.Target, v);
                StatusBarService.ReportInfo($"[自定义] 变量「{m.Target}」= {v:0.###}");
            }
            catch (Exception ex)
            {
                StatusBarService.ReportException($"[自定义] 写变量失败：{ex.Message}");
            }
        }

        // ===== Web HMI：给 Web 端提供快照与操作入口（IWebHmiHost） =====

        /// <summary>当前画布的布局 + 实时值快照（Web 服务在 UI 线程上调用）。</summary>
        public IReadOnlyList<WebHmiWidget> Snapshot()
        {
            RefreshLive();
            var list = new List<WebHmiWidget>(Widgets.Count);
            foreach (var vm in Widgets)
            {
                var m = vm.Model;
                list.Add(new WebHmiWidget
                {
                    Name = m.Name ?? "",
                    WidgetType = m.WidgetType ?? "",
                    X = m.X, Y = m.Y, Width = m.Width, Height = m.Height,
                    Text = m.Text ?? "", Action = m.Action ?? "", Target = m.Target ?? "", Param = m.Param ?? "",
                    TabName = m.TabName ?? "", PageName = m.PageName ?? "",
                    LiveText = vm.LiveText ?? "", LiveProgress = vm.LiveProgress, LiveGaugeAngle = vm.LiveGaugeAngle,
                    Trend = vm.TrendPoints.SelectMany(p => new[] { p.X, p.Y }).ToArray(),
                    Pages = vm.TabPageList.ToArray(), SelectedPage = vm.SelectedPage,
                });
            }
            return list;
        }

        /// <summary>Web 端点击按钮 / 开关 / 复选框 → 与本机点击等效。</summary>
        public void Execute(string name)
        {
            var vm = Widgets.FirstOrDefault(w => w.Model.Name == name);
            if (vm != null) Execute(vm.Model);
        }

        /// <summary>Web 端输入框 / 滑块 / 下拉框提交 → 与本机提交等效。</summary>
        public void CommitInput(string name, string value)
        {
            var vm = Widgets.FirstOrDefault(w => w.Model.Name == name);
            if (vm != null) CommitInput(vm.Model, value);
        }

        /// <summary>Web 端点分页页头 → 与本机切页等效（联动子控件显隐）。</summary>
        public void SelectPage(string tabName, string page)
        {
            var tab = Widgets.FirstOrDefault(w => w.Model.WidgetType == "分页" && w.Model.Name == tabName);
            if (tab != null && tab.TabPageList.Contains(page)) tab.SelectedPage = page;
        }

        /// <summary>Web 操作员 / 工程师页：读取工程实时数据（轴 / IO / 气缸 / 变量 / 点位）。</summary>
        public WebMachineSnapshot MachineSnapshot()
        {
            var s = new WebMachineSnapshot();
            var data = ProjectStore.Data;
            if (data == null) { s.Status = "工程数据未加载"; return s; }
            var bridge = HardwareBridge.Current;

            foreach (var a in data.Axes)
            {
                double pos;
                try { pos = bridge.ReadAxisPosition(a); } catch { pos = AxisRuntimeState.Get(a.Name); }
                s.Axes.Add(new WebRow
                {
                    Name = a.Name,
                    Value = pos.ToString("0.###", CultureInfo.InvariantCulture),
                    Detail = $"{a.AxisType} · 速度 {a.Speed:0.#} {a.Unit}",
                });
            }
            foreach (var io in data.Inputs)
            {
                double v = 0;
                try { v = bridge.ReadInput(io); } catch { v = io.Value; }
                s.Inputs.Add(new WebRow { Name = io.Name, Value = v != 0 ? "ON" : "OFF", Detail = io.Function });
            }
            foreach (var io in data.Outputs)
            {
                double v = 0;
                try { v = bridge.ReadOutput(io); } catch { v = SimRuntime.GetOutput(io.Name); }
                s.Outputs.Add(new WebRow { Name = io.Name, Value = v != 0 ? "ON" : "OFF", Detail = io.Function });
            }
            foreach (var c in data.Cylinders)
            {
                var ext = FindIo(c.SensorExtend);
                string state;
                if (ext != null)
                {
                    try
                    {
                        int e = (int)bridge.ReadInput(ext);
                        var ret = FindIo(c.SensorRetract);
                        int r = ret != null ? (int)bridge.ReadInput(ret) : 0;
                        state = e == 1 ? "伸出" : r == 1 ? "缩回" : "运动中";
                    }
                    catch { state = SimRuntime.GetCylinder(c.Name) != 0 ? "伸出" : "缩回"; }
                }
                else state = SimRuntime.GetCylinder(c.Name) != 0 ? "伸出" : "缩回";
                s.Cylinders.Add(new WebRow { Name = c.Name, Value = state, Detail = $"输出 {c.OutPoint}" });
            }
            foreach (var row in data.Variables)
            {
                for (int i = 1; i <= 5; i++)
                {
                    string nm = i switch { 1 => row.Name1, 2 => row.Name2, 3 => row.Name3, 4 => row.Name4, _ => row.Name5 };
                    if (string.IsNullOrWhiteSpace(nm)) continue;
                    double v = SimRuntime.GetVariableResolved(nm);
                    s.Variables.Add(new WebRow
                    {
                        Name = nm,
                        Value = v.ToString("0.###", CultureInfo.InvariantCulture),
                        Detail = "变量",
                    });
                }
            }
            foreach (var table in data.PointTables)
                foreach (var p in table.Points)
                {
                    var parts = new List<string>();
                    for (int i = 0; i < p.Positions.Count && i < table.AxisNames.Count; i++)
                    {
                        if (p.Positions[i].Position is double pos && !string.IsNullOrWhiteSpace(table.AxisNames[i]))
                            parts.Add($"{table.AxisNames[i]}:{pos:0.###}");
                    }
                    s.Points.Add(new WebRow { Name = p.Name, Value = string.Join(" ", parts), Detail = table.Name });
                }
            s.Status = $"轴 {s.Axes.Count} · 输入 {s.Inputs.Count} · 输出 {s.Outputs.Count} · 气缸 {s.Cylinders.Count} · 变量 {s.Variables.Count} · 点位 {s.Points.Count}";
            return s;
        }

        /// <summary>Web 端通用操作：写输出 / 气缸伸出缩回 / 轴停止 / 变量写入（与本机等效）。</summary>
        public void MachineCommand(string act, string target, string value)
        {
            try
            {
                var bridge = HardwareBridge.Current;
                int v = value == "1" ? 1 : 0;
                switch (act)
                {
                    case "writeOutput":
                        var io = ProjectStore.Data.Outputs.FirstOrDefault(i => i.Name == target);
                        if (io == null) { Warn($"输出「{target}」不存在"); return; }
                        bridge.WriteOutput(io, v);
                        SimRuntime.SetOutput(io.Name, v);
                        StatusBarService.ReportInfo($"[Web] 输出「{io.Name}」→ {(v != 0 ? "开" : "关")}");
                        break;
                    case "cylinder":
                        var cyl = ProjectStore.Data.Cylinders.FirstOrDefault(c => c.Name == target);
                        if (cyl == null) { Warn($"气缸「{target}」不存在"); return; }
                        var outIo = FindIo(cyl.OutPoint);
                        if (outIo != null) { bridge.WriteOutput(outIo, v); SimRuntime.SetOutput(outIo.Name, v); }
                        SimRuntime.SetCylinder(cyl.Name, v);
                        cyl.CurrentState = v != 0 ? "伸出" : "缩回";
                        StatusBarService.ReportInfo($"[Web] 气缸「{cyl.Name}」→ {cyl.CurrentState}");
                        break;
                    case "stopAxis":
                        var axis = FindAxis(target);
                        if (axis == null) { Warn($"轴「{target}」不存在"); return; }
                        bridge.StopAxis(axis);
                        StatusBarService.ReportInfo($"[Web] 轴「{axis.Name}」停止");
                        break;
                    case "writeVar":
                        if (double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out double dv))
                        {
                            SimRuntime.SetVariable(target, dv);
                            StatusBarService.ReportInfo($"[Web] 变量「{target}」= {dv:0.###}");
                        }
                        break;
                }
            }
            catch (Exception ex) { Warn($"Web 操作失败：{ex.Message}"); }
        }

        /// <summary>Web 运行控制：复用主窗口缓存的操作员页 ViewModel 的命令，与本机点按钮完全等效。</summary>
        public void RunCommand(string cmd)
        {
            try
            {
                var op = MainWindow.Instance?.GetCachedPage<Views.OperatorPage>();
                if (op?.DataContext is not OperatorViewModel vm)
                {
                    StatusBarService.ReportInfo("[Web] 操作员页面尚未加载，无法执行运行控制。请先在本机打开操作员页面。");
                    return;
                }
                ICommand? command = cmd switch
                {
                    "run" => vm.RunCommand,
                    "pause" => vm.PauseCommand,
                    "stop" => vm.StopCommand,
                    "reset" => vm.ResetCommand,
                    "estop" => vm.EStopCommand,
                    _ => null,
                };
                if (command?.CanExecute(null) == true) command.Execute(null);
            }
            catch (Exception ex) { Warn($"Web 运行控制失败：{ex.Message}"); }
        }

        /// <summary>Web 操作员页：读取生产 KPI / 曲线 / 日志 / 报警计数。</summary>
        public WebOpSnapshot OpSnapshot()
        {
            var snap = new WebOpSnapshot();
            var op = MainWindow.Instance?.GetCachedPage<Views.OperatorPage>();
            if (op?.DataContext is not OperatorViewModel vm) { snap.Status = "操作员页面尚未加载"; return snap; }

            snap.TotalCount = vm.TotalCount;
            snap.Yield = vm.Yield;
            snap.CycleTime = vm.CycleTime;
            snap.Elapsed = vm.RunElapsedText;
            snap.Status = vm.StatusText ?? "";
            snap.WarnCount = vm.WarnCount;
            snap.ErrorCount = vm.ErrorCount;
            // UPH = 3600 / 节拍秒（节拍为 0 时按 0 计）
            snap.Uph = vm.CycleTime > 0 ? 3600.0 / vm.CycleTime : 0;

            foreach (var s in vm.Samples.TakeLast(120))
                snap.YieldCurve.Add(new[] { s.Time.Ticks / (double)TimeSpan.TicksPerSecond, s.Yield });
            foreach (var s in vm.Samples.TakeLast(120))
                snap.CycleCurve.Add(new[] { s.Time.Ticks / (double)TimeSpan.TicksPerSecond, s.Cycle });

            foreach (var log in vm.Log.TakeLast(200))
                snap.Logs.Add(new WebLogRow
                {
                    Time = log.Time.ToString("HH:mm:ss"),
                    Level = log.Level.ToString(),
                    Message = log.Message ?? "",
                });
            return snap;
        }

        // ===== 运行时：显示框读回（页面 250ms 定时器调用） =====

        /// <summary>刷新所有实时控件（显示框 / 指示灯 / 开关 / 复选框状态、进度条 / 仪表盘数值、趋势图采样、数字显示、时钟；只动 Live* 属性，不碰布局数据）。</summary>
        public void RefreshLive()
        {
            foreach (var vm in Widgets)
            {
                var t = vm.Model.WidgetType;
                if (t == "时钟") { vm.LiveText = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"); continue; }
                if (t != "显示框" && t != "指示灯" && t != "开关" && t != "复选框" && t != "进度条"
                    && t != "仪表盘" && t != "趋势图" && t != "数字显示") continue;
                var text = ComputeLive(vm.Model);
                vm.LiveText = text;
                if (t == "进度条") vm.LiveProgress = ParseProgress(text, vm.Model.Param);
                else if (t == "仪表盘") vm.UpdateGauge(text);
                else if (t == "趋势图") vm.PushTrendPoint(text);
            }
        }

        /// <summary>按 Param 的「最小值|最大值」把实时文本数值夹进进度条范围（默认 0~100）。</summary>
        private static double ParseProgress(string text, string? param)
        {
            if (!TryNum(text, out var v)) return 0;
            var parts = (param ?? "").Split('|', StringSplitOptions.TrimEntries);
            double min = parts.Length > 0 && TryNum(parts[0], out var a) ? a : 0;
            double max = parts.Length > 1 && TryNum(parts[1], out var b) ? b : 100;
            if (max <= min) max = min + 100;
            return Math.Clamp(v, min, max);
        }

        private string ComputeLive(DesignerWidget m)
        {
            if (string.IsNullOrWhiteSpace(m.Target)) return m.Action == "无" ? (m.Text ?? "") : "未选目标";
            try
            {
                // 开关 / 复选框的执行动作映射到对应的读取动作，让外观跟随真实状态（写输出IO→读输出、气缸→读气缸）
                var action = m.WidgetType is "开关" or "复选框"
                    ? m.Action switch { "写输出IO" => "显示IO", "气缸" => "显示气缸", _ => m.Action }
                    : m.Action;
                switch (action)
                {
                    case "显示IO":
                    {
                        var io = FindIo(m.Target);
                        if (io == null) return "未找到";
                        double v = ProjectStore.Data.Outputs.Contains(io)
                            ? HardwareBridge.Current.ReadOutput(io)
                            : HardwareBridge.Current.ReadInput(io);
                        // 显示框给人看的文字；指示灯 / 开关要 "1"/"0" 供样式触发器切换外观
                        return m.WidgetType == "显示框" ? (v != 0 ? "高" : "低") : (v != 0 ? "1" : "0");
                    }
                    case "显示气缸":
                    {
                        var cyl = ProjectStore.Data.Cylinders.FirstOrDefault(c => c.Name == m.Target);
                        if (cyl == null) return "未找到";
                        // 优先读真实传感器（配置了伸/缩感应），没有就回放仿真状态
                        var ext = FindIo(cyl.SensorExtend);
                        bool? extended;
                        if (ext != null)
                        {
                            if ((int)HardwareBridge.Current.ReadInput(ext) == 1) extended = true;
                            else
                            {
                                var ret = FindIo(cyl.SensorRetract);
                                extended = ret != null && (int)HardwareBridge.Current.ReadInput(ret) == 1 ? false : (bool?)null;
                            }
                        }
                        else extended = SimRuntime.GetCylinder(cyl.Name) != 0;
                        if (extended == null) return "运动中";
                        return m.WidgetType == "显示框" ? (extended == true ? "伸出" : "缩回")
                                                       : (extended == true ? "1" : "0");
                    }
                    case "显示变量":
                        return SimRuntime.GetVariableResolved(m.Target).ToString("0.###", CultureInfo.InvariantCulture);
                    case "写变量" when m.WidgetType is "开关" or "复选框":
                    {
                        // 开关 / 复选框的写变量状态：当前值 == Param 的开值 → "1"，否则 "0"（Param 形如「1|0」= 开值|关值）
                        var parts = (m.Param ?? "").Split('|', StringSplitOptions.TrimEntries);
                        double on = parts.Length > 0 && TryNum(parts[0], out var o) ? o : 1;
                        return Math.Abs(SimRuntime.GetVariableResolved(m.Target) - on) < 1e-9 ? "1" : "0";
                    }
                    case "显示轴位置":
                    {
                        var axis = FindAxis(m.Target);
                        if (axis == null) return "未找到";
                        return HardwareBridge.Current.ReadAxisPosition(axis).ToString("0.###");
                    }
                    case "显示轴参数":
                    {
                        var axis = FindAxis(m.Target);
                        if (axis == null) return "未找到";
                        return m.Param switch
                        {
                            "加速时间" => $"{axis.Accel:0.###} s",
                            "减速时间" => $"{axis.Decel:0.###} s",
                            "点动距离" => $"{axis.JogStep:0.###}",
                            "手动速度" => $"{axis.ManualSpeed:0.###}",
                            _ => $"{axis.Speed:0.###}",   // 默认显示运行速度
                        };
                    }
                    default:
                        return m.Text ?? "";
                }
            }
            catch
            {
                return "读取失败";
            }
        }

        // ===== 查找辅助 =====

        private static IoItem? FindIo(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var data = ProjectStore.Data;
            return data.Outputs.FirstOrDefault(i => i.Name == name)
                ?? data.Inputs.FirstOrDefault(i => i.Name == name);
        }

        private static AxisItem? FindAxis(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            return ProjectStore.Data.Axes.FirstOrDefault(a => a.Name == name);
        }

        private static bool TryNum(string? s, out double v)
            => double.TryParse(s?.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out v);

        private static void Warn(string msg) => StatusBarService.ReportException("[自定义] " + msg);
    }
}
// ◇作者保留所有权利　请勿删除※​⁣​
// ◆◇※▣▤▥▦▧▨▩░▒▓✦✧⚝☢☣➤◈❖◆◇※▣▤▥▦▧▨▩░▒▓​⁣​
