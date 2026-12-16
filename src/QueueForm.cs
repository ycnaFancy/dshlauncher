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

        public static string ClientId
        {
            get
            {
                string id = Ini.Get("queue_client_id", "");
                if (string.IsNullOrEmpty(id))
                {
                    id = Guid.NewGuid().ToString("N");
                    Ini.Set("queue_client_id", id);
                }
                return id;
            }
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

        public static Dictionary<string, object> Join(string name, string priorityCode, out string error)
        {
            int status;
            string body = "{\"clientId\":" + Quote(ClientId) + ",\"name\":" + Quote(name ?? "") +
                ",\"priorityCode\":" + Quote(priorityCode ?? "") + "}";
            Dictionary<string, object> o = PostJson("/api/join", body, 10000, out status, out error);
            if (o == null) return null;
            string ticket = Str(o, "ticket", "");
            if (!string.IsNullOrEmpty(ticket)) { SetTicket(ticket); SetNotified(false); }
            return o;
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

    // 排队对话框：无需登录即可排队；支持付费插队码（优先于普通票）；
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
        Label lblCodeHint;
        TextBox txtName;
        TextBox txtCode;
        Button btnJoin;
        Button btnLeave;
        Button btnRespond;
        Button btnClose;
        TextBox txtLog;
        System.Windows.Forms.Timer tick;
        string ticket;
        string lastState = "";
        DateTime deadline = DateTime.MinValue;
        bool polling;
        bool priorityTicket;

        public static QueueForm Current { get { return instance; } }

        public static void ShowSingleton(IWin32Window owner)
        {
            lock (Gate)
            {
                if (instance != null && !instance.IsDisposed)
                {
                    if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
                    instance.Activate();
                    return;
                }
                instance = new QueueForm();
            }
            instance.Show(owner);
        }

        public QueueForm()
        {
            sc = Dpi.Scale();
            if (sc <= 0f) sc = 1f;

            Text = "远程操作 · 排队";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(P(560), P(520));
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
            lblPos.Size = new Size(P(520), P(24));
            lblPos.Location = new Point(P(20), P(140));
            lblPos.Font = new Font("Microsoft YaHei UI", 9.5f);
            lblPos.ForeColor = Ui.Sub;
            lblPos.Text = "正在连接排队服务…";
            lblPos.AutoEllipsis = true;
            Controls.Add(lblPos);

            Panel ruleMid = new Panel();
            ruleMid.Location = new Point(P(20), P(174));
            ruleMid.Size = new Size(P(520), 1);
            ruleMid.BackColor = Ui.Hair;
            Controls.Add(ruleMid);

            // 输入区：昵称 + 插队码（发丝线套框输入）
            Label nameHead = new Label();
            nameHead.AutoSize = true;
            nameHead.Text = "昵称（可选）";
            nameHead.ForeColor = Ui.Sub;
            nameHead.Font = new Font("Microsoft YaHei UI", 9f);
            nameHead.Location = new Point(P(20), P(190));
            Controls.Add(nameHead);

            txtName = UiKit.LineInput(this, sc, 20, 210, 140, 30);
            txtName.Text = Ini.Get("queue_name", "");

            lblCodeHint = new Label();
            lblCodeHint.AutoSize = true;
            lblCodeHint.Text = "插队码（找群主领取，没有留空）";
            lblCodeHint.ForeColor = Ui.Sub;
            lblCodeHint.Font = new Font("Microsoft YaHei UI", 9f);
            lblCodeHint.Location = new Point(P(172), P(190));
            Controls.Add(lblCodeHint);

            txtCode = UiKit.LineInput(this, sc, 172, 210, 150, 30);
            txtCode.CharacterCasing = CharacterCasing.Upper;

            btnJoin = UiKit.Primary("加入排队", sc, 20, 254, 140, 32);
            btnJoin.Click += (o, e) => DoJoin();
            Controls.Add(btnJoin);

            btnRespond = UiKit.Ghost("立即响应（排到了）", sc, 170, 254, 170, 32);
            btnRespond.Enabled = false;
            btnRespond.Click += (o, e) => DoRespond();
            Controls.Add(btnRespond);

            btnLeave = UiKit.Ghost("取消排队", sc, 350, 254, 100, 32);
            btnLeave.Enabled = false;
            btnLeave.Click += (o, e) => DoLeave();
            Controls.Add(btnLeave);

            lblHint = new Label();
            lblHint.AutoSize = false;
            lblHint.Size = new Size(P(520), P(22));
            lblHint.Location = new Point(P(20), P(298));
            lblHint.ForeColor = Ui.Red;
            lblHint.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            lblHint.Text = "";
            lblHint.AutoEllipsis = true;
            Controls.Add(lblHint);

            // 日志区：白底发丝线框
            FramePanel logFrame = UiKit.Frame(this, sc, 20, 326, 520, 130, Color.White);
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

            btnClose = UiKit.Ghost("关闭", sc, 450, 472, 90, 30);
            btnClose.Click += (o, e) => { Close(); };
            Controls.Add(btnClose);

#if ADMIN_BUILD
            if (!string.IsNullOrEmpty(BuildConfig.AdminToken))
            {
                Button btnAdmin = UiKit.Ghost("群主端管理", sc, 330, 472, 110, 30);
                btnAdmin.Click += (o, e) => { RemoteQueue.OpenAdmin(this); };
                Controls.Add(btnAdmin);
            }
#endif

            ticket = RemoteQueue.GetTicket();
            tick = new System.Windows.Forms.Timer();
            tick.Interval = 3000;
            tick.Tick += (o, e) => PollTick();
            tick.Start();
            Shown += (o, e) =>
            {
                AppendLog("排队服务已连接");
                if (!string.IsNullOrEmpty(ticket)) { AppendLog("已恢复上次的排队票据：" + ticket); }
                PollTick();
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

        void DoJoin()
        {
            string name = txtName.Text.Trim();
            string code = txtCode.Text.Trim().ToUpper();
            Ini.Set("queue_name", name);
            btnJoin.Enabled = false;
            Thread t = new Thread(() =>
            {
                string err;
                Dictionary<string, object> o = RemoteQueue.Join(name, code, out err);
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
                        if (e2 == "invalid_priority_code") msg = "插队码无效或已被使用";
                        else if (e2 == "queue_full") msg = "队列已满（最多 " + RemoteQueue.Int(o, "maxQueue", 500) + " 人），请稍后再试";
                        else if (e2 != "") msg = "加入失败：" + e2;
                        lblHint.ForeColor = Ui.Red;
                        lblHint.Text = msg;
                        AppendLog(msg);
                        return;
                    }
                    ticket = RemoteQueue.Str(o, "ticket", "");
                    priorityTicket = RemoteQueue.Str(o, "priority", "") == "True";
                    string used = RemoteQueue.Str(o, "priorityUsed", "");
                    lastState = "";
                    deadline = DateTime.MinValue;
                    RemoteQueue.SetNotified(false);
                    if (priorityTicket)
                    {
                        AppendLog("已使用插队码加入排队，票据 " + ticket + "（付费优先）");
                        txtCode.Text = "";
                    }
                    else
                    {
                        AppendLog("已加入排队，票据 " + ticket);
                    }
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
                    priorityTicket = false;
                    lblBig.Text = "未在排队";
                    lblBig.ForeColor = Ui.Blue;
                    lblPos.Text = "已取消排队。";
                    lblHint.Text = "";
                    btnRespond.Enabled = false;
                    btnLeave.Enabled = false;
                    btnJoin.Enabled = true;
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
                        AppendLog("已响应，请立即 QQ 私聊群主，不要加好友，发远程码");
                        lblHint.Text = "请立即 QQ 私聊群主，不要加好友，发远程码";
                        lblHint.ForeColor = Ui.Green;
                    }
                    else
                    {
                        lblHint.Text = "响应失败：" + (string.IsNullOrEmpty(err) ? "可能已超时被跳过" : err);
                        lblHint.ForeColor = Ui.Red;
                    }
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void PollTick()
        {
            if (polling) { UpdateCountdown(); return; }
            if (string.IsNullOrEmpty(ticket)) { UpdateCountdown(); return; }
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

        void ApplyStatus(Dictionary<string, object> o)
        {
            string st = RemoteQueue.Str(o, "state", "");
            bool found = RemoteQueue.Str(o, "found", "") == "True";
            bool notifyOn = RemoteQueue.Str(o, "notifyEnabled", "True") != "False";
            if (!found || st == "done" || st == "skipped" || st == "left")
            {
                if (st == "skipped")
                {
                    AppendLog("超时未响应，已自动跳过（可重新排队）");
                    lblHint.ForeColor = Ui.Red;
                    lblHint.Text = "超时未响应，已自动跳过。可重新点「加入排队」。";
                }
                else if (st == "done") AppendLog("本次远程操作已完成");
                lblBig.Text = "未在排队";
                lblBig.ForeColor = Ui.Blue;
                lblPos.Text = "排队已结束。";
                btnRespond.Enabled = false;
                btnLeave.Enabled = false;
                btnJoin.Enabled = true;
                RemoteQueue.SetTicket("");
                RemoteQueue.SetNotified(false);
                ticket = "";
                lastState = "";
                priorityTicket = false;
                return;
            }
            int pos = RemoteQueue.Int(o, "position", 0);
            int ahead = RemoteQueue.Int(o, "ahead", 0);
            int waitN = RemoteQueue.Int(o, "waitingCount", 0);
            int turn = RemoteQueue.Int(o, "turnSeconds", 60);
            bool prio = RemoteQueue.Str(o, "priority", "") == "True";
            priorityTicket = prio;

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
                    AppendLog("已响应，等待群主确认接入");
                }
                // 每次轮询都用服务端剩余时间校准，避免关窗重开/时钟漂移
                if ((st == "offered" || st == "responded") && remMs >= 0) deadline = now.AddMilliseconds(remMs);
                int rem = Math.Max(0, (int)(deadline - now).TotalSeconds);
                if (st == "serving") { lblBig.Text = "已确认 · 等待远程接入"; lblBig.ForeColor = Ui.Green; }
                else if (st == "responded") { lblBig.Text = "已响应 · 等待群主确认"; lblBig.ForeColor = Ui.Green; }
                else { lblBig.Text = "轮到你了！" + rem + " 秒内响应"; lblBig.ForeColor = Ui.Red; }
                lblPos.Text = st == "serving" ? "群主已确认，远程师傅马上接入，请保持窗口打开。" :
                    st == "responded" ? "请立即 QQ 私聊群主，不要加好友，发远程码；请在 " + rem + " 秒内保持在线。" :
                    turn + " 秒内不响应会自动跳过；点「立即响应」保留位置。";
                btnRespond.Enabled = st == "offered";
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
            lblBig.Text = "排队中 · 你排在第 " + pos + " 位" + (prio ? "（插队优先）" : "");
            lblBig.ForeColor = prio ? Color.FromArgb(0x7B, 0x3F, 0xE4) : Ui.Blue;
            string waitTxt = "前面还有 " + ahead + " 人 · 等待队列共 " + waitN + " 人";
            if (!notifyOn) waitTxt += " · 师傅休息中，恢复后才叫号";
            else waitTxt += " · 排到后会提醒。";
            lblPos.Text = waitTxt;
            btnRespond.Enabled = false;
            btnLeave.Enabled = true;
            btnJoin.Enabled = false;
            lastState = st;
        }

        void UpdateCountdown()
        {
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
