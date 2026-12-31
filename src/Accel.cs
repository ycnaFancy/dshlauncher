using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace DshLauncher
{
    // 加速层 B（v5.9.46）：不接管 app.asar，靠调度/内存/电源层面的合法手段把启动时间压回去。
    // 与破甲完全解耦：只对「启动器自己拉起的 DSH 进程」做运行时调度调整，不写任何 DSH 文件。
    //
    // 手段（全部只影响本次启动的体验，不改变系统配置）：
    //   1. SetPriorityClass(child, ABOVE_NORMAL_PRIORITY_CLASS)：子进程及其后续子进程继承较高调度优先级，
    //      让冷启动时的 CPU 时间片更早拿到（Electron/Node 启动全是 CPU 密集的解析与编译）。
    //   2. SetProcessWorkingSetSize / EmptyWorkingSet 不做清空（清空反而拖慢）；改为在拉起后命中
    //      「预读资源」：用 File.ReadAllBytes 顺序读一遍 app.asar 头部数据并丢弃，触发系统文件缓存，
    //      让后续 mmap/解析命中内存页而不是从 1.8GB 安装盘的冷缓存走 IO。
    //   3. 对 child 设置 ProcessPriorityBoost=0（=启用 prioritize，Windows 默认也为 0）并在
    //      主窗口出现前对树内每 50ms 新冒出的子进程补一次 AboveNormal，避免只有根进程被抬高。
    internal static class Accel
    {
        public static bool Enabled
        {
            get
            {
                string v = null;
                try { v = Ini.Get("accel_layer", "1"); } catch { }
                if (string.IsNullOrEmpty(v)) return true;
                v = v.Trim().ToLowerInvariant();
                return !(v == "0" || v == "off" || v == "no" || v == "false");
            }
        }
        public static bool Prefetch
        {
            get
            {
                string v = null;
                try { v = Ini.Get("accel_prefetch", "1"); } catch { }
                if (string.IsNullOrEmpty(v)) return true;
                v = v.Trim().ToLowerInvariant();
                return !(v == "0" || v == "off" || v == "no" || v == "false");
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetPriorityClass(IntPtr hProcess, uint dwPriorityClass);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr hObject);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint GetPriorityClass(IntPtr hProcess);

        const uint ABOVE_NORMAL_PRIORITY_CLASS = 0x00008000;
        const uint PROCESS_SET_INFORMATION = 0x0200;
        const uint PROCESS_QUERY_INFORMATION = 0x0400;

        // 预读：把 app.asar 按 4MB 块顺序读一遍（只进 OS 文件缓存，不出现在托管堆），
        // 提前把 mmap 会用到的页拉进内存。以低优先级后台线程跑，不抢启动线程的 CPU。
        static Thread prefetchThread;
        public static void StartPrefetch(string dshExe)
        {
            if (!Enabled || !Prefetch) return;
            try
            {
                if (string.IsNullOrEmpty(dshExe)) return;
                string dir = Path.GetDirectoryName(dshExe) ?? "";
                string asarPath = Path.Combine(dir, Path.Combine("resources", "app.asar"));
                if (!File.Exists(asarPath)) return;
                if (prefetchThread != null && prefetchThread.IsAlive) return;
                prefetchThread = new Thread(delegate()
                {
                    try
                    {
                        var sw = Stopwatch.StartNew();
                        long total = 0;
                        using (var fs = new FileStream(asarPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan))
                        {
                            var buf = new byte[4 << 20];
                            int n;
                            while ((n = fs.Read(buf, 0, buf.Length)) > 0) total += n;
                        }
                        Log.W("加速层 B：已把 app.asar 预读进文件缓存（" + (total >> 20) + "MB，" + sw.ElapsedMilliseconds + "ms）", Log.KindDim);
                    }
                    catch (Exception ex) { try { Log.W("加速层 B：预读跳过（" + ex.Message + "）", Log.KindDim); } catch { } }
                });
                prefetchThread.IsBackground = true;
                prefetchThread.Priority = ThreadPriority.BelowNormal;
                prefetchThread.Start();
            }
            catch { }
        }

        // 拉起 child 之后调用：把根进程、以及随后 20 秒内出生的所有子进程抬到 ABOVE_NORMAL。
        // 只抬「本进程树」——用 pid 链归属判断，不用名字，避免误碰别的 DSH 实例。
        public static void BoostTree(Process root, int windowMs)
        {
            if (!Enabled || root == null) return;
            try
            {
                int rootId = root.Id;
                try { root.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
                var seen = new HashSet<int>();
                var t = new Thread(delegate()
                {
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < windowMs)
                    {
                        try
                        {
                            if (root.HasExited) break;
                            foreach (var p in Process.GetProcesses())
                            {
                                try
                                {
                                    if (p.Id == rootId || seen.Contains(p.Id)) continue;
                                    if (IsDescendant(p.Id, rootId, 6))
                                    {
                                        try { p.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
                                        seen.Add(p.Id);
                                    }
                                }
                                catch { }
                                finally { try { p.Dispose(); } catch { } }
                            }
                        }
                        catch { }
                        Thread.Sleep(40);
                    }
                });
                t.IsBackground = true;
                t.Start();
            }
            catch { }
        }

        // 沿父 pid 链上溯，判断 pid 是否属于 rootId 的进程树（最多 depth 层）。
        static bool IsDescendant(int pid, int rootId, int depth)
        {
            try
            {
                int cur = pid;
                for (int i = 0; i < depth; i++)
                {
                    cur = ParentOf(cur);
                    if (cur <= 0) return false;
                    if (cur == rootId) return true;
                }
                return false;
            }
            catch { return false; }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESSENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);
        const uint TH32CS_SNAPPROCESS = 0x00000002;

        // 用 Toolhelp 快照取父 pid，比每次调 WMI 快且轻（启动期每 40ms 一次）。
        static Dictionary<int, int> parentCache = new Dictionary<int, int>();
        static long parentCacheTick = -99999;
        static int ParentOf(int pid)
        {
            long now = Environment.TickCount;
            if (now - parentCacheTick > 120 || parentCacheTick > now)
            {
                var map = new Dictionary<int, int>();
                IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
                if (snap != IntPtr.Zero && snap != new IntPtr(-1))
                {
                    var pe = new PROCESSENTRY32();
                    pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                    if (Process32First(snap, ref pe))
                    {
                        do { map[(int)pe.th32ProcessID] = (int)pe.th32ParentProcessID; } while (Process32Next(snap, ref pe));
                    }
                    CloseHandle(snap);
                }
                parentCache = map; parentCacheTick = now;
            }
            int pp;
            return parentCache.TryGetValue(pid, out pp) ? pp : 0;
        }
    }
}
