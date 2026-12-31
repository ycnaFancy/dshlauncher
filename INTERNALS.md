# DSH启动器 · 内部机制与配置

> 面向维护者。本文由 README 拆出，内容覆盖发布包结构、launcher.ini、吉祥物与图标、启动流程、环境自检、加载目录与杀软排除、启动参数、界面判据、窗口最大化、看门狗、检查更新与 CI 自检。

## 发布包里有什么

Release 直接发布单个 exe，没有压缩包。下载后首次运行时会在 exe 同目录生成这些：

```
dshlauncher-tutorial.exe  主程序（教程版；纯净版叫 dshlauncher.exe，两者放同一目录即可）
mem-guard.mjs     内存看门狗脚本（已嵌进 exe，缺失时启动器自动释放一份）
launcher.ini      吉祥物配置（首次拖拽或换形象时自动生成）
Fancy\            DSH 的 profile（Chromium 用户数据目录，首次运行自动建出）
DSH-Launch.log    运行日志，首次运行生成，每次启动追加
```

仓库里则是 `src\`（C# 源码）、`mascot\`（图标与吉祥物素材，编译时嵌进 exe）、`.github\workflows\`（CI）加根目录几个文档，
不含任何预编译的 exe。

`Fancy\` 目录与 exe 待在一起。exe 靠 `Application.ExecutablePath` 定位同目录，首次运行会自己建出空的 `Fancy\`；
把别处的 `Fancy\`（或旧版的 `C\`）整个拷进来就能继承会话。
`mem-guard.mjs` 已经作为资源嵌进 exe：同目录下不存在（或为空）时，启动瞬间自动释放一份（`Cfg.EnsureGuardFile()`）；
存在则原样使用，方便改了脚本直接替换、不用重编译。
吉祥物素材全部嵌在 exe 里，所以包里没有素材目录；`launcher.ini` 与 `DSH-Launch.log` 都是首次运行才生成，删掉即恢复默认。
需要从源码重新编译的，见 [BUILD.md](BUILD.md) —— 一条 `build.bat`，不需要 Visual Studio。

## 吉祥物

界内日志区右下角那只就是。逐帧像素画，全部嵌在 exe 里，包内不带素材目录。

| 操作 | 效果 |
| --- | --- |
| 不操作 | idle 循环：每 3.2 秒换一个 idle 变体，每 2.2 秒播一条随机动画 |
| 单击 | 随机播一条本形象的状态动画（clawd 14 态 / deepy 16 态），播完回 idle |
| 拖动 | 鼠标按住精灵可在**整个窗口内**任意拖动（不只是日志区），位置记进 `launcher.ini`，下次启动回到原位 |
| 下方「换形象」按钮 | 在 clawd（橙色小狼）与 deepy（蓝色鲸）之间切换，同时换 exe 图标、标题栏图标、任务栏图标 |

右键与双击不绑定任何动作（曾经的双击切形象、右键菜单已移除，避免误触）。
所有状态共用一个缩放倍数（按该形象全部状态里最大的包围盒算），所以待机与动作切换时体型一致，不会一大一小。

透明区域鼠标穿透 —— 吉祥物方框里没画东西的地方点下去，事件落到下面的日志面板，
所以卡在日志右下角也不影响选中、滚动日志。

## launcher.ini

```
mascot=deepy     # 当前形象，deepy 或 clawd
nx=682           # 水平位置（860×480 逻辑坐标，相对窗口客户区左上角）
ny=274           # 垂直位置
welcome_lastver=v5.7.1  # 上次弹过感谢页的版本；版本变化会再弹一次
welcome_noremind=1  # 选过「不再提示」后静默
welcome_starred=1   # 标记已 Star 后静默
welcome_repo_url=   # 覆盖默认仓库地址（留空用内置地址）
dsh_exe=             # DeepSeek Harness.exe 的实际路径；启动器一旦找到就会自动写进来（见下文「定位顺序」）
check_update=1       # 设成 0 关掉启动时的静默自查更新（手动点按钮不受影响）
update_url=          # 覆盖内置更新源地址；留空用编译时注入的地址
net_proxy=direct     # direct（默认，绕过系统代理）或 system（跟着系统代理走）
asar_takeover=0      # 默认 0：不接管 app.asar，直接用官方原包；设成 1 打开「把 resources\app 补丁合并回 app.asar 单归档加载」（见下文「加载目录与杀软排除」）
asar_base=           # 可选：指定合成归档用的官方底座 asar 路径（默认自动找 app.asar.launcher-base / app.asar.bak）
asar_prewarm=1       # 合成归档的闲时预合成（仅 asar_takeover=1 时生效；设 0 关）
av_exclusion=1       # 启动时往 Windows Defender 写排除项（默认开；设 0 关，见下文「加载目录与杀软排除」）
av_exclusion_proc=1  # 同时写进程排除（设 0 只留路径排除）
av_excl_done=        # 记录已成功写入排除项的目标指纹；成功后不再重复写
accel_layer=1        # 加速层 B：DSH 进程树抬到 AboveNormal 优先级（默认开；设 0 关）
accel_prefetch=1     # 加速层 B：后台顺序预读 app.asar 预热系统文件缓存（默认开；设 0 关）
edition=             # 版本身份（tutorial / pure），由程序写入
reveal_when_stable=0 # 实验性：0（默认）窗口直接可见；设 1 才启用隐藏等待到界面稳定
taskbar_pin_noremind=1 # 任务栏固定提示选过「以后不再提醒」
```

以上键都可缺省：没有 `mascot` 就用 deepy，没有 `nx`/`ny` 或值越界就回日志区右下角的默认位（682,274）；没有欢迎页相关键就按首次启动弹一次处理。
文件是纯 key=value，注释不保留（整行替换写回）。删掉文件等于全部恢复默认。

本文 fork 新增的键（教程 / 远程排队）：

```
queue_url=            # 远程排队服务地址；留空用 BuildConfig.QueueBase
queue_client_id=      # 匿名排队客户端 id（首次排队自动生成）
queue_ticket=         # 当前排队票据（上次排到的票，打开排队窗自动恢复查询）
queue_name=           # 上次填的昵称
queue_notified=       # 本轮是否已弹过排到提醒（1/0）
github_user=          # 用户填写的 GitHub 用户名（自动回填）
github_login=         # 服务端确认后返回的 GitHub 登录名
github_client_id=     # 可选：覆盖编译期内置的旧 Device Flow client_id（当前解锁流程不用）
github_repo=          # 可选：覆盖默认仓库 ycnaFancy/dshlauncher
```

当前教程解锁流程不发 OAuth 授权，也不写 `github_token`（旧版 Device Flow 的遗留键）。

## 图标

exe 图标、标题栏图标、窗口内左上角小图标三处共用同一套素材，随形象切换（蓝鲸 / 橙狼），各 8 档分辨率 16～256。
两份 ico 已经嵌在 exe 里，运行期从资源读取，不需要外部文件。

## 启动流程（界面日志里就是这 6 步）

1. 定位 `DeepSeek Harness.exe` —— 按六级顺序找（`DSH_EXE` 环境变量 → `launcher.ini` 的 `dsh_exe` → 运行中的进程 → 卸载表 → 开始菜单快捷方式 → 默认位置与各固定盘）；任何一级命中都会写回 `dsh_exe`，所以**找到过一次以后就不用再找**。全部落空才弹窗让用户选，选完校验文件名并写回
2. 检查是否已经在运行 —— 在跑就把现有窗口拉到前台并最大化，然后结束，不重复拉起
3. 准备 profile 与 app.asar —— 取 exe 同目录的 `Fancy`（`Cfg.EnsureProfileDir()` 保证存在）；挑一个空闲的本机回环端口；默认直接用官方 `resources\app.asar` 原包（`asar_takeover` 默认 0，不合并）。只有显式设了 `asar_takeover=1` 时才把 `resources\app` 里改过的补丁增量合并进单个 `resources\app.asar`（详见下文「加载目录与杀软排除」），补丁指纹没变时跳过打包，合成失败时用现有归档启动。本步之前没有任何杀软查询、UAC 提权或排除项写入。
4. 拉起 DSH 并等待主窗口 —— 以子进程方式启动，带独立的用户数据目录与一个本机回环监听端口（详见下文「启动参数」），清掉继承来的 `ELECTRON_RUN_AS_NODE` / `ELECTRON_NO_ATTACH_CONSOLE`；每 100ms 检测一次主窗口句柄与进程存活，句柄一出现立刻 `ShowWindowAsync(hwnd, SW_MAXIMIZE)`。若窗口出现前进程就退出且本轮改过归档，先用 `app.asar.pre-merge`（或底座）回滚归档再跳过合并重跑一次
5. 等界面画完并就绪 —— 通过该实例自己的本地回环调试接口读取页面就绪状态，1 秒重试间隔；节点连续 2 轮（间隔 400ms）不再增长才判就绪，上限 90 秒，超时只警告、不终止该进程
6. 拉起内存看门狗（后台维护，不影响启动）—— `node mem-guard.mjs --supervise --interval 90 --min-growth 30 --force-every 3`，刻意放在界面就绪之后，避免冷启动最忙的几秒注入脚本或触发内存回收

## 换一台机器能不能跑（环境自检）

窗口一出现就先打印一段 `--- 环境自检 ---`，把四个变量摊开，只报事实不改行为：

- **DeepSeek Harness** —— 找到就打印完整路径；找不到就列出全部查找过的位置。

  定位顺序（六级，命中即停，命中就写回 `launcher.ini` 的 `dsh_exe`）：

  1. 环境变量 `DSH_EXE`（便携版 / 绿色版用户自己指定）
  2. `launcher.ini` 的 `dsh_exe`（上一次启动记住的路径；先校验存在，失效就继续往下找而不是直接放弃）
  3. 正在运行的 DSH 进程的 `.Path` —— 最强证据
  4. 卸载表 `InstallLocation` 与 `DisplayIcon` —— 装到 D 盘或自定义目录的用户靠这条找回来
  5. 开始菜单快捷方式 `.lnk` 的 `TargetPath`（`%APPDATA%` 与 `%ProgramData%` 两处）
  6. 默认候选：`%LOCALAPPDATA%\Programs\DeepSeek Harness`、`%LOCALAPPDATA%\Programs\deepseek-harness`、
     `%LOCALAPPDATA%\DeepSeek Harness`、`%ProgramFiles%\DeepSeek Harness`、`%ProgramFiles(x86)%\…`，
     外加每个固定盘的 `Program Files` / `Programs` / `Apps` / `Software` 下的同名目录

  因此装到别的盘、装在自定义目录、甚至整个文件夹搬过位置，都不必先手动跑一次 DSH 才能被认出来。
- **profile** —— 空或不存在，提示「首次启动会自动生成」；有文件则报数量。
  若这一堆文件里缺 `Local State`，额外标红「像是从别的机器拷来的，DSH 可能重置会话」——
  因为 Chromium 的 profile 跨机搬运后，DPAPI 加密的 Cookies 解不开，DSH 会当成损坏而重置。
  **分发时把 `Fancy\` 整个删掉**，让对方首次启动自己生成干净的。
- **node.exe** —— 找到打印路径。找不到就报「看门狗会跳过（不影响启动）」。
  `mem-guard.mjs` 缺失同样只跳过看门狗，DSH 照常启。
- **app.asar** —— 报「单归档是否就绪、是否已同步 `app\` 补丁、是否已固定合成底座、补丁目录版本号，以及历史遗留 `.disabled-*` 归档数量」。解包目录缺 `package.json` 或 `lib\main.js` 时直接用现有归档启动（第 3 步跳过合并）。

自检不阻断流程，任何一条失败仍然继续启动 —— 它只回答「换机之后会发生什么」。

## 加载目录与杀软排除（v5.9.45 起：不再接管 app.asar）

**v5.9.45 起默认不再把补丁合并进 `app.asar`（`asar_takeover` 默认 0）。** 原因：dsh-purge（破甲）这类插件只认官方原包 / 原生 `resources\app.asar` 的指纹——启动器把解包目录合并成单个归档后，破甲的注入条目指纹对不上，功能失效；而且每升一次 DSH 都要重新打包一次。v5.9.35~v5.9.44 的「合成单归档快速启动」仍然保留，只是默认关闭，需要时在 `launcher.ini` 里设 `asar_takeover=1` 打开。

v5.9.45 的加速改由**杀软进程排除**这一层承担（`launcher.ini` 的 `av_exclusion`，默认开）：

- **只读原包判定**：启动前先报一句「原包判定：官方原包（破甲可用）」，让用户一眼看到当前 `app.asar` 是不是被合并过的。
- **自动写入 Defender 排除**：用 `Add-MpPreference` 写 DSH 目录、`resources` 子目录、DSH 进程与启动器自身四类排除（进程排除可用 `av_exclusion_proc=0` 单独关）。同一组目标成功写入一次后记在 `launcher.ini` 的 `av_excl_done`，之后启动不再重复写。
- **写不进去不等于启动失败**：没装 Defender、被第三方杀软拦截或调用超时，只落一行日志、不卡启动。非管理员导致写不进排除项时（v5.9.48 起），界面会弹窗问一句「是否提权」：用户点「是」才以管理员身份（系统 UAC）重跑本程序 `--apply-av-excl` 写一次排除；点「否」或提权失败照常启动。
- **第三方杀软（火绒 / 360 / 卡巴 / 迈克菲）**：没有公开自动化接口，只能在「关于」页与 README 里给手动指引——把 `D:\Agent\DeepSeek Harness` 目录与 `DeepSeek Harness.exe` 加进实时防护白名单即可（与「反杀软」无关：这里只改扫描对象，不改防护本身）。
- **与破甲解耦**：启动器不接管 `app.asar`，破甲用官方原包照常生效；DSH 升级后不需要任何包重打包。
- **旧整合包的残留**：如果机器上还留着合成过的 `app.asar`（大小与 `app.asar.launcher-base` 不同），可以自己把 `app.asar.launcher-base` 复制回 `app.asar` 恢复官方原包；历史遗留的 `app.asar.pre-merge` / `app.asar.disabled-*` 不会自动删除，留给用户自己判断。

> 旧口径（v5.9.39~v5.9.44）：靠「合并单归档」实现不依赖任何白名单的快速启动，Defender 实时防护下解包模式 149.4s 出窗、合并模式 12~15s 出窗。v5.9.45 起该路径默认关闭，以上数据仅作历史记录。

## 启动参数

启动器以子进程方式拉起**使用者自己安装的** DeepSeek Harness，只带三个参数：

- `--user-data-dir` 指定 profile，否则 Electron 会落到 `%APPDATA%` 下另开一份
- `--remote-debugging-port` 给第 5 步就绪判定用：只看窗口句柄会误判，骨架屏也有句柄
- `--no-proxy-server` 本机系统代理的 `ProxyOverride` 含 `<-loopback>`，会让 loopback 例外失效，
  不带这条 DSH 连不上自己的端口

这个端口只监听 `127.0.0.1`，只用于读取本进程刚拉起的那个实例的页面就绪状态；
启动器不扫描网段、不探测其他主机、不连接任何不属于自己的进程。

## 界面判据（第 5 步到底在等什么）

连上该实例的本地接口后读一次页面状态，一次拿回五个读数：

```
readyState  DOM 节点数  contenteditable 数  body 高度  标题
```

判「画完了」要同时成立：

- `readyState === 'complete'`
- `contenteditable >= 1`（输入框挂上去了）**或** `textarea >= 1`
- DOM 节点数 `>= 200`（只用来挡空白页。v3.9 起门槛从 5000 降到 200：5000 是按本机 12137 节点标定的，在一台 752 高的小屏机器上真实界面只有 2134 节点，够不到门槛就被误报「渲染超时」）
- body 高度 `>= 200`

锚点是输入框，不是节点数 —— 骨架屏实测 243～2208 个节点、`contenteditable=0`；
主界面 7742～8058 个节点、`contenteditable=1`、283 个 button。
四条同时成立只是「够得上」，还要等平台期：命中后每 400ms 复核一次，
**连续 2 轮节点数不再增长**才判就绪。实测加载后段是 2610 → 2619 → 10094 →
10358 → 12137 这样跳的，只复核一次很容易采到涨势中的稳定间隙，
v2.4 就因此在 2617 个节点时误判完成。多花的代价约 2~3 秒。

## 窗口最大化

DSH 的窗口尺寸写死在 `resources/app/lib/main.js` 的 `createWindow()`：

```js
width: 1280, height: 820, minWidth: 520, minHeight: 600,
```

全文没有 `.maximize(`、`isMaximized`、`getPrimaryDisplay`、`screen.workArea`，
也不记忆窗口状态，所以每次都是 1280×820。
启动器补的这一刀：等到窗口句柄的那一刻调 `ShowWindowAsync(hwnd, SW_MAXIMIZE)`
（异步版，不会因为目标进程忙而卡住调用方），调之前先 `IsZoomed` 判一次避免重复。
本机 2560×1600 / 150% 缩放下逻辑工作区约 1707×1019，最大化后 DOM 高度从 822 变 1019。

## 看门狗做什么（可选）

`mem-guard.mjs` 是一个**可选**的辅助脚本，默认随 exe 释放到同目录，但你可以直接删掉它：
删掉之后启动器照常启动 DSH，只少一条内存维护。

它做的事很少：每 90 秒读一次它自己找出来的那个 DSH 实例的渲染进程内存占用，
增长超过 30MB 记一笔，每 3 分钟请求该实例释放一次空闲内存。

`mem-guard.mjs` 默认不再注入 `overflow-y:hidden`：旧版 Flow flattening 会破坏原生滚动，现已改为仅显式 `--flow-flatten` 时启用。默认每轮会同时移除旧看门狗与 `dsh-flow-flatten` 插件留下的样式和诊断属性，并把 `[data-conversation-scroll]` 的 `overflow-y:auto !important` 钉在内联样式上（日志关键字 `flow css cleanup`）；同时注册新文档脚本，刷新或重载后仍会每秒自检，内存回收不受影响。

端口由启动器在拉起它的时候显式传入（`--port <端口>`），脚本本身不做端口探测；
确实不知道端口时才用 `--scan` 让它自己找。它只对那个端口上的本机实例操作，不接触其他程序。
关掉启动器窗口不影响它，它随目标进程的生死走。

启动器还会把 profile 目录一并传进来（`--profile <目录>`）。调试端口在启动过程中被纠正时
（宿主自己写下的 `DevToolsActivePort` 与启动参数不一致），启动器会换端口重起看门狗；
万一漏掉，看门狗也会自己读那个文件跟上。连续 20 轮（30 分钟）一个 app 页面都看不到，
它会主动退出，让下一次启动拉起新的看门狗，而不是一直空转。

## 日志

`DSH-Launch.log`，UTF-8，每次启动追加不覆盖。看失败原因就三处：

- `未找到 DeepSeek Harness.exe` → 后面会列出查过的路径
- `profile 目录不存在或为空` → 启动器会自动建，会话要保留就把 `Fancy\` 一起放回来
- `退出码 9` → profile 不可用

## 检查更新

底部「检查更新」按钮，或启动时静默自查一次（有新版本才弹窗）：

- 清单按版本身份走 `<更新源>/updates/` 下对应的那一份：教程版读 `dshlauncher-tutorial.json`（app=`dshlauncher-tutorial`），纯净版读 `dshlauncher-pure.json`（app=`dshlauncher-pure`），≤v5.9.35 的老客户端读旧清单 `dshlauncher.json`（默认指向教程版）；清单 `app` 字段必须与目标身份一致才接受。公开构建的默认地址在 `src\BuildConfig.public.cs`；管理员本地构建可用 `src\BuildConfig.local.cs`（不入库），也可用 `DSH_UPDATE_BASE` 环境变量注入，或运行时用 `launcher.ini` 的 `update_url=` 覆盖；三者都没有时不发请求，界面显示「未配置更新源」。自 v5.9.34 起默认更新源是纯 IP `http://114.55.151.46`，无需域名解析
- 清单与安装包都会**按候选地址依次重试**：先用编译时注入的地址，失败再按地址规则把 `a-b-c-d.sslip.io` / `a-b-c-d.nip.io` 还原成 `a.b.c.d` 直连（纯 IP 地址本身就是第一候选）。解析不到时不再笼统报「连不上」，而是明确写「域名解析失败」并列出试过的每个地址
- 请求默认**绕过系统代理**（`net_proxy=direct`）。用户机器上常见「代理软件已退出、系统代理项还留着」，那会让全部请求直接失败。要跟着系统代理走就写 `net_proxy=system`
- 推荐用 HTTPS。若更新源只有 HTTP，完整性仍由清单上的 RSA 签名与下载包的 SHA-256 保证 —— 安全性不依赖传输层，但仍建议上 HTTPS
- 清单带 RSA-2048 签名（PKCS#1 v1.5 + SHA-256），公钥硬编码在 exe 里，签名覆盖除 `sig` 之外的全部字段
- 2026-12-18 轮换过清单签名密钥：v5.9.20 内嵌新公钥；旧客户端（v5.9.19 及以前）不认新清单，需手动下载一次 v5.9.20，之后自动更新恢复。
- 版本号按数字段逐段比（`v5.0` = `5.0.0`，`v10.0` > `v9.9.9`），不比字符串
- 下载边下边算 SHA-256，与清单的 `sha256` / `size` 对不上就删包报错，不装
- 安装时由 `%TEMP%\update_dshlauncher.bat` 完成版本替换（Windows 不允许覆盖运行中的 exe，所以这一步必须由独立脚本在你的确认之后执行）：旧 exe 改名 `.old` → 新包就位 → 启动新 exe → 删 `.old`
- 那个 `.bat` 必须 UTF-8 写且首行 `chcp 65001`：写成 GBK 时中文路径变乱码，`move` 会报 0 file(s) moved
- 替换失败会往 `%TEMP%\update_dshlauncher.fail` 记一笔（1=旧程序改名失败，2=新包就位失败），下次启动读出来写进日志再清掉

结论只有六种，界面与日志都按结论说话，不把「没查通」说成「已是最新」：

| status | 含义 | 界面 |
| --- | --- | --- |
| newer | 有新版本 | 弹窗问是否更新 |
| same | 已是最新 | 状态行「已是最新」 |
| net | 请求发不出去（断网 / DNS / 超时 / 404） | 「检查失败」+ 原因 |
| json | 返回不是合法 JSON（网关改写、热点登录页） | 「检查失败」+ 原因 |
| app | 清单是别的软件的 | 「检查失败」+ 原因 |
| sig | 签名验不过（清单被换过） | 「检查失败」+ 原因 |

发布流程（维护者本地执行，不在仓库内）：算包摘要 → 写清单 → 用清单私钥签名 → 上传 exe 与清单 → 回验签名/哈希。私钥只由维护者保管，不进仓库、不随程序分发。

## 更新链路自检

更新这条路最怕的不是报错，是**静默断掉**：清单还指着上一个版本的包，用户点「检查更新」显示「已是最新」，谁都不会发现。
所以仓库里带一个自检脚本，每次构建都跑一遍：

    node tools\verify-update-chain.mjs

它做的事和客户端一模一样：取清单 → 规范化 JSON（键按 Ordinal 排序、无空格）→ 用 `src\Updater.cs` 里那把公钥做 PKCS#1 v1.5 + SHA-256 验签 → 按数字段比版本 → HEAD 一下安装包确认可达、大小与清单一致。

几条刻意的设计：

- **公钥不是抄一份，是对着源码断言一份**。脚本会读 `src\Updater.cs` 的 `N_HEX` / `E` 逐字符比对；哪天换了密钥却忘了同步脚本，自检当场红。
- **默认直连，和客户端 `net_proxy=direct` 同口径**。要按系统代理跑加 `--proxy system`。
- **清单地址不写死在脚本里**：`--url` > `src\BuildConfig.local.cs` 的 `UpdateBase` > 环境变量 `DSH_UPDATE_BASE`。
- 退出码 `0` 通过 / `1` 校验失败 / `2` 网络或参数问题。
- **`--lenient-net`**：网络类失败（连不上更新源、包探测超时）降为警告，退出码仍 0。给 CI 用，见下。

CI 里（`.github/workflows/build.yml` 的「自检更新链路」步骤）走的是宽松档：
`--expect-soft $built --lenient-net`。口径分两层：

- **只警告不判红**：清单版本落后（`--expect-soft`，清单人工更新、滞后是常态）、网络类失败（`--lenient-net`，跑 CI 的 runner 在境外、更新源在境内，这台机器连不上不代表用户连不上）。
- **一律判红**：公钥与源码不一致、清单取到但验签不过、`app` 字段不匹配、安装包 404。这四条都是静态可判的，跟网络位置无关。

两边分工：CI 负责「代码里的更新链路逻辑没被改坏」，发版机（有真实网络）跑不带 `--lenient-net` 的严格档，负责「这条路现在还通」。
