# DSH启动器 v5.5

双击 `DSH启动器.exe`，把 DeepSeek Harness 拉起来、等界面真正画完、顺手最大化。
只做启动这一件事：不带回收、不带任何隐藏参数。日志区右下角有一只像素吉祥物（clawd / deepy 两套，可切换、可拖动）。
v5.3 感谢页可由底部「感谢页」按钮随时打开，deepy 用 happy 动画循环播放（45ms/帧，流畅不卡）；v5.2 起每个新版本首次启动弹一次（版本变化就重新出现，同一版本重启静默），固定 deepy 感谢页需手动关闭，不挡启动。
v4.1 加了「检查更新」：自己验签、自己下载、自己换掉自己。
v5.5 起默认位置找不到 DSH 时会弹窗让用户选 `DeepSeek Harness.exe`，选择结果写入 `launcher.ini` 的 `dsh_exe`，下次启动直接用。

## 目录里有什么

```
DSH启动器.exe     主程序（与下面几项放在同一目录）
mem-guard.mjs     内存看门狗脚本（已嵌进 exe，缺失时启动器自动释放一份）
launcher.ini      吉祥物配置（首次拖拽或换形象时自动生成）
Fancy\            DSH 的 profile（Chromium 用户数据目录，首次运行自动建出）
DSH-Launch.log    运行日志，首次运行自动生成，每次启动追加
docs\             截图与图标样张（说明用，运行不需要）
```

`Fancy\` 目录与 exe 待在一起。exe 靠 `Application.ExecutablePath` 定位同目录，首次运行会自己建出空的 `Fancy\`；
把别处的 `Fancy\`（或旧版的 `C\`）整个拷进来就能继承会话。
`mem-guard.mjs` 已经作为资源嵌进 exe：同目录下不存在（或为空）时，启动瞬间自动释放一份（`Cfg.EnsureGuardFile()`）；
存在则原样使用，方便改了脚本直接替换、不用重编译。
吉祥物素材全部嵌在 exe 里，所以包里没有素材目录；`launcher.ini` 与 `DSH-Launch.log` 都是首次运行才生成，删掉即恢复默认。
需要改代码重编译的话，看 `BUILD.md`（那份只在源码工程里，不随包分发）。

## 吉祥物

界内日志区右下角那只就是。素材来自小狼毫 dusk 皮肤包，逐帧像素画，全部嵌在 exe 里。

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

### launcher.ini

```
mascot=deepy     # 当前形象，deepy 或 clawd
nx=682           # 水平位置（860×480 逻辑坐标，相对窗口客户区左上角）
ny=274           # 垂直位置
welcome_lastver=v5.5  # 上次弹过感谢页的版本；版本变化会再弹一次
welcome_noremind=1  # 选过「不再提示」后静默
welcome_starred=1   # 标记已 Star 后静默
welcome_repo_url=   # 覆盖默认仓库地址（留空用内置地址）
dsh_exe=             # 自定义 DeepSeek Harness.exe 路径；默认位置找不到时弹窗选择后写入
```

以上键都可缺省：没有 `mascot` 就用 deepy，没有 `nx`/`ny` 或值越界就回日志区右下角的默认位（682,274）；没有欢迎页相关键就按首次启动弹一次处理。
文件是纯 key=value，注释不保留（整行替换写回）。删掉文件等于全部恢复默认。

### 图标

exe 图标、标题栏图标、窗口内左上角小图标三处共用同一套素材，随形象切换（蓝鲸 / 橙狼），各 8 档分辨率 16～256。
两份 ico 已经嵌在 exe 里，运行期从资源读取，不需要外部文件。

## 启动流程（界面日志里就是这 8 步）

1. 定位 `DeepSeek Harness.exe` —— 先读 `launcher.ini` 的 `dsh_exe`（用户自定义路径），再看正在运行的进程，找不到再试安装目录；默认位置都失败时弹窗让用户选，选完写回 `dsh_exe`
2. 检查是否已经在运行 —— 在跑就把现有窗口拉到前台并最大化，然后结束，不重复拉起
3. 准备 profile —— 取 exe 同目录的 `Fancy`（`Cfg.EnsureProfileDir()` 保证存在）；端口 9439 被占就顺延（上限 9500），并清掉上一轮的 `DevToolsActivePort`
4. 拉起 DSH —— `--user-data-dir=<C> --remote-debugging-port=<端口> --no-proxy-server`，
   并清掉继承来的 `ELECTRON_RUN_AS_NODE` / `ELECTRON_NO_ATTACH_CONSOLE`
5. 拉起内存看门狗 —— `node mem-guard.mjs --supervise --interval 90 --min-growth 30 --force-every 3`
6. 检查秒退 —— 3 秒内退出且退出码 9，提示 profile 不可用
7. 等窗口 —— 句柄一出现立刻 `ShowWindowAsync(hwnd, SW_MAXIMIZE)`，上限 150 秒
8. 等界面画完 —— CDP 轮询 DOM，上限 90 秒，超时只警告不杀进程

## 换一台机器能不能跑（环境自检）

窗口一出现就先打印一段 `--- 环境自检 ---`，把三个变量摊开，只报事实不改行为：

- **DeepSeek Harness** —— 找到就打印完整路径；找不到就列出全部查找过的位置。
  先读 `launcher.ini` 的 `dsh_exe`：这是默认位置找不到时由用户弹窗选择的路径，存在且有效就直接使用。
  查找顺序：先看正在运行的 DSH 进程取 `.Path`，再扫四条候选（`%LOCALAPPDATA%\Programs\DeepSeek Harness\`、
  `\Programs\deepseek-harness\`、`%LOCALAPPDATA%\DeepSeek Harness\`、`%ProgramFiles%\DeepSeek Harness\`）。
  官方安装包默认落在第一条，所以正常装完即可；装到别的盘需要先把 DSH 跑起来一次。
- **profile** —— 空或不存在，提示「首次启动会自动生成」；有文件则报数量。
  若这一堆文件里缺 `Local State`，额外标红「像是从别的机器拷来的，DSH 可能重置会话」——
  因为 Chromium 的 profile 跨机搬运后，DPAPI 加密的 Cookies 解不开，DSH 会当成损坏而重置。
  **分发时把 `Fancy\` 整个删掉**，让对方首次启动自己生成干净的。
- **node.exe** —— 找到打印路径。找不到就报「看门狗会跳过（不影响启动）」。
  `mem-guard.mjs` 缺失同样只跳过看门狗，DSH 照常启。

自检不阻断流程，任何一条失败仍然继续启动 —— 它只回答「换机之后会发生什么」。

## 为什么带这三个参数

- `--user-data-dir` 指定 profile，否则 Electron 会落到 `%APPDATA%` 下另开一份
- `--remote-debugging-port` 给第 8 步用：只看窗口句柄会误判，骨架屏也有句柄
- `--no-proxy-server` 本机系统代理的 `ProxyOverride` 含 `<-loopback>`，会让 loopback 例外失效，
  不带这条 DSH 连不上自己的端口

## 界面判据（第 8 步到底在等什么）

连上 CDP 后在页面里求一个用 `\u0001` 拼起来的字符串，一次拿回五个读数：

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

## 看门狗做什么

`mem-guard.mjs` 是独立 node 进程，每 90 秒读一次 DSH 的 renderer 堆：

- 增长超过 30MB 记一笔
- 每 3 分钟强制回收一次
- 走 CDP 的 `Memory.forciblyPurgeJavaScriptMemory` 或页面级 GC

它不读启动参数，只按 PID 找进程 —— 所以谁拉起它都行，启动器负责在 DSH 起来后立刻拉起它。
关掉启动器窗口不影响看门狗，它随 DSH 的生死走。

## 日志

`DSH-Launch.log`，UTF-8，每次启动追加不覆盖。看失败原因就三处：

- `未找到 DeepSeek Harness.exe` → 后面会列出查过的路径
- `profile 目录不存在或为空` → 启动器会自动建，会话要保留就把 `Fancy\` 一起放回来
- `退出码 9` → profile 不可用

## 检查更新

底部「检查更新」按钮，或启动时静默自查一次（有新版本才弹窗）。做法与同门的其他桌面工具同一套：

- 清单走 `http://114-55-151-46.sslip.io/updates/dshlauncher.json`，**明文 HTTP 是故意的** —— 安全性由签名提供，不靠传输层
- 清单带 RSA-2048 签名（PKCS#1 v1.5 + SHA-256），公钥硬编码在 exe 里，签名覆盖除 `sig` 之外的全部字段
- 版本号按数字段逐段比（`v5.0` = `5.0.0`，`v10.0` > `v9.9.9`），不比字符串
- 下载边下边算 SHA-256，与清单的 `sha256` / `size` 对不上就删包报错，不装
- 装的时候由脱离父进程的 `%TEMP%\update_dshlauncher.bat` 干：旧 exe 改名 `.old` → 新包 move 进来 → 起新 exe → 删 `.old`。**Windows 不允许覆盖运行中的 exe**，所以启动器派完脚本立刻退出
- `.bat` 必须 UTF-8 写且首行 `chcp 65001`：写成 GBK 时中文路径变乱码，`move` 直接 0 file(s) moved（实测踩过）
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

发版用仓库外的 `_tools\publish.py`（算哈希 → 写清单 → 私钥签 → scp 包与清单 → 回验签名/哈希/HEAD），私钥只在本地，从不上服务器。

## 版本

- v5.5（当前）：默认位置找不到 DSH 时弹窗让用户选实际路径，写入 `launcher.ini` 的 `dsh_exe`，下次启动优先使用
- v5.4：happy 动画提速到 45ms/帧，消除卡顿感
- v5.3：新增底部「感谢页」按钮可随时打开；感谢页 deepy 改为 happy 动画循环
- v5.2：感谢页按版本触发，每更新一次自动弹一次
- v5.1：感谢页放大，取消 5 秒自动关闭，改为手动关闭
- v5.0：首次启动弹固定 deepy 感谢页（一键开仓库 / 标记 Star / 不再提示 / 点三次彩蛋，5 秒自动收起，不阻断启动），状态写入 launcher.ini
- v4.1：加检查更新（验签 / 版本比对 / 下载校验 / 自替换重启）
- v4.0：界面改成三格状态条 + 日志面板，吉祥物可全窗拖动
- v3.9：就绪判据不再用绝对节点数卡阈值（5000 → 200），修小屏机器误报「渲染超时」
- v2.8：加吉祥物（clawd / deepy 可切、可拖、动画、图标随形象变），三处图标统一
- v2.7：界面判据加平台期复核，修 2617 节点误判