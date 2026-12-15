using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DshLauncher
{
    // 极简 HTTP 工具（.NET Framework 4.x HttpWebRequest，强制 TLS1.2）
    internal static class Net
    {
        // 最近一次响应的 GitHub 匿名配额信息（X-RateLimit-Remaining / Reset）
        public static long LastRateLimitRemaining = -1;
        public static long LastRateLimitReset = 0;

        public static void InitTls()
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
        }

        public static string Request(string method, string url, string contentType, string body,
            Dictionary<string, string> headers, int timeoutMs, out int status)
        {
            return Request(method, url, contentType, body, headers, timeoutMs, out status, false);
        }

        // direct=true 时不走系统代理（req.Proxy = null）。排队服务在国内直连可达，
        // 用户机器上的系统代理（如 127.0.0.1:7897）退出或抖动时会返回 502/超时，故排队请求强制直连。
        public static string Request(string method, string url, string contentType, string body,
            Dictionary<string, string> headers, int timeoutMs, out int status, bool direct)
        {
            InitTls();
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "dshlauncher/" + Cfg.Ver;
            req.Accept = "application/json";
            if (direct) req.Proxy = null;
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
                try
                {
                    string rem = resp.Headers["X-RateLimit-Remaining"];
                    string rst = resp.Headers["X-RateLimit-Reset"];
                    if (rem != null) { long v; if (long.TryParse(rem, out v)) LastRateLimitRemaining = v; }
                    if (rst != null) { long v; if (long.TryParse(rst, out v)) LastRateLimitReset = v; }
                }
                catch { }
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
        // 匿名接口限流后，记录恢复时间，期间不再发请求（避免继续烧配额/反复报错）
        public static DateTime LimitedUntil = DateTime.MinValue;

        // 直接读 Windows 凭据管理器里的 git GitHub 凭证：不启动 git.exe，避免 Git Credential Manager
        // 弹出 CredentialHelperSelector。目标名可能是新式 git:https://github.com 或旧式 LegacyGeneric:...。
        [StructLayout(LayoutKind.Sequential)]
        struct CREDENTIAL
        {
            public int Flags;
            public int Type;
            public string TargetName;
            public string Comment;
            public long LastWritten;
            public int CredentialBlobSize;
            public IntPtr CredentialBlob;
            public int Persist;
            public int AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias;
            public string UserName;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredReadW(string target, int type, int flags, out IntPtr cred);

        [DllImport("advapi32.dll")]
        static extern void CredFree(IntPtr buffer);

        static string ReadCredToken(string target)
        {
            IntPtr p = IntPtr.Zero;
            try
            {
                if (!CredReadW(target, 1, 0, out p) || p == IntPtr.Zero) return "";
                CREDENTIAL c = (CREDENTIAL)Marshal.PtrToStructure(p, typeof(CREDENTIAL));
                if (c.CredentialBlobSize <= 0 || c.CredentialBlob == IntPtr.Zero) return "";
                byte[] buf = new byte[c.CredentialBlobSize];
                Marshal.Copy(c.CredentialBlob, buf, 0, buf.Length);
                string s = Encoding.Unicode.GetString(buf).TrimEnd('\0');
                if (s.StartsWith("gho_") || s.StartsWith("ghp_") || s.StartsWith("github_pat_")) return s;
                return "";
            }
            catch { return ""; }
            finally { if (p != IntPtr.Zero) { try { CredFree(p); } catch { } } }
        }

        public static string DetectLocalToken()
        {
            string saved = Token;
            if (!string.IsNullOrEmpty(saved)) return saved;
            string t = ReadCredToken("git:https://github.com");
            if (!string.IsNullOrEmpty(t)) return t;
            t = ReadCredToken("LegacyGeneric:target=git:https://github.com");
            if (!string.IsNullOrEmpty(t)) return t;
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

        // 公开接口按 GitHub 用户名查 Star 列表（无需 token）：GET /users/{login}/starred
        public static bool CheckUserStar(string username, string repo, out string error)
        {
            error = "";
            username = (username ?? "").Trim();
            if (username.StartsWith("@")) username = username.Substring(1);
            if (username.Length == 0) { error = "请填写 GitHub 用户名"; return false; }
            string want = (repo ?? "").ToLowerInvariant();
            int status;
            if (DateTime.UtcNow < LimitedUntil)
            {
                int mins = Math.Max(1, (int)Math.Ceiling((LimitedUntil - DateTime.UtcNow).TotalMinutes));
                error = "GitHub 接口限流（匿名接口 60 次/小时），约 " + mins + " 分钟后恢复";
                return false;
            }
            try
            {
                for (int page = 1; page <= 10; page++)
                {
                    string url = "https://api.github.com/users/" + Uri.EscapeDataString(username) + "/starred?per_page=100&page=" + page;
                    string json = Net.Request("GET", url, null, null, null, 15000, out status);
                    if (status == 404) { error = "GitHub 用户不存在：" + username; return false; }
                    if (status == 403)
                    {
                        long reset = Net.LastRateLimitReset;
                        long nowSec = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                        int mins = reset > nowSec ? (int)Math.Ceiling((reset - nowSec) / 60.0) : 30;
                        if (mins < 1) mins = 1;
                        LimitedUntil = DateTime.UtcNow.AddMinutes(mins);
                        error = "GitHub 接口限流（匿名接口 60 次/小时），约 " + mins + " 分钟后恢复";
                        return false;
                    }
                    if (status != 200) { error = "GitHub API HTTP " + status; return false; }
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    ser.MaxJsonLength = int.MaxValue;
                    System.Collections.IEnumerable arr = ser.DeserializeObject(json) as System.Collections.IEnumerable;
                    if (arr == null) return false;
                    int count = 0;
                    foreach (object o in arr)
                    {
                        count++;
                        Dictionary<string, object> d = o as Dictionary<string, object>;
                        if (d != null && d.ContainsKey("full_name") &&
                            Convert.ToString(d["full_name"]).ToLowerInvariant() == want) return true;
                    }
                    if (count < 100) return false;
                }
            }
            catch (Exception ex) { error = ex.Message; return false; }
            return false;
        }

        public static string RepoUrl(string repo)
        {
            return "https://github.com/" + repo;
        }
    }

}
