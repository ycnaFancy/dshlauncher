# 隐私政策 · DSH启动器

适用版本：v5.9.48 及以后（更早版本历史行为见 Git 记录）。最后更新：2026-12-31。

DSH启动器（下称「本程序」）是一个 Windows 桌面启动器，只在你自己的电脑上运行。它没有账号体系、没有云端账号资料、没有遥测。

本程序有两个构建：**教程版**（`dshlauncher-tutorial.exe`）带修电脑教程、Star 校验、附件下载与远程排队；**纯净版**（`dshlauncher.exe`）只有启动、换形象、关于与检查更新。下文凡标注「教程版」的条目，纯净版一概没有。

## 一、本程序会向网络发送什么

都是发往你自己配置的更新源（`launcher.ini` 的 `update_url`，或编译时注入的地址）与排队服务（`launcher.ini` 的 `queue_url`，或编译时注入的 `QueueBase`），除非特别注明是 GitHub：

| 时机 | 请求 | 内容 |
| --- | --- | --- |
| 每次启动，静默一次 | `GET <更新源>/updates/` 下对应版本身份的清单（教程版 `dshlauncher-tutorial.json`，纯净版 `dshlauncher-pure.json`） | 请求头只有 `User-Agent: update-check/1` 与 `Accept: application/json`，不带 Cookie、不带设备标识 |
| 你点了「发现新版本」弹窗的「是」 | `GET <清单里给出的 exe 地址>` | 同上 |
| 教程版：解锁 Star 校验（打开教程页且本地记着用户名时自动复核一次，或点「检查」时） | `POST <排队服务>/api/star/check`，JSON 为 `{"username":"你填的 GitHub 用户名","clientId":"匿名客户端 id"}` | 服务端代查 GitHub 公开的 Star 列表并登记该用户名；**本程序不获取也不保存你的 GitHub 密码、token 或 OAuth 授权**，你也不需要在本机装 git 或登录 GitHub |
| 教程版：下载某一步的附件（你点下载时） | `GET` 步骤数据里给出的附件地址（自建镜像或 GitHub Release 资产） | 边下边算 SHA-256，校验通过才写到你选择的位置 |
| 教程版：远程排队（只有你打开「远程排队」窗口时） | 每 3 秒 `GET <排队服务>/api/status?ticket=<票据>`；打开窗口时 `GET /api/milestones?limit=20`；点「加入/恢复/立即响应/离开」时 `POST /api/join`、`/api/reclaim`、`/api/respond`、`/api/leave` | JSON 里只有：匿名 `clientId`（本机生成的随机 GUID）、你选填的昵称、当前排队票据、所选时段。关掉排队窗口即停止轮询 |

除此之外不发送任何东西：没有统计、没有崩溃上报、没有使用行为采集、没有硬件指纹。感谢页、关于页、教程页里的仓库链接只会在你点击时用系统浏览器打开，本程序本身不请求那个地址。

想关掉启动时的自动检查：在 `launcher.ini` 里写 `check_update=0`。之后启动不再发任何更新请求（手动点底部「检查更新」仍会发一次 —— 那是你明确发起的）。想彻底关掉更新：再把 `update_url` 留空，或用 `DSH_UPDATE_BASE` 未配置的方式构建（仓库模板 `BuildConfig.template.cs` 的 `UpdateBase` 就是空串）。此时 `Updater.Configured()` 返回 false，状态行显示「未配置更新源」。

## 二、本程序在本机写下什么

全部落在 exe 同目录、`%APPDATA%\dshlauncher\` 与 `%TEMP%`，不上传：

- `launcher.ini` —— 你的偏好与状态：吉祥物形象、挂件坐标、感谢页状态、`dsh_exe` 自定义路径、`update_url`、`queue_url`、`check_update`、`net_proxy`、`av_exclusion*`、`accel_*`、`asar_*`、`taskbar_pin_noremind`、`welcome_*`，以及教程版的 `queue_client_id`、`queue_ticket`、`queue_name`、`queue_notified`、`github_user`、`github_login`。纯文本 `key=value`。当前流程不写 `github_token`（旧版 Device Flow 遗留键）。
- `DSH-Launch.log` —— 启动流程日志，UTF-8，每次启动追加。只记步骤、路径、错误原因，不记任何会话内容。
- `Fancy\` —— 你把 DeepSeek Harness 的 Chromium 用户数据目录指到这里（通过 `--user-data-dir`）。这个目录属于 DSH 本身，里面是它的 Cookie、LocalStorage、会话缓存。本程序对它只做四件事，全部发生在启动瞬间：建出空目录、「环境自检」时数一下文件总数、看一眼有没有 `Local State` 这个文件名、读 `DevToolsActivePort` 的第一行拿到实际端口。

  **不读取 Cookie、不读取 LocalStorage、不读取会话内容、不解析数据库**，也不把这个目录里的任何内容写进日志或发到任何地方。
- `mem-guard.mjs` —— 首次运行从 exe 内嵌资源释放一份到同目录（可自行替换、可删除）。
- `%APPDATA%\dshlauncher\client.id` —— 教程版首次做 Star 校验或排队时生成的匿名客户端 GUID（与 `launcher.ini` 里的 `queue_client_id` 同一份，跨 exe 目录、跨版本保持稳定，保证同一个 GitHub 用户名不会因为换目录被重复使用）。
- `%TEMP%\update_*.bat` / `update_*.fail` —— 仅在你确认更新时出现，用于替换运行中的 exe；替换完成或失败后即删。
- `%TEMP%\dshlauncher-av-*.ps1` —— 仅在本程序写入 Defender 排除项时出现的临时脚本（见第三节），执行后立即删除。
- 任务栏固定项 —— 本程序启动后会检查自己是否已固定到任务栏，没有就询问一次；你同意后才会在 `%APPDATA%\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar` 写一个快捷方式，选「以后不再提醒」则只写 `launcher.ini` 的 `taskbar_pin_noremind=1`。
- DeepSeek Harness 安装目录下的 `resources\` —— **默认不碰**（`asar_takeover` 默认 0，直接用官方 `resources\app.asar` 原包）。只有你在 `launcher.ini` 里显式写 `asar_takeover=1` 时，才会把 `resources\app\` 里的补丁文件合并进单个 `app.asar`：首次合成前把官方原归档备份为 `app.asar.launcher-base`（作为底座固定下来），在 `resources\.asar-merge-snap.txt` 留下合并快照；替换是原子 Move，若 DSH 在窗口出现前退出则用备份还原。此时若还没关 `asar_prewarm`（默认 1），DSH 未运行时会闲时预合成。历史遗留的 `app.asar.pre-merge` / `app.asar.disabled-*` 不会被自动删除。把 `asar_takeover` 设回 0、再把 `app.asar.launcher-base` 复制回 `app.asar` 即可恢复官方原状。

卸载：删掉 exe 与上面这些文件/目录即可，本程序不写注册表项、不装服务、不留计划任务。

## 三、本程序对系统中其他程序做什么

本程序存在的唯一目的就是把你本机已安装的 DeepSeek Harness 拉起来，因此会：

- 读取本机进程列表，按名字找 `DeepSeek Harness.exe` / `node.exe`（`System.Management` 的 `Win32_Process` 查询，只读进程名与命令行）；也读卸载表与开始菜单快捷方式来定位 DSH。
- 以子进程方式启动 DSH，并传入一个独立的用户数据目录和本机回环调试端口，经 `127.0.0.1` 读取页面结构用于判断界面是否已经画完（详见 [INTERNALS.md](INTERNALS.md)「启动流程」「界面判据」）。
- 对已存在的 DSH 窗口调用 `ShowWindowAsync(SW_MAXIMIZE)`，即最大化。不改它的标题、不注入输入。
- 可选地拉起 `mem-guard.mjs`（Node.js），由它经本机回环端口请求该 DSH 实例释放空闲内存（v5.9.39 起延后到界面就绪后再挂）。不需要就把这个文件删掉，或让 `node.exe` 不在 PATH 上，启动照常进行。
- 加速层 B（`accel_layer`，默认开）：只对启动器自己拉起的 DSH 进程树把调度优先级调到 AboveNormal，并在后台把 `resources\app.asar` 顺序读一遍预热系统文件缓存；只影响本次启动的调度与缓存，不改 DSH 文件，也不改系统配置。
- **写入 Windows Defender 排除项**（`av_exclusion`，默认开；`av_exclusion=0` 可关）：启动前调用 PowerShell 的 `Get-MpPreference` / `Add-MpPreference`，把 DSH 安装目录、其 `resources` 子目录、DSH 程序 `DeepSeek Harness.exe` 与启动器自身 exe 加入 Defender 的**排除路径**，并把 DSH 与启动器 exe 加入**排除进程**（`av_exclusion_proc=0` 可单独只关进程排除）。同一组目标成功写入一次后记在 `launcher.ini` 的 `av_excl_done`，之后不再重复写。
  - 非管理员导致写不进去时，程序会在界面上**弹窗询问是否提权**：你点「是」才以管理员身份（系统 UAC 弹框）重新执行本程序写一次排除项；你点「否」或提权失败则照常启动。
  - 没装 Defender、被第三方杀软拦截或调用超时时，只落日志、不阻塞启动。火绒 / 360 / 卡巴 / 迈克菲等第三方杀软没有公开的自动化接口，本程序只给手动放行指引，不会去改它们的设置。
  - 本程序**不会**查询 Windows 安全中心的 WMI（`root\SecurityCenter2`），也不会注入或修改 DSH 与其他程序的代码。

所有与 DSH 的通信都走 `127.0.0.1` 回环，不出网。除上述可选的 `asar_takeover=1` 合并与 Defender 排除项之外，本程序不修改任何其他程序的文件或系统安全设置。

## 四、第三方

本程序不分发、不捆绑任何第三方 SDK、广告库或分析服务。默认公开构建的更新源与排队服务地址是自建服务器（`http://114.55.151.46`），GitHub 只在你点 Star 校验（由服务端代查公开信息）、下载托管在 Release 的附件、或点击仓库链接时触及。公开构建配置在 `src\BuildConfig.public.cs` / `src\BuildConfig.pure.cs`，不含管理 token。

## 五、联系

问题与漏洞报告请走 <https://github.com/ycnaFancy/dshlauncher/issues>。
