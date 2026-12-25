# 隐私政策 · DSH启动器

适用版本：v5.9.39 及以后（更早版本历史行为见 Git 记录）。最后更新：2026-12-25。

DSH启动器（下称「本程序」）是一个 Windows 桌面启动器，只在你自己的电脑上运行。它没有账号体系、没有云端服务、没有遥测。

## 一、本程序会向网络发送什么

只有两种情形，都是发往你自己配置的更新源（`launcher.ini` 的 `update_url`，或编译时注入的地址）：

| 时机 | 请求 | 内容 |
| --- | --- | --- |
| 每次启动，静默一次 | `GET <更新源>/updates/dshlauncher.json` | 请求头只有 `User-Agent: update-check/1`、`Accept: application/json`、`Cache-Control: no-cache` |
| 你点了「发现新版本」弹窗的「是」 | `GET <清单里给出的 exe 地址>` | 同上，另外不会带 Cookie、不会带设备标识 |

除此之外不发送任何东西：没有统计、没有崩溃上报、没有使用行为采集、没有硬件指纹。

想关掉启动时的自动检查：在 `launcher.ini` 里写 `check_update=0`。之后启动不再发任何请求（手动点底部「检查更新」仍会发一次 —— 那是你明确发起的）。

想彻底关掉出网：再把 `update_url` 留空，并用 `DSH_UPDATE_BASE` 未配置的方式构建（仓库默认模板 `BuildConfig.template.cs` 的 `UpdateBase` 就是空串）。此时 `Updater.Configured()` 返回 false，程序一次请求都不发，状态行显示「未配置更新源」。

## 二、本程序在本机写下什么

全部落在 exe 同目录与 `%TEMP%`，不上传：

- `launcher.ini` —— 你的界面偏好：吉祥物形象、挂件坐标、感谢页是否已读过、`dsh_exe` 自定义路径、`update_url`。纯文本 `key=value`。
- `DSH-Launch.log` —— 启动流程日志，UTF-8，每次启动追加。只记步骤、路径、错误原因，不记任何会话内容。
- `Fancy\` —— 你把 DeepSeek Harness 的 Chromium 用户数据目录指到这里（通过 `--user-data-dir`）。这个目录属于 DSH 本身，里面是它的 Cookie、LocalStorage、会话缓存。本程序对它只做四件事，全部发生在启动瞬间：建出空目录、「环境自检」时数一下文件总数、看一眼有没有 `Local State` 这个文件名、读 `DevToolsActivePort` 的第一行拿到实际端口。

  **不读取 Cookie、不读取 LocalStorage、不读取会话内容、不解析数据库**，也不把这个目录里的任何内容写进日志或发到任何地方。
- `mem-guard.mjs` —— 首次运行从 exe 内嵌资源释放一份到同目录（可自行替换、可删除）。
- `%TEMP%\update_dshlauncher.bat` / `.fail` —— 仅在你确认更新时出现，用于替换运行中的 exe；替换完成或失败后即删。
- DeepSeek Harness 安装目录下的 `resources\app.asar` 与 `resources\app.asar.launcher-base` —— v5.9.35 起，启动器把 `resources\app\` 里的补丁文件合并进单个 `app.asar`（纯本地文件读写，不联网），首次合并前把原官方归档备份为 `app.asar.launcher-base`；若合并后 DSH 在窗口出现前退出，会自动还原备份归档。在 `launcher.ini` 里写 `asar_takeover=0` 就不再碰它，把 `app.asar.launcher-base` 复制回 `app.asar` 即可恢复官方原状。

卸载：删掉 exe 与上面这些文件/目录即可，本程序不写注册表、不装服务、不留计划任务，也不修改任何杀毒软件的白名单/排除项。

## 三、本程序对系统中其他程序做什么

本程序存在的唯一目的就是把你本机已安装的 DeepSeek Harness 拉起来，因此会：

- 读取本机进程列表，按名字找 `DeepSeek Harness.exe` / `node.exe`（`System.Management` 的 `Win32_Process` 查询，只读进程名与命令行）。
- 以子进程方式启动 DSH，并传入一个独立的用户数据目录和本机回环调试端口，用于判断界面是否已经画完（详见 README「启动流程」）。
- 对已存在的 DSH 窗口调用 `ShowWindowAsync(SW_MAXIMIZE)`，即最大化。不改它的标题、不注入输入、不读它的页面内容以外的数据。
- 可选地拉起 `mem-guard.mjs`（Node.js），由它经本机回环端口请求该 DSH 实例释放空闲内存（v5.9.39 起延后到界面就绪后再挂）。不需要就把这个文件删掉，或让 `node.exe` 不在 PATH 上，启动照常进行。
- **不会**查询 Windows 安全中心（WMI `root\SecurityCenter2`）或杀软进程列表，**不会**调用 `Add-MpPreference` 或任何杀软接口添加排除项，也**不会**弹出 UAC 提权框去修改系统安全设置。

所有与 DSH 的通信都走 `127.0.0.1` 回环，不出网。除启动前（或闲时预合成时）可能把 `resources\app\` 的补丁合并进 `resources\app.asar`（见第二节）之外，本程序不修改任何其他程序的文件。

## 四、第三方

本程序不分发、不捆绑任何第三方 SDK、广告库或分析服务。更新源由使用者自行配置；默认仓库构建（`BuildConfig.template.cs`）不含任何地址，也不含任何 IP。

## 五、联系

问题与漏洞报告请走 <https://github.com/ycnaFancy/dshlauncher/issues>。
