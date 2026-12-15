using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DshLauncher
{
    // 内嵌的 6 步教程数据 + 安装包（payload）。资源名由 build.bat 注入：
    //   /resource:tutorial-assets\steps.json,steps.json
    //   /resource:tutorial-assets\payload.zip,payload.zip
    internal sealed class TutorialStep
    {
        public string Id = "";
        public int Order;
        public string Title = "";
        public string ActionType = "";
        public string ActionTarget = "";
        public string Instruction = "";
        public string PromptRaw = "";
        public string Expected = "";
        public List<string> Notes = new List<string>();
        public string Video = "";
        public string VideoTitle = "";
    }

    internal sealed class TutorialPack
    {
        public string TutorialVersion = "";
        public string Title = "dsh-purge 安装与适配教程";
        public string Subtitle = "";
        public string PackVersion = "";
        public string PackFileName = "dsh-purge-1.1.71.zip";
        public string PackSha256 = "";
        public string DefaultSaveDir = "";
        public string DefaultSaveName = "";
        public string Hint = "";
    }

    internal sealed class TutorialData
    {
        public TutorialPack Pack = new TutorialPack();
        public List<TutorialStep> Steps = new List<TutorialStep>();

        public static string ReadRes(string name)
        {
            Assembly asm = typeof(TutorialData).Assembly;
            using (Stream s = asm.GetManifestResourceStream(name))
            {
                if (s == null) throw new Exception("缺少内嵌资源: " + name);
                using (StreamReader r = new StreamReader(s, Encoding.UTF8))
                    return r.ReadToEnd();
            }
        }

        public static byte[] ReadResBytes(string name)
        {
            Assembly asm = typeof(TutorialData).Assembly;
            using (Stream s = asm.GetManifestResourceStream(name))
            {
                if (s == null) throw new Exception("缺少内嵌资源: " + name);
                using (MemoryStream ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }

        public static TutorialData Load()
        {
            string json = ReadRes("steps.json");
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            Dictionary<string, object> root = (Dictionary<string, object>)ser.DeserializeObject(json);
            TutorialData d = new TutorialData();
            TutorialPack p = d.Pack;
            if (root.ContainsKey("title")) p.Title = Convert.ToString(root["title"]);
            if (root.ContainsKey("subtitle")) p.Subtitle = Convert.ToString(root["subtitle"]);
            if (root.ContainsKey("tutorialVersion")) p.TutorialVersion = Convert.ToString(root["tutorialVersion"]);
            if (root.ContainsKey("packVersion")) p.PackVersion = Convert.ToString(root["packVersion"]);
            if (root.ContainsKey("payload"))
            {
                Dictionary<string, object> pay = root["payload"] as Dictionary<string, object>;
                if (pay != null)
                {
                    if (pay.ContainsKey("filename")) p.PackFileName = Convert.ToString(pay["filename"]);
                    if (pay.ContainsKey("sha256")) p.PackSha256 = Convert.ToString(pay["sha256"]);
                    if (pay.ContainsKey("sizeBytes")) { }
                    if (pay.ContainsKey("afterSave"))
                    {
                        Dictionary<string, object> a = pay["afterSave"] as Dictionary<string, object>;
                        if (a != null && a.ContainsKey("hint")) p.Hint = Convert.ToString(a["hint"]);
                    }
                    if (pay.ContainsKey("saveAs"))
                    {
                        Dictionary<string, object> s = pay["saveAs"] as Dictionary<string, object>;
                        if (s != null)
                        {
                            if (s.ContainsKey("defaultDir")) p.DefaultSaveDir = Convert.ToString(s["defaultDir"]);
                            if (s.ContainsKey("defaultName")) p.DefaultSaveName = Convert.ToString(s["defaultName"]);
                        }
                    }
                }
            }
            object[] arr = root["steps"] as object[];
            if (arr != null)
            {
                foreach (object o in arr)
                {
                    Dictionary<string, object> it = o as Dictionary<string, object>;
                    if (it == null) continue;
                    TutorialStep st = new TutorialStep();
                    if (it.ContainsKey("id")) st.Id = Convert.ToString(it["id"]);
                    if (it.ContainsKey("order")) st.Order = Convert.ToInt32(it["order"]);
                    if (it.ContainsKey("title")) st.Title = Convert.ToString(it["title"]);
                    if (it.ContainsKey("promptRaw")) st.PromptRaw = Convert.ToString(it["promptRaw"]);
                    if (it.ContainsKey("expected")) st.Expected = Convert.ToString(it["expected"]);
                    if (it.ContainsKey("video")) st.Video = Convert.ToString(it["video"]);
                    if (it.ContainsKey("notes"))
                    {
                        object[] ns = it["notes"] as object[];
                        if (ns != null) foreach (object n in ns) st.Notes.Add(Convert.ToString(n));
                    }
                    if (it.ContainsKey("action"))
                    {
                        Dictionary<string, object> a = it["action"] as Dictionary<string, object>;
                        if (a != null)
                        {
                            if (a.ContainsKey("type")) st.ActionType = Convert.ToString(a["type"]);
                            if (a.ContainsKey("target")) st.ActionTarget = Convert.ToString(a["target"]);
                            if (a.ContainsKey("instruction")) st.Instruction = Convert.ToString(a["instruction"]);
                            if (a.ContainsKey("prompt") && string.IsNullOrEmpty(st.PromptRaw))
                                st.PromptRaw = Convert.ToString(a["prompt"]);
                        }
                    }
                    if (it.ContainsKey("videoChapter"))
                    {
                        Dictionary<string, object> vc = it["videoChapter"] as Dictionary<string, object>;
                        if (vc != null && vc.ContainsKey("title")) st.VideoTitle = Convert.ToString(vc["title"]);
                    }
                    d.Steps.Add(st);
                }
            }
            d.Steps.Sort((x, y) => x.Order.CompareTo(y.Order));
            return d;
        }
    }

    // 全部内容免费：6 步文本教程 + 内嵌安装包导出 + 视频讲解（需 GitHub 登录并 Star 解锁）。
    // 视频外置在 <exe目录>\videos\<步骤id>.mp4，不进 EXE。
    internal sealed class TutorialForm : Form
    {
        // 视频讲解不再收费：需要 GitHub 登录并给项目点 Star，且 Star 状态每次实时校验。
        static bool StarUnlocked(out string login)
        {
            login = GitHub.Login;
            string token = GitHub.DetectLocalToken();
            string err;
            if (!string.IsNullOrEmpty(token))
            {
                if (GitHub.CheckStar(token, GitHub.Repo, out err)) return true;
            }
            // 没有本机 token 时，按保存的 GitHub 用户名查公开 Star 列表
            if (!string.IsNullOrEmpty(login))
            {
                if (GitHub.CheckUserStar(login, GitHub.Repo, out err)) return true;
            }
            return false;
        }

        readonly float sc;
        int P(double v) { return UiKit.Px(sc, v); }

        readonly TutorialData data;
        readonly List<Button> navButtons = new List<Button>();
        readonly List<Label> navBadges = new List<Label>();
        readonly List<Panel> navMarks = new List<Panel>();
        int selected = 0;
        string savedPath = "";

        Label lblHead;
        Label lblSub;
        Label lblEyebrow;
        Label lblStepTitle;
        Label lblMode;
        Label lblPromptHead;
        TextBox txtPrompt;
        Button btnCopyPrompt;
        Button btnPlayVideo;
        Button btnCopyRepo;
        Label lblExpected;
        Label lblNotes;
        Label lblVideo;
        Label lblPackHead;
        Button btnExport;
        Button btnCopyAt;
        Button btnOpenFolder;
        Label lblStatus;
        System.Windows.Forms.Timer starTimer;
        string pendingVideoId = "";

        public TutorialForm()
        {
            sc = Dpi.Scale();
            if (sc <= 0f) sc = 1f;

            data = TutorialData.Load();

            Text = "破甲教程 · dsh-purge 安装与适配";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Ui.Page;
            Font = new Font("Microsoft YaHei UI", 10f);
            DoubleBuffered = true;
            ClientSize = new Size(P(920), P(700));
            UiKit.ApplyIcon(this, UiKit.Skin());

            BuildUi();
            SelectStep(0);
            FormClosed += (o, e) => { if (starTimer != null) { starTimer.Stop(); starTimer.Dispose(); } };
        }

        void BuildUi()
        {
            // 顶栏：图标 + 标题 + 副标题（与主窗一致的 24px 图标 + 14f 标题）
            PictureBox ico = new PictureBox();
            ico.Location = new Point(P(20), P(13));
            ico.Size = new Size(P(24), P(24));
            ico.SizeMode = PictureBoxSizeMode.Zoom;
            ico.BackColor = Color.Transparent;
            try { ico.Image = Mascot.IcoBitmap(UiKit.Skin(), 128); } catch { }
            Controls.Add(ico);

            lblHead = new Label();
            lblHead.AutoSize = true;
            lblHead.Text = data.Pack.Title;
            lblHead.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            lblHead.ForeColor = Ui.Ink;
            lblHead.Location = new Point(P(54), P(10));
            Controls.Add(lblHead);

            lblSub = new Label();
            lblSub.AutoSize = true;
            lblSub.Text = data.Pack.Subtitle + "   ·   教程 v" + data.Pack.TutorialVersion +
                          "   ·   内核包 " + data.Pack.PackVersion + "   ·   免费 · Star 解锁视频";
            lblSub.Font = new Font("Microsoft YaHei UI", 9f);
            lblSub.ForeColor = Ui.Sub;
            lblSub.Location = new Point(P(54), P(38));
            Controls.Add(lblSub);

            // 左侧步骤导航：每一项 = 左边序号条 + 序号 + 标题；选中项有蓝色左边条和浅蓝底
            int navX = P(20), navY = P(84), navW = P(208), navItemH = P(42), navGap = P(6);
            for (int i = 0; i < data.Steps.Count; i++)
            {
                int idx = i;
                TutorialStep st = data.Steps[i];

                Panel item = new Panel();
                item.Location = new Point(navX, navY + i * (navItemH + navGap));
                item.Size = new Size(navW, navItemH);
                item.BackColor = Ui.Page;
                item.Cursor = Cursors.Hand;

                Panel mark = new Panel();
                mark.Location = new Point(0, 0);
                mark.Size = new Size(P(3), navItemH);
                mark.BackColor = Ui.Page;
                mark.Cursor = Cursors.Hand;
                item.Controls.Add(mark);

                Label num = new Label();
                num.AutoSize = false;
                num.Text = st.Order.ToString("00");
                num.Font = new Font("Consolas", 10f, FontStyle.Bold);
                num.ForeColor = Ui.Sub;
                num.BackColor = Color.Transparent;
                num.TextAlign = ContentAlignment.MiddleLeft;
                num.Location = new Point(P(14), 0);
                num.Size = new Size(P(26), navItemH);
                num.Cursor = Cursors.Hand;
                item.Controls.Add(num);

                Label txt = new Label();
                txt.AutoSize = false;
                txt.Text = st.Title;
                txt.Font = new Font("Microsoft YaHei UI", 9.5f);
                txt.ForeColor = Ui.Grey;
                txt.BackColor = Color.Transparent;
                txt.TextAlign = ContentAlignment.MiddleLeft;
                txt.Location = new Point(P(44), 0);
                txt.Size = new Size(navW - P(52), navItemH);
                txt.Cursor = Cursors.Hand;
                item.Controls.Add(txt);

                EventHandler click = (o, e) => SelectStep(idx);
                item.Click += click;
                mark.Click += click;
                num.Click += click;
                txt.Click += click;

                item.Paint += (o, e) =>
                {
                    using (Pen pen = new Pen(Ui.Hair))
                        e.Graphics.DrawRectangle(pen, 0, 0, item.Width - 1, item.Height - 1);
                };

                Controls.Add(item);
                navBadges.Add(num);
                navMarks.Add(mark);
                // 占位：把标题 Label 存进按钮列表以复用状态刷新
                Button hidden = new Button();
                hidden.Visible = false;
                Controls.Add(hidden);
                hidden.Tag = item;
                navButtons.Add(hidden);
                item.Tag = txt;
                navTitleLabels.Add(txt);
            }

            // 顶部发丝线
            Paint += (o, e) =>
            {
                using (Pen pen = new Pen(Ui.Hair))
                    e.Graphics.DrawLine(pen, 0, P(70), ClientSize.Width, P(70));
            };

            // 右侧内容卡片：白底 + 发丝线边框
            FramePanel card = UiKit.Frame(this, sc, 240, 84, 660, 566, Ui.Page);

            lblEyebrow = new Label();
            lblEyebrow.AutoSize = true;
            lblEyebrow.Font = new Font("Consolas", 9f, FontStyle.Bold);
            lblEyebrow.ForeColor = Ui.Sub;
            lblEyebrow.Location = new Point(P(20), P(16));
            card.Controls.Add(lblEyebrow);

            lblStepTitle = new Label();
            lblStepTitle.AutoSize = false;
            lblStepTitle.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            lblStepTitle.ForeColor = Ui.Ink;
            lblStepTitle.Location = new Point(P(20), P(34));
            lblStepTitle.Size = new Size(P(620), P(28));
            card.Controls.Add(lblStepTitle);

            lblMode = new Label();
            lblMode.AutoSize = false;
            lblMode.Font = new Font("Microsoft YaHei UI", 9.5f);
            lblMode.ForeColor = Ui.Grey;
            lblMode.Location = new Point(P(20), P(66));
            lblMode.Size = new Size(P(620), P(22));
            card.Controls.Add(lblMode);

            AddRule(card, 96);

            lblPromptHead = new Label();
            lblPromptHead.AutoSize = true;
            lblPromptHead.Text = "要发送的话";
            lblPromptHead.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            lblPromptHead.ForeColor = Ui.Sub;
            lblPromptHead.Location = new Point(P(20), P(108));
            card.Controls.Add(lblPromptHead);

            txtPrompt = MakeBox(card, 20, 128, 620, 96);
            txtPrompt.Font = new Font("Consolas", 10.5f);

            btnCopyPrompt = UiKit.Primary("复制这段话", sc, 20, 234, 112, 28);
            btnCopyPrompt.Click += (o, e) => CopyPrompt();
            card.Controls.Add(btnCopyPrompt);

            btnPlayVideo = UiKit.Ghost("▶ 播放本步视频", sc, 142, 234, 140, 28);
            btnPlayVideo.Click += (o, e) => PlayVideo();
            card.Controls.Add(btnPlayVideo);

            btnCopyRepo = UiKit.Ghost("打开 GitHub 点 Star", sc, 292, 234, 156, 28);
            btnCopyRepo.Click += (o, e) => OpenRepoAndWatch();
            card.Controls.Add(btnCopyRepo);

            // 预期结果
            Label lblExpectedHead = new Label();
            lblExpectedHead.AutoSize = true;
            lblExpectedHead.Text = "预期结果";
            lblExpectedHead.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            lblExpectedHead.ForeColor = Ui.Sub;
            lblExpectedHead.Location = new Point(P(20), P(276));
            card.Controls.Add(lblExpectedHead);

            lblExpected = new Label();
            lblExpected.AutoSize = false;
            lblExpected.Font = new Font("Microsoft YaHei UI", 9.5f);
            lblExpected.ForeColor = Ui.Ink;
            lblExpected.Location = new Point(P(20), P(295));
            lblExpected.Size = new Size(P(620), P(38));
            card.Controls.Add(lblExpected);

            // 注意事项
            Label lblNotesHead = new Label();
            lblNotesHead.AutoSize = true;
            lblNotesHead.Text = "注意事项";
            lblNotesHead.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            lblNotesHead.ForeColor = Ui.Sub;
            lblNotesHead.Location = new Point(P(20), P(340));
            card.Controls.Add(lblNotesHead);

            lblNotes = new Label();
            lblNotes.AutoSize = false;
            lblNotes.Font = new Font("Microsoft YaHei UI", 9f);
            lblNotes.ForeColor = Ui.Grey;
            lblNotes.Location = new Point(P(20), P(359));
            lblNotes.Size = new Size(P(620), P(76));
            card.Controls.Add(lblNotes);

            lblVideo = new Label();
            lblVideo.AutoSize = false;
            lblVideo.Location = new Point(P(20), P(438));
            lblVideo.Size = new Size(P(620), P(20));
            lblVideo.ForeColor = Ui.Sub;
            lblVideo.Font = new Font("Microsoft YaHei UI", 9f);
            card.Controls.Add(lblVideo);

            AddRule(card, 462);

            lblPackHead = new Label();
            lblPackHead.AutoSize = true;
            lblPackHead.Text = "安装包";
            lblPackHead.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            lblPackHead.ForeColor = Ui.Sub;
            lblPackHead.Location = new Point(P(20), P(472));
            card.Controls.Add(lblPackHead);

            btnExport = UiKit.Ghost("导出安装包", sc, 20, 492, 110, 28);
            btnExport.Click += (o, e) => ExportPack();
            card.Controls.Add(btnExport);

            btnCopyAt = UiKit.Ghost("复制 @路径", sc, 140, 492, 106, 28);
            btnCopyAt.Click += (o, e) => CopyAtPath();
            card.Controls.Add(btnCopyAt);

            btnOpenFolder = UiKit.Ghost("打开所在目录", sc, 256, 492, 118, 28);
            btnOpenFolder.Click += (o, e) => OpenFolder();
            card.Controls.Add(btnOpenFolder);

            // 底部状态条
            lblStatus = new Label();
            lblStatus.AutoSize = false;
            lblStatus.Location = new Point(P(22), P(662));
            lblStatus.Size = new Size(P(760), P(24));
            lblStatus.ForeColor = Ui.Sub;
            lblStatus.Font = new Font("Microsoft YaHei UI", 9f);
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblStatus);

            Button btnClose = UiKit.Ghost("关闭", sc, 812, 660, 88, 28);
            btnClose.Click += (o, e) => Close();
            Controls.Add(btnClose);
        }

        readonly List<Label> navTitleLabels = new List<Label>();

        void AddRule(Control parent, double y)
        {
            Panel rule = new Panel();
            rule.Location = new Point(P(20), P(y));
            rule.Size = new Size(P(620), 1);
            rule.BackColor = Ui.Hair;
            parent.Controls.Add(rule);
        }

        TextBox MakeBox(Control parent, double x, double y, double w, double h)
        {
            FramePanel box = UiKit.Frame(parent, sc, x, y, w, h, Color.White);
            TextBox t = new TextBox();
            t.Location = new Point(P(10), P(8));
            t.Size = new Size(P(w - 20), P(h - 16));
            t.Multiline = true;
            t.ReadOnly = true;
            t.TabStop = false;
            t.BorderStyle = BorderStyle.None;
            t.BackColor = Color.White;
            t.ForeColor = Ui.Ink;
            t.Font = new Font("Microsoft YaHei UI", 9.5f);
            t.ScrollBars = ScrollBars.Vertical;
            t.WordWrap = true;
            box.Controls.Add(t);
            return t;
        }

        void SelectStep(int idx)
        {
            if (idx < 0 || idx >= data.Steps.Count) return;
            selected = idx;
            for (int i = 0; i < navTitleLabels.Count; i++)
            {
                bool on = i == idx;
                Panel item = navButtons[i].Tag as Panel;
                if (item != null)
                {
                    item.BackColor = on ? Ui.BlueSoft : Ui.Page;
                    item.Invalidate();
                }
                navBadges[i].ForeColor = on ? Ui.Blue : Ui.Sub;
                navTitleLabels[i].ForeColor = on ? Ui.Blue : Ui.Grey;
                navTitleLabels[i].Font = new Font("Microsoft YaHei UI", 9.5f, on ? FontStyle.Bold : FontStyle.Regular);
                navMarks[i].BackColor = on ? Ui.Blue : Ui.Page;
            }

            TutorialStep st = data.Steps[idx];
            lblEyebrow.Text = "STEP " + st.Order.ToString("00") + " / " + data.Steps.Count.ToString("00");
            lblStepTitle.Text = st.Title;
            lblMode.Text = TargetDisplay(st);
            lblPromptHead.Text = string.IsNullOrEmpty(st.PromptRaw) ? "操作说明" : "要发送的话（复制后粘贴到上面位置）";
            RefreshPromptText();

            lblExpected.Text = string.IsNullOrWhiteSpace(st.Expected) ? "—" : st.Expected;
            if (st.Notes.Count == 0) lblNotes.Text = "—";
            else
            {
                StringBuilder sb = new StringBuilder();
                foreach (string n in st.Notes)
                {
                    if (sb.Length > 0) sb.Append(Environment.NewLine);
                    sb.Append("· ").Append(n);
                }
                lblNotes.Text = sb.ToString();
            }

            // 第一步才有安装包相关按钮
            bool isInstall = st.ActionType == "download-then-prompt";
            btnExport.Visible = isInstall;
            btnCopyAt.Visible = isInstall;
            btnOpenFolder.Visible = isInstall;
            lblPackHead.Visible = isInstall;
            btnCopyPrompt.Visible = !string.IsNullOrEmpty(st.PromptRaw);

            // 视频免费，但需 GitHub 登录并给项目点 Star（点击播放时实时校验）
            btnPlayVideo.Visible = true;
            btnPlayVideo.BringToFront();
            btnPlayVideo.Text = "▶ 播放本步视频";
            lblVideo.Text = "视频讲解（免费 · GitHub 登录并 Star 后解锁）：" + (st.VideoTitle ?? st.Title);

            RefreshStatus();
        }

        string TargetDisplay(TutorialStep st)
        {
            string t = (st.ActionTarget ?? "").Trim();
            if (t.Length == 0 && st.ActionType == "download-then-prompt") t = "dsh";
            if (t.Length == 0 && st.ActionType == "chat-prompt") t = "dsh";
            if (t.Length == 0 && !string.IsNullOrEmpty(st.PromptRaw)) t = "dsh";
            switch (t.ToLowerInvariant())
            {
                case "dsh": return "发给：DSH 会话（打开 DeepSeek Harness，把下面这段话粘进对话框发送）";
                case "workbuddy": return "发给：WorkBuddy 会话（打开 WorkBuddy，把下面这段话粘进对话框发送）";
                case "": return "本步无需发送消息，按下方说明操作即可。";
                default: return "发给：" + t;
            }
        }

        string ResolvePrompt()
        {
            TutorialStep st = data.Steps[selected];
            string s = st.PromptRaw ?? "";
            if (s.Contains("{{SAVED_PATH}}"))
            {
                if (string.IsNullOrEmpty(savedPath)) return "";
                s = s.Replace("{{SAVED_PATH}}", savedPath);
            }
            return s;
        }

        void CopyPrompt()
        {
            string s = ResolvePrompt();
            if (string.IsNullOrEmpty(s))
            {
                MessageBox.Show(this, "请先在第 1 步点击「导出安装包」，生成真实磁盘路径后再复制。", "破甲教程",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SetClipboardSafe(s);
            lblStatus.ForeColor = Ui.Green;
            lblStatus.Text = "已复制指令：" + s;
        }

        void CopyAtPath()
        {
            if (string.IsNullOrEmpty(savedPath) || !File.Exists(savedPath))
            {
                MessageBox.Show(this, "还没有导出安装包，请先点击「导出安装包」。", "破甲教程",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SetClipboardSafe("@" + savedPath);
            lblStatus.ForeColor = Ui.Green;
            lblStatus.Text = "已复制：@" + savedPath;
        }

        void OpenFolder()
        {
            if (string.IsNullOrEmpty(savedPath) || !File.Exists(savedPath))
            {
                MessageBox.Show(this, "还没有导出安装包，请先点击「导出安装包」。", "破甲教程",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + savedPath + "\""); }
            catch { }
        }

        void SetClipboardSafe(string text)
        {
            try { Clipboard.SetText(text); } catch { }
            Application.DoEvents();
        }

        static string Sha256Hex(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(bytes);
                StringBuilder sb = new StringBuilder();
                foreach (byte b in h) sb.Append(b.ToString("X2"));
                return sb.ToString();
            }
        }

        static string Sha256File(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                byte[] h = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder();
                foreach (byte b in h) sb.Append(b.ToString("X2"));
                return sb.ToString();
            }
        }

        void ExportPack()
        {
            try
            {
                byte[] payload = TutorialData.ReadResBytes("payload.zip");
                string want = (data.Pack.PackSha256 ?? "").ToUpperInvariant();
                string got = Sha256Hex(payload);
                if (!string.IsNullOrEmpty(want) && want != got)
                {
                    MessageBox.Show(this, "内嵌安装包校验失败，EXE 自身可能损坏。", "破甲教程",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                string dir = Environment.ExpandEnvironmentVariables(data.Pack.DefaultSaveDir ?? "");
                if (string.IsNullOrEmpty(dir)) dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string name = string.IsNullOrEmpty(data.Pack.DefaultSaveName) ? data.Pack.PackFileName : data.Pack.DefaultSaveName;

                using (SaveFileDialog dlg = new SaveFileDialog())
                {
                    dlg.Title = "保存 dsh-purge 安装包";
                    dlg.FileName = name;
                    dlg.Filter = "Zip 安装包 (*.zip)|*.zip|所有文件 (*.*)|*.*";
                    dlg.InitialDirectory = dir;
                    dlg.OverwritePrompt = true;
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    string target = dlg.FileName;

                    // 已存在且哈希一致：直接复用，不重复写盘
                    if (File.Exists(target) && string.Equals(Sha256File(target), got, StringComparison.OrdinalIgnoreCase))
                    {
                        savedPath = target;
                        RefreshPromptText();
                        RefreshStatus();
                        lblStatus.ForeColor = Ui.Green;
                        lblStatus.Text = "已存在相同文件的副本，直接复用：" + target;
                        return;
                    }

                    File.WriteAllBytes(target, payload);
                    string after = Sha256File(target);
                    if (!string.Equals(after, got, StringComparison.OrdinalIgnoreCase))
                    {
                        MessageBox.Show(this, "写盘后校验不一致，安装包可能损坏，请重试或换一个目录。", "破甲教程",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                    savedPath = target;
                    RefreshPromptText();
                    RefreshStatus();
                    lblStatus.ForeColor = Ui.Green;
                    lblStatus.Text = "已导出并校验一致：" + target;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导出失败：" + ex.Message, "破甲教程", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        void RefreshPromptText()
        {
            if (data == null || selected < 0 || selected >= data.Steps.Count) return;
            TutorialStep st = data.Steps[selected];
            bool hasPrompt = !string.IsNullOrEmpty(st.PromptRaw);
            string shown = st.PromptRaw ?? "";
            if (hasPrompt && shown.Contains("{{SAVED_PATH}}"))
            {
                shown = shown.Replace("{{SAVED_PATH}}", string.IsNullOrEmpty(savedPath) ? "<先点「导出安装包」，路径会自动填入>" : savedPath);
            }
            if (hasPrompt) { txtPrompt.Text = shown; txtPrompt.ForeColor = Ui.Ink; }
            else { txtPrompt.Text = string.IsNullOrEmpty(st.Instruction) ? "（本步无需发送消息）" : st.Instruction; txtPrompt.ForeColor = Ui.Grey; }
            try { txtPrompt.SelectionStart = 0; txtPrompt.SelectionLength = 0; } catch { }
        }

        void RefreshStatus()
        {
            if (string.IsNullOrEmpty(savedPath))
            {
                lblStatus.ForeColor = Ui.Sub;
                lblStatus.Text = "安装包：未导出（第 1 步点击「导出安装包」可写出到本地并自动复制路径）。";
            }
            else
            {
                lblStatus.ForeColor = Ui.Green;
                lblStatus.Text = "安装包：" + savedPath;
            }
        }

        // 打开 GitHub 仓库页让用户自己登录并点 Star；同时启动轮询，检测到 Star 后自动播放待播视频。
        void OpenRepoAndWatch()
        {
            string url = GitHub.RepoUrl(GitHub.Repo);
            try { System.Diagnostics.Process.Start(url); }
            catch { }
            try { Clipboard.SetText(url); } catch { }
            lblStatus.ForeColor = Ui.Sub;
            lblStatus.Text = "已打开 GitHub 仓库页（若没自动跳转，链接已复制：「" + url + "」粘到浏览器打开）。在网页登录 GitHub 并点 Star，这里会自动检测。";
            StartStarWatch();
        }

        void StartStarWatch()
        {
            if (starTimer == null)
            {
                starTimer = new System.Windows.Forms.Timer();
                starTimer.Interval = 5000;
                starTimer.Tick += (o, e) => CheckStarTick();
            }
            starTimer.Start();
        }

        void CheckStarTick()
        {
            string login;
            if (!StarUnlocked(out login)) return;
            if (starTimer != null) starTimer.Stop();
            lblStatus.ForeColor = Ui.Green;
            lblStatus.Text = "已确认 Star，视频已解锁！" + (string.IsNullOrEmpty(login) ? "" : "（账号：" + login + "）");
            if (!string.IsNullOrEmpty(pendingVideoId))
            {
                string id = pendingVideoId;
                pendingVideoId = "";
                PlayVideoFile(id);
            }
        }

        void PlayVideo()
        {
            TutorialStep st = data.Steps[selected];
            string login;
            if (!StarUnlocked(out login))
            {
                pendingVideoId = st.Id;
                OpenRepoAndWatch();
                return;
            }
            PlayVideoFile(st.Id);
        }

        void PlayVideoFile(string id)
        {
            string baseDir = Cfg.ExeDir ?? AppDomain.CurrentDomain.BaseDirectory;
            string cand = Path.Combine(Path.Combine(baseDir, "videos"), id + ".mp4");
            if (!File.Exists(cand))
            {
                MessageBox.Show(this,
                    "未找到视频文件：" + cand + Environment.NewLine + Environment.NewLine +
                    "请把视频包解压到程序同目录的 videos 文件夹（文件名 = 步骤 id，例如 " + id + ".mp4）。",
                    "破甲教程", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { System.Diagnostics.Process.Start(cand); } catch { }
        }
    }
}
