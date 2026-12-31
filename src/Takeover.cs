using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace DshLauncher
{
    // resources\app.asar 与 resources\app 的「合成归档快速启动」：
    //
    // 以前的做法（v5.7.0~v5.9.34）是把 app.asar 改名成 app.asar.disabled-*，让 Electron 退回读取 app\ 解包目录。
    // 问题：解包目录里有 2 万多个小文件，任何杀毒软件（哪怕不是 Defender，而是火绒 / 360 / 迈克菲 / 诺顿）的实时防护
    // 都会逐个打开扫描，冷启动被拖到 50~90 秒；靠「把 DSH 进程加进白名单」只对特定杀软有效，换个杀软又得重新研究规则。
    //
    // 现在的做法（v5.9.35）：
    //   把 app\ 里改过的补丁合并进单个 app.asar（保留底座里 2 万个未改文件的连续存储），
    //   Electron 启动时只顺序读一个归档文件 —— 任何杀软对「单个 240MB 文件」的扫描成本都极低。
    //   完全不依赖任何杀毒软件的白名单：不查杀软、不写排除、不弹 UAC，任何杀软下同样生效。
    //
    // 底座选择（重要）：
    //   固定用「官方未改归档」当底座，绝不用上一轮自己合成过的 app.asar 当底座，否则补丁删改和 offset 会累积错位。
    //   底座识别优先级：
    //     1) 环境变量 DSH_ASAR_BASE（测试用）或 ini 里 asar_base= 指定的路径；
    //     2) resources\ 下官方归档备份：优先 app.asar.launcher-base（我们自己存的首次底座备份），
    //        其次 app.asar.bak、app.asar.disabled-* 里「与当前 app.asar 不同或未被合成过」的最早一份；
    //     3) 若当前 resources\app.asar 本身就是官方归档（未开启过接管或首次运行），先复制一份成 app.asar.launcher-base 固定下来。
    // 并发安全：合成期间 DSH 不能在运行（DoLaunch 第 2 步已确保 n0==0 才会走到这里），原子 Move 替换 app.asar。
    internal static class Takeover
    {
        const string ArchiveName = "app.asar";
        const string AppDirName = "app";
        const string BaseCopyName = "app.asar.launcher-base";
        const string SnapName = ".asar-merge-snap.txt";

        // 闲时预合成开关：launcher.ini 的 asar_prewarm=1（默认开）/ 0 关
        public static bool PrewarmEnabled
        {
            get
            {
                string v = null;
                try { v = Ini.Get("asar_prewarm", "1"); } catch { }
                if (v == null || v.Length == 0) return true;
                v = v.Trim().ToLowerInvariant();
                return !(v == "0" || v == "off" || v == "no" || v == "false");
            }
        }

        public static string StampKeyFor(string dshExe)
        {
            string res = ResourcesOf(dshExe);
            if (res == null) return "";
            return "asar_merged_stamp_" + Math.Abs(res.ToLowerInvariant().GetHashCode()).ToString();
        }

        // launcher.ini: asar_takeover=1（默认开）/ 0 关
        public static bool Enabled
        {
            get
            {
                string v = null;
                try { v = Ini.Get("asar_takeover", "0"); } catch { }
                if (v == null || v.Length == 0) return true;
                v = v.Trim().ToLowerInvariant();
                return !(v == "0" || v == "off" || v == "no" || v == "false");
            }
        }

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
                        bool hasBase = File.Exists(Path.Combine(res, BaseCopyName));
                        if (hasArch || hasApp || hasBase) return res;
                    }
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch { }
            return null;
        }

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

        static bool SameFileBytes(string a, string b)
        {
            try
            {
                if (!File.Exists(a) || !File.Exists(b)) return false;
                if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
                return FileEquals(a, b);
            }
            catch { return false; }
        }

        static bool FileEquals(string a, string b)
        {
            using (var fa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var fb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                byte[] ba = new byte[1024 * 1024], bb = new byte[1024 * 1024];
                while (true)
                {
                    int ra = fa.Read(ba, 0, ba.Length);
                    int rb = fb.Read(bb, 0, bb.Length);
                    if (ra != rb) return false;
                    if (ra == 0) return true;
                    for (int i = 0; i < ra; i++) if (ba[i] != bb[i]) return false;
                }
            }
        }

        // 找到或建立固定底座，返回底座路径（失败返回 null 并写明原因）
        internal static string EnsureBaseArchive(string res, string currentArchive)
        {
            try
            {
                string envBase = Environment.GetEnvironmentVariable("DSH_ASAR_BASE");
                if (!string.IsNullOrEmpty(envBase) && File.Exists(envBase)) return envBase;
                string iniBase = Ini.Get("asar_base", "");
                if (!string.IsNullOrEmpty(iniBase) && File.Exists(iniBase)) return iniBase;

                string baseCopy = Path.Combine(res, BaseCopyName);
                if (File.Exists(baseCopy) && new FileInfo(baseCopy).Length > 1024 * 1024) return baseCopy;

                // 还没有固定底座：从候选里挑「最早的官方归档」
                // 注意：当前 app.asar 可能是上一轮合成出来的（体积通常略大于底座且头部文件数与 app\ 一致）。
                // 判断「是不是合成归档」：有我们的合并标记 ini 键 merged_for_archive 指向过该目录，或文件头里含
                // 我们写的特征？更可靠的办法是：优先用 app.asar.bak（用户手动备份的官方归档，从未被改名模式动过）。
                string bak = Path.Combine(res, "app.asar.bak");
                string candidate = null;
                if (File.Exists(bak) && new FileInfo(bak).Length > 1024 * 1024)
                    candidate = bak;
                else
                {
                    // 找所有 .disabled-* 里创建时间最早的（首次改名留下的就是官方原始 app.asar）
                    string[] disabled = Directory.GetFiles(res, ArchiveName + ".disabled-*");
                    if (disabled.Length > 0)
                    {
                        Array.Sort(disabled, delegate(string a, string b) { return File.GetCreationTimeUtc(a).CompareTo(File.GetCreationTimeUtc(b)); });
                        candidate = disabled[0];
                    }
                    else if (File.Exists(currentArchive) && new FileInfo(currentArchive).Length > 1024 * 1024)
                    {
                        candidate = currentArchive;
                    }
                }

                if (candidate == null) return null;

                // 把候选复制一份为固定底座（如果是当前 app.asar 本身，也要复制一份，防止后续原子替换覆盖它）
                // 若候选体积和「未合成过的 app.asar」一致，说明是官方归档；复制后校验可读头。
                string tmp = baseCopy + ".tmp-" + System.Diagnostics.Process.GetCurrentProcess().Id;
                File.Copy(candidate, tmp, true);
                // 简单校验：前 16 字节有效
                byte[] b16 = new byte[16];
                using (var fs = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.Read)) fs.Read(b16, 0, 16);
                uint sz1 = BitConverter.ToUInt32(b16, 4);
                if (BitConverter.ToUInt32(b16, 0) != 4 || sz1 < 16 || sz1 > 64 * 1024 * 1024)
                {
                    try { File.Delete(tmp); } catch { }
                    return null;
                }
                File.Move(tmp, baseCopy);
                Log.W("已固定合成底座：" + Path.GetFileName(baseCopy) + "（来源 " + Path.GetFileName(candidate) + "，只复制这一次）", Log.KindDim);
                return baseCopy;
            }
            catch (Exception ex)
            {
                Log.W("建立合成底座失败：" + ex.Message, Log.KindBad);
                return null;
            }
        }

        // 返回值：非 null 表示「本轮替换/新建过 app.asar」，若秒退或早退可传给 RollBack 恢复原归档。
        //         null 表示「本轮未改动 app.asar」（指纹一致无需重打 / 开关关闭 / 已回退官方归档启动等）。
        public static string TakeOver(string dshExe) { return TakeOver(dshExe, false); }

        // quiet=true 用于闲时预合成：后台静默执行，不打常规启动日志（结果由调用方汇报）。
        public static string TakeOver(string dshExe, bool quiet)
        {
            if (!Enabled)
            {
                Log.W("launcher.ini 里 asar_takeover=0，本轮跳过合并归档（若已有合成归档仍直接使用）", Log.KindDim);
                return null;
            }

            string res = ResourcesOf(dshExe);
            if (res == null)
            {
                if (!quiet) Log.W("没在 DSH 目录里找到 resources，跳过归档处理", Log.KindDim);
                return null;
            }

            string archive = Path.Combine(res, ArchiveName);
            string appDir = Path.Combine(res, AppDirName);
            if (!LooksLikeAppDir(appDir))
            {
                // 没有可用解包目录：只要 app.asar 在就能正常跑
                if (File.Exists(archive)) Log.W("resources\\app 解包目录不完整，直接用现有 app.asar 启动", Log.KindDim);
                else Log.W("resources\\app 与 app.asar 都不可用，DSH 可能起不来", Log.KindBad);
                return null;
            }

            // 之前改名留下的 app.asar.disabled-*：不删除（用户可能要留档），只拿最早一份当底座即可。
            string stamp = AsarArchive.ComputeAppStamp(appDir);
            string iniStampKey = "asar_merged_stamp_" + Math.Abs(res.ToLowerInvariant().GetHashCode()).ToString();
            string iniStamp = Ini.Get(iniStampKey, "");
            string prevOutStamp = iniStamp;
            // 兼容 ini 值格式 "stamp|archiveLength"：同时校验当前 app.asar 还在且大小与上次合成完一致
            if (iniStamp.IndexOf('|') >= 0) prevOutStamp = iniStamp.Substring(0, iniStamp.IndexOf('|'));

            if (!string.IsNullOrEmpty(stamp) && stamp == prevOutStamp && File.Exists(archive))
            {
                string expectedLen = iniStamp.Length > prevOutStamp.Length ? iniStamp.Substring(prevOutStamp.Length + 1) : "";
                if (expectedLen.Length == 0 || new FileInfo(archive).Length.ToString() == expectedLen)
                {
                    Log.W("合成归档已是最新（补丁指纹未变），直接启动 app.asar（跳过打包）", Log.KindGood);
                    WriteSynthMarker(res, archive);
                    return null;
                }
            }

            string baseAsar = EnsureBaseArchive(res, archive);
            if (baseAsar == null)
            {
                Log.W("找不到可用的官方底座归档，本轮跳过合并，尝试直接启动现有归档", Log.KindBad);
                return null;
            }

            string snapPath = Path.Combine(res, SnapName);
            if (!quiet) Log.W("正在把解包目录的修改合并进 app.asar（让 Electron 只读一个文件，避开杀软逐文件扫描）…", Log.KindDim);

            var r = AsarArchive.BuildToTemp(baseAsar, appDir, Path.Combine(res, ArchiveName + ".unpacked"), snapPath);
            if (!r.Ok)
            {
                Log.W("合并归档失败（" + r.Error + "），本轮改用官方底座直接启动", Log.KindBad);
                // 失败兜底：确保 archive 是一个可用官方归档副本（若当前 archive 不存在或不是底座内容，用底座替换）
                EnsureUsableArchive(res, baseAsar, archive);
                return null;
            }

            // 保存替换前的 archive（仅在「当前 archive 与底座不同且本轮第一次替换它」时备份供 RollBack 使用）
            string rollbackCopy = Path.Combine(res, ArchiveName + ".pre-merge");
            bool hadArchive = File.Exists(archive);
            bool replaced = false;
            try
            {
                if (hadArchive)
                {
                    // 若 archive 就是底座本身（同一文件或字节完全一致），回滚时直接用底座恢复即可，不用额外存 245MB
                    if (string.Equals(Path.GetFullPath(archive), Path.GetFullPath(baseAsar), StringComparison.OrdinalIgnoreCase) ||
                        SameFileBytes(archive, baseAsar))
                    {
                        try { if (File.Exists(rollbackCopy)) File.Delete(rollbackCopy); } catch { }
                    }
                    else
                    {
                        File.Copy(archive, rollbackCopy, true);
                    }
                }

                // 原子替换：AppDomain.CurrentDomain 不涉及，直接 Move 替换
                AsarArchive.ReplaceInto(r.TmpPath, archive);
                replaced = true;
                try { Ini.Set(iniStampKey, stamp + "|" + new FileInfo(archive).Length.ToString()); } catch { }
                WriteSynthMarker(res, archive);

                if (!quiet)
                    Log.W("合成完成：改动/新增 " + r.ChangedCount + " 个文件、复用底座 " + r.UnchangedCount + " 个、外部原生资源 " +
                          r.UnpackedCount + " 个（扫描 " + r.ScanMs + "ms，总耗时 " + r.ElapsedMs + "ms），现在走单归档快速启动", Log.KindGood);
                return replaced ? archive : null;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(r.TmpPath)) File.Delete(r.TmpPath); } catch { }
                Log.W("替换 app.asar 失败（" + ex.Message + "），回滚并改用原归档", Log.KindBad);
                if (replaced || !File.Exists(archive)) RollBack(hadArchive ? archive : "");
                return null;
            }
        }

        static void EnsureUsableArchive(string res, string baseAsar, string archive)
        {
            try
            {
                if (!File.Exists(archive))
                {
                    File.Copy(baseAsar, archive);
                    Log.W("已恢复 app.asar（从固定底座复制）", Log.KindGood);
                }
            }
            catch (Exception ex) { Log.W("恢复 app.asar 失败：" + ex.Message, Log.KindBad); }
        }

        // 给破甲留的标记：合成归档是从可写 app\ 目录合并出来的（不是只读密封官方包）。
        // 破甲侧认 resources\app.asar.launcher-synth 这个文件存在，就不把 app.asar 当「只读密封」挡补丁。
        // 只写一个小文本文件，不碰归档内容；RollBack 时删掉。
        const string SynthMarkerSuffix = ".launcher-synth";
        public static string SynthMarkerPath(string archivePath) { return archivePath + SynthMarkerSuffix; }
        static void WriteSynthMarker(string res, string archive)
        {
            try
            {
                string p = SynthMarkerPath(archive);
                long len = File.Exists(archive) ? new FileInfo(archive).Length : -1;
                string txt = "synthesized by dshlauncher takeover; app.asar is a merge of resources\\\\app\\\\, not a read-only sealed archive\r\n"
                    + "archive=" + Path.GetFileName(archive) + " length=" + len + "\r\n";
                File.WriteAllText(p, txt, new System.Text.UTF8Encoding(false));
            }
            catch (Exception ex) { Log.W("写 launcher-synth 标记失败：" + ex.Message, Log.KindBad); }
        }
        static void RemoveSynthMarker(string res, string archive)
        {
            try { string p = SynthMarkerPath(archive); if (File.Exists(p)) File.Delete(p); } catch { }
        }

        // 秒退/早退时回滚：恢复到本轮合并前的 app.asar（没有备份则恢复成官方底座），并把 ini 里的指纹戳清掉。
        public static void RollBack(string archivePath)
        {
            try
            {
                if (string.IsNullOrEmpty(archivePath) || !Path.IsPathRooted(archivePath)) return;
                string res = Path.GetDirectoryName(archivePath);
                if (res == null) return;
                string rollbackCopy = archivePath + ".pre-merge";
                string baseCopy = Path.Combine(res, BaseCopyName);
                // 先删掉 ini 指纹，保证下次启动重新判断
                string iniStampKey = "asar_merged_stamp_" + Math.Abs(res.ToLowerInvariant().GetHashCode()).ToString();
                try { Ini.Set(iniStampKey, ""); } catch { }

                RemoveSynthMarker(res, archivePath);
                string restoreFrom = File.Exists(rollbackCopy) ? rollbackCopy : (File.Exists(baseCopy) ? baseCopy : null);
                if (restoreFrom != null)
                {
                    // 当前 DSH 进程若已退出，可直接覆盖；被占用时先 Move 成 .rollback-old
                    for (int i = 0; i < 4; i++)
                    {
                        try
                        {
                            string old = archivePath + ".rb-old";
                            if (File.Exists(old)) File.Delete(old);
                            if (File.Exists(archivePath)) File.Move(archivePath, old);
                            File.Copy(restoreFrom, archivePath, true);
                            try { File.Delete(old); } catch { }
                            break;
                        }
                        catch { Thread.Sleep(300); }
                    }
                    if (File.Exists(rollbackCopy)) { try { File.Delete(rollbackCopy); } catch { } }
                    Log.W("已回滚合成归档，恢复为原始 app.asar", Log.KindGood);
                }
                else
                {
                    Log.W("回滚跳过：找不到底座归档备份（如 app.asar.bak），请手动把备份改名回 app.asar", Log.KindBad);
                }
            }
            catch (Exception ex)
            {
                Log.W("回滚失败（" + ex.Message + "），请手动检查 resources\\app.asar", Log.KindBad);
            }
        }

        // 只报事实，供环境自检用；不改任何东西
        public static string Describe(string dshExe)
        {
            try
            {
                string res = ResourcesOf(dshExe);
                if (res == null) return "没找到 resources 目录（不合并归档）";

                string archive = Path.Combine(res, ArchiveName);
                string appDir = Path.Combine(res, AppDirName);
                bool hasArch = File.Exists(archive);
                bool appOk = LooksLikeAppDir(appDir);
                bool hasBase = File.Exists(Path.Combine(res, BaseCopyName));
                string stampKey = "asar_merged_stamp_" + Math.Abs(res.ToLowerInvariant().GetHashCode()).ToString();
                string mergedStamp = Ini.Get(stampKey, "");
                bool isMerged = mergedStamp.Length > 0;

                int disabledCount = 0;
                try { disabledCount = Directory.GetFiles(res, ArchiveName + ".disabled-*").Length; } catch { }

                if (hasArch && appOk && Enabled)
                {
                    string curStamp = isMerged ? AsarArchive.ComputeAppStamp(appDir) : "";
                    bool fresh = isMerged && mergedStamp.StartsWith(curStamp + "|", StringComparison.Ordinal);
                    return "app.asar 就绪" + (isMerged ? (fresh ? "（已同步 app\\ 补丁，单归档快速加载）" : "（合成归档，下次启动会重新同步补丁）") : "（官方归档）")
                        + (hasBase ? "；已固定合成底座" : (File.Exists(Path.Combine(res, "app.asar.bak")) ? "；底座可用 app.asar.bak" : "；底座将取自当前 app.asar"))
                        + (disabledCount > 0 ? "；另有历史改名归档 " + disabledCount + " 个（不影响启动）" : "")
                        + AppVersionNote(appDir);
                }
                if (hasArch && appOk && !Enabled) return "app.asar 在（合成开关 asar_takeover=0 已关，直接用现有归档）" + AppVersionNote(appDir);
                if (!hasArch && appOk) return "只有解包目录 app\\、没有 app.asar，将以解包模式启动（杀软下会慢）";
                return "app.asar 与解包目录同时不可用，DSH 可能起不来";
            }
            catch (Exception ex) { return "读取失败：" + ex.Message; }
        }

        static string AppVersionNote(string appDir)
        {
            try
            {
                string pkg = Path.Combine(appDir, "package.json");
                if (!File.Exists(pkg)) return "";
                string raw = File.ReadAllText(pkg);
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
                return "；补丁目录版本 " + ver;
            }
            catch { return ""; }
        }
    }
}
