using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DshLauncher
{
    // 三版教程数据（对应 DSH 内核 0.2.2 / 0.3.0 / 0.4.0）：不再随 exe 分发，Star 校验通过后由服务器下发。
    // 安装包同样不内嵌，运行时从 Release/镜像下载并校验 SHA256。
    internal sealed class TutorialEditionInfo
    {
        public readonly string Name;
        public readonly string Kernel;
        public readonly string Resource;
        public TutorialEditionInfo(string name, string kernel, string resource)
        {
            Name = name;
            Kernel = kernel;
            Resource = resource;
        }
    }

    internal sealed class TutorialStep
    {
        public string Id = "";
        public int Order;
        public string Title = "";
        public string ActionType = "";
        public string ActionTarget = "";
        public string PayloadId = "";
        public string Instruction = "";
        public string PromptRaw = "";
        public string Expected = "";
        public string Warning = "";
        public List<string> Notes = new List<string>();
        public string Video = "";
        public string VideoTitle = "";
    }

    internal sealed class TutorialPack
    {
        public string Id = "";
        public string TutorialVersion = "";
        public string Title = "dsh-purge 安装与适配教程";
        public string Subtitle = "";
        public string PackVersion = "";
        public string PayloadVersion = "";
        public string DisplayName = "";
        public string PackFileName = "dsh-purge-1.1.71.zip";
        public string PackSha256 = "";
        public long SizeBytes = 0;
        public string DefaultSaveDir = "";
        public string DefaultSaveName = "";
        public string Hint = "";
        public List<string> DownloadUrls = new List<string>();
        public string DownloadLabel
        {
            get { return "下载" + (string.IsNullOrEmpty(DisplayName) ? PackFileName : DisplayName); }
        }
    }

    internal sealed class TutorialData
    {
        public TutorialPack Pack = new TutorialPack();
        public List<TutorialPack> Payloads = new List<TutorialPack>();
        public List<TutorialStep> Steps = new List<TutorialStep>();
        public string Banner = "插件作者不是我，我只是免费给小白提供教程";
        public string Kernel = "";

        // 顺序与 DSH 内核版本一一对应；版本调整时只改这里和服务器教程目录。
        public static readonly TutorialEditionInfo[] Editions = new TutorialEditionInfo[]
        {
            new TutorialEditionInfo("第一版", "0.2.2", "edition-1.json"),
            new TutorialEditionInfo("第二版", "0.3.0", "edition-2.json"),
            new TutorialEditionInfo("第三版", "0.4.0", "edition-3.json")
        };

        static readonly object CloudGate = new object();
        static TutorialData[] cloud;

        // 把服务端下发的 editions 数组解析成三版教程并整体替换；任何一版缺失/损坏都不替换。
        public static string ApplyEditions(object editionsObj)
        {
            object[] arr = editionsObj as object[];
            if (arr == null || arr.Length == 0) return "教程数据格式错误（缺少版本列表）";
            TutorialData[] next = new TutorialData[Editions.Length];
            foreach (object o in arr)
            {
                Dictionary<string, object> item = o as Dictionary<string, object>;
                if (item == null) continue;
                int ed;
                try { ed = Convert.ToInt32(item.ContainsKey("edition") ? item["edition"] : 0); }
                catch { continue; }
                int idx = ed - 1;
                if (idx < 0 || idx >= Editions.Length) continue;
                string json = item.ContainsKey("data") ? Convert.ToString(item["data"]) : "";
                if (string.IsNullOrEmpty(json)) continue;
                try { next[idx] = Parse(json, idx); }
                catch (Exception ex) { return "教程数据解析失败：" + ex.Message; }
            }
            for (int i = 0; i < next.Length; i++)
                if (next[i] == null) return "教程数据不完整（缺少第 " + (i + 1) + " 版）";
            lock (CloudGate) { cloud = next; }
            return "";
        }

        public static bool CloudReady
        {
            get { lock (CloudGate) { return cloud != null; } }
        }

        public static TutorialData Load(int editionIndex)
        {
            if (editionIndex < 0 || editionIndex >= Editions.Length) editionIndex = Editions.Length - 1;
            lock (CloudGate)
            {
                if (cloud != null && cloud[editionIndex] != null) return cloud[editionIndex];
            }
            return Placeholder(editionIndex);
        }

        // 解锁前只用于撑起界面（标题/三版选择条/空正文），不含任何教程正文。
        static TutorialData Placeholder(int editionIndex)
        {
            TutorialData d = new TutorialData();
            d.Kernel = Editions[editionIndex].Kernel;
            d.Pack.Title = "修电脑教程";
            d.Pack.Subtitle = "教程内容需要 GitHub Star 解锁";
            d.Pack.TutorialVersion = "";
            TutorialStep st = new TutorialStep();
            st.Order = 1;
            st.Title = "教程内容尚未加载";
            st.Expected = "先在浏览器里给项目仓库点 Star，再填写 GitHub 用户名并点「检查」。";
            d.Steps.Add(st);
            return d;
        }

        static TutorialData Parse(string json, int editionIndex)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            Dictionary<string, object> root = ser.DeserializeObject(json) as Dictionary<string, object>;
            if (root == null) throw new Exception("教程 JSON 根节点无效");
            TutorialData d = new TutorialData();
            d.Kernel = Editions[editionIndex].Kernel;
            TutorialPack p = d.Pack;
            if (root.ContainsKey("title")) p.Title = Convert.ToString(root["title"]);
            if (root.ContainsKey("subtitle")) p.Subtitle = Convert.ToString(root["subtitle"]);
            if (root.ContainsKey("tutorialVersion")) p.TutorialVersion = Convert.ToString(root["tutorialVersion"]);
            if (root.ContainsKey("packVersion")) p.PackVersion = Convert.ToString(root["packVersion"]);
            if (root.ContainsKey("banner")) d.Banner = Convert.ToString(root["banner"]);
            // 新格式：payloads 数组（每步按 action.payloadId 取自己的附件）；旧格式：单个 payload。
            if (root.ContainsKey("payloads"))
            {
                object[] ps = root["payloads"] as object[];
                if (ps != null)
                {
                    foreach (object o in ps)
                    {
                        Dictionary<string, object> pd = o as Dictionary<string, object>;
                        if (pd == null) continue;
                        TutorialPack item = d.Payloads.Count == 0 ? d.Pack : new TutorialPack();
                        LoadPayload(pd, item);
                        d.Payloads.Add(item);
                    }
                }
            }
            else if (root.ContainsKey("payload"))
            {
                Dictionary<string, object> pd = root["payload"] as Dictionary<string, object>;
                if (pd != null)
                {
                    LoadPayload(pd, d.Pack);
                    d.Payloads.Add(d.Pack);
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
                    if (it.ContainsKey("warning")) st.Warning = Convert.ToString(it["warning"]);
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
                            if (a.ContainsKey("payloadId")) st.PayloadId = Convert.ToString(a["payloadId"]);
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

        static void LoadPayload(Dictionary<string, object> pay, TutorialPack p)
        {
            if (pay.ContainsKey("id")) p.Id = Convert.ToString(pay["id"]);
            if (pay.ContainsKey("filename")) p.PackFileName = Convert.ToString(pay["filename"]);
            if (pay.ContainsKey("displayName")) p.DisplayName = Convert.ToString(pay["displayName"]);
            if (pay.ContainsKey("version")) p.PayloadVersion = Convert.ToString(pay["version"]);
            if (pay.ContainsKey("sha256")) p.PackSha256 = Convert.ToString(pay["sha256"]);
            if (pay.ContainsKey("sizeBytes")) { try { p.SizeBytes = Convert.ToInt64(pay["sizeBytes"]); } catch { } }
            if (pay.ContainsKey("downloadUrls"))
            {
                object[] us = pay["downloadUrls"] as object[];
                if (us != null) foreach (object u in us) p.DownloadUrls.Add(Convert.ToString(u));
            }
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

    // 7 步文本教程 + 安装包下载（不内嵌）。教程内容需 GitHub 登录并给项目点 Star 后解锁（每次打开实时校验）。
    internal sealed class TutorialForm : Form
    {
        // 返回是否已解锁，并带出登录名与失败原因（供解锁门显示）。
        // 用户只填 GitHub 用户名（本机无需装 git）；由排队服务端代查公开 Star 列表并登记：
        // 同一 GitHub 用户名绑定首次通过校验的本机指纹（服务端 state.starUnlocks 记录）。
        // 校验通过后服务端返回一次性 token，随后换回三版教程 JSON（教程不随 exe 分发）。
        static bool StarUnlocked(string username, out string login, out string detail)
        {
            login = "";
            detail = "";
            username = (username ?? "").Trim().TrimStart('@');
            if (username.Length == 0)
            {
                detail = "请先填写你的 GitHub 用户名（浏览器里点 Star 的账号）";
                return false;
            }
            string err;
            Dictionary<string, object> o = GitHub.ServerStarCheck(username, out err);
            if (o == null)
            {
                detail = "校验服务连接失败（" + (string.IsNullOrEmpty(err) ? "无响应" : err) + "），请稍后重试";
                return false;
            }
            if (Convert.ToString(o.ContainsKey("ok") ? o["ok"] : false) == "True")
            {
                string token = Convert.ToString(o.ContainsKey("tutorialToken") ? o["tutorialToken"] : "");
                if (string.IsNullOrEmpty(token))
                {
                    detail = "服务端未返回教程授权，请稍后重试";
                    return false;
                }
                string ferr;
                Dictionary<string, object> tr = GitHub.FetchTutorial(token, out ferr);
                if (tr == null)
                {
                    detail = "教程数据获取失败（" + (string.IsNullOrEmpty(ferr) ? "无响应" : ferr) + "），请稍后重试";
                    return false;
                }
                if (Convert.ToString(tr.ContainsKey("ok") ? tr["ok"] : false) != "True")
                {
                    string tcode = Convert.ToString(tr.ContainsKey("error") ? tr["error"] : "");
                    string tmsg = Convert.ToString(tr.ContainsKey("message") ? tr["message"] : "");
                    detail = string.IsNullOrEmpty(tmsg)
                        ? ("教程数据获取失败" + (string.IsNullOrEmpty(tcode) ? "" : "（" + tcode + "）"))
                        : tmsg;
                    return false;
                }
                string applyErr = TutorialData.ApplyEditions(tr.ContainsKey("editions") ? tr["editions"] : null);
                if (!string.IsNullOrEmpty(applyErr))
                {
                    detail = applyErr;
                    return false;
                }
                login = Convert.ToString(o.ContainsKey("login") ? o["login"] : username);
                return true;
            }
            string code = Convert.ToString(o.ContainsKey("error") ? o["error"] : "");
            string msg = Convert.ToString(o.ContainsKey("message") ? o["message"] : "");
            if (code == "already_used") detail = string.IsNullOrEmpty(msg) ? "该 GitHub 用户名已经解锁过（每个用户名仅一次）" : msg;
            else if (code == "not_starred") detail = string.IsNullOrEmpty(msg) ? ("账号 " + username + " 还没有给仓库点 Star") : msg;
            else if (code == "not_found") detail = string.IsNullOrEmpty(msg) ? ("GitHub 用户「" + username + "」不存在") : msg;
            else if (code == "invalid_username") detail = string.IsNullOrEmpty(msg) ? "GitHub 用户名格式不正确" : msg;
            else if (code == "github_rate_limited") detail = "GitHub 查询繁忙，请稍等一分钟再试";
            else if (code == "github_error") detail = "GitHub 查询失败，请稍后重试";
            else detail = string.IsNullOrEmpty(msg) ? (string.IsNullOrEmpty(code) ? "校验失败" : code) : msg;
            return false;
        }

        readonly float sc;
        int P(double v) { return UiKit.Px(sc, v); }

        readonly TutorialData[] editionData = new TutorialData[TutorialData.Editions.Length];
        TutorialData data;
        int editionIndex;
        readonly List<FramePanel> editionBoxes = new List<FramePanel>();
        readonly List<Label> editionKernels = new List<Label>();
        readonly List<Label> editionSubs = new List<Label>();
        Label lblBanner;
        readonly List<Button> navButtons = new List<Button>();
        readonly List<Label> navBadges = new List<Label>();
        readonly List<Panel> navMarks = new List<Panel>();
        int selected = 0;
        readonly Dictionary<string, string> savedPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        Label lblHead;
        Label lblSub;
        Label lblEyebrow;
        Label lblStepTitle;
        Label lblMode;
        FramePanel warningBox;
        Label lblWarning;
        Label lblPromptHead;
        TextBox txtPrompt;
        Button btnCopyPrompt;
        Label lblExpected;
        Label lblNotes;
        Label lblPackHead;
        volatile bool exporting;
        Button btnExport;
        Button btnCopyAt;
        Button btnOpenFolder;
        Label lblStatus;
        System.Windows.Forms.Timer starTimer;
        bool unlocked;
        FramePanel card;
        FramePanel gate;
        Label lblGateStatus;
        TextBox txtGhUser;
        Button btnCheck;

        static TutorialForm instance;
        static readonly object Gate = new object();

        public static void ShowSingleton(IWin32Window owner)
        {
            TutorialForm inst;
            lock (Gate)
            {
                if (instance != null && !instance.IsDisposed)
                {
                    inst = instance;
                    PeerWindows.ActivatePeer(inst);
                    return;
                }
                instance = new TutorialForm();
                inst = instance;
            }
            PeerWindows.ShowPeer(inst, true);
        }
        readonly List<Panel> navItems = new List<Panel>();

        public TutorialForm()
        {
            sc = Dpi.Scale();
            if (sc <= 0f) sc = 1f;

            editionIndex = TutorialData.Editions.Length - 1;
            for (int i = 0; i < TutorialData.Editions.Length; i++)
                editionData[i] = TutorialData.Load(i);
            data = editionData[editionIndex];

            Text = "修电脑教程 · " + data.Pack.Title + " · DSH 内核 " + data.Kernel;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = Ui.Page;
            Font = new Font("Microsoft YaHei UI", 10f);
            DoubleBuffered = true;
            ClientSize = new Size(P(920), P(780));
            UiKit.ApplyIcon(this, UiKit.Skin());

            BuildUi();
            BuildGate();
            SelectStep(0);
            RefreshLock();
            if (!unlocked) StartStarWatch();
            FormClosed += (o, e) =>
            {
                if (starTimer != null) { starTimer.Stop(); starTimer.Dispose(); }
                lock (Gate) { if (instance == this) instance = null; }
            };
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
                          "   ·   内核包 " + data.Pack.PackVersion + "   ·   GitHub Star 解锁教程";
            lblSub.Font = new Font("Microsoft YaHei UI", 9f);
            lblSub.ForeColor = Ui.Sub;
            lblSub.Location = new Point(P(54), P(38));
            Controls.Add(lblSub);

            // 三版教程选择条：始终展开、位于最上方（横向），每项标明对应的 DSH 内核版本。
            BuildEditionTabs();

            // 顶端横幅：教程来源声明（常驻显示）
            Panel banner = new Panel();
            banner.Location = new Point(0, P(144));
            banner.Size = new Size(P(920), P(34));
            banner.BackColor = Ui.BlueSoft;
            Controls.Add(banner);
            lblBanner = new Label();
            lblBanner.AutoSize = false;
            lblBanner.Dock = DockStyle.Fill;
            lblBanner.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            lblBanner.ForeColor = Ui.Ink;
            lblBanner.TextAlign = ContentAlignment.MiddleCenter;
            lblBanner.BackColor = Color.Transparent;
            banner.Controls.Add(lblBanner);
            RefreshHeader();

            // 顶部发丝线（顶栏下方、横幅上下）
            Paint += (o, e) =>
            {
                using (Pen pen = new Pen(Ui.Hair))
                {
                    e.Graphics.DrawLine(pen, 0, P(70), ClientSize.Width, P(70));
                    e.Graphics.DrawLine(pen, 0, P(144), ClientSize.Width, P(144));
                    e.Graphics.DrawLine(pen, 0, P(178), ClientSize.Width, P(178));
                }
            };

            // 左侧步骤导航（按当前教程版本重建）
            BuildNav();

            // 右侧内容卡片：白底 + 发丝线边框
            card = UiKit.Frame(this, sc, 240, 190, 660, 540, Ui.Page);

            lblEyebrow = new Label();
            lblEyebrow.AutoSize = true;
            lblEyebrow.Font = new Font("Consolas", 9f, FontStyle.Bold);
            lblEyebrow.ForeColor = Ui.Sub;
            lblEyebrow.Location = new Point(P(20), P(16));
            card.Controls.Add(lblEyebrow);

            lblStepTitle = new Label();
            lblStepTitle.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold);
            lblStepTitle.ForeColor = Ui.Ink;
            lblStepTitle.Location = new Point(P(20), P(30));
            // 无警告时标题占满整行 600px（长标题一行放下）；有警告时只占 300px，给右上角红框留位置。
            // 高度 36：12 磅单行文字垂直居中后占约 34~64，标签底边 66，不会盖住下面的「发给：」行。
            lblStepTitle.AutoSize = false;
            lblStepTitle.TextAlign = ContentAlignment.MiddleLeft;
            lblStepTitle.Size = new Size(P(600), P(36));
            card.Controls.Add(lblStepTitle);

            lblMode = new Label();
            lblMode.AutoSize = false;
            lblMode.Font = new Font("Microsoft YaHei UI", 9.5f);
            lblMode.ForeColor = Ui.Grey;
            lblMode.Location = new Point(P(20), P(68));
            lblMode.Size = new Size(P(620), P(22));
            card.Controls.Add(lblMode);

            // 可选步骤警告：右上角红底白字警示框，只在该步骤配置了 warning 时显示。
            warningBox = UiKit.Frame(card, sc, 330, 14, 310, 48, Ui.Red);
            warningBox.BorderColor = Color.FromArgb(0x9F, 0x2A, 0x22);
            warningBox.Visible = false;
            lblWarning = new Label();
            lblWarning.AutoSize = false;
            lblWarning.BackColor = Ui.Red;
            lblWarning.ForeColor = Color.White;
            lblWarning.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            lblWarning.TextAlign = ContentAlignment.MiddleLeft;
            lblWarning.Location = new Point(P(12), 0);
            lblWarning.Size = new Size(P(286), P(48));
            warningBox.Controls.Add(lblWarning);
            // 后加入的兄弟控件默认排在前面；警告框必须提到最上层，否则会被标题/正文的白底盖住。
            warningBox.BringToFront();

            AddRule(card, 96);

            lblPromptHead = new Label();
            lblPromptHead.AutoSize = true;
            lblPromptHead.Text = "要发送的话";
            lblPromptHead.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            lblPromptHead.ForeColor = Ui.Sub;
            lblPromptHead.Location = new Point(P(20), P(108));
            card.Controls.Add(lblPromptHead);

            txtPrompt = MakeBox(card, 20, 128, 620, 96);
            txtPrompt.Font = new Font("Microsoft YaHei UI", 9f);

            btnCopyPrompt = UiKit.Primary("复制这段话", sc, 20, 234, 112, 28);
            btnCopyPrompt.Click += (o, e) => CopyPrompt();
            card.Controls.Add(btnCopyPrompt);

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

            AddRule(card, 448);

            lblPackHead = new Label();
            lblPackHead.AutoSize = true;
            lblPackHead.Text = "原71文件压缩包（从 Release / 镜像下载，校验 SHA256）";
            lblPackHead.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            lblPackHead.ForeColor = Ui.Sub;
            lblPackHead.Location = new Point(P(20), P(460));
            card.Controls.Add(lblPackHead);

        btnExport = UiKit.Ghost("下载原71文件压缩包", sc, 20, 480, 140, 28);
        btnExport.Click += (o, e) => ExportPack(CurrentPayload());
        card.Controls.Add(btnExport);

            btnCopyAt = UiKit.Ghost("复制 @路径", sc, 168, 480, 106, 28);
            btnCopyAt.Click += (o, e) => CopyAtPath();
            card.Controls.Add(btnCopyAt);

            btnOpenFolder = UiKit.Ghost("打开所在目录", sc, 282, 480, 118, 28);
            btnOpenFolder.Click += (o, e) => OpenFolder();
            card.Controls.Add(btnOpenFolder);

            // 底部状态条
            lblStatus = new Label();
            lblStatus.AutoSize = false;
            lblStatus.Location = new Point(P(22), P(742));
            lblStatus.Size = new Size(P(760), P(24));
            lblStatus.ForeColor = Ui.Sub;
            lblStatus.Font = new Font("Microsoft YaHei UI", 9f);
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblStatus);

            Button btnClose = UiKit.Ghost("关闭", sc, 812, 740, 88, 28);
            btnClose.Click += (o, e) => Close();
            Controls.Add(btnClose);
        }

        readonly List<Label> navTitleLabels = new List<Label>();

        // 三版教程选择条：横向三张卡片，默认全部展开显示在窗体最上方。
        void BuildEditionTabs()
        {
            int x0 = P(20), y0 = P(80), w = P(286), h = P(54), gap = P(11);
            for (int i = 0; i < TutorialData.Editions.Length; i++)
            {
                int idx = i;
                TutorialEditionInfo info = TutorialData.Editions[i];

                FramePanel box = new FramePanel();
                box.Location = new Point(x0 + i * (w + gap), y0);
                box.Size = new Size(w, h);
                box.Cursor = Cursors.Hand;

                Label kernel = new Label();
                kernel.AutoSize = false;
                kernel.BackColor = Color.Transparent;
                kernel.Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
                kernel.ForeColor = Ui.Ink;
                kernel.TextAlign = ContentAlignment.MiddleLeft;
                kernel.Location = new Point(P(14), P(5));
                kernel.Size = new Size(w - P(28), P(24));
                kernel.Text = "DSH 内核 " + info.Kernel;
                kernel.Cursor = Cursors.Hand;

                Label sub = new Label();
                sub.AutoSize = false;
                sub.BackColor = Color.Transparent;
                sub.Font = new Font("Microsoft YaHei UI", 8.5f);
                sub.ForeColor = Ui.Sub;
                sub.TextAlign = ContentAlignment.MiddleLeft;
                sub.Location = new Point(P(14), P(27));
                sub.Size = new Size(w - P(28), P(20));
                sub.Text = info.Name + " · 教程 v" + editionData[i].Pack.TutorialVersion;
                sub.Cursor = Cursors.Hand;

                EventHandler click = (o, e) => SelectEdition(idx);
                box.Click += click;
                kernel.Click += click;
                sub.Click += click;

                box.Controls.Add(kernel);
                box.Controls.Add(sub);
                Controls.Add(box);
                editionBoxes.Add(box);
                editionKernels.Add(kernel);
                editionSubs.Add(sub);
            }
            RefreshEditionTabs();
        }

        void RefreshEditionTabs()
        {
            for (int i = 0; i < editionBoxes.Count; i++)
            {
                bool on = i == editionIndex;
                string tv = editionData[i] == null ? "" : editionData[i].Pack.TutorialVersion;
                editionSubs[i].Text = TutorialData.Editions[i].Name +
                    (string.IsNullOrEmpty(tv) ? " · 解锁后加载" : " · 教程 v" + tv);
                editionBoxes[i].BackColor = on ? Ui.BlueSoft : Ui.Page;
                editionBoxes[i].BorderColor = on ? Ui.Blue : Ui.Hair;
                editionBoxes[i].Invalidate();
                editionKernels[i].ForeColor = on ? Ui.Blue : Ui.Ink;
                editionSubs[i].ForeColor = on ? Ui.Blue : Ui.Sub;
            }
        }

        void RefreshHeader()
        {
            lblHead.Text = data.Pack.Title;
            if (string.IsNullOrEmpty(data.Pack.TutorialVersion))
                lblSub.Text = "教程内容需要 GitHub Star 解锁，绑定本机后由服务器下发   ·   DSH 内核 " + data.Kernel;
            else
                lblSub.Text = data.Pack.Subtitle + "   ·   教程 v" + data.Pack.TutorialVersion +
                              "   ·   DSH 内核 " + data.Kernel + "   ·   GitHub Star 解锁教程";
            if (lblBanner != null)
                lblBanner.Text = string.IsNullOrWhiteSpace(data.Banner) ? "插件作者不是我，我只是免费给小白提供教程" : data.Banner;
            Text = "修电脑教程 · " + data.Pack.Title + " · DSH 内核 " + data.Kernel;
        }

        // 按当前 data 重建左侧步骤目录（切换教程版本时调用）。
        void BuildNav()
        {
            foreach (Panel p in navItems) { Controls.Remove(p); p.Dispose(); }
            foreach (Button b in navButtons) { Controls.Remove(b); b.Dispose(); }
            navItems.Clear();
            navBadges.Clear();
            navMarks.Clear();
            navButtons.Clear();
            navTitleLabels.Clear();

            int navX = P(20), navY = P(190), navW = P(208), navItemH = P(42), navGap = P(6);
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
                // 左侧目录只显示短标题（去掉括号说明）；完整标题在右侧正文里显示。
                txt.Text = NavTitle(st.Title);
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
                navItems.Add(item);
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
        }

        void SelectEdition(int idx)
        {
            if (idx < 0 || idx >= TutorialData.Editions.Length || idx == editionIndex) return;
            if (exporting)
            {
                MessageBox.Show(this, "正在下载附件，请等待下载完成后再切换教程版本。", "修电脑教程",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            editionIndex = idx;
            data = editionData[editionIndex];
            RefreshEditionTabs();
            RefreshHeader();
            BuildNav();
            SelectStep(0);
            ApplyLockVisual();
        }

        void ApplyLockVisual()
        {
            gate.Visible = !unlocked;
            card.Visible = unlocked;
            foreach (Panel p in navItems) p.Visible = unlocked;
            if (!unlocked && gate != null) gate.BringToFront();
        }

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
            // 有警告框的步骤标题列收窄到 300，其余步骤 600（完整标题一行放得下）。
            lblStepTitle.Size = new Size(P(string.IsNullOrWhiteSpace(st.Warning) ? 600 : 300), P(36));
            lblMode.Text = TargetDisplay(st);
            lblWarning.Text = st.Warning ?? "";
            warningBox.Visible = !string.IsNullOrWhiteSpace(st.Warning);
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

            // 下载区只在 download-then-prompt 步骤显示，按钮与状态取自本步 payloadId 对应的附件。
            bool isDownload = st.ActionType == "download-then-prompt";
            TutorialPack pay = PayloadFor(st);
            btnExport.Visible = isDownload;
            btnCopyAt.Visible = isDownload;
            btnOpenFolder.Visible = isDownload;
            lblPackHead.Visible = isDownload;
            lblStatus.Visible = isDownload;
            btnCopyPrompt.Visible = !string.IsNullOrEmpty(st.PromptRaw);
            if (isDownload && pay != null)
            {
                string dn = string.IsNullOrEmpty(pay.DisplayName) ? pay.PackFileName : pay.DisplayName;
                btnExport.Text = "下载" + dn;
                lblPackHead.Text = dn + "（从 Release / 镜像下载，校验 SHA256）";
                btnExport.Enabled = !exporting;
                btnCopyAt.Enabled = !exporting;
                btnOpenFolder.Enabled = !exporting;
            }
            else if (isDownload)
            {
                btnExport.Text = "下载附件";
                lblPackHead.Text = "附件未配置（steps.json 缺少对应 payloadId）";
                btnExport.Enabled = false;
                btnCopyAt.Enabled = false;
                btnOpenFolder.Enabled = false;
            }

            RefreshStatus();
        }

        // 左侧目录用的短标题：只取括号前的部分，例如「卸载原有插件（第一次使用教程的请跳过本步）」→「卸载原有插件」。
        static string NavTitle(string t)
        {
            if (string.IsNullOrEmpty(t)) return "";
            int i = t.IndexOf('（');
            int j = t.IndexOf('(');
            int cut = -1;
            if (i > 0) cut = i;
            if (j > 0 && (cut < 0 || j < cut)) cut = j;
            return cut > 0 ? t.Substring(0, cut).Trim() : t;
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

        TutorialPack PayloadFor(TutorialStep st)
        {
            if (data == null || st == null || data.Payloads.Count == 0) return null;
            string id = (st.PayloadId ?? "").Trim();
            if (id.Length > 0)
            {
                foreach (TutorialPack p in data.Payloads)
                    if (string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) return p;
                return null;
            }
            // 旧教程的 download-then-prompt 步骤没写 payloadId，继续落到第一个附件（原 71 包）。
            if (st.ActionType == "download-then-prompt") return data.Payloads[0];
            return null;
        }

        TutorialPack CurrentPayload()
        {
            if (data == null || selected < 0 || selected >= data.Steps.Count) return null;
            return PayloadFor(data.Steps[selected]);
        }

        string SavedPathOf(TutorialPack p)
        {
            if (p == null) return "";
            string v;
            return savedPaths.TryGetValue(p.Id ?? "", out v) ? v : "";
        }

        string ResolvePrompt()
        {
            TutorialStep st = data.Steps[selected];
            string s = st.PromptRaw ?? "";
            if (s.Contains("{{SAVED_PATH}}"))
            {
                TutorialPack p = PayloadFor(st);
                string sp = SavedPathOf(p);
                if (p == null || string.IsNullOrEmpty(sp)) return "";
                s = s.Replace("{{SAVED_PATH}}", sp);
            }
            return s;
        }

        void CopyPrompt()
        {
            string s = ResolvePrompt();
            if (string.IsNullOrEmpty(s))
            {
                TutorialStep st = data.Steps[selected];
                TutorialPack p = PayloadFor(st);
                string label = p != null ? p.DownloadLabel : "下载附件";
                MessageBox.Show(this, "请先在第 " + st.Order + " 步点击「" + label + "」，生成真实磁盘路径后再复制。", "修电脑教程",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SetClipboardSafe(s);
            lblStatus.ForeColor = Ui.Green;
            lblStatus.Text = "已复制指令：" + s;
        }

        void CopyAtPath()
        {
            TutorialPack pay = CurrentPayload();
            string sp = SavedPathOf(pay);
            if (pay == null || string.IsNullOrEmpty(sp) || !File.Exists(sp))
            {
                string dn = pay != null ? (string.IsNullOrEmpty(pay.DisplayName) ? pay.PackFileName : pay.DisplayName) : "附件";
                MessageBox.Show(this, "还没有下载「" + dn + "」，请先点击「下载" + dn + "」。", "修电脑教程",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SetClipboardSafe("@" + sp);
            lblStatus.ForeColor = Ui.Green;
            lblStatus.Text = "已复制：@" + sp;
        }

        void OpenFolder()
        {
            TutorialPack pay = CurrentPayload();
            string sp = SavedPathOf(pay);
            if (pay == null || string.IsNullOrEmpty(sp) || !File.Exists(sp))
            {
                string dn = pay != null ? (string.IsNullOrEmpty(pay.DisplayName) ? pay.PackFileName : pay.DisplayName) : "附件";
                MessageBox.Show(this, "还没有下载「" + dn + "」，请先点击「下载" + dn + "」。", "修电脑教程",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + sp + "\""); }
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

        // 安装包不再内嵌：点击后从 payload.downloadUrls（镜像/Release）下载，边下边算 SHA256，
        // 全部校验通过才落到用户选择的位置。下载在后台线程做，界面不卡。
        // 每个附件按自己的 payload.downloadUrls 下载：边下边算 SHA256，校验通过才落到用户选择的位置。
        // 后台线程下载；成功路径按 payload.Id 记入 savedPaths，供本步提示词自动替换。
        void ExportPack(TutorialPack pay)
        {
            if (exporting) return;
            if (pay == null)
            {
                MessageBox.Show(this, "当前步骤没有配置附件（steps.json 的 payloadId 未匹配到 payloads）。", "修电脑教程",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            string dn = string.IsNullOrEmpty(pay.DisplayName) ? pay.PackFileName : pay.DisplayName;
            string want = (pay.PackSha256 ?? "").ToUpperInvariant();
            if (pay.DownloadUrls.Count == 0)
            {
                MessageBox.Show(this, "教程数据里没有配置「" + dn + "」的下载地址（downloadUrls 为空）。", "修电脑教程",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            string dir = Environment.ExpandEnvironmentVariables(pay.DefaultSaveDir ?? "");
            if (string.IsNullOrEmpty(dir)) dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string name = string.IsNullOrEmpty(pay.DefaultSaveName) ? pay.PackFileName : pay.DefaultSaveName;

            string target;
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = "保存" + dn;
                dlg.FileName = name;
                string ext = (Path.GetExtension(name) ?? "").ToLowerInvariant();
                if (ext == ".zip") dlg.Filter = "Zip 安装包 (*.zip)|*.zip|所有文件 (*.*)|*.*";
                else if (ext == ".md") dlg.Filter = "Markdown 文档 (*.md)|*.md|所有文件 (*.*)|*.*";
                else if (ext == ".txt") dlg.Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*";
                else dlg.Filter = "所有文件 (*.*)|*.*";
                dlg.InitialDirectory = dir;
                dlg.OverwritePrompt = true;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                target = dlg.FileName;
            }

            // 已存在且哈希一致：直接复用，不重复下载
            try
            {
                if (File.Exists(target) && want.Length > 0 &&
                    string.Equals(Sha256File(target), want, StringComparison.OrdinalIgnoreCase))
                {
                    savedPaths[pay.Id ?? ""] = target;
                    RefreshPromptText();
                    RefreshStatus();
                    lblStatus.ForeColor = Ui.Green;
                    lblStatus.Text = "已存在相同文件的副本，直接复用：" + target;
                    return;
                }
            }
            catch { }

            exporting = true;
            btnExport.Enabled = false;
            btnCopyAt.Enabled = false;
            btnOpenFolder.Enabled = false;
            lblStatus.ForeColor = Ui.Sub;
            lblStatus.Text = "正在下载" + dn + "…";
            List<string> urls = new List<string>(pay.DownloadUrls);
            string dirTmp = Path.GetDirectoryName(target);
            string tmp = Path.Combine(dirTmp, name + ".part-" + Environment.TickCount);

            System.Threading.Thread t = new System.Threading.Thread(() =>
            {
                string err = "";
                bool ok = false;
                try
                {
                    foreach (string raw in urls)
                    {
                        string url = (raw ?? "").Trim();
                        if (url.Length == 0) continue;
                        try
                        {
                            DownloadToFile(url, tmp, want, delegate(long done, long total)
                            {
                                try
                                {
                                    BeginInvoke(new Action(() =>
                                    {
                                        if (lblStatus.IsDisposed) return;
                                        lblStatus.Text = total > 0
                                            ? ("正在下载" + dn + "… " + (done / 1024) + " / " + (total / 1024) + " KB")
                                            : ("正在下载" + dn + "… " + (done / 1024) + " KB");
                                    }));
                                }
                                catch { }
                            });
                            ok = true;
                            break;
                        }
                        catch (Exception ex1) { err = ex1.Message; }
                    }
                    if (ok)
                    {
                        if (File.Exists(target)) File.Delete(target);
                        File.Move(tmp, target);
                    }
                }
                catch (Exception ex) { err = ex.Message; }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        exporting = false;
                        if (!btnExport.IsDisposed) { btnExport.Enabled = true; btnCopyAt.Enabled = true; btnOpenFolder.Enabled = true; }
                        if (ok)
                        {
                            savedPaths[pay.Id ?? ""] = target;
                            RefreshPromptText();
                            RefreshStatus();
                            lblStatus.ForeColor = Ui.Green;
                            lblStatus.Text = "已下载并校验一致：" + target;
                        }
                        else
                        {
                            lblStatus.ForeColor = Ui.Red;
                            lblStatus.Text = "下载失败：" + (string.IsNullOrEmpty(err) ? "所有地址都不可达" : err);
                        }
                    }));
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        // 流式下载到临时文件：同时算 SHA256，按当前附件的 payload.sha256 校验，空内容也拒绝。
        void DownloadToFile(string url, string tmpPath, string wantSha256, Action<long, long> progress)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = "dshlauncher/" + Cfg.Ver;
            req.Timeout = 30000;
            req.ReadWriteTimeout = 30000;
            req.AllowAutoRedirect = true;
            req.AutomaticDecompression = DecompressionMethods.None;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream st = resp.GetResponseStream())
            using (FileStream fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (SHA256 sha = SHA256.Create())
            {
                long total = resp.ContentLength;
                long done = 0;
                byte[] buf = new byte[65536];
                int n;
                while ((n = st.Read(buf, 0, buf.Length)) > 0)
                {
                    fs.Write(buf, 0, n);
                    sha.TransformBlock(buf, 0, n, buf, 0);
                    done += n;
                    if (progress != null) progress(done, total);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                fs.Flush();
                string got = "";
                foreach (byte b in sha.Hash) got += b.ToString("X2");
                if (!string.IsNullOrEmpty(wantSha256) && !string.Equals(got, wantSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA256 校验失败（期望 " + wantSha256 + "，实际 " + got + "）");
                if (done <= 0) throw new InvalidDataException("下载内容为空");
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
                TutorialPack pay = PayloadFor(st);
                string sp = SavedPathOf(pay);
                string hint = "<先点「" + (pay != null ? pay.DownloadLabel : "下载附件") + "」，路径会自动填入>";
                shown = shown.Replace("{{SAVED_PATH}}", string.IsNullOrEmpty(sp) ? hint : sp);
            }
            if (hasPrompt) { txtPrompt.Text = shown; txtPrompt.ForeColor = Ui.Ink; }
            else { txtPrompt.Text = string.IsNullOrEmpty(st.Instruction) ? "（本步无需发送消息）" : st.Instruction; txtPrompt.ForeColor = Ui.Grey; }
            try { txtPrompt.SelectionStart = 0; txtPrompt.SelectionLength = 0; } catch { }
        }

        void RefreshStatus()
        {
            if (data == null || selected < 0 || selected >= data.Steps.Count) return;
            TutorialStep st = data.Steps[selected];
            TutorialPack pay = PayloadFor(st);
            if (pay == null) { lblStatus.Text = ""; return; }
            string dn = string.IsNullOrEmpty(pay.DisplayName) ? pay.PackFileName : pay.DisplayName;
            string sp = SavedPathOf(pay);
            if (string.IsNullOrEmpty(sp))
            {
                lblStatus.ForeColor = Ui.Sub;
                lblStatus.Text = dn + "：未下载（第 " + st.Order + " 步点击「" + pay.DownloadLabel + "」可下载到本地并校验）。";
            }
            else
            {
                lblStatus.ForeColor = Ui.Green;
                lblStatus.Text = dn + "：" + sp;
            }
        }

        // ── Star 解锁门 ────────────────────────────────────────────────
        // 教程内容（7 步文本 + 安装包导出）需 GitHub 登录并给仓库点 Star 后解锁，
        // 每次打开窗口实时向 GitHub 校验（不读本地缓存标记）。

        void BuildGate()
        {
            gate = UiKit.Frame(this, sc, 20, 190, 880, 540, Ui.Page);
            gate.BorderColor = Ui.BlueSoft;

            Label t = new Label();
            t.AutoSize = false;
            t.Text = "教程内容需要 GitHub Star 解锁";
            t.Font = new Font("Microsoft YaHei UI", 17f, FontStyle.Bold);
            t.ForeColor = Ui.Ink;
            t.Location = new Point(P(32), P(44));
            t.Size = new Size(P(816), P(40));
            gate.Controls.Add(t);

            Label s = new Label();
            s.AutoSize = false;
            s.Text = "在浏览器里登录 GitHub，给项目仓库点 Star，然后填上你的 GitHub 用户名，点「我点过 Star 了，检查」。\r\n教程内容在通过校验后由服务器下发；本机不需要安装 git，也不需要在本机登录 GitHub。";
            s.Font = new Font("Microsoft YaHei UI", 10.5f);
            s.ForeColor = Ui.Grey;
            s.Location = new Point(P(32), P(92));
            s.Size = new Size(P(816), P(56));
            gate.Controls.Add(s);

            Button btnOpen = UiKit.Primary("打开 GitHub 点 Star", sc, 32, 160, 220, 40);
            btnOpen.Click += (o, e) => OpenRepoAndWatch();
            gate.Controls.Add(btnOpen);

            Label up = new Label();
            up.AutoSize = false;
            up.Text = "填你的 GitHub 用户名（浏览器里点了 Star 的账号），由服务端校验公开 Star 列表：";
            up.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            up.ForeColor = Ui.Ink;
            up.Location = new Point(P(32), P(216));
            up.Size = new Size(P(816), P(24));
            gate.Controls.Add(up);

            txtGhUser = UiKit.LineInput(gate, sc, 32, 244, 260, 34);
            txtGhUser.Text = Ini.Get("github_user", GitHub.Login);
            txtGhUser.MaxLength = 39;

            btnCheck = UiKit.Ghost("我点过 Star 了，检查", sc, 304, 244, 190, 34);
            btnCheck.Click += (o, e) => CheckNow();
            gate.Controls.Add(btnCheck);

            lblGateStatus = new Label();
            lblGateStatus.AutoSize = false;
            lblGateStatus.Text = "点「打开 GitHub 点 Star」后，填上用户名再点「检查」。";
            lblGateStatus.Font = new Font("Microsoft YaHei UI", 9.5f);
            lblGateStatus.ForeColor = Ui.Sub;
            lblGateStatus.Location = new Point(P(32), P(290));
            lblGateStatus.Size = new Size(P(816), P(44));
            gate.Controls.Add(lblGateStatus);

            Panel rule = new Panel();
            rule.Location = new Point(P(32), P(344));
            rule.Size = new Size(P(816), 1);
            rule.BackColor = Ui.Hair;
            gate.Controls.Add(rule);

            Label tip = new Label();
            tip.AutoSize = false;
            tip.Text = "说明：一个 GitHub 用户名只绑定一台电脑（首次通过校验后自动绑定本机，换电脑或重装系统需联系管理员解绑）；请填写本人点了 Star 的账号。\r\n首次通过后会记住用户名，之后同一台电脑自动放行并重新下发教程。";
            tip.Font = new Font("Microsoft YaHei UI", 9f);
            tip.ForeColor = Ui.Sub;
            tip.Location = new Point(P(32), P(360));
            tip.Size = new Size(P(816), P(44));
            gate.Controls.Add(tip);
        }

        string GateUser()
        {
            if (txtGhUser != null && !string.IsNullOrEmpty(txtGhUser.Text.Trim())) return txtGhUser.Text.Trim().TrimStart('@');
            return Ini.Get("github_user", "");
        }

        void RefreshLock()
        {
            string login;
            string detail;
            bool ok = StarUnlocked(GateUser(), out login, out detail);
            unlocked = ok;
            if (!ok && lblGateStatus != null)
            {
                lblGateStatus.ForeColor = Ui.Sub;
                lblGateStatus.Text = "尚未解锁：" + detail + "。";
            }
            if (ok)
            {
                if (starTimer != null) starTimer.Stop();
                SyncCloudData();
                ApplyLockVisual();
                if (!string.IsNullOrEmpty(login)) { try { Ini.Set(GitHub.KeyLogin, login); Ini.Set("github_user", login); } catch { } }
                lblStatus.ForeColor = Ui.Green;
                lblStatus.Text = "已确认 Star，教程已解锁！" + (string.IsNullOrEmpty(login) ? "" : "（账号：" + login + "）");
            }
            else
            {
                ApplyLockVisual();
            }
        }

        // 三版教程由服务器下发后，把界面从占位内容替换成真实教程。
        void SyncCloudData()
        {
            bool changed = false;
            for (int i = 0; i < TutorialData.Editions.Length; i++)
            {
                TutorialData d = TutorialData.Load(i);
                if (!object.ReferenceEquals(d, editionData[i])) { editionData[i] = d; changed = true; }
            }
            if (!changed) return;
            data = editionData[editionIndex];
            RefreshEditionTabs();
            RefreshHeader();
            BuildNav();
            SelectStep(0);
        }

        void OpenRepoAndWatch()
        {
            string url = GitHub.RepoUrl(GitHub.Repo);
            try { System.Diagnostics.Process.Start(url); }
            catch { }
            try { Clipboard.SetText(url); } catch { }
            lblGateStatus.ForeColor = Ui.Sub;
            lblGateStatus.Text = "已打开 GitHub 仓库页（若没自动跳转，链接已复制：「" + url + "」粘到浏览器打开）。登录你的 GitHub 账号并点 Star，然后填上用户名点「我点过 Star 了，检查」。";
        }

        void StartStarWatch()
        {
            // 服务端代查（带缓存），无需客户端轮询；保留计时器字段供关窗时统一释放。
            if (starTimer != null) starTimer.Stop();
        }

        void CheckNow()
        {
            string uname = GateUser();
            if (uname.Length == 0)
            {
                lblGateStatus.ForeColor = Ui.Red;
                lblGateStatus.Text = "请先填写你的 GitHub 用户名（浏览器里点 Star 的账号）。";
                try { txtGhUser.Focus(); } catch { }
                return;
            }
            try { Ini.Set("github_user", uname); } catch { }
            if (btnCheck != null && btnCheck.Enabled)
            {
                btnCheck.Enabled = false;
                lblGateStatus.ForeColor = Ui.Sub;
                lblGateStatus.Text = "正在校验 GitHub 用户名「" + uname + "」的 Star 状态…";
                string captured = uname;
                System.Threading.Thread t = new System.Threading.Thread(() =>
                {
                    string login, detail;
                    bool ok = StarUnlocked(captured, out login, out detail);
                    try
                    {
                        BeginInvoke(new Action(() =>
                        {
                            if (btnCheck != null) btnCheck.Enabled = true;
                            if (!ok && lblGateStatus != null)
                            {
                                lblGateStatus.ForeColor = Ui.Red;
                                lblGateStatus.Text = "尚未解锁：" + detail + "。";
                                return;
                            }
                            lblGateStatus.ForeColor = Ui.Green;
                            lblGateStatus.Text = "已确认 Star，正在解锁教程…";
                            RefreshLock();
                            MaybeThank(login);
                        }));
                    }
                    catch { }
                });
                t.IsBackground = true;
                t.Start();
                return;
            }
            CheckStarTick();
        }

        void CheckStarTick()
        {
            string login;
            string detail;
            if (!StarUnlocked(GateUser(), out login, out detail))
            {
                if (lblGateStatus != null)
                {
                    lblGateStatus.ForeColor = Ui.Red;
                    lblGateStatus.Text = "尚未解锁：" + detail + "。";
                }
                return;
            }
            lblGateStatus.ForeColor = Ui.Green;
            lblGateStatus.Text = "已确认 Star，正在解锁教程…";
            RefreshLock();
            MaybeThank(login);
        }

        // 首次确认 Star 后弹一次感谢框（按登录名记一次，不重复打扰）。非模态单例，不挡教程窗。
        void MaybeThank(string login)
        {
            try
            {
                string key = string.IsNullOrEmpty(login) ? "?" : login.Trim().ToLowerInvariant();
                if (string.Equals(Ini.Get("star_thanked", ""), key, StringComparison.OrdinalIgnoreCase)) return;
                Ini.Set("star_thanked", key);
                StarThanksForm.ShowOnce(this, login);
            }
            catch { }
        }
    }

    // Star 解锁后的感谢弹窗：明确提示「觉得不好用可以取消 Star」，只弹一次
    internal sealed class StarThanksForm : Form
    {
        static StarThanksForm instance;
        static readonly object Gate = new object();

        // 非模态、单例、平级独立窗口（v5.9.37 起不挂在任何窗口上）。
        public static void ShowOnce(IWin32Window owner, string login)
        {
            lock (Gate)
            {
                if (instance != null && !instance.IsDisposed)
                {
                    instance.Close();
                }
                instance = new StarThanksForm(login);
            }
            PeerWindows.ShowPeer(instance, true);
        }

        public StarThanksForm(string login)
        {
            float sc = Dpi.Scale();
            if (sc <= 0f) sc = 1f;
            Func<double, int> P = v => { int r = (int)Math.Round(v * sc); return r < 1 && v > 0 ? 1 : r; };

            Text = "谢谢你的 Star";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = Ui.Page;
            Font = new Font("Microsoft YaHei UI", 10f);
            DoubleBuffered = true;
            ClientSize = new Size(P(560), P(240));
            UiKit.ApplyIcon(this, UiKit.Skin());

            Label title = new Label();
            title.Text = "★ Star 已确认，教程已解锁";
            title.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            title.ForeColor = Ui.Ink;
            title.Location = new Point(P(28), P(24));
            title.Size = new Size(P(504), P(34));
            Controls.Add(title);

            Label sub = new Label();
            sub.Text = string.IsNullOrEmpty(login) ? "谢谢你的支持！" : "谢谢你的支持（" + login + "）！";
            sub.Font = new Font("Microsoft YaHei UI", 9.5f);
            sub.ForeColor = Ui.Sub;
            sub.Location = new Point(P(28), P(62));
            sub.Size = new Size(P(504), P(24));
            Controls.Add(sub);

            FramePanel box = UiKit.Frame(this, sc, 24, 96, 512, 78, Ui.BlueSoft);
            Label note = new Label();
            note.Text = "若感觉启动器没有很好用，可以在看完教程之后取消 Star。\r\n支持是自愿的，用完觉得不值，随时拿走这份 Star。";
            note.Font = new Font("Microsoft YaHei UI", 10f);
            note.ForeColor = Ui.Ink;
            note.Location = new Point(P(14), P(12));
            note.Size = new Size(P(484), P(54));
            box.Controls.Add(note);

            Button ok = UiKit.Primary("进入教程", sc, 388, 190, 148, 36);
            ok.Click += (o, e) => Close();
            Controls.Add(ok);

            FormClosed += (o, e) => { lock (Gate) { if (instance == this) instance = null; } };
        }
    }
}
