using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LauncherCore
{
    // launcher.ini：极简 key=value，值里不带 # ; 注释（写入时整行替换，注释会丢）
    // 当前只有两个键：mascot（clawd / deepy）、cardsize 之类不留；挂件已移除
    internal static class Ini
    {
        public static string File;

        static string[] Read()
        {
            try { if (File != null && System.IO.File.Exists(File)) return System.IO.File.ReadAllLines(File, Encoding.UTF8); }
            catch { }
            return new string[0];
        }

        public static string Get(string key, string def)
        {
            string[] rows = Read();
            for (int i = 0; i < rows.Length; i++)
            {
                string s = rows[i];
                if (s == null) continue;
                s = s.Trim();
                if (s.Length == 0 || s[0] == '#' || s[0] == ';') continue;
                int p = s.IndexOf('=');
                if (p <= 0) continue;
                if (!string.Equals(s.Substring(0, p).Trim(), key, StringComparison.OrdinalIgnoreCase)) continue;
                return s.Substring(p + 1).Trim();
            }
            return def;
        }

        public static void Set(string key, string val)
        {
            List<string> rows = new List<string>();
            bool hit = false;
            string[] old = Read();
            for (int i = 0; i < old.Length; i++)
            {
                string s = old[i] == null ? "" : old[i];
                string t = s.Trim();
                int p = t.IndexOf('=');
                if (p > 0 && string.Equals(t.Substring(0, p).Trim(), key, StringComparison.OrdinalIgnoreCase))
                {
                    if (!hit) rows.Add(key + "=" + val);
                    hit = true;
                    continue;
                }
                rows.Add(s);
            }
            if (!hit) rows.Add(key + "=" + val);
            try
            {
                System.IO.File.WriteAllLines(File, rows.ToArray(), new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
