using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace DshLauncher
{
    // 增量重打包 resources\app\ -> resources\app.asar：
    // 为什么不直接把 app.asar 改名让 Electron 跑 app\ 解包目录？
    //   实测在 Defender（或其它杀软）实时防护开启时，解包模式下 Electron 要逐个打开 2 万多个 JS 文件，
    //   每个都被扫描，冷启动 50~90 秒；而合成回单个 app.asar 后只需顺序读一个文件，冷启动约 10 秒。
    // 算法与已验证的 asar-repack-fast.cjs 完全一致：
    //   1. 固定以「原始官方归档」为底座（不拿上一次合成过的 app.asar 当底座，避免误差累积）；
    //   2. 数据区 [0, baseDataEnd) 用 8MB 缓冲顺序整块拷贝到新文件（不重开 2 万个文件）；
    //   3. 未改文件（mtime 在安装众数时间 ±10 分钟内且大小与底座相同，或命中上一轮保存的快照 size+mtime）
    //      直接复用底座里的 offset/size/integrity；
    //   4. 修改/新增文件读盘追加到数据区末尾，写精确的 offset 和 4MB 分块 SHA256 integrity（Electron asar 校验用）；
    //   5. unpacked 条目在头里标 {size, unpacked:true}，同时确保 app.asar.unpacked 目录里对应文件存在且大小一致。
    // 纯 .NET 实现，不调用 node，中文路径正常。
    internal static class AsarArchive
    {
        const int BlockSize = 4194304;
        static readonly HashSet<string> UnpackedExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".node", ".dll", ".exe", ".msi", ".dylib", ".so", ".pyd"
        };

        internal sealed class RepackResult
        {
            public bool Ok;
            public string Error = "";
            public string TmpPath = "";
            public int UnchangedCount;
            public int ChangedCount;
            public int UnpackedCount;
            public long ElapsedMs;
            public long ScanMs;
        }

        // 目录内容戳：用来判断「app\ 自上次合成以来有没有变过」，没变就跳过重打包（约 0.1~0.5 秒）。
        public static string ComputeAppStamp(string appDir)
        {
            try
            {
                var rows = new List<string>();
                var stack = new Stack<string>();
                stack.Push(appDir);
                while (stack.Count > 0)
                {
                    string d = stack.Pop();
                    foreach (string sub in Directory.GetDirectories(d))
                    {
                        try { if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                        if (ShouldSkip(Path.GetFileName(sub))) continue;
                        stack.Push(sub);
                    }
                    foreach (string f in Directory.GetFiles(d))
                    {
                        try { if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0) continue; } catch { }
                        string name = f.Substring(appDir.Length).TrimStart(Path.DirectorySeparatorChar).Replace('\\', '/');
                        if (ShouldSkip(name)) continue;
                        var fi = new FileInfo(f);
                        rows.Add(name + ":" + fi.Length.ToString() + ":" + fi.LastWriteTimeUtc.Ticks.ToString());
                    }
                }
                rows.Sort(StringComparer.Ordinal);
                using (SHA256 sha = SHA256.Create())
                {
                    byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", rows.ToArray())));
                    var sb = new StringBuilder();
                    for (int i = 0; i < 16; i++) sb.Append(h[i].ToString("x2"));
                    return sb.ToString();
                }
            }
            catch { return ""; }
        }

        static bool ShouldSkip(string name)
        {
            string n = name.ToLowerInvariant();
            if (n.EndsWith(".log")) return true;
            if (n.EndsWith(".infinite-gen-n.bak")) return true;
            int idx = n.LastIndexOf(".bak-");
            if (idx >= 0)
            {
                string tail = n.Substring(idx + 5);
                bool allDigits = tail.Length > 0;
                for (int i = 0; i < tail.Length; i++) if (tail[i] < '0' || tail[i] > '9') allDigits = false;
                if (allDigits) return true;
            }
            return false;
        }

        internal sealed class Entry
        {
            public long Size;
            public string Offset;
            public bool Unpacked;
            public Dictionary<string, object> Integrity;
        }

        static Dictionary<string, object> FilesNode(Dictionary<string, object> node)
        {
            object v;
            if (node != null && node.TryGetValue("files", out v) && v is Dictionary<string, object>)
                return (Dictionary<string, object>)v;
            return null;
        }

        static void CollectBase(Dictionary<string, object> node, string prefix, Dictionary<string, Entry> map, ref long dataEnd)
        {
            var files = FilesNode(node);
            if (files == null) return;
            foreach (var kv in files)
            {
                var child = kv.Value as Dictionary<string, object>;
                if (child == null) continue;
                string rel = prefix.Length == 0 ? kv.Key : prefix + "/" + kv.Key;
                if (FilesNode(child) != null) { CollectBase(child, rel, map, ref dataEnd); continue; }
                object o;
                if (child.TryGetValue("link", out o) || child.TryGetValue("linkId", out o)) continue;
                if (!child.TryGetValue("size", out o)) continue;
                try
                {
                    var e = new Entry
                    {
                        Size = Convert.ToInt64(o),
                        Unpacked = child.TryGetValue("unpacked", out o) && Convert.ToBoolean(o),
                        Offset = child.TryGetValue("offset", out o) && o != null ? Convert.ToString(o) : null,
                        Integrity = child.TryGetValue("integrity", out o) ? o as Dictionary<string, object> : null
                    };
                    map[rel] = e;
                    if (!e.Unpacked && e.Offset != null)
                    {
                        long end = long.Parse(e.Offset) + e.Size;
                        if (end > dataEnd) dataEnd = end;
                    }
                }
                catch { }
            }
        }

        static void SetLeaf(Dictionary<string, object> root, string rel, Dictionary<string, object> val)
        {
            string[] parts = rel.Split('/');
            Dictionary<string, object> cur = FilesNode(root);
            if (cur == null)
            {
                cur = new Dictionary<string, object>();
                root["files"] = cur;
            }
            for (int i = 0; i < parts.Length - 1; i++)
            {
                object v;
                Dictionary<string, object> next = null;
                if (cur.TryGetValue(parts[i], out v) && v is Dictionary<string, object>) next = FilesNode((Dictionary<string, object>)v);
                if (next == null)
                {
                    next = new Dictionary<string, object>();
                    var wrap = new Dictionary<string, object>();
                    wrap["files"] = next;
                    cur[parts[i]] = wrap;
                }
                cur = next;
            }
            cur[parts[parts.Length - 1]] = val;
        }

        static void WriteUInt32LE(byte[] buf, int pos, uint v)
        {
            buf[pos] = (byte)(v & 0xFF);
            buf[pos + 1] = (byte)((v >> 8) & 0xFF);
            buf[pos + 2] = (byte)((v >> 16) & 0xFF);
            buf[pos + 3] = (byte)((v >> 24) & 0xFF);
        }

        static string Hex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            for (int i = 0; i < b.Length; i++) sb.Append(b[i].ToString("x2"));
            return sb.ToString();
        }

        static Dictionary<string, object> ComputeIntegrity(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                string full = Hex(sha.ComputeHash(data));
                var blocks = new List<string>();
                int count = Math.Max(1, (data.Length + BlockSize - 1) / BlockSize);
                for (int b = 0; b < count; b++)
                {
                    int off = b * BlockSize;
                    int len = Math.Min(BlockSize, data.Length - off);
                    if (len <= 0) blocks.Add(full);
                    else blocks.Add(Hex(sha.ComputeHash(data, off, len)));
                }
                var d = new Dictionary<string, object>();
                d["algorithm"] = "SHA256";
                d["hash"] = full;
                d["blockSize"] = BlockSize;
                d["blocks"] = blocks;
                return d;
            }
        }

        // 读取快照文件（格式：每行 "size|mtimeMs|relPath"，避免引入额外依赖和特殊字符转义问题）
        static Dictionary<string, string> LoadSnapshot(string snapPath)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                if (snapPath != null && File.Exists(snapPath))
                    foreach (string line in File.ReadAllLines(snapPath, Encoding.UTF8))
                    {
                        if (line == null) continue;
                        int p1 = line.IndexOf('|');
                        if (p1 <= 0) continue;
                        int p2 = line.IndexOf('|', p1 + 1);
                        if (p2 <= p1) continue;
                        d[line.Substring(p2 + 1)] = line.Substring(0, p1 + 1) + line.Substring(p1 + 1, p2 - p1 - 1);
                    }
            }
            catch { }
            return d;
        }

        static void WriteSnapshot(string snapPath, Dictionary<string, string> snap)
        {
            if (snapPath == null) return;
            try
            {
                var lines = new List<string>();
                foreach (var kv in snap) lines.Add(kv.Value + "|" + kv.Key);
                File.WriteAllLines(snapPath + ".tmp", lines.ToArray(), new UTF8Encoding(false));
                if (File.Exists(snapPath)) File.Delete(snapPath);
                File.Move(snapPath + ".tmp", snapPath);
            }
            catch { }
        }

        // 生成合成归档到临时文件（返回 TmpPath，由调用方负责原子替换正式 app.asar）。
        public static RepackResult BuildToTemp(string baseAsar, string appDir, string unpackedTargetDir, string snapPath)
        {
            var r = new RepackResult();
            var sw = Stopwatch.StartNew();
            try
            {
                if (string.IsNullOrEmpty(baseAsar) || !File.Exists(baseAsar)) { r.Error = "底座归档不存在：" + baseAsar; return r; }
                if (string.IsNullOrEmpty(appDir) || !Directory.Exists(appDir)) { r.Error = "解包目录不存在：" + appDir; return r; }

                byte[] b16 = new byte[16];
                using (var fs0 = new FileStream(baseAsar, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs0.Read(b16, 0, 16) != 16) { r.Error = "底座归档头部过短"; return r; }
                }
                uint sz1 = BitConverter.ToUInt32(b16, 4);
                uint sz3 = BitConverter.ToUInt32(b16, 12);
                if (sz1 < 16 || sz3 < 2 || sz3 > 64 * 1024 * 1024) { r.Error = "底座归档头部尺寸异常"; return r; }
                long baseOffset = 8L + sz1;
                byte[] hbuf = new byte[sz3];
                using (var fs0 = new FileStream(baseAsar, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    fs0.Position = 16;
                    int read = 0;
                    while (read < hbuf.Length)
                    {
                        int n = fs0.Read(hbuf, read, hbuf.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                }
                string jsonText = Encoding.UTF8.GetString(hbuf).TrimEnd('\0', ' ');
                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };
                var baseRoot = ser.Deserialize<Dictionary<string, object>>(jsonText);

                var baseMap = new Dictionary<string, Entry>(StringComparer.Ordinal);
                long baseDataEnd = 0;
                CollectBase(baseRoot, "", baseMap, ref baseDataEnd);

                // 安装解包时间众数（10 秒桶，取最深 4 层前 3000 个文件采样）
                var buckets = new Dictionary<long, int>();
                long sampleCount = 0;
                Action<string, int> sampleDir = null;
                sampleDir = delegate(string d, int depth)
                {
                    if (depth > 4 || sampleCount > 3000) return;
                    foreach (string sub in Directory.GetDirectories(d))
                    {
                        try { if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                        sampleDir(sub, depth + 1);
                    }
                    foreach (string f in Directory.GetFiles(d))
                    {
                        try
                        {
                            if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0) continue;
                            if (ShouldSkip(Path.GetFileName(f))) continue;
                            // 只用「大小与底座一致的非 unpacked 底座文件」投票安装时间，
                            // 避免新加的一堆插件文件（mtime 全是现在）抢走众数导致原封不动的底座文件全被重打。
                            string relSample = f.Substring(appDir.Length).TrimStart(Path.DirectorySeparatorChar).Replace('\\', '/');
                            Entry se;
                            if (!baseMap.TryGetValue(relSample, out se) || se.Unpacked || se.Offset == null || se.Integrity == null) continue;
                            if (se.Size != new FileInfo(f).Length) continue;
                            long m = new FileInfo(f).LastWriteTimeUtc.Ticks / TimeSpan.TicksPerMillisecond / 10000L;
                            m *= 10000;
                            int c; buckets.TryGetValue(m, out c); buckets[m] = c + 1;
                            sampleCount++;
                        }
                        catch { }
                    }
                };
                try { sampleDir(appDir, 0); } catch { }
                long modeMs = 0; int bestC = 0;
                foreach (var kv in buckets) if (kv.Value > bestC) { bestC = kv.Value; modeMs = kv.Key; }

                var prevSnap = LoadSnapshot(snapPath);
                var newSnap = new Dictionary<string, string>(StringComparer.Ordinal);
                var merged = new List<KeyValuePair<string, Entry>>();
                var appended = new List<KeyValuePair<long, byte[]>>();
                long appendCursor = baseDataEnd;
                string unpackedParent = unpackedTargetDir; // 若为空则从 app.asar.unpacked 同级目录推不出来，调用方传 resources\app.asar.unpacked

                // 递归遍历磁盘 app\，跳过符号链接/重解析点
                var stack = new Stack<KeyValuePair<string, string>>();
                stack.Push(new KeyValuePair<string, string>(appDir, ""));
                while (stack.Count > 0)
                {
                    var cur = stack.Pop();
                    string dirFull = cur.Key, relPrefix = cur.Value;
                    foreach (string sub in Directory.GetDirectories(dirFull))
                    {
                        try { if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                        string nm = Path.GetFileName(sub);
                        if (ShouldSkip(nm)) continue;
                        stack.Push(new KeyValuePair<string, string>(sub, relPrefix.Length == 0 ? nm : relPrefix + "/" + nm));
                    }
                    foreach (string full in Directory.GetFiles(dirFull))
                    {
                        try { if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) continue; } catch { }
                        string fn = Path.GetFileName(full);
                        if (ShouldSkip(fn)) continue;
                        string rel = relPrefix.Length == 0 ? fn : relPrefix + "/" + fn;
                        var fi = new FileInfo(full);
                        long size = fi.Length;
                        long mtimeMs = fi.LastWriteTimeUtc.Ticks / TimeSpan.TicksPerMillisecond;
                        newSnap[rel] = size.ToString() + "|" + mtimeMs.ToString();

                        Entry be; bool hasBase = baseMap.TryGetValue(rel, out be);
                        bool isUnpacked = (hasBase && be.Unpacked) || UnpackedExt.Contains(fi.Extension);
                        if (isUnpacked)
                        {
                            if (!string.IsNullOrEmpty(unpackedParent))
                            {
                                try
                                {
                                    string unp = Path.Combine(unpackedParent, rel.Replace('/', Path.DirectorySeparatorChar));
                                    bool needCopy = !File.Exists(unp) || new FileInfo(unp).Length != size ||
                                        Math.Abs((fi.LastWriteTimeUtc - new FileInfo(unp).LastWriteTimeUtc).TotalSeconds) > 2;
                                    if (needCopy)
                                    {
                                        string ud = Path.GetDirectoryName(unp);
                                        if (!Directory.Exists(ud)) Directory.CreateDirectory(ud);
                                        fi.CopyTo(unp, true);
                                    }
                                }
                                catch { }
                            }
                            var d = new Dictionary<string, object>();
                            d["size"] = size;
                            d["unpacked"] = true;
                            merged.Add(new KeyValuePair<string, Entry>(rel, new Entry { Size = size, Unpacked = true }));
                            r.UnpackedCount++;
                            continue;
                        }

                        bool snapMatch = false;
                        string pv;
                        if (prevSnap.TryGetValue(rel, out pv) && hasBase && !be.Unpacked && be.Integrity != null)
                        {
                            int bar = pv.IndexOf('|');
                            if (bar > 0)
                            {
                                long s0 = long.Parse(pv.Substring(0, bar));
                                long m0 = long.Parse(pv.Substring(bar + 1));
                                if (s0 == size && Math.Abs(m0 - mtimeMs) < 2) snapMatch = true;
                            }
                        }
                        bool installMatch = hasBase && !be.Unpacked && be.Offset != null && be.Integrity != null &&
                                            be.Size == size && modeMs > 0 &&
                                            Math.Abs(mtimeMs - modeMs) < 10L * 60L * 1000L;

                        if (snapMatch || installMatch)
                        {
                            merged.Add(new KeyValuePair<string, Entry>(rel, be));
                            r.UnchangedCount++;
                        }
                        else
                        {
                            byte[] buf = File.ReadAllBytes(full);
                            var integ = ComputeIntegrity(buf);
                            var ent = new Entry { Size = buf.Length, Offset = appendCursor.ToString(), Integrity = integ };
                            merged.Add(new KeyValuePair<string, Entry>(rel, ent));
                            appended.Add(new KeyValuePair<long, byte[]>(appendCursor, buf));
                            appendCursor += buf.Length;
                            r.ChangedCount++;
                        }
                    }
                }
                sw.Stop();
                r.ScanMs = sw.ElapsedMilliseconds;

                var root = new Dictionary<string, object>();
                var outLeafCache = new Dictionary<string, Dictionary<string, object>>();
                foreach (var kv in merged)
                {
                    Dictionary<string, object> leaf;
                    if (!outLeafCache.TryGetValue(kv.Key, out leaf))
                    {
                        leaf = new Dictionary<string, object>();
                        leaf["size"] = kv.Value.Size;
                        if (kv.Value.Unpacked) leaf["unpacked"] = true;
                        else
                        {
                            leaf["offset"] = kv.Value.Offset;
                            leaf["integrity"] = kv.Value.Integrity;
                        }
                        outLeafCache[kv.Key] = leaf;
                    }
                    SetLeaf(root, kv.Key, leaf);
                }

                string outJson = ser.Serialize(root);
                byte[] jsonBuf = Encoding.UTF8.GetBytes(outJson);
                int alignedJson = (jsonBuf.Length + 3) & ~3;
                uint sz2Val = (uint)(4 + alignedJson);
                uint sz1Val = (uint)(4 + sz2Val);
                int headerSize = 8 + (int)sz1Val;
                byte[] hOut = new byte[headerSize];
                WriteUInt32LE(hOut, 0, 4);
                WriteUInt32LE(hOut, 4, sz1Val);
                WriteUInt32LE(hOut, 8, sz2Val);
                WriteUInt32LE(hOut, 12, (uint)jsonBuf.Length);
                Buffer.BlockCopy(jsonBuf, 0, hOut, 16, jsonBuf.Length);

                string tmpDir = !string.IsNullOrEmpty(unpackedTargetDir)
                    ? Directory.GetParent(Path.GetFullPath(unpackedTargetDir)).FullName
                    : Path.GetDirectoryName(Path.GetFullPath(baseAsar));
                string tmpOut = Path.Combine(tmpDir, ".asar-merge-" + Process.GetCurrentProcess().Id + "-" + DateTime.Now.Ticks + ".tmp");
                // 临时文件放在与目标 app.asar 同一目录才能原子 Move；baseAsar 与 app.asar 通常同目录。
                // 若调用方想把临时文件放到指定目录，可通过调用方指定目录前缀重命名；这里直接放 baseAsar 所在目录。
                // 注意：输出目录不一定等于底座所在目录（例如 DSH_ASAR_BASE 指向外部目录时），
                // 临时文件应写在目标 outAsar 所在目录。BuildToTemp 没有 outAsar 参数，保持与 baseAsar 同盘即可原子 Move。
                try
                {
                    using (var outFs = new FileStream(tmpOut, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        outFs.Write(hOut, 0, hOut.Length);
                        using (var baseFs = new FileStream(baseAsar, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        {
                            baseFs.Position = baseOffset;
                            byte[] buf = new byte[8 * 1024 * 1024];
                            long remain = baseDataEnd;
                            while (remain > 0)
                            {
                                int toRead = (int)Math.Min(buf.Length, remain);
                                int n = baseFs.Read(buf, 0, toRead);
                                if (n <= 0) throw new IOException("复制底座数据区提前结束");
                                outFs.Write(buf, 0, n);
                                remain -= n;
                            }
                        }
                        foreach (var a in appended)
                        {
                            // a.Key 是相对数据区起点的 offset（appendCursor 从 baseDataEnd 起算），
                            // 数据区在新文件里从 headerSize 开始，所以绝对位置是 headerSize + a.Key。
                            outFs.Position = headerSize + a.Key;
                            outFs.Write(a.Value, 0, a.Value.Length);
                        }
                        // 若合成归档有省略掉的底座数据区尾部间隙（baseDataEnd 只算到最后一个文件末尾），
                        // 文件长度就是 headerSize + appendCursor，与 offset 严格对应。
                        long expectedLen = headerSize + appendCursor;
                        if (outFs.Length != expectedLen) outFs.SetLength(expectedLen);
                        outFs.Flush(true);
                    }
                }
                catch
                {
                    try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
                    throw;
                }

                WriteSnapshot(snapPath, newSnap);
                sw.Stop();
                r.ElapsedMs = sw.ElapsedMilliseconds;
                r.TmpPath = tmpOut;
                r.Ok = true;
                return r;
            }
            catch (Exception ex)
            {
                sw.Stop();
                r.Error = ex.GetType().Name + " " + ex.Message;
                return r;
            }
        }

        // 把 BuildToTemp 产出的临时归档原子替换到 outAsar（覆盖旧的合成归档）。
        public static void ReplaceInto(string tmpPath, string outAsar)
        {
            string bak = outAsar + ".prev";
            bool movedOld = false;
            try
            {
                if (File.Exists(outAsar))
                {
                    try { if (File.Exists(bak)) File.Delete(bak); } catch { }
                    File.Move(outAsar, bak);
                    movedOld = true;
                }
                try { File.Move(tmpPath, outAsar); }
                catch
                {
                    // 跨目录/跨盘 Move 失败时退回复制+删除（outAsar 此时已 Move 到 bak，目标位为空）
                    File.Copy(tmpPath, outAsar, true);
                    try { File.Delete(tmpPath); } catch { }
                }
                if (movedOld) { try { File.Delete(bak); } catch { } }
            }
            catch
            {
                if (movedOld && !File.Exists(outAsar) && File.Exists(bak))
                {
                    try { File.Move(bak, outAsar); } catch { }
                }
                throw;
            }
        }
    }
}
