# 从源码构建

## 依赖

| 需要 | 说明 |
| --- | --- |
| Windows 10/11 x64 | 程序是 WinForms，只跑 Windows |
| .NET Framework 4.x | 系统自带。编译器用 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` |
| Node.js（可选） | 只有内存维护脚本 `mem-guard.mjs` 与 `tools\verify-update-chain.mjs` 需要；本地编译 exe 不需要它 |

不需要 Visual Studio、不需要 NuGet 还原、没有 `.csproj`／`.sln` —— 一个 `build.bat` 直接调 `csc.exe`。

## 两个版本怎么编

| 版本 | 产物 | 命令（在 cmd 里跑） |
| --- | --- | --- |
| 纯净版（默认） | `dshlauncher.exe` | `build.bat` |
| 教程版 | `dshlauncher-tutorial.exe` | `set PURE_BUILD=0 && set OUT=dshlauncher-tutorial.exe && build.bat` |
| 群主端（教程版 + 管理界面） | 自定义 `OUT` | `set PURE_BUILD=0 && set ADMIN_BUILD=1 && set OUT=xxx.exe && build.bat` |

- `PURE_BUILD` 不设时默认 `1`（纯净版：不编译教程/排队/Star 校验，不嵌入 `steps.json`）。
- `OUT` 不设时默认 `dshlauncher.exe`，所以编教程版务必同时设 `OUT`，否则会覆盖纯净版产物。
- `ADMIN_BUILD=1` 且非纯净版时才额外编译 `src\AdminForm.cs` 并定义 `ADMIN_BUILD` 符号；只有配了 `BuildConfig.local.cs`（含 `AdminToken`）时管理页才可用。
- 第一个参数可选图标：`build.bat`（deepy，蓝鲸）或 `build.bat clawd`（橙狼）。

`build.bat` 做的事：

1. 检查 `csc.exe`、`mascot\m.deepy.ico`、`src\DSHLauncher.cs`、`tutorial-assets\steps.json` 是否存在，缺一个就退出。
2. 把 `mascot\*.png`、`mascot\*.ico`、`mem-guard.mjs` 全部作为嵌入资源编进 exe（`/resource:`）；教程版（`PURE_BUILD=0`）再把 `tutorial-assets\steps.json` 嵌进去。教程附件（zip、txt 等）**不**内嵌，运行时下载并校验 SHA-256。
3. 按下面的顺序确定 `BuildConfig`（更新源、排队服务、OAuth/管理配置）参与编译。
4. 调 `csc.exe` 编译 `SOURCES` 列表中的源文件：
   - 公共：`DSHLauncher.cs`、`UiKit.cs`、`Mascot.cs`、`Ini.cs`、`Updater.cs`、`AboutForm.cs`、`Takeover.cs`、`AsarArchive.cs`、`AvExclusion.cs`、`Accel.cs`、`TaskbarPinForm.cs`、`PeerWindows.cs`
   - 教程版再加：`TutorialForm.cs`、`WelcomeForm.cs`、`GitHubGate.cs`、`QueueForm.cs`
   - 管理版再加：`AdminForm.cs`
5. 编失败就把旧 exe 还原回去，不会留下半成品；编之前会先 `taskkill` 同名的 `OUT` 进程并把旧文件挪成 `.old`。

## BuildConfig 怎么选

仓库里现在带三份配置：`src\BuildConfig.public.cs`、`src\BuildConfig.pure.cs`、`src\BuildConfig.template.cs`；本机发布的 `src\BuildConfig.local.cs` 不入库（`.gitignore` 已排除）。

**纯净版（`PURE_BUILD=1`，默认）按这个顺序取第一份命中的：**

| 顺序 | 来源 | 内容 |
| --- | --- | --- |
| 1 | 环境变量 `DSH_UPDATE_BASE` | 在 `%TEMP%` 生成临时 `.cs` 参与编译、编完即删；`QueueBase` 与 `AdminToken` 为空 |
| 2 | `src\BuildConfig.pure.cs` | 只有更新源（自建的纯 IP 地址）；`QueueBase=""`、`GitHubClientId=""`、`AdminToken=""` —— 纯净版不连排队服务 |
| 3 | `src\BuildConfig.public.cs` | 公开预设：更新源与排队地址均为自建服务器，`AdminToken=""` |
| 4 | `src\BuildConfig.template.cs` | 全空模板（`UpdateBase=""`，排队地址指向 `http://127.0.0.1:8787`） |

**教程版（`PURE_BUILD=0`）按这个顺序取第一份命中的：**

| 顺序 | 来源 | 内容 |
| --- | --- | --- |
| 1 | 环境变量 `DSH_UPDATE_BASE` | 生成临时 `.cs`：`UpdateBase` 取环境变量，`GitHubClientId` 取 `GITHUB_CLIENT_ID`（缺省空）、`QueueBase` 取 `QUEUE_BASE`（缺省 `http://127.0.0.1:8787`）、`AdminToken` 取 `ADMIN_TOKEN`（缺省空） |
| 2 | `src\BuildConfig.local.cs`（仅 `ADMIN_BUILD=1`） | 群主端本地发布配置，可含 `AdminToken` |
| 3 | `src\BuildConfig.public.cs` | 公开预设：更新源/排队地址为自建服务器，`AdminToken=""`，`GitHubClientId` 为占位串 |
| 4 | `src\BuildConfig.local.cs`（非管理构建时兜底） | 同上文件，仅当 public 不存在时才会走到 |
| 5 | `src\BuildConfig.template.cs` | 全空模板 |

都取不到时 `UpdateBase` 为空，`Updater.Configured()` 返回 false，程序不检查更新，界面显示「未配置更新源」。

运行时还可以用 `launcher.ini` 的 `update_url=`（更新源）、`queue_url=`（排队服务）覆盖编译期地址，换镜像、换内网地址都不必重编译。`net_proxy=direct`（默认）绕过系统代理直连，`net_proxy=system` 跟随系统代理。

## 在 CI 里构建

`.github/workflows/build.yml` 在 GitHub 的 `windows-latest` 上跑同一份 `build.bat`：

- 先把仓库变量 `vars.DSH_UPDATE_BASE` 写成 `src\BuildConfig.local.cs`；变量为空时普通分支只警告，打 `v*` tag 则直接失败（防止发布包「检查更新永远未配置」）。
- 语法检查 `mem-guard.mjs` 与 `tools/verify-update-chain.mjs`。
- 更新链路自检（有更新源时）：`node tools/verify-update-chain.mjs --app dshlauncher-tutorial --expect-soft <当前版本> --lenient-net` —— 清单版本落后与境外 runner 连不上只算警告；验签失败、`app` 字段不匹配、包 404 才判红。
- 编译纯净版（`build.bat`）与教程版（`PURE_BUILD=0`、`OUT=dshlauncher-tutorial.exe`）。
- 校验两份产物的 `ProductName` 分别为 `DSH启动器` 与 `DSH启动器-教程版`，各自算 SHA-256 写进 `<文件名>.sha256`，上传为 workflow artifact。
- 打 tag 时用仓库自带 `GH_TOKEN` 把两份 exe 与两份 `.sha256` 附到对应的 GitHub Release（已存在则 `--clobber` 覆盖）。不打 tag 时只上传 artifact、不发 Release。

> 说明：CI 的 Release 附带的是 `vars.DSH_UPDATE_BASE` 构建出来的产物，`GitHubClientId` 等非更新源字段在该路径下是空的。本机发布脚本（`.tmp\publish-v*-github.mjs`）用冻结 dist 自己上传四个资产，两者不要混用同一版号。

## 本地验证

```bat
dshlauncher.exe
```

起来之后看四处：日志区是否打印 `--- 环境自检 ---`、点「启动」能否把 DSH 拉起来、底部「检查更新」的状态行、以及 `DSH-Launch.log` 里有没有「第 3 步：准备 profile 并按官方原包直启」这一行（默认 `asar_takeover=0` 时就是这个口径；开了合成归档则走合并路径）。

## 合成归档（`Takeover.cs`）的离线验证

`Takeover.cs` 只依赖 `Ini.Get` 与 `Log.W`，可以脱开主窗体，连同 `AsarArchive.cs` 与最小测试桩一起单独编一个 exe 来验：在临时目录造一份 `resources\app.asar`（官方底座）与 `resources\app\{package.json, lib\main.js}` 补丁目录，并在 `launcher.ini` 里显式设 `asar_takeover=1`。可验证的点：以官方底座合成单个 `app.asar` 并留下快照、补丁目录缺 `package.json` 或 `lib\main.js` 时跳过合并直接用现有归档、合成失败保留现有归档、窗口出现前退出时还原备份。测试桩里若已有一份 `Ini`，不要再把 `src\Ini.cs` 一起带上（会撞 `CS0101`）。默认 `asar_takeover=0` 时这条路径不触发，归档读写本身由 `tests\TestAsarArchive.cs` 覆盖。
