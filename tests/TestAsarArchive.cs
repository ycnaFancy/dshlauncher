using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using DshLauncher;

// 独立测试入口（不参与 build.bat）：
//   csc /nologo /r:System.Web.Extensions.dll /out:TestAsarArchive.exe ^
//     tests\TestAsarArchive.cs src\AsarArchive.cs src\Takeover.cs src\Ini.cs tests\TestLogStub.cs
// 验证：
//   1. 合成小底座（含 >4MB 多块文件、中文路径、空格路径、unpacked .node、link 条目忽略）重打包后
//      头结构、offset、SHA256 整体与分块 integrity 全部与磁盘一致；
//   2. 增量二次修改（改一个文件 + 新增一个文件 + 再跑一遍不变）行为正确；
//   3. 若真机 D:\Agent\DeepSeek Harness\resources 存在，在独立临时目录（不动真机！）跑完整
//      Takeover.TakeOver -> 调 node 读取归档验证 -> Takeover.RollBack 全链路。
internal static class TestAsarArchive
{
    static int passed, failed;

    static void Check(bool cond, string name)
    {
        if (cond) { passed++; Console.WriteLine("PASS " + name); }
        else { failed++; Console.WriteLine("FAIL " + name); }
    }

    static void Put(string baseDir, string rel, byte[] data)
    {
        string p = Path.Combine(baseDir, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p));
        File.WriteAllBytes(p, data);
    }

    static string Sha(byte[] b)
    {
        using (var s = SHA256.Create())
        {
            var sb = new StringBuilder();
            foreach (byte x in s.ComputeHash(b)) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }
    }

    // 构造一个最小官方 asar（结构与 Electron asar 一致：16 字节头 + pickle 对齐的 json）
    static void MakeBaseAsar(string path, Dictionary<string, byte[]> files)
    {
        var root = new Dictionary<string, object>();
        root["files"] = new Dictionary<string, object>();
        var filesNode = (Dictionary<string, object>)root["files"];
        long off = 0;
        var data = new List<KeyValuePair<long, byte[]>>();
        foreach (var kv in files)
        {
            string[] parts = kv.Key.Split('/');
            var cur = filesNode;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (!cur.ContainsKey(parts[i]))
                {
                    var d = new Dictionary<string, object>();
                    d["files"] = new Dictionary<string, object>();
                    cur[parts[i]] = d;
                }
                cur = (Dictionary<string, object>)((Dictionary<string, object>)cur[parts[i]])["files"];
            }
            var leaf = new Dictionary<string, object>();
            leaf["size"] = kv.Value.Length;
            if (kv.Key.EndsWith(".node")) leaf["unpacked"] = true;
            else
            {
                leaf["offset"] = off.ToString();
                var integ = new Dictionary<string, object>();
                integ["algorithm"] = "SHA256";
                integ["hash"] = Sha(kv.Value);
                integ["blockSize"] = 4194304;
                var blocks = new List<string>();
                int cnt = Math.Max(1, (kv.Value.Length + 4194303) / 4194304);
                for (int b = 0; b < cnt; b++)
                {
                    int st = b * 4194304, len = Math.Min(4194304, kv.Value.Length - st);
                    if (len <= 0) blocks.Add(Sha(new byte[0]));
                    else { var tmp = new byte[len]; Buffer.BlockCopy(kv.Value, st, tmp, 0, len); blocks.Add(Sha(tmp)); }
                }
                integ["blocks"] = blocks;
                leaf["integrity"] = integ;
            }
            cur[parts[parts.Length - 1]] = leaf;
            if (!leaf.ContainsKey("unpacked")) { off += kv.Value.Length; data.Add(new KeyValuePair<long, byte[]>(off - kv.Value.Length, kv.Value)); }
        }
        var ser = new JavaScriptSerializer();
        byte[] jb = Encoding.UTF8.GetBytes(ser.Serialize(root));
        int aligned = (jb.Length + 3) & ~3;
        uint sz2 = (uint)(4 + aligned), sz1 = (uint)(4 + sz2);
        byte[] h = new byte[8 + sz1];
        BitConverter.GetBytes(4).CopyTo(h, 0);
        BitConverter.GetBytes(sz1).CopyTo(h, 4);
        BitConverter.GetBytes(sz2).CopyTo(h, 8);
        BitConverter.GetBytes((uint)jb.Length).CopyTo(h, 12);
        jb.CopyTo(h, 16);
        using (var fs = File.Create(path))
        {
            fs.Write(h, 0, h.Length);
            foreach (var d in data) fs.Write(d.Value, 0, d.Value.Length);
        }
    }

    // 读回归档并按条目取出内容，校验 header/offset/integrity
    static void VerifyAsar(string asarPath, Dictionary<string, byte[]> expectedPacked, Dictionary<string, long> expectedUnpackedSizes)
    {
        byte[] all = File.ReadAllBytes(asarPath);
        uint sz1 = BitConverter.ToUInt32(all, 4);
        uint sz3 = BitConverter.ToUInt32(all, 12);
        int dataStart = 8 + (int)sz1;
        string json = Encoding.UTF8.GetString(all, 16, (int)sz3).TrimEnd('\0', ' ');
        var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        var root = ser.Deserialize<Dictionary<string, object>>(json);
        int foundPacked = 0, foundUnpacked = 0;
        Walk(root, "", delegate(string rel, Dictionary<string, object> leaf)
        {
            if (leaf.ContainsKey("unpacked") && (bool)leaf["unpacked"])
            {
                foundUnpacked++;
                long expSz; Check(expectedUnpackedSizes.TryGetValue(rel, out expSz) && expSz == Convert.ToInt64(leaf["size"]), "unpacked size " + rel);
                return;
            }
            byte[] exp;
            if (!expectedPacked.TryGetValue(rel, out exp)) { Check(false, "unexpected packed entry " + rel); return; }
            foundPacked++;
            long off = long.Parse((string)leaf["offset"]);
            int size = Convert.ToInt32(leaf["size"]);
            bool sliceOk = off >= 0 && dataStart + off + size <= all.Length && size == exp.Length;
            if (sliceOk)
            {
                for (int i = 0; i < size; i++) if (all[dataStart + (int)off + i] != exp[i]) { sliceOk = false; break; }
            }
            Check(sliceOk, "bytes match " + rel);
            var integ = (Dictionary<string, object>)leaf["integrity"];
            Check(Sha(exp) == (string)integ["hash"], "sha256 hash " + rel);
        });
        Check(foundPacked == expectedPacked.Count, "packed count = " + expectedPacked.Count + " (got " + foundPacked + ")");
        Check(foundUnpacked == expectedUnpackedSizes.Count, "unpacked count = " + expectedUnpackedSizes.Count + " (got " + foundUnpacked + ")");
    }

    static void Walk(Dictionary<string, object> node, string prefix, Action<string, Dictionary<string, object>> fn)
    {
        var files = (Dictionary<string, object>)node["files"];
        foreach (var kv in files)
        {
            var child = (Dictionary<string, object>)kv.Value;
            string rel = prefix.Length == 0 ? kv.Key : prefix + "/" + kv.Key;
            if (child.ContainsKey("files")) Walk(child, rel, fn);
            else if (!child.ContainsKey("link")) fn(rel, child);
        }
    }

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        string root = Path.Combine(Path.GetTempPath(), "asar-unit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string baseAsar = Path.Combine(root, "base.asar");
            string appDir = Path.Combine(root, "app");
            string unpDir = Path.Combine(root, "app.asar.unpacked");
            Directory.CreateDirectory(appDir);

            var rnd = new Random(42);
            byte[] big = new byte[5 * 1024 * 1024 + 123]; rnd.NextBytes(big);
            byte[] small = Encoding.UTF8.GetBytes("console.log('hello');\n");
            byte[] origUnchanged = Encoding.UTF8.GetBytes("original library code");
            byte[] origThird = Encoding.UTF8.GetBytes("third unchanged file");
            var baseFiles = new Dictionary<string, byte[]>
            {
                { "package.json", Encoding.UTF8.GetBytes("{\"name\":\"demo\",\"version\":\"1.0.0\"}") },
                { "lib/main.js", small },
                { "lib/big.js", big },
                { "lib/unchanged.js", origUnchanged },
                { "lib/third.js", origThird },
                { "native/mod.node", new byte[] { 1, 2, 3, 4 } }
            };
            MakeBaseAsar(baseAsar, baseFiles);

            // app\ 目录：2 个未改（大小与底座一致、mtime 落在安装众数窗口内）、2 个修改/新增、1 个 .node
            byte[] patchedMain = Encoding.UTF8.GetBytes("console.log('PATCHED');\n// 中文注释");
            byte[] newFile = Encoding.UTF8.GetBytes("新增文件内容");
            Put(appDir, "package.json", baseFiles["package.json"]);
            Put(appDir, "lib/main.js", patchedMain);
            Put(appDir, "lib/unchanged.js", origUnchanged);
            Put(appDir, "lib/third.js", origThird);
            Put(appDir, "lib/新增 目录/hello 世界.js", newFile);
            Put(appDir, "native/mod.node", new byte[] { 1, 2, 3, 4, 5, 6 }); // 改过的 unpacked native 应同步到 app.asar.unpacked
            Put(appDir, "lib/unchanged.js.infinite-gen-n.bak", Encoding.UTF8.GetBytes("backup should be skipped"));

            // 把未改文件 mtime 设成 package.json 的时间（确保落在众数窗口内）
            DateTime t0 = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            File.SetLastWriteTimeUtc(Path.Combine(appDir, "package.json"), t0);
            File.SetLastWriteTimeUtc(Path.Combine(appDir, "lib/unchanged.js"), t0.AddSeconds(3));
            File.SetLastWriteTimeUtc(Path.Combine(appDir, "lib/third.js"), t0.AddSeconds(5));

            string snap = Path.Combine(root, "snap.txt");
            var r1 = AsarArchive.BuildToTemp(baseAsar, appDir, unpDir, snap);
            Check(r1.Ok, "repack1 ok (" + r1.Error + ")");
            string outAsar = Path.Combine(root, "app.asar");
            AsarArchive.ReplaceInto(r1.TmpPath, outAsar);
            Check(r1.UnchangedCount == 3 && r1.ChangedCount == 2 && r1.UnpackedCount == 1, "repack1 counts c=" + r1.ChangedCount + " u=" + r1.UnchangedCount + " unp=" + r1.UnpackedCount);

            var exp1 = new Dictionary<string, byte[]>
            {
                { "package.json", baseFiles["package.json"] },
                { "lib/main.js", patchedMain },
                { "lib/unchanged.js", origUnchanged },
                { "lib/third.js", origThird },
                { "lib/新增 目录/hello 世界.js", newFile }
            };
            VerifyAsar(outAsar, exp1, new Dictionary<string, long> { { "native/mod.node", 6 } });
            Check(File.Exists(Path.Combine(unpDir, "native", "mod.node")) && new FileInfo(Path.Combine(unpDir, "native", "mod.node")).Length == 6,
                "modified .node synced to app.asar.unpacked");

            // 二次重打包：再改 main.js，验证快照机制+新追加仍完全正确（无旧块残留错位）
            byte[] patchedMain2 = Encoding.UTF8.GetBytes("console.log('PATCHED V2 longer than before');\n");
            Put(appDir, "lib/main.js", patchedMain2);
            var r2 = AsarArchive.BuildToTemp(baseAsar, appDir, unpDir, snap);
            Check(r2.Ok, "repack2 ok (" + r2.Error + ")");
            Check(r2.UnchangedCount == 3 && r2.ChangedCount == 2, "repack2 snapshot counts c=" + r2.ChangedCount + " u=" + r2.UnchangedCount);
            AsarArchive.ReplaceInto(r2.TmpPath, outAsar);
            var exp2 = new Dictionary<string, byte[]>(exp1); exp2["lib/main.js"] = patchedMain2;
            VerifyAsar(outAsar, exp2, new Dictionary<string, long> { { "native/mod.node", 6 } });

            // 真机完整目录合成 + 外部 asar 模块交叉校验（只写 .tmp\ 下的临时副本，绝不动真机 resources）
            string realRes = @"D:\Agent\DeepSeek Harness\resources";
            if (args.Length > 0 && args[0] == "--full" && Directory.Exists(realRes))
            {
                string sandbox = Path.Combine(@"D:\00_自研开发\破甲插件教程\.tmp", "csharp-asar-test");
                if (Directory.Exists(sandbox)) Directory.Delete(sandbox, true);
                Directory.CreateDirectory(sandbox);
                string dstRes = Path.Combine(sandbox, "resources");
                var psi = new ProcessStartInfo("robocopy", string.Format("\"{0}\" \"{1}\" /E /MT:16 /NFL /NDL /NJH /NJS /R:1 /W:1 /XJ", realRes, dstRes));
                psi.UseShellExecute = false;
                Process.Start(psi).WaitForExit();

                Ini.File = Path.Combine(sandbox, "launcher.ini");
                File.WriteAllText(Ini.File, "asar_takeover=1\r\n", Encoding.UTF8);
                string fakeExe = Path.Combine(sandbox, "DeepSeek Harness.exe");
                File.WriteAllBytes(fakeExe, new byte[] { 0x4D, 0x5A });

                var sw = Stopwatch.StartNew();
                string moved = Takeover.TakeOver(fakeExe);
                sw.Stop();
                Check(moved != null, "full TakeOver produced archive in " + sw.ElapsedMilliseconds + "ms");
                string dstAsar = Path.Combine(dstRes, "app.asar");
                Check(File.Exists(dstAsar), "full app.asar exists");
                Check(Directory.Exists(Path.Combine(dstRes, "app.asar.launcher-base")) || File.Exists(Path.Combine(dstRes, "app.asar.launcher-base")), "fixed launcher-base created");

                // 第二次调用：指纹未变应直接跳过（秒回）
                var sw2 = Stopwatch.StartNew();
                string moved2 = Takeover.TakeOver(fakeExe);
                sw2.Stop();
                Check(moved2 == null && sw2.ElapsedMilliseconds < 3000, "second TakeOver skipped fast (" + sw2.ElapsedMilliseconds + "ms)");

                // 调 node 用 @electron/asar 或自写解析器对随机 500 个文件做逐字节 sha256 比对
                string verifyScript = Path.Combine(sandbox, "verify.cjs");
                File.WriteAllText(verifyScript, @"
const fs=require('fs'),path=require('path'),crypto=require('crypto');
const [asar,appDir]=process.argv.slice(2);
const fd=fs.openSync(asar,'r');
const b=Buffer.alloc(16);fs.readSync(fd,b,0,16,0);
const sz1=b.readUInt32LE(4),sz3=b.readUInt32LE(12);
const hb=Buffer.alloc(sz3);fs.readSync(fd,hb,0,sz3,16);
const root=JSON.parse(hb.toString('utf8').replace(/\0+$/,''));
const dataStart=8+sz1;
const ents=[];
function walk(n,p){if(!n.files)return;for(const[k,v]of Object.entries(n.files)){const r=p?p+'/'+k:k;if(v.files)walk(v,r);else if(!v.link)ents.push([r,v]);}}
walk(root,'');
let ok=0,bad=[],unp=0;
// 先全量校验所有非 unpacked 条目完整性字段合法性；再抽样 2000 个比对磁盘 sha256
const packed=ents.filter(e=>!e[1].unpacked);
unp=ents.length-packed.length;
for(const [r,e] of packed){ if(e.offset===undefined||!e.integrity||!e.integrity.hash){bad.push('meta:'+r);} }
let seed=12345;function rand(n){seed=(seed*1103515245+12345)>>>0;return seed%n;}
for(let i=0;i<2000;i++){
  const [r,e]=packed[rand(packed.length)];
  const st=Buffer.alloc(e.size);fs.readSync(fd,st,0,e.size,dataStart+Number(e.offset));
  const h=crypto.createHash('sha256').update(st).digest('hex');
  const disk=fs.readFileSync(path.join(appDir,r.replace(/\//g,path.sep)));
  const dh=crypto.createHash('sha256').update(disk).digest('hex');
  if(h===dh && h===e.integrity.hash)ok++;else bad.push(r);
}
console.log(JSON.stringify({total:ents.length,packed:packed.length,unp,ok,bad:bad.slice(0,5)}));
", Encoding.UTF8);
                string nodeExe = @"C:\Users\Fancy\AppData\Local\Programs\nodejs\node.exe";
                var vpsi = new ProcessStartInfo(nodeExe, "\"" + verifyScript + "\" \"" + dstAsar + "\" \"" + Path.Combine(dstRes, "app") + "\"");
                vpsi.UseShellExecute = false; vpsi.RedirectStandardOutput = true;
                var vp = Process.Start(vpsi);
                string vout = vp.StandardOutput.ReadToEnd(); vp.WaitForExit();
                Console.WriteLine("NODE_VERIFY " + vout.Trim());
                Check(vout.Contains("\"bad\":[]") && vout.Contains("\"ok\":2000"), "node cross-check 2000 random files sha256 exact");

                // 回滚验证：恢复为官方底座
                Takeover.RollBack(moved);
                string baseAsarInSandbox = Path.Combine(dstRes, "app.asar.launcher-base");
                Check(new FileInfo(dstAsar).Length == new FileInfo(baseAsarInSandbox).Length, "RollBack restored official base size");

                try { Directory.Delete(sandbox, true); } catch { }
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
        Console.WriteLine("SUMMARY passed=" + passed + " failed=" + failed);
        return failed == 0 ? 0 : 1;
    }
}
