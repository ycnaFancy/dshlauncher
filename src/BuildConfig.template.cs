namespace DshLauncher
{
    // 编译期配置模板 —— 仓库里只有这一份，UpdateBase 是空字符串。
    //
    // build.bat 的三级回落：
    //   1) 环境变量 DSH_UPDATE_BASE   set DSH_UPDATE_BASE=https://your.host  &&  build.bat
    //      （生成临时 cs 参与编译，编完即删，磁盘上不留明文地址）
    //   2) src\BuildConfig.local.cs  本机发布专用，已被 .gitignore 排除
    //   3) 本文件 —— UpdateBase 为空 = 不检查更新，界面显示「未配置更新源」，不报错、不发请求
    //
    // 运行时还可以用 launcher.ini 的 update_url= 覆盖，优先级最高。
    //
    // 也可以直接用环境变量注入，不必写文件（publish 前执行一次，见 _tools\publish.py）：
    //     set DSH_UPDATE_BASE=https://你的更新源域名  &&  build.bat
    // 两种方式同时存在时，本文件里的字面量优先。
    internal static class BuildConfig
    {
        public const string UpdateBase = "";
    }
}
