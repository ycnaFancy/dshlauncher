using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;

namespace DshLauncher
{
    // 方案 A：启动时「杀软进程排除」层（v5.9.45 起）
    //
    // 为什么不再接管 app.asar：
    //   破甲插件（dsh-purge）只认「官方原包 / 原生 resources\app.asar」的指纹；启动器把补丁合并成
    //   单个 app.asar 后，破甲的注入条目指纹对不上 → 功能失效，而且每升一次 DSH 就得重发整合包。
    //   所以 v5.9.45 起：
    //     · 默认不接管 app.asar（Takeover.Enabled 默认 false，asar_takeover 默认 0）
    //     · 加速改由「杀软不扫 DSH 目录 / 进程」这一层承担，破甲用官方原包照常生效
    //     · 与破甲完全解耦：不改破甲源码、不动 DSH 本体、DSH 升级后不重打包
    //
    // 自动化边界（真实能力，不假装）：
    //   · Defender：用 Add-MpPreference -ExclusionPath / -ExclusionProcess 写排除。
    //     v5.9.48 起：非管理员导致写不进排除时 → 由界面弹窗问一句「是否提权」，用户点「是」才走
    //     runas 自举一次（UAC 由系统弹），写成功回写 DoneKey；用户点「否」或提权失败 → 照常启动。
    //     没装 Defender、第三方杀软拦截时 → 仍只落一行日志，不弹窗、不阻塞启动。
    //   · 第三方杀软（火绒 / 360 / 卡巴 / 迈克菲）：没有公开自动化接口 → 只给手动指引，不假装能自动完成。
    //
    // 红线：
    //   · 只改「扫描对象」（排除项），不改杀软防护本身，不写免杀代码；
    //   · 排除只影响杀软行为，不改破甲和 DSH 的任何文件；写排除失败绝不阻断启动。
    internal static class AvExclusion
    {
        const string DoneKey = "av_excl_done";

        // 最近一次 Apply 失败的原因（供调用方决定要不要弹提权窗）：
        //   ""      未失败 / 未运行
        //   "noauth" 写排除被系统拒绝——当前进程没有管理员权限
        //   "other"  非 Defender 主机 / 超时 / 脚本报错等，提权也解决不了
        public static string LastFailure = "";

        // ---- 设置读取 ----

        // launcher.ini: av_exclusion=1（默认开）/ 0 关
        public static bool Enabled
        {
            get
            {
                string v = null;
                try { v = Ini.Get("av_exclusion", "1"); } catch { }
                if (string.IsNullOrEmpty(v)) return true;
                v = v.Trim().ToLowerInvariant();
                return !(v == "0" || v == "off" || v == "no" || v == "false");
            }
        }

        // 进程排除开关：Add-MpPreference -ExclusionProcess 的路径匹配行为在 Windows 版本间有差异，
        // 如需完全关闭进程排除（只留目录 / 可执行文件路径排除），设 av_exclusion_proc=0。
        public static bool ProcessExclusion
        {
            get
            {
                string v = null;
                try { v = Ini.Get("av_exclusion_proc", "1"); } catch { }
                if (string.IsNullOrEmpty(v)) return true;
                v = v.Trim().ToLowerInvariant();
                return !(v == "0" || v == "off" || v == "no" || v == "false");
            }
        }

        // ---- 只读原包判定（启动前确认当前 app.asar 是不是官方原包） ----

        public static string ArchiveKind(string dshExe)
        {
            try
            {
                string res = Takeover.ResourcesOf(dshExe);
                if (res == null) return "未知";
                string archive = Path.Combine(res, "app.asar");
                string baseCopy = Path.Combine(res, "app.asar.launcher-base");
                if (!File.Exists(archive))
                    return Directory.Exists(Path.Combine(res, "app")) ? "解包目录" : "缺失";
                long len = new FileInfo(archive).Length;
                long baseLen = File.Exists(baseCopy) ? new FileInfo(baseCopy).Length : -1;
                if (baseLen > 0 && len == baseLen) return "官方原包";
                if (baseLen > 0 && len != baseLen)
                {
                    // 启动器已把解包目录的补丁合并进归档（带 launcher-synth 标记）：
                    // 破甲补丁就在归档里，照常生效，不再提示「会被绕过」。
                    if (File.Exists(archive + ".launcher-synth")) return "合成归档（已同步补丁）";
                    return "合成归档（启动器合并过）";
                }
                return "现有归档";
            }
            catch { return "未知"; }
        }

        public static string PlanLine(string dshExe)
        {
            string kind = ArchiveKind(dshExe);
            if (kind == "官方原包") return "原包判定：官方原包（破甲可用）";
            if (kind == "合成归档（已同步补丁）") return "原包判定：合成归档（已同步补丁，破甲照常生效）";
            if (kind == "合成归档（启动器合并过）") return "原包判定：合成归档（启动器合并过）——把 asar_takeover=0 并用官方备份还原 app.asar 即可恢复";
            if (kind == "解包目录") return "原包判定：只有解包目录（破甲可用）";
            return "原包判定：" + kind;
        }

        // ---- 主体：在启动前（第 3 步）调用一次；任何失败都只写日志，不影响启动 ----

        // 返回 true 表示「已具备排除（本次写入成功，或此前已写入同一目标）」；
        // 返回 false 表示跳过 / 不支持 / 失败（已写日志）——调用方照常启动。
        public static bool Apply(string dshExe)
        {
            LastFailure = "";
            try
            {
                if (!Enabled)
                {
                    Log.W("杀软排除层：av_exclusion=0，跳过（纯官方原包直启）", Log.KindDim);
                    return false;
                }
                Log.W(PlanLine(dshExe), Log.KindDim);
            }
            catch { }

            try
            {
                if (string.IsNullOrEmpty(dshExe)) return false;
                string self = ApplicationExecutablePath();
                string dshDir = "";
                try { dshDir = Path.GetDirectoryName(dshExe) ?? ""; } catch { }

                // 幂等：同一台机器同一组目标只写一次（排除项写在用户机器上，不需要每次启动都写）
                string tag = (dshDir + "|" + self + "|" + (ProcessExclusion ? "p" : "d")).ToLowerInvariant();
                string done = "";
                try { done = Ini.Get(DoneKey, ""); } catch { }
                if (done == tag)
                {
                    Log.W("杀软排除层：本机排除已写入（同一目标），跳过重复写入", Log.KindDim);
                    return true;
                }

                string fail = "";
                bool ok = RunDefenderExclusions(dshExe, self, dshDir, out fail);
                if (ok)
                {
                    try { Ini.Set(DoneKey, tag); } catch { }
                    Log.W("杀软排除层：已写入 Defender 排除（DSH 目录 + 进程 + 启动器自身）", Log.KindGood);
                    return true;
                }
                LastFailure = fail;   // "noauth" / "other"
                if (fail == "noauth")
                    Log.W("杀软排除层：当前不是管理员，Defender 排除写不进（可点弹窗里的「是」以管理员重试）", Log.KindDim);
                else
                    Log.W("杀软排除层：未能写入 Defender 排除（非 Defender 主机 / 第三方杀软 / 其他原因），请按 README「杀软排除」一节手动添加", Log.KindDim);
                return false;
            }
            catch { LastFailure = "other"; return false; }
        }

        // 供提权子进程（--apply-av-excl）调用：直接写排除，成功回写 DoneKey，返回是否成功。
        // 不做 Enabled/DoneKey 幂等判断——那是父进程的事；子进程是管理员，写就完了。
        public static bool ApplyElevated(string dshExe)
        {
            try
            {
                if (string.IsNullOrEmpty(dshExe)) return false;
                string self = ApplicationExecutablePath();
                string dshDir = "";
                try { dshDir = Path.GetDirectoryName(dshExe) ?? ""; } catch { }
                string fail = "";
                bool ok = RunDefenderExclusions(dshExe, self, dshDir, out fail);
                if (!ok) return false;
                string tag = (dshDir + "|" + self + "|" + (ProcessExclusion ? "p" : "d")).ToLowerInvariant();
                try { Ini.Set(DoneKey, tag); } catch { }
                return true;
            }
            catch { return false; }
        }

        // 当前进程是否管理员（提权前先判一下——已管理员还失败就不是权限问题）
        public static bool IsElevated()
        {
            try
            {
                var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                var pr = new System.Security.Principal.WindowsPrincipal(id);
                return pr.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        // 用当前 exe 以 runas 重跑一次 --apply-av-excl <dshExe>，等它退出后返回是否成功。
        // UAC 由系统弹；用户点「否」时 Win32Exception 1356，这里捕获后返回 false。
        public static bool TryElevatedApply(string dshExe)
        {
            try
            {
                string self = ApplicationExecutablePath();
                if (string.IsNullOrEmpty(self)) return false;
                string iniDir = "";
                try { iniDir = Path.GetDirectoryName(Ini.File) ?? ""; } catch { }
                var psi = new ProcessStartInfo();
                psi.FileName = self;
                psi.Arguments = "--apply-av-excl \"" + dshExe + "\"";
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                if (!string.IsNullOrEmpty(iniDir)) psi.WorkingDirectory = iniDir;
                using (var p = Process.Start(psi))
                {
                    if (p == null) return false;
                    p.WaitForExit(30000);
                }
                // 以 DoneKey 是否更新作为成功判据（子进程写的是同一个 ini）
                string done = "";
                try { done = Ini.Get(DoneKey, ""); } catch { }
                return !string.IsNullOrEmpty(done);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223 || ex.NativeErrorCode == 1356)
                    Log.W("杀软排除层：用户取消了提权（UAC），照常启动", Log.KindDim);
                else
                    Log.W("杀软排除层：提权启动失败（" + ex.Message + "），照常启动", Log.KindDim);
                return false;
            }
            catch (Exception ex)
            {
                Log.W("杀软排除层：提权重试出错（" + ex.Message + "），照常启动", Log.KindDim);
                return false;
            }
        }

        // 用 powershell.exe 子进程执行排除脚本（UTF-16LE BOM 的临时 .ps1，先写后删）。
        // 说明：本机 .NET Framework 4.x 环境没有现成的 System.Management.Automation.dll 可引用，
        // 编译期引用 PowerShell SDK 不可行；走独立进程也能让「无权限」这类失败自然失败而不影响启动器。
        static bool RunDefenderExclusions(string dshExe, string selfExe, string dshDir, out string fail)
        {
            fail = "other";
            string script = BuildScript(dshExe, selfExe, dshDir, ProcessExclusion);
            string tmp = Path.Combine(Path.GetTempPath(), "dshlauncher-av-" + Guid.NewGuid().ToString("N") + ".ps1");
            try
            {
                File.WriteAllText(tmp, script, new UnicodeEncoding(false, true));   // UTF-16LE with BOM: powershell.exe 5.1 默认读法
                var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + tmp + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return false;
                    string out1 = p.StandardOutput.ReadToEnd();
                    string err1 = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(20000))
                    {
                        try { if (!p.HasExited) p.Kill(); } catch { }
                        Log.W("杀软排除层：Defender 排除调用超时，跳过（不影响启动）", Log.KindDim);
                        return false;
                    }
                    string res = (out1 ?? "").Trim();
                    if (res.StartsWith("OK", StringComparison.OrdinalIgnoreCase)) return true;   // 必须回读确认，MISS:/ERR: 都算失败
                    if (res.StartsWith("NOAUTH", StringComparison.OrdinalIgnoreCase)) { fail = "noauth"; }
                    if (res.Length > 0) Log.W("杀软排除层结果：" + res, Log.KindDim);
                    if ((err1 ?? "").Trim().Length > 0) Log.W("杀软排除层错误：" + FirstLine(err1), Log.KindDim);
                    return false;
                }
            }
            catch (Exception ex)
            {
                Log.W("杀软排除层：调用失败（" + ex.Message + "）——不影响启动", Log.KindDim);
                return false;
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        static string FirstLine(string s)
        {
            try { int i = s.IndexOf('\n'); return (i < 0 ? s : s.Substring(0, i)).Trim(); } catch { return ""; }
        }

        // PowerShell 脚本：先读现有排除，缺哪个补哪个；对没有 Defender 的机器直接返回 NO。
        static string BuildScript(string dshExe, string selfExe, string dshDir, bool proc)
        {
            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
            sb.AppendLine("function Has($arr, $x) { if ($null -eq $arr) { return $false } return [bool]($arr | Where-Object { $_.ToString().Trim() -ieq $x }) }");
            sb.AppendLine("$r = 'NO'");
            sb.AppendLine("try {");
            sb.AppendLine("  $p = Get-MpPreference -ErrorAction Stop");
            sb.AppendLine("  if ($null -eq $p) { 'NO'; exit 0 }");
            sb.AppendLine("  if (($p.ExclusionPath | Where-Object { $_.ToString() -like '*Must be an administrator*' }) -or ($p.ExclusionProcess | Where-Object { $_.ToString() -like '*Must be an administrator*' })) { 'NOAUTH'; exit 0 }");
            sb.AppendLine("  $wantPath = @()");
            sb.AppendLine("  $wantProc = @()");
            if (!string.IsNullOrEmpty(dshDir))
            {
                string d = Esc(dshDir);
                sb.AppendLine("  $wantPath += @('" + d + "', '" + d + "\\resources')");
            }
            if (!string.IsNullOrEmpty(dshExe))
            {
                string e1 = Esc(dshExe);
                sb.AppendLine("  $wantPath += @('" + e1 + "')");
                if (proc) sb.AppendLine("  $wantProc += @('" + e1 + "')");
            }
            if (!string.IsNullOrEmpty(selfExe))
            {
                string e2 = Esc(selfExe);
                sb.AppendLine("  $wantPath += @('" + e2 + "')");
                if (proc) sb.AppendLine("  $wantProc += @('" + e2 + "')");
            }
            sb.AppendLine("  $n0 = @(); if ($p.ExclusionPath) { $n0 = @($p.ExclusionPath | ForEach-Object { $_.ToString().Trim().ToLowerInvariant() }); $n0 += @(); $n0 = @($p.ExclusionPath | ForEach-Object { $_.ToString().Trim().ToLowerInvariant() }) }");
            sb.AppendLine("  foreach ($x in $wantPath) { if (-not (Has $p.ExclusionPath $x)) { Add-MpPreference -ExclusionPath $x -ErrorAction SilentlyContinue } }");
            sb.AppendLine("  foreach ($x in $wantProc) { if (-not (Has $p.ExclusionProcess $x)) { Add-MpPreference -ExclusionProcess $x -ErrorAction SilentlyContinue } }");
            sb.AppendLine("  $q = Get-MpPreference -ErrorAction Stop");
            sb.AppendLine("  $authFail = ($q.ExclusionPath.Count -lt $p.ExclusionPath.Count) -and (@($q.ExclusionPath).Count -le 1) -and (@($q.ExclusionProcess).Count -eq 0) -and (@($wantProc).Count -gt 0)");
            sb.AppendLine("  if (@($wantProc).Count -gt 0 -and @($q.ExclusionPath).Count -le 1 -and @($q.ExclusionProcess).Count -eq 0) { $r = 'NOAUTH'; 'NOAUTH'; exit 0 }");
            sb.AppendLine("  $miss = @()");
            sb.AppendLine("  foreach ($x in $wantPath) { if (-not (Has $q.ExclusionPath $x)) { $miss += $x } }");
            sb.AppendLine("  foreach ($x in $wantProc) { if (-not (Has $q.ExclusionProcess $x)) { $miss += $x } }");
            sb.AppendLine("  if ($miss.Count -eq 0) { $r = 'OK' } else { $r = ('MISS: ' + ($miss -join '|')) }");
            sb.AppendLine("} catch { $r = ('ERR: ' + $_.Exception.Message) }");
            sb.AppendLine("$r");
            return sb.ToString();
        }
        static string Esc(string p) { return (p ?? "").Replace("'", "''"); }

        static string ApplicationExecutablePath()
        {
            try
            {
                var asm = Assembly.GetEntryAssembly();
                return asm != null ? asm.Location : "";
            }
            catch { return ""; }
        }

        // ---- 日志 / 界面可用的口径 ----
        public static string OneLine()
        {
            return "加速走「杀软进程排除」层（不接管 app.asar）：破甲官方原包照常生效，DSH 升级后无需重打包。";
        }
    }
}
