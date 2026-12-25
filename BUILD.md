# 从源码构建

## 依赖

| 需要 | 说明 |
| --- | --- |
| Windows 10/11 x64 | 程序是 WinForms，只跑 Windows |
| .NET Framework 4.x | 系统自带。编译器用 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` |
| Node.js（可选） | 只有内存维护脚本 `mem-guard.mjs` 需要；没有也不影响启动 |

不需要 Visual Studio、不需要 NuGet 还原、没有 `.csproj`／`.sln` —— 一个 `build.bat` 直接调 `csc.exe`。

## 一条命令

```bat
build.bat
```

产物是当前目录的 `dshlauncher.exe`。加参数选图标：

```bat
build.bat          :: exe 图标 = deepy（蓝鲸）
build.bat clawd    :: exe 图标 = clawd（橙狼）
```

`build.bat` 做的事：

1. 检查 `csc.exe`、`mascot\m.deepy.ico`、`src\DSHLauncher.cs` 是否存在，缺一个就退出。
2. 把 `mascot\*.png`、`mascot\*.ico`、`mem-guard.mjs` 全部作为嵌入资源编进 exe（`/resource:`）。
3. 按下面的顺序确定更新源地址，生成 `BuildConfig` 参与编译。
4. 调 `csc.exe` 编译 `SOURCES` 列表中的源文件（`DSHLauncher.cs`、`UiKit.cs`、`Mascot.cs`、`Ini.cs`、`Updater.cs`、`AboutForm.cs`、`Takeover.cs`、`AsarArchive.cs`、`PeerWindows.cs` 等；非纯净版再加 `TutorialForm.cs` / `WelcomeForm.cs` / `GitHubGate.cs` / `QueueForm.cs`，管理版再加 `AdminForm.cs`）+ `BuildConfig`。
5. 编失败就把旧 exe 还原回去，不会留下半成品。

## 更新源地址怎么进构建

仓库里**不含任何真实地址**。三级回落，优先级从高到低：

| 来源 | 用法 | 是否入库 |
| --- | --- | --- |
| 环境变量 `DSH_UPDATE_BASE` | `set DSH_UPDATE_BASE=https://你的域名 && build.bat`，生成临时 `.cs` 参与编译、编完即删 | 否 |
| `src\BuildConfig.local.cs` | 本机发布专用，手写一份同结构的类 | 否（`.gitignore` 已排除） |
| `src\BuildConfig.template.cs` | 仓库内的模板，`UpdateBase` 为空 | 是 |

三者都没有时 `UpdateBase` 为空，`Updater.Configured()` 返回 false，程序一次请求都不发，界面显示「未配置更新源」。

运行时还可以用 `launcher.ini` 的 `update_url=` 覆盖，优先级最高 —— 换镜像、换内网地址都不必重编译。

## 在 CI 里构建

`.github/workflows/build.yml` 在 GitHub 的 `windows-latest` 上跑同一个 `build.bat`，然后：

- 校验 exe 的 `ProductName` / `FileDescription` 是 `DSH启动器`（签名要求元数据固定）
- 算 SHA-256 并写进构建摘要与 `dshlauncher.exe.sha256`
- 打 `v*` tag 时要求 `vars.DSH_UPDATE_BASE` 已配置，否则直接失败（防止编出「检查更新永远显示未配置」的发布包）
- 打 tag 时把 exe 与摘要附到对应的 Release

## 本地验证

```bat
dshlauncher.exe
```

起来之后看四处：日志区是否打印 `--- 环境自检 ---`（第 4 段是 `app.asar` 的状态）、点「启动」能否把 DSH 拉起来、底部「检查更新」的状态行、以及 `DSH-Launch.log` 里有没有「第 3 步：准备 profile 与单归档 app.asar」这一行。

## 接管逻辑的离线验证

`Takeover.cs` 只依赖 `Ini.Get` 与 `Log.W`，可以脱开主窗体单独编一个 exe 跑：在同目录造一份 `resources\app.asar`（随便写点内容）与 `resources\app\{package.json, lib\main.js}`，然后分别验四种情形 —— 正常接管后归档消失、回退后归档回来、解包目录缺 `lib\main.js` 时不接管、同一秒内二次接管加 `-2` 后缀。编的时候不要把 `src\Ini.cs` 一起带上（测试桩里已经有一份 `Ini`，会撞 `CS0101`）。
