using System;
using System.Collections.Generic;
using System.IO;
using DshLauncher;

// 独立测试入口（不参与 build.bat）：用固定的 SecurityCenter2 样本验证判定层，
// 再验证放行提示的文案、一次性标记以及本机真实注册信息。
internal static class TestAntivirusDecision
{
    static int passed;
    static int failed;

    static void Check(bool condition, string name)
    {
        if (condition) { passed++; Console.WriteLine("PASS " + name); }
        else { failed++; Console.WriteLine("FAIL " + name); }
    }

    static AntivirusProductInfo P(string name, int state, bool defender)
    {
        var p = new AntivirusProductInfo();
        p.Name = name;
        p.State = state;
        p.IsDefender = defender;
        return p;
    }

    static int Main()
    {
        const int EN = 0x1000;
        var defenderOn = P("Windows Defender", 0x61100, true);
        var defenderOff = P("Windows Defender", 0x60100, true);
        var defenderSnoozed = P("Windows Defender", 0x62100, true);
        var huorong = P("火绒安全软件", EN, false);
        var qihu = P("360安全卫士", EN, false);

        AntivirusDecision d = AntivirusClassifier.Decide(new List<AntivirusProductInfo>(), false, true);
        Check(d.Kind == AntivirusKind.Unknown && d.Signature == "unknown", "query failure is Unknown, never assumed Defender");

        d = AntivirusClassifier.Decide(new List<AntivirusProductInfo>(), true, null);
        Check(d.Kind == AntivirusKind.Disabled && d.Signature == "none-active", "empty SecurityCenter list is Disabled");

        d = AntivirusClassifier.Decide(new List<AntivirusProductInfo> { defenderOff }, true, false);
        Check(d.Kind == AntivirusKind.Disabled && d.Signature == "defender-disabled", "Defender without realtime bit is Disabled");

        d = AntivirusClassifier.Decide(new List<AntivirusProductInfo> { defenderOn }, true, true);
        Check(d.Kind == AntivirusKind.DefenderActive && d.Signature == "defender", "enabled Defender is DefenderActive");

        d = AntivirusClassifier.Decide(new List<AntivirusProductInfo> { defenderSnoozed }, true, false);
        Check(d.Kind == AntivirusKind.Disabled, "Snoozed state nibble is not treated as enabled");

        d = AntivirusClassifier.Decide(new List<AntivirusProductInfo> { defenderSnoozed }, true, true);
        Check(d.Kind == AntivirusKind.DefenderActive, "live Defender runtime report overrides a stale Snoozed Security Center snapshot");

        d = AntivirusClassifier.Decide(new List<AntivirusProductInfo> { defenderOn }, true, false);
        Check(d.Kind == AntivirusKind.Disabled, "live Defender runtime Off overrides a stale On Security Center snapshot");

        d = AntivirusClassifier.Decide(new List<AntivirusProductInfo> { defenderOn }, true, null);
        Check(d.Kind == AntivirusKind.DefenderActive, "Security Center On is the fallback when Defender runtime query is unavailable");

        d = AntivirusClassifier.Decide(new List<AntivirusProductInfo>(), true, true);
        Check(d.Kind == AntivirusKind.DefenderActive, "live Defender runtime On works even when Security Center omitted its row");

        d = AntivirusClassifier.Decide(new List<AntivirusProductInfo> { qihu, defenderOn, huorong, huorong }, true, true);
        Check(d.Kind == AntivirusKind.ThirdParty, "third-party wins over Defender when both report enabled");
        Check(d.ThirdPartyNames.Count == 2 && d.ThirdPartyNames[0] == "360安全卫士" && d.ThirdPartyNames[1] == "火绒安全软件", "third-party names are distinct and stable-sorted");
        Check(d.Signature == "third:360安全卫士 / 火绒安全软件", "third-party signature identifies exact vendor set");

        d = AntivirusClassifier.Decide(new List<AntivirusProductInfo> { P("火绒安全软件", 0x100, false), defenderOn }, true, true);
        Check(d.Kind == AntivirusKind.DefenderActive && d.ThirdPartyNames.Count == 0, "a disabled third-party product is not treated as active");

        d = AntivirusClassifier.Decide(new List<AntivirusProductInfo> { P("火绒安全软件", 0x2000, false) }, true, false);
        Check(d.Kind == AntivirusKind.Disabled, "a snoozed third-party product is not treated as active");

        d = AntivirusClassifier.Decide(new List<AntivirusProductInfo> { defenderOff, huorong }, true, false);
        Check(d.Kind == AntivirusKind.ThirdParty && d.Signature == "third:火绒安全软件", "third-party active with Defender off is ThirdParty");

        d = AntivirusClassifier.Decide(new List<AntivirusProductInfo> { P(" ", EN, false) }, true, null);
        Check(d.Kind == AntivirusKind.ThirdParty && d.Signature == "third:未命名安全软件", "blank vendor name still classified as unknown third-party, not Defender");

        Check(AntivirusClassifier.LooksLikeDefender("Windows Defender", ""), "Defender display name");
        Check(AntivirusClassifier.LooksLikeDefender("Microsoft Defender Antivirus", ""), "Defender renamed display name");
        Check(AntivirusClassifier.LooksLikeDefender("something", @"windowsdefender://"), "Defender signed provider path");
        Check(!AntivirusClassifier.LooksLikeDefender("火绒安全软件", @"C:\Program Files\Huorong\sysdiag\bin\scenter.exe"), "third-party is not Defender");
        Check(!AntivirusClassifier.LooksLikeDefender("360 Total Security", ""), "360 is not Defender");

        string root = AppDomain.CurrentDomain.BaseDirectory;
        Ini.File = Path.Combine(root, "test-ini-" + Guid.NewGuid().ToString("N") + ".txt");
        const string dsh = @"D:\Apps Folder with spaces\DSH\DeepSeek Harness.exe";
        const string self = @"D:\Apps 程序\DSH 启动器\dshlauncher.exe";
        var third = new AntivirusDecision();
        third.Kind = AntivirusKind.ThirdParty;
        third.Signature = "third:360安全卫士 / 火绒安全软件";
        third.ThirdPartyNames = new List<string> { "360安全卫士", "火绒安全软件" };
        string first = DefenderExclusions.BuildManualNotice(third, dsh, self);
        Check(first != null && first.Contains("360安全卫士") && first.Contains("火绒安全软件"), "third-party notice names detected products");
        Check(first != null && first.Contains(dsh) && first.Contains(self), "third-party notice lists both exact paths");
        Check(first != null && first.Contains("不会关闭") && first.Contains("不会修改") && first.Contains("信任区或白名单"), "third-party notice sets manual-whitelist expectation without claiming auto fix");
        Check(first != null && first.Contains("不使用 Windows Defender 的排除项"), "third-party notice explains Defender exclusions do not apply");
        Check(DefenderExclusions.BuildManualNotice(third, dsh, self) == null, "same vendor set and paths shown only once");
        string saved = Ini.Get("av_manual_notice", "");
        Check(saved == third.Signature + "|" + dsh + "|" + self && saved.IndexOf('\n') < 0 && saved.IndexOf('\r') < 0, "one-time marker is single-line and bound to vendor set plus both paths");

        var changed = new AntivirusDecision();
        changed.Kind = AntivirusKind.ThirdParty;
        changed.Signature = "third:火绒安全软件";
        changed.ThirdPartyNames = new List<string> { "火绒安全软件" };
        Check(DefenderExclusions.BuildManualNotice(changed, dsh, self) != null, "a different vendor set gets its own notice");

        var unknown = new AntivirusDecision();
        unknown.Kind = AntivirusKind.Unknown;
        unknown.Signature = "unknown";
        // 上面刚写过火绒的 key，这里改路径以验证未知分支文案本身。
        string unknownText = DefenderExclusions.BuildManualNotice(unknown, dsh, self + ".unknown");
        Check(unknownText != null && unknownText.Contains("未能确认") && unknownText.Contains("没有自动添加任何排除项"), "unknown/query-failed notice never claims a fix");
        Check(unknownText != null && unknownText.Contains(dsh) && unknownText.Contains(self + ".unknown"), "unknown notice still gives actionable manual paths");
        try { File.Delete(Ini.File); } catch { }

        string error;
        AntivirusDecision real = DefenderExclusions.DetectAntivirus(out error);
        Console.WriteLine("HOST kind=" + real.Kind + " signature=" + real.Signature + " error=" + error);
        Check(real.Kind == AntivirusKind.DefenderActive && real.Signature == "defender", "real SecurityCenter2 plus Defender runtime query on this machine detects active Defender");

        Console.WriteLine("RESULT passed=" + passed + " failed=" + failed);
        return failed == 0 ? 0 : 1;
    }
}
