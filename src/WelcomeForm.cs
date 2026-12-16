using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace DshLauncher
{
    // v5.3：每个新版本首次启动弹一次 deepy 感谢页（版本号变化即重新触发）。
    // 非模态，不阻断核心流程；deepy 逐帧轮播动画；主窗体「感谢页」按钮可随时手动打开。
    internal sealed class WelcomeForm : Form
    {
        const string DefaultRepoUrl = "https://github.com/ycnaFancy/dshlauncher";
        const string KeyLastVersion = "welcome_lastver";
        const string KeyNoRemind = "welcome_noremind";
        const string KeyStarred = "welcome_starred";
        const string KeyRepo = "welcome_repo_url";

        float sc;
        int P(double v) { int r = (int)Math.Round(v * sc); return r < 1 && v > 0 ? 1 : r; }
        PictureBox box;
        PictureBox mascot;
        Label title;
        Label sub;
        Label secret;
        Label tip;
        Button btnRepo;
        Button btnStarred;
        Button btnNoRemind;
        Button btnClose;
        Timer anim;
        List<Bitmap> reel;
        int frameIdx;
        int taps;
        int tapAt;

        // 弹窗条件：上次弹过的版本与当前版本不同（首次安装 / 每次更新）
        public static bool ShouldShow()
        {
            try
            {
                string last = Ini.Get(KeyLastVersion, "");
                return !string.Equals(last, Cfg.Ver, StringComparison.OrdinalIgnoreCase);
            }
            catch { return true; }
        }

        // 自动触发（Shown 钩子）：按版本判断
        public static void TryShow(IWin32Window owner) { TryShow(owner, false); }

        // force=true 为主窗体「感谢页」按钮手动打开，跳过版本判断但同样记为已看
        public static void TryShow(IWin32Window owner, bool force)
        {
            try
            {
                if (!force && !ShouldShow()) return;
                Ini.Set(KeyLastVersion, Cfg.Ver);
                WelcomeForm f = new WelcomeForm();
                if (owner != null) f.Show(owner);
                else f.Show();
                f.BringToFront();
            }
            catch { }
        }

        WelcomeForm()
        {
            bool starred = string.Equals(Ini.Get(KeyStarred, ""), "1", StringComparison.Ordinal);
            sc = Dpi.Scale();
            if (sc <= 0f) sc = 1f;

            Text = "感谢使用 DSH 启动器";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Ui.Page;
            ClientSize = new Size(P(680), P(612));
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
            head.Text = "感谢使用 DSH 启动器";
            head.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            head.ForeColor = Ui.Ink;
            head.Location = new Point(P(54), P(10));
            Controls.Add(head);

            Label headSub = new Label();
            headSub.AutoSize = true;
            headSub.Text = "deepy 一直在旁边陪着你 · 每个新版本首次启动会再出现一次";
            headSub.Font = new Font("Microsoft YaHei UI", 9f);
            headSub.ForeColor = Ui.Sub;
            headSub.Location = new Point(P(54), P(38));
            Controls.Add(headSub);

            Panel rule = new Panel();
            rule.Location = new Point(P(20), P(70));
            rule.Size = new Size(P(640), 1);
            rule.BackColor = Ui.Hair;
            Controls.Add(rule);

            FramePanel boxFrame = UiKit.Frame(this, sc, 24, 96, 212, 212, Ui.BlueSoft);
            box = new PictureBox();
            box.Location = new Point(1, 1);
            box.Size = new Size(P(210), P(210));
            box.BackColor = Ui.BlueSoft;
            box.SizeMode = PictureBoxSizeMode.Zoom;
            box.Cursor = Cursors.Hand;
            mascot = new PictureBox();
            mascot.Location = new Point(P(10), P(10));
            mascot.Size = new Size(P(190), P(190));
            mascot.BackColor = Color.Transparent;
            mascot.SizeMode = PictureBoxSizeMode.Zoom;
            mascot.Click += Mascot_Click;
            box.Controls.Add(mascot);
            boxFrame.Controls.Add(box);

            title = new Label();
            title.Location = new Point(P(264), P(104));
            title.Size = new Size(P(392), P(40));
            title.Font = new Font("Microsoft YaHei UI", 18f, FontStyle.Bold);
            title.ForeColor = Ui.Ink;
            title.Text = "很高兴见到你";
            Controls.Add(title);

            sub = new Label();
            sub.Location = new Point(P(264), P(150));
            sub.Size = new Size(P(392), P(88));
            sub.Font = new Font("Microsoft YaHei UI", 10.5f);
            sub.ForeColor = Ui.Grey;
            sub.Text = "deepy 一直在旁边陪着你。\r\n\r\n如果这个启动器帮到了你，去仓库点个 Star 就好。";
            Controls.Add(sub);

            secret = new Label();
            secret.Location = new Point(P(264), P(240));
            secret.Size = new Size(P(392), P(28));
            secret.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Italic);
            secret.ForeColor = Color.FromArgb(214, 132, 74);
            secret.Visible = false;
            secret.Text = "ps：你戳到 deepy 的痒痒肉了";
            Controls.Add(secret);

            tip = new Label();
            tip.Location = new Point(P(264), P(274));
            tip.Size = new Size(P(392), P(24));
            tip.Font = new Font("Microsoft YaHei UI", 9f);
            tip.ForeColor = Ui.Sub;
            tip.Text = "随时可以关闭；每个新版本会再出现一次";
            if (starred) tip.Text = "谢谢你的 Star";
            Controls.Add(tip);

            btnRepo = UiKit.Primary("打开仓库 · 点个 Star", sc, 264, 306, 220, 36);
            btnStarred = UiKit.Ghost("我已经 Star", sc, 494, 306, 132, 36);
            btnNoRemind = UiKit.Ghost("不再提示", sc, 264, 350, 160, 34);
            btnClose = UiKit.Ghost("继续", sc, 434, 350, 192, 34);
            Controls.Add(btnRepo);
            Controls.Add(btnStarred);
            Controls.Add(btnNoRemind);
            Controls.Add(btnClose);
            btnRepo.Click += BtnRepo_Click;
            btnStarred.Click += BtnStarred_Click;
            btnNoRemind.Click += BtnNoRemind_Click;
            btnClose.Click += BtnClose_Click;

            // v5.9.8：被 Windows 安全中心隔离后的恢复指引（欢迎页只负责提示，不自动改系统设置）
            // 启动器重要性：为什么值得用启动器启动（v5.9.11）
            FramePanel whyFrame = UiKit.Frame(this, sc, 20, 396, 640, 124, Color.FromArgb(0xEE, 0xF4, 0xFF));
            whyFrame.BorderColor = Color.FromArgb(0xC7, 0xD8, 0xF2);
            Label whyTitle = new Label();
            whyTitle.Location = new Point(P(12), P(8));
            whyTitle.Size = new Size(P(616), P(22));
            whyTitle.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            whyTitle.ForeColor = Ui.Ink;
            whyTitle.Text = "为什么值得用启动器启动";
            whyFrame.Controls.Add(whyTitle);
            Label whyText = new Label();
            whyText.Location = new Point(P(12), P(32));
            whyText.Size = new Size(P(616), P(84));
            whyText.Font = new Font("Microsoft YaHei UI", 9f);
            whyText.ForeColor = Color.FromArgb(0x2B, 0x3A, 0x55);
            whyText.Text = "DSH 变慢不是因为它变重了：explorer 派生的进程启动三四秒后，会被 Windows 挪到能效核，速度掉到原来的 1/8.9。\r\n直接双击 DSH 要等 60–80 秒，走启动器只要 15–20 秒。\r\n插件装得越多，这段差距越明显——启动器就是用来抹平它的。";
            whyFrame.Controls.Add(whyText);

            Panel rule2 = new Panel();
            rule2.Location = new Point(P(20), P(528));
            rule2.Size = new Size(P(640), 1);
            rule2.BackColor = Ui.Hair;
            Controls.Add(rule2);

            FramePanel warnFrame = UiKit.Frame(this, sc, 20, 538, 640, 62, Color.FromArgb(0xFF, 0xF7, 0xE6));
            warnFrame.BorderColor = Color.FromArgb(0xE8, 0xD9, 0xB7);
            Label warnText = new Label();
            warnText.Location = new Point(P(12), P(8));
            warnText.Size = new Size(P(616), P(46));
            warnText.Font = new Font("Microsoft YaHei UI", 9f);
            warnText.ForeColor = Color.FromArgb(0x8A, 0x5A, 0x00);
            warnText.Text = "若被 Windows 安全中心隔离：先在「病毒和威胁防护 > 管理设置 > 排除项」把本程序所在文件夹加入排除，再到「保护历史记录」里还原 dshlauncher.exe。直接还原会被再次隔离。";
            warnFrame.Controls.Add(warnText);

            BuildReel();
        }

        // v5.3：只播放 deepy 的 happy 帧序列，Timer 逐帧循环
        void BuildReel()
        {
            try
            {
                reel = new List<Bitmap>();
                Bitmap[] arr = Mascot.Frames("deepy", "happy");
                if (arr != null)
                    for (int i = 0; i < arr.Length; i++) reel.Add(Scale(arr[i], 192));
                if (reel.Count == 0) return;
                frameIdx = 0;
                mascot.Image = reel[0];
                anim = new Timer();
                anim.Interval = 45;
                anim.Tick += Anim_Tick;
                anim.Start();
            }
            catch { }
        }

        void Anim_Tick(object sender, EventArgs e)
        {
            try
            {
                if (reel == null || reel.Count == 0) return;
                frameIdx = (frameIdx + 1) % reel.Count;
                mascot.Image = reel[frameIdx];
            }
            catch { }
        }

        static Bitmap Scale(Bitmap src, int size)
        {
            try
            {
                Bitmap dst = new Bitmap(size, size);
                using (Graphics g = Graphics.FromImage(dst))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.Clear(Color.Transparent);
                    g.DrawImage(src, new Rectangle(0, 0, size, size));
                }
                return dst;
            }
            catch { return src; }
        }

        void Mascot_Click(object sender, EventArgs e)
        {
            int now = Environment.TickCount;
            if (now - tapAt > 1200) taps = 0;
            tapAt = now;
            taps++;
            if (taps < 3) return;
            taps = 0;
            secret.Visible = true;
        }

        void BtnRepo_Click(object sender, EventArgs e)
        {
            try
            {
                string url = Ini.Get(KeyRepo, DefaultRepoUrl);
                if (string.IsNullOrEmpty(url)) url = DefaultRepoUrl;
                System.Diagnostics.Process.Start(url);
            }
            catch { }
        }

        void BtnStarred_Click(object sender, EventArgs e)
        {
            try { Ini.Set(KeyStarred, "1"); } catch { }
            Close();
        }

        void BtnNoRemind_Click(object sender, EventArgs e)
        {
            try { Ini.Set(KeyNoRemind, "1"); } catch { }
            Close();
        }

        void BtnClose_Click(object sender, EventArgs e) { Close(); }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try { if (anim != null) anim.Stop(); } catch { }
            base.OnFormClosed(e);
        }
    }
}
