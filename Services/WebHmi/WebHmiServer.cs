using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows;

namespace NoCodeMotion.Services.WebHmi
{
    /// <summary>Web HMI 上的一个控件快照：布局几何 + 内容 + 实时值（不落盘）。</summary>
    public sealed class WebHmiWidget
    {
        public string Name { get; set; } = "";
        public string WidgetType { get; set; } = "";
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public string Text { get; set; } = "";
        public string Action { get; set; } = "";
        public string Target { get; set; } = "";
        public string Param { get; set; } = "";
        public string TabName { get; set; } = "";
        public string PageName { get; set; } = "";
        public string LiveText { get; set; } = "";
        public double LiveProgress { get; set; }
        public double LiveGaugeAngle { get; set; }
        public double[] Trend { get; set; } = Array.Empty<double>();
        public string[] Pages { get; set; } = Array.Empty<string>();
        public string SelectedPage { get; set; } = "";
    }

    /// <summary>Web HMI 宿主：主程序实现它，让 Web 端点击能等效地操作本机硬件。</summary>
    public interface IWebHmiHost
    {
        IReadOnlyList<WebHmiWidget> Snapshot();
        void Execute(string name);
        void CommitInput(string name, string value);
        void SelectPage(string tabName, string page);

        /// <summary>操作员 / 工程师页面的实时快照（轴 / IO / 气缸 / 变量 / 点位）。</summary>
        WebMachineSnapshot MachineSnapshot();

        /// <summary>Web 端通用操作：act = writeOutput / cylinder / moveAxis / stopAxis / writeVar 等。</summary>
        void MachineCommand(string act, string target, string value);

        /// <summary>Web 端运行控制：cmd = run / stop / estop / reset / pause。</summary>
        void RunCommand(string cmd);

        /// <summary>操作员页生产数据（KPI / 曲线 / 日志 / 报警）。</summary>
        WebOpSnapshot OpSnapshot();
    }

    /// <summary>机器实时数据快照（供 Web 操作员 / 工程师页显示）。</summary>
    public sealed class WebMachineSnapshot
    {
        public List<WebRow> Axes { get; set; } = new();
        public List<WebRow> Inputs { get; set; } = new();
        public List<WebRow> Outputs { get; set; } = new();
        public List<WebRow> Cylinders { get; set; } = new();
        public List<WebRow> Variables { get; set; } = new();
        public List<WebRow> Points { get; set; } = new();
        public string Status { get; set; } = "";
    }

    /// <summary>一行机器数据：名称 + 若干显示列 + 值（用于写操作）。</summary>
    public sealed class WebRow
    {
        public string Name { get; set; } = "";
        public string Value { get; set; } = "";
        public string Detail { get; set; } = "";
    }

    /// <summary>操作员页生产数据快照（KPI / 曲线 / 日志 / 报警次数）。</summary>
    public sealed class WebOpSnapshot
    {
        public int TotalCount { get; set; }
        public double Yield { get; set; }
        public double CycleTime { get; set; }
        public double Uph { get; set; }
        public string Elapsed { get; set; } = "";
        public string Status { get; set; } = "";
        public int WarnCount { get; set; }
        public int ErrorCount { get; set; }
        public List<double[]> YieldCurve { get; set; } = new();
        public List<double[]> CycleCurve { get; set; } = new();
        public List<WebLogRow> Logs { get; set; } = new();
    }

    public sealed class WebLogRow
    {
        public string Time { get; set; } = "";
        public string Level { get; set; } = "";
        public string Message { get; set; } = "";
    }

    /// <summary>
    /// Web HMI 内置服务：用原生 TcpListener 手写极简 HTTP（不用 HttpListener，Windows 非管理员要 urlacl 授权），
    /// 动态生成与自定义页面等价的 HTML，Web 端点击 / 输入经 API 回调宿主的 Execute / CommitInput。
    /// <para>布局版本变化时 Web 端自动 reload，实现「自定义页面改了 → Web 软件自动更新」。</para>
    /// </summary>
    public sealed class WebHmiServer
    {
        public static WebHmiServer Instance { get; } = new();

        /// <summary>
        /// 取本机局域网 IPv4 和一个可用端口（只用于显示；服务已在运行则直接返回实际监听端点）。
        /// 排除回环、169.254 自动私有地址，取第一块可用网卡。
        /// </summary>
        public static string LocalEndPoint(int preferredPort = 8080)
        {
            if (Instance.IsRunning) return Instance.BoundEndPoint;
            string ip = "127.0.0.1";
            try
            {
                var addr = Dns.GetHostAddresses(Dns.GetHostName())
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork
                        && !IPAddress.IsLoopback(a)
                        && !a.ToString().StartsWith("169.254", StringComparison.Ordinal));
                if (addr != null) ip = addr.ToString();
            }
            catch { }
            var parsed = IPAddress.Parse(ip);
            for (int p = preferredPort; p < preferredPort + 20 && p <= 65535; p++)
            {
                try
                {
                    var probe = new TcpListener(parsed, p);
                    probe.Start();
                    probe.Stop();
                    return $"{ip}:{p}";
                }
                catch (SocketException) { }
                catch { }
            }
            return $"{ip}:{preferredPort}";
        }

        private readonly object _gate = new();
        private readonly List<TcpClient> _clients = new();
        private TcpListener? _listener;
        private Thread? _accept;
        private IWebHmiHost? _host;
        private IPAddress _ip = IPAddress.Loopback;
        private int _port = 8080;
        private volatile bool _on;

        public bool IsRunning => _on;
        public string Url { get; private set; } = "http://127.0.0.1:8080/";
        /// <summary>实际监听的 IP:端口（端口冲突自动顺延后可能与用户填的不同）。</summary>
        public string BoundEndPoint { get; private set; } = "127.0.0.1:8080";
        /// <summary>本次是否因端口冲突自动换了端口。</summary>
        public bool AutoPortFallback { get; private set; }
        public string LastError { get; private set; } = "";

        private static readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        /// <summary>启动 / 复用服务。endPoint 形如「127.0.0.1:8080」「http://192.168.1.10:8080」「:8080」。</summary>
        public bool Start(string endPoint, IWebHmiHost host)
        {
            LastError = "";
            if (!TryParseEndPoint(endPoint, out var ip, out var port, out var err))
            {
                LastError = err;
                return false;
            }
            lock (_gate)
            {
                if (_on && _ip.Equals(ip) && _port == port)
                {
                    _host = host;
                    Url = BuildUrl(ip, port);
                    BoundEndPoint = $"{HostText(ip)}:{port}";
                    AutoPortFallback = false;
                    return true;
                }
                StopLocked();
                // 端口被占用 / 被 Windows 保留（Socket 10013）→ 顺延试后面 20 个端口，让「打开就自动连」不被端口问题卡住
                int chosen = port;
                SocketException? lastSocket = null;
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    chosen = port + attempt;
                    if (chosen > 65535) break;
                    try
                    {
                        _listener = new TcpListener(ip, chosen);
                        _listener.Start();
                        lastSocket = null;
                        break;
                    }
                    catch (SocketException ex) { lastSocket = ex; _listener = null; }
                    catch (Exception ex)
                    {
                        LastError = $"监听 {ip}:{chosen} 失败：{ex.Message}";
                        return false;
                    }
                }
                if (lastSocket != null)
                {
                    LastError = $"监听 {ip}:{port} 失败：{lastSocket.Message}\r\n"
                        + "端口被别的程序占用，或被 Windows / WSL / Docker 保留。请把 WebHMI 名称里的端口改成 8081、18080 等；"
                        + "可用 netsh interface ipv4 show excludedportrange protocol=tcp 查看保留端口。";
                    return false;
                }
                _ip = ip; _port = chosen; _host = host; _on = true;
                Url = BuildUrl(ip, chosen);
                BoundEndPoint = $"{HostText(ip)}:{chosen}";
                AutoPortFallback = chosen != port;
                _accept = new Thread(AcceptLoop) { IsBackground = true, Name = "WebHmiServer" };
                _accept.Start();
                return true;
            }
        }

        public void Stop()
        {
            lock (_gate) StopLocked();
        }

        private void StopLocked()
        {
            _on = false;
            lock (_clients)
            {
                foreach (var c in _clients) { try { c.Dispose(); } catch { } }
                _clients.Clear();
            }
            try { _listener?.Stop(); } catch { }
            _listener = null;
            _host = null;
        }

        private static string HostText(IPAddress ip)
            => ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Loopback)
                ? "127.0.0.1" : ip.ToString();

        private static string BuildUrl(IPAddress ip, int port) => $"http://{HostText(ip)}:{port}/";

        private static bool TryParseEndPoint(string? text, out IPAddress ip, out int port, out string err)
        {
            ip = IPAddress.Loopback; port = 8080; err = "";
            var s = (text ?? "").Trim();
            if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s[7..];
            else if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s[8..];
            s = s.TrimEnd('/');
            int idx = s.LastIndexOf(':');
            string host = idx >= 0 ? s[..idx] : s;
            string ps = idx >= 0 ? s[(idx + 1)..] : s;
            if (!int.TryParse(ps, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
            {
                err = $"「{text}」里的端口无效（应为 1~65535），名称栏请填成 IP:端口，如 127.0.0.1:8080。";
                return false;
            }
            if (host.Length == 0 || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) ip = IPAddress.Loopback;
            else if (host == "*" || host == "0.0.0.0") ip = IPAddress.Any;
            else if (!IPAddress.TryParse(host, out var parsed))
            {
                err = $"「{text}」里的 IP 地址无效。";
                return false;
            }
            else ip = parsed ?? IPAddress.Loopback;
            return true;
        }

        private void AcceptLoop()
        {
            while (_on)
            {
                TcpClient cli;
                try { cli = _listener!.AcceptTcpClient(); }
                catch { break; }
                lock (_clients) _clients.Add(cli);
                new Thread(() => Serve(cli)) { IsBackground = true, Name = "WebHmiClient" }.Start();
            }
            _on = false;
        }

        private void Serve(TcpClient cli)
        {
            string contentType = "text/plain; charset=utf-8";
            byte[] payload = Array.Empty<byte>();
            string status = "200 OK";
            try
            {
                var ns = cli.GetStream();
                ns.ReadTimeout = 5000;
                ns.WriteTimeout = 5000;
                string head = ReadHead(ns);
                if (head.Length == 0) return;
                var first = head.Split('\n')[0].Trim().Split(' ');
                string method = first.Length > 0 ? first[0] : "GET";
                string target = first.Length > 1 ? first[1] : "/";
                int q = target.IndexOf('?');
                string path = q >= 0 ? target[..q] : target;
                string query = q >= 0 ? target[(q + 1)..] : "";
                var args = ParseQuery(query);
                int len = 0;
                foreach (var line in head.Split('\n'))
                {
                    int ci = line.IndexOf(':');
                    if (ci >= 0 && line[..ci].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(line[(ci + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out len);
                }
                if (len > 0)
                {
                    var buf = new byte[Math.Min(len, 1024 * 64)];
                    int got = 0;
                    while (got < buf.Length) { int n = ns.Read(buf, got, buf.Length - got); if (n <= 0) break; got += n; }
                    foreach (var pair in ParseQuery(Encoding.UTF8.GetString(buf, 0, got))) args[pair.Key] = pair.Value;
                }

                var host = _host;
                if (host == null) throw new InvalidOperationException("Web HMI 宿主未就绪。");

                if (path == "/" || path == "/index.html")
                {
                    var widgets = OnUi(() => host.Snapshot());
                    contentType = "text/html; charset=utf-8";
                    payload = Encoding.UTF8.GetBytes(BuildHtml(widgets, LayoutVersion(widgets)));
                }
                else if (path == "/api/state")
                {
                    var widgets = OnUi(() => host.Snapshot());
                    var pages = new Dictionary<string, string>();
                    foreach (var w in widgets)
                        if (w.WidgetType == "分页") pages[w.Name] = w.SelectedPage;
                    var state = new { version = LayoutVersion(widgets), widgets, pages };
                    contentType = "application/json; charset=utf-8";
                    payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(state, _json));
                }
                else if (path == "/api/click")
                {
                    OnUi(() => host.Execute(Get(args, "id")));
                    OnUi(() => { _ = host.Snapshot(); });
                    contentType = "application/json; charset=utf-8";
                    payload = Encoding.UTF8.GetBytes("{\"ok\":true}");
                }
                else if (path == "/api/input")
                {
                    OnUi(() => host.CommitInput(Get(args, "id"), Get(args, "value")));
                    OnUi(() => { _ = host.Snapshot(); });
                    contentType = "application/json; charset=utf-8";
                    payload = Encoding.UTF8.GetBytes("{\"ok\":true}");
                }
                else if (path == "/api/page")
                {
                    OnUi(() => host.SelectPage(Get(args, "id"), Get(args, "page")));
                    contentType = "application/json; charset=utf-8";
                    payload = Encoding.UTF8.GetBytes("{\"ok\":true}");
                }
                else if (path == "/api/op")
                {
                    var snap = OnUi(() => host.OpSnapshot());
                    contentType = "application/json; charset=utf-8";
                    payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(snap, _json));
                }
                else if (path == "/api/run")
                {
                    OnUi(() => host.RunCommand(Get(args, "cmd")));
                    contentType = "application/json; charset=utf-8";
                    payload = Encoding.UTF8.GetBytes("{\"ok\":true}");
                }
                else if (path == "/api/machine")
                {
                    var snap = OnUi(() => host.MachineSnapshot());
                    contentType = "application/json; charset=utf-8";
                    payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(snap, _json));
                }
                else if (path == "/api/mcmd")
                {
                    OnUi(() => host.MachineCommand(Get(args, "act"), Get(args, "target"), Get(args, "value")));
                    // 操作后立即回读刷新 VM 的实时值（联动主程序自定义页面）
                    OnUi(() => { _ = host.Snapshot(); });
                    contentType = "application/json; charset=utf-8";
                    payload = Encoding.UTF8.GetBytes("{\"ok\":true}");
                }
                else if (path == "/api/image")
                {
                    var widgets = OnUi(() => host.Snapshot());
                    var w = widgets.FirstOrDefault(x => x.Name == Get(args, "id") && x.WidgetType == "图片框");
                    var file = w?.Param ?? "";
                    var ext = Path.GetExtension(file).ToLowerInvariant();
                    if (File.Exists(file) && ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp")
                    {
                        contentType = ext == ".png" ? "image/png" : ext == ".gif" ? "image/gif" : ext == ".bmp" ? "image/bmp" : "image/jpeg";
                        payload = File.ReadAllBytes(file);
                    }
                    else { status = "404 Not Found"; payload = Encoding.UTF8.GetBytes("not found"); }
                }
                else { status = "404 Not Found"; payload = Encoding.UTF8.GetBytes("not found"); }
            }
            catch (Exception ex)
            {
                status = "500 Internal Server Error";
                contentType = "text/plain; charset=utf-8";
                payload = Encoding.UTF8.GetBytes(ex.Message);
            }
            finally
            {
                try
                {
                    var ns = cli.GetStream();
                    var header = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {payload.Length}\r\n"
                        + "Cache-Control: no-store\r\nConnection: close\r\n\r\n");
                    ns.Write(header, 0, header.Length);
                    if (payload.Length > 0) ns.Write(payload, 0, payload.Length);
                    ns.Flush();
                }
                catch { }
                lock (_clients) _clients.Remove(cli);
                try { cli.Dispose(); } catch { }
            }
        }

        private static string Get(Dictionary<string, string> args, string key)
            => args.TryGetValue(key, out var v) ? v : "";

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int i = pair.IndexOf('=');
                string k = i < 0 ? pair : pair[..i];
                string v = i < 0 ? "" : pair[(i + 1)..];
                d[Uri.UnescapeDataString(k.Replace('+', ' '))] = Uri.UnescapeDataString(v.Replace('+', ' '));
            }
            return d;
        }

        /// <summary>读到 HTTP 头结束（\r\n\r\n）。照搬项目里 HttpMockSimulator 的做法，避免非管理员 urlacl 问题。</summary>
        private static string ReadHead(NetworkStream ns)
        {
            var sb = new StringBuilder();
            while (true)
            {
                int c;
                try { c = ns.ReadByte(); } catch { break; }
                if (c < 0) break;
                sb.Append((char)c);
                int n = sb.Length;
                if (n >= 4 && sb[n - 1] == '\n' && sb[n - 2] == '\r' && sb[n - 3] == '\n') break;
                if (n >= 2 && sb[n - 1] == '\n' && sb[n - 2] == '\n') break;
                if (n > 65536) break;
            }
            return sb.ToString();
        }

        private static T OnUi<T>(Func<T> f)
        {
            var app = Application.Current;
            return app == null ? f() : app.Dispatcher.Invoke(f);
        }

        private static void OnUi(Action f)
        {
            var app = Application.Current;
            if (app == null) f(); else app.Dispatcher.Invoke(f);
        }

        private static string LayoutVersion(IReadOnlyList<WebHmiWidget> widgets)
        {
            var s = string.Join(";", widgets.Select(w =>
                $"{w.Name},{w.WidgetType},{w.X},{w.Y},{w.Width},{w.Height},{w.Text},{w.Action},{w.Target},{w.Param},"
                + $"{w.TabName},{w.PageName},{string.Join("/", w.Pages)}"));
            return ((uint)s.GetHashCode()).ToString("x8", CultureInfo.InvariantCulture);
        }

        private static string Html(string s) => (s ?? "")
            .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
            .Replace("\"", "&quot;").Replace("'", "&#39;");

        private static string Js(string s) => Html(s ?? "").Replace("&#39;", "\\'");

        /// <summary>中文控件类型 → CSS 别名（与 Css / Script 中的类名保持一致）。</summary>
        private static string CssClass(string type) => type switch
        {
            "按钮" or "WebHMI" => "btn",
            "输入框" => "inp",
            "显示框" or "数字显示" or "时钟" => "disp",
            "标签" => "lbl",
            "分页" => "tab",
            "面板" => "panel",
            "指示灯" => "lamp",
            "开关" => "sw",
            "复选框" => "chk",
            "滑块" => "sld",
            "进度条" => "prg",
            "仪表盘" => "ga",
            "趋势图" => "tr",
            "图片框" => "img",
            _ => "box",
        };

        private const string Css = @"
body{margin:0;background:#eef2f7;font-family:'Microsoft YaHei',Arial,sans-serif;color:#0f172a}
html,body{width:100%;height:100%}
#stage{position:relative;width:calc(100% - 4px);height:calc(100vh - 130px);background:#fff;box-shadow:0 2px 14px #cbd5e1;overflow:auto}
.w{position:absolute;box-sizing:border-box;overflow:hidden}
.lbl,.cap{font-size:12px;color:#64748b;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.hbtn{width:100%;height:100%;border:1px solid #94a3b8;border-radius:8px;background:#fff;font-size:14px;cursor:pointer;color:#0f172a}
.hbtn:hover,.tabs button:hover{background:#eff6ff}
.disp,.prg,.sld,.tr{border:1px solid #cbd5e1;border-radius:8px;background:#eff6ff;padding:4px 8px}
.val{font-size:15px;font-weight:bold;color:#2563eb;white-space:nowrap;overflow:hidden}
.panel{border:1px solid #cbd5e1;border-radius:8px;background:#f8fafc;padding:8px;font-weight:bold}
.tab{border:1px solid #cbd5e1;border-radius:8px;background:#fafbff;padding:6px}
.tabs button{border:0;background:#eef2f7;border-radius:4px;padding:3px 10px;margin-right:4px;font-size:12px;cursor:pointer}
.tabs button.on{background:#2563eb;color:#fff}
.lamp{text-align:center}.lamp .bulb{width:70%;height:70%;margin:5% auto;border-radius:50%;background:#cbd5e1;border:1px solid #94a3b8}
.lamp.on .bulb{background:#22c55e;border-color:#16a34a}
.sw{display:flex;align-items:center;gap:6px}.sw .track{width:52px;height:26px;border-radius:13px;background:#cbd5e1;position:relative}
.sw .knob{position:absolute;left:3px;top:3px;width:20px;height:20px;border-radius:50%;background:#fff;border:1px solid #94a3b8}
.sw.on .track{background:#22c55e}.sw.on .knob{left:auto;right:3px}
.chk{display:flex;align-items:center;gap:6px;font-size:13px}
.prg .track{height:14px;background:#e2e8f0;border-radius:7px;overflow:hidden;margin-top:4px}
.prg .fill{height:100%;width:0;background:#2563eb}
.ga{text-align:center}.ga .dial{width:80%;height:80%;margin:auto;border:2px solid #cbd5e1;border-radius:50%;position:relative;background:#f8fafc}
.ga .needle{position:absolute;left:50%;top:8%;width:2px;height:42%;background:#dc2626;transform-origin:50% 100%}
.tr svg{width:100%;height:72%;background:#f8fafc}
.img img{width:100%;height:88%;object-fit:contain}
#topbar{display:flex;align-items:center;padding:8px 14px;background:#fff;border-bottom:1px solid #cbd5e1}
#topbar button{border:1px solid #cbd5e1;border-radius:6px;padding:7px 18px;margin-right:6px;background:#fff;color:#111827;font-size:14px;cursor:pointer}
#topbar button.on{background:#dbeafe;border-color:#2563eb;color:#111827}
#topbar .hint{margin-left:10px;color:#111827;font-size:12px;cursor:pointer;user-select:none}
#topbar .hint:hover{color:#2563eb}
.page{display:none;padding:10px 14px}
.page.on{display:block}
.mgrid{display:inline-block;vertical-align:top;margin:0 16px 16px 0;min-width:300px;border:1px solid #cbd5e1;border-radius:8px;background:#fff;padding:10px}
.mgrid h3{margin:0 0 8px;font-size:15px;color:#1e293b}
.mgrid table{border-collapse:collapse;width:100%;font-size:13px}
.mgrid th,.mgrid td{border-bottom:1px solid #e2e8f0;padding:5px 8px;text-align:left}
.mgrid th{background:#f1f5f9;color:#475569}
.mgrid td.val{font-weight:bold;color:#2563eb}
.mgrid button{border:1px solid #94a3b8;border-radius:4px;background:#fff;cursor:pointer;font-size:12px;padding:2px 8px}
.mgrid button:hover{background:#eff6ff}
.status{font-size:14px;color:#0f172a;font-weight:bold;margin-bottom:10px}
.runbar{margin-bottom:12px}
.runbar button{border:0;border-radius:6px;padding:9px 22px;margin-right:8px;background:#2563eb;color:#fff;font-size:15px;cursor:pointer}
.runbar button:hover{filter:brightness(1.1)}
.runbar button.estop{background:#dc2626}
.kpis{display:flex;flex-wrap:wrap;gap:12px;margin-bottom:12px}
.kpi{flex:1;min-width:150px;border:1px solid #cbd5e1;border-radius:8px;background:#fff;padding:12px 16px}
.kpi .k{font-size:13px;color:#64748b}
.kpi .v{font-size:26px;font-weight:bold;color:#2563eb;margin-top:4px}
.opstatus{font-size:14px;color:#0f172a;font-weight:bold;margin-bottom:12px}
.charts{display:flex;flex-wrap:wrap;gap:12px;margin-bottom:12px}
.chartbox{flex:1;min-width:360px;border:1px solid #cbd5e1;border-radius:8px;background:#fff;padding:10px}
.chartbox h3{margin:0 0 8px;font-size:15px;color:#1e293b}
.chartbox svg{width:100%;height:200px;background:#f8fafc}
.logbox{border:1px solid #cbd5e1;border-radius:8px;background:#fff;padding:10px}
.logbox h3{margin:0 0 8px;font-size:15px;color:#1e293b}
.logrows{max-height:260px;overflow:auto;font-size:13px}
.logrow{padding:4px 6px;border-bottom:1px solid #e2e8f0}
.logrow .t{color:#94a3b8;margin-right:10px}
.logrow .lv{font-weight:bold;margin-right:10px}
.logrow .lv-Error{color:#dc2626}
.logrow .lv-Warn{color:#d97706}
.logrow .lv-Info{color:#2563eb}
";

        private const string Script = @"
function q(id){return document.getElementById(id);}
function req(url,cb){var x=new XMLHttpRequest();x.open('GET',url,true);x.onreadystatechange=function(){if(x.readyState===4&&x.status===200&&cb)cb(x.responseText);};x.send();}
function post(url,cb){var x=new XMLHttpRequest();x.open('POST',url,true);x.onreadystatechange=function(){if(x.readyState===4&&x.status===200&&cb)cb(x.responseText);};x.send('');}
function clickW(id){post('/api/click?id='+encodeURIComponent(id),function(){setTimeout(poll,150);});}
function inputW(id,el){post('/api/input?id='+encodeURIComponent(id)+'&value='+encodeURIComponent(el.value),function(){setTimeout(poll,150);});}
function pageW(id,p){post('/api/page?id='+encodeURIComponent(id)+'&page='+encodeURIComponent(p),function(){setTimeout(poll,150);});}
function txt(v){return v==null?'':String(v);}
function apply(w){
  var root=q('w_'+w.Name);if(!root)return;
  var live=q('live_'+w.Name);if(live)live.innerHTML=txt(w.liveText);
  var t=w.widgetType;
  if(t==='指示灯'){root.className='w lamp '+(w.liveText==='1'?'on':'off');}
  else if(t==='开关'||t==='复选框'){
    root.className='w '+(t==='开关'?'sw':'chk')+' '+(w.liveText==='1'?'on':'off');
    var cb=q('chk_'+w.Name);if(cb)cb.checked=(w.liveText==='1');
  }else if(t==='进度条'){
    var bar=q('bar_'+w.Name);if(bar){var a=(w.param||'0|100').split('|');var mn=parseFloat(a[0])||0;var mx=parseFloat(a[1])||100;
      var pct=(parseFloat(w.liveProgress)-mn)/(mx-mn)*100;if(!isFinite(pct))pct=0;if(pct<0)pct=0;if(pct>100)pct=100;bar.style.width=pct+'%';}
  }else if(t==='仪表盘'){
    var nd=q('needle_'+w.Name);if(nd)nd.style.transform='rotate('+w.liveGaugeAngle+'deg)';
  }else if(t==='趋势图'){
    var poly=q('poly_'+w.Name);if(poly&&w.trend&&w.trend.length>1){var pts='';
      for(var i=0;i<w.trend.length;i+=2){pts+=w.trend[i].toFixed(1)+','+w.trend[i+1].toFixed(1)+' ';}poly.setAttribute('points',pts);}
  }
}
function applyPages(pages){
  var all=document.getElementsByTagName('div');
  for(var i=0;i<all.length;i++){var d=all[i];var tab=d.getAttribute&&d.getAttribute('data-tab');
    if(tab){var pg=d.getAttribute('data-page');var sel=pages[tab];d.style.display=(!pg||!sel||sel===pg)?'':'none';}}
  var btns=document.getElementsByTagName('button');
  for(var j=0;j<btns.length;j++){var b=btns[j];var ctl=b.getAttribute&&b.getAttribute('data-pagectl');
    if(ctl)b.className=(pages[ctl]===b.getAttribute('data-pagebtn'))?'on':'';}
}
function poll(){req('/api/state',function(s){
  try{var o=JSON.parse(s);if(o.version!==ver){location.reload();return;}
    for(var i=0;i<o.widgets.length;i++)apply(o.widgets[i]);applyPages(o.pages||{});}catch(e){}
});}
function pollMachine(){req('/api/machine',function(s){
  try{var o=JSON.parse(s);var st=q('mach_status');if(st)st.innerHTML=txt(o.status);
    var groups=['Axes','Inputs','Outputs','Cylinders','Variables','Points'];
    for(var g=0;g<groups.length;g++){var key=groups[g];var bodies=document.getElementsByClassName('mb_'+key.toLowerCase());
      var rows=o[key.toLowerCase()]||[];var h='';
      for(var i=0;i<rows.length;i++){var r=rows[i];var ops='';var nm=txt(r.name);
        if(key==='Outputs')ops='<button data-act=""writeOutput"" data-name=""'+nm+'"" data-val=""1"">开</button> '
          +'<button data-act=""writeOutput"" data-name=""'+nm+'"" data-val=""0"">关</button>';
        else if(key==='Cylinders')ops='<button data-act=""cylinder"" data-name=""'+nm+'"" data-val=""1"">伸出</button> '
          +'<button data-act=""cylinder"" data-name=""'+nm+'"" data-val=""0"">缩回</button>';
        else if(key==='Axes')ops='<button data-act=""stopAxis"" data-name=""'+nm+'"" data-val="""">停止</button>';
        h+='<tr><td>'+nm+'</td><td class=""val"">'+txt(r.value)+'</td><td>'+txt(r.detail)+'</td><td>'+ops+'</td></tr>';}
      for(var b=0;b<bodies.length;b++)bodies[b].innerHTML=h;}
    var st2=q('mach_status2');if(st2)st2.innerHTML=txt(o.status);
  }catch(e){}
});}
function mcmd(act,target,value){post('/api/mcmd?act='+encodeURIComponent(act)+'&target='+encodeURIComponent(target)+'&value='+encodeURIComponent(value),function(){setTimeout(pollMachine,150);});}
function pollOp(){req('/api/op',function(s){
  try{var o=JSON.parse(s);
    function set(id,v){var e=q(id);if(e)e.innerHTML=txt(v);}
    set('op_total',o.totalCount);set('op_uph',o.uph.toFixed(0));set('op_yield',o.yield.toFixed(1)+'%');
    set('op_cycle',o.cycleTime.toFixed(2)+'s');set('op_alarm',o.warnCount+o.errorCount);set('op_elapsed',o.elapsed);set('op_status',o.status);
    function curve(id,pts,max){var p=q(id);if(!p)return;var s2='';var n=pts.length;
      for(var i=0;i<n;i++){var y=pts[i][1];var yy=max>0?(190-Math.min(y/max,1)*180):190;
        var xx=n>1?(i/(n-1))*600:0;s2+=xx.toFixed(1)+','+yy.toFixed(1)+' ';}p.setAttribute('points',s2);}
    curve('py_yield',o.yieldCurve,100);curve('py_cycle',o.cycleCurve,10);
    var lh='';var ls=o.logs||[];
    for(var i=0;i<ls.length;i++){var g=ls[i];lh+='<div class=""logrow""><span class=""t"">'+txt(g.time)+'</span><span class=""lv lv-""'+txt(g.level)+'"">'+txt(g.level)+'</span>'+txt(g.message)+'</div>';}
    var lb=q('op_log');if(lb)lb.innerHTML=lh;
  }catch(e){}
});}
function runcmd(c){post('/api/run?cmd='+encodeURIComponent(c),function(){setTimeout(pollOp,150);});}
document.onclick=function(e){var t=e.target;if(t&&t.getAttribute){
  var a=t.getAttribute('data-act');if(a){mcmd(a,t.getAttribute('data-name')||'',t.getAttribute('data-val')||'');return;}
  var r=t.getAttribute('data-run');if(r)runcmd(r);}};
function switchPage(name){var ps=document.getElementsByClassName('page');for(var i=0;i<ps.length;i++)ps[i].className='page'+(ps[i].id==='page_'+name?' on':'');
  var bs=q('topbar').getElementsByTagName('button');for(var j=0;j<bs.length;j++)bs[j].className=(bs[j].getAttribute('data-page')===name)?'on':'';
  if(name==='operator')pollOp();else if(name==='engineer')pollMachine();}
function toggleFull(){var el=document.documentElement;if(!document.fullscreenElement){if(el.requestFullscreen)el.requestFullscreen();}
  else if(document.exitFullscreen)document.exitFullscreen();}
document.addEventListener('keydown',function(ev){if(ev.key==='F11'||ev.keyCode===122){ev.preventDefault();toggleFull();}});
setInterval(poll,400);poll();setInterval(pollOp,800);pollOp();setInterval(pollMachine,1500);pollMachine();
";

        private static string BuildHtml(IReadOnlyList<WebHmiWidget> widgets, string version)
        {
            var sb = new StringBuilder();
            sb.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>Web HMI</title><style>").Append(Css)
              .Append("</style></head><body>");

            // 顶部三页切换：2026-12-11 用户要求「自定义页面」放到最左侧，并且默认就停在自定义页面。
            // 紧跟页签的那句是 F11 全屏提示（靠左，不推到最右），点它也能切换全屏
            // （有的浏览器把 F11 自己吃掉了）。
            sb.Append("<div id=\"topbar\">")
              .Append("<button class=\"on\" data-page=\"custom\" onclick=\"switchPage('custom')\">自定义页面</button>")
              .Append("<button data-page=\"operator\" onclick=\"switchPage('operator')\">操作员页面</button>")
              .Append("<button data-page=\"engineer\" onclick=\"switchPage('engineer')\">工程师页面</button>")
              .Append("<span class=\"hint\" onclick=\"toggleFull()\" title=\"按 F11 或点这里切换全屏\">快捷键 F11 全屏</span>")
              .Append("</div>");

            // 操作员页（运行控制 + 生产 KPI + 曲线 + 日志报警）
            sb.Append("<div class=\"page\" id=\"page_operator\">");
            sb.Append("<div class=\"runbar\">")
              .Append("<button data-run=\"run\">启动 / 继续</button>")
              .Append("<button data-run=\"pause\">暂停</button>")
              .Append("<button data-run=\"stop\">停止</button>")
              .Append("<button data-run=\"reset\">复位</button>")
              .Append("<button data-run=\"estop\" class=\"estop\">急停</button>")
              .Append("</div>");
            sb.Append("<div class=\"kpis\">")
              .Append("<div class=\"kpi\"><div class=\"k\">产量</div><div class=\"v\" id=\"op_total\">0</div></div>")
              .Append("<div class=\"kpi\"><div class=\"k\">UPH</div><div class=\"v\" id=\"op_uph\">0</div></div>")
              .Append("<div class=\"kpi\"><div class=\"k\">良率</div><div class=\"v\" id=\"op_yield\">0%</div></div>")
              .Append("<div class=\"kpi\"><div class=\"k\">节拍</div><div class=\"v\" id=\"op_cycle\">0s</div></div>")
              .Append("<div class=\"kpi\"><div class=\"k\">报警次数</div><div class=\"v\" id=\"op_alarm\">0</div></div>")
              .Append("<div class=\"kpi\"><div class=\"k\">运行时长</div><div class=\"v\" id=\"op_elapsed\">00:00</div></div>")
              .Append("</div>");
            sb.Append("<div class=\"opstatus\" id=\"op_status\"></div>");
            sb.Append("<div class=\"charts\">")
              .Append("<div class=\"chartbox\"><h3>良率曲线</h3><svg id=\"chart_yield\" viewBox=\"0 0 600 200\" preserveAspectRatio=\"none\">")
              .Append("<polyline id=\"py_yield\" fill=\"none\" stroke=\"#16a34a\" stroke-width=\"2\"></polyline></svg></div>")
              .Append("<div class=\"chartbox\"><h3>节拍曲线</h3><svg id=\"chart_cycle\" viewBox=\"0 0 600 200\" preserveAspectRatio=\"none\">")
              .Append("<polyline id=\"py_cycle\" fill=\"none\" stroke=\"#2563eb\" stroke-width=\"2\"></polyline></svg></div>")
              .Append("</div>");
            sb.Append("<div class=\"logbox\"><h3>日志 / 报警</h3><div id=\"op_log\" class=\"logrows\"></div></div>");
            sb.Append("</div>");

            // 工程师页（带输出/气缸/轴操作）
            sb.Append("<div class=\"page\" id=\"page_engineer\"><div class=\"status\" id=\"mach_status2\"></div>");
            RenderMachineGroups(sb, includeCommands: true);
            sb.Append("</div>");

            // 自定义页面（原设计器画布）：默认打开的那一页
            sb.Append("<div class=\"page on\" id=\"page_custom\"><div id=\"stage\">");
            foreach (var w in widgets) RenderWidget(sb, w);
            sb.Append("</div></div>");

            sb.Append("<script>var ver='").Append(version).Append("';").Append(Script).Append("</script></body></html>");
            return sb.ToString();
        }

        /// <summary>操作员/工程师页的机器数据表格（空的 tbody 由 JS 定时填充）。</summary>
        private static void RenderMachineGroups(StringBuilder sb, bool includeCommands)
        {
            void Group(string key, string title, string[] cols)
            {
                sb.Append("<div class=\"mgrid\"><h3>").Append(title).Append("</h3><table><tr>");
                foreach (var c in cols) sb.Append("<th>").Append(c).Append("</th>");
                sb.Append("</tr><tbody class=\"mb_").Append(key.ToLowerInvariant()).Append("\"></tbody></table></div>");
            }
            Group("axes", "轴位置", new[] { "轴名", "位置", "详情", "操作" });
            Group("inputs", "输入 IO", new[] { "名称", "状态", "详情", "操作" });
            Group("outputs", "输出 IO", new[] { "名称", "状态", "详情", "操作" });
            Group("cylinders", "气缸", new[] { "名称", "状态", "详情", "操作" });
            Group("variables", "变量", new[] { "名称", "值", "详情", "操作" });
            Group("points", "点位", new[] { "名称", "目标", "详情", "操作" });
            _ = includeCommands;
        }

        private static void RenderWidget(StringBuilder sb, WebHmiWidget w)
        {
            string id = Js(w.Name);
            string style = $"left:{w.X:0}px;top:{w.Y:0}px;width:{w.Width:0}px;height:{w.Height:0}px;";
            string data = w.WidgetType == "分页" || string.IsNullOrEmpty(w.TabName) ? ""
                : $" data-tab=\"{Html(w.TabName)}\" data-page=\"{Html(w.PageName)}\"";
            sb.Append("<div id=\"w_").Append(Html(w.Name)).Append("\" class=\"w ").Append(CssClass(w.WidgetType))
              .Append("\" style=\"").Append(style).Append('"').Append(data).Append('>');
            switch (w.WidgetType)
            {
                case "按钮":
                case "WebHMI":
                    sb.Append("<button class=\"hbtn\" onclick=\"clickW('").Append(id).Append("')\">").Append(Html(w.Text)).Append("</button>");
                    break;
                case "输入框":
                    sb.Append("<span class=\"cap\">").Append(Html(w.Text)).Append("</span>")
                      .Append("<input type=\"text\" style=\"width:96%\" onchange=\"inputW('").Append(id).Append("',this)\">");
                    break;
                case "显示框":
                case "数字显示":
                case "时钟":
                    sb.Append("<div class=\"cap\">").Append(Html(w.Text)).Append("</div><div class=\"val\" id=\"live_")
                      .Append(Html(w.Name)).Append("\"></div>");
                    break;
                case "标签":
                    sb.Append(Html(w.Text));
                    break;
                case "面板":
                    sb.Append(Html(w.Text));
                    break;
                case "分页":
                    sb.Append("<div class=\"tabs\">");
                    foreach (var p in w.Pages)
                        sb.Append("<button class=\"").Append(p == w.SelectedPage ? "on" : "")
                          .Append("\" data-pagectl=\"").Append(Html(w.Name)).Append("\" data-pagebtn=\"").Append(Html(p))
                          .Append("\" onclick=\"pageW('").Append(id).Append("','").Append(Js(p)).Append("')\">")
                          .Append(Html(p)).Append("</button>");
                    sb.Append("</div>");
                    break;
                case "指示灯":
                    sb.Append("<div class=\"bulb\"></div><div class=\"cap\">").Append(Html(w.Text)).Append("</div>");
                    break;
                case "开关":
                    sb.Append("<div class=\"track\"><div class=\"knob\"></div></div><span class=\"cap\">")
                      .Append(Html(w.Text)).Append("</span>");
                    break;
                case "复选框":
                    sb.Append("<input type=\"checkbox\" id=\"chk_").Append(Html(w.Name))
                      .Append("\" onclick=\"clickW('").Append(id).Append("')\"><span>").Append(Html(w.Text)).Append("</span>");
                    break;
                case "滑块":
                    {
                        var a = (w.Param ?? "").Split('|');
                        string min = a.Length > 0 ? Html(a[0]) : "0";
                        string max = a.Length > 1 ? Html(a[1]) : "100";
                        sb.Append("<span class=\"cap\">").Append(Html(w.Text)).Append("</span>")
                          .Append("<input type=\"range\" style=\"width:96%\" min=\"").Append(min).Append("\" max=\"").Append(max)
                          .Append("\" value=\"").Append(min).Append("\" onchange=\"inputW('").Append(id).Append("',this)\">");
                        break;
                    }
                case "进度条":
                    sb.Append("<div class=\"cap\">").Append(Html(w.Text)).Append(" <span id=\"live_")
                      .Append(Html(w.Name)).Append("\"></span></div><div class=\"track\"><div class=\"fill\" id=\"bar_")
                      .Append(Html(w.Name)).Append("\"></div></div>");
                    break;
                case "仪表盘":
                    sb.Append("<div class=\"dial\"><div class=\"needle\" id=\"needle_").Append(Html(w.Name))
                      .Append("\"></div></div><div class=\"val\" id=\"live_").Append(Html(w.Name)).Append("\"></div>");
                    break;
                case "趋势图":
                    sb.Append("<svg viewBox=\"0 0 260 120\" preserveAspectRatio=\"none\"><polyline id=\"poly_")
                      .Append(Html(w.Name)).Append("\" fill=\"none\" stroke=\"#2563eb\" stroke-width=\"2\"></polyline></svg>");
                    break;
                case "图片框":
                    sb.Append("<img src=\"/api/image?id=").Append(Uri.EscapeDataString(w.Name))
                      .Append("\"><div class=\"cap\">").Append(Html(w.Text)).Append("</div>");
                    break;
                default:
                    sb.Append(Html(w.Text));
                    break;
            }
            sb.Append("</div>");
        }
    }
}
