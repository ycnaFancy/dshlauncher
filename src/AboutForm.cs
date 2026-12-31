using System;
using System.Drawing;
using System.Windows.Forms;

namespace DshLauncher
{
    // 关于页：讲清楚「为什么值得用启动器启动」——褒义、有实测证据、透明可验证。
    // v5.9.37 起为平级独立窗口：不挂在主窗上，点谁置顶谁，支持 Alt+Tab 切换。
    internal sealed class AboutForm : Form
    {
        static AboutForm instance;
        static readonly object Gate = new object();

        readonly float sc;
        int P(double v) { int r = (int)Math.Round(v * sc); return r < 1 && v > 0 ? 1 : r; }

        public static void ShowSingleton(IWin32Window owner)
        {
            AboutForm inst;
            lock (Gate)
            {
                if (instance != null && !instance.IsDisposed)
                {
                    inst = instance;
                    PeerWindows.ActivatePeer(inst);
                    return;
                }
                instance = new AboutForm();
                inst = instance;
            }
            PeerWindows.ShowPeer(inst, true);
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
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = Ui.Page;
            ClientSize = new Size(P(960), P(768));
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
            head.Text = "为什么值得用 DSH 启动器？";
            head.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            head.ForeColor = Ui.Ink;
            head.Location = new Point(P(54), P(10));
            Controls.Add(head);

            Label headSub = new Label();
            headSub.AutoSize = true;
            headSub.Text = "快，只是第一眼的感觉；稳、省心和经得起验证，才是每天打开它的理由。  ·  作者 Fancy · " + Cfg.Ver;
            headSub.Font = new Font("Microsoft YaHei UI", 9f);
            headSub.ForeColor = Ui.Sub;
            headSub.Location = new Point(P(54), P(39));
            Controls.Add(headSub);

            Panel rule = new Panel();
            rule.Location = new Point(P(20), P(68));
            rule.Size = new Size(P(920), 1);
            rule.BackColor = Ui.Hair;
            Controls.Add(rule);

            // 一：大数字对比 + 文案
            FramePanel c1 = AddCard(20, 82, 920, 146, true);
            Label big = new Label();
            big.AutoSize = false;
            big.Text = "149 秒\r\n↓\r\n≈15 秒";
            big.Font = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
            big.ForeColor = Ui.Blue;
            big.TextAlign = ContentAlignment.MiddleCenter;
            big.Location = new Point(P(14), P(12));
            big.Size = new Size(P(170), P(92));
            c1.Controls.Add(big);
            Label bigCap = new Label();
            bigCap.AutoSize = false;
            bigCap.Text = "同沙箱零白名单出窗对比";
            bigCap.Font = new Font("Microsoft YaHei UI", 8.5f);
            bigCap.ForeColor = Ui.Sub;
            bigCap.TextAlign = ContentAlignment.MiddleCenter;
            bigCap.Location = new Point(P(8), P(108));
            bigCap.Size = new Size(P(182), P(24));
            c1.Controls.Add(bigCap);

            Label t1 = MakeTitle("一、把「一分钟的煎熬」变成「十秒的开场」");
            t1.Location = new Point(P(204), P(12));
            t1.Size = new Size(P(696), P(26));
            c1.Controls.Add(t1);
            Label b1 = MakeBody("v5.9.45 起启动器默认不再接管 app.asar：破甲这类插件只认官方原包 / 原生归档的指纹，启动器一合并归档，破甲的注入条目就对不上，功能失效。所以本版采用方案 A——破甲用官方原包照常生效，DSH 升级后不用重打包；启动器只在启动前做一次只读「原包判定」，并尝试向 Defender 写入 DSH 目录与进程排除。v5.9.46 起另有加速层 B（启动后把进程树抬到 AboveNormal、后台预读 app.asar 进文件缓存，开关 accel_layer / accel_prefetch），在不接管归档的前提下把启动时间压回来。详见 README「加载目录与杀软排除」一节。");
            b1.Location = new Point(P(204), P(42));
            b1.Size = new Size(P(696), P(96));
            c1.Controls.Add(b1);

            // 二：反电源节流
            FramePanel c2 = AddCard(20, 238, 920, 102, false);
            Label t2 = MakeTitle("二、非管理员时弹窗问一句是否提权：不查 WMI、失败不阻断启动");
            t2.Location = new Point(P(18), P(10));
            t2.Size = new Size(P(880), P(24));
            c2.Controls.Add(t2);
            Label b2 = MakeBody("杀软排除层只在启动前试一次：能写 Defender 排除（目录 + 进程 + 启动器自身）就写；当前不是管理员、写不进去时会弹窗问一句——点「是」以管理员身份重试（Windows 弹 UAC），点「否」或取消照常启动。第三方杀软（火绒 / 360 / 卡巴 / 迈克菲）没有公开自动化接口，请在杀软设置里手动把 DSH 目录与 DeepSeek Harness.exe 加进实时防护白名单。这里只改扫描对象，不改防护本身。");
            b2.Location = new Point(P(18), P(38));
            b2.Size = new Size(P(880), P(60));
            c2.Controls.Add(b2);

            // 三：真实就绪判据 + 自动最大化
            FramePanel c3 = AddCard(20, 350, 920, 102, false);
            Label t3 = MakeTitle("三、快之外，它不会把「假画面」当成「已就绪」");
            t3.Location = new Point(P(18), P(10));
            t3.Size = new Size(P(880), P(24));
            c3.Controls.Add(t3);
            Label b3 = MakeBody("看到窗口不等于能用，很多时候还在加载骨架屏。启动器不再死等固定秒数，而是每 100ms 盯着主窗口句柄，一出现就立即最大化；随后连上该实例的本机回环接口，核对 readyState 完成、输入框已挂载、DOM 节点达标、页面高度正常，每 400ms 复核一次、连续两轮节点数不再增长才判就绪（避开 2610→10094→12137 的加载停顿假象）。内存看门狗也等界面就绪后再挂，绝不在冷启动最忙的几秒来抢资源。");
            b3.Location = new Point(P(18), P(38));
            b3.Size = new Size(P(880), P(60));
            c3.Controls.Add(b3);

            // 四：透明克制可回滚（证据清单）
            FramePanel c4 = AddCard(20, 462, 920, 122, false);
            Label t4 = MakeTitle("四、透明、克制、随时回得去");
            t4.Location = new Point(P(18), P(10));
            t4.Size = new Size(P(880), P(24));
            c4.Controls.Add(t4);
            Label b4 = MakeBody("· 可验证：抽样 739 个归档内文件与磁盘补丁 SHA256 全部一致，62 个原生依赖文件（.node/.dll）全部就位。\r\n· 有兜底：合并后若 3 秒内秒退或窗口未出即退出，自动还原合并前归档并重试；底座固定保存为 app.asar.launcher-base，绝不拿合成产物当底座。\r\n· 很干净：不采集遥测，调试端口只绑 127.0.0.1，不扫网段；ini 设 asar_takeover=0 或拷回底座即可恢复官方归档。\r\n· 不越权：可选内存看门狗每 90 秒看一眼、每 3 分钟释放一次空闲内存，删掉它 DSH 照常启动，不动你的滚动和界面。");
            b4.Location = new Point(P(18), P(36));
            b4.Size = new Size(P(880), P(82));
            c4.Controls.Add(b4);

            // 底部：二维码 + 收尾金句 + 关闭
            FramePanel qrFrame = UiKit.Frame(this, sc, 20, 596, 140, 140, Color.White);
            PictureBox qr = new PictureBox();
            qr.Location = new Point(P(5), P(5));
            qr.Size = new Size(P(128), P(128));
            qr.BackColor = Color.White;
            qr.SizeMode = PictureBoxSizeMode.Zoom;
            try { qr.Image = Mascot.ResourceBitmap("qq-group"); } catch { }
            qrFrame.Controls.Add(qr);

            Label qrHead = new Label();
            qrHead.AutoSize = true;
            qrHead.Text = "QQ 答疑群（手机 QQ 扫一扫）";
            qrHead.Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
            qrHead.ForeColor = Ui.Ink;
            qrHead.Location = new Point(P(176), P(600));
            Controls.Add(qrHead);

            Label qrText = new Label();
            qrText.AutoSize = false;
#if PURE_BUILD
            qrText.Text = "遇到安装、适配、启动加速的问题，扫码进群问。";
#else
            qrText.Text = "教程版还内置了经一步步实测校准的 8 步安装适配教程、一键校验附件与免费远程排队服务——遇到问题不用自己硬扛，跟着流程走或进群问一声就好。";
#endif
            qrText.Font = new Font("Microsoft YaHei UI", 9.5f);
            qrText.ForeColor = Ui.Grey;
            qrText.Location = new Point(P(176), P(630));
            qrText.Size = new Size(P(600), P(50));
            Controls.Add(qrText);

            Label slogan = new Label();
            slogan.AutoSize = false;
            slogan.Text = "每一次「启动」，我们都在替你省掉几十秒的等待。\r\n把 DSH 交给启动器，把时间留给你自己。";
            slogan.Font = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold);
            slogan.ForeColor = Ui.Blue;
            slogan.Location = new Point(P(176), P(684));
            slogan.Size = new Size(P(660), P(54));
            Controls.Add(slogan);

            Button close = UiKit.Ghost("关闭", sc, 848, 694, 92, 34);
            close.Click += (o, e) => Close();
            Controls.Add(close);

            FormClosed += (o, e) => { lock (Gate) { if (instance == this) instance = null; } };
        }

        FramePanel AddCard(double x, double y, double w, double h, bool highlight)
        {
            FramePanel f = UiKit.Frame(this, sc, x, y, w, h,
                highlight ? Color.FromArgb(0xEE, 0xF4, 0xFF) : Color.White);
            f.BorderColor = highlight ? Color.FromArgb(0xC7, 0xD8, 0xF2) : Ui.Hair;
            return f;
        }

        Label MakeTitle(string text)
        {
            Label l = new Label();
            l.AutoSize = false;
            l.Text = text;
            l.Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
            l.ForeColor = Ui.Ink;
            return l;
        }

        Label MakeBody(string text)
        {
            Label l = new Label();
            l.AutoSize = false;
            l.Text = text;
            l.Font = new Font("Microsoft YaHei UI", 9.5f);
            l.ForeColor = Color.FromArgb(0x2B, 0x3A, 0x55);
            return l;
        }
    }
}
