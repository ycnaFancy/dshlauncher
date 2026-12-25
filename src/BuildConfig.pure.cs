namespace DshLauncher
{
    // 纯净版专用构建配置：只带更新源 UpdateBase（供「检查更新」读 dshlauncher-pure.json），
    // 不含任何排队 / Star 校验 / 管理 Token 地址或凭据。
    internal static class BuildConfig
    {
        public const string UpdateBase = "http://114.55.151.46";
        public const string GitHubClientId = "";
        public const string QueueBase = "";
        public const string AdminToken = "";
    }
}
