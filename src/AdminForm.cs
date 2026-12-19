using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace DshLauncher
{
    // 群主端管理窗（不打开网页）：查看队列、二次确认接入、完成/跳过、暂停/恢复叫号、生成插队码。
    // 用本机构建内嵌的 ADMIN_TOKEN（或 launcher.ini 的 queue_admin_token）调 /api/admin/*。
    internal sealed class AdminForm : Form
    {
        static AdminForm instance;
        readonly float sc;
        int P(double v) { int r = (int)Math.Round(v * sc); return r < 1 && v > 0 ? 1 : r; }

        Label lblInfo;
        Button btnAP1;
        Button btnAP2;
        Button btnAP3;
        Dictionary<string, Dictionary<string, object>> periodMap = new Dictionary<string, Dictionary<string, object>>();
        void PickAdminPeriod(string id)
        {
            activePeriod = id;
            UpdatePeriodButtons();
            PollOnce();
        }
        static string Ptxt(Dictionary<string, object> p, string actId)
        {
            if (p == null) return "";
            string id = RemoteQueue.Str(p, "id", "");
            string name = RemoteQueue.Str(p, "name", RemoteQueue.PeriodName(id));
            string start = RemoteQueue.Str(p, "start", "");
            string end = RemoteQueue.Str(p, "end", "");
            bool open = RemoteQueue.Str(p, "open", "") == "True" || RemoteQueue.Str(p, "open", "") == "true";
            int wc = RemoteQueue.Int(p, "waitingCount", -1);
            if (wc < 0) wc = RemoteQueue.Int(p, "waiting", 0);
            return name + (start != "" ? " " + start + "-" + end : "") + (open ? " ●叫号中" : " ○可先排") + " · 等" + wc + (id == actId ? " [已选]" : "");
        }
        void UpdatePeriodButtons()
        {
            foreach (Button b in new Button[] { btnAP1, btnAP2, btnAP3 })
            {
                string id = b.Tag as string;
                Dictionary<string, object> pd = null;
                periodMap.TryGetValue(id ?? "", out pd);
                bool sel = id == activePeriod;
                b.Text = Ptxt(pd, activePeriod);
                b.BackColor = sel ? Color.FromArgb(0xE8, 0xF1, 0xFF) : Ui.Page;
                b.ForeColor = sel ? Ui.Blue : Ui.Ink;
                b.FlatAppearance.BorderColor = sel ? Ui.Blue : Ui.BtnBorder;
            }
        }
        Label lblCur;
        Label[] curLabels = new Label[3];
        Button[] curConfirms = new Button[3];
        Button[] curCompletes = new Button[3];
        Button[] curSkips = new Button[3];
        List<Dictionary<string, object>> currents = new List<Dictionary<string, object>>();
        Label lblMsg;
        ListBox lstQueue;
        ListBox lstCodes;
        TextBox txtLog;
        Button btnConfirm;
        Button btnComplete;
        Button btnSkip;
        Button btnNotify;
        Button btnPrioritize;
        Button btnGen;
        Button btnRefresh;
        Button btnRevoke;
        Button btnClose;
        System.Windows.Forms.Timer tick;
        System.Windows.Forms.Timer svcTick;
        bool polling;
        bool notifyOn = true;
        string curTicket = "";
        string curState = "";
        string activePeriod = "";
        List<Dictionary<string, object>> waiting = new List<Dictionary<string, object>>();
        List<Dictionary<string, object>> codes = new List<Dictionary<string, object>>();
        List<Dictionary<string, object>> periods = new List<Dictionary<string, object>>();
        Label lblMile;
        ListBox lstMile;
        bool milePolling;
        int mileTotal = -1;
        string mileSig = "";

        static readonly object Gate = new object();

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
                instance = new AdminForm();
            }
            if (owner != null) instance.Show(owner);
            else instance.Show();
        }

        public AdminForm()
        {
            sc = Dpi.Scale();
            if (sc <= 0f) sc = 1f;
            Text = "群主端管理 · 远程排队";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(P(740), P(870));
            BackColor = Ui.Page;
            Font = new Font("Microsoft YaHei UI", 10f);
            DoubleBuffered = true;
            UiKit.ApplyIcon(this, UiKit.Skin());

            PictureBox ico = new PictureBox();
            ico.Location = new Point(P(20), P(13));
            ico.Size = new Size(P(24), P(24));
            ico.SizeMode = PictureBoxSizeMode.Zoom;
            ico.BackColor = Color.Transparent;
            try { ico.Image = Mascot.IcoBitmap(UiKit.Skin(), 128); } catch { }
            Controls.Add(ico);

            Label head = new Label();
            head.AutoSize = true;
            head.Text = "群主端管理 · 远程排队";
            head.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            head.ForeColor = Ui.Ink;
            head.Location = new Point(P(54), P(10));
            Controls.Add(head);

            Label sub = new Label();
            sub.AutoSize = true;
            sub.Text = "查看队列 · 确认接入 · 完成 / 跳过 · 暂停叫号 · 生成插队码";
            sub.Font = new Font("Microsoft YaHei UI", 9f);
            sub.ForeColor = Ui.Sub;
            sub.Location = new Point(P(54), P(38));
            Controls.Add(sub);

            Panel topRule = new Panel();
            topRule.Location = new Point(P(20), P(70));
            topRule.Size = new Size(P(700), 1);
            topRule.BackColor = Ui.Hair;
            Controls.Add(topRule);

            lblInfo = new Label();
            lblInfo.AutoSize = false;
            lblInfo.Size = new Size(P(700), P(22));
            lblInfo.Location = new Point(P(20), P(82));
            lblInfo.ForeColor = Ui.Sub;
            lblInfo.Font = new Font("Microsoft YaHei UI", 9.5f);
            lblInfo.Text = "正在读取队列…";
            Controls.Add(lblInfo);

            // v2：三时段切换按钮（p1 上午 / p2 下午 / p3 晚间）
            btnAP1 = new Button(); btnAP2 = new Button(); btnAP3 = new Button();
            string[] pids = { RemoteQueue.PeriodP1, RemoteQueue.PeriodP2, RemoteQueue.PeriodP3 };
            Button[] pbs = { btnAP1, btnAP2, btnAP3 };
            for (int i = 0; i < 3; i++)
            {
                Button b = pbs[i];
                b.Tag = pids[i];
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 1;
                b.Font = new Font("Microsoft YaHei UI", 9f);
                b.Location = new Point(P(20 + i * 238), P(102));
                b.Size = new Size(P(226), P(24));
                string pid = pids[i];
                b.Click += (o, e) => PickAdminPeriod(pid);
                Controls.Add(b);
            }

            btnConfirm = UiKit.Primary("确认接入（二次响应）", sc, 20, 130, 160, 30);
            btnConfirm.Click += (o, e) => { string t = currents.Count > 0 ? RemoteQueue.Str(currents[0], "ticket", "") : ""; if (t == "") { SetMsg("当前没有叫号", true); return; } Post("/api/admin/confirm", "{\"ticket\":" + RemoteQueue.Quote(t) + "}"); };
            Controls.Add(btnConfirm);
            btnComplete = UiKit.Ghost("完成并叫下一位", sc, 190, 130, 140, 30);
            btnComplete.Click += (o, e) => { string t = currents.Count > 0 ? RemoteQueue.Str(currents[0], "ticket", "") : ""; if (t == "") { SetMsg("当前没有叫号", true); return; } Post("/api/admin/complete", "{\"ticket\":" + RemoteQueue.Quote(t) + "}"); };
            Controls.Add(btnComplete);
            btnSkip = UiKit.Ghost("跳过当前", sc, 340, 130, 90, 30);
            btnSkip.Click += (o, e) => { string t = currents.Count > 0 ? RemoteQueue.Str(currents[0], "ticket", "") : ""; if (t == "") { SetMsg("当前没有叫号", true); return; } Post("/api/admin/skip", "{\"ticket\":" + RemoteQueue.Quote(t) + "}"); };
            Controls.Add(btnSkip);
            btnNotify = UiKit.Ghost("暂停叫号（休息）", sc, 440, 130, 160, 30);
            btnNotify.Click += (o, e) => ToggleNotify();
            Controls.Add(btnNotify);
            btnPrioritize = UiKit.Ghost("置顶选中", sc, 610, 130, 110, 30);
            btnPrioritize.Click += (o, e) => Prioritize();
            Controls.Add(btnPrioritize);

            lblCur = new Label();
            lblCur.AutoSize = false;
            lblCur.Size = new Size(P(700), P(24));
            lblCur.Location = new Point(P(20), P(172));
            lblCur.Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
            lblCur.ForeColor = Ui.Ink;
            lblCur.Text = "同时叫号（最多 3 人）：";
            Controls.Add(lblCur);

            // 三张票各自一行，每行独立「确认接入 / 完成 / 跳过」，无需下拉
            for (int ci = 0; ci < 3; ci++)
            {
                int idx = ci;
                Label cl = new Label();
                cl.AutoSize = false;
                cl.Size = new Size(P(470), P(28));
                cl.Location = new Point(P(20), P(196 + ci * 30));
                cl.Font = new Font("Consolas", 9.5f);
                cl.ForeColor = Ui.Ink;
                curLabels[ci] = cl;
                Controls.Add(cl);

                Button bc = UiKit.Primary("确认接入", sc, 500, 193 + ci * 30, 70, 26);
                bc.Click += (o, e) => { string t = idx < currents.Count ? RemoteQueue.Str(currents[idx], "ticket", "") : ""; if (t != "") Post("/api/admin/confirm", "{\"ticket\":" + RemoteQueue.Quote(t) + "}"); };
                curConfirms[ci] = bc; Controls.Add(bc);
                Button bf = UiKit.Ghost("完成", sc, 576, 193 + ci * 30, 50, 26);
                bf.Click += (o, e) => { string t = idx < currents.Count ? RemoteQueue.Str(currents[idx], "ticket", "") : ""; if (t != "") Post("/api/admin/complete", "{\"ticket\":" + RemoteQueue.Quote(t) + "}"); };
                curCompletes[ci] = bf; Controls.Add(bf);
                Button bs = UiKit.Ghost("跳过", sc, 632, 193 + ci * 30, 50, 26);
                bs.Click += (o, e) => { string t = idx < currents.Count ? RemoteQueue.Str(currents[idx], "ticket", "") : ""; if (t != "") Post("/api/admin/skip", "{\"ticket\":" + RemoteQueue.Quote(t) + "}"); };
                curSkips[ci] = bs; Controls.Add(bs);
            }

            Label qHead = new Label();
            qHead.AutoSize = true;
            qHead.Text = "等待队列（点选后可按「置顶选中」提升为优先）";
            qHead.ForeColor = Ui.Sub;
            qHead.Font = new Font("Microsoft YaHei UI", 9f);
            qHead.Location = new Point(P(20), P(292));
            Controls.Add(qHead);

            FramePanel qFrame = UiKit.Frame(this, sc, 20, 314, 700, 140, Color.White);
            lstQueue = new ListBox();
            lstQueue.Location = new Point(P(8), P(6));
            lstQueue.Size = new Size(P(684), P(128));
            lstQueue.Font = new Font("Consolas", 10f);
            lstQueue.IntegralHeight = false;
            lstQueue.BorderStyle = BorderStyle.None;
            lstQueue.BackColor = Color.White;
            lstQueue.ForeColor = Ui.Ink;
            qFrame.Controls.Add(lstQueue);

            btnGen = UiKit.Ghost("生成插队码（自动复制）", sc, 20, 456, 180, 30);
            btnGen.Click += (o, e) => GenerateCode();
            Controls.Add(btnGen);
            btnRefresh = UiKit.Ghost("刷新", sc, 210, 456, 80, 30);
            btnRefresh.Click += (o, e) => { PollOnce(); };
            Controls.Add(btnRefresh);
            btnRevoke = UiKit.Ghost("销毁选中插队码", sc, 300, 456, 130, 30);
            btnRevoke.ForeColor = Ui.Red;
            btnRevoke.Click += (o, e) => { RevokeCode(); };
            Controls.Add(btnRevoke);

            Label cHead = new Label();
            cHead.AutoSize = true;
            cHead.Text = "插队码（最近 200 个）";
            cHead.ForeColor = Ui.Sub;
            cHead.Font = new Font("Microsoft YaHei UI", 9f);
            cHead.Location = new Point(P(20), P(494));
            Controls.Add(cHead);

            FramePanel cFrame = UiKit.Frame(this, sc, 20, 516, 330, 116, Color.White);
            lstCodes = new ListBox();
            lstCodes.Location = new Point(P(8), P(6));
            lstCodes.Size = new Size(P(314), P(104));
            lstCodes.Font = new Font("Consolas", 9f);
            lstCodes.IntegralHeight = false;
            lstCodes.BorderStyle = BorderStyle.None;
            lstCodes.BackColor = Color.White;
            lstCodes.ForeColor = Ui.Ink;
            cFrame.Controls.Add(lstCodes);

            Label lHead = new Label();
            lHead.AutoSize = true;
            lHead.Text = "操作日志";
            lHead.ForeColor = Ui.Sub;
            lHead.Font = new Font("Microsoft YaHei UI", 9f);
            lHead.Location = new Point(P(360), P(494));
            Controls.Add(lHead);

            FramePanel lFrame = UiKit.Frame(this, sc, 360, 516, 360, 116, Color.White);
            txtLog = new TextBox();
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.BorderStyle = BorderStyle.None;
            txtLog.BackColor = Color.White;
            txtLog.ForeColor = Ui.Grey;
            txtLog.Font = new Font("Consolas", 9f);
            txtLog.Location = new Point(P(8), P(6));
            txtLog.Size = new Size(P(344), P(104));
            lFrame.Controls.Add(txtLog);

            // 成功服务里程碑：全时段累计 + 最近名单（昵称后两字已脱敏为 xx）
            lblMile = new Label();
            lblMile.AutoSize = false;
            lblMile.Size = new Size(P(700), P(22));
            lblMile.Location = new Point(P(20), P(646));
            lblMile.ForeColor = Ui.Ink;
            lblMile.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            lblMile.Text = "成功服务里程碑 · 加载中…";
            Controls.Add(lblMile);

            FramePanel mFrame = UiKit.Frame(this, sc, 20, 672, 700, 132, Color.White);
            lstMile = new ListBox();
            lstMile.Location = new Point(P(8), P(6));
            lstMile.Size = new Size(P(684), P(120));
            lstMile.Font = new Font("Consolas", 9f);
            lstMile.IntegralHeight = false;
            lstMile.BorderStyle = BorderStyle.None;
            lstMile.BackColor = Color.White;
            lstMile.ForeColor = Ui.Ink;
            mFrame.Controls.Add(lstMile);

            lblMsg = new Label();
            lblMsg.AutoSize = false;
            lblMsg.Size = new Size(P(590), P(24));
            lblMsg.Location = new Point(P(20), P(826));
            lblMsg.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            lblMsg.ForeColor = Ui.Green;
            lblMsg.Text = "";
            Controls.Add(lblMsg);

            btnClose = UiKit.Ghost("关闭", sc, 630, 826, 90, 30);
            btnClose.Click += (o, e) => { Close(); };
            Controls.Add(btnClose);

            tick = new System.Windows.Forms.Timer();
            tick.Interval = 2000;
            tick.Tick += (o, e) => { PollOnce(); };
            tick.Start();
            // 服务时长每秒本地累加，不等轮询，三张票各自实时显示
            svcTick = new System.Windows.Forms.Timer();
            svcTick.Interval = 1000;
            svcTick.Tick += (o, e) => { UpdateServingDurations(); };
            svcTick.Start();
            Shown += (o, e) => { AppendLog("已连接排队服务"); PollOnce(); };
            FormClosed += (o, e) => { if (tick != null) { tick.Stop(); tick.Dispose(); } if (svcTick != null) { svcTick.Stop(); svcTick.Dispose(); } lock (Gate) { if (instance == this) instance = null; } };
        }

        void AppendLog(string s)
        {
            txtLog.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + s + Environment.NewLine);
        }

        // 每秒刷新三张票的服务时长（基于服务端返回的 servingBaseAt 本地累加，不额外请求）
        void UpdateServingDurations()
        {
            if (IsDisposed) return;
            for (int ci = 0; ci < 3 && ci < currents.Count; ci++)
            {
                Dictionary<string, object> cd = currents[ci];
                if (RemoteQueue.Str(cd, "state", "") != "serving" || !cd.ContainsKey("servingBaseAt")) continue;
                long baseAt = 0;
                try { baseAt = Convert.ToInt64(cd["servingBaseAt"]); } catch { }
                if (baseAt <= 0) continue;
                long elapsed = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - baseAt);
                string tk = RemoteQueue.Str(cd, "ticket", "");
                string nm = RemoteQueue.Str(cd, "name", "");
                curLabels[ci].Text = "#" + (ci + 1) + " " + tk + "  [服务中]" + (nm != "" ? "  " + nm : "") + "  · 服务时长 " + FmtDur(elapsed);
            }
        }

        void SetMsg(string s, bool bad)
        {
            lblMsg.Text = s;
            lblMsg.ForeColor = bad ? Ui.Red : Ui.Green;
        }

        void PollOnce()
        {
            if (polling || IsDisposed) return;
            polling = true;
            Thread t = new Thread(() =>
            {
                string err;
                string qp = "/api/admin/queue";
                if (activePeriod != "") qp += "?period=" + Uri.EscapeDataString(activePeriod);
                Dictionary<string, object> o = RemoteQueue.Admin("GET", qp, null, out err);
                if (IsDisposed) return;
                BeginInvoke(new Action(() =>
                {
                    polling = false;
                    if (o == null)
                    {
                        lblInfo.Text = "读取队列失败：" + err;
                        lblInfo.ForeColor = Ui.Red;
                        return;
                    }
                    Apply(o);
                }));
            });
            t.IsBackground = true;
            t.Start();
            RefreshMilestones();
        }

        static string MileDur(long ms)
        {
            long s = Math.Max(0, ms / 1000);
            if (s < 60) return s + " 秒";
            long m = s / 60, sec = s % 60;
            if (m < 60) return m + " 分 " + sec.ToString("00") + " 秒";
            return (m / 60) + " 小时 " + (m % 60) + " 分";
        }

        void RefreshMilestones()
        {
            if (milePolling || IsDisposed) return;
            milePolling = true;
            Thread t = new Thread(() =>
            {
                string err;
                Dictionary<string, object> o = RemoteQueue.Milestones(50, out err);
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

        void ApplyMilestones(Dictionary<string, object> o)
        {
            int total = RemoteQueue.Int(o, "total", 0);
            List<Dictionary<string, object>> list = ToList2(o, "milestones");
            StringBuilder sb = new StringBuilder();
            foreach (Dictionary<string, object> m in list)
            {
                string seq = RemoteQueue.Str(m, "seq", "?");
                string name = RemoteQueue.Str(m, "name", "匿名用户");
                string pn = RemoteQueue.Str(m, "periodName", RemoteQueue.PeriodName(RemoteQueue.Str(m, "periodId", "")));
                string day = RemoteQueue.Str(m, "day", "");
                long dur = 0;
                if (m.ContainsKey("durationMs") && m["durationMs"] != null) { try { dur = Convert.ToInt64(m["durationMs"]); } catch { } }
                bool rec = RemoteQueue.Str(m, "reclaimed", "") == "True";
                bool pr = RemoteQueue.Str(m, "priority", "") == "True";
                sb.Append("#").Append(seq.PadLeft(3, ' ')).Append("  ").Append(name.PadRight(10, ' ')).Append("  ").Append(pn).Append("  ").Append(day.Length >= 5 ? day.Substring(5) : day).Append("  服务 ").Append(MileDur(dur));
                if (rec) sb.Append("  [恢复过]");
                if (pr) sb.Append("  [优先]");
                sb.Append(Environment.NewLine);
            }
            if (list.Count == 0) sb.Append("还没有成功服务的记录：点「完成并叫下一位」后会出现在这里。");
            string text = sb.ToString();
            lblMile.Text = "成功服务里程碑 · 全时段累计已服务 " + total + " 人";
            if (mileTotal != total || mileSig != text)
            {
                mileTotal = total;
                mileSig = text;
                lstMile.BeginUpdate();
                lstMile.Items.Clear();
                foreach (string line in text.Split(new string[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries))
                    lstMile.Items.Add(line);
                lstMile.EndUpdate();
            }
        }

        static List<Dictionary<string, object>> ToList2(Dictionary<string, object> o, string key)
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            if (o == null || !o.ContainsKey(key) || o[key] == null) return list;
            IEnumerable en = o[key] as IEnumerable;
            if (en == null) return list;
            foreach (object item in en)
            {
                Dictionary<string, object> d = item as Dictionary<string, object>;
                if (d != null) list.Add(d);
            }
            return list;
        }

        static string PName(Dictionary<string, object> p)
        {
            string id = RemoteQueue.Str(p, "id", "");
            string name = RemoteQueue.Str(p, "name", "");
            if (name == "") name = RemoteQueue.PeriodName(id);
            string start = RemoteQueue.Str(p, "start", "");
            string end = RemoteQueue.Str(p, "end", "");
            bool open = RemoteQueue.Str(p, "open", "") == "True" || RemoteQueue.Str(p, "open", "") == "true";
            int wc = RemoteQueue.Int(p, "waitingCount", -1);
            if (wc < 0) wc = RemoteQueue.Int(p, "waiting", 0);
            return name + " " + (start != "" || end != "" ? start + "-" + end + " " : "") + (open ? "叫号中" : "可先排队（到点叫号）") +
                (wc >= 0 ? " 等待" + wc + "人" : "");
        }

        void ApplyPeriods(Dictionary<string, object> o)
        {
            // snapshot 里的 periods（v2 合约）；缺失时回退写死 p1/p2/p3 概览
            Dictionary<string, object> snap = null;
            if (o != null && o.ContainsKey("snapshot") && o["snapshot"] != null) snap = o["snapshot"] as Dictionary<string, object>;
            Dictionary<string, object> src = snap != null ? snap : o;
            string act = "";
            if (src != null && src.ContainsKey("activePeriod") && src["activePeriod"] != null)
            {
                Dictionary<string, object> ap = src["activePeriod"] as Dictionary<string, object>;
                if (ap != null) act = RemoteQueue.Str(ap, "id", "");
                else act = Convert.ToString(src["activePeriod"]);
            }
            if (act == "" && o != null) act = RemoteQueue.Str(o, "activePeriod", "");
            activePeriod = act;
            periods = ToList2(src, "periods");
            periodMap.Clear();
            foreach (Dictionary<string, object> pd in periods)
            {
                string pid = RemoteQueue.Str(pd, "id", "");
                if (pid != "") periodMap[pid] = pd;
            }
            UpdatePeriodButtons();
        }

        void Apply(Dictionary<string, object> o)
        {
            lblInfo.ForeColor = Ui.Sub;
            // 若队列数据只放在 snapshot 里，补到顶层供后续字段读取（v1 顶层结构保持不动）
            if (o != null && o.ContainsKey("snapshot") && o["snapshot"] != null)
            {
                Dictionary<string, object> sn = o["snapshot"] as Dictionary<string, object>;
                if (sn != null)
                {
                    foreach (KeyValuePair<string, object> kv in sn)
                        if (!o.ContainsKey(kv.Key)) o[kv.Key] = kv.Value;
                }
            }
            ApplyPeriods(o);
            notifyOn = RemoteQueue.Str(o, "notifyEnabled", "True") != "False";
            int wc = RemoteQueue.Int(o, "waitingCount", 0);
            int maxQ = RemoteQueue.Int(o, "maxQueue", 500);
            int pc = RemoteQueue.Int(o, "priorityCount", 0);
            lblInfo.Text = "叫号：" + (notifyOn ? "开启" : "休息中（暂停叫号）") + " · 等待 " + wc + " / " + maxQ + " 人 · 优先票 " + pc + " 张";
            btnNotify.Text = notifyOn ? "暂停叫号（休息）" : "恢复叫号";

            // 同时叫号最多 3 张，每张一行独立操作
            currents = new List<Dictionary<string, object>>();
            object curArrObj = o.ContainsKey("currents") ? o["currents"] : null;
            IEnumerable curArr = curArrObj as IEnumerable;
            if (curArr != null) foreach (object ci2 in curArr) { Dictionary<string, object> cd = ci2 as Dictionary<string, object>; if (cd != null) currents.Add(cd); }
            if (currents.Count == 0 && o.ContainsKey("current") && o["current"] != null)
            {
                Dictionary<string, object> cd = o["current"] as Dictionary<string, object>; if (cd != null) currents.Add(cd);
            }
            lblCur.Text = "同时叫号（最多 3 人）：" + currents.Count + " 人";
            curTicket = currents.Count > 0 ? RemoteQueue.Str(currents[0], "ticket", "") : "";
            curState = currents.Count > 0 ? RemoteQueue.Str(currents[0], "state", "") : "";
            for (int ci = 0; ci < 3; ci++)
            {
                bool has = ci < currents.Count;
                Dictionary<string, object> cd = has ? currents[ci] : null;
                string tk = has ? RemoteQueue.Str(cd, "ticket", "") : "";
                string stt = has ? RemoteQueue.Str(cd, "state", "") : "";
                string stN = stt == "offered" ? "待响应" : stt == "responded" ? "待确认" : stt == "serving" ? "服务中" : stt;
                string nm = has ? RemoteQueue.Str(cd, "name", "") : "";
                int rem = 0;
                if (has && cd.ContainsKey("remainingMs")) { try { rem = (int)(Convert.ToInt64(cd["remainingMs"]) / 1000); } catch { } }
                string svc = "";
                if (has && stt == "serving" && cd.ContainsKey("servingBaseAt"))
                {
                    long baseAt = 0;
                    try { baseAt = Convert.ToInt64(cd["servingBaseAt"]); } catch { }
                    if (baseAt > 0) svc = "  · 服务时长 " + FmtDur(Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - baseAt));
                }
                curLabels[ci].Text = has ? ("#" + (ci + 1) + " " + tk + "  [" + stN + "]" + (nm != "" ? "  " + nm : "") + (rem > 0 ? "  剩" + rem + "秒" : "") + svc) : "";
                curConfirms[ci].Visible = has;
                curCompletes[ci].Visible = has;
                curSkips[ci].Visible = has;
                curConfirms[ci].Enabled = has && stt == "responded";
                curCompletes[ci].Enabled = has && (stt == "serving" || stt == "offered");
            }
            btnConfirm.Enabled = curState == "responded";
            btnComplete.Enabled = curTicket != "";
            btnSkip.Enabled = curTicket != "";
            btnPrioritize.Enabled = waiting.Count > 0;

            // 自动轮询刷新时记住当前选中的人，避免列表重建把选中清掉
            string pickedTicket = "";
            if (lstQueue.SelectedIndex >= 0 && lstQueue.SelectedIndex < waiting.Count)
                pickedTicket = RemoteQueue.Str(waiting[lstQueue.SelectedIndex], "ticket", "");

            waiting = ToList(o, "waiting");
            lstQueue.BeginUpdate();
            lstQueue.Items.Clear();
            foreach (Dictionary<string, object> w in waiting)
            {
                string tk = RemoteQueue.Str(w, "ticket", "");
                string nm = RemoteQueue.Str(w, "name", "");
                bool pr = RemoteQueue.Str(w, "priority", "") == "True";
                int pos = RemoteQueue.Int(w, "position", 0);
                lstQueue.Items.Add(pos.ToString().PadLeft(3) + ". " + tk + (pr ? "  [优先]" : "") + (nm != "" ? "  " + nm : ""));
            }
            lstQueue.EndUpdate();
            if (pickedTicket != "")
            {
                for (int k = 0; k < waiting.Count; k++)
                {
                    if (RemoteQueue.Str(waiting[k], "ticket", "") == pickedTicket)
                    {
                        lstQueue.SelectedIndex = k;
                        break;
                    }
                }
            }
            btnPrioritize.Enabled = waiting.Count > 0;

            string pickedCode = "";
            if (lstCodes.SelectedIndex >= 0 && lstCodes.SelectedIndex < codes.Count)
                pickedCode = RemoteQueue.Str(codes[lstCodes.SelectedIndex], "code", "");
            codes = ToList(o, "codes");
            lstCodes.BeginUpdate();
            lstCodes.Items.Clear();
            foreach (Dictionary<string, object> c in codes)
            {
                bool used = RemoteQueue.Str(c, "used", "") == "True";
                lstCodes.Items.Add(RemoteQueue.Str(c, "code", "") + (used ? "  已用" : "  可用"));
            }
            lstCodes.EndUpdate();
            if (pickedCode != "")
            {
                for (int k = 0; k < codes.Count; k++)
                {
                    if (RemoteQueue.Str(codes[k], "code", "") == pickedCode)
                    {
                        lstCodes.SelectedIndex = k;
                        break;
                    }
                }
            }
            btnRevoke.Enabled = lstCodes.SelectedIndex >= 0 && RemoteQueue.Str(codes[Math.Max(0, lstCodes.SelectedIndex)], "used", "") != "True";
        }

        static string FmtDur(long ms)
        {
            long s = Math.Max(0, ms / 1000);
            long h = s / 3600, m = (s % 3600) / 60, ss = s % 60;
            if (h > 0) return h + " 小时 " + m + " 分 " + ss + " 秒";
            if (m > 0) return m + " 分 " + ss + " 秒";
            return ss + " 秒";
        }

        static List<Dictionary<string, object>> ToList(Dictionary<string, object> o, string key)
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            if (o == null || !o.ContainsKey(key) || o[key] == null) return list;
            IEnumerable en = o[key] as IEnumerable;
            if (en == null) return list;
            foreach (object item in en)
            {
                Dictionary<string, object> d = item as Dictionary<string, object>;
                if (d != null) list.Add(d);
            }
            return list;
        }

        // 给操作请求 JSON 注入当前 activePeriod（合约：admin 端点接受可选 period 字段）
        string WithPeriod(string body)
        {
            string b = string.IsNullOrEmpty(body) ? "{}" : body.Trim();
            if (b.Length == 0 || b[0] != '{') return b;
            if (b.IndexOf("\"period\"", StringComparison.Ordinal) >= 0) return b;
            string pj = activePeriod != "" ? RemoteQueue.Quote(activePeriod) : "\"\"";
            if (b == "{}") return "{\"period\":" + pj + "}";
            return "{\"period\":" + pj + "," + b.Substring(1);
        }

        void Post(string path, string body)
        {
            string sendBody = WithPeriod(body);
            Thread t = new Thread(() =>
            {
                string err;
                Dictionary<string, object> o = RemoteQueue.Admin("POST", path, sendBody, out err);
                if (IsDisposed) return;
                BeginInvoke(new Action(() =>
                {
                    if (o == null) { SetMsg("操作失败：" + err, true); AppendLog("操作失败：" + path + " " + err); return; }
                    string e2 = RemoteQueue.Str(o, "error", "");
                    if (e2 != "")
                    {
                        string m = e2 == "needs_admin_confirm" ? "客户端已响应，需要先点「确认接入」" : e2 == "not_responded" ? "客户端还没响应，稍后再确认" : e2 == "no_current" ? "当前没有叫号对象" : e2;
                        SetMsg("操作失败：" + m, true); AppendLog("操作失败：" + m); return;
                    }
                    SetMsg("操作成功", false); AppendLog("操作成功：" + path);
                    PollOnce();
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void ToggleNotify()
        {
            bool want = !notifyOn;
            Thread t = new Thread(() =>
            {
                string err;
                Dictionary<string, object> o = RemoteQueue.Admin("POST", "/api/admin/notify", WithPeriod("{\"enabled\":" + (want ? "true" : "false") + "}"), out err);
                if (IsDisposed) return;
                BeginInvoke(new Action(() =>
                {
                    if (o == null) { SetMsg("操作失败：" + err, true); return; }
                    SetMsg(want ? "已恢复叫号" : "已暂停叫号（休息中）", false);
                    AppendLog(want ? "已恢复叫号" : "已暂停叫号（休息中）");
                    PollOnce();
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void Prioritize()
        {
            int i = lstQueue.SelectedIndex;
            if (i < 0 || i >= waiting.Count) { SetMsg("请先在等待队列里选中一张票", true); return; }
            string tk = RemoteQueue.Str(waiting[i], "ticket", "");
            Post("/api/admin/prioritize", "{\"ticket\":" + RemoteQueue.Quote(tk) + "}");
        }

        void RevokeCode()
        {
            int i = lstCodes.SelectedIndex;
            if (i < 0 || i >= codes.Count) { SetMsg("请先在插队码列表里选中一个码", true); return; }
            string code = RemoteQueue.Str(codes[i], "code", "");
            if (code == "") { SetMsg("选中的插队码无效", true); return; }
            if (RemoteQueue.Str(codes[i], "used", "") == "True") { SetMsg("该插队码已使用，不能销毁", true); return; }
            var r = MessageBox.Show(this, "确定销毁插队码 " + code + "？销毁后不可恢复。", "销毁插队码",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (r != DialogResult.Yes) return;
            Post("/api/admin/codes/revoke", "{\"code\":" + RemoteQueue.Quote(code) + "}");
        }

        void GenerateCode()
        {
            Thread t = new Thread(() =>
            {
                string err;
                Dictionary<string, object> o = RemoteQueue.Admin("POST", "/api/admin/codes", WithPeriod("{\"count\":1}"), out err);
                if (IsDisposed) return;
                BeginInvoke(new Action(() =>
                {
                    if (o == null) { SetMsg("生成失败：" + err, true); return; }
                    string code = "";
                    foreach (Dictionary<string, object> c in ToList(o, "codes")) code = RemoteQueue.Str(c, "code", "");
                    if (code != "")
                    {
                        try { Clipboard.SetText(code); } catch { }
                        SetMsg("已生成插队码并复制到剪贴板：" + code, false);
                        AppendLog("生成插队码：" + code + "（已复制）");
                    }
                    PollOnce();
                }));
            });
            t.IsBackground = true;
            t.Start();
        }
    }
}
