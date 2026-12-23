using System;
using System.Collections.Generic;

namespace DshLauncher
{
    // 安全中心注册信息的纯判定层：不访问 WMI / 注册表，方便用固定样本逐条验证分支。
    internal enum AntivirusKind
    {
        DefenderActive,
        Disabled,
        ThirdParty,
        Unknown
    }

    internal sealed class AntivirusProductInfo
    {
        public string Name = "";
        public int State;
        public bool IsDefender;
        // productState 的 0x0000F000 是实时防护状态位：0x0000 关闭、0x1000 开启、
        // 0x2000 休眠（Snoozed）、0x3000 过期。只有 0x1000 才算启用；不能用 != 0 判断。
        public bool Enabled { get { return (State & 0xF000) == 0x1000; } }
    }

    internal sealed class AntivirusDecision
    {
        public AntivirusKind Kind;
        public List<string> ThirdPartyNames = new List<string>();
        public string Signature = "";
    }

    internal static class AntivirusClassifier
    {
        // SecurityCenter2 的 productState 用 0x0000F000 这四位表示实时防护状态（见上面 Enabled）。
        public static bool LooksLikeDefender(string name, string path)
        {
            string n = (name ?? "").Trim().ToLowerInvariant();
            string p = (path ?? "").Trim().ToLowerInvariant();
            if (p.StartsWith("windowsdefender://", StringComparison.Ordinal)) return true;
            return n.IndexOf("windows defender", StringComparison.Ordinal) >= 0
                || n.IndexOf("microsoft defender", StringComparison.Ordinal) >= 0;
        }

        // defenderRuntimeOn 来自实时查询 root\Microsoft\Windows\Defender 的 MSFT_MpComputerStatus：
        // true/false 是 Defender 当前真实状态，null 表示该实时查询不可用、只能参考安全中心快照。
        // 本机实测安全中心记录可能是旧快照（timestamp 停留在数天前），所以 Defender 分支以实时状态为准。
        public static AntivirusDecision Decide(IList<AntivirusProductInfo> products, bool queryOk, bool? defenderRuntimeOn)
        {
            var decision = new AntivirusDecision();
            if (!queryOk)
            {
                decision.Kind = AntivirusKind.Unknown;
                decision.Signature = "unknown";
                return decision;
            }

            bool defenderListed = false;
            bool defenderScEnabled = false;
            var names = new List<string>();
            if (products != null)
            {
                foreach (AntivirusProductInfo p in products)
                {
                    if (p == null) continue;
                    string name = (p.Name ?? "").Trim();
                    if (name.Length == 0) name = "未命名安全软件";
                    if (p.IsDefender)
                    {
                        defenderListed = true;
                        if (p.Enabled) defenderScEnabled = true;
                    }
                    else if (p.Enabled)
                    {
                        if (!names.Contains(name)) names.Add(name);
                    }
                }
            }

            if (names.Count > 0)
            {
                names.Sort(StringComparer.OrdinalIgnoreCase);
                decision.Kind = AntivirusKind.ThirdParty;
                decision.ThirdPartyNames = names;
                decision.Signature = "third:" + string.Join(" / ", names.ToArray());
                return decision;
            }
            bool defenderEnabled = defenderRuntimeOn.HasValue ? defenderRuntimeOn.Value : defenderScEnabled;
            if (defenderEnabled)
            {
                decision.Kind = AntivirusKind.DefenderActive;
                decision.Signature = "defender";
                return decision;
            }

            // Defender 已列出但实时防护位关闭，或机器没有任何已注册且启用的杀毒：都无需写 Defender 排除。
            decision.Kind = AntivirusKind.Disabled;
            decision.Signature = defenderListed ? "defender-disabled" : "none-active";
            return decision;
        }
    }
}
