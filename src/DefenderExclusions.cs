using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Text;
using System.Windows.Forms;

namespace DshLauncher
{
    // 点「启动」时先识别当前生效的杀毒，再决定是否以及怎样帮助启动：
    //   - Defender 实时防护启用：确保下列排除到位；
    //   - Defender 已关闭且没有其他激活的杀毒：无需写排除，直接跳过、不弹 UAC；
    //   - 第三方杀毒启用：不改它的设置，日志说明并一次性给出明确的手动放行指引。
    //
    // Defender 分支的排除内容：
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
        const string KeyNotice = "av_manual_notice";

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

        static string OneLine(string s)
        {
            return (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        }

        // 读取 Defender 自己的实时运行状态（只读）；无法查询时返回 null，由安全中心快照兜底。
        static bool? QueryDefenderRuntime(out string error)
        {
            error = "";
            try
            {
                using (var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender",
                    "SELECT RealTimeProtectionEnabled FROM MSFT_MpComputerStatus"))
                using (ManagementObjectCollection found = searcher.Get())
                {
                    foreach (ManagementObject item in found)
                    {
                        using (item)
                        {
                            try
                            {
                                object value = item["RealTimeProtectionEnabled"];
                                if (value != null) return Convert.ToBoolean(value);
                            }
                            catch { }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + " " + OneLine(ex.Message);
            }
            return null;
        }

        // 只读取 Windows 安全中心注册信息与 Defender 实时状态，不修改任何系统设置。真正的判定在纯函数
        // AntivirusClassifier.Decide 里，方便对 Defender 关闭、第三方接管、查询失败等分支做固定样本验证。
        internal static AntivirusDecision DetectAntivirus(out string error)
        {
            error = "";
            var products = new List<AntivirusProductInfo>();
            bool ok = false;
            try
            {
                using (var searcher = new ManagementObjectSearcher(@"root\SecurityCenter2",
                    "SELECT displayName, productState, pathToSignedProductExe FROM AntiVirusProduct"))
                using (ManagementObjectCollection found = searcher.Get())
                {
                    foreach (ManagementObject item in found)
                    {
                        using (item)
                        {
                            try
                            {
                                object nameObj = item["displayName"];
                                object stateObj = item["productState"];
                                object pathObj = null;
                                try { pathObj = item["pathToSignedProductExe"]; } catch { }
                                var p = new AntivirusProductInfo();
                                p.Name = OneLine(Convert.ToString(nameObj));
                                p.State = stateObj == null ? 0 : Convert.ToInt32(stateObj);
                                string signedPath = pathObj == null ? "" : Convert.ToString(pathObj);
                                p.IsDefender = AntivirusClassifier.LooksLikeDefender(p.Name, signedPath);
                                products.Add(p);
                            }
                            catch { }
                        }
                    }
                    ok = true;
                }
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + " " + OneLine(ex.Message);
            }
            string defenderError;
            bool? defenderRuntimeOn = QueryDefenderRuntime(out defenderError);
            return AntivirusClassifier.Decide(products, ok, defenderRuntimeOn);
        }

        // 返回给主窗体、需异步显示一次的手动放行指引；已经提醒过则返回 null。
        internal static string BuildManualNotice(AntivirusDecision av, string dsh, string self)
        {
            string key = av.Signature + "|" + dsh + "|" + self;
            if (string.Equals(Ini.Get(KeyNotice, ""), key, StringComparison.Ordinal)) return null;
            Ini.Set(KeyNotice, key);

            string nl = Environment.NewLine;
            StringBuilder sb = new StringBuilder();
            if (av.Kind == AntivirusKind.ThirdParty)
            {
                sb.Append("检测到已启用的第三方安全软件：").Append(string.Join("、", av.ThirdPartyNames.ToArray())).Append("。").Append(nl).Append(nl);
                sb.Append("这类软件通常不使用 Windows Defender 的排除项，启动器不会关闭它，也不会修改它的设置。").Append(nl).Append(nl);
            }
            else
            {
                sb.Append("未能确认当前由哪款杀毒软件负责实时防护，因此启动器没有自动添加任何排除项。").Append(nl).Append(nl);
            }
            sb.Append("启动器已自动把补丁合并成单个 app.asar 加载，多数情况下不加白名单也能快速启动。如果 DSH 启动仍然慢，请在正在使用的安全软件里手动把下面两个程序加入信任区或白名单：").Append(nl).Append(nl);
            sb.Append("  ").Append(dsh).Append(nl);
            sb.Append("  ").Append(self).Append(nl).Append(nl);
            sb.Append("只需要放行这两个程序，不必关闭实时防护。放行后回到启动器，点「重启」或「启动」即可。");
            return sb.ToString();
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

        // 主界面（未提权）调用：按当前实际生效的杀毒分流。
        // 返回值仅在需要提醒用户手动放行第三方杀毒时非空；调用方应异步展示，不能阻塞 DSH 启动。
        public static string Ensure(string dshExe)
        {
            string self = Normalize(Application.ExecutablePath);
            string dsh = Normalize(dshExe);
            if (self.Length == 0 || dsh.Length == 0)
            {
                Log.W("  Defender 排除：缺少有效路径，跳过（不影响启动）", Log.KindDim);
                return null;
            }

            string detectError;
            AntivirusDecision av = DetectAntivirus(out detectError);
            string key = av.Kind + "\n" + av.Signature + "\n" + dsh + "\n" + self;
            lock (gate)
            {
                if (sessionKey == key) return null;
                sessionKey = key;
            }

            if (av.Kind == AntivirusKind.DefenderActive)
            {
                Log.W("  杀毒检测：Windows Defender 实时防护已启用", Log.KindDim);
                EnsureDefender(dsh, self);
                return null;
            }
            if (av.Kind == AntivirusKind.Disabled)
            {
                Log.W("  杀毒检测：Defender 实时防护未启用，也没有其他已启用并注册的杀毒；无需写排除，跳过（不请求管理员权限）", Log.KindDim);
                return null;
            }
            if (av.Kind == AntivirusKind.ThirdParty)
            {
                Log.W("  杀毒检测：第三方安全软件正在启用（" + string.Join("、", av.ThirdPartyNames.ToArray()) +
                      "）；不修改它的设置，不请求管理员权限，仅在需要时提示手动放行", Log.KindNormal);
            }
            else
            {
                Log.W("  杀毒检测失败，无法确认当前生效的杀毒；不自动修改排除项" +
                      (detectError.Length > 0 ? "：" + detectError : ""), Log.KindNormal);
            }
            string notice = BuildManualNotice(av, dsh, self);
            if (notice == null)
                Log.W("  该第三方/未知杀毒的放行指引此前已展示过；如仍慢，请在该安全软件中把 DSH 与启动器加入信任区", Log.KindDim);
            return notice;
        }

        // 已确认 Defender 实时防护启用时才走这里：确保当前 DSH 与启动器自身已排除。
        static void EnsureDefender(string dsh, string self)
        {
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
