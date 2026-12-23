using System;

namespace DshLauncher
{
    // 测试入口不链接主窗体；只提供 DefenderExclusions 需要的最小日志桩。
    internal static class Log
    {
        public const int KindNormal = 0;
        public const int KindGood = 1;
        public const int KindBad = 2;
        public const int KindDim = 3;
        public static void W(string msg, int kind) { }
    }
}
