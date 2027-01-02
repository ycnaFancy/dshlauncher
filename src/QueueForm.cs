using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DshLauncher
{
    // 免费远程操作排队：匿名客户端（无需登录；clientId 存在 launcher.ini）。
    // 协议见 queue-server/server.js。服务地址：launcher.ini 的 queue_url 优先，其次 BuildConfig.QueueBase。
    internal static class RemoteQueue
    {
        public static string BaseUrl
        {
            get
            {
                string u = Ini.Get("queue_url", "");
                if (string.IsNullOrEmpty(u)) u = BuildConfig.QueueBase;
                return (u ?? "").TrimEnd('/');
            }
        }

        // 匿名客户端 id：必须跨 exe 目录、跨版本稳定。用户把新版 exe 解到新目录运行后，
        // 旧的 exe 同目录 launcher.ini 读不到，若只剩 ini 这一份存储就会生成新 Guid，
        // 服务端把它当另一个客户端，于是同一 GitHub 用户名再次校验被拒（already_used）。
        // 规则：优先读 Ini（兼容老用户），其次读 %APPDATA%\dshlauncher\client.id，
        // 都没有才生成，并同时写两份。
        public static string ClientId
        {
            get
            {
                string id = Ini.Get("queue_client_id", "");
                if (!string.IsNullOrEmpty(id)) return id;
                string file = ClientIdFile();
                if (!string.IsNullOrEmpty(file) && System.IO.File.Exists(file))
                {
                    try
                    {
                        id = System.IO.File.ReadAllText(file, Encoding.UTF8).Trim();
                        if (id.Length >= 8)
                        {
                            Ini.Set("queue_client_id", id);
                            return id;
                        }
                    }
                    catch { }
                }
                id = Guid.NewGuid().ToString("N");
                Ini.Set("queue_client_id", id);
                try
                {
                    if (!string.IsNullOrEmpty(file))
                    {
                        string dir = Path.GetDirectoryName(file);
                        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                        System.IO.File.WriteAllText(file, id, new UTF8Encoding(false));
                    }
                }
                catch { }
                return id;
            }
        }

        static string ClientIdFile()
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "dshlauncher");
                return Path.Combine(dir, "client.id");
            }
            catch { return ""; }
        }

        public static string GetTicket() { return Ini.Get("queue_ticket", ""); }
        public static void SetTicket(string t) { Ini.Set("queue_ticket", t); }
        public static bool NotifiedThisTurn { get { return Ini.Get("queue_notified", "") == "1"; } }
        public static void SetNotified(bool v) { Ini.Set("queue_notified", v ? "1" : "0"); }

        // 排队提醒由服务端管理员统一开关（state.notify），客户端不提供个人提醒开关。

        public static Dictionary<string, object> PostJson(string path, string json, int timeoutMs, out int status, out string error)
        {
            error = "";
            status = 0;
            try
            {
                string resp = Net.Request("POST", BaseUrl + path, "application/json", json ?? "{}", null, timeoutMs, out status, true);
                Dictionary<string, object> o = Net.ParseJson(resp);
                if (o == null)
                {
                    string snip = (resp ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                    if (snip.Length > 60) snip = snip.Substring(0, 60);
                    error = "服务返回异常（HTTP " + status + (snip.Length > 0 ? "：" + snip : "") + "），请稍后重试";
                    return null;
                }
                return o;
            }
            catch (Exception ex)
            {
                error = "连接排队服务超时或中断（" + ex.Message + "），请检查网络后重试";
                return null;
            }
        }

        public static Dictionary<string, object> GetJson(string path, int timeoutMs, out int status, out string error)
        {
            error = "";
            status = 0;
            try
            {
                string resp = Net.Request("GET", BaseUrl + path, null, null, null, timeoutMs, out status, true);
                Dictionary<string, object> o = Net.ParseJson(resp);
                if (o == null) { error = "响应解析失败（HTTP " + status + "）"; return null; }
                return o;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        public static string Str(Dictionary<string, object> o, string key, string def)
        {
            if (o == null || !o.ContainsKey(key) || o[key] == null) return def;
            return Convert.ToString(o[key]);
        }

        public static int Int(Dictionary<string, object> o, string key, int def)
        {
            if (o == null || !o.ContainsKey(key) || o[key] == null) return def;
            try { return Convert.ToInt32(o[key]); } catch { return def; }
        }

        // v2 时段常量（服务端 periodId）
        public const string PeriodP1 = "p1";
        public const string PeriodP2 = "p2";
        public const string PeriodP3 = "p3";

        public static string PeriodName(string id)
        {
            if (id == PeriodP1) return "上午";
            if (id == PeriodP2) return "下午";
            if (id == PeriodP3) return "晚间";
            return id ?? "";
        }

        public static Dictionary<string, object> Join(string name, out string error)
        {
            return Join(name, "", out error);
        }

        public static Dictionary<string, object> Join(string name, string period, out string error)
        {
            int status;
            string body = "{\"clientId\":" + Quote(ClientId) + ",\"name\":" + Quote(name ?? "");
            if (!string.IsNullOrEmpty(period)) body += ",\"period\":" + Quote(period);
            body += "}";
            Dictionary<string, object> o = PostJson("/api/join", body, 10000, out status, out error);
            if (o == null) return null;
            string ticket = Str(o, "ticket", "");
            if (!string.IsNullOrEmpty(ticket)) { SetTicket(ticket); SetNotified(false); }
            return o;
        }

        // 未响应被跳过后的原位置恢复（每票 1 次，服务端校验 clientId）
        public static Dictionary<string, object> Reclaim(string ticket, out string error)
        {
            int status;
            string body = "{\"ticket\":" + Quote(ticket ?? "") + ",\"clientId\":" + Quote(ClientId) + "}";
            Dictionary<string, object> o = PostJson("/api/reclaim", body, 8000, out status, out error);
            if (o == null) return null;
            if (Str(o, "ok", "") == "True")
            {
                string tk = Str(o, "ticket", ticket);
                if (!string.IsNullOrEmpty(tk)) { SetTicket(tk); SetNotified(false); }
            }
            return o;
        }

        // 里程碑：全时段累计的成功服务名单（服务端已做昵称脱敏）
        public static Dictionary<string, object> Milestones(int limit, out string error)
        {
            int status;
            error = "";
            try
            {
                string resp = Net.Request("GET", BaseUrl + "/api/milestones?limit=" + limit, null, null, null, 8000, out status, true);
                Dictionary<string, object> o = Net.ParseJson(resp);
                if (o == null) { error = "响应解析失败（HTTP " + status + "）"; return null; }
                return o;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        public static Dictionary<string, object> Status(string ticket, out string error)
        {
            int status;
            return GetJson("/api/status?ticket=" + Uri.EscapeDataString(ticket ?? ""), 8000, out status, out error);
        }

        public static Dictionary<string, object> Respond(string ticket, out string error)
        {
            int status;
            string body = "{\"ticket\":" + Quote(ticket ?? "") + "}";
            return PostJson("/api/respond", body, 8000, out status, out error);
        }

        public static Dictionary<string, object> Leave(string ticket, out string error)
        {
            int status;
            string body = "{\"ticket\":" + Quote(ticket ?? "") + "}";
            return PostJson("/api/leave", body, 8000, out status, out error);
        }

#if ADMIN_BUILD
        // 群主端管理窗（不打开网页）：内嵌管理界面，走 /api/admin/*
        public static void OpenAdmin(IWin32Window owner)
        {
            AdminForm.ShowSingleton(owner);
        }

        // 管理员 token：launcher.ini 的 queue_admin_token 可选，否则用本机构建内嵌的 BuildConfig.AdminToken
        public static string AdminToken
        {
            get
            {
                string tk = Ini.Get("queue_admin_token", "");
                if (string.IsNullOrEmpty(tk)) tk = BuildConfig.AdminToken;
                return tk ?? "";
            }
        }

        // 调管理员端点：自动带 Authorization: Bearer <AdminToken>
        public static Dictionary<string, object> Admin(string method, string path, string json, out string error)
        {
            error = "";
            int status = 0;
            try
            {
                Dictionary<string, string> h = new Dictionary<string, string>();
                h["Authorization"] = "Bearer " + AdminToken;
                string resp = Net.Request(method, BaseUrl + path, method == "POST" ? "application/json" : null, json, h, 10000, out status, true);
                Dictionary<string, object> o = Net.ParseJson(resp);
                if (o == null) { error = "响应解析失败（HTTP " + status + "）"; return null; }
                if (status == 401) error = "管理 token 无效（HTTP 401）";
                return o;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }
#endif

        // C# 字符串 → JSON 字符串字面量（含引号）
        public static string Quote(string s)
        {
            if (s == null) s = "";
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }

    // 排队对话框：无需登录即可排队；置顶仅由管理员在管理端设置；
    // 排到后弹出提醒（置顶），60 秒内不响应自动跳过。提醒开关由服务端管理员统一控制。
    internal sealed class QueueForm : Form
    {
        static QueueForm instance;
        static readonly object Gate = new object();

        readonly float sc;
        int P(double v) { int r = (int)Math.Round(v * sc); return r < 1 && v > 0 ? 1 : r; }

        Label lblBig;
        Label lblPos;
        Label lblHint;
        TextBox txtName;
        Button btnJoin;
        Button btnLeave;
        Button btnRespond;
        Button btnReclaim;
        Button btnClose;
        Button btnP1;
        Button btnP2;
        Button btnP3;
        TextBox txtLog;
        System.Windows.Forms.Timer tick;
        string ticket;
        string lastState = "";
        DateTime deadline = DateTime.MinValue;
        DateTime lastPollAt = DateTime.MinValue;
        bool polling;

        // v2：时段选择 + 未响应恢复原位置
        string selectedPeriod = RemoteQueue.PeriodP1;
        bool periodPickedByUser;
        string activePeriod = "";
        bool idleSnapshotPolling;
        string periodName1 = "上午", periodName2 = "下午", periodName3 = "晚间";
        string periodHours1 = "08:00-12:00", periodHours2 = "13:00-18:00", periodHours3 = "19:00-22:00";
        bool periodOpen1, periodOpen2, periodOpen3;
        bool reclaimMode;
        bool reclaiming;
        DateTime reclaimDeadline = DateTime.MinValue;
        bool reclaimNotifiedShown;
        string reclaimPeriodLabel = "";
        Label lblMile;
        TextBox txtMile;
        bool milePolling;
        int mileTotal = -1;
        string mileSig = "";

        public static QueueForm Current { get { return instance; } }

        public static void ShowSingleton(IWin32Window owner)
        {
            QueueForm inst;
            lock (Gate)
            {
                if (instance != null && !instance.IsDisposed)
                {
                    inst = instance;
                    PeerWindows.ActivatePeer(inst);
                    return;
                }
                instance = new QueueForm();
                inst = instance;
            }
            PeerWindows.ShowPeer(inst, true);
        }

        public QueueForm()
        {
            sc = Dpi.Scale();
            if (sc <= 0f) sc = 1f;

            Text = "远程操作 · 排队";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            ClientSize = new Size(P(560), P(778));
            BackColor = Ui.Page;
            Font = new Font("Microsoft YaHei UI", 10f);
            DoubleBuffered = true;
            UiKit.ApplyIcon(this, UiKit.Skin());

            // 顶栏：图标 + 标题 + 副标题（与主窗/教程窗一致）
            PictureBox ico = new PictureBox();
            ico.Location = new Point(P(20), P(14));
            ico.Size = new Size(P(22), P(22));
            ico.SizeMode = PictureBoxSizeMode.Zoom;
            ico.BackColor = Color.Transparent;
            try { ico.Image = Mascot.IcoBitmap(UiKit.Skin(), 128); } catch { }
            Controls.Add(ico);

            Label head = new Label();
            head.AutoSize = true;
            head.Text = "远程操作 · 排队";
            head.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            head.ForeColor = Ui.Ink;
            head.Location = new Point(P(50), P(10));
            Controls.Add(head);

            Label sub = new Label();
            sub.AutoSize = false;
            sub.Size = new Size(P(490), P(34));
            sub.Location = new Point(P(50), P(38));
            sub.ForeColor = Ui.Sub;
            sub.Font = new Font("Microsoft YaHei UI", 9f);
            sub.Text = "免费排队，无需登录 · 排到后提醒，60 秒内不响应自动跳过";
            Controls.Add(sub);

            // 状态区：发丝线分隔，突出当前排队状态
            Panel ruleTop = new Panel();
            ruleTop.Location = new Point(P(20), P(78));
            ruleTop.Size = new Size(P(520), 1);
            ruleTop.BackColor = Ui.Hair;
            Controls.Add(ruleTop);

            lblBig = new Label();
            lblBig.AutoSize = false;
            lblBig.Size = new Size(P(520), P(44));
            lblBig.Location = new Point(P(20), P(92));
            lblBig.Font = new Font("Microsoft YaHei UI", 18f, FontStyle.Bold);
            lblBig.ForeColor = Ui.Blue;
            lblBig.Text = "未在排队";
            lblBig.AutoEllipsis = true;
            Controls.Add(lblBig);

            lblPos = new Label();
            lblPos.AutoSize = false;
            lblPos.Size = new Size(P(520), P(54));
            lblPos.Location = new Point(P(20), P(140));
            lblPos.Font = new Font("Microsoft YaHei UI", 9.5f);
            lblPos.ForeColor = Ui.Sub;
            lblPos.Text = "正在连接排队服务…";
            lblPos.AutoEllipsis = false;
            Controls.Add(lblPos);

            Panel ruleMid = new Panel();
            ruleMid.Location = new Point(P(20), P(204));
            ruleMid.Size = new Size(P(520), 1);
            ruleMid.BackColor = Ui.Hair;
            Controls.Add(ruleMid);

            // 输入区：昵称（发丝线套框输入）
            Label nameHead = new Label();
            nameHead.AutoSize = true;
            nameHead.Text = "昵称（可选）";
            nameHead.ForeColor = Ui.Sub;
            nameHead.Font = new Font("Microsoft YaHei UI", 9f);
            nameHead.Location = new Point(P(20), P(220));
            Controls.Add(nameHead);

            txtName = UiKit.LineInput(this, sc, 20, 240, 140, 30);
            txtName.Text = Ini.Get("queue_name", "");

            // v2 时段选择：三个独立时段（p1 上午 / p2 下午 / p3 晚间），状态来自 status.snapshot.periods
            btnP1 = MakeBtn("上午", 0, 0, 160);
            btnP2 = MakeBtn("下午", 0, 0, 160);
            btnP3 = MakeBtn("晚间", 0, 0, 160);
            btnP1.Location = new Point(P(20), P(280));
            btnP2.Location = new Point(P(193), P(280));
            btnP3.Location = new Point(P(366), P(280));
            btnP1.Size = new Size(P(160), P(32));
            btnP2.Size = new Size(P(160), P(32));
            btnP3.Size = new Size(P(160), P(32));
            btnP1.Click += (o, e) => PickPeriod(RemoteQueue.PeriodP1);
            btnP2.Click += (o, e) => PickPeriod(RemoteQueue.PeriodP2);
            btnP3.Click += (o, e) => PickPeriod(RemoteQueue.PeriodP3);
            Controls.Add(btnP1);
            Controls.Add(btnP2);
            Controls.Add(btnP3);

            btnJoin = UiKit.Primary("加入排队", sc, 20, 326, 140, 32);
            btnJoin.Click += (o, e) => DoJoin();
            Controls.Add(btnJoin);

            btnRespond = UiKit.Primary("立即响应", sc, 170, 326, 170, 32);
            btnRespond.Enabled = false;
            btnRespond.Click += (o, e) => DoRespond();
            Controls.Add(btnRespond);

            btnLeave = UiKit.Ghost("取消排队", sc, 350, 326, 100, 32);
            btnLeave.Enabled = false;
            btnLeave.Click += (o, e) => DoLeave();
            Controls.Add(btnLeave);

            btnReclaim = UiKit.Primary("恢复原位置", sc, 170, 326, 170, 32);
            btnReclaim.Enabled = false;
            btnReclaim.Visible = false;
            btnReclaim.Click += (o, e) => DoReclaim();
            Controls.Add(btnReclaim);

            lblHint = new Label();
            lblHint.AutoSize = false;
            lblHint.Size = new Size(P(520), P(54));
            lblHint.Location = new Point(P(20), P(370));
            lblHint.ForeColor = Ui.Red;
            lblHint.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            lblHint.Text = "";
            lblHint.AutoEllipsis = false;
            Controls.Add(lblHint);

            // 日志区：白底发丝线框
            FramePanel logFrame = UiKit.Frame(this, sc, 20, 430, 520, 130, Color.White);
            txtLog = new TextBox();
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.WordWrap = true;
            txtLog.BorderStyle = BorderStyle.None;
            txtLog.BackColor = Color.White;
            txtLog.ForeColor = Ui.Grey;
            txtLog.Font = new Font("Consolas", 9f);
            txtLog.Location = new Point(P(10), P(8));
            txtLog.Size = new Size(P(498), P(112));
            logFrame.Controls.Add(txtLog);

            // 成功服务里程碑：全时段累计 + 最近名单（昵称后两字已脱敏为 xx）
            lblMile = new Label();
            lblMile.AutoSize = false;
            lblMile.Size = new Size(P(520), P(22));
            lblMile.Location = new Point(P(20), P(568));
            lblMile.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            lblMile.ForeColor = Ui.Ink;
            lblMile.Text = "成功服务里程碑 · 加载中…";
            Controls.Add(lblMile);

            FramePanel mileFrame = UiKit.Frame(this, sc, 20, 594, 520, 112, Color.White);
            txtMile = new TextBox();
            txtMile.Multiline = true;
            txtMile.ReadOnly = true;
            txtMile.ScrollBars = ScrollBars.Vertical;
            txtMile.WordWrap = false;
            txtMile.BorderStyle = BorderStyle.None;
            txtMile.BackColor = Color.White;
            txtMile.ForeColor = Ui.Grey;
            txtMile.Font = new Font("Microsoft YaHei UI", 9f);
            txtMile.Location = new Point(P(10), P(8));
            txtMile.Size = new Size(P(498), P(96));
            mileFrame.Controls.Add(txtMile);

            btnClose = UiKit.Ghost("关闭", sc, 450, 722, 90, 30);
            btnClose.Click += (o, e) => { Close(); };
            Controls.Add(btnClose);

#if ADMIN_BUILD
            if (!string.IsNullOrEmpty(BuildConfig.AdminToken))
            {
                Button btnAdmin = UiKit.Ghost("群主端管理", sc, 330, 722, 110, 30);
                btnAdmin.Click += (o, e) => { RemoteQueue.OpenAdmin(this); };
                Controls.Add(btnAdmin);
            }
#endif

            ticket = RemoteQueue.GetTicket();
            tick = new System.Windows.Forms.Timer();
            tick.Interval = 1000;
            tick.Tick += (o, e) => PollTick();
            tick.Start();
            Shown += (o, e) =>
            {
                AppendLog("排队服务已连接");
                if (!string.IsNullOrEmpty(ticket)) { AppendLog("已恢复上次的排队票据：" + ticket); }
                PollTick();
                RefreshMilestones();
            };
            FormClosed += (o, e) =>
            {
                if (tick != null) { tick.Stop(); tick.Dispose(); }
                lock (Gate) { if (instance == this) instance = null; }
            };
        }

        Button MakeBtn(string text, int x, int y, int w)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(w, P(28));
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Ui.BtnBorder;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xF5, 0xF8, 0xFC);
            b.BackColor = Ui.Page;
            b.ForeColor = Ui.Grey;
            b.Font = new Font("Microsoft YaHei UI", 9.5f);
            b.Cursor = Cursors.Hand;
            return b;
        }

        void AppendLog(string s)
        {
            txtLog.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + s + Environment.NewLine);
        }

        void PickPeriod(string id)
        {
            selectedPeriod = id;
            periodPickedByUser = true;
            ApplyPeriodButtons();
        }

        // 排到时把「立即响应」按钮恢复成唯一的蓝色主按钮：图标、文字、置前一起做，避免用户找不到。
        void SetRespondHot(bool hot)
        {
            if (btnRespond == null) return;
            btnRespond.Enabled = hot;
            if (hot)
            {
                btnRespond.Text = "排到了！立即响应";
                btnRespond.BackColor = Ui.Blue;
                btnRespond.ForeColor = Color.White;
                btnRespond.FlatAppearance.BorderSize = 0;
                btnRespond.FlatAppearance.MouseOverBackColor = Color.FromArgb(0x1F, 0x63, 0xD6);
                btnRespond.FlatAppearance.MouseDownBackColor = Color.FromArgb(0x1A, 0x55, 0xBB);
                btnRespond.BringToFront();
            }
            else
            {
                btnRespond.Text = "立即响应";
                btnRespond.BackColor = Ui.Page;
                btnRespond.ForeColor = Ui.Sub;
                btnRespond.FlatAppearance.BorderSize = 1;
                btnRespond.FlatAppearance.BorderColor = Ui.BtnBorder;
                btnRespond.FlatAppearance.MouseOverBackColor = Ui.HoverBg;
                btnRespond.FlatAppearance.MouseDownBackColor = Ui.PressBg;
            }
        }

        static bool DictBool(Dictionary<string, object> o, string key, bool def)
        {
            if (o == null || !o.ContainsKey(key) || o[key] == null) return def;
            if (o[key] is bool) return (bool)o[key];
            string s = Convert.ToString(o[key]);
            if (s == "True" || s == "true") return true;
            if (s == "False" || s == "false") return false;
            return def;
        }

        static Dictionary<string, object> SubDict(Dictionary<string, object> o, string key)
        {
            if (o == null || !o.ContainsKey(key) || o[key] == null) return null;
            return o[key] as Dictionary<string, object>;
        }

        // 读取 status 返回的 snapshot.periods；缺失时回退写死 p1/p2/p3
        void ApplyPeriods(Dictionary<string, object> snapshot)
        {
            string act = "";
            bool foundAny = false;
            if (snapshot != null && snapshot.ContainsKey("activePeriod") && snapshot["activePeriod"] != null)
            {
                Dictionary<string, object> actD = snapshot["activePeriod"] as Dictionary<string, object>;
                if (actD != null) act = RemoteQueue.Str(actD, "id", "");
                else act = Convert.ToString(snapshot["activePeriod"]);
            }
            if (snapshot != null)
            {
                object periodsRaw = snapshot.ContainsKey("periods") ? snapshot["periods"] : null;
                System.Collections.IEnumerable en = periodsRaw as System.Collections.IEnumerable;
                if (en != null)
                {
                    foreach (object item in en)
                    {
                        Dictionary<string, object> pd = item as Dictionary<string, object>;
                        if (pd == null) continue;
                        string id = RemoteQueue.Str(pd, "id", "");
                        string name = RemoteQueue.Str(pd, "name", RemoteQueue.PeriodName(id));
                        string hours = RemoteQueue.Str(pd, "start", "") + "-" + RemoteQueue.Str(pd, "end", "");
                        bool open = DictBool(pd, "open", false);
                        bool isActive = DictBool(pd, "active", false);
                        if (isActive && act == "") act = id;
                        ApplyPeriodInfo(id, name, hours, open);
                        foundAny = true;
                    }
                }
            }
            if (!foundAny)
            {
                ApplyPeriodInfo(RemoteQueue.PeriodP1, "上午", "08:00-12:00", false);
                ApplyPeriodInfo(RemoteQueue.PeriodP2, "下午", "13:00-18:00", false);
                ApplyPeriodInfo(RemoteQueue.PeriodP3, "晚间", "19:00-22:00", false);
                act = RemoteQueue.PeriodP1;
            }
            activePeriod = act;
            // 未手动选时段时，跟随服务端给出的「现在点加入会排到哪段」；只有旧版服务端没有该字段时才退回 activePeriod。
            string jp = "";
            if (snapshot != null) jp = RemoteQueue.Str(snapshot, "joinPeriod", "");
            if (!periodPickedByUser)
            {
                if (jp != "") selectedPeriod = jp;
                else if (act != "") selectedPeriod = act;
            }
            ApplyPeriodButtons();
        }

        void ApplyPeriodInfo(string id, string name, string hours, bool open)
        {
            if (id == RemoteQueue.PeriodP1) { periodName1 = name; periodHours1 = hours; periodOpen1 = open; }
            else if (id == RemoteQueue.PeriodP2) { periodName2 = name; periodHours2 = hours; periodOpen2 = open; }
            else if (id == RemoteQueue.PeriodP3) { periodName3 = name; periodHours3 = hours; periodOpen3 = open; }
        }

        void ApplyPeriodButtons()
        {
            StylePeriodButton(btnP1, periodName1, periodHours1, periodOpen1, RemoteQueue.PeriodP1 == selectedPeriod);
            StylePeriodButton(btnP2, periodName2, periodHours2, periodOpen2, RemoteQueue.PeriodP2 == selectedPeriod);
            StylePeriodButton(btnP3, periodName3, periodHours3, periodOpen3, RemoteQueue.PeriodP3 == selectedPeriod);
            bool busy = !string.IsNullOrEmpty(ticket) || reclaimMode;
            btnP1.Enabled = !busy;
            btnP2.Enabled = !busy;
            btnP3.Enabled = !busy;
        }

        bool PeriodIsOpenNow(string id)
        {
            if (id == RemoteQueue.PeriodP2) return periodOpen2;
            if (id == RemoteQueue.PeriodP3) return periodOpen3;
            return periodOpen1;
        }

        void StylePeriodButton(Button b, string name, string hours, bool open, bool selected)
        {
            if (b == null) return;
            b.Text = name + " " + hours + "\r\n" + (open ? "● 叫号中" : "○ 可先排 · 到点叫号") + (selected ? "  [已选]" : "");
            b.BackColor = selected ? Color.FromArgb(0xE8, 0xF1, 0xFF) : Ui.Page;
            b.ForeColor = selected ? Ui.Blue : (open ? Ui.Green : Ui.Sub);
            b.FlatAppearance.BorderColor = selected ? Ui.Blue : Ui.BtnBorder;
        }

        void DoJoin()
        {
            string name = txtName.Text.Trim();
            // v5.9.58：用户没手动点时段时不发送 period，让服务端按当前可排时段解析
            string period = periodPickedByUser ? selectedPeriod : "";
            Ini.Set("queue_name", name);
            btnJoin.Enabled = false;
            Thread t = new Thread(() =>
            {
                string err;
                Dictionary<string, object> o = RemoteQueue.Join(name, period, out err);
                BeginInvoke(new Action(() =>
                {
                    btnJoin.Enabled = true;
                    if (o == null)
                    {
                        AppendLog("加入失败：" + err);
                        lblHint.ForeColor = Ui.Red;
                        lblHint.Text = "请求失败：" + err;
                        return;
                    }
                    string e2 = RemoteQueue.Str(o, "error", "");
                    if (RemoteQueue.Str(o, "ok", "") != "True")
                    {
                        string msg = "加入失败";
                        if (e2 == "queue_full") msg = "队列已满（最多 " + RemoteQueue.Int(o, "maxQueue", 500) + " 人），请稍后再试";
                        else if (e2 == "invalid_period") msg = "所选时段无效，请重新选择时段";
                        else if (e2 != "") msg = "加入失败：" + e2;
                        lblHint.ForeColor = Ui.Red;
                        lblHint.Text = msg;
                        AppendLog(msg);
                        return;
                    }
                    ticket = RemoteQueue.Str(o, "ticket", "");
                    string pj = RemoteQueue.Str(o, "period", "");
                    if (pj != "") selectedPeriod = pj;
                    reclaimMode = false;
                    reclaiming = false;
                    reclaimDeadline = DateTime.MinValue;
                    lastState = "";
                    deadline = DateTime.MinValue;
                    RemoteQueue.SetNotified(false);
                    btnReclaim.Visible = false;
                    btnReclaim.Enabled = false;
                    btnRespond.Visible = true;
                    AppendLog("已加入排队，票据 " + ticket);
                    PollTick();
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void DoLeave()
        {
            if (string.IsNullOrEmpty(ticket)) return;
            string tk = ticket;
            Thread t = new Thread(() =>
            {
                string err;
                RemoteQueue.Leave(tk, out err);
                BeginInvoke(new Action(() =>
                {
                    ticket = "";
                    RemoteQueue.SetTicket("");
                    RemoteQueue.SetNotified(false);
                    lastState = "";
                    ClearReclaimUi();
                    lblBig.Text = "未在排队";
                    lblBig.ForeColor = Ui.Blue;
                    lblPos.Text = "已取消排队。";
                    lblHint.Text = "";
                    SetRespondHot(false);
                    btnRespond.Visible = true;
                    btnLeave.Enabled = false;
                    btnJoin.Enabled = true;
                    ApplyPeriodButtons();
                    AppendLog("已取消排队");
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void DoRespond()
        {
            if (string.IsNullOrEmpty(ticket)) return;
            string tk = ticket;
            btnRespond.Enabled = false;
            Thread t = new Thread(() =>
            {
                string err;
                Dictionary<string, object> o = RemoteQueue.Respond(tk, out err);
                BeginInvoke(new Action(() =>
                {
                    if (o != null && RemoteQueue.Str(o, "ok", "") == "True")
                    {
                        // 响应成功后立刻切成「已响应」状态并把按钮置灰，不等下一次轮询。
                        lastState = "responded";
                        SetRespondHot(false);
                        btnRespond.Enabled = false;
                        lblBig.Text = "已响应 · 等待管理员确认";
                        lblBig.ForeColor = Ui.Green;
                        AppendLog("请立即QQ私聊管理员发送UU远程链接，若没有联系方式请扫欢迎页的二维码，在进群验证的问题中进群");
                        lblHint.Text = "请立即QQ私聊管理员发送UU远程链接，\n若没有联系方式请扫欢迎页的二维码，在进群验证的问题中进群";
                        lblHint.ForeColor = Ui.Green;
                        PollTick();
                    }
                    else
                    {
                        SetRespondHot(false);
                        lblHint.Text = "响应失败：" + (string.IsNullOrEmpty(err) ? "可能已超时被跳过" : err);
                        lblHint.ForeColor = Ui.Red;
                    }
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void DoReclaim()
        {
            if (string.IsNullOrEmpty(ticket) || reclaiming) return;
            string tk = ticket;
            reclaiming = true;
            btnReclaim.Enabled = false;
            lblHint.ForeColor = Ui.Sub;
            lblHint.Text = "正在恢复原位置…";
            Thread t = new Thread(() =>
            {
                string err;
                Dictionary<string, object> o = RemoteQueue.Reclaim(tk, out err);
                BeginInvoke(new Action(() =>
                {
                    reclaiming = false;
                    if (o == null)
                    {
                        btnReclaim.Enabled = true;
                        lblHint.ForeColor = Ui.Red;
                        lblHint.Text = "恢复失败：" + err;
                        AppendLog("恢复原位置失败：" + err);
                        return;
                    }
                    string e2 = RemoteQueue.Str(o, "error", "");
                    if (RemoteQueue.Str(o, "ok", "") != "True")
                    {
                        string msg = "恢复失败";
                        if (e2 == "reclaim_expired") msg = "恢复窗口已过期，请重新排队";
                        else if (e2 == "reclaim_used") msg = "该票已使用过恢复机会，请重新排队";
                        else if (e2 == "reclaim_not_skipped") msg = "当前状态不可恢复（未被跳过）";
                        else if (e2 == "reclaim_not_found") msg = "未找到可恢复的票据";
                        else if (e2 != "") msg = "恢复失败：" + e2;
                        lblHint.ForeColor = Ui.Red;
                        lblHint.Text = msg;
                        AppendLog(msg);
                        if (e2 == "reclaim_expired" || e2 == "reclaim_used" || e2 == "reclaim_not_found")
                        {
                            // 不可恢复：清票回可重新排队状态
                            ticket = "";
                            ClearReclaimUi();
                            reclaimNotifiedShown = false;
                            RemoteQueue.SetTicket("");
                            RemoteQueue.SetNotified(false);
                            lblBig.Text = "未在排队";
                            lblBig.ForeColor = Ui.Blue;
                            lblPos.Text = "可重新排队。";
                            btnLeave.Enabled = false;
                            btnJoin.Enabled = true;
                            lastState = "";
                            ApplyPeriodButtons();
                        }
                        return;
                    }
                    // 恢复成功：重新进入排队
                    ticket = RemoteQueue.Str(o, "ticket", tk);
                    string pj = RemoteQueue.Str(o, "period", "");
                    if (pj != "") selectedPeriod = pj;
                    int pos = RemoteQueue.Int(o, "position", 0);
                    ClearReclaimUi();
                    reclaimNotifiedShown = false;
                    lastState = "";
                    deadline = DateTime.MinValue;
                    RemoteQueue.SetNotified(false);
                    lblHint.ForeColor = Ui.Green;
                    lblHint.Text = "已恢复原位置，排队位置第 " + pos + " 位";
                    AppendLog("已恢复原位置，位置第 " + pos + " 位");
                    PollTick();
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void RefreshMilestones()
        {
            if (milePolling) return;
            milePolling = true;
            Thread t = new Thread(() =>
            {
                string err;
                Dictionary<string, object> o = RemoteQueue.Milestones(20, out err);
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        milePolling = false;
                        if (o == null) return;
                        ApplyMilestones(o);
                    }));
                }
                catch { milePolling = false; }
            });
            t.IsBackground = true;
            t.Start();
        }

        static string MileDur(long ms)
        {
            long s = Math.Max(0, ms / 1000);
            if (s < 60) return s + " 秒";
            long m = s / 60, sec = s % 60;
            if (m < 60) return m + " 分 " + sec.ToString("00") + " 秒";
            return (m / 60) + " 小时 " + (m % 60) + " 分";
        }

        void ApplyMilestones(Dictionary<string, object> o)
        {
            int total = RemoteQueue.Int(o, "total", 0);
            object arrRaw = o.ContainsKey("milestones") ? o["milestones"] : null;
            System.Collections.IEnumerable en = arrRaw as System.Collections.IEnumerable;
            StringBuilder sb = new StringBuilder();
            int n = 0;
            if (en != null)
            {
                foreach (object item in en)
                {
                    Dictionary<string, object> m = item as Dictionary<string, object>;
                    if (m == null) continue;
                    n++;
                    string seq = RemoteQueue.Str(m, "seq", "?");
                    string name = RemoteQueue.Str(m, "name", "匿名用户");
                    string pn = RemoteQueue.Str(m, "periodName", RemoteQueue.PeriodName(RemoteQueue.Str(m, "periodId", "")));
                    string day = RemoteQueue.Str(m, "day", "");
                    long dur = 0;
                    if (m.ContainsKey("durationMs") && m["durationMs"] != null) { try { dur = Convert.ToInt64(m["durationMs"]); } catch { } }
                    bool rec = RemoteQueue.Str(m, "reclaimed", "") == "True";
                    sb.Append("#").Append(seq).Append("  ").Append(name).Append("  ·  ").Append(pn).Append("  ·  ").Append(day.Length >= 5 ? day.Substring(5) : day).Append("  ·  服务 ").Append(MileDur(dur));
                    if (rec) sb.Append("  [恢复过]");
                    sb.Append(Environment.NewLine);
                }
            }
            if (n == 0) sb.Append("还没有成功服务的记录：QQ管理员点「完成」后会出现在这里。");
            string text = sb.ToString();
            lblMile.Text = "成功服务里程碑 · 全时段累计已服务 " + total + " 人";
            if (mileTotal != total || mileSig != text)
            {
                mileTotal = total;
                mileSig = text;
                txtMile.Text = text;
                txtMile.SelectionStart = 0;
                txtMile.SelectionLength = 0;
            }
        }

        void PollTick()
        {
            if (!milePolling) RefreshMilestones();
            if (polling) { UpdateCountdown(); return; }
        if (string.IsNullOrEmpty(ticket))
        {
            // v5.9.58：空闲（无票据）时轮询服务端 snapshot，让默认时段与按钮高亮跟随 joinPeriod
            if (!idleSnapshotPolling)
            {
                idleSnapshotPolling = true;
                Thread it = new Thread(() =>
                {
                    string ierr;
                    Dictionary<string, object> io = RemoteQueue.Status("", out ierr);
                    if (IsDisposed) return;
                    try { BeginInvoke(new Action(() => { idleSnapshotPolling = false; if (io != null && string.IsNullOrEmpty(ticket)) ApplyPeriods(SubDict(io, "snapshot")); })); }
                    catch { idleSnapshotPolling = false; }
                });
                it.IsBackground = true;
                it.Start();
            }
            UpdateCountdown(); return;
        }
            if (reclaiming) { UpdateCountdown(); return; }
            polling = true;
            string tk = ticket;
            Thread t = new Thread(() =>
            {
                string err;
                Dictionary<string, object> o = RemoteQueue.Status(tk, out err);
                if (IsDisposed) return;
                BeginInvoke(new Action(() =>
                {
                    polling = false;
                    if (o == null)
                    {
                        lblPos.Text = "服务暂不可达：" + err + "（3 秒后重试）";
                        return;
                    }
                    ApplyStatus(o);
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void ClearReclaimUi()
        {
            reclaimMode = false;
            reclaiming = false;
            reclaimDeadline = DateTime.MinValue;
            if (btnReclaim != null) { btnReclaim.Visible = false; btnReclaim.Enabled = false; }
            if (btnRespond != null) btnRespond.Visible = true;
        }

        void ApplyStatus(Dictionary<string, object> o)
        {
            ApplyPeriods(SubDict(o, "snapshot"));
            string st = RemoteQueue.Str(o, "state", "");
            bool found = RemoteQueue.Str(o, "found", "") == "True";
            bool notifyOn = RemoteQueue.Str(o, "notifyEnabled", "True") != "False";

            // v2：未响应被移出队列但可恢复原位置（skipped + reclaim.eligible）
            if (!found && st == "skipped")
            {
                Dictionary<string, object> rc = SubDict(o, "reclaim");
                bool eligible = rc != null && DictBool(rc, "eligible", false);
                if (eligible)
                {
                    DateTime now = DateTime.Now;
                    long secLeft = -1;
                    if (rc.ContainsKey("secondsLeft") && rc["secondsLeft"] != null)
                    { try { secLeft = Convert.ToInt64(rc["secondsLeft"]); } catch { secLeft = -1; } }
                    if (secLeft < 0)
                    {
                        long ddl = 0;
                        if (rc.ContainsKey("deadline") && rc["deadline"] != null)
                        { try { ddl = Convert.ToInt64(rc["deadline"]); } catch { ddl = 0; } }
                        secLeft = ddl > 0 ? Math.Max(0, (long)((ddl - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) / 1000)) : 0;
                    }
                    // 每次轮询用服务端 secondsLeft 校准本地倒计时
                    reclaimDeadline = now.AddSeconds(secLeft);
                    bool wasMode = reclaimMode;
                    reclaimMode = true;
                    string pj = RemoteQueue.Str(rc, "period", "");
                    string pn = RemoteQueue.Str(rc, "periodName", "");
                    if (pn == "" && pj != "") pn = RemoteQueue.PeriodName(pj);
                    lblBig.Text = "因未响应被移出队列";
                    lblBig.ForeColor = Ui.Red;
                    reclaimPeriodLabel = pn != "" ? pn + "时段 · " : "";
                    lblPos.Text = reclaimPeriodLabel + "原位置保留，5 分钟内可恢复（剩 " + Math.Max(0, secLeft) + " 秒），超时后需重新排队。";
                    lblHint.ForeColor = Ui.Red;
                    lblHint.Text = "倒计时结束将自动清除票据，可重新点「加入排队」。";
                    btnRespond.Visible = false;
                    btnRespond.Enabled = false;
                    btnReclaim.Visible = true;
                    btnReclaim.Enabled = !reclaiming;
                    btnReclaim.Text = "恢复原位置（剩 " + Math.Max(0, (int)secLeft) + "s）";
                    btnLeave.Enabled = true;
                    btnJoin.Enabled = true;
                    ApplyPeriodButtons();
                    if (!wasMode || lastState != "skipped")
                    {
                        AppendLog("因未响应被移出队列，原位置保留 " + Math.Max(0, secLeft) + " 秒，可点「恢复原位置」");
                        if (!reclaimNotifiedShown)
                        {
                            reclaimNotifiedShown = true;
                            Reminder.Popup(this, "未响应提醒", "你因为未响应被移出队列，5 分钟内可点恢复原位置");
                        }
                    }
                    lastState = "skipped";
                    return;
                }
            }

            if (!found || st == "done" || st == "skipped" || st == "left")
            {
                if (st == "skipped")
                {
                    AppendLog("超时未响应，已自动跳过（可重新排队）");
                    lblHint.ForeColor = Ui.Red;
                    lblHint.Text = "已移出队列（恢复窗口已结束或已使用）。可重新点「加入排队」。";
                }
                else if (st == "done") AppendLog("本次远程操作已完成");
                lblBig.Text = "未在排队";
                lblBig.ForeColor = Ui.Blue;
                lblPos.Text = st == "skipped" ? "可重新排队。" : "排队已结束。";
                SetRespondHot(false);
                btnRespond.Visible = true;
                btnLeave.Enabled = false;
                btnJoin.Enabled = true;
                ClearReclaimUi();
                reclaimNotifiedShown = false;
                RemoteQueue.SetTicket("");
                RemoteQueue.SetNotified(false);
                ticket = "";
                lastState = "";
                ApplyPeriodButtons();
                return;
            }
            if (reclaimMode) ClearReclaimUi();
            reclaimNotifiedShown = false;
            int pos = RemoteQueue.Int(o, "position", 0);
            int ahead = RemoteQueue.Int(o, "ahead", 0);
            int waitN = RemoteQueue.Int(o, "waitingCount", 0);
            int turn = RemoteQueue.Int(o, "turnSeconds", 60);
            bool priority = RemoteQueue.Str(o, "priority", "") == "True";

            if (st == "offered" || st == "serving" || (found && pos == 0))
            {
                DateTime now = DateTime.Now;
                // 倒计时以服务端 remainingMs 为准：关窗重开、轮询刷新都不会把响应窗口重新攒满
                long remMs = -1;
                if (o.ContainsKey("current") && o["current"] != null)
                {
                    Dictionary<string, object> cur = o["current"] as Dictionary<string, object>;
                    if (cur != null && cur.ContainsKey("remainingMs") && cur["remainingMs"] != null)
                    { try { remMs = Convert.ToInt64(cur["remainingMs"]); } catch { remMs = -1; } }
                }
                if (st == "offered" && lastState != "offered")
                {
                    deadline = remMs >= 0 ? now.AddMilliseconds(remMs) : now.AddSeconds(turn);
                    AppendLog("排到了！请在 " + (remMs >= 0 ? Math.Max(1, (int)(remMs / 1000)) : turn) + " 秒内点「立即响应」");
                }
                if (st == "responded" && lastState != "responded")
                {
                    deadline = remMs >= 0 ? now.AddMilliseconds(remMs) : now.AddSeconds(turn);
                    AppendLog("请立即QQ私聊管理员发送UU远程链接，若没有联系方式请扫欢迎页的二维码，在进群验证的问题中进群");
                }
                // 每次轮询都用服务端剩余时间校准，避免关窗重开/时钟漂移
                if ((st == "offered" || st == "responded") && remMs >= 0) deadline = now.AddMilliseconds(remMs);
                int rem = Math.Max(0, (int)(deadline - now).TotalSeconds);
                SetRespondHot(st == "offered");
                if (st == "offered") btnRespond.Text = "排到了！立即响应（剩 " + rem + "s）";
                if (st == "serving") { lblBig.Text = "已确认 · 等待远程接入"; lblBig.ForeColor = Ui.Green; }
                else if (st == "responded") { lblBig.Text = "已响应 · 等待管理员确认"; lblBig.ForeColor = Ui.Green; }
                else { lblBig.Text = "轮到你了！" + rem + " 秒内响应"; lblBig.ForeColor = Ui.Red; }
                lblPos.Text = st == "serving" ? "管理员已确认，远程师傅马上接入，请保持窗口打开。" :
                    st == "responded" ? "请立即QQ私聊管理员发送UU远程链接，\n若没有联系方式请扫欢迎页的二维码，在进群验证的问题中进群" :
                    turn + " 秒内不响应会自动跳过；点「立即响应」保留位置。";
                btnLeave.Enabled = true;
                btnJoin.Enabled = false;
                lastState = st;
                if (!RemoteQueue.NotifiedThisTurn && st == "offered")
                {
                    RemoteQueue.SetNotified(true);
                    Reminder.Popup(this, "排到你了", "远程操作队伍排到你了，请在 " + turn + " 秒内回到 launcher 窗口点「立即响应」，否则自动跳过。");
                }
                return;
            }
            lblBig.Text = "排队中 · 你排在第 " + pos + " 位" + (priority ? "（管理员置顶）" : "");
            lblBig.ForeColor = Ui.Blue;
            string waitTxt = "前面还有 " + ahead + " 人 · 等待队列共 " + waitN + " 人";
            if (!notifyOn) waitTxt += " · 师傅休息中，恢复后才叫号";
            else if (!PeriodIsOpenNow(selectedPeriod)) waitTxt += " · 未到叫号时间，已排好，到点按序叫号。";
            else waitTxt += " · 排到后会提醒。";
            lblPos.Text = waitTxt;
            SetRespondHot(false);
            btnLeave.Enabled = true;
            btnJoin.Enabled = false;
            lastState = st;
        }

        void UpdateCountdown()
        {
            if (reclaimMode)
            {
                int left = Math.Max(0, (int)Math.Ceiling((reclaimDeadline - DateTime.Now).TotalSeconds));
                if (left > 0)
                {
                    btnReclaim.Text = "恢复原位置（剩 " + left + "s）";
                    lblPos.Text = reclaimPeriodLabel + "原位置保留，5 分钟内可恢复（剩 " + left + " 秒），超时后需重新排队。";
                }
                else
                {
                    // 倒计时结束：自动清票，显示可重新排队
                    ClearReclaimUi();
                    reclaimNotifiedShown = false;
                    ticket = "";
                    lastState = "";
                    RemoteQueue.SetTicket("");
                    RemoteQueue.SetNotified(false);
                    lblBig.Text = "未在排队";
                    lblBig.ForeColor = Ui.Blue;
                    lblPos.Text = "恢复窗口已结束，可重新点「加入排队」。";
                    lblHint.ForeColor = Ui.Red;
                    lblHint.Text = "倒计时结束，票据已清除。可重新排队。";
                    btnLeave.Enabled = false;
                    SetRespondHot(false);
                    btnRespond.Visible = true;
                    btnJoin.Enabled = true;
                    ApplyPeriodButtons();
                    AppendLog("恢复倒计时结束，已清除票据");
                }
                return;
            }
            if (deadline == DateTime.MinValue) return;
            if (lastState != "offered") return;
            int rem = Math.Max(0, (int)(deadline - DateTime.Now).TotalSeconds);
            lblBig.Text = "轮到你了！" + rem + " 秒内响应";
        }
    }

    // 桌面提醒：托盘气泡；点击气泡可打开排队窗。
    internal static class Reminder
    {
        static NotifyIcon tray;
        static QueueForm hooked;

        static void EnsureTray()
        {
            if (tray != null) return;
            tray = new NotifyIcon();
            try
            {
                Icon ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ico != null) tray.Icon = ico;
            }
            catch { }
            tray.Text = "DSH 启动器 · 远程操作";
            tray.Visible = true;
        }

        public static void Popup(QueueForm owner, string title, string text)
        {
            try
            {
                EnsureTray();
                tray.BalloonTipTitle = title;
                tray.BalloonTipText = text;
                tray.BalloonTipIcon = ToolTipIcon.Info;
                tray.ShowBalloonTip(10000);
                if (hooked != owner)
                {
                    hooked = owner;
                    tray.BalloonTipClicked -= OnClick;
                    tray.BalloonTipClicked += OnClick;
                }
            }
            catch { }
        }

        static void OnClick(object sender, EventArgs e)
        {
            try
            {
                QueueForm f = QueueForm.Current;
                if (f != null && !f.IsDisposed)
                {
                    f.WindowState = FormWindowState.Normal;
                    f.Activate();
                    f.BringToFront();
                }
            }
            catch { }
        }
    }
}