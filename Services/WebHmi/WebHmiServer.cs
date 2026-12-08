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
                    contentType = "application/json; charset=utf-8";
                    payload = Encoding.UTF8.GetBytes("{\"ok\":true}");
                }
                else if (path == "/api/input")
                {
                    OnUi(() => host.CommitInput(Get(args, "id"), Get(args, "value")));
                    contentType = "application/json; charset=utf-8";
                    payload = Encoding.UTF8.GetBytes("{\"ok\":true}");
                }
                else if (path == "/api/page")
                {
                    OnUi(() => host.SelectPage(Get(args, "id"), Get(args, "page")));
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
#stage{position:relative;width:1160px;height:660px;background:#fff;margin:12px auto;box-shadow:0 2px 14px #cbd5e1;overflow:auto}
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
setInterval(poll,400);poll();
";

        private static string BuildHtml(IReadOnlyList<WebHmiWidget> widgets, string version)
        {
            var sb = new StringBuilder();
            sb.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>Web HMI</title><style>").Append(Css)
              .Append("</style></head><body><div id=\"stage\">");
            foreach (var w in widgets) RenderWidget(sb, w);
            sb.Append("</div><script>var ver='").Append(version).Append("';").Append(Script).Append("</script></body></html>");
            return sb.ToString();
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
