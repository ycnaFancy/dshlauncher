namespace DshLauncher
{
    // 最后兜底的空白配置模板（全空 = 不检查更新、不连排队服务）。
    // build.bat 优先用 DSH_UPDATE_BASE 环境变量，其次 public / pure / local 配置，全都没有才回到本文件；
    // 完整顺序见 BUILD.md 的「BuildConfig 怎么选」。
    internal static class BuildConfig
    {
        public const string UpdateBase = "";
        // GitHub OAuth App (Device Flow) 的 client_id；在 launcher.ini 里也能用 github_client_id 覆盖。
        public const string GitHubClientId = "";
        // 免费远程操作排队服务地址；在 launcher.ini 里用 queue_url 覆盖。
        public const string QueueBase = "http://127.0.0.1:8787";
        // 群主端管理页的 ADMIN_TOKEN。仓库里的模板必须留空；本机发布构建写在 BuildConfig.local.cs（已 gitignore）里。
        public const string AdminToken = "";
    }
}
