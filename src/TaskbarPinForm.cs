using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DshLauncher
{
    // 启动后检测本启动器是否固定到任务栏；没有就弹一次询问，可勾选「以后不再提醒」。
    // 状态只写 launcher.ini 的 taskbar_pin_noremind=1，不影响 DSH 本身。
    internal sealed class TaskbarPinForm : Form
    {
        const string KeyNoRemind = "taskbar_pin_noremind";
        static TaskbarPinForm instance;
        static readonly object Gate = new object();

        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        float sc;
        int P(double v) { int r = (int)Math.Round(v * sc); return r < 1 && v > 0 ? 1 : r; }

        public static string TaskbarDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft\\Internet Explorer\\Quick Launch\\User Pinned\\TaskBar");
        }

        public static bool ShouldShow()
        {
            try { if (string.Equals(Ini.Get(KeyNoRemind, ""), "1", StringComparison.Ordinal)) return false; }
            catch { }
            return !IsPinned();
        }

        public static void TryShow(IWin32Window owner)
        {
            try
            {
                if (!ShouldShow()) return;
                TaskbarPinForm inst;
                lock (Gate)
                {
                    if (instance != null && !instance.IsDisposed) { inst = instance; PeerWindows.ActivatePeer(inst); return; }
                    instance = new TaskbarPinForm();
                    inst = instance;
                }
                PeerWindows.ShowPeer(inst, true);
            }
            catch { }
        }

        // 通过 Shell.Application 读取任务栏固定目录里每个 .lnk 的目标路径，与本 exe 比对。
        public static bool IsPinned()
        {
            try
            {
                string exe = Path.GetFullPath(Application.ExecutablePath);
                string dir = TaskbarDir();
                if (!Directory.Exists(dir)) return false;
                Type sh = Type.GetTypeFromProgID("Shell.Application");
                if (sh == null) return false;
                object shell = Activator.CreateInstance(sh);
                object folder = sh.InvokeMember("NameSpace", BindingFlags.InvokeMethod, null, shell, new object[] { dir });
                if (folder == null) return false;
                object items = folder.GetType().InvokeMember("Items", BindingFlags.InvokeMethod, null, folder, null);
                int n = Convert.ToInt32(items.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, items, null));
                for (int i = 0; i < n; i++)
                {
                    object it = items.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, items, new object[] { i });
                    if (it == null) continue;
                    string target = "";
                    try
                    {
                        target = Convert.ToString(it.GetType().InvokeMember("ExtendedProperty",
                            BindingFlags.InvokeMethod, null, it,
                            new object[] { "System.Link.TargetParsingPath" }));
                    }
                    catch { }
                    if (string.IsNullOrEmpty(target))
                    {
                        try { target = Convert.ToString(it.GetType().InvokeMember("Path", BindingFlags.GetProperty, null, it, null)); } catch { }
                    }
                    if (string.IsNullOrEmpty(target)) continue;
                    try { if (string.Equals(Path.GetFullPath(target), exe, StringComparison.OrdinalIgnoreCase)) return true; }
                    catch { }
                }
            }
            catch { }
            return false;
        }

        // 固定到任务栏：先试 Shell verb（Win10 可用），失败则创建 .lnk 到 User Pinned\TaskBar。
        public static string Pin()
        {
            string exe = Path.GetFullPath(Application.ExecutablePath);
            try
            {
                Type sh = Type.GetTypeFromProgID("Shell.Application");
                object shell = Activator.CreateInstance(sh);
                object dirObj = sh.InvokeMember("NameSpace", BindingFlags.InvokeMethod, null, shell,
                    new object[] { Path.GetDirectoryName(exe) });
                object item = dirObj.GetType().InvokeMember("ParseName", BindingFlags.InvokeMethod, null, dirObj,
                    new object[] { Path.GetFileName(exe) });
                object verbs = item.GetType().InvokeMember("Verbs", BindingFlags.InvokeMethod, null, item, null);
                int vc = Convert.ToInt32(verbs.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, verbs, null));
                for (int i = 0; i < vc; i++)
                {
                    object v = verbs.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, verbs, new object[] { i });
                    string name = Convert.ToString(v.GetType().InvokeMember("Name", BindingFlags.GetProperty, null, v, null));
                    if (string.IsNullOrEmpty(name)) continue;
                    if (name.IndexOf("taskbar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("pin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("任务栏") >= 0)
                    {
                        item.GetType().InvokeMember("InvokeVerb", BindingFlags.InvokeMethod, null, item, new object[] { name });
                        return "已通过系统菜单固定到任务栏";
                    }
                }
            }
            catch { }

            try
            {
                string dir = TaskbarDir();
                Directory.CreateDirectory(dir);
                string lnk = Path.Combine(dir, "DSH启动器.lnk");
                if (File.Exists(lnk)) File.Delete(lnk);
                Type wt = Type.GetTypeFromProgID("WScript.Shell");
                object wsh = Activator.CreateInstance(wt);
                object link = wt.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, wsh, new object[] { lnk });
                link.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { exe });
                link.GetType().InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link,
                    new object[] { Path.GetDirectoryName(exe) });
                link.GetType().InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "DSH启动器" });
                link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
                return "已创建任务栏快捷方式；若未立即显示，重启资源管理器后会生效";
            }
            catch (Exception e)
            {
                return "自动固定失败：" + e.Message;
            }
        }

        TaskbarPinForm()
        {
            sc = Dpi.Scale();
            if (sc <= 0f) sc = 1f;
            Text = "固定启动器到任务栏";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            StartPosition = FormStartPosition.Manual;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Ui.Page;
            ClientSize = new Size(P(520), P(230));
            Font = new Font("Microsoft YaHei UI", 10f);
            DoubleBuffered = true;
            UiKit.ApplyIcon(this, UiKit.Skin());

            Label head = new Label();
            head.AutoSize = true;
            head.Text = "把启动器固定到任务栏？";
            head.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            head.ForeColor = Ui.Ink;
            head.Location = new Point(P(20), P(16));
            Controls.Add(head);

            Label body = new Label();
            body.AutoSize = false;
            body.Size = new Size(P(480), P(72));
            body.Text = "检测到启动器还没有固定到任务栏。固定后可以随时一键拉起 DSH，不用每次回到文件夹找。";
            body.Font = new Font("Microsoft YaHei UI", 10f);
            body.ForeColor = Ui.Sub;
            body.Location = new Point(P(20), P(52));
            Controls.Add(body);

            CheckBox chk = new CheckBox();
            chk.Text = "以后不再提醒";
            chk.AutoSize = true;
            chk.Font = new Font("Microsoft YaHei UI", 9.5f);
            chk.ForeColor = Ui.Grey;
            chk.Location = new Point(P(20), P(140));
            Controls.Add(chk);

            Button btnPin = UiKit.Primary("固定到任务栏", sc, 210, 134, 140, 36);
            btnPin.Click += (o, e) =>
            {
                if (chk.Checked) Ini.Set(KeyNoRemind, "1");
                string result = Pin();
                MessageBox.Show(this, result, "固定到任务栏", MessageBoxButtons.OK, MessageBoxIcon.Information);
                Close();
            };
            Controls.Add(btnPin);

            Button btnLater = UiKit.Ghost("暂不", sc, 360, 134, 90, 36);
            btnLater.Click += (o, e) =>
            {
                if (chk.Checked) Ini.Set(KeyNoRemind, "1");
                Close();
            };
            Controls.Add(btnLater);

            FormClosed += (o, e) => { lock (Gate) { if (instance == this) instance = null; } };
        }
    }
}
