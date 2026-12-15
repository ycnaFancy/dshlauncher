namespace DshLauncher
{
    // 公开构建配置：不含 ADMIN_TOKEN（用户端 exe 内不能出现管理 token）。
    // 群主专用构建用 BuildConfig.local.cs（已 gitignore）。
    internal static class BuildConfig
    {
        public const string UpdateBase = "http://114-55-151-46.sslip.io";
        public const string GitHubClientId = "YOUR_GITHUB_OAUTH_CLIENT_ID";
        public const string QueueBase = "http://queue.114-55-151-46.sslip.io";
        public const string AdminToken = "";
    }
}
