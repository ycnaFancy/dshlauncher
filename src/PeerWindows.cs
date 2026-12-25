using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DshLauncher
{
    // v5.9.37：所有功能窗口平级管理。
    // - 互不挂主窗为 Owner（点击谁，谁就在最上面，主窗绝不被教程压住点不了）
    // - 共用一个不可见的后台锚点窗口承载 Alt+Tab 可见性，不占任务栏按钮
    // - 主窗最小化时顺带收起已打开的功能窗；主窗恢复时只弹回被联动收起的窗口
    // - 主窗关闭退出时统一关闭所有功能窗
    internal static class PeerWindows
    {
        [DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")]
        static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        const int GWL_EXSTYLE = -20;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const uint SWP_NOMOVE = 0x0002;
        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOZORDER = 0x0004;
        const uint SWP_NOACTIVATE = 0x0010;
        const uint SWP_FRAMECHANGED = 0x0020;

        static readonly object Gate = new object();
        static Form anchor;
        static readonly List<Form> peers = new List<Form>();
        static readonly HashSet<Form> autoMinimized = new HashSet<Form>();
        static bool shuttingDown;

        static Form Anchor
        {
            get
            {
                if (anchor == null || anchor.IsDisposed)
                {
                    anchor = new Form();
                    anchor.Text = "DSHLauncherPeerAnchor";
                    anchor.ShowInTaskbar = false;
                    anchor.FormBorderStyle = FormBorderStyle.None;
                    anchor.StartPosition = FormStartPosition.Manual;
                    anchor.Location = new Point(-32000, -32000);
                    anchor.Size = new Size(1, 1);
                    anchor.Opacity = 0;
                    // 只创建句柄、从不 Show，因此永远不可见，也不会挡住任何窗口。
                    IntPtr h = anchor.Handle;
                }
                return anchor;
            }
        }

        // 在窗口显示前调用：挂到隐藏锚点（不是主窗）、设置居中于主窗的坐标与 Alt+Tab 样式。
        public static void PreparePeer(Form f, bool centerOnMain)
        {
            if (f == null) return;
            f.TopMost = false;
            f.ShowInTaskbar = false;
            f.Owner = Anchor;
            if (centerOnMain)
            {
                Form main = FindMain();
                f.StartPosition = FormStartPosition.Manual;
                if (main != null && main.Visible && !main.IsDisposed)
                {
                    int x = main.Left + (main.Width - f.Width) / 2;
                    int y = main.Top + (main.Height - f.Height) / 2;
                    Rectangle area = Screen.FromControl(main).WorkingArea;
                    if (x < area.Left) x = area.Left;
                    if (y < area.Top) y = area.Top;
                    if (x + f.Width > area.Right) x = Math.Max(area.Left, area.Right - f.Width);
                    if (y + f.Height > area.Bottom) y = Math.Max(area.Top, area.Bottom - f.Height);
                    f.Location = new Point(x, y);
                }
                else
                {
                    f.StartPosition = FormStartPosition.CenterScreen;
                }
            }
            lock (Gate)
            {
                if (!peers.Contains(f)) peers.Add(f);
            }
            f.HandleCreated += (o, e) => ApplyAltTabStyle(f);
            f.FormClosed += (o, e) =>
            {
                lock (Gate)
                {
                    peers.Remove(f);
                    autoMinimized.Remove(f);
                }
            };
            ApplyAltTabStyle(f);
        }

        static void ApplyAltTabStyle(Form f)
        {
            try
            {
                IntPtr h = f.Handle;
                if (h == IntPtr.Zero) return;
                int ex = GetWindowLong(h, GWL_EXSTYLE);
                int next = ex & ~WS_EX_TOOLWINDOW;
                if (next != ex)
                {
                    SetWindowLong(h, GWL_EXSTYLE, next);
                    SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                }
            }
            catch { }
        }

        public static void ShowPeer(Form f)
        {
            ShowPeer(f, true);
        }

        public static void ShowPeer(Form f, bool centerOnMain)
        {
            if (f == null) return;
            bool alreadyOpen = f.Visible;
            PreparePeer(f, !alreadyOpen && centerOnMain);
            if (!alreadyOpen) f.Show();
            ActivatePeer(f);
        }

        public static void ActivatePeer(Form f)
        {
            if (f == null || f.IsDisposed) return;
            try
            {
                if (f.WindowState == FormWindowState.Minimized)
                {
                    lock (Gate) autoMinimized.Remove(f);
                    f.WindowState = FormWindowState.Normal;
                }
                f.Visible = true;
                f.BringToFront();
                f.Activate();
            }
            catch { }
        }

        public static Form FindMain()
        {
            try
            {
                foreach (Form f in Application.OpenForms)
                {
                    if (f is LauncherForm && !f.IsDisposed) return f;
                }
            }
            catch { }
            return null;
        }

        // 绑定主窗的最小化联动与退出联动（在 LauncherForm 构造末尾调用一次）。
        public static void AttachMain(Form main)
        {
            if (main == null) return;
            bool lastWasMin = main.WindowState == FormWindowState.Minimized;
            main.Resize += (o, e) =>
            {
                bool isMin = main.WindowState == FormWindowState.Minimized;
                if (isMin && !lastWasMin)
                {
                    lock (Gate)
                    {
                        autoMinimized.Clear();
                        foreach (Form p in peers.ToArray())
                        {
                            if (p == null || p.IsDisposed || !p.Visible) continue;
                            if (p.WindowState == FormWindowState.Minimized) continue;
                            autoMinimized.Add(p);
                            p.WindowState = FormWindowState.Minimized;
                        }
                    }
                }
                else if (!isMin && lastWasMin)
                {
                    List<Form> restore = new List<Form>();
                    lock (Gate)
                    {
                        foreach (Form p in autoMinimized)
                        {
                            if (p != null && !p.IsDisposed && p.Visible && p.WindowState == FormWindowState.Minimized)
                                restore.Add(p);
                        }
                        autoMinimized.Clear();
                    }
                    foreach (Form p in restore)
                    {
                        try { p.WindowState = FormWindowState.Normal; } catch { }
                    }
                }
                lastWasMin = isMin;
            };

            main.FormClosed += (o, e) =>
            {
                lock (Gate)
                {
                    shuttingDown = true;
                    foreach (Form p in peers.ToArray())
                    {
                        try { if (p != null && !p.IsDisposed) p.Close(); } catch { }
                    }
                    peers.Clear();
                    autoMinimized.Clear();
                }
                try { if (anchor != null && !anchor.IsDisposed) anchor.Dispose(); } catch { }
            };
        }

        public static bool IsShuttingDown { get { lock (Gate) return shuttingDown; } }
    }
}
