# LDD 灵动岛（Windows 桌面版）

单文件自包含 exe：`D:\LDD\dist\LDD.exe`（双击即用，不需要装 .NET）
源码：`D:\LDD\src\LDD`（17 个 C# 文件，全部 `namespace LDD`）

## 一、运行与权限

- 系统：Windows 10 2004（Build 19041）及以上 / Windows 11，x64。
- 普通权限即可运行：三形态、三材质、通知捕获、音量、媒体频谱、托盘、设置、调试、IPC。
- 需要管理员：开机自启（写 HKLM Run）、整机性能调度（电源计划 / 进程优先级）。非管理员时这些板块置灰并给出提示，程序其余功能照常。
- 帧率：官方 PresentMon 2.6.0 已内嵌，首次触发自动释放到 `%LOCALAPPDATA%\LDD\tools`，无需手动放；也可在设置里指定外部路径。ETW 采集需要管理员，因此帧率建议右键“以管理员身份运行”。

## 二、已实现能力

1. 三种核心状态
   - 常驻胶囊：悬浮胶囊窗口，设置内进度条 + ± 调宽高 / XY 偏移，JSON 持久化，多显示器边界校验（窗口不出屏）。
   - 顶部隐藏：RenderTransform 式移出屏幕顶端，通知 / 音量 / 游戏 / 性能事件触发滑出，弹性回弹，置顶全程保持。
   - Mac 刘海：强制顶部居中、3.45:1（宽=高×3.45）、顶部直角底部大圆角，只允许调高度，X 偏移锁定置灰；事件触发内部原地膨胀，窗口不位移，内容限制在刘海轮廓内。
2. 视觉材质（优先级最高，不因 CPU/内存指标降级）
   - 纯黑：真胶囊 Region，顶部直角 / 底部大圆角。
   - Mica 云母：深色纵向渐变 + 顶部高光 + 1px 半透明描边，区别于纯黑的石墨灰。
   - 液态玻璃：深色玻璃渐变 + 左上角冷蓝光晕 + 右侧反光带 + 描边，保留玻璃的通透感。
   - 液态玻璃仿 **AcrylicBlur**：冷色雾面渐变 + 磨砂颗粒 + 两团低饱和柔光 + 顶部乳白透光；不启用 DWM 丙烯酸，避免其在圆角外补黑边和双缓冲残影。
   - 三套材质都通过 `SetWindowRgn` 按胶囊/刘海轮廓裁切，矩形窗口四角不再露出黑底；材质完全自绘，不再让 DWM 在圆角外补黑色系统边框。
3. 置顶与防捕获
   - 三模式统一 `HWND_TOPMOST`，600ms 节流；修复 WinForms `ShowInTaskbar=false` 生成隐藏 owner 导致置顶失效的问题（现在 owner=0，`WS_EX_TOPMOST` 常驻，实测可压在 Office 激活向导等普通窗口之上）。
   - 主岛 / 设置 / 调试三窗独立；`WS_EX_TOOLWINDOW` 去掉任务栏图标；`SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` 防录屏（Build < 19041 自动关闭）。
   - 交互动效走 **WS_EX_LAYERED + UpdateLayeredWindow**：按下整岛缩到 86%，松开从当前大小整体扩到预设尺寸的 116%，再线性回落；整个窗口、材质、文字、频谱一起缩放，四边同时外扩，不会只放大字体。
   - 动画由 8ms 高精度定时器驱动，约 120fps 更新；不再每帧改 Bounds/SetWindowRgn，避免 DWM 重排、鼠标 enter/leave 抖动和掉帧。
3.5 全岛动效（高精度 8ms 定时器，约 120fps；材质层与扫光层缓存，空闲不重建渐变）
   - 常驻：呼吸光点 + 卫星绕行 + 状态电平（有音乐用真实频谱，否则正弦呼吸）+ 5.2s 扫光 + 秒级时钟。
   - 通知：图标呼吸光晕 + 外圈倒计时弧 + 底部倒计时线 + “点击跳转 ›”箭头轻跳 + 扫光。
   - 音量：百分比大字 + 扬声器声波扩散 + 音量条流动高光。
   - 媒体：唱片双弧旋转 + 环上跑动光点 + 频谱条。
   - 游戏：FPS 呼吸光晕 + 小火箭上下浮动 + 跳焰 + 星尾 + 上升速度线。
   - 性能：CPU/GPU/RAM 流光条 + 右侧 26 点历史折线与末端脉冲点。
   - 小火箭升空：机身上升、双色尾焰、烟圈、速度线、星光、进度条。
   - 内存清理：4 叶风扇旋转 + 外圈进度弧 + 气流弧 + 8 颗尘点被吸入；完成变绿 + 脉冲环。
   - 刘海模式同样全覆盖：呼吸点、倒计时线、频谱条、三行电平、迷你火箭、风扇、高光。
4. 通知捕获（“尽量拿全”）
   - `SetWinEventHook` 推送回调（非轮询），白名单覆盖微信 / QQ / TIM / 钉钉 / 飞书 / 小红书 / 百度网盘 / 浏览器 / 系统 Shell。
   - 非白名单进程：只要弹窗落在屏幕右下角 toast 区域（200–720 × 50–340）也抓，覆盖自绘弹窗。
   - 文本三层：子窗口文本 → UI 文本 → 截图 OCR（`PrintWindow(PW_RENDERFULLCONTENT)` 优先，失败回退屏幕拷贝；小窗 2 倍放大再识别，中文可读）。已实测：自绘无标题弹窗可抓到“小红书 / 小林 点赞了你的笔记”。
   - 过滤 Shell 噪音（任务栏 / 托盘溢出 / 任务视图 / “运行中的应用程序”）。
   - 左键：把点击 PostMessage 转发回源弹窗，并激活同应用最大窗口（微信点通知进会话即走这条链）；右键：菜单。悬停阻止自动收缩，超时收缩。
5. 音量联动：Core Audio `IAudioEndpointVolume` 回调，滑出 / 刘海内展开，音量条动画。
6. 媒体：SMTC 读系统媒体会话；WASAPI Loopback（NAudio）算频谱；播放音乐自动展开（可在设置关闭）；面板内可点击播放/暂停，拖动进度条跳转（SMTC `TryChangePlaybackPositionAsync`）；刘海内频谱缩放；静音归零。
7. 整机性能调度：`powrprof` 电源计划切换（高性能 / 平衡 / 节能 / 卓越性能）、处理器能效偏好、电池/交流两套策略；游戏进程提优先级、后台节流（不用 RealTime）；GPU 利用率 / P-State（NVML / ADL / 核显计数器）；电池电量 / 速率 / 健康度，台式机隐藏电池 UI；退出或异常强制回滚快照。
8. 显卡与游戏优化：设置页 23 项（低延迟、垂直同步、帧率限制、电源管理、DLSS 帧生成、Reflex、HAGS、G-SYNC 等），无 NVIDIA 显卡整组隐藏；配置持久化。**NVAPI DRS 写入未接**，页面会明确提示（不伪造 setting ID，避免写坏驱动配置）。
9. 游戏识别与开局清理
   - 自动识别整屏游戏窗口（≥92% 宽、≥85% 高、非工具窗），排除浏览器 / Office / 终端 / 桌面 Shell / 输入法 / NVIDIA Overlay / 豆包等误报；也支持在设置页勾选进程名，适配窗口化游戏。
   - 顶层窗口帧率（PresentMon 2.6.0 ETW，不注入）；非管理员直接显示“需管理员运行”，不再每秒空跑采集器。
   - **开启游戏自动清理内存**：检测到新游戏 → 小火箭升空 1.1s → 风扇旋转清理；`EmptyWorkingSet` 只整理占用 >80MB 的后台进程（最多 40 个），跳过系统关键进程 / 前台游戏 / LDD 自身；做完显示 `+N MB / M 个进程`。游戏结束连续 3 秒无窗口才判定退出，避免切桌面反复触发。
   - 多游戏候选、进程图标自动圆角。
10. 托盘 + 设置 + 调试
    - 托盘：设置 / 打开调试窗口 / 隐藏 / 重启 / 退出；岛右键同入口。
    - 设置：四角圆角，左导航右面板，10 页（常规、音乐、小组件、插件、游戏监控、动画参数、整机性能调度、显卡与游戏优化、高级调试、关于），页面构建后缓存复用，切换不再重建控件；导航选中底板滑动；参数用进度条 + ±，改动即时预览；标题栏固定—/▢/✕ 三键并随窗口宽度重新布局，不会跑到屏幕外；刘海模式 X 偏移锁定置灰。
    - 调试：默认不实例化；托盘唤醒后看日志、实时参数、手动发 IPC 命令；关闭后无额外开销。
11. IPC：本地回环 TCP `127.0.0.1:50988`（主通道，已实测）+ 命名管道 `\\.\pipe\LDD.Island.v1`（兼容，首包 2s 超时保护）。命令：`get-state` / `set-mode floating|hidden|notch` / `theme black|mica|glass` / `trigger notify|volume|media|game|perf|launch|clean` / `clean` / `history` / `jump` / `fps [pid]` / `settings` / `debug` / `hide` / `show` / `quit`。
12. 熔断与回滚：性能、音频、通知、游戏、材质、置顶、自启、IPC、显卡各模块独立 try-catch；性能类故障立刻回滚系统参数；UI 对应组置灰并显示原因。

## 三、已知边界（如实说明）

- NVAPI 23 项目前只做“页面 + 持久化 + 无卡隐藏”，写入驱动配置未接；接之前需要逐项核对 DRS setting ID。
- 帧率依赖 PresentMon 2.6.0（已内嵌进 exe，首次使用释放到 `%LOCALAPPDATA%\LDD\tools`）；非管理员时 ETW 必然 access denied，界面直接提示“需管理员运行”。
- 微信通知点击跳转走“转发点击 + 激活主窗口”，需以实际微信弹窗为准做一次人工确认；不同版本微信弹窗类名可能变化，若抓不到可在调试窗口看日志再补类名。
- 材质为自绘并按 Region 精确裁切：为避免 DWM 丙烯酸/系统圆角在窗口四角补黑边，材质主题不再依赖 DWM 背景，圆角由 Region 精确控制；代价是没有系统投影。
- 内存清理使用 `EmptyWorkingSet`：立刻释放工作集，后续访问会重新缺页；只处理 >80MB 的后台进程，不碰前台游戏/系统关键进程。
- 命名管道在部分机器首包会阻塞，因此 TCP 为主通道；管道保留兼容并加了超时。
- 实测（测试机 1920×1080 / 150% 缩放、单文件运行）：动效使用分层窗口 + 8ms 高精度定时器，实测约 18 次更新/140ms；渲染约 2–8ms/帧，材质与扫光缓存后不再每帧重建；隐藏态约 25MB。

## 四、配置与日志

- 配置：`%LOCALAPPDATA%\LDD\LDD.config.json`
- 日志：`%LOCALAPPDATA%\LDD\LDD.log`
- 性能快照：`%LOCALAPPDATA%\LDD\perf_snapshot.json`（退出回滚用）
- 启动参数：`--settings` 直接开设置，`--debug` 直接开调试。

## 五、构建

```
dotnet build D:\LDD\src\LDD\LDD.csproj -c Release
dotnet publish D:\LDD\src\LDD\LDD.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o D:\LDD\dist
```

## 六、IPC 示例（PowerShell）

```powershell
$c = New-Object System.Net.Sockets.TcpClient
$c.Connect('127.0.0.1', 50988)
$s = $c.GetStream()
$w = New-Object System.IO.StreamWriter($s); $w.AutoFlush = $true
$w.WriteLine('set-mode notch')
$r = New-Object System.IO.StreamReader($s)
$r.ReadLine()
$c.Close()
```

