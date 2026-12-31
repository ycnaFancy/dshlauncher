using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

#if PURE_BUILD
[assembly: System.Reflection.AssemblyTitle("DSH启动器")]
#else
[assembly: System.Reflection.AssemblyTitle("DSH启动器-教程版")]
#endif
#if PURE_BUILD
[assembly: System.Reflection.AssemblyProduct("DSH启动器")]
#else
[assembly: System.Reflection.AssemblyProduct("DSH启动器-教程版")]
#endif
[assembly: System.Reflection.AssemblyDescription("DeepSeek Harness 直启器")]
[assembly: System.Reflection.AssemblyCompany("Fancy")]
[assembly: System.Reflection.AssemblyCopyright("Fancy")]
[assembly: System.Reflection.AssemblyVersion("5.9.48.0")]
[assembly: System.Reflection.AssemblyFileVersion("5.9.48.0")]



namespace DshLauncher
{
    internal static class Cfg
    {
        public const string Ver = "v5.9.48";
        public static int CdpPort = 9439;          // 默认值；被占用时自动后移
        public const int CdpPortMax = 9500;        // 端口顺延的上界（mem-guard 由启动器显式告知端口，不再自行扫描）
        public const int HostWaitSec = 150;
        public const int StableGapMs = 400;
        public const int RenderWaitSec = 90;
        // v5.9.42：默认保持窗口可见（和旧版一样快出现，不产生隐藏前的小窗闪烁）。
        // 可显式设置 reveal_when_stable=1 改用 v5.9.41 的隐藏等待外观稳定模式。
        // 超过这个上限则无条件显示窗口，保证主题插件卡住、首次欢迎页、CDP 探测失败时都不会留下隐藏窗口。
        public const int RevealFallbackMs = 12000;
        public static string ExeDir;
        public static string ProfileDir;
        public static string LogFile;
        public static string GuardFile;
        public static string NodeExe;
        public static string DshExe;

        public static void Init()
        {
            ExeDir = Path.GetDirectoryName(Application.ExecutablePath);
            ProfileDir = Path.Combine(ExeDir, "Fancy");
            LogFile = Path.Combine(ExeDir, "DSH-Launch.log");
            GuardFile = Path.Combine(ExeDir, "mem-guard.mjs");
            // 放在这里而不是窗体的构造函数里：构造函数一旦抛异常，ini 就永远没被设过，
            // 之后所有 Ini.Get 都读不到东西（会表现为「路径记不住」）。
            try { Ini.File = Path.Combine(ExeDir, "launcher.ini"); } catch { }
            EnsureGuardFile();
            EnsureProfileDir();
        }

        // 首次运行时自动建出 Fancy —— Chromium 拿到不存在的 --user-data-dir 也能自己建，
        // 但提前建出来，用户一眼就知道 profile 落在哪，也便于整个文件夹拷走/删掉。
        public static bool EnsureProfileDir()
        {
            try
            {
                if (Directory.Exists(ProfileDir)) return true;
                Directory.CreateDirectory(ProfileDir);
                return true;
            }
            catch (Exception ex) { Log.W("无法创建 profile 目录 " + ProfileDir + "：" + ex.Message, Log.KindBad); return false; }
        }

        // 看门狗脚本已作为资源嵌进 exe。旧版本脚本每 90 秒重新注入
        // overflow-y:hidden，会让用户对话偶尔无法滚动，必须随 exe 升级；
        // 没有版本标记的已有脚本先备份再覆盖，新版本脚本仍允许用户改后保留。
        public static bool EnsureGuardFile()
        {
            const string Marker = "GUARD_SCRIPT_VERSION = 2026-12-19-flowfix";
            try
            {
                byte[] embedded;
                using (Stream st = typeof(Cfg).Assembly.GetManifestResourceStream("mem-guard.mjs"))
                {
                    if (st == null) return false;
                    using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
                    {
                        st.CopyTo(ms);
                        embedded = ms.ToArray();
                    }
                }
                if (File.Exists(GuardFile))
                {
                    string existing = "";
                    try { existing = File.ReadAllText(GuardFile); } catch { }
                    if (existing.IndexOf(Marker, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    string bak = GuardFile + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    try { File.Copy(GuardFile, bak, true); Log.W("旧版 mem-guard.mjs 已备份到 " + Path.GetFileName(bak), Log.KindNormal); } catch { }
                }
                File.WriteAllBytes(GuardFile, embedded);
                return true;
            }
            catch { return false; }
        }
    }

    internal static class Log
    {
        static readonly object gate = new object();
        public static event Action<string, int> Line;
        public const int KindNormal = 0;
        public const int KindGood = 1;
        public const int KindBad = 2;
        public const int KindDim = 3;

        public static void W(string msg) { W(msg, KindNormal); }

        public static void W(string msg, int kind)
        {
            string row = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg;
            lock (gate)
            {
                try { File.AppendAllText(Cfg.LogFile, row + Environment.NewLine, new UTF8Encoding(false)); }
                catch { }
            }
            var h = Line;
            if (h != null) { try { h(row, kind); } catch { } }
        }
    }

    internal static class Native
    {
        [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        public const int SW_HIDE = 0;
        public const int SW_MAXIMIZE = 3;
        public const int SW_SHOW = 5;
        public const int SW_RESTORE = 9;
    }

    internal static class Ports
    {
        public static bool IsFree(int port)
        {
            TcpListener l = null;
            try
            {
                l = new TcpListener(IPAddress.Loopback, port);
                l.Start();
                return true;
            }
            catch { return false; }
            finally { try { if (l != null) l.Stop(); } catch { } }
        }

        // 从 start 起找第一个空闲端口，必须仍落在 mem-guard 的 9300-9500 扫描窗口内
        public static int Pick(int start, int max)
        {
            for (int p = start; p <= max; p++)
                if (IsFree(p)) return p;
            return start;
        }

        // Chromium 绑定成功后写 <profile>\DevToolsActivePort，第一行是实际端口
        public static int ReadActivePort(string profileDir)
        {
            try
            {
                string f2 = Path.Combine(profileDir, "DevToolsActivePort");
                if (!File.Exists(f2)) return 0;
                string[] lines = File.ReadAllLines(f2);
                int p;
                if (lines.Length > 0 && int.TryParse(lines[0].Trim(), out p) && p > 0) return p;
            }
            catch { }
            return 0;
        }
    }

    internal sealed class CdpState
    {
        public bool Ok;
        public int Nodes;
        public int Editable;
        public int TextAreas;
        public int UsableInputs;
        public int Height;
        public int BootPresent;
        public int ShellPresent;
        public int SessionRows;
        public int SelectedSessionRows;
        public int PluginEls;
        public string ReadyState = "";
        public long TimeOriginMs;
        public long PageNowMs;
        public long FirstPaintMs = -1;
        public long FcpMs = -1;
        public long ResponseEndMs = -1;
        public long DclMs = -1;
        public long LoadMs = -1;
        public int FontsReady;
        public int PluginsSettled;
        public string VisualSig = "";
        public string Title = "";
        public string Error = "";
        // 节点数只用来挡「空白页」，不再单独当就绪判据。
        // v3.9：原先写死 5000（本机实测 12137、骨架屏峰值 2208），在一台 752 高的
        // 小屏机器上真实界面只有 2134 节点，于是永远够不到阈值、被误报「渲染超时」。
        // v5.9.40：拆成「首屏已绘制 → 可见输入框可用 → 节点稳定」三段计时。
        public const int MinNodes = 200;
        // 首屏/应用壳已绘制：只要求有基本 DOM 与可见高度，不要求输入框已经挂载。
        public bool Painted
        {
            get { return Ok && Nodes >= MinNodes && Height >= 200; }
        }
        // 真正的「可输入」：可见、可交互的 textbox/contenteditable/textarea，而不是隐藏的搜索框或后台编辑器。
        public bool InputReady
        {
            get { return Painted && UsableInputs >= 1; }
        }
    }

    internal static class Cdp
    {
        // JSON 字符串反转义：\\u0001 这类转义解不成字符，分割必然失败（v2.4 修）
        static string Unescape(string s, int start, out int endPos)
        {
            endPos = start;
            var sb = new StringBuilder();
            int p = start;
            while (p < s.Length)
            {
                char ch = s[p];
                if (ch == '"') { endPos = p; break; }
                if (ch != '\\') { sb.Append(ch); p++; continue; }
                p++;
                if (p >= s.Length) break;
                char e = s[p++];
                if (e == '"') sb.Append('"');
                else if (e == '\\') sb.Append('\\');
                else if (e == '/') sb.Append('/');
                else if (e == 'b') sb.Append('\b');
                else if (e == 'f') sb.Append('\f');
                else if (e == 'n') sb.Append('\n');
                else if (e == 'r') sb.Append('\r');
                else if (e == 't') sb.Append('\t');
                else if (e == 'u')
                {
                    if (p + 4 <= s.Length)
                    {
                        int cp;
                        if (int.TryParse(s.Substring(p, 4), System.Globalization.NumberStyles.HexNumber,
                                         System.Globalization.CultureInfo.InvariantCulture, out cp))
                            sb.Append((char)cp);
                        p += 4;
                    }
                }
                else sb.Append(e);
            }
            if (endPos == start) endPos = p;
            return sb.ToString();
        }

        static string Http(int port, string path, int timeoutMs)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + path);
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.Proxy = null;
                req.KeepAlive = false;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (Exception e) { return "ERR:" + e.Message; }
        }

        static string After(string json, string key, int from)
        {
            int k = json.IndexOf("\"" + key + "\"", from, StringComparison.Ordinal);
            if (k < 0) return null;
            int c = json.IndexOf(':', k);
            if (c < 0) return null;
            int q1 = json.IndexOf('"', c + 1);
            if (q1 < 0) return null;
            int q2 = q1 + 1;
            var sb = new StringBuilder();
            while (q2 < json.Length)
            {
                char ch = json[q2];
                if (ch == '\\') { if (q2 + 1 < json.Length) sb.Append(json[q2 + 1]); q2 += 2; continue; }
                if (ch == '"') break;
                sb.Append(ch); q2++;
            }
            if (q2 >= json.Length) return null;
            return sb.ToString();
        }

        static int SkipTo(string json, int from)
        {
            int k = json.IndexOf("\"webSocketDebuggerUrl\"", from, StringComparison.Ordinal);
            if (k < 0) return -1;
            int c = json.IndexOf(':', k);
            if (c < 0) return -1;
            int q1 = json.IndexOf('"', c + 1);
            if (q1 < 0) return -1;
            int q2 = json.IndexOf('"', q1 + 1);
            return q2 < 0 ? -1 : q2 + 1;
        }

        public static string FirstDshWs(int port, out bool cdpAlive)
        {
            cdpAlive = false;
            string json = Http(port, "/json/list", 2500);
            if (json.StartsWith("ERR:", StringComparison.Ordinal)) return "";
            cdpAlive = true;
            int from = 0;
            while (true)
            {
                string url = After(json, "url", from);
                if (url == null) return "";
                string ws = After(json, "webSocketDebuggerUrl", from);
                if (ws != null && url.StartsWith("dsh-app:", StringComparison.Ordinal)) return ws;
                int nxt = SkipTo(json, from);
                if (nxt < 0) return "";
                from = nxt;
            }
        }

        static string JQ(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else sb.Append(c);
            }
            sb.Append('"');
            return sb.ToString();
        }

        public static CdpState Probe(int port)
        {
            var st = new CdpState();
            bool alive;
            string wsUrl = FirstDshWs(port, out alive);
            if (wsUrl.Length == 0) { st.Error = alive ? "no dsh-app target" : "debug port refused"; return st; }
            string expr =
                "(function(){function vis(el){if(!el||el.disabled||el.readOnly)return false;" +
                "var r=el.getBoundingClientRect();if(r.width<20||r.height<10)return false;" +
                "var s=getComputedStyle(el);return s.display!=='none'&&s.visibility!=='hidden'&&s.visibility!=='collapse'&&s.opacity!=='0'&&s.pointerEvents!=='none';}" +
                "var c=document.querySelectorAll('[contenteditable]').length;" +
                "var t=document.querySelectorAll('textarea').length;" +
                "var u=0,els=document.querySelectorAll('[contenteditable=\"true\"][role=\"textbox\"],textarea,[contenteditable=\"true\"][data-composer-input=\"true\"]');" +
                "for(var i=0;i<els.length;i++){if(vis(els[i]))u++;}" +
                "var h=document.body?Math.round(document.body.getBoundingClientRect().height):0;" +
                "var boot=document.querySelector('[data-dsh-boot]')?1:0;" +
                "var shell=document.querySelector('[data-plugin=\"@deepseek-ai/dsh-client-ui-layout\"][data-slot=\"root\"],[data-slot=\"root\"]')?1:0;" +
                "var rows=document.querySelectorAll('[data-row-key^=\"session:\"]').length;" +
                "var rowsSel=document.querySelectorAll('[data-row-key^=\"session:\"][aria-selected=\"true\"]').length;" +
                "var pl=document.querySelectorAll('[data-plugin]').length;" +
                "var pe=performance.getEntriesByType?performance.getEntriesByType('paint'):[],fp=-1,fcp=-1;" +
                "for(var j=0;j<pe.length;j++){if(pe[j].name==='first-paint')fp=pe[j].startTime;if(pe[j].name==='first-contentful-paint')fcp=pe[j].startTime;}" +
                "var nav=null;try{nav=performance.getEntriesByType('navigation')[0];}catch(e){}" +
                "function rd(v){return (v==null||isNaN(v))?-1:Math.round(v);}" +
                "var out=[document.querySelectorAll('*').length,c,t,h,document.title,u,boot,shell,rows,rowsSel,pl,document.readyState||''," +
                "Math.round(performance.timeOrigin||0),Math.round(performance.now()),rd(fp),rd(fcp),nav?rd(nav.responseEnd):-1," +
                "nav?rd(nav.domContentLoadedEventEnd):-1,nav?rd(nav.loadEventEnd):-1];" +
                // v5.9.41：视觉稳定判据。插件是否全部 active（启用了 fastboot 时看它自己的完成标志），
                // 字体是否就绪，以及一份不含文本内容的“外观签名”（样式表/规则数 + 根/壳/body 的实际计算样式 + 主题属性）。
                "var fbDone=globalThis.__DSH_FASTBOOT_DONE__===true,tr=globalThis.__DSH_STARTUP_TRACE__,ps=fbDone?1:0;" +
                "if(!ps&&tr&&tr.plugins){var pks=Object.keys(tr.plugins),pa=0;for(var pi=0;pi<pks.length;pi++){var pr=tr.plugins[pks[pi]];if(pr&&typeof pr.active==='number')pa++;}if(pks.length>0&&pa===pks.length)ps=1;}" +
                "var fr=(document.fonts&&document.fonts.status==='loaded')?1:0;" +
                "var sc=document.styleSheets?document.styleSheets.length:0,rc=0;for(var si=0;si<sc;si++){try{rc+=document.styleSheets[si].cssRules.length;}catch(_e){rc+=1;}}" +
                "var de=document.documentElement,be=document.body,ds=de?getComputedStyle(de):null,bs=be?getComputedStyle(be):null;" +
                "var sr=document.querySelector('[data-plugin=\"@deepseek-ai/dsh-client-ui-layout\"][data-slot=\"root\"],[data-slot=\"root\"]'),ss=sr?getComputedStyle(sr):null;" +
                "var sig=[de?de.className:'',de?de.getAttribute('data-theme')||'':'',be?be.className:'',sc,rc," +
                "bs?bs.backgroundColor+'/'+bs.color+'/'+bs.fontFamily+'/'+bs.backgroundImage:'',ds?ds.backgroundColor+'/'+ds.color+'/'+ds.fontFamily:''," +
                "ss?ss.backgroundColor+'/'+ss.color+'/'+ss.fontFamily+'/'+ss.backgroundImage:'',ss?ss.getPropertyValue('--dsh-font-sans')||'':''].join('~');" +
                "return out.concat([fr,ps,sig]).join(String.fromCharCode(1));})()";
            string payload = "{\"id\":1,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":" + JQ(expr) + ",\"returnByValue\":true}}";
            try
            {
                using (var sock = new ClientWebSocket())
                {
                    sock.Options.Proxy = null;
                    var cts = new CancellationTokenSource(5000);
                    var ct = cts.Token;
                    if (!sock.ConnectAsync(new Uri(wsUrl), ct).Wait(4000)) { st.Error = "connect timeout"; return st; }
                    var buf = Encoding.UTF8.GetBytes(payload);
                    if (!sock.SendAsync(new ArraySegment<byte>(buf), WebSocketMessageType.Text, true, ct).Wait(3000))
                    { st.Error = "send timeout"; return st; }
                    var recv = new byte[65536];
                    var sb = new StringBuilder();
                    while (true)
                    {
                        var t = sock.ReceiveAsync(new ArraySegment<byte>(recv), ct);
                        if (!t.Wait(4000)) { st.Error = "recv timeout"; return st; }
                        sb.Append(Encoding.UTF8.GetString(recv, 0, t.Result.Count));
                        if (t.Result.EndOfMessage) break;
                        if (sb.Length > 262144) break;
                    }
                    string text = sb.ToString();
                    int vo = text.IndexOf("\"value\":\"", StringComparison.Ordinal);
                    if (vo < 0) { st.Error = "no value"; return st; }
                    int endPos;
                    string val = Unescape(text, vo + 9, out endPos);
                    string[] parts = val.Split('\u0001');
                    if (parts.Length < 5) { st.Error = "unexpected body(" + parts.Length + ") len=" + val.Length; return st; }
                    int v;
                    long lv;
                    if (int.TryParse(parts[0], out v)) st.Nodes = v;
                    if (int.TryParse(parts[1], out v)) st.Editable = v;
                    if (int.TryParse(parts[2], out v)) st.TextAreas = v;
                    if (int.TryParse(parts[3], out v)) st.Height = v;
                    st.Title = parts[4];
                    if (parts.Length > 18)
                    {
                        if (int.TryParse(parts[5], out v)) st.UsableInputs = v;
                        if (int.TryParse(parts[6], out v)) st.BootPresent = v;
                        if (int.TryParse(parts[7], out v)) st.ShellPresent = v;
                        if (int.TryParse(parts[8], out v)) st.SessionRows = v;
                        if (int.TryParse(parts[9], out v)) st.SelectedSessionRows = v;
                        if (int.TryParse(parts[10], out v)) st.PluginEls = v;
                        st.ReadyState = parts[11];
                        if (long.TryParse(parts[12], out lv)) st.TimeOriginMs = lv;
                        if (long.TryParse(parts[13], out lv)) st.PageNowMs = lv;
                        if (long.TryParse(parts[14], out lv)) st.FirstPaintMs = lv;
                        if (long.TryParse(parts[15], out lv)) st.FcpMs = lv;
                        if (long.TryParse(parts[16], out lv)) st.ResponseEndMs = lv;
                        if (long.TryParse(parts[17], out lv)) st.DclMs = lv;
                        if (long.TryParse(parts[18], out lv)) st.LoadMs = lv;
                        if (parts.Length > 19) { if (int.TryParse(parts[19], out v)) st.FontsReady = v; }
                        if (parts.Length > 20) { if (int.TryParse(parts[20], out v)) st.PluginsSettled = v; }
                        if (parts.Length > 21) st.VisualSig = parts[21];
                    }
                    st.Ok = true;
                    try { sock.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).Wait(800); } catch { }
                }
            }
            catch (Exception ex) { st.Error = ex.GetType().Name + ": " + ex.Message; }
            return st;
        }

        // 通用只读求值：用于取回 renderer 启动埋点（不改变页面状态）。
        public static string Eval(int port, string expr, out string err)
        {
            err = "";
            bool alive;
            string wsUrl = FirstDshWs(port, out alive);
            if (wsUrl.Length == 0) { err = alive ? "no dsh-app target" : "debug port refused"; return ""; }
            string payload = "{\"id\":2,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":" + JQ(expr) + ",\"returnByValue\":true}}";
            try
            {
                using (var sock = new ClientWebSocket())
                {
                    sock.Options.Proxy = null;
                    var cts = new CancellationTokenSource(9000);
                    var ct = cts.Token;
                    if (!sock.ConnectAsync(new Uri(wsUrl), ct).Wait(5000)) { err = "connect timeout"; return ""; }
                    var buf = Encoding.UTF8.GetBytes(payload);
                    if (!sock.SendAsync(new ArraySegment<byte>(buf), WebSocketMessageType.Text, true, ct).Wait(4000))
                    { err = "send timeout"; return ""; }
                    var recv = new byte[65536];
                    var sb = new StringBuilder();
                    while (true)
                    {
                        var t = sock.ReceiveAsync(new ArraySegment<byte>(recv), ct);
                        if (!t.Wait(7000)) { err = "recv timeout"; return ""; }
                        sb.Append(Encoding.UTF8.GetString(recv, 0, t.Result.Count));
                        if (t.Result.EndOfMessage) break;
                        if (sb.Length > 1048576) { err = "response too large"; return ""; }
                    }
                    string text = sb.ToString();
                    int vo = text.IndexOf("\"value\":\"", StringComparison.Ordinal);
                    if (vo < 0) { err = "no value"; return ""; }
                    int endPos;
                    string val = Unescape(text, vo + 9, out endPos);
                    try { sock.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).Wait(800); } catch { }
                    return val;
                }
            }
            catch (Exception ex) { err = ex.GetType().Name + ": " + ex.Message; return ""; }
        }
    }

    internal static class Procs
    {
        public static string DshName()
        {
            return Cfg.DshExe != null ? Path.GetFileNameWithoutExtension(Cfg.DshExe) : "DeepSeek Harness";
        }

        public static void KillDsh()
        {
            var targets = new List<Process>();
            foreach (var p in Process.GetProcessesByName(DshName()))
            {
                bool hit = false;
                try
                {
                    string path = "";
                    try { path = p.MainModule != null ? p.MainModule.FileName : ""; } catch { path = ""; }
                    if (path.Length > 0 && Cfg.DshExe != null &&
                        string.Equals(path, Cfg.DshExe, StringComparison.OrdinalIgnoreCase)) hit = true;
                    else if (path.Length == 0 && Cfg.DshExe != null)
                    {
                        string dir = Path.GetDirectoryName(Cfg.DshExe);
                        if (dir != null && string.Equals(p.ProcessName, Path.GetFileNameWithoutExtension(Cfg.DshExe), StringComparison.OrdinalIgnoreCase)) hit = true;
                    }
                }
                catch { }
                if (hit) targets.Add(p);
                else { try { p.Dispose(); } catch { } }
            }
            foreach (var p in targets)
            {
                try { p.Kill(); } catch { }
            }
            int waited = 0;
            while (waited < 6000)
            {
                bool alive = false;
                foreach (var p in targets)
                {
                    try { if (!p.HasExited) { alive = true; break; } } catch { }
                }
                if (!alive) break;
                Thread.Sleep(200); waited += 200;
            }
            foreach (var p in targets) { try { p.Dispose(); } catch { } }
        }

        public static int CountDsh()
        {
            int n = 0;
            foreach (var p in Process.GetProcessesByName(DshName()))
            {
                try
                {
                    string path = "";
                    try { path = p.MainModule != null ? p.MainModule.FileName : ""; } catch { path = ""; }
                    if (path.Length > 0 && Cfg.DshExe != null &&
                        string.Equals(path, Cfg.DshExe, StringComparison.OrdinalIgnoreCase)) n++;
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            return n;
        }

        public static Process FindHost()
        {
            foreach (var p in Process.GetProcessesByName(DshName()))
            {
                try
                {
                    string path = "";
                    try { path = p.MainModule != null ? p.MainModule.FileName : ""; } catch { path = ""; }
                    if (path.Length > 0 && Cfg.DshExe != null &&
                        string.Equals(path, Cfg.DshExe, StringComparison.OrdinalIgnoreCase) &&
                        p.MainWindowHandle != IntPtr.Zero)
                        return p;
                }
                catch { }
            }
            return null;
        }

        public static List<string> TriedPaths = new List<string>();

        // ---------------- DSH 定位 ----------------
        // 五级候选链，按「证据强度」排序：环境变量 > ini 记忆 > 运行中的进程 > 卸载表 >
        // 开始菜单快捷方式 > 默认候选（含所有固定盘）。任何一级命中都写回 ini，
        // 这样「这次能找到、下次找不到」不会复现 —— 那正是用户报的 bug 的根因。
        public static readonly string[] DshExeNames = new string[] { "DeepSeek Harness.exe", "deepseek-harness.exe" };
        static string _memorized;   // 本进程内已验证过的路径，避免一次启动里反复扫

        // 把一个「文件路径或目录」归一成确定存在的 exe 路径；认不出就返回 null
        public static string Hit(string p)
        {
            try
            {
                if (p == null) return null;
                p = p.Trim().Trim('"');
                if (p.Length == 0) return null;
                if (File.Exists(p))
                {
                    foreach (string nm in DshExeNames)
                        if (string.Equals(Path.GetFileName(p), nm, StringComparison.OrdinalIgnoreCase)) return p;
                    return null;   // 是 exe 但不是 DSH，别乱认
                }
                if (Directory.Exists(p))
                {
                    foreach (string nm in DshExeNames)
                    {
                        string c = Path.Combine(p, nm);
                        if (File.Exists(c)) return c;
                    }
                }
            }
            catch { }
            return null;
        }

        // 命中即记账：写进 TriedPaths 供日志、写回 ini 供下次直接用
        static string Remember(string path, string how)
        {
            TriedPaths.Add("命中（" + how + "）：" + path);
            _memorized = path;
            try
            {
                string old = Ini.Get("dsh_exe", "");
                if (!string.Equals(old, path, StringComparison.OrdinalIgnoreCase))
                {
                    Ini.Set("dsh_exe", path);
                    Log.W("已把 DSH 路径写入 launcher.ini，下次直接用", Log.KindDim);
                }
            }
            catch { }
            return path;
        }

        // 正在运行的 DSH —— 最强证据，它就在那儿跑着
        static string FromProcess()
        {
            foreach (string nm in new string[] { "DeepSeek Harness", "deepseek-harness" })
            {
                Process[] ps;
                try { ps = Process.GetProcessesByName(nm); } catch { continue; }
                foreach (var p in ps)
                {
                    try
                    {
                        string path = "";
                        try { path = p.MainModule != null ? p.MainModule.FileName : ""; } catch { path = ""; }
                        string h = Hit(path);
                        if (h != null) return h;
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            return null;
        }

        // 卸载表：装到 D 盘、自定义目录的用户只能靠这条找回来
        static string FromRegistry()
        {
            string[] roots = new string[]
            {
                @"Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall",
                @"Software\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall"
            };
            foreach (Microsoft.Win32.RegistryKey hive in new Microsoft.Win32.RegistryKey[]
                     { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                foreach (string sub in roots)
                {
                    Microsoft.Win32.RegistryKey k = null;
                    try { k = hive.OpenSubKey(sub); } catch { k = null; }
                    if (k == null) continue;
                    string[] names = null;
                    try { names = k.GetSubKeyNames(); } catch { }
                    if (names != null)
                    {
                        foreach (string name in names)
                        {
                            Microsoft.Win32.RegistryKey e = null;
                            try
                            {
                                e = k.OpenSubKey(name);
                                if (e == null) continue;
                                string disp = e.GetValue("DisplayName") as string;
                                if (disp == null) continue;
                                if (disp.IndexOf("DeepSeek", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                if (disp.IndexOf("Harness", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                string loc = e.GetValue("InstallLocation") as string;
                                string h = Hit(loc);
                                if (h != null) return h;
                                // DisplayIcon 形如 "C:\\path\\app.exe,0"
                                string ico = e.GetValue("DisplayIcon") as string;
                                if (ico != null)
                                {
                                    int comma = ico.LastIndexOf(',');
                                    if (comma > 0) ico = ico.Substring(0, comma);
                                    h = Hit(ico);
                                    if (h != null) return h;
                                }
                            }
                            catch { }
                            finally { try { if (e != null) e.Close(); } catch { } }
                        }
                    }
                    try { k.Close(); } catch { }
                }
            }
            return null;
        }

        // 开始菜单快捷方式：安装器一定会在那里放一个，.lnk 里存着真实目标
        static string FromStartMenu()
        {
            var dirs = new List<string>();
            try { dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.Programs)); } catch { }
            try { dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)); } catch { }
            Type shellType = null;
            try { shellType = Type.GetTypeFromProgID("WScript.Shell"); } catch { }
            if (shellType == null) return null;
            foreach (string d in dirs)
            {
                if (d == null || d.Length == 0 || !Directory.Exists(d)) continue;
                string[] lnks = null;
                try { lnks = Directory.GetFiles(d, "*.lnk", SearchOption.AllDirectories); } catch { }
                if (lnks == null) continue;
                foreach (string lnk in lnks)
                {
                    try
                    {
                        string baseName = Path.GetFileNameWithoutExtension(lnk);
                        if (baseName.IndexOf("DeepSeek", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        object sh = Activator.CreateInstance(shellType);
                        object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                        string target = shellType.InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null) as string;
                        string h = Hit(target);
                        if (h != null) return h;
                    }
                    catch { }
                }
            }
            return null;
        }

        // 默认候选：C 盘常见位置 + 每个固定盘的常见目录（不递归扫盘，只探有限深度）
        static string FromCandidates()
        {
            var cands = new List<string>();
            try
            {
                string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                cands.Add(Path.Combine(la, "Programs", "DeepSeek Harness"));
                cands.Add(Path.Combine(la, "Programs", "deepseek-harness"));
                cands.Add(Path.Combine(la, "DeepSeek Harness"));
            }
            catch { }
            try { cands.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DeepSeek Harness")); } catch { }
            try { cands.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "DeepSeek Harness")); } catch { }

            var roots = new List<string>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try { if (d.DriveType != DriveType.Fixed || !d.IsReady) continue; } catch { continue; }
                    roots.Add(d.RootDirectory.FullName);
                }
            }
            catch { }
            string[] subs = new string[] { "Program Files", "Program Files (x86)", "Programs", "Apps", "Software", "DeepSeek Harness" };
            foreach (string root in roots)
            {
                foreach (string s in subs)
                {
                    try { cands.Add(Path.Combine(root, s, "DeepSeek Harness")); } catch { }
                }
            }

            foreach (string c in cands)
            {
                TriedPaths.Add("候选：" + c);
                string h = Hit(c);
                if (h != null) return h;
            }
            return null;
        }

        public static string ResolveDsh()
        {
            TriedPaths.Clear();

            // 0) 本进程内已确认过的路径
            if (_memorized != null)
            {
                try { if (File.Exists(_memorized)) return _memorized; } catch { }
                _memorized = null;
            }

            // 1) 环境变量（便携版 / 绿色版用户自己指定）
            string env = "";
            try { env = Environment.GetEnvironmentVariable("DSH_EXE") ?? ""; } catch { }
            if (env.Length > 0)
            {
                string h = Hit(env);
                if (h != null) return Remember(h, "环境变量 DSH_EXE");
                TriedPaths.Add("环境变量 DSH_EXE 无效：" + env);
            }

            // 2) ini 记忆（先校验；失效就往下找，不能因为记错了就整条链断掉）
            string custom = "";
            try { custom = Ini.Get("dsh_exe", ""); } catch { }
            if (custom.Length > 0)
            {
                string h = Hit(custom);
                if (h != null) return h;
                TriedPaths.Add("ini 记录已失效：" + custom);
                Log.W("launcher.ini 里记的 DSH 路径已不存在，重新查找：" + custom, Log.KindDim);
            }

            // 3) 正在运行的进程
            string running = FromProcess();
            if (running != null) return Remember(running, "运行中的进程");

            // 4) 卸载表 InstallLocation / DisplayIcon
            string reg = FromRegistry();
            if (reg != null) return Remember(reg, "卸载表");

            // 5) 开始菜单快捷方式
            string lnk = FromStartMenu();
            if (lnk != null) return Remember(lnk, "开始菜单快捷方式");

            // 6) 默认候选（含所有固定盘）
            string cand = FromCandidates();
            if (cand != null) return Remember(cand, "默认位置");

            return null;
        }

        public static string ResolveNode()
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string d in pathEnv.Split(';'))
            {
                if (d.Trim().Length == 0) continue;
                try
                {
                    string c = Path.Combine(d.Trim(), "node.exe");
                    if (File.Exists(c)) return c;
                }
                catch { }
            }
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string alt = Path.Combine(la, "Programs", "nodejs", "node.exe");
            try { if (File.Exists(alt)) return alt; } catch { }
            string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
            try { if (File.Exists(pf)) return pf; } catch { }
            return null;
        }

        public static List<int> GuardPids()
        {
            var r = new List<int>();
            // wmic 在 Windows 11 24H2 起已移除，改为一次 CIM 查询拿全部 node 的命令行
            try
            {
                using (var q = new System.Management.ManagementObjectSearcher(
                    "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'node.exe'"))
                using (var col = q.Get())
                {
                    foreach (System.Management.ManagementObject mo in col)
                    {
                        try
                        {
                            object c = mo["CommandLine"];
                            if (c == null) continue;
                            string cs = c.ToString();
                            if (cs.IndexOf("mem-guard.mjs", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            // 只匹配当前 profile 的看门狗：并行测试多个 DSH 实例时不会误杀别人的看门狗
                            if (!string.IsNullOrEmpty(Cfg.ProfileDir) &&
                                cs.IndexOf(Cfg.ProfileDir, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            object id = mo["ProcessId"];
                            if (id == null) continue;
                            int v;
                            if (int.TryParse(id.ToString(), out v)) r.Add(v);
                        }
                        finally { try { mo.Dispose(); } catch { } }
                    }
                }
                return r;
            }
            catch { }
            foreach (var p in Process.GetProcessesByName("node"))
            {
                try
                {
                    string cmd = GetCmd(p.Id);
                    if (cmd != null && cmd.IndexOf("mem-guard.mjs", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        (string.IsNullOrEmpty(Cfg.ProfileDir) || cmd.IndexOf(Cfg.ProfileDir, StringComparison.OrdinalIgnoreCase) >= 0)) r.Add(p.Id);
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            return r;
        }

        public static void KillGuard()
        {
            foreach (int pid in GuardPids())
            {
                try
                {
                    using (var p = Process.GetProcessById(pid)) { p.Kill(); }
                }
                catch { }
            }
        }

        public static string GetCmd(int pid)
        {
            try
            {
                using (var q = new System.Management.ManagementObjectSearcher(
                    "SELECT CommandLine FROM Win32_Process WHERE ProcessId = " + pid))
                using (var col = q.Get())
                {
                    foreach (System.Management.ManagementObject mo in col)
                    {
                        try
                        {
                            object v = mo["CommandLine"];
                            if (v != null) return v.ToString();
                        }
                        finally { try { mo.Dispose(); } catch { } }
                    }
                }
            }
            catch { }
            return null;
        }

        public static int FindGuardPid(int exclude)
        {
            foreach (int pid in GuardPids())
            {
                if (pid != exclude) return pid;
            }
            return 0;
        }
    }

    internal static class Dpi
    {
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr v);
        [DllImport("shcore.dll")] static extern int SetProcessDpiAwareness(int v);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr hdc, int idx);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr hdc);

        public static void Enable()
        {
            try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch { }
            try { if (SetProcessDpiAwareness(2) == 0) return; } catch { }
            try { SetProcessDPIAware(); } catch { }
        }

        // 构造窗体时句柄还没建，CreateGraphics().DpiX 拿不到真实 DPI（会返回 96），
        // 导致 125%/150% 缩放下文字放大而控件不放大 → 截断溢出。这里按系统 DPI 取缩放。
        public static float Scale(IntPtr hwnd)
        {
            try { uint dpi = GetDpiForWindow(hwnd); if (dpi >= 96) return dpi / 96f; } catch { }
            try { uint dpi = GetDpiForSystem(); if (dpi >= 96) return dpi / 96f; } catch { }
            try
            {
                IntPtr dc = GetDC(IntPtr.Zero);
                if (dc != IntPtr.Zero)
                {
                    int dpi = GetDeviceCaps(dc, 88);
                    ReleaseDC(IntPtr.Zero, dc);
                    if (dpi >= 96) return dpi / 96f;
                }
            }
            catch { }
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) { float s = g.DpiX / 96f; if (s >= 1f && s > 0f) return s; } } catch { }
            return 1f;
        }

        public static float Scale() { return Scale(IntPtr.Zero); }
        public static string DebugInfo() { try { return GetDpiForSystem() + "/" + GetDpiForWindow(IntPtr.Zero) + "/" + GetDeviceCaps(GetDC(IntPtr.Zero), 88); } catch (Exception e) { return "err:" + e.GetType().Name + ":" + e.Message; } }
    }

    internal static class Ui
    {
        public static readonly Color Page = Color.FromArgb(0xFF, 0xFF, 0xFF);
        public static readonly Color Hair = Color.FromArgb(0xE2, 0xE7, 0xEE);
        public static readonly Color LogBg = Color.FromArgb(0xF9, 0xFB, 0xFD);
        public static readonly Color Ink = Color.FromArgb(0x1A, 0x22, 0x33);
        public static readonly Color Sub = Color.FromArgb(0x8A, 0x94, 0xA6);
        public static readonly Color Green = Color.FromArgb(0x16, 0x9E, 0x70);
        public static readonly Color Blue = Color.FromArgb(0x25, 0x6F, 0xEB);
        public static readonly Color Red = Color.FromArgb(0xC6, 0x3C, 0x34);
        public static readonly Color Grey = Color.FromArgb(0x3A, 0x48, 0x5E);
        public static readonly Color BtnBorder = Color.FromArgb(0xD2, 0xDB, 0xE7);
        public static readonly Color RedBorder = Color.FromArgb(0xEC, 0xB2, 0xAC);
        public static readonly Color Ghost = Color.FromArgb(0xCE, 0xD5, 0xE0);
        public static readonly Color BlueSoft = Color.FromArgb(0xEE, 0xF4, 0xFE);
        public static readonly Color HoverBg = Color.FromArgb(0xF5, 0xF8, 0xFC);
        public static readonly Color PressBg = Color.FromArgb(0xEB, 0xF1, 0xF9);
    }

    internal sealed class LauncherForm : Form
    {
        readonly float sc;
        readonly Label lblStateV;
        readonly Label lblTimeV;
        readonly Label lblProcV;
        readonly Label lblWaiting;
        readonly RichTextBox boxLog;
        readonly Button btnStart;
        readonly Button btnKill;
        readonly Button btnRestart;
        readonly Button btnSkin;
        readonly Button btnCheck;
        readonly Label lblUpd;
        volatile bool checking;
        readonly PictureBox icoBox;
        readonly MascotBox mascot;
        string skinNow = "deepy";
        // 吉祥物默认位置：日志区右下角（客户区坐标；pnlLog 在 19,128，面板内 663,146 → 682,274）
        // 坐标用 nx / ny —— 换父级后旧版的 mx / my 是面板相对值，换个键名让它自然失效回默认位
        const int MascotDefX = 682;
        const int MascotDefY = 274;
        readonly System.Windows.Forms.Timer tick;
        volatile bool busy;
        static int launchGen;
        DateTime startedAt = DateTime.MinValue;
        Process spawnedHost;
        Process guardProc;
        // app.asar 接管后秒退时，回退归档并重跑一次（第二次不接管）。
        bool retryNoTakeover;
        // 看门狗被拉起时用的端口。启动流程可能用 DevToolsActivePort 纠正 Cfg.CdpPort，
        // 纠正后必须让看门狗跟上，否则它一直盯旧端口，一路空转到 idle 自退。
        int guardPort;
        bool guardStarted;   // 看门狗延后就绪后再挂，避免冷启动头几秒抢 CPU / 触发强制回收
        volatile bool prewarmRunning;
        bool anyLog;

        int P(double v) { int r = (int)Math.Round(v * sc); return r < 1 && v > 0 ? 1 : r; }
        // WinForms AutoSize Label 的文本起点比 Location.X 右偏约 3 逻辑像素，按实测值补偿
        int L(double v) { return P(v) - P(2.7); }

        public LauncherForm()
        {
            Cfg.Init();
            Ini.File = Path.Combine(Cfg.ExeDir, "launcher.ini");
            skinNow = string.Equals(Ini.Get("mascot", "deepy"), "clawd", StringComparison.OrdinalIgnoreCase) ? "clawd" : "deepy";
            sc = Dpi.Scale();
            if (sc <= 0f) sc = 1f;

#if PURE_BUILD
            Text = "DSH启动器 " + Cfg.Ver;
#else
            Text = "DSH启动器-教程版 " + Cfg.Ver;
#endif
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(P(860), P(480));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Ui.Page;
            Font = new Font("Microsoft YaHei UI", 10f);
            DoubleBuffered = true;
            var appIco = Mascot.IconOf(skinNow, new Size(32, 32));
            if (appIco != null) Icon = appIco;
            else { try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { } }

            icoBox = new PictureBox();
            icoBox.Location = new Point(P(17), P(13.5));
            icoBox.Size = new Size(P(24), P(24));
            icoBox.SizeMode = PictureBoxSizeMode.Zoom;
            icoBox.BackColor = Color.Transparent;
            try { icoBox.Image = Mascot.IcoBitmap(skinNow, 128); }
            catch { }
            Controls.Add(icoBox);

            var title = new Label();
            title.AutoSize = true;
            title.Text = "DSH 启动器";
            title.ForeColor = Ui.Ink;
            title.BackColor = Color.Transparent;
            title.Font = new Font("Microsoft YaHei UI", 14f);
            title.Location = new Point(L(54) + P(0.7), P(19));
            Controls.Add(title);

            lblStateV = MakeCell("状态", "待机", 20);
            lblTimeV = MakeCell("用时", "—", 178);
            lblProcV = MakeCell("DSH 进程", "0", 330);

            var pnlLog = new Panel();
            pnlLog.Location = new Point(P(19), P(128));
            pnlLog.Size = new Size(P(821), P(300));
            pnlLog.BackColor = Ui.LogBg;
            pnlLog.Paint += (o, e) =>
            {
                using (var pen = new Pen(Ui.Hair))
                    e.Graphics.DrawRectangle(pen, 0, 0, pnlLog.Width - 1, pnlLog.Height - 1);
            };

            boxLog = new RichTextBox();
            boxLog.Dock = DockStyle.Fill;
            boxLog.BorderStyle = BorderStyle.None;
            boxLog.ReadOnly = true;
            boxLog.BackColor = Ui.LogBg;
            boxLog.ForeColor = Ui.Ink;
            boxLog.Font = new Font("Consolas", 9f);
            boxLog.WordWrap = true;
            boxLog.DetectUrls = false;
            boxLog.ScrollBars = RichTextBoxScrollBars.Vertical;
            // 右侧留出吉祥物卡片的宽度，日志正文不钻到卡片底下
            pnlLog.Padding = new Padding(P(9), P(7), P(154), P(6));
            pnlLog.Controls.Add(boxLog);

            lblWaiting = new Label();
            lblWaiting.AutoSize = true;
            lblWaiting.Text = "等待运行";
            lblWaiting.ForeColor = Ui.Ghost;
            lblWaiting.BackColor = Ui.LogBg;
            lblWaiting.Font = new Font("Microsoft YaHei UI", 22f);
            lblWaiting.Location = new Point(L(16), P(133));
            pnlLog.Controls.Add(lblWaiting);
            lblWaiting.BringToFront();

            Controls.Add(pnlLog);

            mascot = new MascotBox(sc, skinNow);
            mascot.Location = MascotPos();
            // 挂在窗体上而不是日志面板上：整个客户区都能拖。形状由 Region 贴着剪影走，
            // 所以不再需要「父级底色 = 面板底色」这个条件，透明照样成立。
            Controls.Add(mascot);
            mascot.BringToFront();
            mascot.SkinChanged += OnSkinChanged;
            mascot.Moved += OnMascotMoved;

            btnStart = new Button();
            btnStart.Text = "启动";
            btnStart.Location = new Point(P(20), P(438));
            btnStart.Size = new Size(P(81), P(24));
            btnStart.FlatStyle = FlatStyle.Flat;
            btnStart.FlatAppearance.BorderSize = 0;
            btnStart.FlatAppearance.MouseOverBackColor = Color.FromArgb(0x1F, 0x63, 0xD6);
            btnStart.FlatAppearance.MouseDownBackColor = Color.FromArgb(0x1A, 0x55, 0xBB);
            btnStart.BackColor = Ui.Blue;
            btnStart.ForeColor = Color.White;
            btnStart.Font = new Font("Microsoft YaHei UI", 10f);
            btnStart.Cursor = Cursors.Hand;
            btnStart.Click += OnStart;
            Controls.Add(btnStart);

            btnKill = new Button();
            btnKill.Text = "结束进程";
            btnKill.Location = new Point(P(762), P(438));
            btnKill.Size = new Size(P(78), P(24));
            btnKill.FlatStyle = FlatStyle.Flat;
            btnKill.FlatAppearance.BorderSize = 1;
            btnKill.FlatAppearance.BorderColor = Ui.RedBorder;
            btnKill.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xFD, 0xF3, 0xF2);
            btnKill.FlatAppearance.MouseDownBackColor = Color.FromArgb(0xFA, 0xE6, 0xE4);
            btnKill.BackColor = Ui.Page;
            btnKill.ForeColor = Ui.Red;
            btnKill.Font = new Font("Microsoft YaHei UI", 10f);
            btnKill.Cursor = Cursors.Hand;
            btnKill.Click += OnKill;
            Controls.Add(btnKill);
            btnRestart = Ghost("重启", PURE_X(110, 456), P(438), P(60), P(24));
            btnRestart.Click += OnRestart;
            Controls.Add(btnRestart);

            btnSkin = Ghost("换形象", PURE_X(180, 110), P(438), P(74), P(24));
            btnSkin.Click += (o, e) => { skinNow = skinNow == "clawd" ? "deepy" : "clawd"; ApplySkinEverywhere(skinNow, true); };
            Controls.Add(btnSkin);

            btnCheck = Ghost("检查更新", P(190), P(438), P(86), P(24));
            btnCheck.Click += (o, e) => { BeginCheckUpdate(false); };
            Controls.Add(btnCheck);

            // v5.3：随时手动打开 deepy 感谢页
            var btnThanks = Ghost("感谢页", P(284), P(438), P(72), P(24));
#if !PURE_BUILD
            btnThanks.Click += (o, e) => { WelcomeForm.TryShow(this, true); };
            Controls.Add(btnThanks);

            // v5.7.1-tut：内嵌 7 步安装/适配教程 + 安装包导出
            var btnTutorial = Ghost("修电脑教程", P(364), P(438), P(86), P(24));
            btnTutorial.Click += (o, e) => { TutorialForm.ShowSingleton(this); };
            Controls.Add(btnTutorial);

            // 免费远程操作服务：匿名排队，排到后提醒，60 秒不响应自动跳过
            var btnQueue = Ghost("远程排队", P(458), P(438), P(86), P(24));
            btnQueue.Click += (o, e) => { QueueForm.ShowSingleton(this); };
            Controls.Add(btnQueue);
#endif

            // 关于页：启动器重要性原文 + QQ 群二维码
            var btnAbout = Ghost("关于", PURE_X(264, 552), P(438), P(60), P(24));
            btnAbout.Click += (o, e) => { AboutForm.ShowSingleton(this); };
            Controls.Add(btnAbout);

            lblUpd = new Label();
            lblUpd.AutoSize = true;
            lblUpd.Text = "";
            lblUpd.ForeColor = Ui.Sub;
            lblUpd.BackColor = Color.Transparent;
            lblUpd.Font = new Font("Microsoft YaHei UI", 9f);
            lblUpd.Location = new Point(L(558), P(441.5));
            Controls.Add(lblUpd);

            // 底部按钮按实际字体测量宽高，避免系统文本放大 / 字体回退 / 高 DPI 下文字被裁切
            Button[] rowBtns = new Button[] { btnStart, btnRestart, btnSkin, btnCheck, btnAbout };
#if !PURE_BUILD
            rowBtns = new Button[] { btnStart, btnRestart, btnSkin, btnCheck, btnThanks, btnTutorial, btnQueue, btnAbout };
#endif
            int rowBottom = ClientSize.Height - P(12);
            int cx = P(20);
            int maxH = P(24);
            for (int i = 0; i < rowBtns.Length; i++)
            {
                Button b = rowBtns[i];
                Size need = TextRenderer.MeasureText(b.Text, b.Font, new Size(4096, 4096), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                int bw = Math.Max(P(60), need.Width + P(22));
                int bh = Math.Max(P(24), need.Height + P(6));
                b.Location = new Point(cx, rowBottom - bh);
                b.Size = new Size(bw, bh);
                cx += bw + P(8);
                if (bh > maxH) maxH = bh;
            }
            Size killNeed = TextRenderer.MeasureText(btnKill.Text, btnKill.Font, new Size(4096, 4096), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            int kw = Math.Max(P(78), killNeed.Width + P(22));
            int kh = Math.Max(P(24), killNeed.Height + P(6));
            btnKill.Size = new Size(kw, kh);
            btnKill.Location = new Point(ClientSize.Width - P(20) - kw, rowBottom - kh);
            lblUpd.Location = new Point(cx + P(8), rowBottom - lblUpd.PreferredHeight - (maxH - lblUpd.PreferredHeight) / 2);

            Paint += (o, e) =>
            {
                using (var pen = new Pen(Ui.Hair))
                {
                    e.Graphics.DrawLine(pen, 0, P(56), ClientSize.Width, P(56));
                    e.Graphics.DrawLine(pen, 0, P(117.3), ClientSize.Width, P(117.3));
                    e.Graphics.DrawLine(pen, P(158.7), P(70.7), P(158.7), P(108));
                    e.Graphics.DrawLine(pen, P(312), P(70.7), P(312), P(108));
                }
            };

            Log.Line += OnLog;
            tick = new System.Windows.Forms.Timer();
            tick.Interval = 1500;
            tick.Tick += (o, e) => { RefreshProcs(); if (busy && startedAt > DateTime.MinValue) UpdateElapsed(); };
            tick.Start();

            PeerWindows.AttachMain(this);

            FormClosing += (o, e) =>
            {
                Ini.Set("mascot", skinNow);
                if (!busy) return;
                var r = MessageBox.Show(this,
                    "启动流程还在进行中，确定关闭窗口吗？" + Environment.NewLine + Environment.NewLine +
                    "关闭窗口不会结束 DSH，它会在后台继续启动。",
                    "DSH启动器", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) e.Cancel = true;
            };

#if PURE_BUILD
            Log.W("DSH启动器 " + Cfg.Ver + " 就绪（纯净版 · 无教程与远程模块，作者 Fancy）", Log.KindDim);
#else
            Log.W("DSH启动器-教程版 " + Cfg.Ver + " 就绪（作者 Fancy）", Log.KindDim);
#endif
            Log.W("profile 目录：" + Cfg.ProfileDir, Log.KindDim);
            Log.W("日志文件：" + Cfg.LogFile, Log.KindDim);
            SelfCheck();
            int lastFail = Updater.LastFail();
            if (lastFail == 1) Log.W("上次更新替换失败：旧程序改名失败（可能没有写权限或被占用），当前仍是旧版本", Log.KindBad);
            else if (lastFail == 2) Log.W("上次更新替换失败：新包就位失败，已把旧程序还原并重新拉起，当前仍是旧版本", Log.KindBad);
            else if (lastFail == 3) Log.W("上次更新：新程序拉起失败，已把旧程序还原，当前仍是旧版本", Log.KindBad);
            if (lastFail != 0) Updater.CleanFail();
            CleanLegacyDefenderIni();
            Log.W("点击「启动」开始", Log.KindDim);
            Shown += (o, e) =>
            {
                if (Program.AutoLaunch)
                {
                    BeginInvoke(new Action(() => { OnStart(null, EventArgs.Empty); }));
                    return;
                }
                TryStartPrewarmSoon();
                Task.Run(() =>
                {
                    // 开机先把 DSH 定位一遍：命中就写日志并记进 ini，
                    // 用户点「启动」时不必再等一次全盘候选扫描，也能立刻看出启动器认到了哪个路径。
                    try
                    {
                        if (Cfg.DshExe == null)
                        {
                            string hit = Procs.ResolveDsh();
                            if (hit != null)
                            {
                                Cfg.DshExe = hit;
                                Log.W("已定位 DSH：" + hit, Log.KindGood);
                            }
                            else
                            {
                                Log.W("这一轮没找到 DeepSeek Harness.exe，点「启动」时会再找一次并给出选择框", Log.KindDim);
                                foreach (string t in Procs.TriedPaths) Log.W("  " + t, Log.KindDim);
                            }
                        }
                    }
                    catch { }
                });
                Task.Run(() => { RefreshProcs(); });
                TryStartPrewarmSoon();
                BeginCheckUpdate(true);      // 启动时静默查一次，有新版本才弹窗（按当前版本身份选清单）
#if !PURE_BUILD
                // v5.0：首次启动弹一次固定 deepy 感谢页，非模态、不阻断核心流程
                WelcomeForm.TryShow(this);
#endif
                // 启动后检测是否固定到任务栏，未固定则询问（可勾选以后不再提醒）
                TaskbarPinForm.TryShow(this);
            };
        }

#if PURE_BUILD
        static int PURE_X(int pureX, int fullX) { return pureX; }
#else
        static int PURE_X(int pureX, int fullX) { return fullX; }
#endif

        Button Ghost(string text, int x, int y, int w, int h)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(w, h);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Ui.BtnBorder;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xF5, 0xF8, 0xFC);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(0xEB, 0xF1, 0xF9);
            b.BackColor = Ui.Page;
            b.ForeColor = Ui.Grey;
            b.Font = new Font("Microsoft YaHei UI", 10f);
            b.Cursor = Cursors.Hand;
            return b;
        }

        // 三处一起换：窗口标题栏 / 窗口内小图 / 卡内与挂件里的形象
        void ApplySkinEverywhere(string skin, bool persist)
        {
            skinNow = skin;
            if (persist) Ini.Set("mascot", skin);
            if (mascot.Skin != skin) mascot.Apply(skin, false);
            try
            {
                var ic = Mascot.IconOf(skin, new Size(32, 32));
                if (ic != null) Icon = ic;          // 同时换标题栏与任务栏
            }
            catch { }
            try
            {
                var bmp = Mascot.IcoBitmap(skin, 128);
                if (bmp == null) return;
                var old = icoBox.Image;
                icoBox.Image = bmp;
                if (old != null) old.Dispose();
            }
            catch { }
        }

        void OnSkinChanged(string skin)
        {
            ApplySkinEverywhere(skin, true);
        }

        // 吉祥物坐标：读 launcher.ini 的 mx / my，缺省或越界就回默认位（日志区右下角）
        // 上限按整个客户区算（860x480 逻辑像素减方框 148），可拖到窗口任意角落
        Point MascotPos()
        {
            // 注意：TryParse 失败会把 out 变量清成 0，所以必须用中间变量再接
            int x = MascotDefX, y = MascotDefY, v;
            if (int.TryParse(Ini.Get("nx", ""), out v)) x = v;
            if (int.TryParse(Ini.Get("ny", ""), out v)) y = v;
            int maxX = 860 - 148, maxY = 480 - 148;
            if (x < 0 || y < 0 || x > maxX || y > maxY) { x = MascotDefX; y = MascotDefY; }
            return new Point(P(x), P(y));
        }

        void OnMascotMoved()
        {
            Ini.Set("nx", ((int)Math.Round(mascot.Left / sc)).ToString());
            Ini.Set("ny", ((int)Math.Round(mascot.Top / sc)).ToString());
        }

        Label MakeCell(string cap, string val, double left)
        {
            var lc = new Label();
            lc.AutoSize = true;
            lc.Text = cap;
            lc.ForeColor = Ui.Sub;
            lc.BackColor = Color.Transparent;
            lc.Font = new Font("Microsoft YaHei UI", 10f);
            lc.Location = new Point(L(left), P(64));
            Controls.Add(lc);

            var lv = new Label();
            lv.AutoSize = true;
            lv.Text = val;
            lv.ForeColor = Ui.Ink;
            lv.BackColor = Color.Transparent;
            lv.Font = new Font("Microsoft YaHei UI", 20f);
            lv.Location = new Point(L(left), P(79.3));
            Controls.Add(lv);
            return lv;
        }
        void OnLog(string row, int kind)
        {
            if (boxLog.IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string, int>(OnLog), row, kind); } catch { }
                return;
            }
            if (!anyLog) { anyLog = true; lblWaiting.Visible = false; }
            Color c = Ui.Ink;
            if (kind == Log.KindGood) c = Ui.Green;
            else if (kind == Log.KindBad) c = Ui.Red;
            else if (kind == Log.KindDim) c = Ui.Sub;
            boxLog.SelectionStart = boxLog.TextLength;
            boxLog.SelectionLength = 0;
            boxLog.SelectionColor = c;
            boxLog.AppendText(row + Environment.NewLine);
            boxLog.SelectionStart = boxLog.TextLength;
            boxLog.ScrollToCaret();
        }

        void SetState(string s, Color? col)
        {
            if (InvokeRequired) { try { BeginInvoke(new Action<string, Color?>(SetState), s, col); } catch { } return; }
            lblStateV.Text = s;
            lblStateV.ForeColor = col.HasValue ? col.Value : Ui.Ink;
        }

        void UpdateElapsed()
        {
            if (startedAt == DateTime.MinValue) return;
            double sec = (DateTime.Now - startedAt).TotalSeconds;
            if (InvokeRequired) { try { BeginInvoke(new Action<double>(SetElapsed), sec); } catch { } return; }
            SetElapsed(sec);
        }

        void SetElapsed(double sec)
        {
            lblTimeV.Text = sec.ToString("0.0") + "s";
        }

        void RefreshProcs()
        {
            Task.Run(() =>
            {
                int n = 0;
                try { if (Cfg.DshExe == null) Cfg.DshExe = Procs.ResolveDsh(); if (Cfg.DshExe != null) n = Procs.CountDsh(); }
                catch { }
                if (lblProcV.IsDisposed) return;
                try
                {
                    BeginInvoke(new Action<int>(x =>
                    {
                        lblProcV.Text = x.ToString();
                        lblProcV.ForeColor = x > 0 ? Ui.Green : Ui.Sub;
                    }), n);
                }
                catch { }
            });
        }

        void OnKill(object sender, EventArgs e)
        {
            if (busy)
            {
                Log.W("启动流程进行中，先等它结束再操作", Log.KindBad);
                return;
            }
            var r = MessageBox.Show(this,
                "确定结束全部 DSH 进程？" + Environment.NewLine + Environment.NewLine +
                "宿主与所有 renderer / gpu / utility 进程都会被结束，未保存的会话内容会丢失。",
                "结束进程", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (r != DialogResult.Yes) return;

            busy = true;
            btnStart.Enabled = false;
            btnKill.Enabled = false;
            SetState("结束中", Ui.Red);
            Log.W("=== 开始结束 DSH 进程 ===", Log.KindBad);

            Task.Run(() =>
            {
                try
                {
                    if (Cfg.DshExe == null) Cfg.DshExe = Procs.ResolveDsh();
                    int before = Cfg.DshExe == null ? 0 : Procs.CountDsh();
                    Log.W("当前 DSH 进程数：" + before);
                    if (before == 0) Log.W("没有正在运行的 DSH 进程", Log.KindDim);
                    Procs.KillDsh();
                    Thread.Sleep(600);
                    int after = Cfg.DshExe == null ? 0 : Procs.CountDsh();
                    Log.W("结束完成，剩余 DSH 进程：" + after, after == 0 ? Log.KindGood : Log.KindBad);
                    Log.W("检查内存看门狗", Log.KindDim);
                    int gp = Procs.FindGuardPid(Process.GetCurrentProcess().Id);
                    if (gp > 0) { Log.W("结束看门狗 pid=" + gp); Procs.KillGuard(); Log.W("看门狗已结束", Log.KindGood); }
                    else Log.W("没有正在运行的看门狗", Log.KindDim);
                    SetState("待机", null);
                    startedAt = DateTime.MinValue;
                    if (!lblTimeV.IsDisposed) { try { BeginInvoke(new Action(() => { lblTimeV.Text = "—"; })); } catch { } }
                }
                catch (Exception ex) { Log.W("结束进程出错：" + ex.Message, Log.KindBad); }
                finally
                {
                    busy = false;
                    if (!btnStart.IsDisposed) { try { BeginInvoke(new Action(() => { btnStart.Enabled = true; btnKill.Enabled = true; btnRestart.Enabled = true; RefreshProcs(); })); } catch { } }
                }
            });
        }

        // ---------------- 检查更新 ----------------
        void SetUpd(string text, Color? col)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { try { BeginInvoke(new Action<string, Color?>(SetUpd), text, col); } catch { } return; }
            lblUpd.Text = text;
            lblUpd.ForeColor = col.HasValue ? col.Value : Ui.Sub;
        }

        void UiPost(Action a)
        {
            if (IsDisposed) return;
            try { BeginInvoke(a); } catch { }
        }

        // v5.9.48：杀软排除层写不进（非管理员）时，问一句要不要以管理员身份重试。
        // 必须在 UI 线程调用（DoLaunch 通过 Invoke 回到这里）；只回答「是 / 否」，提权动作由调用方做。
        bool AskElevateAvExclusion()
        {
            var r = MessageBox.Show(this,
                "要让杀软不扫描 DSH，需要往 Windows Defender 的排除项里写几条记录，但当前启动器不是以管理员身份运行的，写不进去。" + Environment.NewLine + Environment.NewLine +
                "点「是」会以管理员身份重试一次（Windows 会弹 UAC 确认框）；点「否」跳过排除、照常启动。",
                "杀软排除 · 需要管理员权限",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
            return r == DialogResult.Yes;
        }

        // v5.9.39 起：不再读写杀毒白名单、不弹 UAC、不查杀软 WMI、不弹放行提示框。
        // 加速只依赖「单归档 app.asar」本身，任何杀软都同样生效。
        void CleanLegacyDefenderIni()
        {
            try
            {
                string iniPath = Ini.File;
                if (string.IsNullOrEmpty(iniPath) || !File.Exists(iniPath)) return;
                string[] lines = File.ReadAllLines(iniPath);
                var keep = new List<string>();
                bool changed = false;
                foreach (string ln in lines)
                {
                    string t = (ln ?? "").TrimStart();
                    if (t.StartsWith("defender_excl_", StringComparison.OrdinalIgnoreCase)) { changed = true; continue; }
                    keep.Add(ln);
                }
                if (changed) File.WriteAllLines(iniPath, keep.ToArray(), new UTF8Encoding(false));
            }
            catch { }
        }

        // 闲时预合成：启动器空闲、DSH 未在运行、且合并开关开启时，后台提前把补丁合并进 app.asar。
        // 用户之后点「启动」时 3b 指纹直接命中，省掉首次合并的几秒。
        // 绝不阻塞 UI、绝不与启动抢锁：busy 或 DSH 一出现立即放弃/退出。
        void TryStartPrewarmSoon()
        {
            string p = Cfg.DshExe;
            if (p == null) { try { p = Ini.Get("dsh_exe", null); } catch { } }
            if (p == null || p.Length == 0) return;
            MaybePrewarmArchive(p);
        }

        void MaybePrewarmArchive(string dshPath)
        {
            if (prewarmRunning) return;
            if (!Takeover.Enabled || !Takeover.PrewarmEnabled) return;
            prewarmRunning = true;
            Task.Run(() =>
            {
                try
                {
                    Thread.Sleep(3000);   // 让开界面启动、自动定位与检查更新
                    if (busy || IsDisposed || dshPath == null) return;
                    if (Procs.CountDsh() > 0) return;   // DSH 已在运行：不能替换它正在用的 app.asar
                    string iniStampKey = Takeover.StampKeyFor(dshPath);
                    string iniVal = Ini.Get(iniStampKey, "");
                    string res = Takeover.ResourcesOf(dshPath);
                    if (res != null)
                    {
                        string appDir = Path.Combine(res, "app");
                        string arch = Path.Combine(res, "app.asar");
                        if (Directory.Exists(appDir) && File.Exists(arch))
                        {
                            string stamp = AsarArchive.ComputeAppStamp(appDir);
                            if (!string.IsNullOrEmpty(stamp) && iniVal.StartsWith(stamp + "|", StringComparison.Ordinal))
                                return;   // 已是最新，无事可做
                        }
                    }
                    Log.W("闲时预合成：趁 DSH 未运行，提前把补丁合并进 app.asar（点启动时零等待）", Log.KindDim);
                    if (busy || Procs.CountDsh() > 0) return;
                    string moved = Takeover.TakeOver(dshPath, true);
                    if (moved != null && File.Exists(moved))
                        Log.W("闲时预合成完成：补丁已同步进单归档 app.asar", Log.KindGood);
                }
                catch (Exception ex)
                {
                    Log.W("闲时预合成跳过：" + ex.Message, Log.KindDim);
                }
                finally { prewarmRunning = false; }
            });
        }

        // launcher.ini 的 check_update=0 可彻底关掉启动时的静默自查（隐私政策承诺的关闭选项）。
        // 手动点「检查更新」按钮不受这个开关影响 —— 那是用户明确发起的动作。
        static bool AutoCheckEnabled()
        {
            try
            {
                string v = Ini.Get("check_update", "1");
                return !(v == "0" || string.Equals(v, "off", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(v, "false", StringComparison.OrdinalIgnoreCase));
            }
            catch { return true; }
        }

        void BeginCheckUpdate(bool silent)
        {
            if (silent && !AutoCheckEnabled()) return;
            if (checking) return;
            checking = true;
            if (!btnCheck.IsDisposed) btnCheck.Enabled = false;
            SetUpd("检查中…", Ui.Sub);
            Updater.ResolveEdition();
            string targetLabel = Updater.EditionLabel(Updater.TargetKey);
            if (!silent) Log.W("=== 检查更新（当前=" + Updater.CurrentEditionLabel() + "，目标=" + targetLabel + "，app=" + Updater.TargetKey + "） ===", Log.KindDim);
            Task.Run(() =>
            {
                string st = null;
                UpdateInfo info = null;
                string detail = "";
                string err = null;
                try
                {
                    info = Updater.Check();
                    st = Updater.Status;
                    detail = Updater.Detail ?? "";
                }
                catch (Exception ex) { err = ex.Message; }
                finally
                {
                    checking = false;
                    if (!btnCheck.IsDisposed) { try { BeginInvoke(new Action(() => { btnCheck.Enabled = true; })); } catch { } }
                }
                // 走了备用地址就说一声：这类问题最怕「用户说连不上、我们查不出是哪一步」
                if (!string.IsNullOrEmpty(Updater.Via) && Updater.Via != Updater.ManifestUrl)
                    Log.W("清单经由备用地址取到：" + Updater.Via, Log.KindDim);
                if (st == "newer" && info != null)
                {
                    SetUpd("发现 " + info.Version, Ui.Blue);
                    Log.W(detail, Log.KindGood);
                    foreach (string s in info.Notes) Log.W("  · " + s, Log.KindDim);
                    UiPost(() => AskUpdate(info));
                    return;
                }
                if (err != null)
                {
                    SetUpd("检查失败", Ui.Red);
                    Log.W("检查更新出错：" + err, Log.KindBad);
                    return;
                }
                bool same = st == "same";
                bool config = st == "config";
                bool calm = same || config;
                SetUpd(same ? "已是最新" : (config ? "未配置更新源" : "检查失败"), calm ? Ui.Sub : Ui.Red);
                Log.W(detail, calm ? Log.KindDim : Log.KindBad);
                if (!silent) UiPost(() => MessageBox.Show(this, detail, "检查更新", MessageBoxButtons.OK,
                    calm ? MessageBoxIcon.Information : MessageBoxIcon.Warning));
            });
        }

        void AskUpdate(UpdateInfo info)
        {
            if (IsDisposed) return;
            var sb = new StringBuilder();
            string curLabel = Updater.CurrentEditionLabel();
            string newLabel = Updater.EditionLabel(info.AppKey);
            sb.Append("发现新版本 ").Append(info.Version)
              .Append("（当前 ").Append(Cfg.Ver).Append(" · ").Append(curLabel).Append("）").Append(Environment.NewLine);
            sb.Append("更新后版本：").Append(newLabel).Append(Environment.NewLine);
            sb.Append("安装包 ").Append(Updater.SizeText(info.Size));
            if (!string.IsNullOrEmpty(info.Published)) sb.Append("　发布 ").Append(info.Published);
            sb.Append(Environment.NewLine).Append(Environment.NewLine);
            if (info.Notes.Count > 0)
            {
                sb.Append("这次改了什么：").Append(Environment.NewLine);
                foreach (string s in info.Notes) sb.Append("· ").Append(s).Append(Environment.NewLine);
                sb.Append(Environment.NewLine);
            }
            sb.Append("下载后会先验签与校验哈希，再覆盖当前程序并自动重启。");
            var r = MessageBox.Show(this, sb.ToString(), "DSH启动器 更新",
                MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1);
            if (r != DialogResult.Yes) { Log.W("已跳过 " + info.Version, Log.KindDim); SetUpd("有新版本 " + info.Version, Ui.Blue); return; }
            BeginDownload(info);
        }

        void BeginDownload(UpdateInfo info)
        {
            if (busy) { Log.W("启动流程进行中，等它结束再更新", Log.KindBad); return; }
            busy = true;
            if (!btnStart.IsDisposed) { btnStart.Enabled = false; btnKill.Enabled = false; btnRestart.Enabled = false; btnCheck.Enabled = false; }
            SetUpd("下载中 0%", Ui.Blue);
            Log.W("开始下载 " + info.Version + "（" + Updater.SizeText(info.Size) + "）", Log.KindDim);
            Task.Run(() =>
            {
                string path = null;
                string err = null;
                int lastPct = -1;
                try
                {
                    path = Updater.Download(info, (done, total) =>
                    {
                        int pct = total > 0 ? (int)(done * 100 / total) : 0;
                        if (pct == lastPct) return;
                        lastPct = pct;
                        SetUpd("下载中 " + pct + "%", Ui.Blue);
                    }, null);
                }
                catch (Exception ex) { err = ex.Message; }
                if (path == null)
                {
                    SetUpd("下载失败", Ui.Red);
                    Log.W("下载失败：" + err, Log.KindBad);
                    busy = false;
                    UiPost(() =>
                    {
                        btnStart.Enabled = true; btnKill.Enabled = true; btnRestart.Enabled = true; btnCheck.Enabled = true;
                        MessageBox.Show(this, err, "更新失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    });
                    return;
                }
                Log.W("下载完成，sha256 与清单一致", Log.KindGood);
                SetUpd("待重启安装", Ui.Blue);
                string got = path;
                UiPost(() =>
                {
                    var r = MessageBox.Show(this,
                        "已下载 " + info.Version + " 并校验通过。" + Environment.NewLine + Environment.NewLine +
                        "现在关闭启动器、替换程序并重新打开？",
                        "更新就绪", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                    if (r != DialogResult.OK)
                    {
                        Log.W("已取消安装，安装包留在 " + got, Log.KindDim);
                        SetUpd("已下载，未安装", Ui.Sub);
                        busy = false;
                        btnStart.Enabled = true; btnKill.Enabled = true; btnCheck.Enabled = true;
                        return;
                    }
                    try
                    {
                        Ini.Set("mascot", skinNow);
                        // 把确认过的目标版本身份持久化：覆盖后新 exe 启动也知道自己是纯净版还是教程版
                        Updater.PersistInstalledKind(Updater.KindFromAppKey(info.AppKey));
                        Log.W("替换程序并重启：" + Cfg.ExeDir + "（目标版本：" + Updater.EditionLabel(info.AppKey) + "）", Log.KindDim);
                        Updater.InstallAndRestart(got, info.AppKey);
                        try { tick.Stop(); } catch { }
                        Environment.Exit(0);          // 必须立刻退出，否则 exe 被占用，新包挪不进来
                    }
                    catch (Exception ex)
                    {
                        Log.W("替换失败：" + ex.Message, Log.KindBad);
                        SetUpd("替换失败", Ui.Red);
                        busy = false;
                        btnStart.Enabled = true; btnKill.Enabled = true; btnCheck.Enabled = true;
                    }
                });
            });
        }

        void OnRestart(object sender, EventArgs e)
        {
            if (busy)
            {
                Log.W("上一次操作还在进行中", Log.KindBad);
                return;
            }
            var r = MessageBox.Show(this,
                "重启 DSH？" + Environment.NewLine + Environment.NewLine +
                "会结束当前全部 DSH 进程再重新启动，未保存的会话内容会丢失。",
                "重启 DSH", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (r != DialogResult.Yes) return;

            busy = true;
            btnStart.Enabled = false;
            btnKill.Enabled = false;
            btnRestart.Enabled = false;
            startedAt = DateTime.Now;
            SetState("重启中", Ui.Blue);
            Log.W("=== 点击重启 DSH ===");

            Task.Run(() =>
            {
                try
                {
                    if (Cfg.DshExe == null) Cfg.DshExe = Procs.ResolveDsh();
                    int before = Cfg.DshExe == null ? 0 : Procs.CountDsh();
                    Log.W("重启：结束现有 DSH 进程（" + before + " 个）", Log.KindDim);
                    Procs.KillDsh();
                    Thread.Sleep(600);
                    int gp = Procs.FindGuardPid(Process.GetCurrentProcess().Id);
                    if (gp > 0) { Log.W("结束看门狗 pid=" + gp); Procs.KillGuard(); }
                    int left = Cfg.DshExe == null ? 0 : Procs.CountDsh();
                    if (left > 0)
                    {
                        Log.W("仍有 " + left + " 个 DSH 进程未退出，重启中止", Log.KindBad);
                        Finish(false, "重启失败");
                        return;
                    }
                    retryNoTakeover = false;
                    DoLaunch();
                }
                catch (Exception ex)
                {
                    Log.W("重启出错：" + ex.Message, Log.KindBad);
                    Finish(false, "重启失败");
                }
            });
        }

        void OnStart(object sender, EventArgs e)
        {
            if (busy)
            {
                Log.W("上一次操作还在进行中", Log.KindBad);
                return;
            }
            busy = true;
            btnStart.Enabled = false;
            btnKill.Enabled = false;
            startedAt = DateTime.Now;
            SetState("启动中", Ui.Blue);
            Log.W("=== 点击启动 ===");

            Task.Run(() => { DoLaunch(); });
        }

        void Finish(bool ok, string state)
        {
            busy = false;
            if (startedAt > DateTime.MinValue)
            {
                double sec = (DateTime.Now - startedAt).TotalSeconds;
                if (!lblTimeV.IsDisposed) { try { BeginInvoke(new Action(() => { lblTimeV.Text = sec.ToString("0.0") + "s"; })); } catch { } }
            }
            SetState(state, ok ? Ui.Green : Ui.Red);
            if (!btnStart.IsDisposed) { try { BeginInvoke(new Action(() => { btnStart.Enabled = true; btnKill.Enabled = true; btnRestart.Enabled = true; RefreshProcs(); })); } catch { } }
        }

        // 定位失败时让用户在 UI 线程自己选 DeepSeek Harness.exe。
        // v5.6.4：选完必须校验（是不是 exe、文件名对不对、能不能读），
        // 并把校验通过的路径写回 ini —— 写回这一步以前只在对话框里做，选错了也照写。
        string AskDshPath()
        {
            string picked = null;
            try
            {
                Invoke(new Action(() =>
                {
                    try
                    {
                        using (var ofd = new OpenFileDialog())
                        {
                            ofd.Title = "没找到 DSH，请选 DeepSeek Harness.exe（通常在 ...\\Programs\\DeepSeek Harness\\）";
                            ofd.Filter = "DeepSeek Harness.exe|DeepSeek Harness.exe|可执行文件|*.exe|所有文件|*.*";
                            ofd.CheckFileExists = true;
                            ofd.CheckPathExists = true;
                            ofd.Multiselect = false;
                            ofd.InitialDirectory = SafeDir(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
                            if (ofd.ShowDialog(this) == DialogResult.OK)
                            {
                                string bad = null;
                                if (!File.Exists(ofd.FileName)) bad = "这个文件不存在";
                                else if (!string.Equals(Path.GetExtension(ofd.FileName), ".exe", StringComparison.OrdinalIgnoreCase)) bad = "选中的不是 exe 文件";
                                else
                                {
                                    bool named = false;
                                    foreach (string nm in Procs.DshExeNames)
                                        if (string.Equals(Path.GetFileName(ofd.FileName), nm, StringComparison.OrdinalIgnoreCase)) { named = true; break; }
                                    if (!named)
                                    {
                                        bad = "文件名不是 DeepSeek Harness.exe。请进入 DSH 的安装目录，选里面的 DeepSeek Harness.exe，不要选卸载程序或快捷方式";
                                        // 认不出名字但同目录下能找到真正的 exe，就直接替他改对，不让他再选一次
                                        string fix = Procs.Hit(Path.GetDirectoryName(ofd.FileName));
                                        if (fix != null) { picked = fix; bad = null; }
                                    }
                                }
                                if (bad != null)
                                {
                                    Log.W("你选的路径不能用：" + bad, Log.KindBad);
                                    MessageBox.Show(this, bad + "\r\n\r\n如果不确定 DSH 装在哪，可以在开始菜单里找到 DeepSeek Harness，右键 → 打开文件所在的位置，照着那个路径来选。",
                                        "路径不对", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                                }
                                else if (picked == null) picked = ofd.FileName;

                                if (picked != null)
                                {
                                    try { Ini.Set("dsh_exe", picked); } catch { }
                                }
                            }
                        }
                    }
                    catch (Exception ex) { Log.W("选择路径失败：" + ex.Message, Log.KindBad); }
                }));
            }
            catch { }
            if (picked != null) Log.W("已用你选择的路径（并记进 launcher.ini，下次不用再选）：" + picked, Log.KindGood);
            return picked;
        }

        static string SafeDir(string d)
        {
            try { if (d != null && Directory.Exists(d)) return d; } catch { }
            return null;
        }

        void DoLaunch()
        {
            IntPtr windowHandle = IntPtr.Zero;
            bool windowHidden = false, windowRevealed = false;
            bool revealStable = Ini.Get("reveal_when_stable", "0").Trim() == "1";
            try
            {
                int myGen = Interlocked.Increment(ref launchGen);
                Cfg.CdpPort = 9439;   // 每轮从默认端口重新判定，不吃上一轮的改动

                Log.W("第 1 步：定位 DeepSeek Harness.exe", Log.KindDim);
                string exe = Procs.ResolveDsh();
                if (exe == null)
                {
                    Log.W("未在默认位置找到 DeepSeek Harness.exe", Log.KindBad);
                    Log.W("查找过的位置：", Log.KindBad);
                    foreach (string t in Procs.TriedPaths) Log.W("  " + t, Log.KindBad);
                    Log.W("  以及当前所有正在运行的进程", Log.KindBad);
                    Log.W("请在弹窗里选择 DeepSeek Harness.exe 的实际位置", Log.KindDim);
                    exe = AskDshPath();
                    if (exe == null) { Finish(false, "未装 DSH"); return; }
                }
                Cfg.DshExe = exe;
                Log.W("已定位：" + exe, Log.KindGood);

                Log.W("第 2 步：检查是否已经在运行", Log.KindDim);
                Process host0 = Procs.FindHost();
                int n0 = Procs.CountDsh();
                if (n0 > 0)
                {
                    Log.W("DSH 已在运行，进程数 " + n0, Log.KindNormal);
                    if (host0 != null)
                    {
                        IntPtr h = host0.MainWindowHandle;
                        bool zoomed = Native.IsZoomed(h);
                        if (!zoomed) Native.ShowWindowAsync(h, Native.SW_MAXIMIZE);
                        if (Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_RESTORE);
                        Native.SetForegroundWindow(h);
                        Log.W("已把现有窗口拉到前台并最大化", Log.KindGood);
                        Finish(true, "已在运行");
                    }
                    else
                    {
                        Log.W("DSH 进程在跑但没有可见窗口", Log.KindBad);
                        Finish(false, "无窗口");
                    }
                    return;
                }
                Log.W("未在运行，准备拉起", Log.KindDim);
                // v5.9.45（方案 A）：不再接管 app.asar。破甲插件只认官方原包 / 原生归档指纹，
                // 启动器合并归档会让破甲注入条目对不上而功能失效。加速改由「杀软进程排除」层承担：
                // 先尝试对 Defender 写入 DSH 目录 + 进程 + 启动器自身的排除，再按现有原包直启。
                // v5.9.48：写不进且原因是「非管理员」时 → 弹窗问一句是否提权；用户点「是」走 runas 自举
                // 一个 --apply-av-excl 子进程（UAC 由系统弹）；点「否」/取消/失败一律照常启动。
                try
                {
                    bool avOk = AvExclusion.Apply(exe);
                    if (!avOk && AvExclusion.LastFailure == "noauth")
                    {
                        bool yes = false;
                        try { Invoke((Action)(() => { yes = AskElevateAvExclusion(); })); } catch { }
                        if (yes)
                        {
                            Log.W("杀软排除层：以管理员身份重试写入排除…", Log.KindDim);
                            bool elevOk = AvExclusion.TryElevatedApply(exe);
                            if (elevOk) Log.W("杀软排除层：提权后已写入 Defender 排除", Log.KindGood);
                            else Log.W("杀软排除层：提权重试未成功（用户取消或写入失败），照常启动", Log.KindDim);
                        }
                    }
                }
                catch { }

                Log.W("第 3 步：准备 profile 并按官方原包直启", Log.KindDim);
                string profile = Cfg.ProfileDir;
                Log.W("profile（exe 同目录）：" + profile, Log.KindDim);

                // 端口必须真的空闲，被占就顺延（仍在 9300-9500 内）。
                int wantPort = Cfg.CdpPort;
                if (!Ports.IsFree(wantPort))
                {
                    int picked = Ports.Pick(wantPort + 1, Cfg.CdpPortMax);
                    Log.W("端口 " + wantPort + " 被占用，改用 " + picked, Log.KindBad);
                    wantPort = picked;
                }
                else Log.W("调试端口 " + wantPort + " 空闲", Log.KindDim);
                Cfg.CdpPort = wantPort;

                // 清掉上一轮留下的 DevToolsActivePort，否则后面可能读到旧端口
                try
                {
                    string dap = Path.Combine(profile, "DevToolsActivePort");
                    if (File.Exists(dap)) File.Delete(dap);
                }
                catch { }

                // v5.9.45：默认不再把 resources\app\ 补丁合并进 app.asar（asar_takeover 默认 0），
                // 保留原有 merge 逻辑只为显式打开 asar_takeover=1 的兼容路径；默认直启官方原包。
                string movedArchive = null;
                if (retryNoTakeover)
                {
                    Log.W("重试轮：跳过归档合并，按现有 app.asar 原样启动", Log.KindDim);
                }
                else
                {
                    try { movedArchive = Takeover.TakeOver(exe); }
                    catch (Exception tex)
                    {
                        Log.W("合并归档出错（" + tex.GetType().Name + " " + tex.Message + "），本轮继续用现有归档", Log.KindBad);
                        movedArchive = null;
                    }
                }

                Log.W("第 4 步：拉起 DSH 并等待主窗口（每 100ms 检测一次）", Log.KindDim);
                var psi = new ProcessStartInfo(exe);
                psi.Arguments = "--user-data-dir=\"" + profile + "\" --remote-debugging-port=" + Cfg.CdpPort + " --no-proxy-server";
                if (revealStable) psi.Arguments += " --disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows";
                psi.UseShellExecute = false;
                psi.WorkingDirectory = Cfg.ExeDir;
                try { psi.EnvironmentVariables.Remove("ELECTRON_RUN_AS_NODE"); } catch { }
                try { psi.EnvironmentVariables.Remove("ELECTRON_NO_ATTACH_CONSOLE"); } catch { }
                Log.W("参数：" + psi.Arguments, Log.KindDim);

                Process child;
                try { child = Process.Start(psi); }
                catch (Exception ex)
                {
                    Log.W("拉起失败：" + ex.Message, Log.KindBad);
                    Finish(false, "拉起失败");
                    return;
                }
                if (child == null)
                {
                    Log.W("拉起失败：Process.Start 返回空", Log.KindBad);
                    Finish(false, "拉起失败");
                    return;
                }
                spawnedHost = child;
                try { Accel.BoostTree(child, 20000); Accel.StartPrefetch(exe); } catch { }
                double sinceLaunch = 0;
                double launchMs = 0;
                var swLaunch = Stopwatch.StartNew();
                long spawnEpochMs = CfgEpochMs();
                int tracePort = Cfg.CdpPort;
                var marks = new Dictionary<string, double>();
                marks["spawned"] = swLaunch.Elapsed.TotalMilliseconds;
                Log.W("已拉起，pid=" + child.Id + "（" + swLaunch.ElapsedMilliseconds + "ms 返回）", Log.KindGood);
                Action<string> RevealWindow = delegate(string reason)
                {
                    if (windowRevealed || windowHandle == IntPtr.Zero) return;
                    windowRevealed = true;
                    if (windowHidden) Native.ShowWindowAsync(windowHandle, Native.SW_SHOW);
                    bool wasZoomed = Native.IsZoomed(windowHandle);
                    Native.ShowWindowAsync(windowHandle, Native.SW_MAXIMIZE);
                    try { Native.SetForegroundWindow(windowHandle); } catch { }
                    marks["window_revealed"] = swLaunch.Elapsed.TotalMilliseconds;
                    Log.W((reason.Length > 0 ? reason : "DSH 主窗口已显示") + "：拉起后 " + (swLaunch.Elapsed.TotalMilliseconds / 1000.0).ToString("0.00") + "s" + (wasZoomed ? "（已是最大化）" : "，已最大化"), Log.KindGood);
                };

                // 统一轮询：100ms 一轮同时盯「是否退出」与「主窗口是否出现」。
                // 不再死睡 3 秒，窗口一画出来立刻进 CDP 就绪判定。
                Process host = null;
                bool diedEarly = false;
                int earlyExitCode = -1;
                while (true)
                {
                    try
                    {
                        if (child.HasExited)
                        {
                            diedEarly = true;
                            try { earlyExitCode = child.ExitCode; } catch { }
                            break;
                        }
                    }
                    catch { }
                    host = Procs.FindHost();
                    if (host != null) break;
                    Thread.Sleep(100);
                    launchMs = swLaunch.Elapsed.TotalMilliseconds;
                    if (launchMs >= Cfg.HostWaitSec * 1000.0) break;
                }
                sinceLaunch = swLaunch.Elapsed.TotalSeconds;

                if (diedEarly)
                {
                    Log.W("DSH 在窗口出现前就退出了（" + sinceLaunch.ToString("0.0") + "s），退出码 " + earlyExitCode, Log.KindBad);
                    if (earlyExitCode == 9)
                        Log.W("退出码 9 是 Electron 秒退：多半是 profile 目录不可写，或继承的 ELECTRON_RUN_AS_NODE 没被清掉", Log.KindBad);
                    if (movedArchive != null)
                    {
                        Takeover.RollBack(movedArchive);
                        Log.W("合并归档后早退：已回滚归档，改用原归档重试一次", Log.KindBad);
                        retryNoTakeover = true;
                        DoLaunch();
                        return;
                    }
                    Finish(false, "早退 " + earlyExitCode);
                    return;
                }
                if (host == null)
                {
                    Log.W("等了 " + Cfg.HostWaitSec + " 秒仍没拿到窗口句柄，继续等界面（不杀进程）", Log.KindBad);
                }
                else
                {
                    marks["main_window_handle"] = swLaunch.Elapsed.TotalMilliseconds;
                    windowHandle = host.MainWindowHandle;
                    if (revealStable && windowHandle != IntPtr.Zero)
                    {
                        Native.ShowWindowAsync(windowHandle, Native.SW_HIDE);
                        windowHidden = true;
                        marks["window_hidden"] = swLaunch.Elapsed.TotalMilliseconds;
                        Log.W("主窗口已出现，拉起后耗时 " + sinceLaunch.ToString("0.0") + "s；先隐藏，等界面外观稳定后显示", Log.KindGood);
                    }
                    else
                    {
                        bool zoomed = Native.IsZoomed(windowHandle);
                        Native.ShowWindowAsync(windowHandle, Native.SW_MAXIMIZE);
                        marks["window_revealed"] = swLaunch.Elapsed.TotalMilliseconds;
                        Log.W("主窗口已出现，拉起后耗时 " + sinceLaunch.ToString("0.0") + "s；" + (zoomed ? "窗口已是最大化，跳过" : "已最大化"), Log.KindGood);
                    }
                }

                Log.W(revealStable ? "第 5 步：等待界面可用且外观稳定后再显示（CDP 真实判据，超时自动显示）" : "第 5 步：等待界面可用并记录各阶段（CDP 真实判据）", Log.KindDim);
                double renderBudgetMs = Cfg.RenderWaitSec * 1000.0;
                var swRender = Stopwatch.StartNew();
                int refused = 0;
                int errLogs = 0;
                bool portFixed = false;
                const int TraceGapMs = 150;
                bool firstOk = false, visibleLogged = false, inputLogged = false;
                bool shellLogged = false, bootSeen = false, bootGoneLogged = false;
                bool rowsLogged = false, selRowLogged = false, stable = false, doneOnInput = false;
                int calm = 0;
                CdpState prev = null;
                CdpState inputState = null;
                double lastNLogMs = -10000;
                double quietSinceMs = -1;
                while (swRender.Elapsed.TotalMilliseconds < renderBudgetMs)
                {
                    if (myGen != Thread.VolatileRead(ref launchGen)) return;
                    CdpState st = Cdp.Probe(tracePort);
                    double tms = swLaunch.Elapsed.TotalMilliseconds;
                    // 兜底：首次欢迎页/登录页等没有主界面输入框，或者页面本身卡住时，隐藏最多 12 秒。
                    if (windowHidden && !windowRevealed && marks.ContainsKey("main_window_handle") &&
                        tms - marks["main_window_handle"] >= Cfg.RevealFallbackMs)
                    {
                        marks["reveal_fallback"] = tms;
                        Log.W("等待外观稳定超过 " + Cfg.RevealFallbackMs + "ms，先显示窗口（不阻塞启动，界面可能仍在加载）", Log.KindDim);
                        RevealWindow("DSH 主窗口已显示（稳定性等待超时）");
                    }

                    if (!st.Ok && st.Error == "debug port refused")
                    {
                        refused++;
                        if (errLogs < 3)
                        {
                            errLogs++;
                            Log.W("等待 CDP：debug port refused（第 " + refused + " 次）", Log.KindDim);
                        }
                        if (!portFixed && refused >= 3)
                        {
                            portFixed = true;
                            int real = Ports.ReadActivePort(profile);
                            if (real > 0 && real != tracePort)
                            {
                                Log.W("CDP 拒绝连接，DevToolsActivePort 显示实际端口 " + real + "，切换过去", Log.KindBad);
                                Cfg.CdpPort = real;
                                tracePort = real;
                                RestartGuard();
                                refused = 0;
                                continue;
                            }
                            Log.W("CDP 拒绝连接：DSH 进程在，但调试端口 " + tracePort + " 没在服务", Log.KindBad);
                            Log.W("  这不是界面没画完，是调试端口没起来；界面通常早已可见", Log.KindBad);
                        }
                    }
                    else if (!st.Ok)
                    {
                        if (errLogs < 3)
                        {
                            errLogs++;
                            Log.W("等待界面：CDP 未就绪 [" + st.Error + "]", Log.KindDim);
                        }
                    }
                    else
                    {
                        if (!firstOk)
                        {
                            firstOk = true;
                            marks["cdp_first_ok"] = tms;
                            if (st.BootPresent > 0) bootSeen = true;
                            Log.W("CDP 首次连通：拉起后 " + (tms / 1000.0).ToString("0.00") + "s，节点=" + st.Nodes +
                                  " 可用输入框=" + st.UsableInputs + " 启动骨架=" + (st.BootPresent > 0 ? "在" : "已移除"), Log.KindDim);
                        }
                        if (st.Painted && !visibleLogged)
                        {
                            visibleLogged = true;
                            marks["first_painted_poll"] = tms;
                            Log.W("首屏已绘制：拉起后 " + (tms / 1000.0).ToString("0.00") + "s，节点=" + st.Nodes +
                                  " 可用输入框=" + st.UsableInputs + " 高度=" + st.Height, Log.KindDim);
                        }
                        if (st.BootPresent > 0) bootSeen = true;
                        else if (bootSeen && !bootGoneLogged)
                        {
                            bootGoneLogged = true;
                            marks["boot_overlay_removed"] = tms;
                        }
                        if (st.ShellPresent > 0 && !shellLogged)
                        {
                            shellLogged = true;
                            marks["shell_mounted"] = tms;
                            Log.W("应用外壳已挂载：拉起后 " + (tms / 1000.0).ToString("0.00") + "s，节点=" + st.Nodes, Log.KindDim);
                        }
                        if (st.SessionRows > 0 && !rowsLogged)
                        {
                            rowsLogged = true;
                            marks["session_rows_visible"] = tms;
                            Log.W("会话列表已出现：拉起后 " + (tms / 1000.0).ToString("0.00") + "s，行=" + st.SessionRows, Log.KindDim);
                        }
                        if (st.SelectedSessionRows > 0 && !selRowLogged)
                        {
                            selRowLogged = true;
                            marks["selected_session_visible"] = tms;
                            Log.W("当前会话已恢复选中：拉起后 " + (tms / 1000.0).ToString("0.00") + "s", Log.KindDim);
                        }
                        if (st.InputReady && !inputLogged)
                        {
                            inputLogged = true;
                            inputState = st;
                            marks["input_ready"] = tms;
                            if (marks.ContainsKey("first_painted_poll") == false) marks["first_painted_poll"] = tms;
                            if (!marks.ContainsKey("cdp_first_ok")) marks["cdp_first_ok"] = tms;
                            Log.W("DSH 界面可用：拉起后 " + (tms / 1000.0).ToString("0.00") + "s，" +
                                  "DOM 节点=" + st.Nodes + " 可用输入框=" + st.UsableInputs +
                                  " 可见高度=" + st.Height + " 启动骨架=" + (st.BootPresent > 0 ? "仍在" : "已移除") +
                                  " 会话行=" + st.SessionRows + "，标题「" + st.Title + "」", Log.KindGood);
                            double totalUsable = startedAt > DateTime.MinValue ? (DateTime.Now - startedAt).TotalSeconds : 0;
                            Log.W("=== 可输入 · 全程 " + totalUsable.ToString("0.0") + "s（之后仅后台记录稳定耗时） ===", Log.KindGood);
                            // v5.9.42：立即显示模式在首次可用时结束探测，不再为后台稳定统计占用 CPU。
                            // 只有显式启用了隐藏稳定模式才继续收集视觉稳定判据。
                            if (!windowHidden || windowRevealed)
                            {
                                Finish(true, "可用");
                                WriteStartupReport(marks, startedAt, spawnEpochMs, tracePort, "input_ready");
                                doneOnInput = true;
                                break;
                            }
                            WriteStartupReport(marks, startedAt, spawnEpochMs, tracePort, "input_ready");
                            lastNLogMs = tms;
                            calm = 0;
                            prev = null;
                            continue;
                        }
                        if (inputLogged)
                        {
                            // 真正的“外观稳定”：不只是节点数不增，还要求全部插件 active、字体就绪、样式表和实际计算样式签名不变。
                            bool visualReady = st.InputReady && st.FontsReady > 0 && st.PluginsSettled > 0 && st.VisualSig.Length > 0;
                            bool unchanged = visualReady && prev != null && st.Nodes <= prev.Nodes && st.VisualSig == prev.VisualSig;
                            if (unchanged)
                            {
                                calm++;
                                if (calm == 1) quietSinceMs = tms;
                            }
                            else
                            {
                                calm = 0;
                                quietSinceMs = -1;
                            }
                            if (calm >= 2 && quietSinceMs >= 0 && tms - quietSinceMs >= Cfg.StableGapMs && !stable)
                            {
                                stable = true;
                                marks["dom_stable"] = tms;
                                marks["visual_stable"] = tms;
                                Log.W("界面已稳定：拉起后 " + (tms / 1000.0).ToString("0.0") + "s，DOM 节点=" + st.Nodes +
                                      "（较可用时 " + (st.Nodes - inputState.Nodes) + "），可用输入框=" + st.UsableInputs +
                                      " 字体=" + (st.FontsReady > 0 ? "就绪" : "未就绪") + " 插件=" + (st.PluginsSettled > 0 ? "全部加载" : "加载中"), Log.KindGood);
                                if (windowHidden && !windowRevealed)
                                {
                                    RevealWindow("界面外观已稳定，显示 DSH 主窗口");
                                    Finish(true, "已稳定显示");
                                }
                                break;
                            }
                            if (tms - lastNLogMs >= 1000)
                            {
                                lastNLogMs = tms;
                                Log.W("等待外观稳定：节点=" + st.Nodes + "（可用时 " + inputState.Nodes + "）会话行=" + st.SessionRows +
                                      " 字体=" + (st.FontsReady > 0 ? "就绪" : "未就绪") + " 插件=" + (st.PluginsSettled > 0 ? "全部加载" : "加载中") +
                                      " 外观签名=" + st.VisualSig.Length + "字符 连续稳定轮=" + calm, Log.KindDim);
                            }
                            prev = st;
                        }
                    }
                    Thread.Sleep(TraceGapMs);
                }

                if (!inputLogged)
                {
                    if (myGen != Thread.VolatileRead(ref launchGen)) return;
                    if (windowHidden && !windowRevealed) RevealWindow("界面未判定可用但启动超时，显示 DSH 窗口");
                    if (refused * 3 >= Cfg.RenderWaitSec)
                    {
                        Log.W("CDP 全程拒绝连接（端口 " + tracePort + "），无法判定界面是否可用", Log.KindBad);
                        Log.W("  DSH 本身是起来的：窗口已在，界面大概率已可用。这是探测问题，不是启动失败。", Log.KindBad);
                    }
                    else Log.W("界面在 " + Cfg.RenderWaitSec + " 秒内没有出现可见可用输入框，只警告不杀进程", Log.KindBad);
                    marks["timeout_reason"] = refused * 3 >= Cfg.RenderWaitSec ? -1 : -2;
                    WriteStartupReport(marks, startedAt, spawnEpochMs, tracePort, "timeout");
                    Finish(false, "渲染超时");
                    return;
                }

                if (!doneOnInput && !stable)
                {
                    marks["dom_stable_timeout"] = swLaunch.Elapsed.TotalMilliseconds;
                    if (windowHidden && !windowRevealed) RevealWindow("界面已可用但外观未稳定，等待达到上限，显示 DSH 窗口");
                    Log.W("界面已可用，但等待外观稳定达到上限（节点/插件/字体/样式签名）；不再阻塞，直接记录", Log.KindDim);
                }
                if (!doneOnInput)
                    WriteStartupReport(marks, startedAt, spawnEpochMs, tracePort, stable ? "stable" : "usable_not_stable");

                // 内存看门狗延后就绪后再挂：避免冷启动最忙的几秒注入 JS 或回收内存造成硬缺页回读。
                Log.W("第 6 步：拉起内存看门狗（后台维护，不影响启动）", Log.KindDim);
                StartGuard();
                guardStarted = true;

                double total = startedAt > DateTime.MinValue ? (DateTime.Now - startedAt).TotalSeconds : 0;
                Log.W("=== 完成 · 全程 " + total.ToString("0.0") + "s（可输入 " + marks["input_ready"].ToString("0.0") + "ms，窗口显示 " +
                      (marks.ContainsKey("window_revealed") ? marks["window_revealed"].ToString("0.0") + "ms" : "未记录") + "） ===", Log.KindGood);
                Log.W("启动阶段计时已写入 " + Path.Combine(Cfg.ExeDir, "logs", "startup-timing-last.json"), Log.KindDim);
            }
            catch (Exception ex)
            {
                if (windowHidden && !windowRevealed && windowHandle != IntPtr.Zero)
                {
                    try { Native.ShowWindowAsync(windowHandle, Native.SW_SHOW); Native.ShowWindowAsync(windowHandle, Native.SW_MAXIMIZE); } catch { }
                }
                Log.W("启动过程出错：" + ex.GetType().Name + " " + ex.Message, Log.KindBad);
                Finish(false, "出错");
            }
        }

        static long CfgEpochMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        // 每次启动写一份 JSON，供做 A/B 与定位「8.8 秒去哪了」。
        void WriteStartupReport(Dictionary<string, double> marks, DateTime clickAt, long spawnEpochMs, int port, string stage)
        {
            try
            {
                string evalErr = "";
                string rendererJson = Cdp.Eval(port, "JSON.stringify(globalThis.__DSH_STARTUP_TRACE__||null)", out evalErr);
                if (string.IsNullOrEmpty(rendererJson)) rendererJson = "null";
                var sb = new StringBuilder();
                sb.Append("{\n");
                sb.Append("  \"schema\": 1,\n");
                sb.Append("  \"stage\": \"").Append(stage).Append("\",\n");
                sb.Append("  \"launcherVersion\": \"").Append(Cfg.Ver).Append("\",\n");
                sb.Append("  \"clickTime\": \"").Append(clickAt.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("\",\n");
                sb.Append("  \"spawnEpochMs\": ").Append(spawnEpochMs).Append(",\n");
                sb.Append("  \"port\": ").Append(port).Append(",\n");
                long clickEpoch = clickAt > DateTime.MinValue ? (long)(clickAt.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds : 0;
                sb.Append("  \"click_to_spawn_ms\": ").Append(clickEpoch > 0 ? Math.Max(0, spawnEpochMs - clickEpoch).ToString() : "0").Append(",\n");
                sb.Append("  \"marks\": {\n");
                bool first = true;
                foreach (var kv in marks)
                {
                    if (!first) sb.Append(",\n");
                    first = false;
                    sb.Append("    \"").Append(kv.Key).Append("\": ").Append(kv.Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
                }
                sb.Append("\n  },\n");
                if (evalErr.Length > 0) sb.Append("  \"rendererEvalError\": \"").Append(evalErr.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\",\n");
                sb.Append("  \"renderer\": ").Append(string.IsNullOrEmpty(rendererJson) ? "null" : rendererJson).Append("\n");
                sb.Append("}\n");
                string dir = Path.Combine(Cfg.ExeDir, "logs");
                Directory.CreateDirectory(dir);
                string text = sb.ToString();
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                string finalPath = Path.Combine(dir, "startup-timing-" + stamp + "-" + stage + ".json");
                File.WriteAllText(finalPath, text, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(dir, "startup-timing-last.json"), text, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log.W("写启动阶段计时失败：" + ex.GetType().Name + " " + ex.Message, Log.KindDim);
            }
        }

        // 首次运行环境自检：只报事实，不改行为。
        // 目的：把「换一台机器能不能跑」的三个变量一次性摊开 —— DSH 在哪、profile 是老的还是新的、看门狗有没有 node 可用。
        void SelfCheck()
        {
            Log.W("--- 环境自检 ---", Log.KindDim);

            // 1) DSH 本体
            string dsh = Procs.ResolveDsh();
            if (dsh != null)
            {
                Log.W("  DeepSeek Harness：" + dsh, Log.KindGood);
            }
            else
            {
                Log.W("  DeepSeek Harness：未找到", Log.KindBad);
                foreach (string t in Procs.TriedPaths) Log.W("    找过：" + t, Log.KindBad);
            }

            // 2) profile：空目录 = 首次启动会自己生成；有文件 = 继承别处的会话状态
            int files = 0;
            try
            {
                if (Directory.Exists(Cfg.ProfileDir))
                    files = Directory.GetFiles(Cfg.ProfileDir, "*", SearchOption.AllDirectories).Length;
            }
            catch { }
            if (files == 0)
            {
                Log.W("  profile：不存在或为空，首次启动会自动生成", Log.KindNormal);
            }
            else
            {
                bool foreign = false;
                try { foreign = !File.Exists(Path.Combine(Cfg.ProfileDir, "Local State")); } catch { }
                string tail = foreign
                    ? "，但缺 Local State —— 像是从别的机器拷来的，DSH 可能重置会话状态"
                    : "";
                Log.W("  profile：" + files + " 个文件，沿用现有会话状态" + tail,
                      foreign ? Log.KindBad : Log.KindNormal);
            }

            // 3) 看门狗需要的 node
            string node = Procs.ResolveNode();
            if (node != null)
            {
                Log.W("  node.exe：" + node, Log.KindGood);
            }
            else
            {
                Log.W("  node.exe：未找到，看门狗会跳过（不影响启动）", Log.KindNormal);
            }
            if (!File.Exists(Cfg.GuardFile))
                Log.W("  mem-guard.mjs：缺失，看门狗会跳过（不影响启动）", Log.KindNormal);

            // 4) app.asar 归档 vs 解包目录：Electron 优先读归档，所以"改了 app\\ 却没生效"是常态
            string asarState = Takeover.Describe(dsh);
            Log.W("  app.asar：" + asarState, asarState.IndexOf("不完整", StringComparison.Ordinal) >= 0 ? Log.KindBad : Log.KindNormal);

            Log.W("  加速层 B（不接管 app.asar）：" + (Accel.Enabled ? "开" : "关") + " · 进程优先级 AboveNormal · app.asar 预读 " + (Accel.Prefetch ? "开" : "关"), Log.KindDim);
            Log.W("--- 自检结束 ---", Log.KindDim);
        }

        void StartGuard()
        {
            try
            {
                if (!File.Exists(Cfg.GuardFile)) Cfg.EnsureGuardFile();
                if (!File.Exists(Cfg.GuardFile))
                {
                    Log.W("看门狗未找到：" + Cfg.GuardFile, Log.KindDim);
                    Log.W("mem-guard skipped: " + Cfg.GuardFile + " not found", Log.KindDim);
                    return;
                }
                // 旧版脚本可能还在内存里每 90 秒重新注入 overflow-y:hidden，
                // 文件升级后必须把旧进程一起换掉，否则用户仍会遇到对话不能滚动。
                Procs.KillGuard();
                string node = Procs.ResolveNode();
                if (node == null)
                {
                    Log.W("看门狗未启动：找不到 node.exe", Log.KindDim);
                    return;
                }
                Cfg.NodeExe = node;
                var psi = new ProcessStartInfo(node);
                psi.Arguments = "\"" + Cfg.GuardFile + "\" --port " + Cfg.CdpPort +
                                " --profile \"" + Cfg.ProfileDir + "\"" +
                                " --supervise --interval 90 --min-growth 30 --force-every 3";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.WorkingDirectory = Cfg.ExeDir;
                var p = Process.Start(psi);
                guardProc = p;
                guardPort = Cfg.CdpPort;
                if (p != null)
                    Log.W("看门狗已拉起 pid=" + p.Id + "（port=" + Cfg.CdpPort + " interval=90s minGrowth=30MB forceEvery=3min）", Log.KindGood);
                else
                    Log.W("看门狗未启动：Process.Start 返回空", Log.KindDim);
            }
            catch (Exception ex)
            {
                Log.W("看门狗未启动：" + ex.Message, Log.KindDim);
            }
        }

        // 端口在启动过程中被纠正后，看门狗若已启动则换端口重起；尚未启动则只需更新记录。
        void RestartGuard()
        {
            if (guardPort == Cfg.CdpPort) return;
            if (!guardStarted)
            {
                guardPort = Cfg.CdpPort;
                return;
            }
            Log.W("看门狗端口从 " + guardPort + " 改为 " + Cfg.CdpPort + "，重起看门狗", Log.KindDim);
            try { if (guardProc != null && !guardProc.HasExited) guardProc.Kill(); } catch { }
            try { guardProc = null; } catch { }
            Procs.KillGuard();
            StartGuard();
        }
    }

    internal static class Program
    {
        // 自动化测试用：--autolaunch 打开窗口后自动点一次「启动」。
        public static bool AutoLaunch;

        [STAThread]
        static void Main(string[] args)
        {
            // v5.9.48：提权子进程入口——父进程用 runas 拉起自己带这个参数，写 Defender 排除后直接退出。
            // 不走窗口/登录/看门狗任何一条路径；结果由父进程读 DoneKey 判定。
            if (args != null && args.Length >= 2 &&
                string.Equals(args[0], "--apply-av-excl", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Cfg.Init();   // 设好 Ini.File（与父进程同一个 exe 目录）
                    AvExclusion.ApplyElevated(args[1]);
                }
                catch { }
                return;
            }
            foreach (string a in args)
                if (string.Equals(a, "--autolaunch", StringComparison.OrdinalIgnoreCase)) AutoLaunch = true;
            Dpi.Enable();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try { Application.Run(new LauncherForm()); }
            catch (Exception ex)
            {
                try
                {
                    Cfg.Init();
                    File.AppendAllText(Cfg.LogFile,
                        "[" + DateTime.Now.ToString("HH:mm:ss") + "] 致命错误：" + ex + Environment.NewLine);
                }
                catch { }
            }
        }
    }
}
