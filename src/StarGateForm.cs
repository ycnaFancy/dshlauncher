using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace DshLauncher
{
    // GitHub 登录 + Star 解锁对话框：
    //   1) 点「打开 GitHub 点 Star」自动跳转仓库页（同时提供可复制的链接，浏览器没弹出来就手动粘）
    //   2) 用户在浏览器里自己登录并点 Star
    //   3) 本窗每 5 秒自动检测 Star 状态（本机有 token 用 /user/starred，否则按填写的 GitHub 用户名查公开 /users/{name}/starred）
    internal sealed class StarGateForm : Form
    {
        readonly string repo;
        readonly string repoUrl;
        System.Windows.Forms.Timer timer;
        bool checking;

        Label lblHead;
        Label lblSub;
        TextBox txtUrl;
        TextBox txtUser;
        Label lblStatus;
        Button btnOpen;
        Button btnCopy;
        Button btnCheck;
        Button btnClose;

        public bool Unlocked { get; private set; }

        public StarGateForm()
        {
            repo = GitHub.Repo;
            repoUrl = GitHub.RepoUrl(repo);

            Text = "GitHub 登录 · Star 解锁视频";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(560, 400);
            BackColor = Ui.Page;
            Font = new Font("Microsoft YaHei UI", 10f);

            lblHead = new Label();
            lblHead.AutoSize = true;
            lblHead.Text = "给项目点 Star，解锁视频教程";
            lblHead.Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
            lblHead.ForeColor = Ui.Ink;
            lblHead.Location = new Point(20, 16);
            Controls.Add(lblHead);

            lblSub = new Label();
            lblSub.AutoSize = false;
            lblSub.Size = new Size(520, 44);
            lblSub.Location = new Point(20, 48);
            lblSub.ForeColor = Ui.Sub;
            lblSub.Font = new Font("Microsoft YaHei UI", 9f);
            lblSub.Text = "点下面按钮会自动打开 GitHub 仓库页。还没登录 GitHub 的话先在网页上登录，然后点 Star。点过之后这里会自动检测。";
            Controls.Add(lblSub);

            txtUrl = new TextBox();
            txtUrl.Location = new Point(20, 100);
            txtUrl.Size = new Size(520, 24);
            txtUrl.ReadOnly = true;
            txtUrl.Font = new Font("Consolas", 9.5f);
            txtUrl.Text = repoUrl;
            Controls.Add(txtUrl);

            btnOpen = MakeBtn("打开 GitHub 点 Star（自动跳转）", 20, 132, 230);
            btnOpen.Click += (o, e) => OpenRepo();
            Controls.Add(btnOpen);

            btnCopy = MakeBtn("复制链接", 260, 132, 110);
            btnCopy.Click += (o, e) => CopyLink();
            Controls.Add(btnCopy);

            Label lblUser = new Label();
            lblUser.AutoSize = true;
            lblUser.Text = "GitHub 用户名（用于检测是否已 Star；本机已登录 GitHub 时可不填）";
            lblUser.ForeColor = Ui.Sub;
            lblUser.Font = new Font("Microsoft YaHei UI", 9f);
            lblUser.Location = new Point(20, 174);
            Controls.Add(lblUser);

            txtUser = new TextBox();
            txtUser.Location = new Point(20, 198);
            txtUser.Size = new Size(240, 24);
            txtUser.Font = new Font("Microsoft YaHei UI", 10f);
            txtUser.Text = GitHub.Login;
            Controls.Add(txtUser);

            btnCheck = MakeBtn("我点过 Star 了，检查", 270, 196, 190);
            btnCheck.Click += (o, e) => { CheckNow(true); };
            Controls.Add(btnCheck);

            lblStatus = new Label();
            lblStatus.AutoSize = false;
            lblStatus.Size = new Size(520, 100);
            lblStatus.Location = new Point(20, 236);
            lblStatus.ForeColor = Ui.Sub;
            lblStatus.Font = new Font("Microsoft YaHei UI", 9f);
            lblStatus.Text = "点击上面的按钮打开 GitHub，点 Star 后这里会自动变成已解锁。";
            Controls.Add(lblStatus);

            btnClose = MakeBtn("关闭", 450, 356, 90);
            btnClose.Click += (o, e) => { Close(); };
            Controls.Add(btnClose);

            Shown += (o, e) =>
            {
                timer = new System.Windows.Forms.Timer();
                timer.Interval = 5000;
                timer.Tick += (o2, e2) => { CheckNow(false); };
                timer.Start();
            };
            FormClosed += (o, e) => { if (timer != null) { timer.Stop(); timer.Dispose(); } };
        }

        Button MakeBtn(string text, int x, int y, int w)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(w, 30);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Ui.BtnBorder;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xF5, 0xF8, 0xFC);
            b.BackColor = Ui.Page;
            b.ForeColor = Ui.Grey;
            b.Font = new Font("Microsoft YaHei UI", 9.5f);
            b.Cursor = Cursors.Hand;
            return b;
        }

        void OpenRepo()
        {
            try { Process.Start(repoUrl); } catch { }
            lblStatus.ForeColor = Ui.Sub;
            lblStatus.Text = "已打开浏览器。若没有自动跳转，请复制上面的链接，在浏览器里打开发送并登录 GitHub 后点 Star；这里会自动检测。";
        }

        void CopyLink()
        {
            try { Clipboard.SetText(repoUrl); } catch { }
            lblStatus.ForeColor = Ui.Sub;
            lblStatus.Text = "已复制链接：" + repoUrl + "  粘到浏览器里打开，登录 GitHub 后点 Star。";
        }

        void CheckNow(bool manual)
        {
            if (checking || IsDisposed) return;
            string token = GitHub.DetectLocalToken();
            string uname = (txtUser.Text ?? "").Trim();
            if (uname.StartsWith("@")) uname = uname.Substring(1);
            if (string.IsNullOrEmpty(token) && uname.Length == 0)
            {
                if (manual)
                {
                    lblStatus.ForeColor = Ui.Red;
                    lblStatus.Text = "本机没找到 GitHub 登录态。请在上面填一下你的 GitHub 用户名，或先点「打开 GitHub」登录后再回来检查。";
                    txtUser.Focus();
                }
                return;
            }
            checking = true;
            Thread t = new Thread(() =>
            {
                bool starred = false;
                string login = uname;
                string err = "";
                if (!string.IsNullOrEmpty(token))
                {
                    string lerr;
                    login = GitHub.GetLogin(token, out lerr);
                    if (string.IsNullOrEmpty(login)) login = uname;
                    starred = GitHub.CheckStar(token, repo, out err);
                    if (!starred && (string.IsNullOrEmpty(err) || err.StartsWith("GitHub API HTTP 404")))
                    {
                        if (login.Length > 0)
                        {
                            string uerr;
                            starred = GitHub.CheckUserStar(login, repo, out uerr);
                            if (!starred && uerr.Length > 0) err = uerr;
                        }
                    }
                }
                else
                {
                    starred = GitHub.CheckUserStar(uname, repo, out err);
                }
                if (IsDisposed) return;
                BeginInvoke(new Action(() =>
                {
                    checking = false;
                    if (starred)
                    {
                        Unlocked = true;
                        GitHub.SaveToken(token ?? "", login);
                        lblStatus.ForeColor = Ui.Green;
                        lblStatus.Text = "已确认 Star，视频已解锁！" + (string.IsNullOrEmpty(login) ? "" : "（账号：" + login + "）");
                        DialogResult = DialogResult.OK;
                        return;
                    }
                    if (manual)
                    {
                        lblStatus.ForeColor = string.IsNullOrEmpty(err) ? Ui.Sub : Ui.Red;
                        lblStatus.Text = string.IsNullOrEmpty(err)
                            ? "还没检测到 Star。请先在 GitHub 仓库页点 Star（账号：" + (login.Length > 0 ? login : "未识别") + "），再点「检查」。"
                            : err;
                    }
                    else if (!string.IsNullOrEmpty(err))
                    {
                        lblStatus.ForeColor = Ui.Red;
                        lblStatus.Text = err;
                    }
                }));
            });
            t.IsBackground = true;
            t.Start();
        }
    }
}
