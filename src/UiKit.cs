using System;
using System.Drawing;
using System.Windows.Forms;

namespace DshLauncher
{
    // 统一各子窗体的视觉语言（与主窗一致：白底、发丝分隔线、蓝色主按钮、灰色描边按钮）。
    internal static class UiKit
    {
        public static int Px(float sc, double v)
        {
            int r = (int)Math.Round(v * sc);
            return r < 1 && v > 0 ? 1 : r;
        }

        public static string Skin()
        {
            return string.Equals(Ini.Get("mascot", "deepy"), "clawd", StringComparison.OrdinalIgnoreCase) ? "clawd" : "deepy";
        }

        // 标题栏 / 任务栏图标：优先用当前皮肤对应的 ico（与主窗一致），取不到再退回 exe 关联图标。
        public static void ApplyIcon(Form f, string skin)
        {
            try
            {
                Icon ic = Mascot.IconOf(string.IsNullOrEmpty(skin) ? Skin() : skin, new Size(32, 32));
                if (ic != null) { f.Icon = ic; return; }
                Icon exe = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (exe != null) f.Icon = exe;
            }
            catch { }
        }

        public static Button Primary(string text, float sc, double x, double y, double w, double h)
        {
            Button b = Base(text, sc, x, y, w, h);
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = Ui.Blue;
            b.ForeColor = Color.White;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(0x1F, 0x63, 0xD6);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(0x1A, 0x55, 0xBB);
            return b;
        }

        public static Button Ghost(string text, float sc, double x, double y, double w, double h)
        {
            Button b = Base(text, sc, x, y, w, h);
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Ui.BtnBorder;
            b.BackColor = Ui.Page;
            b.ForeColor = Ui.Grey;
            b.FlatAppearance.MouseOverBackColor = Ui.HoverBg;
            b.FlatAppearance.MouseDownBackColor = Ui.PressBg;
            return b;
        }

        static Button Base(string text, float sc, double x, double y, double w, double h)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(Px(sc, x), Px(sc, y));
            b.Size = new Size(Px(sc, w), Px(sc, h));
            b.FlatStyle = FlatStyle.Flat;
            b.Font = new Font("Microsoft YaHei UI", 9.5f);
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            return b;
        }

        public static FramePanel Frame(Control parent, float sc, double x, double y, double w, double h, Color fill)
        {
            FramePanel p = new FramePanel();
            p.Location = new Point(Px(sc, x), Px(sc, y));
            p.Size = new Size(Px(sc, w), Px(sc, h));
            p.BackColor = fill;
            p.BorderColor = Ui.Hair;
            parent.Controls.Add(p);
            return p;
        }

        // 单行输入框：外面套一层发丝线边框，里面是无边框 TextBox。
        public static TextBox LineInput(Control parent, float sc, double x, double y, double w, double h)
        {
            FramePanel box = Frame(parent, sc, x, y, w, h, Color.White);
            TextBox t = new TextBox();
            t.BorderStyle = BorderStyle.None;
            t.BackColor = Color.White;
            t.ForeColor = Ui.Ink;
            t.Font = new Font("Microsoft YaHei UI", 10f);
            t.AutoSize = false;
            t.Location = new Point(Px(sc, 10), Px(sc, Math.Max(4, (h - 20) / 2)));
            t.Size = new Size(Px(sc, w - 20), Px(sc, 20));
            box.Controls.Add(t);
            return t;
        }
    }

    // Panel + 1px 发丝线边框（白底/LogBg 卡片用），替代 WinForms FixedSingle 的深灰轮廓。
    internal sealed class FramePanel : Panel
    {
        public Color BorderColor = Ui.Hair;
        public FramePanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen p = new Pen(BorderColor))
                e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }
}
