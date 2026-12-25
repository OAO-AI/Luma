# Luma

一个免安装、轻量的 Windows 显示参数控制应用：单个 `Luma.exe`，直接调节每台显示器的亮度、对比度、色温、分辨率与刷新率，支持把整套参数保存为自定义名称的模板，并可为每个模板设置每天固定时间段自动启用。不基于 Electron，不需要管理员权限，不联网（仅在你主动开启“开机自启”时写入当前用户的启动项）。

- 版本：1.5.0
- 可执行文件：`Luma.exe`（约 600 KB，AnyCPU；内含 19 档多尺寸图标资源）
- 后端：C# 5 / .NET Framework 4.x（Windows 10/11 自带），零第三方依赖；自带一个只监听 `127.0.0.1` 的极简 HTTP 服务
- 界面：内嵌 HTML / CSS / JS，由 Edge 的 `--app` 应用窗口（独立 `ui-profile`）渲染，文字走 Chromium DirectWrite 次像素抗锯齿，风格参考 Codex 官网

## 快速开始

1. 把 `Luma.exe` 放到任意可写的文件夹，双击运行。首次运行会在 exe 旁边创建 `Luma-data\`（配置 + Edge 界面配置 `ui-profile\`）。便携压缩包内同时包含 `Luma.exe`、`README.md` 与 `source\` 源码目录。
2. Luma 会启动本地服务（默认 `127.0.0.1:17895`）并打开一个独立的 Edge 应用窗口（没有地址栏、标签栏与工具栏，保留系统标题栏）。窗口采用侧栏布局（可收起为图标栏）：**显示控制**页列出全部显示器；后台线程探测每台显示器的 DDC/CI 能力，卡片上显示控制方式徽章：**硬件 DDC**（直接调显示器）、**软件 Gamma（DDC 未响应）**（DDC 探测超时或通信失败，暂用显卡 Gamma 曲线调暗）或 **不支持 DDC**（显示器明确返回不支持该 VCP 功能，改用软件 Gamma）。
3. 拖动滑杆或点击卡片上的 `25 / 50 / 75 / 100` 预设；“全部屏幕”条可同时调节所有屏幕；卡片右上角“重置”把该显示器恢复为亮度 100%、对比度 100%、色温 6500K。
4. **模板**：在显示控制页主控面板点击“存模板”，输入自定义名称（最多 24 个字符），即可把当前所有显示器的亮度、对比度、色温、分辨率与刷新率存为模板；同名保存会覆盖原模板。模板页只负责管理已保存的模板，不再放置存模板按钮。模板卡片支持一键“应用”、重命名与删除（删除需二次确认）。模板保存在 `Luma-data\templates.json`。
5. **定时启用模板**：每张模板卡片底部有“定时启用”一行，默认不启用（默认时段 09:00 – 18:00）。开启后可在卡片上自定义每天的开始 / 结束时间（24 小时制 `HH:mm`，支持跨夜，例如 22:00 – 次日 07:00）；到达开始时间自动应用该模板，离开时段后恢复启用前的参数。详见下文“模板定时启用”。
6. **设置**：侧栏“设置”页可开启“开机自启”（登录 Windows 后以 `--minimized` 在托盘静默启动，不弹窗口）；并查看全局快捷键、版本、本地服务端口、数据目录，以及完全退出 Luma。
7. 关闭窗口不会退出，Luma 驻留托盘继续生效（首次关闭会弹托盘提示）；单击托盘图标或再次运行 `Luma.exe` 可重新打开窗口；右键托盘菜单可快速设置全部亮度或完全退出。退出时会线性恢复所有显示器的 Gamma 曲线。

不需要安装，也不需要 .NET SDK、Node 或 Python 运行时。系统要求 Windows 10 / 11，并带有 Microsoft Edge（Win10/11 默认预装；找不到 Edge 时会退回默认浏览器以普通标签页打开同一本地页面）。在双屏 1920×1080 环境（Intel 核显 + 一台支持 DDC/CI 的副屏、一台不支持的软件 Gamma 屏）完成验证。

## 界面

界面是本地网页，与后端同源（`http://127.0.0.1:<端口>/`），视觉语言参考 Codex 官网与 Hush / Chord 的本地 Web UI 方案；没有使用任何 OpenAI 商标、字体或图片。

- **左侧栏**：展开时宽 236 px，顶部为品牌行（左侧 Luma 太阳标识与名称），收起按钮位于品牌行右侧，采用无边框的轻量图标按钮样式（与 Chord 展开态参考一致，不再悬浮在侧栏边框上）；工作台导航包含“显示控制”“模板”（带模板数量角标）“设置”三项；底部为本地服务状态卡（运行状态、显示器摘要、`127.0.0.1:端口`）与版本号 / “仅本机 · 免安装”。点击收起按钮后缩为 68 px 的紧凑图标栏（与 Chord 收起样式对齐）：顶部 38 px 黑色品牌方块，其下居中放置无边框的展开按钮，再下方竖排导航图标（42 × 42，当前项为白底圆角方块并带轻阴影），最底部是 40 × 40 白色圆角状态方块，中央绿点表示本地服务运行中；展开 / 收起状态通过 `localStorage` 记住。
- **主区域顶栏**：面包屑（`本机 / 显示控制`）与右上角“本地服务 · 127.0.0.1:端口”连接胶囊。
- **显示控制页**：使用彩色渐变主控面板（粉紫 / 蜜桃橙 / 浅蓝柔和渐变），顶部区域固定不随滚动。面板左侧是标签“本地控制 · 免安装 · 零依赖”、大标题“把屏幕调到刚刚好。”、副标题、`DDC/CI · GAMMA RAMP · PORTABLE` 标签与“重新检测”“重置全部”“存模板”三个操作按钮；右侧是一张半透明玻璃质感的“全部屏幕 · MASTER”卡片（平均亮度大数字、主滑杆与 25 / 50 / 75 / 100 预设）；面板底部是 4 列半透明统计条（已连接显示器 / 硬件 DDC / 软件调光 / 全部屏幕）。显示器列表标题与底栏快捷键提示同样固定，**只有显示器卡片区域出现纵向滚动条**；滚动时面板、列表标题与底栏位置保持不动。2 台 1920×1080 显示器在默认窗口尺寸（1220×820）下可完整显示两张卡片，无需滚动。
- **显示器卡片**（每台一张，卡片头部 + 三列控制区 + 显示模式行）：显示器图标、`DISPLAY 01 · 主屏` 编号、名称、分辨率与当前刷新率、控制方式徽章与重置；控制区左列是亮度大数字 + 滑杆 + 预设，中列是对比度（仅 DDC，不支持时显示“DDC/CI 不支持”，临时通信失败显示“DDC 未响应”并禁用），右列是色温（整条滑轨为冷蓝→暖白→暖橙的彩色光谱渐变，滑块右侧以半透明浅色遮罩标示当前进度，范围 6500K–2700K）。卡片底部“分辨率与刷新率”行提供分辨率与刷新率下拉框及“应用”按钮，只列出当前显示器在当前色深、方向下实际支持的模式。
- **模板页**：页头只保留标题与说明，不提供存模板按钮（需在显示控制页点击“存模板”）；每张模板卡显示名称、显示器数量与更新时间、各屏参数摘要（亮度 / 对比度 / 色温 / 分辨率与刷新率），以及应用、重命名、删除按钮；卡片底部是“定时启用”行：时钟图标、“定时启用”标签、时段摘要（如 `每天 09:00 – 18:00`，跨夜显示 `每天 17:00 – 次日 08:00`）、状态徽章（未启用 / 已排程·等待时段 / 生效中）、开始与结束时间输入框（`HH:mm`）以及一个小开关。没有模板时显示虚线空态与引导文案（同样不带存模板按钮，提示先到显示控制页保存）。保存 / 重命名使用居中弹窗输入名称，带空名称与长度校验。
- **设置页**：启动与后台（开机自启开关与当前状态说明）、全局快捷键列表、本机与数据（版本 / 本地服务 / 数据目录）与“退出 Luma”。
- **底栏**：全局快捷键提示、“关闭窗口后驻留托盘”。
- **窄窗口**：统计条、卡片控制列与侧栏按容器宽度自动折行或压缩。

窗口图标（标题栏小图标、任务栏大图标）由宿主进程通过 `WM_SETICON` 替换为 `Luma.ico` 中按当前 DPI 精确取档的像素帧：任务栏大图标 `round(24 × DPI/96)` px（100% 为 24、125% 为 30、150% 为 36、200% 为 48、300% 为 72），标题栏小图标取 `SM_CXSMICON`（通常为 16 / 20 / 24 px），替换后用 `ITaskbarList` 重建任务栏按钮，并在检测到窗口图标被覆盖时自动恢复（Chromium 默认只提供 16 px favicon 拉伸，Windows 11 再缩到 24 px 会发虚，这是替换的原因）。托盘图标由 `IconFactory` 从内嵌 `Luma.ico` 按系统 DPI 取 `round(16 × DPI/96)` px 生成，显示设置变化时自动重建。

## 它如何工作

每台显示器独立选择后端：优先硬件，失败则回退软件。

| 参数 | 首选后端 | 回退 | 说明 |
| --- | --- | --- | --- |
| 亮度 | DDC/CI（VCP `0x10`） | 软件 Gamma | 硬件不支持或写入失败时自动切换到 Gamma 调光 |
| 对比度 | DDC/CI（VCP `0x12`） | 无 | 显示器不支持时该项禁用 |
| 色温（暖度） | 软件 Gamma | 无 | 与 DDC 是否可用无关，始终作用于 Gamma 曲线 |

**DDC/CI（dxva2.dll）**：用 `GetNumberOfPhysicalMonitorsFromHMONITOR` / `GetPhysicalMonitorsFromHMONITOR` 取得物理显示器句柄，再用 High Level Monitor Configuration API（`GetVCPFeatureAndVCPFeatureReply` 读取、`SetVCPFeature` 写入）读写亮度与对比度。探测在后台线程进行，不阻塞界面：亮度与对比度分别探测，单次失败间隔约 200 ms 重试 3 次，两次查询之间间隔约 80 ms；启动或重新检测后，仍处于软件模式的显示器会在 3 秒、10 秒自动复查。所有 DDC 访问通过进程内锁与系统级命名互斥量 `Local\LumaDdcAccess` 串行化，避免开发版与正式版实例互相抢占总线。拖动滑杆产生的写入经过 55 ms 合并，避免给显示器发送过多 DDC 命令；瞬时通信错误（如 `0xC0262589` / `0xC026258A`）先退避重试，连续失败 3 次才暂时降级为软件模式并自动复查，只有明确返回 `0xC0262584`（VCP 不支持）时才标记为“不支持 DDC”。显示器名称通过 `QueryDisplayConfig` 读取 EDID 友好名称，读不到时回退为“显示器 01 / 02”。

**分辨率与刷新率（user32 `EnumDisplaySettingsEx` / `ChangeDisplaySettingsEx`）**：启动枚举时为每台显示器读取当前模式及全部可用模式，按当前色深（bpp）过滤并排除隔行模式，按分辨率分组、刷新率降序排列。切换时先以 `CDS_TEST` 预检，再以 `CDS_UPDATEREGISTRY` 应用到对应显示设备并写入注册表；成功后重新读取当前模式并重新应用 Gamma 曲线。切换只影响目标显示器，不修改 Windows 缩放比例（DPI）。参考同类开源显示器工具的通行做法，直接使用系统自带的显示模式 API，零第三方依赖。

**Gamma（gdi32 `SetDeviceGammaRamp`）**：每个显示器通过 `CreateDC("\\.\DISPLAYn")` 打开自己的设备上下文，分别写入 3×256 的 Gamma 表。

- 软件亮度因子为 `b = 0.08 + 0.92 × 亮度% / 100`（DDC 驱动亮度时 `b = 1`）。
- 色温按 `6500K → 2700K` 线性映射（`K = 6500 − 38 × 暖度`），用 Tanner Helland 的 Kelvin→RGB 近似公式算出相对 6500K 的 R、G、B 乘数。
- Windows 会校验每个通道的 Gamma 表最大值不得低于 0x8000（50%），所以不能直接把整体线性压到 50% 以下。Luma 的做法是：每通道 `gain = b × 色温乘数`，上限 `top = max(0.5, gain)`，指数 `exp = ln(gain) / ln(top)`，输出 `top × v^exp`。这样亮度越低，上限保持在 50% 而中间调被幂曲线压暗，既能调暗到约 8% 又不触发系统校验失败，暖色也能在 100 档正常生效。

启动时，已保存的色温在加载配置后立即应用；保存的亮度与对比度会在 DDC 探测完成后写回显示器。显示设置变化（插拔屏幕、改分辨率）会防抖后重新检测；会话解锁与睡眠唤醒后会重新应用 Gamma，并重新探测仍处于软件模式的显示器。

### 模板定时启用

每个模板可以设置一个每天重复启用的固定时段，默认关闭（保存模板时默认时段为 09:00 – 18:00），时段按本机当前时间计算：

- 前端在模板卡片上修改开始 / 结束时间或开关，调用 `POST /api/templates/schedule`；后端写回模板后立即执行一次排程检查，无需等待轮询。时间格式必须为 24 小时制 `HH:mm`（00:00–23:59），开始时间与结束时间相同会被拒绝并提示。
- 开始时间早于结束时间表示当天同一时段（如 09:00 – 18:00）；开始时间晚于结束时间表示跨夜时段（如 22:00 – 次日 07:00，包含当天的 22:00 到 24:00 与次日的 00:00 到 07:00，07:00 整点即退出）。
- 后台每 10 秒检查一次（程序启动后约 1.5 秒做首次检查；保存排程、删除模板时立即检查）。进入时段时，先把所有显示器当前的亮度、对比度、暖度与显示模式记录为回滚快照，再应用模板参数（显示器匹配规则与手动应用模板一致）；离开全部时段后，把快照恢复到匹配的显示器，并清除排程运行状态。
- 多个已启用模板的时段重叠时，开始时间最近的那一个生效（例如 A 为 09:00 – 18:00、B 为 17:00 – 08:00，在 17:00 之后由 B 生效；B 关闭或离开时段后若 A 仍在时段内则切回 A），不会改变最初进入时段时记录的回滚快照。
- 时段内手动拖动滑块不会被强行覆盖；关闭某个正在生效模板的开关、修改时段使其不再覆盖当前时间，或删除该模板，都会触发检查，必要时立即恢复回滚参数。
- 排程运行状态保存在 `Luma-data\schedule_state.json`（当前生效模板 Id 与回滚快照），因此生效期间关闭再重启 Luma 仍保持该模板；如果在关闭期间时段已结束，重启后首次检查会自动恢复回滚参数。若启动时正在某个已启用模板的时段内，则会先读取配置、再进入该模板并记录回滚快照。
- 电脑关机或 Luma 未运行时排程不会动作；Luma 不会唤醒电脑，也不会补应用过去已经结束的时段，只按当前时间判断是否处于时段内。

### 界面窗口架构（本地服务 + Edge 应用窗口）

借鉴 Hush / Chord 的做法，UI 不再由 WinForms 自绘，而是：

1. `Luma.exe` 启动一个只绑定 `127.0.0.1` 的 HTTP 服务（`TcpListener` 手写 HTTP/1.1，无需管理员权限注册 URL ACL）。页面、样式、脚本与图标全部作为托管资源内嵌在 exe 中，不读写外部前端文件。
2. 以 `msedge.exe --app=http://127.0.0.1:<端口>/ --user-data-dir=<数据目录>\ui-profile --window-size=1220,820 --window-position=X,Y` 启动独立应用窗口，独立 profile 与用户日常浏览器完全隔离，并附带 `--no-first-run --disable-sync --disable-background-mode` 等参数。
3. 前端每 1 秒轮询 `/api/state` 保持同步；滑动采用乐观更新 + 每控件 45 ms 节流合并 + pending 保护，避免轮询回跳；刷新检测期间 350 ms 快轮询。
4. 只保留一个界面窗口；再次唤起、单击托盘或第二次启动都会找到已有窗口并置前（在后台进程中通过模拟 Alt 轻敲解除前台锁 + `AttachThreadInput` + `BringWindowToTop` / `SetForegroundWindow`，与 Chord 相同）。

**本地 API**（除 `/api/health` 外都要带页面内嵌的 `X-Luma-Token` 请求头，32 字节随机 hex，随页面下发；服务还校验 `Host` 必须为 `127.0.0.1:<端口>` 或 `localhost:<端口>`，若带 `Origin` 必须同源；响应带 CSP 等安全头）：

| 方法与路径 | 作用 |
| --- | --- |
| `GET /api/health` | 免鉴权健康检查：`{"app":"luma","version":"1.5.0"}` |
| `GET /api/state` | 显示器列表、后端、DDC 能力、亮度/对比度/暖度/色温、分辨率与当前刷新率、可用显示模式 `modes`（按分辨率分组的刷新率列表）、探测状态、版本、`templates`（含 `scheduleEnabled` / `start` / `end` / `scheduled`）、`scheduledTemplateId`、`autostart` 与 `dataDir` |
| `POST /api/mode` | `{index, width, height, refreshRate}`，把指定显示器切换到所选分辨率与刷新率（需在该显示器的可用模式列表中） |
| `POST /api/set` | `{index, field, value}`，按显示器序号设置 `brightness` / `contrast` / `warmth` |
| `POST /api/preset` | `{index, value}`，序号 0 表示全部屏幕 |
| `POST /api/reset` | `{index}`，序号 0 表示全部屏幕 |
| `POST /api/refresh` | 重新探测 DDC/CI |
| `POST /api/window/show` | 显示并置前界面窗口（窗口已关闭则重新启动） |
| `POST /api/quit` | 响应后约 180 ms 完全退出（停止服务、关闭窗口、恢复中性 Gamma） |
| `POST /api/templates/save` | `{name}`，把当前所有显示器参数存为模板；名称去首尾空白、1–24 字符，同名覆盖 |
| `POST /api/templates/apply` | `{id}`，把模板参数写回匹配的显示器（按设备名 → 显示器名 → 位置匹配） |
| `POST /api/templates/rename` | `{id, name}`，重命名模板（不能与其它模板重名） |
| `POST /api/templates/delete` | `{id}`，删除模板（若删除的是当前定时生效的模板，会触发检查并恢复回滚参数） |
| `POST /api/templates/schedule` | `{id, enabled, start, end}`，设置模板的每日定时启用；`start` / `end` 为 `HH:mm`，二者不能相同；成功后立即做一次排程检查并返回最新状态 |
| `POST /api/autostart` | `{enabled}`，开启 / 关闭当前用户开机自启（`HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的 `Luma` 值） |
| `GET /` `/styles.css` `/app.js` `/favicon.ico` | 内嵌静态资源 |

## 快捷键与托盘

| 快捷键 | 作用 |
| --- | --- |
| `Ctrl + Alt + Shift + ↑` | 全部屏幕亮度 +5% |
| `Ctrl + Alt + Shift + ↓` | 全部屏幕亮度 −5% |
| `Ctrl + Alt + Shift + ←` | 全部屏幕色温更冷（暖度 −5） |
| `Ctrl + Alt + Shift + →` | 全部屏幕色温更暖（暖度 +5） |

快捷键组合刻意避开 Intel 显卡驱动默认的 `Ctrl + Alt + 方向键` 旋转屏幕热键。亮度热键以主滑块当前值为基准（各屏亮度平均值），色温热键以各屏幕暖度的平均值为基准。

托盘图标为黑底白色太阳（从内嵌 `Luma.ico` 按系统 DPI 精确取档）：

- 单击托盘图标：重新显示并置前窗口。
- 右键菜单（与 PeriphPower 同款 Win11 自绘卡片：白底圆角、灰色标题、状态行、细分隔线、圆角悬停高亮与绿色对勾）：顶部显示 `Luma` 与“N 台显示器 · 平均亮度 X%”，下方为“打开 Luma”、全部亮度 25% / 50% / 75% / 100%（各屏亮度一致且等于某档时该项显示绿色对勾）、“重置全部”、“退出 Luma”。

Luma 只允许一个实例：再次运行 `Luma.exe` 会唤出已运行实例的窗口，不会启动第二个进程。`--screen secondary` 会让新窗口在副屏居中打开（多屏调试用；已有独立 profile 会记住上次窗口位置）。

## 命令行

`Luma.exe` 同时是一个命令行工具，参数以 `-` 开头且不是界面启动参数时，直接执行并退出，输出为 UTF-8。

| 参数 | 说明 |
| --- | --- |
| `--list [--json]` | 列出显示器序号、设备名、主屏标记、分辨率与刷新率、后端（ddc / software / unsupported / unavailable）、DDC 能力、当前亮度 / 对比度 / 暖度与色温。加 `--json` 输出 JSON |
| `--brightness <all\|序号> <0-100>` | 设置亮度（DDC 或软件 Gamma） |
| `--contrast <all\|序号> <0-100>` | 设置对比度（仅 DDC 支持时；不支持返回失败） |
| `--warmth <all\|序号> <0-100>` | 设置暖度（0 = 6500K，100 = 2700K） |
| `--mode <序号> <宽>x<高>[@刷新率]` | 切换指定显示器的分辨率与刷新率；省略刷新率时取该分辨率下最高刷新率 |
| `--screen secondary` | 以副屏居中位置打开界面窗口 |
| `--minimized` / `--no-window` | 启动时不打开界面窗口，只驻留托盘与后台服务 |
| `--no-tray` | 不创建托盘图标（调试或便携嵌入用） |
| `--port <端口>` | 指定本地服务端口（默认 17895；被占用时自动顺延，最多尝试 20 个） |
| `--version` | 输出版本号 |
| `--help` / `-h` | 输出用法说明 |

显示器序号从 1 开始，与 `--list` 一致；修改成功后会写入 `Luma-data\settings.ini`。例如：

```powershell
# 列出所有显示器（JSON 便于脚本处理）
Luma.exe --list --json
# {"displays":[{"index":1,"name":"显示器 01","device":"\\\\.\\DISPLAY1","primary":true,"width":1920,"height":1080,
#   "backend":"software","ddc":{"brightness":false,"contrast":false},"brightness":100,"contrast":null,"warmth":0,"kelvin":6500}, ...]}

# 把 2 号显示器亮度设为 65%，然后恢复为 50%
Luma.exe --brightness 2 65
Luma.exe --brightness 2 50

# 2 号显示器色温暖度 100（约 2700K），再恢复为 0（6500K）
Luma.exe --warmth 2 100
Luma.exe --warmth 2 0
```

退出码：`0` 成功；`1` 未预期的异常；`2` 参数错误；`3` 目标显示器不支持或写入失败（错误信息输出到标准错误）。注意 `--brightness all` 对不支持 DDC 的屏幕会走软件 Gamma，会改变该屏幕桌面画面的明暗。在 PowerShell 中如需重定向输出，请用 `Start-Process -Wait -RedirectStandardOutput`。

开发调试时，先设置环境变量 `LUMA_DEV_INSTANCE=1` 再启动 `Luma.exe`（建议把开发版编到另一个目录）：它会使用独立的单实例互斥量与唤出事件，默认端口改为 17995，并为 Edge 额外加上 `--remote-debugging-port=17996`（供 CDP 自动化测试，正式构建不启用）；配合 `--screen secondary` 可只在副屏打开调试窗口。

## 数据与配置

配置保存在 exe 同级的 `Luma-data\settings.ini`。如果 exe 所在目录不可写（例如放在 `Program Files`），会自动回退到 `%APPDATA%\Luma\settings.ini`。文件为 UTF-8 文本，设备名与名称用 Base64 编码以避免转义问题：

```ini
# Luma settings
[window]
x=2390
y=175
[display.0]
dev=XFwuXERJU1BMQVkx
name=5pi+56S65ZmoIDAx
brightness=100
contrast=50
contrast_set=0
warmth=0
[display.1]
dev=XFwuXERJU1BMQVky
name=5pi+56S65ZmoIDAy
brightness=50
contrast=75
contrast_set=1
warmth=0
```

- `Luma-data\ui-profile\` 是 Edge 应用窗口的独立用户数据目录，由 Chromium 创建与维护，用来记忆窗口位置、缩放、侧栏收起状态与页面状态；删除后下次启动会重新创建并居中打开窗口。`[window]` 段保留用于兼容旧版配置。
- 每台显示器一个 `[display.N]` 段，按“设备名 + 显示器名”匹配；同一设备名也能匹配，换接口后尽量沿用原设置。
- `contrast_set=1` 表示用户调整过对比度，下次探测完成后会自动写回；`warmth` 为暖度 0–100。
- `Luma-data\templates.json` 保存模板列表（UTF-8 JSON）：每条模板含唯一 `Id`、`Name`、创建 / 更新时间、`Displays` 数组（每台显示器的设备名、名称、位置、亮度、对比度、是否有对比度、暖度、是否有显示模式、宽、高、刷新率），以及定时相关字段 `ScheduleEnabled`（默认 `false`）、`Start`（默认 `"09:00"`）、`End`（默认 `"18:00"`）。旧版本模板文件缺少这些字段时会自动补默认值（缺失 `HasMode` 的旧模板应用时不改变分辨率与刷新率）。
- `Luma-data\schedule_state.json` 保存模板排程的运行状态：`ActiveId`（当前定时生效的模板 Id，空字符串表示没有）与 `Rollback`（进入时段前捕获的所有显示器参数快照，含亮度、对比度、暖度与分辨率 / 刷新率）。每次进入 / 切换 / 退出定时时段时更新；没有生效排程时文件内容为空状态。
- 开机自启只在设置页开关打开时写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `Luma` 字符串值，内容为 `"<当前 Luma.exe 的完整路径>" --minimized`；关闭开关会删除该值，不写入其它注册表位置，不需要管理员权限。移动 exe 后旧启动项会指向失效路径，设置页会提示“检测到旧的启动项”，重新开关一次即可更新。
- 删除 `Luma-data` 即清除全部设置与模板（已开启的开机自启需在设置页关闭，或在注册表 Run 中删除 `Luma` 值）。Luma 没有任何对外网络访问，本地服务只绑定 `127.0.0.1` 并有 token 校验，不收集、不上传任何数据。

## 已知限制

- DDC/CI 是否可用取决于显示器、线材（HDMI / DisplayPort 通常支持，部分 VGA、转接器、KVM 不行）和显卡驱动；笔记本内置屏、多数虚拟显示适配器不支持 DDC。不支持 DDC 的屏幕亮度改走软件 Gamma，对比度则不可调。
- 软件 Gamma 调光改变的是显卡输出曲线而不是背光：画面变暗但背光仍全亮，截图与录屏不受影响；部分独占全屏游戏、HDR 模式或某些色彩管理路径可能绕过或重置 Gamma 表。切换全屏、解锁、休眠恢复后 Luma 会重新应用，但进程被强制结束时不会恢复，需重新启动 Luma 或重新登录。
- 界面窗口依赖 Microsoft Edge。没有 Edge 时会退回默认浏览器普通标签页打开，此时不会有独立应用窗口、任务栏图标替换与关闭驻留行为（关闭标签页不会退出 Luma，可继续用托盘与快捷键）。
- Edge 应用窗口保留系统标题栏（与 Hush / Chord 一致），外观由 Windows 主题决定；窗口关闭按钮的行为是关闭界面并驻留托盘，完全退出请用页面右下角“退出”或托盘菜单“退出 Luma”。
- 分辨率与刷新率的可选列表来自 Windows 与显卡驱动报告的显示模式；切换分辨率后桌面与窗口布局、DPI 缩放由 Windows 自行处理，Luma 不会修改 DPI 缩放。极少数依赖重启的显示模式会提示需要重启，部分独占全屏程序可能需要重新进入全屏。模板会保存并恢复分辨率与刷新率；若目标显示器不支持模板中记录的模式，会跳过该项模式切换并给出提示，其余参数照常应用。
- 对比度只通过 DDC/CI 修改显示器硬件设置，不支持时界面显示“DDC/CI 不支持”，临时通信失败时显示“DDC 未响应”。
- 亮度与对比度的 DDC 写入会直接改变显示器自身的设置，退出 Luma 不会把它们改回去；正常“退出”只把 Gamma 恢复为线性（6500K、亮度因子 1）。要恢复原亮度/对比度可手动拖回或使用“重置”。
- 色温是软件降蓝的近似效果（6500K → 2700K 的平滑过渡），并非硬件 ICC 色彩校准；暖度越高画面越偏橙、整体亮度略降。
- 软件调光亮度下限约为 8%（亮度因子 0.08），并非完全黑屏。
- 每张卡片的重置会把亮度恢复为 100%、色温恢复为 6500K，支持 DDC 对比度的显示器同时把对比度恢复为 100%；“重置全部”会对所有屏幕执行同样的重置。
- 混合显卡输出（核显 + 独显各接一块屏）、多显示器不同 DPI 缩放的极端组合未做逐一适配；界面按 Chromium 自身的高 DPI 支持渲染。
- 模板保存的是“保存那一刻所有显示器”的亮度、对比度、色温、分辨率与刷新率；应用时只对当前仍能匹配到的显示器生效（已断开的屏幕会被跳过），且不会修改当前并非 DDC 对比度可调的设置。模板名称最多 24 个字符，不允许与已有模板重名（重命名时）；保存同名模板会直接覆盖。
- 模板定时启用的已知限制：每个模板只支持一个每天固定时段，不支持按星期、多时段或节假日例外；默认时段为 09:00 – 18:00、默认不启用；开始与结束时间相同非法；排程检查间隔约 10 秒，生效 / 恢复可能有最多约 10 秒延迟（保存排程时立即检查）；时段结束时恢复的是进入时段前的参数快照，而不是保留模板参数；若在时段内手动调整过参数，退出时段时仍会恢复进入前的快照；Luma 未运行或电脑处于关机状态时不会执行排程，也不会补跑已错过的时段；系统时间被手动大幅调整后，下一次检查会按新的当前时间重新判断；跨夜时段以午夜切分（例如 22:00 – 07:00），进入时段时只捕获一次回滚快照。若希望时段结束后保持模板参数、或需要更细的排程规则，需要后续版本调整。
- 开机自启依赖当前用户的 Run 注册表项并指向当前 exe 路径；免安装程序若移动到其它目录或改名，需要在设置页重新开关一次。被杀软或系统策略拦截时设置页会显示失败原因。
- 图标大于 96 px 的档位（128 / 256）以 PNG 存储，只供资源管理器大图标等场景使用；任务栏 / 标题栏 / 托盘在 100%–400% 缩放下都命中精确的 DIB 帧。
- exe 未做代码签名，Windows SmartScreen 可能在首次运行时提示未知发布者。

## 从源码构建

源码位于 `source\`，可只依赖 Windows 自带的 .NET Framework 4.x 编译器完成构建（无需 Visual Studio、SDK 或 NuGet）：

| 文件 | 作用 |
| --- | --- |
| `Program.cs` | 入口：界面启动参数（`--screen` / `--minimized` / `--no-tray` / `--port`）与命令行工具（`Cli`）、单实例互斥量与唤出事件 |
| `AppCore.cs` | 线程安全核心（`partial class AppCore` 主文件）：显示器模型、对外操作、热键动作、配置保存防抖、生命周期与持久化 |
| `AppCore.Templates.cs` | `AppCore` 分部：模板增删改查、重命名、快照与持久化 |
| `AppCore.Schedule.cs` | `AppCore` 分部：模板定时排程（10 秒定时检查、时段匹配与重叠优先级、回滚快照捕获 / 恢复、排程运行状态持久化） |
| `AppCore.Probe.cs` | `AppCore` 分部：后台探测线程（显示器探测、DDC 探测与自动复查） |
| `AppCore.Ddc.cs` | `AppCore` 分部：DDC 写队列（55 ms 合并、失败退避重试）与 Gamma 重应用（含伽马表缓存） |
| `AppCore.Snapshot.cs` | `AppCore` 分部：状态快照组装（显示器 / 模板 / 自启状态缓存、模式与快照代次缓存） |
| `HttpServer.cs` | `TcpListener` 极简 HTTP/1.1 服务：静态资源、API 路由（含模板排程接口）、token / Host / Origin 校验、CSP 与安全响应头 |
| `WebUi.cs` | 从 exe 托管资源加载 `index.html` / `styles.css` / `app.js` / `Luma.ico` 并注入页面 token |
| `AppWindow.cs` | `WindowManager`：查找 Edge、`--app` 启动、窗口定位、单窗口激活置前、`WM_SETICON` 图标替换（任务栏 24×DPI/96、标题栏 `SM_CXSMICON`）与 `ITaskbarList` 刷新 |
| `AppHost.cs` | `ApplicationContext`：隐藏消息窗口（全局热键）、托盘图标与右键菜单构建、800 ms 窗口守护、关闭窗口提示驻留、系统事件、单实例唤出监听、退出清理 |
| `TrayMenu.cs` | Win11 风格自绘托盘菜单（`Form`）：白色大圆角卡片、CS_DROPSHADOW 阴影、灰色标题、深色状态行、细分隔线、圆角悬停高亮、绿色对勾，按系统 DPI 缩放并在工作区内自动定位 |
| `Native.cs` | P/Invoke：dxva2 物理显示器与 VCP、`EnumDisplaySettingsEx` / `ChangeDisplaySettingsEx` 与 DEVMODE、`QueryDisplayConfig` 友好名称、`SetDeviceGammaRamp`、窗口枚举/激活/图标/DPI 等 |
| `DisplayModel.cs` | 显示数据模型：`DdcSupport` 枚举、`DisplayModeInfo`、`DisplayInfo`、`ProbeResult` |
| `DisplayManager.cs` | `partial class DisplayManager`：枚举显示器、显示模式枚举与切换、加载保存值、DDC 探测与读写 |
| `ColorTemp.cs` | `DisplayManager` 分部：Gamma 曲线、伽马表缓存与色温乘数、恢复中性 |
| `Settings.cs` | `Luma-data\settings.ini` 的读写与显示器匹配 |
| `AutoStart.cs` | 开机自启：读写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `Luma` 值，提供 `supported / enabled / registered / command / stale` 状态 |
| `Templates.cs` | 模板模型与持久化：`Luma-data\templates.json` 的加载、保存（同名覆盖）、重命名、删除与快照；模板的定时字段（`ScheduleEnabled` / `Start` / `End`）及时间校验；`Luma-data\schedule_state.json` 排程运行状态（`ActiveId` + `Rollback`）的读写 |
| `Controls.cs` | `Theme` 配色字体与 `IconFactory` 图标加载及矢量回退 |
| `TrayRender.cs` | `MinimalMenuRenderer` / `MinimalColorTable`：托盘菜单与迷你图标渲染（原 `MainForm.cs` 中仍在使用的部分） |
| `web\index.html` `styles.css` `app.js` | 界面：侧栏 + 三视图（显示控制 / 模板 / 设置）结构、Codex 风格样式（暖白底、圆角卡片、彩色渐变主控面板、玻璃质感统计条、彩色色温滑轨、可收起侧栏、独立滚动卡片区、弹窗与空态）、状态轮询（带序号防旧数据覆盖）与模板定时 / 模板 / 自启 / 侧栏交互逻辑 |
| `app.manifest` | `asInvoker`、Windows 10/11 兼容性、PerMonitorV2 高 DPI、Common Controls v6 |
| `Luma.ico` | 19 档多尺寸图标（16 / 20 / 24 / 28 / 30 / 32 / 36 / 40 / 42 / 48 / 54 / 56 / 60 / 64 / 72 / 84 / 96 / 128 / 256）：全部档位统一为黑底圆角方块 + 白色 8 芒线太阳（托盘 16 / 20 px 与任务栏图标同一样式），方块向内收 5% 以匹配任务栏其他应用图标的视觉大小；≤96 px 用 32 位 DIB 存储，128 / 256 px 用 PNG。同时作为 Win32 图标资源与托管资源嵌入 exe |
| `build.ps1` | 调用 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` 编译并嵌入 Web 资源 |

构建命令（在任意 PowerShell 中）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "source\build.ps1"
```

脚本以 `/target:winexe /optimize+ /platform:anycpu /codepage:65001 /utf8output /win32manifest:app.manifest /win32icon:Luma.ico /resource:Luma.ico,Luma.Luma.ico /resource:web\index.html,Luma.web.index.html /resource:web\styles.css,Luma.web.styles.css /resource:web\app.js,Luma.web.app.js` 调用 .NET Framework 4.x 的 `csc.exe`，只引用 `System.dll`、`System.Core.dll`、`System.Drawing.dll`、`System.Windows.Forms.dll`、`System.Web.Extensions.dll`，输出到上一级目录的 `Luma.exe`（约 600 KB）。源码遵循 C# 5 语法（该编译器不支持 `$""` 插值、`?.`、表达式体成员等新语法）。

## 参考与致谢

- 功能与交互思路参考了 GitHub 上的同类开源项目：[Monitorian](https://github.com/emoacht/Monitorian)（MIT）、[Twinkle Tray](https://github.com/xanderfrangos/twinkle-tray)（MIT）、[ClickMonitorDDC](https://github.com/clickmonitorddc/ClickMonitorDDC)、DimScreen 等；Luma 没有复用它们的代码，仅使用 Windows 自带的 DDC/CI 与 Gamma API 独立实现。
- 界面窗口方案（本地 HTTP 服务 + Edge `--app` 独立窗口 + 原生窗口图标替换 + 前台锁解除置前）参考了 Hush 与 Chord 的实现思路，按 C# / .NET Framework 4 重写。
- 色温到 RGB 的近似换算使用 Tanner Helland 的公开算法。
- DDC/CI 读写使用 Windows 自带的 dxva2.dll High Level Monitor Configuration API；分辨率与刷新率切换使用 user32.dll 的 `EnumDisplaySettingsEx` / `ChangeDisplaySettingsEx`，实现方式参考 pinvoke.net 与 Monitorian / Twinkle Tray 等开源显示器工具的通行做法。
- 界面视觉语言参考 Codex 官网的暖白纸感、细描边与柔和渐变；所有图标与标识均为本地自绘，与 OpenAI / Codex 无关联，也未获得其背书。