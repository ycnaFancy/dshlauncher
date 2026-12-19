using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace DshLauncher
{
    // v5.3：每个新版本首次启动弹一次 deepy 感谢页（版本号变化即重新触发）。
    // 非模态、单例、不置顶；主窗体「感谢页」按钮可随时手动打开。
    // v5.9.12：deepy 缩成小点缀；底部加 QQ 群二维码（资源 qq-group）。
    internal sealed class WelcomeForm : Form
    {
        const string DefaultRepoUrl = "https://github.com/ycnaFancy/dshlauncher";
        const string KeyLastVersion = "welcome_lastver";
        const string KeyNoRemind = "welcome_noremind";
        const string KeyStarred = "welcome_starred";
        const string KeyRepo = "welcome_repo_url";

        static WelcomeForm instance;
        static readonly object Gate = new object();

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
                lock (Gate)
                {
                    if (instance != null && !instance.IsDisposed)
                    {
                        if (!force && !ShouldShow()) return;
                        if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
                        instance.Activate();
                        return;
                    }
                    if (!force && !ShouldShow()) return;
                    Ini.Set(KeyLastVersion, Cfg.Ver);
                    instance = new WelcomeForm();
                }
                if (owner != null) instance.Show(owner);
                else instance.Show();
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
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Ui.Page;
            ClientSize = new Size(P(680), P(636));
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

            // deepy 小点缀（只占 96 像素，不再是视觉重心）
            FramePanel boxFrame = UiKit.Frame(this, sc, 24, 96, 112, 112, Ui.BlueSoft);
            box = new PictureBox();
            box.Location = new Point(1, 1);
            box.Size = new Size(P(110), P(110));
            box.BackColor = Ui.BlueSoft;
            box.SizeMode = PictureBoxSizeMode.Zoom;
            box.Cursor = Cursors.Hand;
            mascot = new PictureBox();
            mascot.Location = new Point(P(8), P(8));
            mascot.Size = new Size(P(96), P(96));
            mascot.BackColor = Color.Transparent;
            mascot.SizeMode = PictureBoxSizeMode.Zoom;
            mascot.Click += Mascot_Click;
            box.Controls.Add(mascot);
            boxFrame.Controls.Add(box);

            title = new Label();
            title.Location = new Point(P(152), P(100));
            title.Size = new Size(P(504), P(40));
            title.Font = new Font("Microsoft YaHei UI", 18f, FontStyle.Bold);
            title.ForeColor = Ui.Ink;
            title.Text = "很高兴见到你";
            Controls.Add(title);

            sub = new Label();
            sub.Location = new Point(P(152), P(146));
            sub.Size = new Size(P(504), P(56));
            sub.Font = new Font("Microsoft YaHei UI", 10.5f);
            sub.ForeColor = Ui.Grey;
            sub.Text = "deepy 一直在旁边陪着你。\r\n如果这个启动器帮到了你，去仓库点个 Star 就好。";
            Controls.Add(sub);

            secret = new Label();
            secret.Location = new Point(P(152), P(208));
            secret.Size = new Size(P(504), P(24));
            secret.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Italic);
            secret.ForeColor = Color.FromArgb(214, 132, 74);
            secret.Visible = false;
            secret.Text = "ps：你戳到 deepy 的痒痒肉了";
            Controls.Add(secret);

            tip = new Label();
            tip.Location = new Point(P(152), P(234));
            tip.Size = new Size(P(504), P(24));
            tip.Font = new Font("Microsoft YaHei UI", 9f);
            tip.ForeColor = Ui.Sub;
            tip.Text = "随时可以关闭；每个新版本会再出现一次";
            if (starred) tip.Text = "谢谢你的 Star";
            Controls.Add(tip);

            btnRepo = UiKit.Primary("打开仓库 · 点个 Star", sc, 152, 276, 220, 36);
            btnStarred = UiKit.Ghost("我已经 Star", sc, 382, 276, 132, 36);
            btnNoRemind = UiKit.Ghost("不再提示", sc, 152, 320, 160, 34);
            btnClose = UiKit.Ghost("继续", sc, 322, 320, 192, 34);
            Controls.Add(btnRepo);
            Controls.Add(btnStarred);
            Controls.Add(btnNoRemind);
            Controls.Add(btnClose);
            btnRepo.Click += BtnRepo_Click;
            btnStarred.Click += BtnStarred_Click;
            btnNoRemind.Click += BtnNoRemind_Click;
            btnClose.Click += BtnClose_Click;

            // 底部：QQ 群二维码（正方形）+ 说明
            Panel rule2 = new Panel();
            rule2.Location = new Point(P(20), P(368));
            rule2.Size = new Size(P(640), 1);
            rule2.BackColor = Ui.Hair;
            Controls.Add(rule2);

            FramePanel qrFrame = UiKit.Frame(this, sc, 20, 384, 148, 148, Color.White);
            PictureBox qr = new PictureBox();
            qr.Location = new Point(P(6), P(6));
            qr.Size = new Size(P(136), P(136));
            qr.BackColor = Color.White;
            qr.SizeMode = PictureBoxSizeMode.Zoom;
            try { qr.Image = Mascot.ResourceBitmap("qq-welcome"); } catch { }
            qrFrame.Controls.Add(qr);
            if (qr.Image == null)
            {
                Label miss = new Label();
                miss.AutoSize = false;
                miss.Text = "二维码缺失";
                miss.TextAlign = ContentAlignment.MiddleCenter;
                miss.ForeColor = Ui.Sub;
                miss.Location = new Point(0, 0);
                miss.Size = new Size(P(148), P(148));
                qrFrame.Controls.Add(miss);
                miss.BringToFront();
            }

            Label qrHead = new Label();
            qrHead.AutoSize = false;
            qrHead.Text = "QQ 答疑群";
            qrHead.Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
            qrHead.ForeColor = Ui.Ink;
            qrHead.Location = new Point(P(188), P(390));
            qrHead.Size = new Size(P(472), P(30));
            Controls.Add(qrHead);

            Label qrText = new Label();
            qrText.AutoSize = false;
            qrText.Text = "遇到安装、适配、排队的问题，扫码进群问。\r\n启动器为什么快、怎么用，见主界面「关于」。";
            qrText.Font = new Font("Microsoft YaHei UI", 10f);
            qrText.ForeColor = Ui.Grey;
            qrText.Location = new Point(P(188), P(426));
            qrText.Size = new Size(P(472), P(52));
            Controls.Add(qrText);

            Label qrTip = new Label();
            qrTip.AutoSize = false;
            qrTip.Text = "QQ 扫码加群（手机 QQ 扫一扫）";
            qrTip.Font = new Font("Microsoft YaHei UI", 9f);
            qrTip.ForeColor = Ui.Sub;
            qrTip.Location = new Point(P(188), P(492));
            qrTip.Size = new Size(P(472), P(24));
            Controls.Add(qrTip);

            // 被 Windows 安全中心隔离后的恢复指引（只提示，不自动改系统设置）
            Panel rule3 = new Panel();
            rule3.Location = new Point(P(20), P(548));
            rule3.Size = new Size(P(640), 1);
            rule3.BackColor = Ui.Hair;
            Controls.Add(rule3);

            FramePanel warnFrame = UiKit.Frame(this, sc, 20, 558, 640, 62, Color.FromArgb(0xFF, 0xF7, 0xE6));
            warnFrame.BorderColor = Color.FromArgb(0xE8, 0xD9, 0xB7);
            Label warnText = new Label();
            warnText.Location = new Point(P(12), P(8));
            warnText.Size = new Size(P(616), P(46));
            warnText.Font = new Font("Microsoft YaHei UI", 9f);
            warnText.ForeColor = Color.FromArgb(0x8A, 0x5A, 0x00);
            warnText.Text = "若被 Windows 安全中心隔离：先在「病毒和威胁防护 > 管理设置 > 排除项」把本程序所在文件夹加入排除，再到「保护历史记录」里还原 dshlauncher.exe。直接还原会被再次隔离。";
            warnFrame.Controls.Add(warnText);

            BuildReel();
            FormClosed += (o, e) =>
            {
                try { if (anim != null) { anim.Stop(); anim.Dispose(); } } catch { }
                lock (Gate) { if (instance == this) instance = null; }
            };
        }

        // v5.3：只播放 deepy 的 happy 帧序列，Timer 逐帧循环
        void BuildReel()
        {
            try
            {
                reel = new List<Bitmap>();
                Bitmap[] arr = Mascot.Frames("deepy", "happy");
                if (arr != null)
                    for (int i = 0; i < arr.Length; i++) reel.Add(Scale(arr[i], 96));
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
    }
}
