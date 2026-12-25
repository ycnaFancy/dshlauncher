using System;
using System.Drawing;
using System.Windows.Forms;

namespace DshLauncher
{
    // v5.9.12：关于页 —— 启动器重要性原文 + QQ 群二维码（正方形）。
    // 单例、非模态、不置顶；owner 为主窗。
    internal sealed class AboutForm : Form
    {
        static AboutForm instance;
        static readonly object Gate = new object();

        readonly float sc;
        int P(double v) { int r = (int)Math.Round(v * sc); return r < 1 && v > 0 ? 1 : r; }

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
                instance = new AboutForm();
            }
            if (owner != null) instance.Show(owner);
            else instance.Show();
        }

        AboutForm()
        {
            sc = Dpi.Scale();
            if (sc <= 0f) sc = 1f;

            Text = "关于 DSH 启动器";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            BackColor = Ui.Page;
            ClientSize = new Size(P(760), P(640));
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
            head.Text = "关于 DSH 启动器";
            head.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            head.ForeColor = Ui.Ink;
            head.Location = new Point(P(54), P(10));
            Controls.Add(head);

            Label headSub = new Label();
            headSub.AutoSize = true;
            headSub.Text = "为什么值得用启动器启动 · 作者 Fancy · " + Cfg.Ver;
            headSub.Font = new Font("Microsoft YaHei UI", 9f);
            headSub.ForeColor = Ui.Sub;
            headSub.Location = new Point(P(54), P(38));
            Controls.Add(headSub);

            Panel rule = new Panel();
            rule.Location = new Point(P(20), P(70));
            rule.Size = new Size(P(720), 1);
            rule.BackColor = Ui.Hair;
            Controls.Add(rule);

            FramePanel whyFrame = UiKit.Frame(this, sc, 20, 86, 720, 330, Color.FromArgb(0xEE, 0xF4, 0xFF));
            whyFrame.BorderColor = Color.FromArgb(0xC7, 0xD8, 0xF2);
            Label whyTitle = new Label();
            whyTitle.AutoSize = false;
            whyTitle.Location = new Point(P(18), P(12));
            whyTitle.Size = new Size(P(684), P(26));
            whyTitle.Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
            whyTitle.ForeColor = Ui.Ink;
            whyTitle.Text = "为什么值得用启动器启动";
            whyFrame.Controls.Add(whyTitle);

            Label whyText = new Label();
            whyText.AutoSize = false;
            whyText.Location = new Point(P(18), P(48));
            whyText.Size = new Size(P(684), P(266));
            whyText.Font = new Font("Microsoft YaHei UI", 10.5f);
            whyText.ForeColor = Color.FromArgb(0x2B, 0x3A, 0x55);
            whyText.Text = "你的 DSH 启动慢，很多时候不是它变重了，而是杀毒软件在逐文件扫描。补丁模式若让 DSH 读解包目录，2 万多个小文件会被逐个扫描，冷启动实测 50–90 秒。启动器会把补丁增量合并回单个 app.asar，让 Electron 只顺序读一个文件：实测在 Defender 实时防护开启、不加任何白名单时，冷启动只要约 10 秒。同时 Defender 开着会自动登记进程排除双保险；火绒、360 等第三方不改它的设置，合并归档后通常也不再需要手动加白名单。";
            whyFrame.Controls.Add(whyText);

            Panel rule2 = new Panel();
            rule2.Location = new Point(P(20), P(432));
            rule2.Size = new Size(P(720), 1);
            rule2.BackColor = Ui.Hair;
            Controls.Add(rule2);

            // QQ 群二维码（正方形）
            FramePanel qrFrame = UiKit.Frame(this, sc, 20, 448, 168, 168, Color.White);
            PictureBox qr = new PictureBox();
            qr.Location = new Point(P(6), P(6));
            qr.Size = new Size(P(156), P(156));
            qr.BackColor = Color.White;
            qr.SizeMode = PictureBoxSizeMode.Zoom;
            try { qr.Image = Mascot.ResourceBitmap("qq-group"); } catch { }
            qrFrame.Controls.Add(qr);
            if (qr.Image == null)
            {
                Label miss = new Label();
                miss.AutoSize = false;
                miss.Text = "二维码缺失";
                miss.TextAlign = ContentAlignment.MiddleCenter;
                miss.ForeColor = Ui.Sub;
                miss.Location = new Point(0, 0);
                miss.Size = new Size(P(168), P(168));
                qrFrame.Controls.Add(miss);
                miss.BringToFront();
            }

            Label qrHead = new Label();
            qrHead.AutoSize = false;
            qrHead.Text = "QQ 答疑群";
            qrHead.Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
            qrHead.ForeColor = Ui.Ink;
            qrHead.Location = new Point(P(208), P(456));
            qrHead.Size = new Size(P(520), P(30));
            Controls.Add(qrHead);

            Label qrText = new Label();
            qrText.AutoSize = false;
#if PURE_BUILD
            qrText.Text = "遇到安装、适配、启动加速的问题，扫码进群问。\r\n纯净版不包含教程、排队与远程服务模块。";
#else
            qrText.Text = "遇到安装、适配、排队的问题，扫码进群问。\r\n远程操作请走主界面「远程排队」，排队免费，无需登录。";
#endif
            qrText.Font = new Font("Microsoft YaHei UI", 10f);
            qrText.ForeColor = Ui.Grey;
            qrText.Location = new Point(P(208), P(494));
            qrText.Size = new Size(P(520), P(56));
            Controls.Add(qrText);

            Label qrTip = new Label();
            qrTip.AutoSize = false;
            qrTip.Text = "QQ 扫码加群（手机 QQ 扫一扫）";
            qrTip.Font = new Font("Microsoft YaHei UI", 9f);
            qrTip.ForeColor = Ui.Sub;
            qrTip.Location = new Point(P(208), P(566));
            qrTip.Size = new Size(P(520), P(24));
            Controls.Add(qrTip);

            Button close = UiKit.Ghost("关闭", sc, 630, 590, 100, 34);
            close.Click += (o, e) => Close();
            Controls.Add(close);

            FormClosed += (o, e) => { lock (Gate) { if (instance == this) instance = null; } };
        }
    }
}
