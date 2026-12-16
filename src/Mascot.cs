using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DshLauncher
{
    internal static class Mascot
    {
        public const int Cell = 112;
        public static readonly string[] ClawdIdle = new string[] { "idle", "idle-wave", "idle-look" };
        public static readonly string[] DeepyIdle = new string[] { "idle" };

        static readonly Dictionary<string, Bitmap[]> cache = new Dictionary<string, Bitmap[]>(StringComparer.Ordinal);
        static readonly Dictionary<string, string[]> stateCache = new Dictionary<string, string[]>(StringComparer.Ordinal);

        public static string[] IdleOf(string skin)
        {
            return skin == "clawd" ? ClawdIdle : DeepyIdle;
        }

        static Assembly Asm { get { return typeof(Mascot).Assembly; } }

        static Stream LoadRes(string name)
        {
            try { return Asm.GetManifestResourceStream(name); }
            catch { return null; }
        }

        // 嵌入的位图资源（按资源名取，如 qq-group）；不存在返回 null。
        public static Bitmap ResourceBitmap(string name)
        {
            try
            {
                using (Stream s = LoadRes(name))
                {
                    if (s == null) return null;
                    using (Image img = Image.FromStream(s)) return new Bitmap(img);
                }
            }
            catch { return null; }
        }

        public static Bitmap[] Frames(string skin, string state)
        {
            string key = skin + "." + state;
            Bitmap[] got;
            if (cache.TryGetValue(key, out got)) return got;
            Bitmap[] arr = Split(LoadRes("m." + skin + "." + state));
            if (arr == null || arr.Length == 0)
            {
                if (state != "idle") return Frames(skin, "idle");
                return null;
            }
            cache[key] = arr;
            return arr;
        }

        static Bitmap[] Split(Stream st)
        {
            if (st == null) return null;
            Image img = null;
            try
            {
                img = Image.FromStream(st);
                int n = img.Width / Cell;
                if (n < 1) return null;
                Bitmap[] arr = new Bitmap[n];
                for (int i = 0; i < n; i++)
                {
                    Bitmap bmp = new Bitmap(Cell, Cell, PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.SmoothingMode = SmoothingMode.None;
                        g.DrawImage(img, new Rectangle(0, 0, Cell, Cell), i * Cell, 0, Cell, Cell, GraphicsUnit.Pixel);
                    }
                    arr[i] = bmp;
                }
                return arr;
            }
            catch { return null; }
            finally
            {
                if (img != null) img.Dispose();
                try { st.Dispose(); } catch { }
            }
        }

        public static string[] States(string skin)
        {
            string[] got;
            if (stateCache.TryGetValue(skin, out got)) return got;
            List<string> list = new List<string>();
            string pre = "m." + skin + ".";
            try
            {
                string[] names = Asm.GetManifestResourceNames();
                for (int i = 0; i < names.Length; i++)
                {
                    string n = names[i];
                    if (!n.StartsWith(pre, StringComparison.Ordinal)) continue;
                    string s = n.Substring(pre.Length);
                    if (s.Length == 0) continue;
                    if (s.EndsWith(".ico", StringComparison.Ordinal)) continue;
                    list.Add(s);
                }
            }
            catch { }
            list.Sort(StringComparer.Ordinal);
            got = list.ToArray();
            stateCache[skin] = got;
            return got;
        }

        // 素材按 112 栅格右下角锚点作画，每个状态的内容只占其中一块，位置各不相同（底边一律 y=110）。
        // 逐状态记录实测包围盒（对每个状态的全部帧求并集）：按它裁剪再放大，鲸鱼/小狼才占得满卡片。
        // 用并集会让 48 像素高的 idle 被 108 像素高的 thinking 拖小到只剩六成，所以必须逐个状态来。
        static readonly Dictionary<string, Rectangle> Boxes = new Dictionary<string, Rectangle>(StringComparer.Ordinal)
        {
            { "clawd.compacting", new Rectangle(11, 62, 90, 48) },
            { "clawd.conducting", new Rectangle(12, 38, 87, 72) },
            { "clawd.error", new Rectangle(20, 35, 72, 75) },
            { "clawd.happy", new Rectangle(5, 29, 102, 81) },
            { "clawd.idle-laptop", new Rectangle(5, 41, 102, 69) },
            { "clawd.idle-look", new Rectangle(20, 62, 72, 48) },
            { "clawd.idle-wave", new Rectangle(20, 47, 72, 63) },
            { "clawd.idle", new Rectangle(20, 62, 72, 48) },
            { "clawd.music", new Rectangle(12, 29, 87, 81) },
            { "clawd.notification", new Rectangle(20, 26, 72, 84) },
            { "clawd.sleeping", new Rectangle(9, 5, 93, 105) },
            { "clawd.thinking", new Rectangle(12, 2, 87, 108) },
            { "clawd.tickle", new Rectangle(20, 56, 72, 54) },
            { "clawd.waking", new Rectangle(20, 29, 72, 81) },
            { "deepy.building", new Rectangle(7, 10, 98, 100) },
            { "deepy.compacting", new Rectangle(14, 39, 84, 71) },
            { "deepy.conducting", new Rectangle(5, 10, 102, 100) },
            { "deepy.error", new Rectangle(13, 45, 86, 65) },
            { "deepy.happy", new Rectangle(4, 20, 103, 90) },
            { "deepy.idle-look", new Rectangle(19, 33, 73, 77) },
            { "deepy.idle-spout", new Rectangle(19, 46, 73, 64) },
            { "deepy.idle", new Rectangle(21, 62, 70, 48) },
            { "deepy.music", new Rectangle(8, 30, 95, 80) },
            { "deepy.notification", new Rectangle(11, 25, 90, 85) },
            { "deepy.poke-left", new Rectangle(10, 43, 91, 67) },
            { "deepy.poke-right", new Rectangle(15, 43, 82, 67) },
            { "deepy.sleeping", new Rectangle(13, 16, 86, 94) },
            { "deepy.thinking", new Rectangle(11, 24, 90, 86) },
            { "deepy.tickle", new Rectangle(15, 45, 81, 65) },
            { "deepy.waking", new Rectangle(14, 18, 84, 92) },
        };

        // 统一缩放用：同一套皮肤里所有状态的最大边长（宽/高取大再跨状态取大）。
        // 按它统一求一个倍数，各状态就都按同一比例画，待机不会比 thinking 大一倍半。
        static readonly Dictionary<string, int> maxDim = new Dictionary<string, int>(StringComparer.Ordinal);

        public static int MaxDim(string skin)
        {
            int v;
            if (maxDim.TryGetValue(skin, out v)) return v;
            string prefix = skin + ".";
            foreach (KeyValuePair<string, Rectangle> kv in Boxes)
            {
                if (!kv.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                int m = Math.Max(kv.Value.Width, kv.Value.Height);
                if (m > v) v = m;
            }
            if (v < 1) v = Cell;
            maxDim[skin] = v;
            return v;
        }

        public static Rectangle BoxOf(string skin, string state)
        {
            Rectangle r;
            if (Boxes.TryGetValue(skin + "." + state, out r)) return r;
            if (Boxes.TryGetValue(skin + ".idle", out r)) return r;
            return new Rectangle(0, 0, Cell, Cell);
        }

        static readonly Dictionary<string, Icon> iconCache = new Dictionary<string, Icon>(StringComparer.Ordinal);

        static byte[] ReadAll(Stream st)
        {
            if (st == null) return null;
            try
            {
                MemoryStream ms = new MemoryStream();
                byte[] buf = new byte[16384];
                int n;
                while ((n = st.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                return ms.ToArray();
            }
            catch { return null; }
            finally { try { st.Dispose(); } catch { } }
        }

        // dusk 的 ico 全部是 PNG 压缩帧，.NET 的 Icon.ToBitmap()/new Icon(st,size) 遇到 PNG 帧会抛
        // ArgumentOutOfRangeException（BmpFrame 越界）。所以自己解 ico 目录，取出 PNG 字节直接解码。
        public static Bitmap IcoBitmap(string skin, int want)
        {
            try
            {
                byte[] all = ReadAll(LoadRes("m." + skin + ".ico"));
                if (all == null || all.Length < 22) return null;
                int count = BitConverter.ToUInt16(all, 4);
                int bestOfs = -1, bestSize = 0, bestScore = int.MaxValue;
                for (int i = 0; i < count; i++)
                {
                    int e = 6 + i * 16;
                    if (e + 16 > all.Length) break;
                    int w = all[e] == 0 ? 256 : all[e];
                    int size = (int)BitConverter.ToUInt32(all, e + 8);
                    int ofs = (int)BitConverter.ToUInt32(all, e + 12);
                    if (size <= 0 || ofs <= 0 || ofs + size > all.Length) continue;
                    if (all[ofs] != 0x89 || all[ofs + 1] != 0x50) continue;   // 只认 PNG 帧
                    int score = w >= want ? w - want : (want - w) * 6;        // 宁可选大一点再缩
                    if (score < bestScore) { bestScore = score; bestOfs = ofs; bestSize = size; }
                }
                if (bestOfs < 0) return null;
                using (MemoryStream ms = new MemoryStream(all, bestOfs, bestSize))
                using (Image img = Image.FromStream(ms))
                    return new Bitmap(img);
            }
            catch { return null; }
        }

        public static Icon IconOf(string skin, Size want)
        {
            int w = want.Width > 0 ? want.Width : 32;
            string key = skin + "." + w;
            Icon got;
            if (iconCache.TryGetValue(key, out got)) return got;
            try
            {
                Bitmap bmp = IcoBitmap(skin, w);
                if (bmp == null) return null;
                // 不释放 bmp：HICON 由它派生，释放后 ToBitmap()/任务栏绘制会拿到空图。
                // 每个 skin+尺寸只做一次，泄漏量可以忽略。
                Icon ic = Icon.FromHandle(bmp.GetHicon());
                iconCache[key] = ic;
                return ic;
            }
            catch { return null; }
        }
    }

    // 窗口内浮动的吉祥物：不画卡片底（画了就成一块白方块，压在日志面板上很违和），
    // 控件形状由 Region 贴着当前帧的剪影走 —— Transparent 只透父级底色、看不见兄弟控件，
    // 所以方框里没画东西的地方本来会实心挡住下面的日志正文，靠剪影形状才真正透出来。
    // 左键在精灵上按住可以整个窗口内拖动，位置由窗体存进 launcher.ini。
    internal sealed class MascotBox : Control
    {
        const int RotateGap = 2200;
        const int VariantGap = 3200;
        const int ClockGuard = 8800;
        const int BoxSize = 148;
        const int DragSlack = 4;

        readonly float dpi;
        readonly Timer anim;
        readonly Random rnd = new Random();
        string skin = "deepy";
        string state = "idle";
        Bitmap[] frames;
        string[] rotate = new string[0];
        int idx;
        bool oneShot;
        int lastVariant;
        int lastRotate;
        int rotIdx;
        int frameMs = 50;

        Region shaped;
        string shapedKey;
        bool dragging;
        bool moved;
        bool suppressClick;
        Point grabAt;
        Point grabFrom;

        public event Action<string> SkinChanged;
        public event Action Moved;

        public MascotBox(float dpiScale, string startSkin)
        {
            dpi = dpiScale <= 0f ? 1f : dpiScale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            int s = Px(BoxSize);
            Size = new Size(s, s);
            anim = new Timer();
            anim.Tick += OnTick;
            Apply(startSkin, false);
        }

        public string Skin { get { return skin; } }

        int Px(double v)
        {
            int r = (int)Math.Round(v * dpi);
            return r < 1 ? 1 : r;
        }

        Rectangle ContentRect() { return Mascot.BoxOf(skin, state); }

        Rectangle SpriteRect()
        {
            Rectangle src = ContentRect();
            int pad = Px(4);
            int availW = Math.Max(1, Width - pad * 2);
            int availH = Math.Max(1, Height - pad * 2);
            // 统一倍数：所有状态共用，按该皮肤最大的那个边长算，谁也不会被单独放大
            float k = (float)Math.Min(availW, availH) / Mascot.MaxDim(skin);
            int w = Math.Max(1, (int)Math.Round(src.Width * k));
            int h = Math.Max(1, (int)Math.Round(src.Height * k));
            int x = (Width - w) / 2;
            int y = Height - pad - h;
            return new Rectangle(x, y, w, h);
        }

        // 关键：WinForms 的 Color.Transparent 只把「父容器的底色」刷进自己的矩形，它看不见兄弟控件，
        // 所以 148×148 的方框会实心挡住下面的日志正文。真正的透明只能靠窗口形状（Region）：
        // 逐帧按放大后的 alpha 扫描，把每一行连续的不透明像素拼成矩形段，交给 SetWindowRgn。
        // 这样控件在系统层面就不是方的了，方框外的点击与绘制都落到下面的控件上。
        void RebuildRegion()
        {
            Bitmap[] fr = frames;
            if (fr == null || fr.Length == 0) return;
            int i = idx % fr.Length;
            string key = skin + "|" + state + "|" + i + "|" + Width + "x" + Height;
            if (key == shapedKey) return;
            shapedKey = key;
            Bitmap bmp = fr[i];
            if (bmp == null) return;

            Rectangle dst = SpriteRect();
            Rectangle src = ContentRect();
            // 阈值比命中判定（24）更低：让轮廓略大于可见像素，否则 Region 边界正好卡在像素边上，
            // 半透明的边缘像素被切掉，边缘会露出一圈父级底色，比原来的方框更难看。
            const int AlphaCut = 8;
            GraphicsPath path = new GraphicsPath();
            BitmapData bd = null;
            try
            {
                bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                int stride = bd.Stride;
                byte[] buf = new byte[stride * bmp.Height];
                Marshal.Copy(bd.Scan0, buf, 0, buf.Length);
                for (int y = 0; y < dst.Height; y++)
                {
                    int sy = src.Y + (int)((long)y * src.Height / dst.Height);
                    if (sy < 0 || sy >= bmp.Height) continue;
                    int row = sy * stride;
                    int run = -1;
                    for (int x = 0; x < dst.Width; x++)
                    {
                        int sx = src.X + (int)((long)x * src.Width / dst.Width);
                        bool on = sx >= 0 && sx < bmp.Width && buf[row + sx * 4 + 3] >= AlphaCut;
                        if (on) { if (run < 0) run = x; }
                        else if (run >= 0)
                        {
                            path.AddRectangle(new Rectangle(dst.X + run, dst.Y + y, x - run, 1));
                            run = -1;
                        }
                    }
                    if (run >= 0) path.AddRectangle(new Rectangle(dst.X + run, dst.Y + y, dst.Width - run, 1));
                }
            }
            catch { }
            finally { if (bd != null) { try { bmp.UnlockBits(bd); } catch { } } }

            Region old = shaped;
            try { shaped = new Region(path); Region = shaped; }
            catch { shaped = old; }
            finally { path.Dispose(); }
            if (old != null && !ReferenceEquals(old, shaped)) { try { old.Dispose(); } catch { } }
        }

        public void Apply(string s, bool notify)
        {
            skin = s == "clawd" ? "clawd" : "deepy";
            frameMs = skin == "clawd" ? 80 : 50;
            BuildRotate();
            oneShot = false;
            idx = 0;
            state = "idle";
            frames = Mascot.Frames(skin, "idle");
            lastVariant = Environment.TickCount;
            lastRotate = Environment.TickCount;
            anim.Interval = frameMs;
            shapedKey = null;
            if (!anim.Enabled) anim.Start();
            Invalidate();
            if (notify && SkinChanged != null) SkinChanged(skin);
        }

        void BuildRotate()
        {
            string[] all = Mascot.States(skin);
            string[] ids = Mascot.IdleOf(skin);
            List<string> list = new List<string>();
            for (int i = 0; i < all.Length; i++)
            {
                string st = all[i];
                if (Array.IndexOf(ids, st) >= 0) continue;
                if (st == "happy") continue;
                list.Add(st);
            }
            rotate = list.ToArray();
            rotIdx = 0;
        }

        string[] ClickPool()
        {
            string[] all = Mascot.States(skin);
            string[] ids = Mascot.IdleOf(skin);
            List<string> list = new List<string>();
            for (int i = 0; i < all.Length; i++)
            {
                if (Array.IndexOf(ids, all[i]) >= 0) continue;
                list.Add(all[i]);
            }
            return list.ToArray();
        }

        void SetState(string st, bool one)
        {
            Bitmap[] fr = Mascot.Frames(skin, st);
            if (fr == null || fr.Length == 0) return;
            state = st;
            frames = fr;
            idx = 0;
            oneShot = one;
            shapedKey = null;
            Invalidate();
        }

        bool IsIdle(string st)
        {
            return Array.IndexOf(Mascot.IdleOf(skin), st) >= 0;
        }

        void PickIdle()
        {
            string[] ids = Mascot.IdleOf(skin);
            if (ids.Length == 0) return;
            string st = ids[rnd.Next(ids.Length)];
            if (ids.Length > 1 && st == state)
                st = ids[(Array.IndexOf(ids, st) + 1) % ids.Length];
            SetState(st, false);
            lastVariant = Environment.TickCount;
        }

        void ToIdle()
        {
            SetState(Mascot.IdleOf(skin)[0], false);
            lastRotate = Environment.TickCount;
            PickIdle();
        }

        void PlayRotate()
        {
            if (rotate.Length == 0) return;
            string st = rotate[rotIdx % rotate.Length];
            rotIdx = (rotIdx + 1) % rotate.Length;
            SetState(st, false);
            lastRotate = Environment.TickCount;
        }

        void OnTick(object sender, EventArgs e)
        {
            Bitmap[] fr = frames;
            if (fr == null || fr.Length == 0) return;
            idx++;
            bool done = idx >= fr.Length;
            if (done) idx = 0;
            Invalidate();
            if (!done) return;
            int now = Environment.TickCount;
            if (oneShot) { oneShot = false; ToIdle(); return; }
            if (!IsIdle(state)) { ToIdle(); return; }
            if (now - lastVariant > ClockGuard) lastVariant = now;
            if (now - lastRotate > ClockGuard) lastRotate = now;
            if (now - lastVariant > VariantGap) { PickIdle(); return; }
            if (rotate.Length > 0 && now - lastRotate > RotateGap) PlayRotate();
        }

        // 没有卡片底，所以不需要 OnPaintBackground；父窗体底色由 Transparent 背景撑出来
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Bitmap[] fr = frames;
            if (fr == null || fr.Length == 0) return;
            Bitmap bmp = fr[idx % fr.Length];
            if (bmp == null) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.None;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            Rectangle dst = SpriteRect();
            Rectangle src = ContentRect();
            g.DrawImage(bmp, dst, src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel);
            RebuildRegion();
        }

        bool HitSprite(Point p)
        {
            Rectangle r = SpriteRect();
            if (!r.Contains(p)) return false;
            Bitmap[] fr = frames;
            if (fr == null || fr.Length == 0) return false;
            Bitmap bmp = fr[idx % fr.Length];
            if (bmp == null) return false;
            Rectangle src = ContentRect();
            int sx = src.X + (p.X - r.X) * src.Width / Math.Max(1, r.Width);
            int sy = src.Y + (p.Y - r.Y) * src.Height / Math.Max(1, r.Height);
            if (sx < 0 || sy < 0 || sx >= bmp.Width || sy >= bmp.Height) return false;
            try { return bmp.GetPixel(sx, sy).A >= 8; }
            catch { return false; }
        }

        // 只有精灵实体像素接受鼠标，空白处放行给下面的控件（日志区照常滚动选中）
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084)
            {
                long lp = m.LParam.ToInt64();
                int px = (short)(lp & 0xFFFF);
                int py = (short)((lp >> 16) & 0xFFFF);
                if (!HitSprite(PointToClient(new Point(px, py))))
                {
                    m.Result = (IntPtr)(-1);
                    return;
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (!HitSprite(e.Location)) return;
            dragging = true;
            moved = false;
            grabAt = Cursor.Position;
            grabFrom = Location;
            Cursor = Cursors.Hand;
            Capture = true;   // 捕获鼠标：不捕获的话拖动中鼠标滑出控件，会把日志区文字一路选中
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging)
            {
                Cursor = HitSprite(e.Location) ? Cursors.Hand : Cursors.Default;
                return;
            }
            Cursor = Cursors.SizeAll;
            Point now = Cursor.Position;
            int dx = now.X - grabAt.X;
            int dy = now.Y - grabAt.Y;
            if (!moved && Math.Abs(dx) < DragSlack && Math.Abs(dy) < DragSlack) return;
            moved = true;
            Point want = new Point(grabFrom.X + dx, grabFrom.Y + dy);
            Control host = Parent;
            if (host != null)
            {
                // 只在窗口客户区内移动：贴边留 2 像素，别让精灵被整块拖出去找不回来
                int maxX = Math.Max(0, host.ClientSize.Width - Width - Px(2));
                int maxY = Math.Max(0, host.ClientSize.Height - Height - Px(2));
                want.X = Math.Min(Math.Max(Px(2), want.X), maxX);
                want.Y = Math.Min(Math.Max(Px(2), want.Y), maxY);
            }
            if (want != Location) Location = want;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && dragging)
            {
                dragging = false;
                Capture = false;
                Cursor = Cursors.Hand;
                if (moved)
                {
                    suppressClick = true;   // 拖完这一下不算点击，点击事件紧跟其后会来
                    if (Moved != null) Moved();
                }
                return;
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            if (suppressClick) { suppressClick = false; return; }
            Poke();
        }

        void Poke()
        {
            string[] pool = ClickPool();
            if (pool.Length == 0) return;
            SetState(pool[rnd.Next(pool.Length)], true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && anim != null) anim.Stop();
            if (shaped != null) { try { shaped.Dispose(); } catch { } shaped = null; }
            base.Dispose(disposing);
        }
    }
}
