using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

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
            try { ServicePointManager.Expect100Continue = false; } catch { }
            try { ServicePointManager.DefaultConnectionLimit = 32; } catch { }
        }

        public static string Request(string method, string url, string contentType, string body,
            Dictionary<string, string> headers, int timeoutMs, out int status)
        {
            return Request(method, url, contentType, body, headers, timeoutMs, out status, false);
        }

        // direct=true 时不走系统代理（req.Proxy = null）。排队服务在国内直连可达，
        // 用户机器上的系统代理（如 127.0.0.1:7897）退出或抖动时会返回 502/超时，故排队请求强制直连。
        // 传输层瞬断重试：Caddy 在网关抖动/连接被中途掐断时会抛
        // 「基础连接已经关闭: 接收时发生错误」，等几百毫秒重发同一请求即可。
        // 只有拿到 HTTP 响应（含 4xx/5xx，由调用方解析 status）才不重试；网络级异常最多试 3 次。
        public static string Request(string method, string url, string contentType, string body,
            Dictionary<string, string> headers, int timeoutMs, out int status, bool direct)
        {
            Exception last = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try { return RequestOnce(method, url, contentType, body, headers, timeoutMs, out status, direct); }
                catch (WebException we)
                {
                    last = we;
                    if (we.Response != null) throw;
                }
                catch (IOException ioe) { last = ioe; }
                if (attempt < 2) Thread.Sleep(400 + attempt * 600);
            }
            throw last ?? new IOException("request failed");
        }

        static string RequestOnce(string method, string url, string contentType, string body,
            Dictionary<string, string> headers, int timeoutMs, out int status, bool direct)
        {
            status = 0;
            InitTls();
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "dshlauncher/" + Cfg.Ver;
            req.Accept = "application/json";
            req.KeepAlive = false;
            req.ProtocolVersion = HttpVersion.Version11;
            try { req.ServicePoint.Expect100Continue = false; } catch { }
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

        static string cachedMachineId;

        // 本机稳定指纹：Windows MachineGuid + 主板/系统产品 UUID（SHA-256，64 位十六进制）。
        // 用于把 Star 授权绑定到一台电脑；重装启动器/换 clientId 不影响，换电脑或重装系统会变化。
        public static string MachineId()
        {
            if (!string.IsNullOrEmpty(cachedMachineId)) return cachedMachineId;
            string guid = "";
            string uuid = "";
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                {
                    if (k != null) guid = Convert.ToString(k.GetValue("MachineGuid"));
                }
            }
            catch { }
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT UUID FROM Win32_ComputerSystemProduct"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        uuid = Convert.ToString(mo["UUID"]);
                        break;
                    }
                }
            }
            catch { }
            guid = (guid ?? "").Trim().ToLowerInvariant();
            uuid = (uuid ?? "").Trim().ToLowerInvariant();
            string raw = (guid.Length == 0 && uuid.Length == 0)
                ? "host|" + Environment.MachineName + "|" + Environment.UserName
                : "dsh-machine-v1|" + guid + "|" + uuid;
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                StringBuilder sb = new StringBuilder(64);
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                cachedMachineId = sb.ToString();
            }
            return cachedMachineId;
        }

        // 服务端代查公开 Star 列表（用户无需本机装 git / 登录态）：
        // POST <排队服务>/api/star/check {username, clientId, machineId}；ok=true 才解锁，
        // 同一 GitHub 用户名绑定首次通过校验的 machineId，之后只有同一台电脑放行。
        // 返回 { ok, error, message, login, tutorialToken }；网络失败 error 为 net_*。
        public static Dictionary<string, object> ServerStarCheck(string username, out string error)
        {
            error = "";
            string baseUrl = RemoteQueue.BaseUrl;
            if (string.IsNullOrEmpty(baseUrl)) { error = "net_no_queue_base"; return null; }
            int status = 0;
            string payload = "{\"username\":" + RemoteQueue.Quote(username ?? "") + ",\"clientId\":" + RemoteQueue.Quote(RemoteQueue.ClientId) + ",\"machineId\":" + RemoteQueue.Quote(MachineId()) + "}";
            try
            {
                string resp = Net.Request("POST", baseUrl + "/api/star/check", "application/json", payload, null, 30000, out status, true);
                Dictionary<string, object> o = Net.ParseJson(resp);
                if (o == null) { error = "net_bad_response_" + status; return null; }
                return o;
            }
            catch (Exception ex)
            {
                error = "net_failed:" + ex.Message;
                return null;
            }
        }

        // 用一次性教程授权换取三版教程 JSON（POST /api/tutorial {token, machineId}）。
        public static Dictionary<string, object> FetchTutorial(string token, out string error)
        {
            error = "";
            string baseUrl = RemoteQueue.BaseUrl;
            if (string.IsNullOrEmpty(baseUrl)) { error = "net_no_queue_base"; return null; }
            int status = 0;
            string payload = "{\"token\":" + RemoteQueue.Quote(token ?? "") + ",\"machineId\":" + RemoteQueue.Quote(MachineId()) + "}";
            try
            {
                string resp = Net.Request("POST", baseUrl + "/api/tutorial", "application/json", payload, null, 30000, out status, true);
                Dictionary<string, object> o = Net.ParseJson(resp);
                if (o == null) { error = "net_bad_response_" + status; return null; }
                return o;
            }
            catch (Exception ex)
            {
                error = "net_failed:" + ex.Message;
                return null;
            }
        }

        public static string RepoUrl(string repo)
        {
            return "https://github.com/" + repo;
        }
    }

}
