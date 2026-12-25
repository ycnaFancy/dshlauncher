using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace DshLauncher
{
    // ---------------- 极简 JSON（够解析更新清单，且能按 Python 的规范重排成签名用的字节） ----------------
    internal enum JKind { Null, Bool, Num, Str, Arr, Obj }

    internal sealed class JNode
    {
        public JKind Kind;
        public bool B;
        public string S;          // Str 的值 / Num 的原文
        public List<JNode> A;     // Arr
        public List<KeyValuePair<string, JNode>> O;   // Obj，保持插入顺序

        public static JNode NewObj() { return new JNode { Kind = JKind.Obj, O = new List<KeyValuePair<string, JNode>>() }; }
        public static JNode NewArr() { return new JNode { Kind = JKind.Arr, A = new List<JNode>() }; }

        public JNode this[string k]
        {
            get
            {
                if (Kind != JKind.Obj) return null;
                for (int i = 0; i < O.Count; i++) if (O[i].Key == k) return O[i].Value;
                return null;
            }
        }
        public string AsStr(string def)
        {
            return (Kind == JKind.Str) ? S : def;
        }
        public long AsLong(long def)
        {
            if (Kind != JKind.Num) return def;
            long v;
            if (long.TryParse(S, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
            double d;
            if (double.TryParse(S, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return (long)d;
            return def;
        }
        public List<string> AsStrList()
        {
            var r = new List<string>();
            if (Kind != JKind.Arr) return r;
            foreach (var n in A) if (n.Kind == JKind.Str) r.Add(n.S);
            return r;
        }
    }

    internal static class J
    {
        // 解析。失败抛 FormatException。
        public static JNode Parse(string text)
        {
            int i = 0;
            JNode n = Value(text, ref i);
            Ws(text, ref i);
            if (i != text.Length) throw new FormatException("JSON 尾部有多余内容");
            return n;
        }

        static void Ws(string s, ref int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\r') { i++; continue; }
                break;
            }
        }

        static JNode Value(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON 提前结束");
            char c = s[i];
            if (c == '{') return Obj(s, ref i);
            if (c == '[') return Arr(s, ref i);
            if (c == '"') return new JNode { Kind = JKind.Str, S = Str(s, ref i) };
            if (c == 't') { Lit(s, ref i, "true"); return new JNode { Kind = JKind.Bool, B = true }; }
            if (c == 'f') { Lit(s, ref i, "false"); return new JNode { Kind = JKind.Bool, B = false }; }
            if (c == 'n') { Lit(s, ref i, "null"); return new JNode { Kind = JKind.Null }; }
            return Num(s, ref i);
        }

        static void Lit(string s, ref int i, string lit)
        {
            if (i + lit.Length > s.Length || string.CompareOrdinal(s, i, lit, 0, lit.Length) != 0)
                throw new FormatException("非法字面量");
            i += lit.Length;
        }

        static JNode Num(string s, ref int i)
        {
            int st = i;
            if (i < s.Length && (s[i] == '-' || s[i] == '+')) i++;
            while (i < s.Length && ((s[i] >= '0' && s[i] <= '9') || s[i] == '.' || s[i] == 'e' || s[i] == 'E' || s[i] == '-' || s[i] == '+')) i++;
            if (i == st) throw new FormatException("非法数字");
            return new JNode { Kind = JKind.Num, S = s.Substring(st, i - st) };
        }

        static JNode Arr(string s, ref int i)
        {
            var n = JNode.NewArr();
            i++;   // [
            Ws(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return n; }
            while (true)
            {
                n.A.Add(Value(s, ref i));
                Ws(s, ref i);
                if (i >= s.Length) throw new FormatException("数组没有闭合");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; return n; }
                throw new FormatException("数组分隔符不对");
            }
        }

        static JNode Obj(string s, ref int i)
        {
            var n = JNode.NewObj();
            i++;   // {
            Ws(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return n; }
            while (true)
            {
                Ws(s, ref i);
                if (i >= s.Length || s[i] != '"') throw new FormatException("对象键必须是字符串");
                string k = Str(s, ref i);
                Ws(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("缺少冒号");
                i++;
                n.O.Add(new KeyValuePair<string, JNode>(k, Value(s, ref i)));
                Ws(s, ref i);
                if (i >= s.Length) throw new FormatException("对象没有闭合");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; return n; }
                throw new FormatException("对象分隔符不对");
            }
        }

        static string Str(string s, ref int i)
        {
            if (s[i] != '"') throw new FormatException("字符串必须以引号开头");
            i++;
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) throw new FormatException("字符串没有闭合");
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) throw new FormatException("转义不完整");
                char e = s[i++];
                if (e == '"') sb.Append('"');
                else if (e == '\\') sb.Append('\\');
                else if (e == '/') sb.Append('/');
                else if (e == 'b') sb.Append('\b');
                else if (e == 'f') sb.Append('\f');
                else if (e == 'n') sb.Append('\n');
                else if (e == 'r') sb.Append('\r');
                else if (e == 't') sb.Append('\t');
                else if (e == 'u')
                {
                    if (i + 4 > s.Length) throw new FormatException("\\u 不完整");
                    sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                    i += 4;
                }
                else throw new FormatException("未知转义 \\" + e);
            }
        }

        // ---- 规范序列化：必须和 _tools/sign_manifest.py 的 json.dumps(sort_keys=True,
        //      ensure_ascii=False, separators=(",",":")) 逐字节一致。----
        public static string Canonical(JNode n)
        {
            var sb = new StringBuilder(1024);
            WriteCanonical(n, sb);
            return sb.ToString();
        }

        static void WriteCanonical(JNode n, StringBuilder sb)
        {
            switch (n.Kind)
            {
                case JKind.Null: sb.Append("null"); break;
                case JKind.Bool: sb.Append(n.B ? "true" : "false"); break;
                case JKind.Num: sb.Append(NumText(n.S)); break;
                case JKind.Str: Quote(n.S, sb); break;
                case JKind.Arr:
                    sb.Append('[');
                    for (int i = 0; i < n.A.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        WriteCanonical(n.A[i], sb);
                    }
                    sb.Append(']');
                    break;
                case JKind.Obj:
                    var keys = new List<string>();
                    var map = new Dictionary<string, JNode>(StringComparer.Ordinal);
                    foreach (var kv in n.O) { if (!map.ContainsKey(kv.Key)) keys.Add(kv.Key); map[kv.Key] = kv.Value; }
                    keys.Sort(StringComparer.Ordinal);
                    sb.Append('{');
                    for (int i = 0; i < keys.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        Quote(keys[i], sb);
                        sb.Append(':');
                        WriteCanonical(map[keys[i]], sb);
                    }
                    sb.Append('}');
                    break;
            }
        }

        // 整数原样输出（Python 对 int 就是这样）；小数按可回读的最短形式输出
        static string NumText(string raw)
        {
            if (raw.Length == 0) return "0";
            bool integer = true;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (i == 0 && (c == '-' || c == '+')) continue;
                if (c < '0' || c > '9') { integer = false; break; }
            }
            if (integer)
            {
                long v;
                if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
                    return v.ToString(CultureInfo.InvariantCulture);
            }
            double d;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                return d.ToString("R", CultureInfo.InvariantCulture);
            return raw;
        }

        static void Quote(string s, StringBuilder sb)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);      // ensure_ascii=False：非 ASCII 原样输出
                        break;
                }
            }
            sb.Append('"');
        }
    }

    // ---------------- 更新检查 ----------------
    internal sealed class UpdateInfo
    {
        public string AppKey;
        public string Version;
        public string Url;
        public string Sha256;
        public long Size;
        public List<string> Notes = new List<string>();
        public bool Mandatory;
        public string Published;
    }

    internal static class Updater
    {
        // 三个清单地址（app 字段与文件名一一对应）：
        //   dshlauncher-pure.json      -> app="dshlauncher-pure"      -> 纯净版安装包
        //   dshlauncher-tutorial.json  -> app="dshlauncher-tutorial"  -> 教程版安装包
        //   dshlauncher.json          -> app="dshlauncher"            -> 老版客户端（<=v5.9.35）默认入口，指向教程版
        public const string AppPure = "dshlauncher-pure";
        public const string AppTutorial = "dshlauncher-tutorial";
        public const string AppLegacy = "dshlauncher";

        // 当前正在运行的程序种类：pure / tutorial / admin
        public static string CurrentKind = "";
        // 本次「检查更新」要拉取的目标清单 app key（未 ResolveEdition 前为空，首次访问会自动解析）
        static string targetKey = "";
        public static string TargetKey
        {
            get { if (string.IsNullOrEmpty(targetKey)) ResolveEdition(); return targetKey; }
        }

        // v5.9.38：按「当前程序实际是什么版本」决定更新成什么版本。
        // - 纯净版 -> 永远更新纯净版（写 edition=pure 持久化，防止被换成教程版或误判）
        // - 教程版 / 管理版 -> 默认更新教程版（管理版带本机管理 Token，不跨机分发带 Token 的构建）
        // - launcher.ini 里手动写 edition=pure 或 edition=tutorial 可显式指定（跨版本覆盖后也会写入这一项）。
        public static void ResolveEdition()
        {
            string iniKind = "";
            try { iniKind = (Ini.Get("edition", "") ?? "").Trim().ToLowerInvariant(); } catch { }

            bool compiledPure = false;
#if PURE_BUILD
            compiledPure = true;
#endif
            bool compiledAdmin = false;
#if ADMIN_BUILD
            compiledAdmin = true;
#endif

            string kind;
            if (iniKind == "pure" || iniKind == "tutorial")
            {
                kind = iniKind;
            }
            else if (compiledAdmin)
            {
                kind = "admin";
            }
            else
            {
                kind = compiledPure ? "pure" : "tutorial";
            }
            CurrentKind = kind;
            targetKey = (kind == "pure") ? AppPure : AppTutorial;
        }

        public static string EditionLabel(string key)
        {
            if (key == AppPure || key == "pure") return "纯净版";
            return "教程版";
        }

        public static string CurrentEditionLabel()
        {
            ResolveEdition();
            if (CurrentKind == "pure") return "纯净版";
            if (CurrentKind == "admin") return "教程版（本机管理构建）";
            return "教程版";
        }

        public static string KindFromAppKey(string key)
        {
            return key == AppPure ? "pure" : "tutorial";
        }

        // 覆盖安装前调用：把目标版本身份写进 launcher.ini，新进程重启后据此识别自己。
        public static void PersistInstalledKind(string kind)
        {
            try { Ini.Set("edition", kind == "pure" ? "pure" : "tutorial"); }
            catch { }
        }

        // 更新源地址不在源码里，由 build.bat 注入：优先环境变量 DSH_UPDATE_BASE（生成临时 cs，
        // 编完即删），其次 src\BuildConfig.local.cs（本机发布专用，已 gitignore），
        // 都没有则回落 src\BuildConfig.template.cs（UpdateBase 为空）。
        // 仓库里不含任何真实地址，也不含 IP。运行时还可用 launcher.ini 的 update_url= 覆盖。
        public static string UpdateBase { get { return BuildConfig.UpdateBase; } }

        // launcher.ini 的 update_url 优先（自建镜像 / 内网 / fork 改自己服务器，
        // 都不必重编译）。留空则用编译期注入的默认更新源。
        public static string ManifestUrl
        {
            get
            {
                List<string> u = ManifestUrls();
                return u.Count > 0 ? u[0] : "";
            }
        }

        // 清单地址的候选列表，按顺序尝试。
        //
        // 之所以要有多个：sslip.io / nip.io 这类「把 IPv4 编进域名」的服务，NS 在境外，
        // 国内 DNS 会偶发解析不到（同一域名本机 6 轮 x 5 个解析器全绿，但用户侧仍报过
        // 「连不上更新服务器」）。这两个服务的主机名逐字符就是一个点分 IP，所以可以按
        // 规则直接还原成 IP 直连，源码里不需要写死任何地址。
        public static List<string> ManifestUrls() { return ManifestUrls(TargetKey); }

        public static List<string> ManifestUrls(string appKey)
        {
            var list = new List<string>();
            string o = "";
            try { o = Ini.Get("update_url", ""); } catch { }
            o = (o ?? "").Trim();
            if (o.Length > 0)
            {
                // 用户显式指定了地址：只走它，不做任何改写。
                list.Add(o.TrimEnd('/') + "/updates/" + appKey + ".json");
                return list;
            }
            string b = (UpdateBase ?? "").Trim();
            if (b.Length == 0 || b.IndexOf("NOT_SET", StringComparison.OrdinalIgnoreCase) >= 0) return list;
            return AltUrls(b.TrimEnd('/') + "/updates/" + appKey + ".json");
        }

        // 原地址 + 可能的 IP 直连后备（顺序即优先级，已去重）
        static List<string> AltUrls(string url)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(url)) return list;
            list.Add(url);
            try
            {
                Uri u = new Uri(url);
                string alt = DashIp(u.Host);
                if (alt != null && alt.Length > 0 && !string.Equals(alt, u.Host, StringComparison.OrdinalIgnoreCase))
                {
                    var ub = new UriBuilder(u);
                    ub.Host = alt;
                    string t = ub.Uri.ToString();
                    if (!list.Contains(t)) list.Add(t);
                }
            }
            catch { }
            return list;
        }

        // a-b-c-d.sslip.io / a-b-c-d.nip.io -> a.b.c.d；其余一律返回 null。
        // 只按服务自身的命名规则换算，不含任何具体地址。
        static string DashIp(string host)
        {
            if (string.IsNullOrEmpty(host)) return null;
            int dot = host.IndexOf('.');
            if (dot <= 0) return null;
            string head = host.Substring(0, dot);
            string tailPart = host.Substring(dot + 1).ToLowerInvariant();
            if (tailPart != "sslip.io" && tailPart != "nip.io") return null;
            string[] p = head.Split('-');
            if (p.Length != 4) return null;
            var sb = new StringBuilder(15);
            for (int i = 0; i < 4; i++)
            {
                int v;
                if (!int.TryParse(p[i], NumberStyles.None, CultureInfo.InvariantCulture, out v)) return null;
                if (v < 0 || v > 255) return null;
                if (i > 0) sb.Append('.');
                sb.Append(v.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        static string HostOf(string url)
        {
            try { return new Uri(url).Host; } catch { return url; }
        }

        // DNS 解析失败要单独认出来：它跟「服务器没开 / 网络不通」不是一回事，
        // 提示混在一起用户就会去查防火墙。
        static bool IsDns(Exception ex)
        {
            WebException w = ex as WebException;
            if (w != null && (w.Status == WebExceptionStatus.NameResolutionFailure
                || w.Status == WebExceptionStatus.ProxyNameResolutionFailure)) return true;
            System.Net.Sockets.SocketException so = ex.InnerException as System.Net.Sockets.SocketException;
            if (so != null)
            {
                return so.SocketErrorCode == System.Net.Sockets.SocketError.HostNotFound
                    || so.SocketErrorCode == System.Net.Sockets.SocketError.NoData;
            }
            return false;
        }
        public const string UA = "update-check/1";
        public const int CheckTimeoutMs = 8000;

        // RSA-2048 公钥（2026-12-18 轮换；新私钥只保存在发布服务器，不入库）
        // 换密钥 = 老客户端（v5.9.19 及以前）不认新清单，需要手动下载一次 v5.9.20；
        // 之后自动更新重新以此公钥为准。
        const string N_HEX =
            "91924c8b3bfbd775c4fa5724dc318ffb2083e08aa08888296e3673d7c9244d75" +
            "55b8644f7e4d826e495895f3e83ee56ce1a861a45d2c2139fc154a16a7c77f44" +
            "ecb80b9e5da7f9f6dfd7a6235662b8bf4bac0664a29a35419b1ac83152ae9941" +
            "91e942c36b4e97f7a0e0e5e6fa8d6521a4b762d7e186047e17f320f3cc5ef218" +
            "77f6c5e40d8f4eb67e330e246d04a0edc8b0195aef07d1c6b204bd335e9e046f" +
            "bbc5989bb2d4dbdbd2261f6e2dd6cb6e4cf7292618a93bdc765aed36242ca8b6" +
            "52b9a921afb67c7bc2954ca9b760263e209cca20959588021b49c6d3081e264e" +
            "dfc34529068a9459c442710a873dc95c8b856aebd6f04d4cb82653b93166b471";
        const int E = 65537;
        static readonly byte[] DigestPrefix = {
            0x30,0x31,0x30,0x0d,0x06,0x09,0x60,0x86,0x48,0x01,0x65,0x03,0x04,0x02,0x01,0x05,0x00,0x04,0x20 };

        // 最近一次检查的结论：
        //   newer=有新版本 / same=已是最新 / net=请求发不出去 / json=返回不是合法 JSON
        //   app=清单是别人的 / sig=签名验不过
        public static string Status = null;
        public static string Detail = "";
        public static UpdateInfo Info = null;

        // 这一次清单是从哪个地址拿到的（走备用地址时用于日志与提示）
        public static string Via = "";

        // ---------------- 签名 ----------------
        static byte[] Hex(string hex)
        {
            var b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }

        // 大端字节 -> BigInteger（4.0 的构造函数按小端补码解释，所以要先补 0 再反转）
        static BigInteger Big(byte[] be)
        {
            var le = new byte[be.Length + 1];
            for (int i = 0; i < be.Length; i++) le[i] = be[be.Length - 1 - i];
            le[be.Length] = 0;
            return new BigInteger(le);
        }

        static byte[] BigToFixed(BigInteger v, int len)
        {
            byte[] le = v.ToByteArray();          // 小端补码
            var be = new byte[len];
            for (int i = 0; i < len && i < le.Length; i++) be[len - 1 - i] = le[i];
            return be;
        }

        // 验签：PKCS#1 v1.5 + SHA-256，和 update_check.py 的 verify_manifest 同一套判定
        public static bool Verify(JNode manifest)
        {
            try
            {
                JNode sigNode = manifest["sig"];
                if (sigNode == null || sigNode.Kind != JKind.Str) return false;
                byte[] sig = Convert.FromBase64String(sigNode.S);
                BigInteger n = Big(Hex(N_HEX));
                int k = Hex(N_HEX).Length;      // RSA-2048 -> 256 字节
                if (sig.Length != k) return false;
                BigInteger m = BigInteger.ModPow(Big(sig), new BigInteger(E), n);
                byte[] got = BigToFixed(m, k);

                string canon = J.Canonical(Without(manifest, "sig"));
                byte[] digest = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(canon));
                var want = new byte[k];
                want[0] = 0x00; want[1] = 0x01;
                int pad = k - 3 - DigestPrefix.Length - digest.Length;
                if (pad < 8) return false;
                int p = 2;
                for (int i = 0; i < pad; i++) want[p++] = 0xFF;
                want[p++] = 0x00;
                Buffer.BlockCopy(DigestPrefix, 0, want, p, DigestPrefix.Length);
                p += DigestPrefix.Length;
                Buffer.BlockCopy(digest, 0, want, p, digest.Length);

                if (got.Length != want.Length) return false;
                int diff = 0;
                for (int i = 0; i < got.Length; i++) diff |= got[i] ^ want[i];
                return diff == 0;
            }
            catch { return false; }
        }

        static JNode Without(JNode obj, string skip)
        {
            var r = JNode.NewObj();
            if (obj == null || obj.Kind != JKind.Obj) return r;
            foreach (var kv in obj.O) if (kv.Key != skip) r.O.Add(kv);
            return r;
        }

        // ---------------- 版本 ----------------
        public static string[] VTuple(string v)
        {
            string s = (v ?? "").Trim().ToLowerInvariant().TrimStart('v');
            int dash = s.IndexOf('-');
            if (dash >= 0) s = s.Substring(0, dash);
            var parts = s.Split(new[] { '.', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var outp = new List<string>();
            foreach (string part in parts)
            {
                int j = 0;
                while (j < part.Length && part[j] >= '0' && part[j] <= '9') j++;
                outp.Add(j > 0 ? part.Substring(0, j) : "0");
            }
            while (outp.Count < 3) outp.Add("0");
            return outp.Count > 4 ? outp.GetRange(0, 4).ToArray() : outp.ToArray();
        }

        public static int CompareVersion(string a, string b)
        {
            string[] x = VTuple(a), y = VTuple(b);
            int len = Math.Max(x.Length, y.Length);
            for (int i = 0; i < len; i++)
            {
                BigInt hx = BigInt.Parse(i < x.Length ? x[i] : "0");
                BigInt hy = BigInt.Parse(i < y.Length ? y[i] : "0");
                int c = hx.CompareTo(hy);
                if (c != 0) return c;
            }
            return 0;
        }

        // ---------------- 检查 ----------------
        // 更新源没配好（占位符 / 空）就不发请求：直接报 config，
        // 免得用户看到一句「连不上更新服务器」去查网络。
        public static bool Configured()
        {
            // 先看有没有可用候选：launcher.ini 的 update_url 也算数。
            // 旧实现只看编译期注入的 UpdateBase，于是「设置了 update_url 却没重编译」的
            // 用户会被判成未配置，连请求都不发。
            List<string> urls = ManifestUrls();
            if (urls.Count == 0) return false;
            string u = urls[0];
            return u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || u.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        public static UpdateInfo Check()
        {
            ResolveEdition();
            string wantApp = TargetKey;
            Status = null; Detail = ""; Info = null;
            List<string> cands = ManifestUrls(wantApp);
            if (!Configured())
            {
                Status = "config";
                Detail = "未配置更新源：在 launcher.ini 里加 update_url=你的地址，或用 DSH_UPDATE_BASE 环境变量重新构建";
                return null;
            }
            if (cands.Count == 0)
            {
                Status = "config";
                Detail = "未配置更新源：在 launcher.ini 里加 update_url=你的地址，或用 DSH_UPDATE_BASE 环境变量重新构建";
                return null;
            }
            string raw = null;
            string used = null;
            Exception last = null;
            bool anyDns = false;
            foreach (string cand in cands)
            {
                try
                {
                    raw = GetText(cand, CheckTimeoutMs);
                    used = cand;
                    last = null;
                    break;
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (IsDns(ex)) anyDns = true;
                }
            }
            if (last != null || raw == null)
            {
                Status = "net";
                string hosts = "";
                for (int i = 0; i < cands.Count; i++)
                {
                    if (i > 0) hosts += " / ";
                    hosts += HostOf(cands[i]);
                }
                if (anyDns)
                {
                    Detail = "连不上更新服务器：域名解析失败（" + hosts + "），已试过 " + cands.Count
                        + " 个地址，包括直连 IP。请检查 DNS 或稍后再试（" + Short(last) + "）";
                }
                else
                {
                    Detail = "连不上更新服务器（" + hosts + "，已试过 " + cands.Count + " 个地址）："
                        + (last == null ? "未知原因" : Short(last));
                    if (cands.Count == 1)
                        Detail += "。可在 launcher.ini 里加 update_url=你的镜像地址换源";
                }
                return null;
            }
            Via = used;
            JNode manifest;
            try
            {
                manifest = J.Parse(raw);
            }
            catch (Exception ex)
            {
                Status = "json";
                Detail = "更新清单不是合法 JSON（可能被网关或热点登录页改写了：" + Short(ex) + "）";
                return null;
            }
            if (manifest == null || manifest.Kind != JKind.Obj)
            {
                Status = "json";
                Detail = "更新清单格式不对（顶层不是对象）";
                return null;
            }
            JNode appNode = manifest["app"];
            string app = appNode == null ? null : appNode.AsStr(null);
            if (app != wantApp)
            {
                Status = "app";
                Detail = "拿到的是别的版本的清单（期望 app=" + wantApp + "，实际 app=" + (app ?? "null") + "）";
                return null;
            }
            if (!Verify(manifest))
            {
                Status = "sig";
                Detail = "清单签名校验不通过，已按「没有更新」处理";
                return null;
            }
            JNode verNode = manifest["version"];
            string ver = verNode == null ? "0" : verNode.AsStr("0");
            if (CompareVersion(ver, Cfg.Ver) <= 0)
            {
                Status = "same";
                Detail = "已是最新版本（" + Cfg.Ver + "）";
                return null;
            }
            Status = "newer";
            Detail = "发现新版本 " + ver + "（当前 " + Cfg.Ver + "）";
            var info = new UpdateInfo();
            info.AppKey = wantApp;
            info.Version = ver;
            JNode u = manifest["url"]; info.Url = u == null ? "" : u.AsStr("");
            JNode sh = manifest["sha256"]; info.Sha256 = sh == null ? "" : sh.AsStr("");
            JNode sz = manifest["size"]; info.Size = sz == null ? 0 : sz.AsLong(0);
            JNode nd = manifest["notes"]; if (nd != null) info.Notes = nd.AsStrList();
            JNode pd = manifest["published"]; info.Published = pd == null ? "" : pd.AsStr("");
            JNode mnd = manifest["mandatory"]; info.Mandatory = (mnd != null && mnd.Kind == JKind.Bool && mnd.B);
            Info = info;
            return info;
        }

        static string Short(Exception ex)
        {
            string m = ex.Message;
            if (m != null && m.Length > 120) m = m.Substring(0, 120) + "…";
            return m;
        }

        // 代理策略。默认直连：HttpWebRequest 不设 Proxy 时会读系统代理设置，
        // 而用户机器上常见的「代理软件退出、系统代理项还留着」会让所有请求直接失败，
        // 报的还是「连不上更新服务器」，跟网络真不通分不开。
        // 需要走代理（例如换了境外镜像）时在 launcher.ini 写 net_proxy=system。
        static bool UseSystemProxy()
        {
            try
            {
                string v = Ini.Get("net_proxy", "direct");
                return string.Equals(v, "system", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(v, "1", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(v, "on", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static HttpWebRequest Request(string url, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = UA;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AllowAutoRedirect = true;
            if (!UseSystemProxy()) req.Proxy = null;
            return req;
        }

        static string GetText(string url, int timeoutMs)
        {
            var req = Request(url, timeoutMs);
            req.Accept = "application/json";
            req.Headers["Cache-Control"] = "no-cache";     // 清单随发版变化，别让中间层缓存住
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var st = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                var buf = new byte[8192];
                int total = 0;
                int n;
                while ((n = st.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    total += n;
                    if (total > 262144) break;
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        // ---------------- 下载 ----------------
        public static string Download(UpdateInfo info, Action<long, long> progress, Func<bool> cancel)
        {
            string path = Path.Combine(Path.GetTempPath(),
                TargetKey + "-new-" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".exe");
            var sha = SHA256.Create();
            long done = 0;
            long want = info.Size;
            try
            {
                // 下载地址同样走候选：清单里写的是域名，域名解析不通时直连 IP 取包。
                List<string> dl = AltUrls(info.Url);
                HttpWebResponse resp0 = null;
                Exception dlErr = null;
                foreach (string u in dl)
                {
                    try
                    {
                        var rq = Request(u, 30000);
                        resp0 = (HttpWebResponse)rq.GetResponse();
                        break;
                    }
                    catch (Exception e1) { dlErr = e1; }
                }
                if (resp0 == null) throw dlErr ?? new WebException("下载地址不可达");
                using (var resp = resp0)
                using (var st = resp.GetResponseStream())
                using (var f = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    if (want <= 0 && resp.ContentLength > 0) want = resp.ContentLength;
                    var buf = new byte[262144];
                    int n;
                    while ((n = st.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (cancel != null && cancel()) throw new OperationCanceledException("已取消");
                        f.Write(buf, 0, n);
                        sha.TransformBlock(buf, 0, n, buf, 0);
                        done += n;
                        if (progress != null) progress(done, want > 0 ? want : done);
                    }
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
            }
            catch
            {
                TryDelete(path);
                throw;
            }
            string got = ToHex(sha.Hash);
            string wantHash = (info.Sha256 ?? "").Trim().ToUpperInvariant();
            if (wantHash.Length > 0 && got != wantHash)
            {
                TryDelete(path);
                throw new InvalidDataException("包校验失败（sha256 不一致），可能下载不完整，请重试");
            }
            if (info.Size > 0 && done != info.Size)
            {
                TryDelete(path);
                throw new InvalidDataException("包大小不符（" + done + " ≠ " + info.Size + "），请重试");
            }
            return path;
        }

        static string ToHex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            foreach (byte x in b) sb.Append(x.ToString("X2"));
            return sb.ToString();
        }

        // ---------------- 替换 ----------------
        public static string ExePath { get { return System.Windows.Forms.Application.ExecutablePath; } }

        public static bool DirWritable(string dir)
        {
            try
            {
                string p = Path.Combine(dir, ".wtest" + Guid.NewGuid().ToString("N").Substring(0, 8));
                using (var f = new FileStream(p, FileMode.CreateNew, FileAccess.Write)) { f.WriteByte(0); }
                File.Delete(p);
                return true;
            }
            catch { return false; }
        }

        // 生成替换脚本并启动它，然后调用方应立即退出本进程（Windows 不允许覆盖运行中的 exe）
        //
        // v5.7.1 重写。旧实现的三个致命缺陷（都在实测里复现过）：
        //   ① 第二步 move 失败就 exit，旧程序留在 .old、原路径空了，start 也不执行 —— 用户看到的就是
        //      「更新完重启，程序没了」。现在任何一步失败都先把 .old 改回原名并把程序重新拉起来。
        //   ② 失败标记写成 echo 2>"file"，cmd 把 2> 当成重定向标准错误，文件根本不会生成（实测只会
        //      打出 ECHO is off.），所以 LastFail() 永远是 0、失败提示从来没出现过。改成 >"file" echo 2。
        //   ③ bat 名固定、换名窗口太短。现在 bat 名带 pid 与随机串，改名用重试循环（旧进程退出可能滞后），
        //      新包先复制到程序目录同盘的 .new，再做同目录 rename —— 不再有跨盘 move 这一失败点。
        public static void InstallAndRestart(string newPath, string targetAppKey)
        {
            string cur = ExePath;
            string dir = Path.GetDirectoryName(cur);
            if (!DirWritable(dir))
                throw new InvalidOperationException("程序目录没有写权限，请把软件放到自己可写的目录再更新");

            if (newPath == null || !File.Exists(newPath))
                throw new FileNotFoundException("下载好的新版本不见了（可能被杀毒软件隔离或临时目录被清理），请重新检查更新");

            string old = cur + ".old";
            string staged = cur + ".new";
            TryDelete(old);
            TryDelete(staged);

            // 先把新包复制到程序目录同盘，后面的 move 就只是同目录 rename，不会因为跨盘/占用失败。
            File.Copy(newPath, staged, true);
            if (new FileInfo(staged).Length != new FileInfo(newPath).Length)
            {
                TryDelete(staged);
                throw new IOException("新版本复制不完整，已中止替换（原程序未改动）");
            }

            string flagKey = string.IsNullOrEmpty(targetAppKey) ? TargetKey : targetAppKey;
            string tmp = Path.GetTempPath();
            string bat = Path.Combine(tmp, "update_" + flagKey + "_" +
                System.Diagnostics.Process.GetCurrentProcess().Id + "_" +
                Guid.NewGuid().ToString("N").Substring(0, 6) + ".bat");
            string failFlag = Path.Combine(tmp, "update_" + flagKey + ".fail");
            TryDelete(failFlag);

            // 必须用 UTF-8 写：首行 chcp 65001 之后 cmd 就按 UTF-8 解释后续所有行。
            // 写成 GBK 的话中文路径会变乱码，move 直接 0 file(s) moved（实测过）。
            var sb = new StringBuilder();
            sb.Append("@echo off\r\n");
            sb.Append("chcp 65001 >nul\r\n");
            sb.Append("setlocal enabledelayedexpansion\r\n");
            sb.Append("set CUR=").Append(cur).Append("\r\n");
            sb.Append("set OLD=").Append(old).Append("\r\n");
            sb.Append("set NEW=").Append(staged).Append("\r\n");
            sb.Append("set FLAG=").Append(failFlag).Append("\r\n");

            // 1) 等旧进程真的退出（它可能还在拆窗口/写日志），最多约 20 秒
            sb.Append("set /a n=0\r\n");
            sb.Append(":waitloop\r\n");
            sb.Append("ping 127.0.0.1 -n 2 >nul\r\n");
            sb.Append("move /y \"%CUR%\" \"%OLD%\" >nul 2>&1\r\n");
            sb.Append("if not errorlevel 1 goto swapped\r\n");
            sb.Append("set /a n+=1\r\n");
            sb.Append("if !n! lss 15 goto waitloop\r\n");
            sb.Append(">\"%FLAG%\" echo 1\r\n");
            sb.Append("exit /b 1\r\n");

            // 2) 新包就位；失败则把旧程序改回原名并重新拉起 —— 绝不让用户落到「程序没了」
            sb.Append(":swapped\r\n");
            sb.Append("move /y \"%NEW%\" \"%CUR%\" >nul 2>&1\r\n");
            sb.Append("if not errorlevel 1 goto started\r\n");
            sb.Append("move /y \"%OLD%\" \"%CUR%\" >nul 2>&1\r\n");
            sb.Append(">\"%FLAG%\" echo 2\r\n");
            sb.Append("if exist \"%CUR%\" start \"\" \"%CUR%\"\r\n");
            sb.Append("exit /b 2\r\n");

            // 3) 拉起新程序；确认它真的起来了再删 .old，起不来就把 .old 还原
            sb.Append(":started\r\n");
            sb.Append("start \"\" \"%CUR%\"\r\n");
            sb.Append("ping 127.0.0.1 -n 5 >nul\r\n");
            sb.Append("if not exist \"%CUR%\" goto restoreold\r\n");
            sb.Append("del /q \"%OLD%\" >nul 2>&1\r\n");
            sb.Append("del /q \"%~f0\" >nul 2>&1\r\n");
            sb.Append("exit /b 0\r\n");
            sb.Append(":restoreold\r\n");
            sb.Append("move /y \"%OLD%\" \"%CUR%\" >nul 2>&1\r\n");
            sb.Append(">\"%FLAG%\" echo 3\r\n");
            sb.Append("exit /b 3\r\n");
            File.WriteAllText(bat, sb.ToString(), new UTF8Encoding(false));

            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c \"" + bat + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden;
            System.Diagnostics.Process.Start(psi);
        }

        // 上一次替换卡在哪一步：0=没有失败记录，1=旧程序改名失败，2=新包就位失败
        public static int LastFail()
        {
            try
            {
                string p = Path.Combine(Path.GetTempPath(), "update_" + TargetKey + ".fail");
                if (!File.Exists(p)) return 0;
                string v = File.ReadAllText(p, Encoding.UTF8).Trim();
                int n;
                return int.TryParse(v, out n) ? n : 0;
            }
            catch { return 0; }
        }

        public static void CleanFail()
        {
            TryDelete(Path.Combine(Path.GetTempPath(), "update_" + TargetKey + ".fail"));
        }

        static void TryDelete(string p)
        {
            try { if (!string.IsNullOrEmpty(p) && File.Exists(p)) File.Delete(p); } catch { }
        }

        public static string SizeText(long b)
        {
            if (b <= 0) return "未知";
            if (b >= 1048576) return (b / 1048576.0).ToString("0.0") + " MB";
            return (b / 1024.0).ToString("0") + " KB";
        }
    }

    // 只用来比较版本号里的数字段（.NET 4.0 的 long 解析对超长段会溢出）
    internal struct BigInt : IComparable<BigInt>
    {
        public string Digits;
        public static BigInt Parse(string s)
        {
            var t = (s ?? "0").TrimStart('0');
            if (t.Length == 0) t = "0";
            return new BigInt { Digits = t };
        }
        public int CompareTo(BigInt other)
        {
            if (Digits.Length != other.Digits.Length) return Digits.Length < other.Digits.Length ? -1 : 1;
            return string.CompareOrdinal(Digits, other.Digits);
        }
    }
}
