using System;
using System.IO;
using System.Threading;

namespace DshLauncher
{
    // resources\app.asar 与 resources\app 的关系：
    // Electron 启动时优先加载 app.asar 归档；把归档临时改名，它就会退回加载解包目录 app\。
    // 线程安全无关，只在启动流程里被串行调用。
    // 设计底线只有一条：任何一步失败都必须回到原样 —— 归档还在就照旧用归档启动，
    // 绝不因为接管失败把 DSH 挡在门外。
    internal static class Takeover
    {
        const string ArchiveName = "app.asar";
        const string AppDirName = "app";

        // launcher.ini: asar_takeover=1（默认开）/ 0 关
        public static bool Enabled
        {
            get
            {
                string v = null;
                try { v = Ini.Get("asar_takeover", "1"); } catch { }
                if (v == null || v.Length == 0) return true;
                v = v.Trim().ToLowerInvariant();
                return !(v == "0" || v == "off" || v == "no" || v == "false");
            }
        }

        // 从 DSH 的 exe 路径向上找 resources（最多 4 层，覆盖资源目录被挪过的情形）
        public static string ResourcesOf(string dshExe)
        {
            try
            {
                if (dshExe == null || dshExe.Length == 0) return null;
                string dir = Path.GetDirectoryName(dshExe);
                for (int i = 0; i < 4 && dir != null; i++)
                {
                    string res = Path.Combine(dir, "resources");
                    if (Directory.Exists(res))
                    {
                        bool hasArch = File.Exists(Path.Combine(res, ArchiveName));
                        bool hasApp = LooksLikeAppDir(Path.Combine(res, AppDirName));
                        if (hasArch || hasApp) return res;
                    }
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch { }
            return null;
        }

        // 解包目录"能用"的判据：package.json 与 lib\main.js 都在。
        // 只要缺一个就不接管 —— 半份 app 目录比归档更糟。
        static bool LooksLikeAppDir(string appDir)
        {
            try
            {
                return Directory.Exists(appDir)
                    && File.Exists(Path.Combine(appDir, "package.json"))
                    && File.Exists(Path.Combine(appDir, "lib", "main.js"));
            }
            catch { return false; }
        }

        // 返回值 = 改名后的完整路径（供回退用），null = 本轮没改（照旧用归档）
        public static string TakeOver(string dshExe)
        {
            if (!Enabled)
            {
                Log.W("launcher.ini 里 asar_takeover=0，本轮不改 app.asar", Log.KindDim);
                return null;
            }

            string res = ResourcesOf(dshExe);
            if (res == null)
            {
                Log.W("没在 DSH 目录里找到 resources，跳过接管（照旧用归档）", Log.KindDim);
                return null;
            }

            string archive = Path.Combine(res, ArchiveName);
            string appDir = Path.Combine(res, AppDirName);

            if (!File.Exists(archive))
            {
                Log.W("resources\\app.asar 不存在（已处于解包目录模式），无需接管", Log.KindDim);
                return null;
            }
            if (!LooksLikeAppDir(appDir))
            {
                Log.W("resources\\app 解包目录不完整（缺 package.json 或 lib\\main.js），不接管 —— 继续用归档", Log.KindBad);
                return null;
            }

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string target = Path.Combine(res, ArchiveName + ".disabled-" + stamp);
            for (int n = 2; File.Exists(target) && n < 100; n++)
                target = Path.Combine(res, ArchiveName + ".disabled-" + stamp + "-" + n);

            // 刚退出的旧进程 / 杀软可能短暂占着归档，重试几次再放弃
            Exception last = null;
            for (int i = 0; i < 6; i++)
            {
                try { File.Move(archive, target); last = null; break; }
                catch (Exception ex) { last = ex; Thread.Sleep(300); }
            }
            if (last != null)
            {
                Log.W("app.asar 改名失败（" + last.GetType().Name + " " + last.Message + "），本轮继续用归档", Log.KindBad);
                return null;
            }

            Log.W("已接管：app.asar → " + Path.GetFileName(target) + "，本轮从解包目录 app\\ 启动", Log.KindGood);
            return target;
        }

        // 秒退时回退：把归档改回原名，下一个进程照旧从归档启动
        public static void RollBack(string movedTo)
        {
            if (movedTo == null) return;
            try
            {
                string res = Path.GetDirectoryName(movedTo);
                string archive = Path.Combine(res, ArchiveName);
                if (!File.Exists(movedTo)) { Log.W("回退跳过：改名后的归档已经不在了", Log.KindDim); return; }
                if (File.Exists(archive)) { Log.W("回退跳过：app.asar 已经在了", Log.KindDim); return; }
                File.Move(movedTo, archive);
                Log.W("已回退：把 " + Path.GetFileName(movedTo) + " 改回 app.asar", Log.KindGood);
            }
            catch (Exception ex)
            {
                Log.W("回退失败（" + ex.Message + "）：归档仍停在被改名的位置，手动改回 app.asar 即可", Log.KindBad);
            }
        }

// 解包目录的 package.json 版本 vs 归档的版本：不一致时提醒，但**不阻止接管**。
        // v5.7.0 的用途就是让用户优先跑打过补丁的 app\ 目录，所以这里只报事实。
        static string AppVersionNote(string appDir)
        {
            try
            {
                string pkg = Path.Combine(appDir, "package.json");
                if (!File.Exists(pkg)) return "";
                string raw = File.ReadAllText(pkg);
                // 不引 JSON 库，取第一个 "version" 字段的值就够了
                int k = raw.IndexOf("\"version\"", StringComparison.Ordinal);
                if (k < 0) return "";
                int c = raw.IndexOf(':', k);
                if (c < 0) return "";
                int q1 = raw.IndexOf('"', c + 1);
                if (q1 < 0) return "";
                int q2 = raw.IndexOf('"', q1 + 1);
                if (q2 < 0) return "";
                string ver = raw.Substring(q1 + 1, q2 - q1 - 1).Trim();
                if (ver.Length == 0) return "";
                return "；解包目录版本 " + ver + "（接管后跑的是这份代码）";
            }
            catch { return ""; }
        }

        // 只报事实，供环境自检用；不改任何东西
        public static string Describe(string dshExe)
        {
            try
            {
                string res = ResourcesOf(dshExe);
                if (res == null) return "没找到 resources 目录（不做接管，照旧用归档）";

                string archive = Path.Combine(res, ArchiveName);
                string appDir = Path.Combine(res, AppDirName);
                bool hasArch = File.Exists(archive);
                bool appOk = LooksLikeAppDir(appDir);

                string disabled = "无";
                try
                {
                    string[] hits = Directory.GetFiles(res, ArchiveName + ".disabled-*");
                    if (hits.Length > 0)
                    {
                        Array.Sort(hits, StringComparer.OrdinalIgnoreCase);
                        disabled = Path.GetFileName(hits[hits.Length - 1]);
                        if (hits.Length > 1) disabled += "（另有 " + (hits.Length - 1) + " 个历史改名）";
                    }
                }
                catch { }

                if (!hasArch)
                {
                    if (appOk) return "app\\ 解包目录可用，app.asar 已改名（最近：" + disabled + "）→ 从解包目录启动";
                    return "app.asar 与解包目录同时不可用，DSH 可能起不来";
                }
                if (appOk) return "app.asar 仍在（优先加载它）+ 解包目录完整；接管开关=" + (Enabled ? "开，下次点启动会改掉归档名" : "关") + AppVersionNote(Path.Combine(res, AppDirName));
                return "app.asar 仍在，解包目录不完整（不接管，照旧用归档）";
            }
            catch (Exception ex) { return "读取失败：" + ex.Message; }
        }
    }
}
