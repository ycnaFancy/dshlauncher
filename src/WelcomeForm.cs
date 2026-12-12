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
            Text = "感谢使用 DSH 启动器";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(250, 251, 253);
            ClientSize = new Size(660, 392);

            box = new PictureBox();
            box.Location = new Point(28, 28);
            box.Size = new Size(212, 212);
            box.BackColor = Color.FromArgb(238, 243, 250);
            box.SizeMode = PictureBoxSizeMode.Zoom;
            box.Cursor = Cursors.Hand;
            mascot = new PictureBox();
            mascot.Location = new Point(10, 10);
            mascot.Size = new Size(192, 192);
            mascot.BackColor = Color.Transparent;
            mascot.SizeMode = PictureBoxSizeMode.Zoom;
            mascot.Click += Mascot_Click;
            box.Controls.Add(mascot);
            Controls.Add(box);

            title = new Label();
            title.Location = new Point(268, 36);
            title.Size = new Size(364, 42);
            title.Font = new Font("Microsoft YaHei UI", 18f, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(32, 44, 68);
            title.Text = "很高兴见到你";
            Controls.Add(title);

            sub = new Label();
            sub.Location = new Point(268, 88);
            sub.Size = new Size(364, 92);
            sub.Font = new Font("Microsoft YaHei UI", 11f);
            sub.ForeColor = Color.FromArgb(96, 110, 136);
            sub.Text = "deepy 一直在旁边陪着你。\r\n\r\n如果这个启动器帮到了你，去仓库点个 Star 就好。";
            Controls.Add(sub);

            secret = new Label();
            secret.Location = new Point(268, 182);
            secret.Size = new Size(364, 30);
            secret.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Italic);
            secret.ForeColor = Color.FromArgb(214, 132, 74);
            secret.Visible = false;
            secret.Text = "ps：你戳到 deepy 的痒痒肉了";
            Controls.Add(secret);

            tip = new Label();
            tip.Location = new Point(268, 222);
            tip.Size = new Size(364, 24);
            tip.Font = new Font("Microsoft YaHei UI", 9f);
            tip.ForeColor = Color.FromArgb(150, 160, 180);
            tip.Text = "随时可以关闭；每个新版本会再出现一次";
            if (starred) tip.Text = "谢谢你的 Star";
            Controls.Add(tip);

            btnRepo = MakeButton("打开仓库 · 点个 Star", 268, 272, 220, 40);
            btnStarred = MakeButton("我已经 Star", 500, 272, 132, 40);
            btnNoRemind = MakeButton("不再提示", 268, 326, 160, 40);
            btnClose = MakeButton("继续", 440, 326, 192, 40);
            btnRepo.Click += BtnRepo_Click;
            btnStarred.Click += BtnStarred_Click;
            btnNoRemind.Click += BtnNoRemind_Click;
            btnClose.Click += BtnClose_Click;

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

        Button MakeButton(string text, int x, int y, int w, int h)
        {
            Button b = new Button();
            b.Location = new Point(x, y);
            b.Size = new Size(w, h);
            b.Text = text;
            b.Font = new Font("Microsoft YaHei UI", 10f);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(206, 216, 232);
            b.BackColor = Color.White;
            b.ForeColor = Color.FromArgb(48, 64, 92);
            b.UseVisualStyleBackColor = false;
            Controls.Add(b);
            return b;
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
