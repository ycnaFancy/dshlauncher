using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace DshLauncher
{
    // 点「启动」时顺带确保 Defender 排除到位（不是单独的功能入口）：
    //   - 进程排除：DSH 主程序、启动器自身 exe（Defender 实时检查进程 I/O 会拖慢启动）；
    //   - 路径排除：启动器自身 exe（Defender 误报隔离的往往是磁盘上的启动器文件，进程排除挡不住这个）。
    // 写排除必须管理员。主界面平时不提权：首次（或路径变化）用同一个 exe 带 --defender-exclusions
    // 提权跑一次无窗口助手，执行 Add-MpPreference 并回读验证；成功后把结果记进 launcher.ini，
    // 之后点「启动」直接跳过，不再弹 UAC。任何失败都只记日志，绝不阻断正常启动。
    internal static class DefenderExclusions
    {
        const string Mode = "--defender-exclusions";
        const string KeyState = "defender_excl_state";
        const string KeyDsh = "defender_excl_dsh";
        const string KeySelf = "defender_excl_self";

        static readonly object gate = new object();
        static string sessionKey;

        public static bool IsHelper(string[] args)
        {
            return args != null && args.Length == 4 && string.Equals(args[0], Mode, StringComparison.Ordinal);
        }

        static string Normalize(string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            try { return Path.GetFullPath(p.Trim().Trim('"')).TrimEnd('\\'); }
            catch { return p.Trim().Trim('"').TrimEnd('\\'); }
        }

        static bool SamePath(string a, string b)
        {
            string x = Normalize(a), y = Normalize(b);
            return x.Length > 0 && string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        }

        // 返回已记录的 state（ok / unavailable）；路径对不上或没有记录时返回 null。
        static string MarkerState(string dsh, string self)
        {
            string state = Ini.Get(KeyState, "");
            if (state != "ok" && state != "unavailable") return null;
            if (!SamePath(Ini.Get(KeyDsh, ""), dsh)) return null;
            if (!SamePath(Ini.Get(KeySelf, ""), self)) return null;
            return state;
        }

        static void SetMarker(string state, string dsh, string self)
        {
            // state 最后写：前两行没落盘时不会被误判成已完成。
            Ini.Set(KeyDsh, dsh);
            Ini.Set(KeySelf, self);
            Ini.Set(KeyState, state);
        }

        static void WriteFallback(string resultFile, string message)
        {
            try
            {
                File.WriteAllLines(resultFile, new string[] {
                    "status=error",
                    "message=" + (message ?? "").Replace("\r", " ").Replace("\n", " ")
                }, new UTF8Encoding(false));
            }
            catch { }
        }

        // 提权助手模式：由主界面用 Verb=runas 拉起，不建窗体，执行完即退出。
        // 返回进程退出码；正常路径的结果都写在 resultFile 里。
        public static int RunHelper(string[] args)
        {
            string resultFile = args[1];
            string dsh = args[2];
            string self = args[3];
            try
            {
                string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                    @"WindowsPowerShell\v1.0\powershell.exe");
                if (!File.Exists(ps))
                {
                    WriteFallback(resultFile, "找不到 Windows PowerShell：" + ps);
                    return 1;
                }

                var psi = new ProcessStartInfo(ps);
                psi.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " +
                    Convert.ToBase64String(Encoding.Unicode.GetBytes(Script));
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.WorkingDirectory = Path.GetTempPath();
                psi.EnvironmentVariables["DSH_DEF_RESULT"] = resultFile;
                psi.EnvironmentVariables["DSH_DEF_DSH"] = dsh;
                psi.EnvironmentVariables["DSH_DEF_SELF"] = self;

                Process p;
                try { p = Process.Start(psi); }
                catch (Exception ex)
                {
                    WriteFallback(resultFile, "无法启动 PowerShell：" + ex.Message);
                    return 1;
                }
                if (p == null)
                {
                    WriteFallback(resultFile, "Process.Start 返回空");
                    return 1;
                }
                try
                {
                    if (!p.WaitForExit(60000))
                    {
                        try { p.Kill(); } catch { }
                        WriteFallback(resultFile, "调用 Defender 接口超时");
                        return 1;
                    }
                }
                finally { try { p.Dispose(); } catch { } }

                if (!File.Exists(resultFile) || new FileInfo(resultFile).Length == 0)
                {
                    WriteFallback(resultFile, "PowerShell 未返回结果（退出码 " + SafeExitCode(p) + "）");
                    return 1;
                }
                return 0;
            }
            catch (Exception ex)
            {
                WriteFallback(resultFile, ex.GetType().Name + " " + ex.Message);
                return 1;
            }
        }

        static int SafeExitCode(Process p)
        {
            try { return p.ExitCode; } catch { return -1; }
        }

        // 主界面（未提权）调用：确保当前 DSH 与启动器自身已排除。
        public static void Ensure(string dshExe)
        {
            string self = Normalize(Application.ExecutablePath);
            string dsh = Normalize(dshExe);
            if (self.Length == 0 || dsh.Length == 0)
            {
                Log.W("  Defender 排除：缺少有效路径，跳过（不影响启动）", Log.KindDim);
                return;
            }

            string key = dsh + "\n" + self;
            lock (gate)
            {
                if (sessionKey == key) return;
                sessionKey = key;
            }

            string state = MarkerState(dsh, self);
            if (state == "ok")
            {
                Log.W("  Defender 排除已就绪（DSH 与启动器自身），跳过重复设置", Log.KindDim);
                return;
            }
            if (state == "unavailable")
            {
                Log.W("  Defender 排除：上次已确认此系统没有可用的 Defender 排除接口，本次跳过", Log.KindDim);
                return;
            }

            Log.W("  正在请求管理员权限，把 DSH 和启动器加入 Defender 排除（仅首次或路径变化时需要）…", Log.KindNormal);
            string resultFile = Path.Combine(Path.GetTempPath(), "dsh-launcher-def-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                var psi = new ProcessStartInfo(self);
                psi.Arguments = Mode + " \"" + resultFile + "\" \"" + dsh + "\" \"" + self + "\"";
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                Process p;
                try { p = Process.Start(psi); }
                catch (System.ComponentModel.Win32Exception wex)
                {
                    if (wex.NativeErrorCode == 1223)
                        Log.W("  未授予管理员权限，本次不设置 Defender 排除，继续正常启动", Log.KindNormal);
                    else
                        Log.W("  无法启动提权助手，本次不设置 Defender 排除，继续正常启动：" + wex.Message, Log.KindNormal);
                    return;
                }
                if (p == null)
                {
                    Log.W("  Defender 排除：提权助手没有启动，继续正常启动", Log.KindBad);
                    return;
                }
                bool exited;
                try { exited = p.WaitForExit(180000); }
                finally { try { p.Dispose(); } catch { } }
                if (!exited)
                {
                    Log.W("  Defender 排除：等待提权助手超时，继续正常启动", Log.KindBad);
                    return;
                }

                if (!File.Exists(resultFile))
                {
                    Log.W("  Defender 排除：提权助手没有返回结果，继续正常启动", Log.KindBad);
                    return;
                }
                string[] lines = File.ReadAllLines(resultFile, Encoding.UTF8);
                string status = "", message = "";
                var details = new List<string>();
                foreach (string raw in lines)
                {
                    string line = raw == null ? "" : raw.Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("status=", StringComparison.Ordinal)) status = line.Substring(7).Trim();
                    else if (line.StartsWith("message=", StringComparison.Ordinal)) message = line.Substring(8).Trim();
                    else if (line.StartsWith("summary=", StringComparison.Ordinal)) { }
                    else details.Add(line);
                }
                foreach (string d in details) LogDetail(d);

                if (status == "ok")
                {
                    Log.W("  Defender 排除已生效：进程排除 DSH 与启动器自身，路径排除启动器自身 exe", Log.KindGood);
                    SetMarker("ok", dsh, self);
                }
                else if (status == "unavailable")
                {
                    Log.W("  此系统没有可用的 Defender 排除接口，已跳过（不影响启动）：" + message, Log.KindNormal);
                    SetMarker("unavailable", dsh, self);
                }
                else if (status == "partial")
                {
                    Log.W("  Defender 排除未全部生效，继续正常启动（下次点「启动」会再试）", Log.KindBad);
                }
                else
                {
                    Log.W("  Defender 排除设置出错，继续正常启动：" + (message.Length > 0 ? message : "没有返回详细原因"), Log.KindBad);
                }
            }
            catch (Exception ex)
            {
                Log.W("  Defender 排除检查出错（不影响启动）：" + ex.GetType().Name + " " + ex.Message, Log.KindBad);
            }
            finally
            {
                try { if (File.Exists(resultFile)) File.Delete(resultFile); } catch { }
            }
        }

        static void LogDetail(string line)
        {
            string[] prefixes = new string[] {
                "added-process=", "present-process=", "failed-process=", "missing-process=",
                "added-path=", "present-path=", "failed-path=", "missing-path=", "verify-error="
            };
            foreach (string pre in prefixes)
            {
                if (!line.StartsWith(pre, StringComparison.Ordinal)) continue;
                string v = line.Substring(pre.Length);
                if (pre == "added-process=") Log.W("    已添加进程排除：" + v, Log.KindGood);
                else if (pre == "present-process=") Log.W("    进程排除已存在：" + v, Log.KindDim);
                else if (pre == "failed-process=") Log.W("    进程排除设置失败：" + v, Log.KindBad);
                else if (pre == "missing-process=") Log.W("    回读仍缺少进程排除：" + v, Log.KindBad);
                else if (pre == "added-path=") Log.W("    已添加路径排除：" + v, Log.KindGood);
                else if (pre == "present-path=") Log.W("    路径排除已存在：" + v, Log.KindDim);
                else if (pre == "failed-path=") Log.W("    路径排除设置失败：" + v, Log.KindBad);
                else if (pre == "missing-path=") Log.W("    回读仍缺少路径排除：" + v, Log.KindBad);
                else if (pre == "verify-error=") Log.W("    回读排除列表失败：" + v, Log.KindBad);
                return;
            }
            Log.W("    " + line, Log.KindDim);
        }

        // 路径通过环境变量传给 PowerShell，不拼进命令文本，路径里有空格、中文、引号都不会被解释。
        const string Script = @"
$ErrorActionPreference = 'Stop'
$out = $env:DSH_DEF_RESULT
$dsh = $env:DSH_DEF_DSH
$self = $env:DSH_DEF_SELF
$utf8 = New-Object System.Text.UTF8Encoding($false)
function OneLine([string]$s) {
  if ($null -eq $s) { return '' }
  return $s.Replace([char]13, ' ').Replace([char]10, ' ')
}
function Write-Result([string[]]$lines) {
  [System.IO.File]::WriteAllLines($out, $lines, $utf8)
}
function Norm([string]$p) {
  if ($null -eq $p) { return '' }
  $t = $p.Trim().Trim([char]34)
  try { $t = [System.IO.Path]::GetFullPath($t) } catch { }
  return $t.TrimEnd([char]92)
}
function HasEntry($list, [string]$want) {
  $w = Norm $want
  foreach ($x in @($list)) {
    if ($null -ne $x -and (Norm ([string]$x)) -ieq $w) { return $true }
  }
  return $false
}
try {
  $pref = Get-MpPreference -ErrorAction Stop
} catch {
  Write-Result @('status=unavailable', ('message=' + (OneLine $_.Exception.Message)))
  exit 0
}
$lines = New-Object System.Collections.Generic.List[string]
$procWanted = @($dsh, $self)
$pathWanted = @($self)
$added = 0
$present = 0
$failed = 0
foreach ($w in $procWanted) {
  if (HasEntry $pref.ExclusionProcess $w) { $present++; $lines.Add('present-process=' + $w); continue }
  try {
    Add-MpPreference -ExclusionProcess $w -ErrorAction Stop
    $added++
    $lines.Add('added-process=' + $w)
  } catch {
    $failed++
    $lines.Add('failed-process=' + $w + ' :: ' + (OneLine $_.Exception.Message))
  }
}
foreach ($w in $pathWanted) {
  if (HasEntry $pref.ExclusionPath $w) { $present++; $lines.Add('present-path=' + $w); continue }
  try {
    Add-MpPreference -ExclusionPath $w -ErrorAction Stop
    $added++
    $lines.Add('added-path=' + $w)
  } catch {
    $failed++
    $lines.Add('failed-path=' + $w + ' :: ' + (OneLine $_.Exception.Message))
  }
}
$pref2 = $null
try {
  $pref2 = Get-MpPreference -ErrorAction Stop
} catch {
  $lines.Add('verify-error=' + (OneLine $_.Exception.Message))
}
$missing = 0
foreach ($w in $procWanted) {
  if ($null -eq $pref2 -or -not (HasEntry $pref2.ExclusionProcess $w)) { $missing++; $lines.Add('missing-process=' + $w) }
}
foreach ($w in $pathWanted) {
  if ($null -eq $pref2 -or -not (HasEntry $pref2.ExclusionPath $w)) { $missing++; $lines.Add('missing-path=' + $w) }
}
$status = 'ok'
if ($missing -gt 0) { $status = 'partial' }
$lines.Insert(0, ('summary=added:' + $added + ' present:' + $present + ' failed:' + $failed + ' missing:' + $missing))
$lines.Insert(0, ('status=' + $status))
Write-Result ($lines.ToArray())
exit 0
";
    }
}
