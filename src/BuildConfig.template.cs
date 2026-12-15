namespace DshLauncher
{
    // 编译期配置模板 —— 仓库里只有这一份。
    // build.bat 的回落顺序：DSH_UPDATE_BASE 环境变量 → src\BuildConfig.local.cs → 本文件。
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