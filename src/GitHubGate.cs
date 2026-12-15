using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DshLauncher
{
    // 极简 HTTP 工具（.NET Framework 4.x HttpWebRequest，强制 TLS1.2）
    internal static class Net
    {
        public static void InitTls()
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
        }

        public static string Request(string method, string url, string contentType, string body,
            Dictionary<string, string> headers, int timeoutMs, out int status)
        {
            InitTls();
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "dshlauncher/" + Cfg.Ver;
            req.Accept = "application/json";
            if (!string.IsNullOrEmpty(contentType)) req.ContentType = contentType;
            if (headers != null)
            {
                foreach (KeyValuePair<string, string> kv in headers)
                    req.Headers[kv.Key] = kv.Value;
            }
            if (body != null)
            {
                byte[] data = Encoding.UTF8.GetBytes(body);
                req.ContentLength = data.Length;
                using (Stream s = req.GetRequestStream()) s.Write(data, 0, data.Length);
            }
            HttpWebResponse resp = null;
            try { resp = (HttpWebResponse)req.GetResponse(); }
            catch (WebException we)
            {
                resp = we.Response as HttpWebResponse;
                if (resp == null) throw;
            }
            using (resp)
            {
                status = (int)resp.StatusCode;
                using (Stream s = resp.GetResponseStream())
                {
                    if (s == null) return "";
                    using (StreamReader r = new StreamReader(s, Encoding.UTF8))
                        return r.ReadToEnd();
                }
            }
        }

        public static Dictionary<string, object> ParseJson(string text)
        {
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = int.MaxValue;
                return ser.DeserializeObject(text) as Dictionary<string, object>;
            }
            catch { return null; }
        }
    }

    // GitHub OAuth Device Flow + Star 校验。token 存在 launcher.ini（github_token）。
    internal static class GitHub
    {
        public const string KeyToken = "github_token";
        public const string KeyLogin = "github_login";

        // 读取本机已有的 GitHub 登录态：优先 launcher.ini 的 github_token；否则从 git credential 管理器取 github.com 凭证。
        public static string DetectLocalToken()
        {
            string saved = Token;
            if (!string.IsNullOrEmpty(saved)) return saved;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("git", "credential fill");
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.Start();
                    p.StandardInput.Write("protocol=https\nhost=github.com\n\n");
                    p.StandardInput.Close();
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(5000);
                    string token = "";
                    foreach (string line in output.Split('\n'))
                    {
                        string t = line.Trim();
                        if (t.StartsWith("password=")) { token = t.Substring("password=".Length); break; }
                    }
                    if (!string.IsNullOrEmpty(token)) return token;
                }
            }
            catch { }
            return "";
        }

        public static string ClientId
        {
            get
            {
                string id = Ini.Get("github_client_id", "");
                if (string.IsNullOrEmpty(id)) id = BuildConfig.GitHubClientId;
                return id ?? "";
            }
        }

        public static string Repo
        {
            get
            {
                string r = Ini.Get("github_repo", "");
                if (string.IsNullOrEmpty(r)) r = "ycnaFancy/dshlauncher";
                return r;
            }
        }

        public static string Token { get { return Ini.Get(KeyToken, ""); } }
        public static string Login { get { return Ini.Get(KeyLogin, ""); } }

        public static void SaveToken(string token, string login)
        {
            Ini.Set(KeyToken, token);
            if (!string.IsNullOrEmpty(login)) Ini.Set(KeyLogin, login);
        }

        public static void ClearToken()
        {
            Ini.Set(KeyToken, "");
            Ini.Set(KeyLogin, "");
        }

        public static Dictionary<string, object> StartDeviceFlow(out string error)
        {
            error = "";
            string cid = ClientId;
            if (string.IsNullOrEmpty(cid) || cid == "YOUR_GITHUB_OAUTH_CLIENT_ID")
            {
                error = "未配置 GitHub OAuth App 的 client_id（launcher.ini 的 github_client_id 或 BuildConfig.GitHubClientId）";
                return null;
            }
            int status;
            string body = "client_id=" + Uri.EscapeDataString(cid) + "&scope=" + Uri.EscapeDataString("read:user");
            string json = Net.Request("POST", "https://github.com/login/device/code",
                "application/x-www-form-urlencoded", body,
                new Dictionary<string, string> { { "Accept", "application/json" } }, 15000, out status);
            Dictionary<string, object> o = Net.ParseJson(json);
            if (o == null)
            {
                error = "GitHub 响应异常（HTTP " + status + "）";
                return null;
            }
            if (o.ContainsKey("error"))
            {
                error = Convert.ToString(o["error"]) + "：" +
                        Convert.ToString(o.ContainsKey("error_description") ? o["error_description"] : "");
                return null;
            }
            return o;
        }

        public static string PollDeviceFlow(string deviceCode, out string error)
        {
            error = "";
            string cid = ClientId;
            int status;
            string body = "client_id=" + Uri.EscapeDataString(cid) +
                "&device_code=" + Uri.EscapeDataString(deviceCode) +
                "&grant_type=" + Uri.EscapeDataString("urn:ietf:params:oauth:grant-type:device_code");
            string json = Net.Request("POST", "https://github.com/login/oauth/access_token",
                "application/x-www-form-urlencoded", body,
                new Dictionary<string, string> { { "Accept", "application/json" } }, 15000, out status);
            Dictionary<string, object> o = Net.ParseJson(json);
            if (o == null) { error = "GitHub 响应异常（HTTP " + status + "）"; return null; }
            if (o.ContainsKey("access_token")) return Convert.ToString(o["access_token"]);
            string e = Convert.ToString(o.ContainsKey("error") ? o["error"] : "unknown");
            if (e == "authorization_pending" || e == "slow_down") { error = "pending"; return null; }
            error = e;
            return null;
        }

        public static string GetLogin(string token, out string error)
        {
            error = "";
            int status;
            try
            {
                string json = Net.Request("GET", "https://api.github.com/user", null, null,
                    new Dictionary<string, string> { { "Authorization", "Bearer " + token } }, 15000, out status);
                Dictionary<string, object> o = Net.ParseJson(json);
                if (o != null && o.ContainsKey("login")) return Convert.ToString(o["login"]);
                error = "HTTP " + status;
                return "";
            }
            catch (Exception ex) { error = ex.Message; return ""; }
        }

        public static bool CheckStar(string token, string repo, out string error)
        {
            error = "";
            if (string.IsNullOrEmpty(token)) { error = "未登录 GitHub"; return false; }
            string url = "https://api.github.com/user/starred/" + repo;
            int status;
            try
            {
                Net.Request("GET", url, null, null,
                    new Dictionary<string, string> { { "Authorization", "Bearer " + token } }, 15000, out status);
                if (status == 204) return true;
                if (status == 404) return false;
                error = "GitHub API HTTP " + status;
                return false;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public static string RepoUrl(string repo)
        {
            return "https://github.com/" + repo;
        }
    }

    // GitHub 登录 + Star 解锁对话框（OAuth Device Flow）。ShowDialog 返回 OK 表示已解锁。
    internal sealed class StarGateForm : Form
    {
        readonly string repo;
        string deviceCode = "";
        string userCode = "";
        string verifyUri = "https://github.com/login/device";
        int intervalSec = 5;
        System.Windows.Forms.Timer poll;

        Label lblStep;
        Label lblCode;
        Label lblStatus;
        Button btnOpen;
        Button btnAuthorize;
        Button btnRecheck;
        Button btnStarPage;
        Button btnClose;

        public bool Unlocked { get; private set; }

        public StarGateForm()
        {
            repo = GitHub.Repo;
            Text = "GitHub 登录 · Star 解锁视频";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(520, 360);
            BackColor = Ui.Page;
            Font = new Font("Microsoft YaHei UI", 10f);

            Label head = new Label();
            head.AutoSize = true;
            head.Text = "给项目点 Star，解锁视频教程";
            head.Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
            head.ForeColor = Ui.Ink;
            head.Location = new Point(20, 16);
            Controls.Add(head);

            Label sub = new Label();
            sub.AutoSize = false;
            sub.Size = new Size(480, 44);
            sub.Location = new Point(20, 48);
            sub.ForeColor = Ui.Sub;
            sub.Font = new Font("Microsoft YaHei UI", 9f);
            sub.Text = "教程视频完全免费。登录 GitHub 并给项目点一个 Star 即可解锁。";
            Controls.Add(sub);

            lblStep = new Label();
            lblStep.AutoSize = false;
            lblStep.Size = new Size(480, 24);
            lblStep.Location = new Point(20, 98);
            lblStep.ForeColor = Ui.Grey;
            lblStep.Font = new Font("Microsoft YaHei UI", 9.5f);
            lblStep.Text = "正在向 GitHub 申请登录验证码…";
            Controls.Add(lblStep);

            lblCode = new Label();
            lblCode.AutoSize = false;
            lblCode.Size = new Size(480, 46);
            lblCode.Location = new Point(20, 124);
            lblCode.ForeColor = Ui.Blue;
            lblCode.Font = new Font("Consolas", 28f, FontStyle.Bold);
            lblCode.Text = "— — — —";
            lblCode.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(lblCode);

            btnOpen = MakeBtn("复制验证码并打开 GitHub", 20, 180, 230);
            btnOpen.Click += (o, e) => OpenVerify();
            btnOpen.Enabled = false;
            Controls.Add(btnOpen);

            btnAuthorize = MakeBtn("我已完成授权，继续", 260, 180, 190);
            btnAuthorize.Click += (o, e) => PollOnce();
            btnAuthorize.Enabled = false;
            Controls.Add(btnAuthorize);

            btnStarPage = MakeBtn("打开项目页点 Star", 20, 216, 230);
            btnStarPage.Click += (o, e) => OpenUrl(GitHub.RepoUrl(repo));
            btnStarPage.Visible = false;
            Controls.Add(btnStarPage);

            btnRecheck = MakeBtn("我已 Star，重新检查", 260, 216, 190);
            btnRecheck.Click += (o, e) => RecheckStar();
            btnRecheck.Visible = false;
            Controls.Add(btnRecheck);

            lblStatus = new Label();
            lblStatus.AutoSize = false;
            lblStatus.Size = new Size(480, 60);
            lblStatus.Location = new Point(20, 256);
            lblStatus.ForeColor = Ui.Sub;
            lblStatus.Font = new Font("Microsoft YaHei UI", 9f);
            lblStatus.Text = "";
            Controls.Add(lblStatus);

            btnClose = MakeBtn("关闭", 410, 318, 90);
            btnClose.Click += (o, e) => { Close(); };
            Controls.Add(btnClose);

            Shown += (o, e) => { BeginFlow(); };
            FormClosed += (o, e) => { if (poll != null) { poll.Stop(); poll.Dispose(); } };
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

        static void OpenUrl(string url)
        {
            try { Process.Start(url); } catch { }
        }

        void OpenVerify()
        {
            if (!string.IsNullOrEmpty(userCode))
            {
                try { Clipboard.SetText(userCode); } catch { }
            }
            OpenUrl(verifyUri);
            lblStatus.Text = "已复制验证码并打开 GitHub：粘贴验证码 → 授权登录。";
        }

        void BeginFlow()
        {
            // 本机已有 GitHub 登录态（git 凭证或 launcher.ini）时直接用，不需要 client_id。
            string local = GitHub.DetectLocalToken();
            if (!string.IsNullOrEmpty(local))
            {
                lblStep.Text = "检测到本机 GitHub 登录，正在校验 Star 状态…";
                lblStatus.Text = "正在使用本机保存的 GitHub 登录态。";
                CheckWithToken(local);
                return;
            }
            Thread t = new Thread(() =>
            {
                string err;
                Dictionary<string, object> o = GitHub.StartDeviceFlow(out err);
                if (IsDisposed) return;
                BeginInvoke(new Action(() =>
                {
                    if (o == null)
                    {
                        lblStep.Text = "无法开始 GitHub 登录";
                        lblStatus.ForeColor = Ui.Red;
                        lblStatus.Text = err;
                        return;
                    }
                    deviceCode = Convert.ToString(o.ContainsKey("device_code") ? o["device_code"] : "");
                    userCode = Convert.ToString(o.ContainsKey("user_code") ? o["user_code"] : "");
                    if (o.ContainsKey("verification_uri")) verifyUri = Convert.ToString(o["verification_uri"]);
                    if (o.ContainsKey("interval")) { try { intervalSec = Convert.ToInt32(o["interval"]); } catch { } }
                    if (intervalSec < 5) intervalSec = 5;
                    lblStep.Text = "1. 点下方按钮打开 GitHub  2. 输入验证码  3. 授权后等待自动完成";
                    lblCode.Text = userCode;
                    lblCode.ForeColor = Ui.Blue;
                    btnOpen.Enabled = true;
                    btnAuthorize.Enabled = true;
                    lblStatus.ForeColor = Ui.Sub;
                    lblStatus.Text = "验证码有效期约 15 分钟。登录后会自动检测 Star 状态。";
                    OpenVerify();
                    poll = new System.Windows.Forms.Timer();
                    poll.Interval = intervalSec * 1000;
                    poll.Tick += (o2, e2) => PollOnce();
                    poll.Start();
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void PollOnce()
        {
            if (string.IsNullOrEmpty(deviceCode))
            {
                string saved = GitHub.DetectLocalToken();
                if (!string.IsNullOrEmpty(saved)) CheckWithToken(saved);
                return;
            }
            string dc = deviceCode;
            Thread t = new Thread(() =>
            {
                string err;
                string token = GitHub.PollDeviceFlow(dc, out err);
                if (IsDisposed) return;
                BeginInvoke(new Action(() =>
                {
                    if (token != null)
                    {
                        if (poll != null) poll.Stop();
                        deviceCode = "";
                        btnOpen.Enabled = false;
                        btnAuthorize.Enabled = false;
                        lblStep.Text = "2. 登录成功，正在检查 Star 状态…";
                        lblCode.Text = "✓";
                        lblCode.ForeColor = Ui.Green;
                        CheckWithToken(token);
                    }
                    else if (err != "pending")
                    {
                        if (err == "expired_token") lblStatus.Text = "验证码已过期，请关闭后重开。";
                        else if (err == "access_denied") lblStatus.Text = "你拒绝了授权，可关闭后重试。";
                        else lblStatus.Text = "等待授权中…（" + err + "）";
                    }
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void CheckWithToken(string token)
        {
            Thread t = new Thread(() =>
            {
                string lerr;
                string login = GitHub.GetLogin(token, out lerr);
                string serr;
                bool starred = GitHub.CheckStar(token, repo, out serr);
                if (IsDisposed) return;
                BeginInvoke(new Action(() =>
                {
                    if (starred)
                    {
                        Unlocked = true;
                        GitHub.SaveToken(token, login);
                        if (poll != null) poll.Stop();
                        lblStep.Text = "已确认 Star，视频已解锁！";
                        lblCode.Text = "✓";
                        lblCode.ForeColor = Ui.Green;
                        lblStatus.ForeColor = Ui.Green;
                        lblStatus.Text = "谢谢支持" + (string.IsNullOrEmpty(login) ? "" : "，" + login) + "！";
                        DialogResult = DialogResult.OK;
                        return;
                    }
                    GitHub.SaveToken(token, login);
                    if (!string.IsNullOrEmpty(serr) && serr.StartsWith("GitHub API"))
                    {
                        lblStep.Text = "已登录，但查询 Star 失败";
                        lblStatus.ForeColor = Ui.Red;
                        lblStatus.Text = serr;
                    }
                    else
                    {
                        lblStep.Text = "还没检测到 Star：点下方打开项目页，点 Star 后回来按「重新检查」";
                        lblCode.Text = "☆";
                        lblCode.ForeColor = Ui.Sub;
                        lblStatus.ForeColor = Ui.Sub;
                        lblStatus.Text = "登录账号：" + (string.IsNullOrEmpty(login) ? "已登录" : login) +
                                         " · 目标仓库：" + repo;
                    }
                    btnStarPage.Visible = true;
                    btnRecheck.Visible = true;
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void RecheckStar()
        {
            string token = GitHub.DetectLocalToken();
            if (string.IsNullOrEmpty(token)) { BeginFlow(); return; }
            string err;
            bool starred = GitHub.CheckStar(token, repo, out err);
            if (starred)
            {
                Unlocked = true;
                GitHub.SaveToken(token, GitHub.Login);
                lblStatus.ForeColor = Ui.Green;
                lblStatus.Text = "已确认 Star，视频已解锁！";
                DialogResult = DialogResult.OK;
            }
            else
            {
                lblStatus.ForeColor = Ui.Red;
                lblStatus.Text = string.IsNullOrEmpty(err) ? "还没检测到 Star，请先给 " + repo + " 点 Star 再按重新检查。" : err;
            }
        }
    }
}
