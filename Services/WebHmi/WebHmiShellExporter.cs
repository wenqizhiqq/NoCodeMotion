using System;
using System.IO;
using System.Text;

namespace NoCodeMotion.Services.WebHmi
{
    /// <summary>
    /// 生成一个可独立编译的 WPF 外壳项目（Web HMI 客户端）：打开就读取 hmi-endpoint.txt 里的 IP:端口自动连接。
    /// 外壳只承载 WebBrowser；页面内容、实时值与操作仍由本机 NoCodeMotion 的 WebHmiServer 提供。
    /// </summary>
    public static class WebHmiShellExporter
    {
        public static void Export(string dir, string endPoint)
        {
            Directory.CreateDirectory(dir);
            Write(Path.Combine(dir, "WebHmiShell.csproj"), Csproj);
            Write(Path.Combine(dir, "App.xaml"), AppXaml);
            Write(Path.Combine(dir, "App.xaml.cs"), AppCs);
            Write(Path.Combine(dir, "MainWindow.xaml"), MainXaml);
            Write(Path.Combine(dir, "MainWindow.xaml.cs"), MainCs(endPoint));
            Write(Path.Combine(dir, "hmi-endpoint.txt"), (endPoint ?? "127.0.0.1:8080").Trim() + Environment.NewLine);
            Write(Path.Combine(dir, "README.txt"), Readme(endPoint));
        }

        private static void Write(string path, string content)
            => File.WriteAllText(path, content, new UTF8Encoding(false));

        private const string Csproj = @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>WebHmiShell</AssemblyName>
    <RootNamespace>WebHmiShell</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <None Update=""hmi-endpoint.txt"">
      <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>
    </None>
  </ItemGroup>
</Project>
";

        private const string AppXaml = @"<Application x:Class=""WebHmiShell.App""
             xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
             xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
             StartupUri=""MainWindow.xaml"">
    <Application.Resources/>
</Application>
";

        private const string AppCs = @"using System.Windows;

namespace WebHmiShell
{
    public partial class App : Application { }
}
";

        private const string MainXaml = @"<Window x:Class=""WebHmiShell.MainWindow""
        xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
        xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
        Title=""Web HMI"" Height=""760"" Width=""1220"" WindowStartupLocation=""CenterScreen""
        Background=""#EEF2F7"">
    <Grid Margin=""8"">
        <Grid.RowDefinitions>
            <RowDefinition Height=""Auto""/>
            <RowDefinition Height=""*""/>
        </Grid.RowDefinitions>
        <TextBlock x:Name=""UrlText"" Margin=""0,0,0,8"" FontSize=""13"" Foreground=""#475569""/>
        <Border Grid.Row=""1"" Background=""White"" CornerRadius=""6"" BorderBrush=""#CBD5E1"" BorderThickness=""1"">
            <WebBrowser x:Name=""Browser""/>
        </Border>
    </Grid>
</Window>
";

        private static string MainCs(string endPoint) => @"using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace WebHmiShell
{
    /// <summary>软件名称 / hmi-endpoint.txt 里写 IP:端口；打开窗口自动连接 Web HMI 服务。</summary>
    public partial class MainWindow : Window
    {
        static MainWindow()
        {
            try
            {
                string exe = Path.GetFileName(Process.GetCurrentProcess().MainModule?.FileName ?? ""WebHmiShell.exe"");
                using var key = Registry.CurrentUser.CreateSubKey(
                    @""Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_BROWSER_EMULATION"");
                key?.SetValue(exe, 11000, RegistryValueKind.DWord);
            }
            catch { }
        }

        public MainWindow()
        {
            InitializeComponent();
            string endpoint = " + Quote(endPoint) + @";
            string cfg = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ""hmi-endpoint.txt"");
            if (File.Exists(cfg))
            {
                var text = File.ReadAllText(cfg).Trim();
                if (text.Length > 0) endpoint = text;
            }
            if (!endpoint.StartsWith(""http://"", StringComparison.OrdinalIgnoreCase)
                && !endpoint.StartsWith(""https://"", StringComparison.OrdinalIgnoreCase))
                endpoint = ""http://"" + endpoint;
            endpoint = endpoint.TrimEnd('/') + ""/"";
            UrlText.Text = ""自动连接 "" + endpoint;
            Title = ""Web HMI - "" + endpoint;
            Browser.Navigate(endpoint);
        }
    }
}
";

        private static string Quote(string s) => "\"" + (s ?? "127.0.0.1:8080").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        private static string Readme(string endPoint) =>
            "Web HMI WPF 外壳项目\r\n"
            + "====================\r\n\r\n"
            + "1. 用 Visual Studio 2022 打开 WebHmiShell.csproj，F5 编译即可生成独立 exe。\r\n"
            + $"2. hmi-endpoint.txt 是软件连接地址（当前 {endPoint}），改成 NoCodeMotion 所在电脑的 IP:端口。\r\n"
            + "3. NoCodeMotion 里把「WebHMI」控件的名称设为同样的 IP:端口，运行模式点它启动 Web HMI 服务。\r\n"
            + "4. 自定义页面改布局后，Web 窗口会自动重载；按钮 / 输入框 / 滑块 / 开关等操作与本机点击等效。\r\n"
            + "5. 如需局域网访问，把控件名称写成 0.0.0.0:8080（服务监听所有网卡），外壳端填实际 IP。\r\n";
    }
}
