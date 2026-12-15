using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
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
        Label lblCur;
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
        Button btnClose;
        System.Windows.Forms.Timer tick;
        bool polling;
        bool notifyOn = true;
        string curTicket = "";
        string curState = "";
        List<Dictionary<string, object>> waiting = new List<Dictionary<string, object>>();

        public static void ShowSingleton()
        {
            if (instance != null && !instance.IsDisposed)
            {
                instance.WindowState = FormWindowState.Normal;
                instance.Activate();
                instance.BringToFront();
                return;
            }
            instance = new AdminForm();
            instance.Show();
        }

        public AdminForm()
        {
            using (var g = CreateGraphics()) sc = g.DpiX / 96f;
            if (sc <= 0f) sc = 1f;
            Text = "群主端管理 · 远程排队";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(P(740), P(590));
            BackColor = Ui.Page;
            Font = new Font("Microsoft YaHei UI", 10f);
            TopMost = true;

            Label head = new Label();
            head.AutoSize = true;
            head.Text = "群主端管理 · 远程排队";
            head.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            head.ForeColor = Ui.Ink;
            head.Location = new Point(P(18), P(12));
            Controls.Add(head);

            lblInfo = new Label();
            lblInfo.AutoSize = false;
            lblInfo.Size = new Size(P(700), P(22));
            lblInfo.Location = new Point(P(18), P(44));
            lblInfo.ForeColor = Ui.Sub;
            lblInfo.Font = new Font("Microsoft YaHei UI", 9.5f);
            lblInfo.Text = "正在读取队列…";
            Controls.Add(lblInfo);

            btnConfirm = MakeBtn("确认接入（二次响应）", P(18), P(72), P(160));
            btnConfirm.Click += (o, e) => Post("/api/admin/confirm", "{}");
            Controls.Add(btnConfirm);
            btnComplete = MakeBtn("完成并叫下一位", P(186), P(72), P(140));
            btnComplete.Click += (o, e) => Post("/api/admin/complete", "{}");
            Controls.Add(btnComplete);
            btnSkip = MakeBtn("跳过当前", P(334), P(72), P(90));
            btnSkip.Click += (o, e) => Post("/api/admin/skip", "{}");
            Controls.Add(btnSkip);
            btnNotify = MakeBtn("暂停叫号（休息）", P(432), P(72), P(160));
            btnNotify.Click += (o, e) => ToggleNotify();
            Controls.Add(btnNotify);
            btnPrioritize = MakeBtn("置顶选中", P(600), P(104), P(110));
            btnPrioritize.Click += (o, e) => Prioritize();
            Controls.Add(btnPrioritize);

            lblCur = new Label();
            lblCur.AutoSize = false;
            lblCur.Size = new Size(P(700), P(24));
            lblCur.Location = new Point(P(18), P(106));
            lblCur.Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
            lblCur.ForeColor = Ui.Ink;
            lblCur.Text = "当前叫号：无";
            Controls.Add(lblCur);

            Label qHead = new Label();
            qHead.AutoSize = true;
            qHead.Text = "等待队列（点选后可按「置顶选中」提升为优先）";
            qHead.ForeColor = Ui.Sub;
            qHead.Font = new Font("Microsoft YaHei UI", 9f);
            qHead.Location = new Point(P(18), P(136));
            Controls.Add(qHead);

            lstQueue = new ListBox();
            lstQueue.Location = new Point(P(18), P(160));
            lstQueue.Size = new Size(P(700), P(140));
            lstQueue.Font = new Font("Consolas", 10f);
            lstQueue.IntegralHeight = false;
            Controls.Add(lstQueue);

            btnGen = MakeBtn("生成一个插队码", P(18), P(312), P(140));
            btnGen.Click += (o, e) => GenerateCode();
            Controls.Add(btnGen);
            btnRefresh = MakeBtn("刷新", P(166), P(312), P(70));
            btnRefresh.Click += (o, e) => { PollOnce(); };
            Controls.Add(btnRefresh);
            btnClose = MakeBtn("关闭", P(630), P(548), P(90));
            btnClose.Click += (o, e) => { Close(); };
            Controls.Add(btnClose);

            Label cHead = new Label();
            cHead.AutoSize = true;
            cHead.Text = "插队码（最近 200 个）";
            cHead.ForeColor = Ui.Sub;
            cHead.Font = new Font("Microsoft YaHei UI", 9f);
            cHead.Location = new Point(P(18), P(348));
            Controls.Add(cHead);

            lstCodes = new ListBox();
            lstCodes.Location = new Point(P(18), P(372));
            lstCodes.Size = new Size(P(330), P(160));
            lstCodes.Font = new Font("Consolas", 9f);
            lstCodes.IntegralHeight = false;
            Controls.Add(lstCodes);

            txtLog = new TextBox();
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.BorderStyle = BorderStyle.FixedSingle;
            txtLog.BackColor = Ui.LogBg;
            txtLog.ForeColor = Ui.Ink;
            txtLog.Font = new Font("Consolas", 9f);
            txtLog.Location = new Point(P(360), P(372));
            txtLog.Size = new Size(P(358), P(160));
            Controls.Add(txtLog);

            lblMsg = new Label();
            lblMsg.AutoSize = false;
            lblMsg.Size = new Size(P(590), P(24));
            lblMsg.Location = new Point(P(18), P(548));
            lblMsg.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            lblMsg.ForeColor = Ui.Green;
            lblMsg.Text = "";
            Controls.Add(lblMsg);

            tick = new System.Windows.Forms.Timer();
            tick.Interval = 2000;
            tick.Tick += (o, e) => { PollOnce(); };
            tick.Start();
            Shown += (o, e) => { AppendLog("服务地址：" + RemoteQueue.BaseUrl); PollOnce(); };
            FormClosed += (o, e) => { if (tick != null) { tick.Stop(); tick.Dispose(); } if (instance == this) instance = null; };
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
                Dictionary<string, object> o = RemoteQueue.Admin("GET", "/api/admin/queue", null, out err);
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
        }

        void Apply(Dictionary<string, object> o)
        {
            lblInfo.ForeColor = Ui.Sub;
            notifyOn = RemoteQueue.Str(o, "notifyEnabled", "True") != "False";
            int wc = RemoteQueue.Int(o, "waitingCount", 0);
            int maxQ = RemoteQueue.Int(o, "maxQueue", 500);
            int pc = RemoteQueue.Int(o, "priorityCount", 0);
            lblInfo.Text = "叫号：" + (notifyOn ? "开启" : "休息中（暂停叫号）") + " · 等待 " + wc + " / " + maxQ + " 人 · 优先票 " + pc + " 张";
            btnNotify.Text = notifyOn ? "暂停叫号（休息）" : "恢复叫号";

            Dictionary<string, object> cur = null;
            if (o.ContainsKey("current") && o["current"] != null) cur = o["current"] as Dictionary<string, object>;
            if (cur != null)
            {
                curTicket = RemoteQueue.Str(cur, "ticket", "");
                curState = RemoteQueue.Str(cur, "state", "");
                string stName = curState == "offered" ? "已叫号，等待客户端响应" : curState == "responded" ? "客户端已响应，等待你确认接入" : curState == "serving" ? "已确认，服务中" : curState;
                int rem = 0;
                if (cur.ContainsKey("remainingMs")) { try { rem = (int)(Convert.ToInt64(cur["remainingMs"]) / 1000); } catch { } }
                string nm = RemoteQueue.Str(cur, "name", "");
                lblCur.Text = "当前叫号：" + curTicket + (nm != "" ? "（" + nm + "）" : "") + " · " + stName + (rem > 0 && curState != "serving" ? (" · 剩余 " + rem + " 秒") : "");
                lblCur.ForeColor = curState == "responded" ? Color.FromArgb(0x9A, 0x6A, 0x00) : Ui.Ink;
            }
            else
            {
                curTicket = ""; curState = "";
                lblCur.Text = "当前叫号：无（空闲）";
                lblCur.ForeColor = Ui.Ink;
            }
            btnConfirm.Enabled = curState == "responded";
            btnComplete.Enabled = curTicket != "";
            btnSkip.Enabled = curTicket != "";
            btnPrioritize.Enabled = waiting.Count > 0;

            waiting = ToList(o, "waiting");
            string picked = lstQueue.SelectedIndex >= 0 ? Convert.ToString(lstQueue.SelectedItem) : "";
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
            btnPrioritize.Enabled = waiting.Count > 0;

            lstCodes.BeginUpdate();
            lstCodes.Items.Clear();
            foreach (Dictionary<string, object> c in ToList(o, "codes"))
            {
                bool used = RemoteQueue.Str(c, "used", "") == "True";
                lstCodes.Items.Add(RemoteQueue.Str(c, "code", "") + (used ? "  已用" : "  可用"));
            }
            lstCodes.EndUpdate();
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

        void Post(string path, string body)
        {
            Thread t = new Thread(() =>
            {
                string err;
                Dictionary<string, object> o = RemoteQueue.Admin("POST", path, body, out err);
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
                Dictionary<string, object> o = RemoteQueue.Admin("POST", "/api/admin/notify", "{\"enabled\":" + (want ? "true" : "false") + "}", out err);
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

        void GenerateCode()
        {
            Thread t = new Thread(() =>
            {
                string err;
                Dictionary<string, object> o = RemoteQueue.Admin("POST", "/api/admin/codes", "{\"count\":1}", out err);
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
