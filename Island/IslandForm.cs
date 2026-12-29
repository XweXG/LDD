// File: Island/IslandForm.cs
// Namespace: LDD
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace LDD
{
    internal class IslandForm : Form
    {
        // ui205：Extract = 解压进度卡（ExtractHub 自动探测）。
        internal enum Kind { Idle, Notify, Volume, Media, Game, Perf, Launch, Clean, Ai, NotifyMore, Portal, Device, Extract, Clock }

        // 全局单色强调色：只用一种近白色，所有波形/进度/图标不再出现彩色霓虹。
        private static readonly Color Mono = Color.FromArgb(238, 242, 248);
        // 传送门凝光：与高斯主题同一支紫。用白（Mono）做边光在深卡面上只剩一条
        // 灰线，看不出“系统在吸文件”，所以单独给一支品牌色。
        private static readonly Color PortalGlow = Color.FromArgb(176, 138, 255);

        private Kind _kind = Kind.Idle;
        private NotifyItem _notify;
        private long _notifyAt;
        private int _notifyOldCount;
        private MediaItem _media;
        private PerfItem _perf;
        private GameItem _game;
        private CleanStat _clean;
        private AiItem _ai;
        private long _aiStart;
        // ui196：全设备连接中心当前卡片与到场时间（设备专属图标动效从 _deviceAt 起算）。
        private DeviceItem _device;
        private long _deviceAt;
        // ui205：解压进度捕获（ExtractHub -> Mods "extract"）。
        private ExtractItem _extract;
        private long _extractAt;
        private Bitmap _extractIcon;
        private string _extractIconKey = "";
        private readonly SmoothValue _extractProgAnim = new SmoothValue(0);
        // ui205：紧凑胶囊“不自动展开”策略 + 用户手动收起进行中任务后记住不再自动展开。
        private Action<bool> _dndHandler;
        private bool _manualCompactAi;
        private string _manualCompactAiApp = "";
        private string _manualCompactAiTask = "";
        private bool _manualCompactMedia;
        private string _manualCompactExtractKey = "";
        private long _manualCompactDeviceAt;
        private string _idleLayoutSig = "";
        private int _deviceHoldMs = 4000;
        private long _lastDevAnim;
        // ui180：预留的 AI 进度插件通道（xgwork-ai）状态：心跳超时、图标来源键、内容签名（心跳幂等用）。
        private int _aiTtlMs;
        private string _aiIconKey = "";
        private string _aiSig = "";
        // 灵动多开：主面板下方继续堆叠其它正在发生的内容，仍画在同一个
        // layered 窗口/同一块圆角壳里，不做第二个 Form，也不在动画中途换界面。
        private readonly List<Kind> _extras = new List<Kind>(3);
        // ui209：音乐 + 传送门同时存在时的“双重多消息展开”不是一张壳里的主卡 + 摘要行，
        // 而是各自完整的两张独立圆角卡（各自整壳、透明缝隙、各自渲染/热区），
        // 从常驻胶囊同时向下滑出。_dualSecondary 记录副卡，显示顺序固定 Media 在上、Portal 在下。
        private Kind _dualSecondary = Kind.Idle;
        private const int DualGap = 8;
        private Bitmap _dualBmpPrimary, _dualBmpSecondary;
        private Rectangle _dualMediaPrevRect, _dualMediaPlayRect, _dualMediaNextRect, _dualMediaBarRect;
        private Rectangle _dualPortalClearRect, _dualPortalMoreRect;
        private readonly List<Rectangle> _dualPortalRows = new List<Rectangle>(3);
        private readonly List<Rectangle> _dualPortalDelRects = new List<Rectangle>(3);
        // ui212：双卡改走同一套连续弹簧几何状态（绝对物理坐标，单位 px）。
        // 展开 / 收回 / 反向打断只切目标，不重建几何、不把进度归零，因此任何时刻
        // 打断都能从当前真实位置和速度接续，不再跳回整卡尺寸再重演。
        private const int DualPCx = 0, DualPTop = 1, DualPW = 2, DualPH = 3;
        private const int DualSCx = 4, DualSTop = 5, DualSW = 6, DualSH = 7;
        private readonly double[] _dualGeo = new double[8];
        private readonly double[] _dualVel = new double[8];
        private bool _dualAnimActive;
        private bool _dualTargetOpen;
        private bool _dualIdleOverlay;
        private bool _dualAnimSpritesValid;
        private int _dualSDelayMs;
        // ui218：收回时顶卡稍晚启动，形成“底卡先缩回、顶卡再吸入”的反向错峰；
        // 打断反向时短暂加强弹簧刚度，让速度连续但转向更利落。
        private int _dualPDelayMs;
        private int _dualRetargetBoostMs;
        private double _dualAnimMs;
        private Rectangle _dualIdleRect;
        private readonly double[] _dualTgt = new double[8];
        // 独立卡离屏渲染期间，告诉 DrawPortal 当前“可见尺寸”是卡片自己的尺寸，不是整岛矩形。
        private int _detachCardW, _detachCardH;
        private readonly List<Kind> _idleBadgeKinds = new List<Kind>(3);
        private readonly List<Rectangle> _idleBadgeRects = new List<Rectangle>(3);
        private string _badgeKey = "";
        private long _badgeBurstAt;
        private string _lastDrawInfo = "";
        private long _launchStart;
        private long _cleanStart;
        private long _showStart;
        private int _showHold;
        private int _volume = -1;
        // 频谱段数与 AudioHub 对齐（28 段）。这里只是首帧占位，
        // 真正的数据每帧整体替换这个数组。
        private float[] _bands = new float[AudioHub.SpectrumBands];
        private readonly List<int> _cpuHist = new List<int>();
        private readonly List<int> _gpuHist = new List<int>();
        private readonly List<int> _ramHist = new List<int>();

        private readonly UiClock _clock = new UiClock();
        // 连续量的统一动画器：数字、进度、电平不再逐帧硬跳。
        // 壳/窗口几何仍走原有 morph，避免出现第二套坐标。
        private readonly SmoothValue _volAnim = new SmoothValue(0);
        private readonly SmoothValue _aiProgAnim = new SmoothValue(0);
        private readonly SmoothValue _fpsAnim = new SmoothValue(0);
        private readonly SmoothValue _cpuAnim = new SmoothValue(0);
        private readonly SmoothValue _gpuAnim = new SmoothValue(0);
        private readonly SmoothValue _ramAnim = new SmoothValue(0);
        private int _mediaHot = -1;
        private int _extraHover = -1;
        private int _safeDrawFaults;
        private long _lastSafeDrawLog;
        private long _lastXgHitGuard;
        private long _lastXgLinkStamp;
        private int _dwmRestores;
        private long _lastDwmRestore;
        private long _lastDisplayRefresh;
        private long _lastDwmCheck;
        private uint _lastDwmPid;
        private long _lastCoverGuard;
        // Xbox FSE 活跃时系统只合成一个应用窗口，桌面悬浮层会被隐藏；
        // 此时停掉置顶争抢/取色守卫，退出 FSE 后立刻恢复，避免无意义 DWM 重排。
        private bool _fseActive;
        private Nat.WinEventDelegate _foregroundProc;
        private IntPtr _foregroundHook = IntPtr.Zero;
        private long _lastFx;
        private long _lastGuard;
        private long _lastTopmostCheck;
        private int _fxInterval = 40;
        private long _holdDeadline;
        // 前台窗口变化监测：临时卡展开后用户切到别的程序，应当自己收回，
        // 而不是靠 12 秒停留计时（鼠标还在岛上时那个计时根本不会到点）。
        private long _lastFgCheck;
        private IntPtr _fgWatch;
        private readonly ConcurrentQueue<(string Kind, object Payload)> _busQueue = new ConcurrentQueue<(string, object)>();
        private readonly ConcurrentDictionary<string, object> _busLatest = new ConcurrentDictionary<string, object>();
        private int _busDrainScheduled;
        private IDisposable _busSubscription;

        private double _t = 1;
        private double _slide = 1;
        private bool _expanding;
        private bool _hover;
        private double _ms = 1.0;        // 鼠标微缩放（悬停略放大 / 按下略缩小）
        private double _msTarget = 1.0;
        private double _msVel;           // ui218：微缩放的连续速度，悬停进出中途可自然折返
        private long _lastAnim;
        private long _lastSpin;
        private int _lastShapeH;
        private long _lastShapeAt;
        private long _mediaAt;
        private long _demoMediaAt;
        private bool _menuOpen;
        private Rectangle _mediaBarRect;
        private Rectangle _mediaPlayRect;
        private Rectangle _mediaPrevRect;
        private Rectangle _mediaNextRect;
        private bool _mediaPlayPressed;
        // ui215：Windows 时钟（闹钟 / 计时器）镜像与卡面按钮热区
        private ClockSnapshot _winClock = new ClockSnapshot();
        private string _winClockSig = "";
        private Rectangle _clockMainRect;
        private Rectangle _clockSubRect;
        private bool _clockMainPressed;
        private bool _clockSubPressed;
        private string _clockPressTag = "";
        private long _clockRingSince;
        private long _clockActionAt;
        private bool _winClockSeen;
        private int _winClockLocalHour = -1;
        private bool _mediaPrevPressed;
        private bool _mediaNextPressed;
        private bool _mediaScrubbing;
        private double _mediaScrubPos = -1;
        private double _rel = 1.0;       // 松开后的回弹进度：0=刚松开，1=结束
        private bool _growing;           // 整体缩放脉冲进行中
        private bool _morph;             // 壳层四边外扩，内容按原尺寸淡入
        private bool _morphOut;          // true=内容随壳层收缩淡出
        private double _grow;            // 脉冲进度 0..1
        private double _growDur = 360;   // 本次整体缩放的实际时长（毫秒）
        // 快速连点保护：展开动画刚起步（_grow < 0.55）就被第二次点击要求收起时，
        // 不立刻反向（那会得到 0 帧动画、卡面闪一下就没），而是先把这一下展开
        // 完整走完，到 _grow=1 时自动接一段可见的反向收起。
        private bool _closeAfterOpen;
        // 按下的时刻：隐藏手势必须按住 130ms 以上才允许进入，
        // 否则“快速点击 + 手指轻微上飘”会误触发隐藏，岛直接消失。
        private long _mouseDownAt;
        private Rectangle _pulseFromRect, _pulsePeakRect, _pulseEndRect;
        // 三态切换时圆角也要跟着形态走：Floating 22px、Notch 8px。
        // 过去 CFG.Mode 在动画一开始就切成目标模式，圆角会从 22 瞬跳 8，
        // 即使外壳尺寸连续，四角也会“啪”一下变方；这里让圆角随 _grow 插值。
        private int _radiusFrom = 22, _radiusTo = 22;
        private bool _preserveRadiusTransition;
        // 三态几何切换期间，副卡不应重新按 stagger 长一遍；整组卡保持满 reveal，
        // 只让外壳尺寸/圆角连续变形，避免“切模式时副卡先消失再冒出来”。
        private bool _modeGeometryMorph;
        // 三态切换是“同一块岛在变形”，不是两张卡交叉淡化。
        // 如果保留旧整岛快照，旧卡正文会和新形态正文在同一区域重逢；
        // 这里只让壳体和圆角连续，正文由新形态直接接管，避免双层文字。
        private bool _suppressModeOldSnapshot;
        // 仅 Idle→Idle 的三态切换保留旧常驻帧做淡出：旧的是文字/时间，
        // 新的是刘海状态点，不会出现两套正文互叠；面板形态切换仍完全抑制旧帧。
        private bool _modeSwitchIdleMorph;
        private bool _layerMode;
        private bool _bootAlphaSet;      // 首次建画布时把整窗压成透明，只做一次
        private bool _motion;            // 当前是否有开合/滑动/拖拽画面
        private Bitmap _layerBmp;
        private LayeredSurface _layerSurface;
        private Graphics _fallbackLayerGraphics;
        private Rectangle _layerWinRect;
        private Bitmap _closeBmp;
        // 关闭反向动画：旧面板内容在收缩窗口里被裁切，最后一帧如果直接换成
        // 常驻胶囊，会看到标题/进度条瞬间消失。这里单独拍一张目标常驻态的
        // 正文，在收缩后段淡入，形成面板→胶囊的真实交叉淡化。
        private Bitmap _closeNewFg;
        private int _closeNewW, _closeNewH;
        private Bitmap _openOldFg, _openNewFg, _openFull;
        // 多卡逐张展开/下沉：不再把整组卡片拍成一张快照整体缩放，
        // 而是保留每张副卡的独立壳层，按 stagger 时间差逐张长高/下沉。
        // 材质层/正文层使用固定容量的离屏画布，动画期间复用同一组 Bitmap/Graphics。
        private RenderScratch _stackScratch;
        private Bitmap _switchBmp;
        private bool _gapBridge;
        // 多卡之间“主卡换人”时，旧整栈不能像单卡开合那样 24% 就淡完：
        // 新副卡还在长高，旧副卡一旦提前消失，中间会空出一段只有主卡的
        // 断档，缝隙里还会单独留下一条连桥线。这里把旧整栈保留到新栈
        // 基本落位后再退，并让新副卡从一开始就按完整高度参与排布。
        private bool _morphStackSwitch;
        private int _morphOldMainBase;
        private Bitmap _morphOldFull;
        // 主卡直接切换（尤其是 4 卡 -> 性能/清理单卡）时，旧卡不能作为
        // 一整张快照被压扁，也不能让新卡内容铺满正在收缩的旧壳。
        // 这里只保留一张自然尺寸的旧整帧：旧壳在下面快速退场，
        // 新卡始终按自己的自然高度画在顶部，不参与旧壳的纵向缩放。
        private Bitmap _morphSwitchShell;
        private bool _morphCardSwitch;
        // 全局 UI 缩放：Windows 每显示器 DPI 只缩放窗口几何、命中矩形和快照；
        // 正文始终在 96 DPI 逻辑坐标里排版，再由 DrawContent 统一乘 _uiScale。
        // 这样字体、数字、图标、副卡和动画共用同一比例，不会出现窗口放大而
        // 字体仍是旧像素造成的挤压重叠。
        private float _uiScale = 1f;
        private float _uiScaleApplied = 1f;
        // 验收用虚拟屏：只重定向 WorkArea/MonitorArea，不创建虚拟桌面、
        // 不创建新桌面账号，也不接管鼠标/键盘。窗口仍在当前原生桌面进程里。
        private bool _virtualScreen;
        private int _virtualW;
        private int _virtualH;
        private float _virtualScale;
        // 删副卡时只保留“被删掉的那一张”的自然卡面，放在新布局下面，
        // 不再把上一整帧（包含其它仍在的副卡）盖上来，避免同一张卡出现两次。
        private Bitmap _morphRemovedCard;
        private Rectangle _morphRemovedRect;
        // 删卡时“仍在的副卡”也要从旧位置滑到新位置，否则第二张卡会在
        // 第一帧直接瞬移到上一格。这里存它们各自的旧卡面和旧/新纵坐标，
        // 动画里按自然高度整体平移，文字不重画、不压缩。
        private sealed class ExtraMorphSnap
        {
            public Kind Kind;
            public Bitmap Bmp;
            public int OldTop;
            public int NewTop;
        }
        private readonly List<ExtraMorphSnap> _morphExtraSnaps = new List<ExtraMorphSnap>();
        private bool _suppressForeground;
        // 前景快照必须画“稳定态”，不能把通知的 0ms 到达透明度一起烘进静态图，
        // 否则从常驻展开时会先出现一条没有文字的材质空壳。
        private bool _foregroundSnapshot;
        private bool _warmDone;
        private bool _suppressGap;
        private bool _stackLive;
        private bool _stackOut;
        private int _stackFocus = -1;
        private Rectangle _pressDrawRect;
        // 展开动画期间正文按“最终尺寸”排版，只由当前壳裁切显示。
        // 旧做法整段动画按当前高度重排，字号/行距逐帧变化，文字会像被
        // 拉橡皮筋一样忽大忽小，看起来非常生硬。
        private Rectangle _fgLayoutOverride;
        // 顶部隐藏模式下改宽度/高度/X/Y 时，整岛本来就在屏幕外，看起来像
        // “改了没反应”。设置页改几何时先临时把岛请出来亮一下，到期自动收回。
        private long _peekUntil;
        private System.Threading.Timer _peekTimer;

        internal void PreviewPeek(int ms)
        {
            if (CFG.C.Mode != IslandMode.Hidden) return;
            ms = Math.Max(400, ms);
            _peekUntil = Environment.TickCount64 + ms;
            _hidden = false;
            _slideOut = false;
            _slide = 1;
            ApplyMode(true);
            try
            {
                _peekTimer?.Dispose();
                _peekTimer = new System.Threading.Timer(_ =>
                {
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            _peekUntil = 0;
                            // 用非立即模式走一次滑出，预览结束不会“啪”地消失。
                            ApplyMode(false);
                        }));
                    }
                    catch { }
                }, null, ms, System.Threading.Timeout.Infinite);
            }
            catch { }
        }
        private bool _pressActive;
        private double _pressT;
        private Rectangle _pressFromRect, _pressToRect;
        private bool _collapsePending;
        private bool _closePulse;
        private int _collapsePhase;
        private double _pressScale = 1.0, _pressTarget = 1.0;
        private bool _mouseDown;
        private bool _dragging;
        private bool _dragAllowed;
        // 常驻态向上拖隐藏：不再要求 Ctrl，也不移动 OffsetY；只把绘制矩形
        // 跟着指针向上走，松手后按拖动进度决定完全隐藏还是回弹到常驻位。
        private bool _hideDragReady;
        private bool _hideDrag;
        private Rectangle _hideDragRect, _hideDragCurrent;
        private int _hideDragStartY;
        // 隐藏态顶部下拉唤回：隐藏时岛没有可见像素，不能靠 MouseDown 接住指针。
        // 用一个只在隐藏期运行的轻量轮询检测“顶部中心按下 + 向下拖”，
        // 再把岛按拖动距离逐像素拉回，松手落到常驻位。
        private Timer _edgeTimer;
        private bool _revealArmed;
        private bool _revealDrag;
        private bool _edgeButtonDown;
        private int _revealStartY;
        private Rectangle _revealNaturalRect, _revealHiddenRect;
        // 隐藏窗口的透明画布在少数分层/DWM 状态下仍可能收到点击；顶部下拉唤回
        // 的按下与松手也正好跨过“岛重新出现在指针下”的瞬间。这里统一加一小段
        // 点击抑制，避免唤回手势顺带把常驻胶囊点成性能卡。
        private long _gestureClickGuardUntil;
        // 拖拽过程不再把整岛平移出屏幕，而是把“整张常驻卡”当作一张连续的
        // 胶片：从 272×38 的胶囊逐帧压成顶部一条小光带，再从光带长回胶囊。
        // 这样屏幕边缘永远只裁到一条完整的圆角带，不会出现半张卡、上下两截
        // 或文字/壳分离。
        private bool _gestureMorph;
        private Bitmap _gestureBmp;
        private bool _gestureAnimating;
        private bool _gestureSettleHide;
        private double _gestureSettleT, _gestureSettleDur = 180;
        private double _gestureP;
        private double _gestureTravel = 1;
        private double _gestureAlpha = 1;
        private Rectangle _gestureFullRect, _gestureSeedRect;
        private Rectangle _gestureFromRect, _gestureToRect;
        private bool _animRunning;
        private Point _dragStart;
        private Rectangle _dragRect;
        private bool _hidden;
        private bool _slideOut;
        private bool _hiddenPinned;
        private Rectangle _slideFromRect, _slideToRect;
        private double _slideDur = 360;
        private IslandMode _shownMode;
        private bool _modeKnown;
        private Rectangle _lastVisualRect;
        // 从大卡/多卡收回常驻时，最后一帧的可见矩形已经等于常驻矩形，
        // 增量提交只更新这一小块，卡身原来占的那片像素（在可见矩形之外）
        // 既没被清掉也没被提交，会作为一块糊影一直压在桌面上。
        // 这里在动画收尾强制补一帧整面清 + 整面提交，把矩形外的旧像素抹掉。
        private bool _needFullFrame;
        private Rectangle _stableRect;

        // ---- 传送门 ----
        // 拖到岛上的文件收进 PortalHub 缓存，卡片里按行显示；按住行拖出即复制。
        private readonly List<PortalItem> _portalView = new List<PortalItem>(PortalHub.MaxItems);
        private readonly List<Rectangle> _portalRows = new List<Rectangle>(3);
        private Rectangle _portalClearRect;
        private Rectangle _portalMoreRect;
        // 分页起点：卡里固定显示 3 行，第 4 个起必须翻页才能看到。
        private int _portalScroll;
        private readonly List<Rectangle> _portalDelRects = new List<Rectangle>(3);
        // OLE 投放态：文件悬在岛上但还没松手时，岛先“张开”给出反馈。
        private PortalDropTarget _portalDropTarget;
        private bool _portalOleRegistered;
        private bool _portalDropActive;
        private int _portalDropCount;
        private bool _portalDropFromIdle;
        // ui174：拖动中的指针屏幕坐标。DragOver 每来一次就更新，用来驱动
        // “岛边缘跟着文件鼓包/滑动”，以及松手时图标飞进门里的起点。
        private Point _portalDropPt;
        private long _portalDropPtAt;
        private bool _portalDropPtSet;
        private string[] _portalHoverPaths;
        // 松手后 240ms 的“吞入”动画：图标从指针飞进门形 tile，tile 先胀后收。
        private long _portalSwallowAt;
        private string[] _portalSwallowPaths;
        // ---- 软体拖拽（ui174）----
        // 按住岛本身拖动时，不只是搬一个硬矩形：按下要压、拖起来要沿速度方向拉伸、
        // 松手要带过冲回到停靠位。_softSx/_softSy 只作用在 200~400ms 的拖动窗口，
        // 静止时恒为 1，绝不污染正常排版。
        private float _softSx = 1f, _softSy = 1f;
        private float _softVX, _softVY;
        private PointF _softAnchor;
        private bool _softSettle;
        private float _softX, _softY, _softTX, _softTY, _softTVX, _softTVY;
        private Timer _softTimer;
        private long _dragPrevAt;
        private Point _dragPrevPos;
        // 拖动前岛所在的顶边高度：吸顶归位要回到这个习惯高度，
        // 而不是把默认 12px 间距硬吸成 0。
        private int _softHomeTop;
        private int _portalDragIndex = -1;
        private int _portalHover = -1;
        private bool _portalDragging;
        private bool _portalDragJustDone;
        private Point _portalPressPos;
        // 拖出结果的一行临时提示：放下去成功/被目标拒绝都要让用户立刻知道，
        // 否则“拖出去什么都没发生”会让人以为文件丢了。
        private string _portalTip;
        private long _portalTipUntil;
        // 卡片刚展开的 ~320ms 内不响应行 hover：鼠标还停在徽标/标题上，
        // 一展开就让第一行亮起来并冒出 ×，看着像被选中了。
        private long _portalHoverHoldUntil;
        private long _lastTopmostApply;
        private double _renderDrawMs, _renderCommitMs, _renderTotalMs, _renderMaxMs, _renderEmaMs;
        private long _lastAllocKb;
        private long _renderFrames, _lastSlowRenderLog;
        private long _fpsWindowAt, _fpsFrames;
        private double _renderFps;
        private long _animStartAt;
        private int _animFrames, _lastAnimFrames;
        private double _lastAnimMs, _animHz, _animDtMin = 999, _animDtMax;
        private bool _timerHighRes;
        private Bitmap _idleBase;
        private string _idleBaseKey;
        private int _idleBaseW, _idleBaseH;
        private bool _idleStaticBuild;
        private Bitmap _mediaBase;
        private string _mediaBaseKey;
        private int _mediaBaseW, _mediaBaseH;
        private bool _mediaStaticBuild;
        private Bitmap _aiBase;
        private string _aiBaseKey;
        private int _aiBaseW, _aiBaseH;
        private bool _aiStaticBuild;
        private Bitmap _perfBase;
        private string _perfBaseKey;
        private int _perfBaseW, _perfBaseH;
        private bool _perfStaticBuild;
        private readonly Dictionary<string, Bitmap> _shadeCache = new Dictionary<string, Bitmap>();
        private readonly Dictionary<string, Bitmap> _finishCache = new Dictionary<string, Bitmap>();
        private readonly Dictionary<string, Bitmap> _surfaceCache = new Dictionary<string, Bitmap>();
        // 预热已占 22 张 surface / 20 张 finish；24 上限会让第一张新卡面就把整池
        // 清空，随后每个卡种都要重新合成。这里按主题/卡种留出余量，避免和预热打架。
        private const int ShadeCacheLimit = 32;
        private const int FinishCacheLimit = 64;
        private const int SurfaceCacheLimit = 64;

        private bool _opaqueBg = true;
        private bool _materialOk = true;
        private Font _fBold, _fNormal, _fSmall, _fBig, _fChip, _fClockBig;
        private Bitmap _matBmp;
        private int _matW, _matH;
        private IslandTheme _appliedTheme = (IslandTheme)(-1);
        private IslandTheme _matTheme = (IslandTheme)(-1);
        private bool _matNotch;
        private const int MatCacheH = 180;
        private Bitmap _sheenBmp;
        private int _sheenH;
        private Bitmap _bgBmp;
        private Rectangle _bgCap;
        private int _bgVer;
        // 只保留“岛背后是什么颜色”，不保留可成像的画面。材质用它调底，
        // 桌面上有什么窗口/文字永远不会被搬进岛里。
        private Color _tintRaw = Color.FromArgb(30, 34, 42);
        private float _tintLum = 0.5f;
        private long _tintAt;
        // 收起后想重采常驻底色，但不许在动画收尾那一帧采（_bgVer 一变要把材质
        // 和全部卡面缓存一起重烘，20–80ms 的冷路径正好砸在点击收尾上，用户
        // 看到的就是“点一下卡住半秒”）。记一个时间点，等岛彻底静下来再采。
        private long _bgWantAt;
        private int _matBgVer = -1;
        private int _matCoverVer = -1;
        private string _matXg = "\u0000";
        private bool _matPlaying;
        private readonly StringFormat _sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        private readonly StringFormat _sfWrap = new StringFormat { Trimming = StringTrimming.EllipsisWord };
        // 数值/单位不能走标题的省略号裁剪：一旦矩形比字体行高少 1–2px，
        // GDI+ 会把“+589 MB”的顶部裁掉，剩下半截字形看起来像数字自己叠在一起。
        private readonly StringFormat _sfNum = new StringFormat { Trimming = StringTrimming.None, FormatFlags = StringFormatFlags.NoWrap };
        // 无内边距排版：进度条两端的时间必须像素级贴边，不能再用 GDI+ 默认的
        // 1/6 em 左右留白（那就是左右各差 2px 的“不对称”来源）。
        private static readonly StringFormat _sfTight = new StringFormat(StringFormat.GenericTypographic)
        {
            Trimming = StringTrimming.None,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip
        };
        private ContextMenuStrip _menu;

        public IslandForm()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            FormBorderStyle = FormBorderStyle.None;
            // 结合 CreateParams 的 WS_EX_TOOLWINDOW，任务栏不会出现按钮；
            // 这里必须为 true：WinForms 在 ShowInTaskbar=false 时会偷偷建一个隐藏 owner，
            // 有 owner 的窗口无法真正进入 topmost 层（会被普通窗口盖住）。
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.Manual;
            TopMost = CFG.C.Topmost;
            DoubleBuffered = true;
            BackColor = Color.Black;
            Text = "LDD";
            try { Icon = AppIcon.Big; } catch { }

            // 字体用像素单位，不用 pt。Graphics.FromImage(96 DPI DIB) 在 Windows
            // 150%/200% 缩放下不会再把 pt 字体二次放大；所有缩放交给下面的
            // _uiScale 统一完成，避免“布局放大 + 字体也自动放大”叠乘。
            _fBold = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
            _fNormal = new Font("Microsoft YaHei UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
            _fSmall = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular, GraphicsUnit.Pixel);
            _fChip = new Font("Microsoft YaHei UI", 8f, FontStyle.Regular, GraphicsUnit.Pixel);
            _fBig = new Font("Segoe UI", 26.67f, FontStyle.Bold, GraphicsUnit.Pixel);
            _fClockBig = new Font("Segoe UI", 34f, FontStyle.Bold, GraphicsUnit.Pixel);
            _uiScale = UiScaleNow();
            _uiScaleApplied = _uiScale;

            BuildMenu();
            _clock.Tick += ClockTick;
            _edgeTimer = new Timer { Interval = 16 };
            _edgeTimer.Tick += EdgeTick;
            // 多卡离屏画布预分配：第一次展开不再临时创建两张 DIB/Bitmap。
            _stackScratch = new RenderScratch(Math.Max(400, CFG.C.Width + 80), 448);

            _busSubscription = Mods.Subscribe(OnBus);
            _dndHandler = (on) =>
            {
                try { BeginInvoke((Action)(() => OnCompactEnvironmentChanged(on ? "系统免打扰已开启" : "系统免打扰已关闭"))); }
                catch { }
            };
            try { DndWatch.Changed += _dndHandler; } catch { }
            // 传送门：启动时恢复上次暂存的文件索引（文件本身就在缓存目录里）。
            try { PortalHub.Load(); } catch (Exception ex) { Log.W("传送门初始化失败：" + ex.Message); }
            ApplyMode(true);
            // 在窗口出现前就把所有卡种的 finish 烘好，避免第一次切换恰好撞上
            // 420x240 材质生成而卡一帧；材质层依赖桌面/封面，等首帧后再预热。
            WarmVisualCaches(false);
        }

        protected override void OnShown(EventArgs e)
        {
            Log.I("[boot] OnShown 进入");
            base.OnShown(e);
            // 窗口此刻才真正可见：防捕获必须在这一步之后设，否则 DWM 会在
            // 首次 ShowWindow 上同步等待一个尚未存在的合成表面。
            ApplyCapture();
            BeginInvoke((Action)(() =>
            {
                if (!_growing && !_pressActive && _layerMode)
                    EndLayer(CalcRect(HeightFor(_kind), false));
                RenderLayer(VisualRect());
                RefreshBackdrop(true);
            }));
            Log.I("[boot] OnShown 返回");
        }

        protected override void SetVisibleCore(bool value)
        {
            Log.I("[boot] SetVisibleCore(" + value + ") 进入");
            base.SetVisibleCore(value);
            Log.I("[boot] SetVisibleCore(" + value + ") 返回 Visible=" + Visible);
        }

        /// <summary>
        /// Show() 之后立刻把首帧真正提交一次。窗口此刻已经 Visible，CommitFull
        /// 不再被“不可见跳过提交”挡住；这样岛在 Tray/Notify/Audio 等同步初始化
        /// 跑完之前就已经有画面，不会先空一截再出现。
        /// </summary>
        internal void FlushFirstFrame()
        {
            try
            {
                if (!IsHandleCreated || IsDisposed) return;
                // 不要在这里 EnsureLayer(AnimCanvas())：那会把刚移到屏幕外的
                // 窗口立刻拉回原位，黑块就又回到屏幕上。这里只提交当前画布。
                RenderLayer(VisualRect());
                Log.I("[boot] 首帧已提交 commitOk=" + (_layerSurface?.LastCommitOk ?? false)
                    + " err=" + (_layerSurface?.LastCommitError ?? 0));
            }
            catch (Exception ex) { Log.W("首帧提交失败：" + ex.Message); }
        }

        /// <summary>
        /// 启动时把整窗移到屏幕外再 Show。窗口在屏外处于“可见”状态，
        /// UpdateLayeredWindow 会立即接受逐像素提交；而屏幕上什么都看不到，
        /// 也就不会出现 BackColor 的整块黑矩形。归位由 RestoreOnscreen 负责。
        /// </summary>
        internal void ForceOffscreen()
        {
            try
            {
                var b = Bounds;
                int y = -b.Height - 240;
                Location = new Point(b.Left, y);
                _layerWinRect = new Rectangle(b.Left, y, b.Width, b.Height);
                Log.I("[boot] 启动画布移至屏外 " + _layerWinRect);
            }
            catch (Exception ex) { Log.W("屏外预置失败：" + ex.Message); }
        }

        /// <summary>把启动时预置到屏幕外的画布移回真实位置，并提交一帧。</summary>
        internal void RestoreOnscreen()
        {
            try
            {
                if (!IsHandleCreated || IsDisposed) return;
                var target = AnimCanvas();
                EnsureLayer(target);
                _layerWinRect = target;
                Bounds = target;
                RenderLayer(VisualRect());
                Log.I("[boot] 画布归位 " + target
                    + " commitOk=" + (_layerSurface?.LastCommitOk ?? false)
                    + " err=" + (_layerSurface?.LastCommitError ?? 0));
            }
            catch (Exception ex) { Log.W("画布归位失败：" + ex.Message); }
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Nat.WS_EX_TOOLWINDOW | 0x08000000;
                if (CFG.C.Topmost) cp.ExStyle |= Nat.WS_EX_TOPMOST;
                cp.ExStyle &= ~Nat.WS_EX_APPWINDOW;
                return cp;
            }
        }

        private bool RefreshUiScale()
        {
            float s = UiScaleNow();
            if (Math.Abs(s - _uiScale) <= 0.005f && _uiScaleApplied > 0) return false;
            _uiScale = s;
            _uiScaleApplied = s;
            try
            {
                if (_gestureMorph || _gestureAnimating) CancelGestureMorph();
                if (_closeBmp != null) { _closeBmp.Dispose(); _closeBmp = null; }
                DisposeCloseTargetSnapshot();
                if (_openOldFg != null) { _openOldFg.Dispose(); _openOldFg = null; }
                if (_openNewFg != null) { _openNewFg.Dispose(); _openNewFg = null; }
                if (_openFull != null) { _openFull.Dispose(); _openFull = null; }
                if (_morphOldFull != null) { _morphOldFull.Dispose(); _morphOldFull = null; }
                if (_morphSwitchShell != null) { _morphSwitchShell.Dispose(); _morphSwitchShell = null; }
                if (_switchBmp != null) { _switchBmp.Dispose(); _switchBmp = null; }
                if (_gestureBmp != null) { _gestureBmp.Dispose(); _gestureBmp = null; }
                DisposeRemovedCardSnapshot();
                DisposeCardSwitchSnapshots();
                foreach (var snap in _morphExtraSnaps) { try { snap.Bmp.Dispose(); } catch { } }
                _morphExtraSnaps.Clear();
                if (_idleBase != null) { _idleBase.Dispose(); _idleBase = null; }
                if (_mediaBase != null) { _mediaBase.Dispose(); _mediaBase = null; }
                if (_aiBase != null) { _aiBase.Dispose(); _aiBase = null; }
                if (_perfBase != null) { _perfBase.Dispose(); _perfBase = null; }
                _idleBaseW = _idleBaseH = _mediaBaseW = _mediaBaseH = 0;
                _aiBaseW = _aiBaseH = _perfBaseW = _perfBaseH = 0;
                ClearVisualCaches();
                try { _fallbackLayerGraphics?.Dispose(); } catch { }
                _fallbackLayerGraphics = null;
                try { _layerSurface?.Dispose(); } catch { }
                _layerSurface = null;
                _layerBmp = null;
                _layerWinRect = Rectangle.Empty;
                _lastVisualRect = Rectangle.Empty;
                _stableRect = Rectangle.Empty;
                _pressDrawRect = Rectangle.Empty;
                _morph = false;
                _morphOut = false;
                _growing = false;
                _pressActive = false;
                _closePulse = false;
                _motion = false;
                _stackLive = false;
                _stackOut = false;
                _morphStackSwitch = false;
                _morphCardSwitch = false;
                _morphOldMainBase = 0;
            }
            catch (Exception ex) { Log.W("DPI 缓存重建失败：" + ex.Message); }
            Log.W("UI 缩放已切换到 " + s.ToString("F2") + "（Dpi=" + (IsHandleCreated ? Nat.DpiOf(Handle) : DeviceDpi) + "）");
            return true;
        }

        private void ApplyDpiScaleNow(string why)
        {
            RefreshDisplayLayout(why);
        }

        /// <summary>
        /// ui217：动态分辨率 / 切全屏 / 远程桌面改分辨率后的统一重排。
        /// 重新读取当前显示器尺寸与 DPI，按新工作区把岛重新居中贴顶，
        /// 而不是沿用旧分辨率下的窗口位置与画布。
        /// </summary>
        private void RefreshDisplayLayout(string why)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                bool scaleChanged = RefreshUiScale();
                _stableRect = Rectangle.Empty;
                _lastVisualRect = Rectangle.Empty;
                _pressDrawRect = Rectangle.Empty;
                _layerWinRect = Rectangle.Empty;
                _motion = false;
                _growing = false;
                _closePulse = false;
                _pressActive = false;
                _lastDwmRestore = 0;
                ApplyMode(true);
                RefreshBackdrop(true);
                if (_layerMode)
                {
                    EnsureLayer(AnimCanvas());
                    RenderLayer(VisualRect());
                }
                else InvalidateIsland();
                EnsureTopmost(true);
                Log.I("分辨率适配：" + why + " screen=" + MonitorArea() + " work=" + WorkArea()
                    + " scale=" + _uiScale.ToString("F2") + (scaleChanged ? " dpi变" : ""));
            }
            catch (Exception ex) { Log.W("分辨率适配失败(" + why + ")：" + ex.Message); }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            // 注销 OLE 拖放，避免窗口句柄销毁后 ole32 还留着悬挂的 drop target。
            try { RevokePortalOle(); } catch { }
            base.OnHandleDestroyed(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            Log.I("[boot] hc: begin");
            base.OnHandleCreated(e);
            Log.I("[boot] hc: base ok");
            LoadVirtualScreen();
            RefreshUiScale();
            Log.I("[boot] hc: EnsureLayer " + AnimCanvas());
            EnsureLayer(AnimCanvas());
            ApplyMode(true);
            Log.I("[boot] hc: ApplyMode ok");
            ApplyTheme();
            Log.I("[boot] hc: ApplyTheme ok");
            ApplyCapture();
            EnsureTopmost(true);
            Log.I("[boot] hc: EnsureTopmost ok");
            RefreshBackdrop(true);
            Log.I("[boot] hc: RefreshBackdrop ok");
            StartForegroundGuard();
            _lastDwmPid = Nat.DwmProcessId();
            if (CFG.C.XgFlowCompat) XgFlowCompat.EnsureExcluded();
            Log.I("[boot] hc: guard ok");
            // 传送门接收端：窗口注册为文件拖放目标（WM_DROPFILES）。
            ApplyPortalDrop();
            Log.I("[boot] hc: portal ok");
            // 在窗口出现前把 finish/shade/material/surface 全部烘好；这样启动首帧
            // 不会把 20 张合成塞进可见的第一次 draw，只留下正常的 layered 提交。
            WarmVisualCaches();
            Log.I("[boot] hc: warm ok");
            RenderLayer(VisualRect());
            Log.I("[boot] hc: RenderLayer ok commitOk=" + (_layerSurface?.LastCommitOk ?? false)
                + " err=" + (_layerSurface?.LastCommitError ?? 0));
            // 所有会重建窗口表面的步骤（SetLayered 的 SWP_FRAMECHANGED、材质里的
            // 整窗 SetWindowPos、DisableAcrylic）都已经跑完，这里最后一次把整窗
            // 压成透明。只要还没提交成功过，窗口在 ShowWindow 那一刻就是全透明，
            // 不可能露出 BackColor 的黑矩形。首帧提交成功后自动转逐像素 α。
            if (!(_layerSurface?.LastCommitOk ?? false))
                Log.I("[boot] hc: 整窗压透明=" + Nat.SetLayeredAlpha(Handle, 0));
            _clock.Start();
            Log.I("[boot] hc: end");
            // 玻璃背景只在创建/打开面板时更新，避免截图/材质重建造成周期性“闪一下”。
        }

        protected override void WndProc(ref Message m)
        {
            // 传送门：把文件拖到岛上（WM_DROPFILES）→ 复制进本机暂存。
            // 必须在 base 之前接住，base 之后 DefWindowProc 不会再处理这个
            // 消息，HDROP 也要由我们自己 DragFinish 释放。
            if (m.Msg == Nat.WM_DROPFILES)
            {
                try { HandleDropFiles(m.WParam); }
                catch (Exception ex) { Log.W("传送门接收失败：" + ex.Message); }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);

            // DWM 重启 / 远程桌面切换显示适配器 / 主题切换后，分层窗口的
            // 表面会留在旧合成快照上：内部状态和 DIB 都是新的，屏幕却还是
            // 上一张卡（典型表现是只剩顶部 38px 的旧 Idle）。收到这些系统
            // 消息后强制重挂 WS_EX_LAYERED 并整面重提一次。
            if (m.Msg == 0x02E0)
            {
                // WM_DPICHANGED：窗口被拖到另一台不同缩放的显示器，或用户
                // 改了“显示缩放”。Window 几何、字体光栅和命中矩形必须一起
                // 按新 DPI 重建，绝不能只让 Windows 把旧窗口位图拉伸。
                try
                {
                    if (IsHandleCreated && !IsDisposed)
                        BeginInvoke(new Action(() => ApplyDpiScaleNow("dpi-changed")));
                }
                catch { }
            }
            if (m.Msg == 0x007E)
            {
                // ui217：动态分辨率/切全屏/远程桌面改分辨率。必须重新读取当前显示器
                // 尺寸与 DPI，按新工作区重新居中贴顶，而不是把旧窗口矩形原样提回去。
                try
                {
                    if (IsHandleCreated && !IsDisposed)
                        BeginInvoke(new Action(() => RefreshDisplayLayout("display-change")));
                }
                catch { }
            }
            else if (m.Msg == 0x031A || m.Msg == 0x031E)
            {
                string why = m.Msg == 0x031A ? "theme-change" : "dwm-composition";
                try
                {
                    if (IsHandleCreated && !IsDisposed)
                        BeginInvoke(new Action(() => RestoreLayerAfterComposition(why)));
                }
                catch { }
            }
        }

        private void HandleDropFiles(IntPtr hDrop)
        {
            var paths = new List<string>();
            try
            {
                uint n = Nat.DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
                for (uint i = 0; i < n && i < 200; i++)
                {
                    var sb = new StringBuilder(1024);
                    if (Nat.DragQueryFile(hDrop, i, sb, sb.Capacity) > 0)
                        paths.Add(sb.ToString());
                }
            }
            finally { Nat.DragFinish(hDrop); }
            QueuePortalAdd(paths);
        }

        /// <summary>把一批路径丢给后台线收入暂存，UI 线程只负责最后展开卡片。</summary>
        private void QueuePortalAdd(IList<string> paths)
        {
            if (paths == null || paths.Count == 0) return;
            if (!CFG.C.PortalEnabled)
            {
                Log.I("传送门已关闭，忽略 " + paths.Count + " 个拖入项");
                return;
            }
            var copy = new string[paths.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = paths[i];
            Log.I("传送门收到 " + copy.Length + " 个拖入项，开始收入暂存");
            // 文件/文件夹复制可能很大，放到后台线程，避免拖动松手后 UI 卡住。
            System.Threading.Tasks.Task.Run(() =>
            {
                var skipped = new List<string>();
                int added = 0;
                try { added = PortalHub.AddMany(copy, out skipped); }
                catch (Exception ex) { Log.W("传送门收入失败：" + ex.Message); }
                try
                {
                    if (IsHandleCreated && !IsDisposed)
                        BeginInvoke(new Action(() => OnPortalAdded(added, skipped)));
                }
                catch { }
            });
        }

        private void OnPortalAdded(int added, List<string> skipped)
        {
            if (!IsHandleCreated || IsDisposed) return;
            foreach (var s in skipped) Log.W("传送门跳过：" + s);
            Log.I("传送门收入完成：新增 " + added + "，现有 " + PortalHub.Count);
            if (PortalHub.Count > 0)
            {
                // 收起后仍留徽标；给足 12 秒，够把文件一条条拖出去。
                Show(Kind.Portal, 12000);
                Kick();
            }
            InvalidateIsland();
        }

        private void StartPortalDrag()
        {
            int idx = _portalDragIndex;
            _portalDragIndex = -1;
            _portalHover = -1;
            _portalDragging = true;
            Capture = false;
            var it = PortalHub.GetAt(_portalScroll + idx);
            InvalidateIsland();
            if (it == null)
            {
                _portalDragging = false;
                _portalDragJustDone = true;
                return;
            }
            string path = it.CachePath;
            // 拖的过程中不自动收卡，免得文件还没放下去壳先没了。
            _showHold = 0;
            try
            {
                if (File.Exists(path) || Directory.Exists(path))
                {
                    Log.I("传送门拖出：" + it.Name);
                    var data = new DataObject();
                    // Copy：拖到目标处是复制，暂存里这份保留，可以连续拖给多个地方。
                    data.SetData(DataFormats.FileDrop, new string[] { path });
                    // 再带一个 Preferred DropEffect=Copy：有些目标（聊天工具、部分网盘）
                    // 只看这个字段决定要不要收，缺了它就会静默拒绝、看起来“拖出去没文件”。
                    try
                    {
                        var fmt = DataFormats.GetFormat("Preferred DropEffect");
                        if (fmt != null)
                        {
                            var ms = new System.IO.MemoryStream(4);
                            ms.Write(BitConverter.GetBytes(1), 0, 4);
                            data.SetData(fmt.Name, false, ms);
                        }
                    }
                    catch { }
                    var eff = DoDragDrop(data, DragDropEffects.Copy);
                    bool ok = (eff & DragDropEffects.Copy) != 0 || (eff & DragDropEffects.Link) != 0;
                    _portalTip = ok
                        ? "已复制出去 · 暂存这份还在"
                        : "没放下去：目标不接受文件拖放，暂存这份还在";
                    _portalTipUntil = Environment.TickCount64 + 2600;
                    Log.I("传送门拖出结果：" + it.Name + " effect=" + eff);
                    // 到期后重画一帧，把这行提示换回常规提示。
                    System.Threading.Tasks.Task.Run(async () =>
                    {
                        await System.Threading.Tasks.Task.Delay(2700);
                        PostUi(InvalidateIsland);
                    });
                }
                else Log.W("传送门缓存文件丢失：" + path);
            }
            catch (Exception ex) { Log.W("传送门拖出失败：" + ex.Message); }
            _portalDragging = false;
            _portalDragJustDone = true;
            if (_kind == Kind.Portal || IsDualNow) StartHold(12000);
            InvalidateIsland();
        }

        internal void PortalAddNow(string[] paths)
        {
            // 仅限 IPC/自测：小文件同步收入，大文件仍走 WM_DROPFILES 的后台线程。
            var skipped = new List<string>();
            int added = PortalHub.AddMany(paths, out skipped);
            OnPortalAdded(added, skipped);
        }

        /// <summary>设置页切换“传送门”开关后重新注册拖放目标。</summary>
        internal void ApplyPortalDrop()
        {
            try
            {
                if (!IsHandleCreated) return;
                // 不只手调 DragAcceptFiles：它的 WS_EX_ACCEPTFILES 位会被样式重设抹掉，
                // 这里显式把位写回去，双保险。
                int ex = Nat.GetWindowLong(Handle, Nat.GWL_EXSTYLE);
                ex = CFG.C.PortalEnabled ? (ex | Nat.WS_EX_ACCEPTFILES) : (ex & ~Nat.WS_EX_ACCEPTFILES);
                Nat.SetWindowLong(Handle, Nat.GWL_EXSTYLE, ex);
                Nat.DragAcceptFiles(Handle, CFG.C.PortalEnabled);
                // 说明：IDropTarget 的“悬停即张开”在本机分层窗口上实测拿不到 DragEnter
                // （用自建 OLE 拖动源验证同样无回调），而一旦 RegisterDragDrop 成功就会
                // ui174：恢复 OLE 注册。DragOver 的指针坐标是“边缘跟随/鼓包”的唯一来源，
                // 只靠 WM_DROPFILES 全程拿不到悬停位置。万一 OLE 在某台机器上注册失败，
                // WM_DROPFILES 的处理链路仍然保留，拖入不会彻底失效。
                if (CFG.C.PortalEnabled) EnsurePortalOle();
                else RevokePortalOle();
                Log.I("传送门拖放注册：" + (CFG.C.PortalEnabled ? "开" : "关") + " ex=0x" + ex.ToString("X8"));
            }
            catch (Exception ex) { Log.W("传送门拖放注册失败：" + ex.Message); }
            if (!CFG.C.PortalEnabled && _kind == Kind.Portal) Collapse();
        }

        /// <summary>
        /// 注册 OLE IDropTarget。只靠 WM_DROPFILES 的话，文件悬在岛上时窗口毫无反应，
        /// 用户不知道这里能不能放；注册后 DragEnter 就能把岛“张开”。
        /// </summary>
        private void EnsurePortalOle()
        {
            if (_portalOleRegistered) return;
            try { Application.OleRequired(); } catch { }
            try
            {
                if (_portalDropTarget == null)
                {
                    _portalDropTarget = new PortalDropTarget(
                        () => CFG.C.PortalEnabled && !_portalDragging,
                        (ps, pt) => PostUi(() => PortalDropHover(ps, pt)),
                        pt => PostUi(() => PortalDropMove(pt)),
                        () => PostUi(PortalDropLeave),
                        ps => PostUi(() => PortalDropCommit(ps)));
                }
                int hr = Nat.RegisterDragDrop(Handle, _portalDropTarget);
                if (hr == 0)
                {
                    _portalOleRegistered = true;
                    Log.I("传送门 OLE 拖放已注册（拖动过程中有悬停反馈）");
                }
                else Log.W("传送门 OLE 拖放注册失败 hr=0x" + hr.ToString("X8"));
            }
            catch (Exception ex) { Log.W("传送门 OLE 注册异常：" + ex.Message); }
        }

        private void RevokePortalOle()
        {
            if (!_portalOleRegistered) return;
            try { Nat.RevokeDragDrop(Handle); } catch { }
            _portalOleRegistered = false;
            _portalDropTarget = null;
            if (_portalDropActive)
            {
                _portalDropActive = false;
                _portalDropCount = 0;
                _portalDropFromIdle = false;
                InvalidateIsland();
            }
        }

        private void PostUi(Action act)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(act); } catch { }
        }

        private void PortalDropHover(string[] paths, PointL pt)
        {
            if (!CFG.C.PortalEnabled || _portalDragging) return;
            int count = paths?.Length ?? 0;
            bool changed = !_portalDropActive || _portalDropCount != count;
            _portalDropActive = true;
            _portalDropCount = count;
            _portalHoverPaths = paths;
            _portalDropPt = new Point(pt.X, pt.Y);
            _portalDropPtAt = Environment.TickCount64;
            _portalDropPtSet = true;
            // 常驻态被文件“悬停”时直接张开成传送门卡；已经在别的卡上就不打断，
            // 免得拖一份文件把正在看的内容顶掉。
            if (_kind == Kind.Idle)
            {
                _portalDropFromIdle = true;
                Show(Kind.Portal, 0);
            }
            Kick();
            if (changed) InvalidateIsland();
            else InvalidateIsland();
        }

        /// <summary>DragOver 的指针坐标：驱动边缘鼓包，必须跟手。</summary>
        private void PortalDropMove(PointL pt)
        {
            if (!_portalDropActive) return;
            var np = new Point(pt.X, pt.Y);
            long now = Environment.TickCount64;
            if (_portalDropPtSet &&
                Math.Abs(np.X - _portalDropPt.X) + Math.Abs(np.Y - _portalDropPt.Y) < 2)
            {
                _portalDropPtAt = now;
                return;
            }
            _portalDropPt = np;
            _portalDropPtAt = now;
            _portalDropPtSet = true;
            InvalidateIsland();
        }

        private void PortalDropLeave()
        {
            if (!_portalDropActive) return;
            _portalDropActive = false;
            _portalDropCount = 0;
            _portalHoverPaths = null;
            _portalDropPtSet = false;
            if (_portalDropFromIdle)
            {
                _portalDropFromIdle = false;
                Collapse();
            }
            InvalidateIsland();
        }

        private void PortalDropCommit(string[] paths)
        {
            _portalDropActive = false;
            _portalDropCount = 0;
            _portalHoverPaths = null;
            _portalDropFromIdle = false;
            // 松手瞬间开始“吞入”：图标从指针飞进门形 tile，门先胀后收。
            _portalSwallowAt = Environment.TickCount64;
            _portalSwallowPaths = paths;
            StartPortalFx(300);
            QueuePortalAdd(paths);
            InvalidateIsland();
        }

        // ---- 调试入口（IPC 探针专用，正常交互不会走到）----
        internal void PortalHoverDemo(int x, int y, int n)
        {
            int cnt = Math.Max(1, Math.Min(6, n));
            var paths = new string[cnt];
            for (int i = 0; i < cnt; i++)
                paths[i] = i % 3 == 0 ? @"C:\Windows\System32\notepad.exe"
                         : i % 3 == 1 ? @"C:\Windows\System32\calc.exe"
                         : @"C:\Windows";
            if (_kind != Kind.Portal) Show(Kind.Portal, 0);
            PortalDropHover(paths, new PointL { X = x, Y = y });
            StartPortalFx(420);
        }

        internal void PortalHoverEnd() => PortalDropLeave();

        internal void PortalDropDemo()
        {
            var ps = _portalHoverPaths;
            if (ps == null || ps.Length == 0) return;
            PortalDropCommit(ps);
        }

        internal void SoftDemo(int dx, int dy)
        {
            _dragRect = VisualRect();
            _softX = _dragRect.Left; _softY = _dragRect.Top;
            _softSx = 1f + dx / 100f;
            _softSy = 1f + dy / 100f;
            _softVX = dx * 20f; _softVY = dy * 20f;
            _softAnchor = new PointF(_dragRect.Width * 0.5f, _dragRect.Height * 0.5f);
            _dragging = true;
            _motion = true;
            _pressDrawRect = _dragRect;
            RenderLayer(_dragRect);
            var t = new Timer { Interval = 500 };
            t.Tick += (s, e) =>
            {
                t.Stop(); t.Dispose();
                // 演示只回弹形变，不走吸附：否则一次 soft-demo 会把默认 12px
                // 间距吸成 0，看起来像“随手改了我的位置”。
                _softTX = _softX; _softTY = _softY;
                _softTVX = _softVX; _softTVY = _softVY;
                _softSettle = true; _dragging = false; _mouseDown = false;
                StartSoftTimer();
            };
            t.Start();
        }

        private Timer _portalFxTimer;

        /// <summary>短时逐帧刷新：只服务于传送门的吸入/鼓包，结束后立刻停，不常驻空转。</summary>
        private void StartPortalFx(int ms)
        {
            if (_portalFxTimer == null)
            {
                _portalFxTimer = new Timer { Interval = 16 };
                _portalFxTimer.Tick += (s, e) =>
                {
                    long now = Environment.TickCount64;
                    bool swallowAlive = _portalSwallowAt > 0 && now - _portalSwallowAt < 320;
                    bool hoverAlive = _portalDropActive && now - _portalDropPtAt < 420;
                    InvalidateIsland();
                    if (!swallowAlive && !hoverAlive)
                    {
                        _portalFxTimer.Stop();
                        _portalSwallowAt = 0;
                        _portalSwallowPaths = null;
                        InvalidateIsland();
                    }
                };
            }
            _portalFxTimer.Interval = Math.Max(16, Math.Min(33, ms / 12));
            _portalFxTimer.Start();
        }

        /// <summary>
        /// 松手：把释放速度交给弹簧，先按速度投影一个落点，再吸到最近的停靠位。
        /// 起点永远是当前位置 + 当前速度，不能从目标值起——否则会看到一帧“跳回去”。
        /// </summary>
        private void SoftRelease()
        {
            // ui199：位置锁定后不存在可松手的位移；只有诊断 soft-drag 显式把
            // _dragging 置真时才允许进入弹簧。避免普通点击松手被旧 _softX 拉走。
            if (!_dragging && !_softSettle) return;
            var wa = WorkArea();
            if (_dragRect.Width <= 0) { _softSettle = false; _dragging = false; return; }
            float vx = _softVX, vy = _softVY;
            float tx = _softX + (Math.Abs(vx) > 900f ? vx * 0.18f : 0f);
            float ty = _softY + (Math.Abs(vy) > 900f ? vy * 0.18f : 0f);

            // 顶部吸附：40 逻辑 px 内吸顶（回到原习惯高度），横向吸到最近的三分之一区。
            float snap = UiLen(40);
            if (ty < wa.Top + snap)
            {
                ty = _softHomeTop > wa.Top ? _softHomeTop : wa.Top + UiLen(12);
                float w = _dragRect.Width;
                float third = wa.Width / 3f;
                float cx = tx + w / 2f;
                if (cx < wa.Left + third) tx = wa.Left + UiLen(24);
                else if (cx > wa.Right - third) tx = wa.Right - w - UiLen(24);
                else tx = wa.Left + (wa.Width - w) / 2f;
            }
            tx = Math.Max(wa.Left, Math.Min(wa.Right - _dragRect.Width, tx));
            ty = Math.Max(wa.Top, Math.Min(wa.Bottom - _dragRect.Height, ty));

            _softTX = tx; _softTY = ty;
            _softTVX = vx; _softTVY = vy;
            _softSettle = true;
            _dragging = false;
            _mouseDown = false;
            StartSoftTimer();
        }

        private void StartSoftTimer()
        {
            if (_softTimer == null)
            {
                _softTimer = new Timer { Interval = 16 };
                _softTimer.Tick += (s, e) => SoftTick();
            }
            _softTimer.Start();
        }

        private void SoftTick()
        {
            const float dt = 0.016f;
            const float k = 260f;                     // 刚度
            float c = 2f * (float)Math.Sqrt(k) * 0.62f;   // ζ=0.62，过冲约 4%
            _softTVX += (k * (_softTX - _softX) - c * _softTVX) * dt;
            _softTVY += (k * (_softTY - _softY) - c * _softTVY) * dt;
            _softX += _softTVX * dt;
            _softY += _softTVY * dt;

            // 形变回弹：略有阻尼，收的时候有一点点“余震”。
            _softSx += (1f - _softSx) * 0.24f;
            _softSy += (1f - _softSy) * 0.24f;

            bool posDone = Math.Abs(_softTX - _softX) < 0.4f && Math.Abs(_softTY - _softY) < 0.4f
                           && Math.Abs(_softTVX) < 8f && Math.Abs(_softTVY) < 8f;
            bool sclDone = Math.Abs(_softSx - 1f) < 0.002f && Math.Abs(_softSy - 1f) < 0.002f;

            _pressDrawRect = new Rectangle((int)Math.Round(_softX), (int)Math.Round(_softY),
                _dragRect.Width, _dragRect.Height);
            _motion = true;
            RenderLayer(_pressDrawRect);

            if (!posDone || !sclDone) return;

            try { _softTimer.Stop(); } catch { }
            _softSx = _softSy = 1f;
            _softSettle = false;
            _softVX = _softVY = 0f;
            _pressDrawRect = Rectangle.Empty;
            _motion = false;
            // ui199：位置锁定，不再把当前绘制位置反写进 OffsetX/OffsetY。
            RefreshBackdrop(true);
            RenderLayer(VisualRect());
        }

        /// <summary>拖动接近屏幕顶部时，先画一个落位预览轮廓，松手就知道会吸到哪。</summary>
        private void DrawSoftSnapGhost(Graphics g, Rectangle drawAbs)
        {
            var wa = WorkArea();
            if (drawAbs.Top > wa.Top + UiLen(40)) return;
            float w = drawAbs.Width;
            float third = wa.Width / 3f;
            float cx = drawAbs.Left + w / 2f;
            float tx;
            if (cx < wa.Left + third) tx = wa.Left + UiLen(24);
            else if (cx > wa.Right - third) tx = wa.Right - w - UiLen(24);
            else tx = wa.Left + (wa.Width - w) / 2f;
            int gx = (int)tx - _layerWinRect.Left;
            int gy = wa.Top - _layerWinRect.Top;
            if (Math.Abs(gx - (drawAbs.Left - _layerWinRect.Left)) < UiLen(8)) return;
            float sc = _uiScale > 0.01f ? _uiScale : 1f;
            using (var pen = new Pen(Color.FromArgb(54, 255, 255, 255), Math.Max(1f, 1.2f * sc)))
            using (var path = RoundPath(new Rectangle(gx, gy, drawAbs.Width, drawAbs.Height),
                       (int)Math.Round(CardRadius() * sc)))
                g.DrawPath(pen, path);
        }


        private void RestoreLayerAfterComposition(string why)
        {
            if (!IsHandleCreated || IsDisposed) return;
            long now = Environment.TickCount64;
            if (now - _lastDwmRestore < 300) return;
            _lastDwmRestore = now;
            _dwmRestores++;
            try
            {
                Nat.SetLayered(Handle, true);
                Nat.ClearRegion(Handle);
                EnsureLayer(AnimCanvas());
                if (_layerWinRect.Width > 0)
                    Nat.SetWindowPos(Handle, IntPtr.Zero,
                        _layerWinRect.Left, _layerWinRect.Top,
                        _layerWinRect.Width, _layerWinRect.Height,
                        Nat.SWP_NOZORDER | Nat.SWP_NOACTIVATE);
                _lastVisualRect = Rectangle.Empty;
                if (_layerSurface != null) _layerSurface.InvalidateWindowSync();
                RenderLayer(VisualRect());
                EnsureTopmost(true);
                Log.I("合成器恢复：" + why);
            }
            catch (Exception ex) { Log.W("合成器恢复失败：" + ex.Message); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _matBmp != null) { _matBmp.Dispose(); _matBmp = null; }
            if (disposing && _gestureBmp != null) { _gestureBmp.Dispose(); _gestureBmp = null; }
            if (disposing && _bgBmp != null) { _bgBmp.Dispose(); _bgBmp = null; }
            if (disposing) { try { _busSubscription?.Dispose(); } catch { } _busSubscription = null; }
            if (disposing) { try { if (_dndHandler != null) DndWatch.Changed -= _dndHandler; } catch { } _dndHandler = null; }
            if (disposing && _extractIcon != null) { try { _extractIcon.Dispose(); } catch { } _extractIcon = null; }
            if (disposing && _sheenBmp != null) { _sheenBmp.Dispose(); _sheenBmp = null; }
            if (disposing && _closeBmp != null) { _closeBmp.Dispose(); _closeBmp = null; }
            if (disposing && _closeNewFg != null) { _closeNewFg.Dispose(); _closeNewFg = null; }
            if (disposing && _openOldFg != null) { _openOldFg.Dispose(); _openOldFg = null; }
            if (disposing && _openNewFg != null) { _openNewFg.Dispose(); _openNewFg = null; }
            if (disposing && _openFull != null) { _openFull.Dispose(); _openFull = null; }
            if (disposing && _stackScratch != null) { _stackScratch.Dispose(); _stackScratch = null; }
            if (disposing && _switchBmp != null) { _switchBmp.Dispose(); _switchBmp = null; }
            if (disposing && _idleBase != null) { _idleBase.Dispose(); _idleBase = null; }
            if (disposing && _mediaBase != null) { _mediaBase.Dispose(); _mediaBase = null; }
            if (disposing && _aiBase != null) { _aiBase.Dispose(); _aiBase = null; }
            if (disposing && _perfBase != null) { _perfBase.Dispose(); _perfBase = null; }
            if (disposing)
            {
                foreach (var kv in _shadeCache) { try { kv.Value.Dispose(); } catch { } }
                _shadeCache.Clear();
                foreach (var kv in _finishCache) { try { kv.Value.Dispose(); } catch { } }
                _finishCache.Clear();
                foreach (var kv in _surfaceCache) { try { kv.Value.Dispose(); } catch { } }
                _surfaceCache.Clear();
            }
            if (disposing && _ai?.Icon != null) { try { _ai.Icon.Dispose(); } catch { } _ai.Icon = null; }
            if (disposing) { try { _edgeTimer?.Stop(); _edgeTimer?.Dispose(); } catch { } _edgeTimer = null; }
            if (disposing) { try { _fallbackLayerGraphics?.Dispose(); } catch { } _fallbackLayerGraphics = null; }
            if (disposing) { try { _layerSurface?.Dispose(); } catch { } _layerSurface = null; _layerBmp = null; }
            if (disposing)
            {
                StopForegroundGuard();
                _animRunning = false;
                SetHighResolution(false);
                try { _clock.Stop(); _clock.Dispose(); } catch { }
                try { _menu?.Dispose(); } catch { }
                try { _fBold?.Dispose(); _fNormal?.Dispose(); _fSmall?.Dispose(); _fBig?.Dispose(); } catch { }
                try { _sf?.Dispose(); _sfWrap?.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (_layerMode) return;   // layered 画面完全由 UpdateLayeredWindow 提交
            // 自绘材质必须整面擦除：玻璃/云母若只靠 DWM 背景，双缓冲会保留上一帧文字形成残影
            e.Graphics.Clear(BaseColor());
        }

        private Color BaseColor()
        {
            return ThemePalette.Base(CFG.C.Theme);
        }

        // ---------- geometry ----------
        private Rectangle WorkArea()
        {
            if (_virtualScreen) return new Rectangle(0, 0, _virtualW, _virtualH);
            // ui217：直接问系统要窗口所在显示器的工作区，不依赖 WinForms 的
            // Screen 缓存；动态分辨率改变后不会继续沿用旧尺寸。
            try
            {
                if (IsHandleCreated)
                {
                    var mi = Nat.MonitorOfWork(Handle);
                    var r = mi.rcWork;
                    if (r.Width > 0 && r.Height > 0)
                        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                }
            }
            catch { }
            var scr = Screen.FromControl(this);
            return scr.WorkingArea;
        }

        private Rectangle MonitorArea()
        {
            if (_virtualScreen) return new Rectangle(0, 0, _virtualW, _virtualH);
            try
            {
                if (IsHandleCreated)
                {
                    var mi = Nat.MonitorOfWork(Handle);
                    var r = mi.rcMonitor;
                    if (r.Width > 0 && r.Height > 0)
                        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                }
            }
            catch { }
            var scr = Screen.FromControl(this);
            return scr.Bounds;
        }

        private void LoadVirtualScreen()
        {
            // 仅用于验收：把排版视口重定向到指定虚拟屏，不创建虚拟桌面，
            // 不创建桌面账号，不切会话；窗口仍属于当前原生桌面进程。
            // 格式：LDD_VIRTUAL_SCREEN=3840x2160 或 3840x2160@200
            _virtualScreen = false;
            _virtualW = 0;
            _virtualH = 0;
            _virtualScale = 0f;
            string s = null;
            try { s = Environment.GetEnvironmentVariable("LDD_VIRTUAL_SCREEN"); } catch { }
            if (string.IsNullOrWhiteSpace(s)) return;
            try
            {
                s = s.Trim().ToLowerInvariant().Replace('×', 'x');
                float scale = 0f;
                int at = s.IndexOf('@');
                if (at >= 0)
                {
                    string sp = s.Substring(at + 1).Trim();
                    s = s.Substring(0, at).Trim();
                    scale = float.Parse(sp, System.Globalization.CultureInfo.InvariantCulture);
                    if (scale > 10f) scale /= 100f;
                    scale = Math.Max(0.75f, Math.Min(4f, scale));
                }
                string[] p = s.Split('x');
                if (p.Length != 2) return;
                int w = int.Parse(p[0].Trim());
                int h = int.Parse(p[1].Trim());
                if (w < 320 || h < 240 || w > 8192 || h > 8192) return;
                _virtualW = w;
                _virtualH = h;
                _virtualScale = scale;
                _virtualScreen = true;
            }
            catch { _virtualScreen = false; }
        }

        private int IdleBaseHeight()
        {
            // ui204：常驻高度直接对应用户设定值，不再乘 0.86 再套 30 的地板。
            // 旧实现里 Height 30–34 算出来 <30 会被地板夹回 30，滑杆拖到最小也不变；
            // 0.86 系数也让滑杆读数和实际高度不一致。最小值统一为 Cfg.MinHeight(20)。
            return Math.Max(Cfg.MinHeight, CFG.C.Height);
        }

        private int IdleLogicalWidth()
        {
            int w = IdleBaseWidth();
            if (CFG.C.Mode == IslandMode.Notch) return w;
            var items = CompactItems();
            if (items.Count == 0) return w;
            int n = Math.Min(3, items.Count);
            bool overflow = items.Count > 3;
            // 只横向拉长，高度不变：每个任务槽约占 7px，最多 3 个（左 1 + 右最多 2）。
            int extra = 6 + n * 7 + Math.Max(0, n - 1) * 3 + (overflow ? 16 : 0);
            int maxW = Math.Max(w, 240);
            return Math.Min(maxW, w + extra);
        }

        private int IdleBaseWidth()
        {
            // 配置里的“宽度”就是常驻胶囊宽度：用户调多少，常驻就是多少，
            // 展开宽度另行推导（ExpandedWidth()），永远比常驻大。
            // ui204：下限跟随设置滑杆（Cfg.MinWidth=80），不再被 120 硬地板卡住。
            return Math.Max(Cfg.MinWidth, CFG.C.Width);
        }

        /// <summary>
        /// 回弹强度 → 过冲峰值的倍率。设置页 0–200%，100% 时等于原来的固定过冲。
        /// </summary>
        private static double BouncePeak(double basePeak)
        {
            double k = Math.Max(0, Math.Min(200, CFG.C.Bounce)) / 100.0;
            return 1.0 + (basePeak - 1.0) * k;
        }

        /// <summary>
        /// 自动收起时长：刘海模式用“刘海停留”，浮动/隐藏模式用“展开停留”。
        /// </summary>
        private static int HoldMs(int fallback)
        {
            return CFG.C.Mode == IslandMode.Notch ? CFG.C.NotchHoldMs : fallback;
        }

        /// <summary>
        /// 浮动态展开面板宽度：比常驻壳固定宽 80px，保证四周展开时左右两边
        /// 都有肉眼可见的外扩，而不是只在高度上做文章。
        /// </summary>
        private int ExpandedWidth()
        {
            int w = Math.Max(120, CFG.C.Width);
            // 常驻可以缩到 160–200，但展开卡的内容是按 320 宽排的：
            // 只写 Width+80 会让 200 宽的常驻展开成 280，通知正文被挤成三行。
            // 所以展开宽度取 max(常驻+80, 320)，小常驻也能保持正文排版。
            int e = Math.Max(w + 80, 320);
            // 极窄工作区（远程桌面/小屏高缩放）里窗口会被 CalcRect 夹到工作区，
            // 逻辑画布宽度必须同步夹住，否则正文和高亮命中会按超宽画布缩放。
            int maxW = WorkArea().Width;
            if (maxW > 0 && e > maxW) e = maxW;
            return Math.Max(w, e);
        }

        private float UiScaleNow()
        {
            // 测试/远程验收可以用 LDD_UI_SCALE=1.25/1.5/2 强制走同一套放大链路，
            // 不必真的改系统缩放；正常运行时完全以窗口所在显示器的 DeviceDpi 为准。
            string probe = null;
            try { probe = Environment.GetEnvironmentVariable("LDD_UI_SCALE"); } catch { }
            if (!string.IsNullOrWhiteSpace(probe))
            {
                try
                {
                    float v = float.Parse(probe.Trim(), System.Globalization.CultureInfo.InvariantCulture);
                    if (v >= 0.75f && v <= 4f) return v;
                }
                catch { }
            }
            if (_virtualScreen && _virtualScale > 0f) return _virtualScale;
            try
            {
                int dpi = IsHandleCreated ? Nat.DpiOf(Handle) : DeviceDpi;
                return Math.Max(0.75f, Math.Min(4f, dpi / 96f));
            }
            catch { return 1f; }
        }

        private int UiLen(int logical)
        {
            return Math.Max(1, (int)Math.Round(logical * _uiScale));
        }

        /// <summary>
        /// 偏移量专用：允许负数。UiLen 会把负值夹成 1，之前 X/Y 偏移填 -15
        /// 实际只生效 +1px，常驻胶囊看起来“没在设定的位置上”。
        /// </summary>
        private int UiOff(int logical)
        {
            return (int)Math.Round(logical * _uiScale);
        }

        /// <summary>
        /// 物理屏幕位移 → CFG 里的逻辑偏移。
        /// CFG.OffsetX/OffsetY 是逻辑单位，CalcRect 里会再乘一次 _uiScale；
        /// 拖动时拿到的是物理像素，直接写进去，150% 缩放下每拖一次岛就按
        /// 1.5 倍往外跳一格——表现就是“一拖它就跑了”。
        /// </summary>
        private int UiOffInv(int physical)
        {
            float sc = _uiScale > 0.01f ? _uiScale : 1f;
            return (int)Math.Round(physical / sc);
        }

        private Rectangle CalcRect(int height, bool hiddenState)
        {
            var wa = WorkArea();
            var mon = MonitorArea();
            int w, h, x, y;
            int logicalH = Math.Max(18, height);
            int logicalW;

            if (CFG.C.Mode == IslandMode.Notch && logicalH <= Math.Max(18, CFG.C.NotchHeight) + 2)
            {
                // 刘海常驻：半圆胶囊（3.45:1），贴屏幕顶边居中。
                // ui201：只有 Idle 保留刘海胶囊；所有展开态（Portal/Device/AI/Media/…）
                // 直接走下方与「常驻胶囊」完全相同的几何（ExpandedWidth 320 起、同 BaseHeight、
                // 同居中/贴顶锚点），不再输出 10.8:1 的细长横条。
                int notchIdleH = Math.Max(18, CFG.C.NotchHeight);
                h = UiLen(notchIdleH);
                w = (int)Math.Round(h * 3.45);
                if (w > mon.Width) w = mon.Width;
                if (h > mon.Height) h = mon.Height;
                x = mon.Left + (mon.Width - w) / 2;
                y = hiddenState ? (mon.Top - h) : mon.Top;
                return new Rectangle(x, y, w, h);
            }

            if (logicalH < 20) logicalH = 20;
            // 展开态统一用 ExpandedWidth()：保证比常驻壳宽至少 64px，
            // 音量/AI/性能这些矮卡也不会再出现“比常驻还窄”的展开。
            logicalW = ExpandedWidth();
            if (logicalH <= IdleBaseHeight() + 2) logicalW = IdleLogicalWidth();

            w = UiLen(logicalW);
            h = UiLen(logicalH);
            // 异形屏/小工作区/远程桌面可能比逻辑画布还窄：窗口先夹到工作区，
            // 正文在 DrawContent 里按实际物理宽高反推逻辑尺寸，再走手工省略号，
            // 不再让窗口跑到屏幕外、也不会把字裁在应用边界外。
            if (w > wa.Width) w = Math.Max(60, wa.Width);
            if (h > wa.Height) h = Math.Max(18, wa.Height);

            x = wa.Left + (wa.Width - w) / 2 + UiOff(CFG.C.OffsetX);
            // 垂直锚点必须用显示器物理顶边，而不是工作区顶边。
            // 任务栏被拖到屏幕上方时 work.Top 会是 30–48px，旧写法把常驻
            // 放在任务栏下面，看起来就是“偏下”。贴顶指的是屏幕顶，不是任务栏底。
            int topBase = mon.Top;
            if (hiddenState)
            {
                y = topBase - h - UiLen(10);
            }
            else if (logicalH > IdleBaseHeight() + 2)
            {
                // 展开面板以常驻胶囊的几何中心为锚点；常驻仍然贴在用户设定的
                // Y 偏移（默认 8px），不为了展开把常驻位置往下搬。
                // 贴屏幕顶边时向上只有 OffsetY 的空间，剩余部分会向下长——
                // 这是屏幕物理边界，不是“只做上下动画”。
                int idleH = UiLen(IdleBaseHeight());
                int idleCenterY = topBase + UiOff(CFG.C.OffsetY) + idleH / 2;
                y = idleCenterY - h / 2;
            }
            else
            {
                y = topBase + UiOff(CFG.C.OffsetY);
            }

            if (x < wa.Left) x = wa.Left;
            if (x + w > wa.Right) x = wa.Right - w;
            if (!hiddenState)
            {
                if (y < mon.Top) y = mon.Top;
                if (y + h > mon.Bottom) y = mon.Bottom - h;
            }
            return new Rectangle(x, y, w, h);
        }

        private Rectangle EnsureExpandedRect(Rectangle from, Rectangle target)
        {
            // 展开态必须比常驻态两个方向都大，而且横向要“看得出来”。
            // 只留 8px 的宽度差在 240 壳上几乎等于没变，所以横向最小差
            // 提高到 64px；高度仍按 8px 兜底，避免极矮卡只剩宽度变化。
            int minW = from.Width + UiLen(64);
            int minH = from.Height + UiLen(8);
            if (target.Width >= minW && target.Height >= minH) return target;
            int nw = Math.Max(target.Width, minW);
            int nh = Math.Max(target.Height, minH);
            int cx = from.Left + from.Width / 2;
            int cy = from.Top + from.Height / 2;
            var r = new Rectangle(cx - nw / 2, cy - nh / 2, nw, nh);
            var wa = WorkArea();
            if (r.Left < wa.Left) r.X = wa.Left;
            if (r.Right > wa.Right) r.X = wa.Right - r.Width;
            if (r.Top < wa.Top) r.Y = wa.Top;
            if (r.Bottom > wa.Bottom) r.Y = wa.Bottom - r.Height;
            return r;
        }

        // ---------- ui209：音乐 + 传送门的双独立展开卡 ----------
        // 只对 Media ↔ Portal 这一对启用；其它组合仍走原来的多开摘要行。
        private static Kind DualPartnerFor(Kind primary, List<Kind> extras)
        {
            if (extras == null || extras.Count == 0) return Kind.Idle;
            if (primary == Kind.Media && extras.Contains(Kind.Portal)) return Kind.Portal;
            if (primary == Kind.Portal && extras.Contains(Kind.Media)) return Kind.Media;
            return Kind.Idle;
        }

        private bool DualActive(Kind primary)
        {
            if (primary == Kind.Idle || _dualSecondary == Kind.Idle || primary == _dualSecondary) return false;
            return (primary == Kind.Media && _dualSecondary == Kind.Portal) ||
                   (primary == Kind.Portal && _dualSecondary == Kind.Media);
        }

        private bool IsDualNow => DualActive(_kind);

        private void RefreshDualSecondary()
        {
            Kind d = DualPartnerFor(_kind, _extras);
            if (_dualSecondary != d) _dualSecondary = d;
        }

        // 两张独立卡固定上下顺序：音乐在上、传送门在下；主副切换不再搬动卡片位置。
        private int DualCardTop(Kind k)
        {
            if (!IsDualNow) return 0;
            return k == Kind.Media ? 0 : BaseHeight(Kind.Media) + DualGap;
        }

        private Rectangle DualLogicalCardRect(Kind k)
        {
            return new Rectangle(0, DualCardTop(k), ExpandedWidth(), BaseHeight(k));
        }

        private int BaseHeight(Kind k)
        {
            // ui201：刘海只有 Idle 是 3.45:1 半圆胶囊；任何展开卡都按「常驻胶囊」
            // 的同一套 BaseHeight（Portal 104 / Device 112 / AI 100–108 …）计算，
            // 不再用 NotchExpandScale 把整颗岛撑成 10.8:1 长条。
            if (CFG.C.Mode == IslandMode.Notch && k == Kind.Idle)
                return Math.Max(18, CFG.C.NotchHeight);
            int b;
            switch (k)
            {
                case Kind.Notify: b = 96; break;
                case Kind.Volume: b = 60; break;
                case Kind.Media: b = 108; break;
                case Kind.Launch: b = 108; break;
                case Kind.Clean: b = 108; break;
                case Kind.Ai:
                {
                    // AI 面板压在 108px 内：顶部 127px 以下的桌面常驻窗口
                    // （例如 XG Flow）不应该把任务清单截掉。任务用两列小行排。
                    if (_ai != null && (_ai.Done || _ai.Failed) && _ai.Tasks != null && _ai.Tasks.Count > 0) b = 108;
                    else b = _ai != null && _ai.Working ? 104 : 100;
                    break;
                }
                case Kind.Game: b = 90; break;
                // 传送门：标题两行 + 文件行 + 底部提示。卡片高度跟着实际条数走，
                // 只有 1 个文件时不硬撑到 144px 留一大片空白。
                case Kind.Portal:
                {
                    int n = Math.Min(3, PortalHub.Count);
                    b = n == 0 ? 100 : (52 + n * 24 + 28 + (PortalHub.Count > 3 ? 16 : 0));
                    break;
                }
                // 有电池且设置页“显示电池信息”打开时，多给一行 26px；
                // 旧版固定 108 高，电池行的 124 门槛永远达不到，开关等于摆设。
                case Kind.Perf: b = (CFG.C.BatteryUi && _perf != null && _perf.Battery >= 0) ? 134 : 108; break;
                case Kind.Device: b = 112; break;
                case Kind.Extract: b = 116; break;
                case Kind.Clock: b = 112; break;
                default: b = IdleBaseHeight(); break;
            }
            // 多任务态主卡切成“紧凑详情”：把大卡下方那条只为频谱/留白预留的
            // 空间收掉，让主卡和下方摘要行真的组成一叠，而不是一张 108px
            // 的空卡拖着一行小字。所有几何/命中仍从同一个 BaseHeight 推导。
            if (_extras.Count > 0 && _dualSecondary == Kind.Idle)
            {
                if (k == Kind.Media) b = Math.Min(b, 88);
                else if (k == Kind.Game) b = Math.Min(b, 78);
                else if (k == Kind.Ai && !(_ai != null && (_ai.Done || _ai.Failed) && _ai.Tasks != null && _ai.Tasks.Count > 0))
                    b = Math.Min(b, 92);
            }
            return b;
        }

        private const int ExtraGap = 6;

        private int ExtraCardHeight(Kind k)
        {
            switch (k)
            {
                // 单行摘要卡的高度只服务于“阅读一行 + 命中”，不留装饰空白。
                case Kind.Volume: return 38;
                case Kind.NotifyMore: return 34;
                case Kind.Media: return 42;
                case Kind.Game: return 40;
                case Kind.Ai: return 42;
                // 通知副卡是三行（App / 标题 / 正文），66 高时正文下边只剩 5px，
                // 会被岛壳底部圆角切掉半个字；抬到 74 留出 13px 安全边。
                case Kind.Notify: return 74;
                case Kind.Perf: return 46;
                case Kind.Portal: return 44;
                case Kind.Device: return 56;
                case Kind.Extract: return 48;
                case Kind.Clock: return 46;
                default: return 40;
            }
        }

        private int ExtraBlockHeight(Kind k) => ExtraCardHeight(k) + ExtraGap;

        // ColorOS 17 流体云的多卡不是“一张大卡整体缩放”，而是每张卡独立壳层：
        // 打开时上面的卡先长出来，下面的卡延迟 30–55ms 跟随；收起时反过来，
        // 最下面的卡先向下沉回主岛，上面的卡最后收。这里用 _grow 作为统一时基，
        // 不额外开计时器，保证和整岛 morph 同一帧节奏。
        private double ExtraReveal(int index)
        {
            if (_modeGeometryMorph) return 1.0;
            if (!_stackLive || _extras.Count <= 0) return 1.0;
            // 整栈换主卡：所有副卡已经存在于旧栈里，不能重新做“从 0 长高”。
            // 直接满高度排布，靠旧栈延迟淡出来遮住布局交替，切换才是连续的。
            if (_stackFocus == -2) return 1.0;
            // 运行中新增一张卡：只让新增这张长出来，上面已经展开的卡保持原位，
            // 不能因为新事件把整组卡重新收一遍。
            if (_stackFocus >= 0)
            {
                if (index != _stackFocus) return 1.0;
                double q = Math.Max(0, Math.Min(1, _grow));
                return q * q * (3 - 2 * q);
            }
            double p = _stackOut ? (1.0 - _grow) : _grow;
            // 固定 46ms 的逐卡延迟，不随动画总时长漂移。
            double stagger = 46.0 / Math.Max(120.0, _growDur);
            double delay = (_stackOut ? (_extras.Count - 1 - index) : index) * stagger;
            p = Math.Max(0, Math.Min(1, (p - delay) / 0.64));
            return p * p * (3 - 2 * p);
        }

        private int ExtraVisibleHeight(int index)
        {
            if (index < 0 || index >= _extras.Count) return 0;
            int full = ExtraCardHeight(_extras[index]);
            double p = ExtraReveal(index);
            if (p <= 0.02) return 0;
            return Math.Max(1, (int)Math.Round(full * p));
        }

        private int ExtraTop(int index)
        {
            int top = BaseHeight(_kind) + ExtraGap;
            for (int i = 0; i < index && i < _extras.Count; i++)
            {
                int h = ExtraVisibleHeight(i);
                if (h > 0) top += h + ExtraGap;
            }
            return top;
        }

        private int HeightFor(Kind k)
        {
            int h = BaseHeight(k);
            if (k == Kind.Idle) return h;
            if (DualActive(k))
                return BaseHeight(Kind.Media) + DualGap + BaseHeight(Kind.Portal);
            for (int i = 0; i < _extras.Count; i++)
                if (_extras[i] != k) h += ExtraBlockHeight(_extras[i]);
            return h;
        }

        private IslandTheme _brutalPrevTheme = IslandTheme.Gaussian;
        private IslandMode _brutalPrevMode = IslandMode.Floating;
        private Timer _brutalFold;   // 暴力模式开场卡 → 收束成隐藏的延时器
        private long _lastPeekCheck;

        /// <summary>
        /// 开启暴力模式：先切黑色主题（视觉上立刻“沉下来”），立刻做第一轮压制，
        /// 再把岛滑到隐藏模式。提示走托盘气泡 + 日志，不挡游戏画面。
        /// </summary>
        internal void EnterBrutalMode(bool notify = true, bool press = true)
        {
            Log.I("暴力模式：进入 UI press=" + press + " notify=" + notify);
            if (BrutalMode.Active) { Log.I("暴力模式：已在运行，忽略本次"); return; }
            _brutalPrevTheme = CFG.C.Theme;
            _brutalPrevMode = CFG.C.Mode == IslandMode.Hidden ? IslandMode.Floating : CFG.C.Mode;
            // 原主题/模式落盘：崩溃/强杀后下次启动要靠它恢复。
            CFG.C.BrutalPrevTheme = (int)_brutalPrevTheme;
            CFG.C.BrutalPrevMode = (int)_brutalPrevMode;

            CFG.C.BrutalMode = true;
            CFG.C.Theme = IslandTheme.Black;      // 黑主题：游戏时最不抢眼
            ApplyTheme();
            // press=false 是“只演练界面”：切黑、隐藏、开场卡全走一遍，
            // 但绝不碰任何进程。用来在不动真格的前提下验证 UI 链路。
            if (press) BrutalMode.Start();         // 首轮扫描在后台，立刻返回
            // CPU/GPU 拉满跟“模式”走、不跟“是否真的压进程”走：只要进了暴力模式就拉满，
            // 演练（uionly / press=false）也能覆盖这条链路。放后台，别卡住开场动画。
            System.Threading.Tasks.Task.Run(() =>
            {
                try { Boost.Apply(); }
                catch (Exception ex) { Log.W("性能拉满失败：" + ex.Message); }
            });

            // 开场：让岛展开成一张“暴力模式”卡，完整展示一轮再滑走。
            // 直接瞬间隐藏会显得敷衍，也让人来不及看清发生了什么。
            try
            {
                NotifyHub.PublishExternal(new NotifyItem
                {
                    App = "LDD",
                    Title = "暴力模式已接管",
                    Body = "非游戏后台已压制 · CPU/显卡已拉满 · 每 30 秒清一次 · 鼠标压屏幕顶端可拉回"
                }, false, "self");
            }
            catch (Exception ex) { Log.W("暴力模式开场卡失败：" + ex.Message); }

            // 开场卡先上屏，紧接着把外部通知按到静默：下面那个托盘气泡会被
            // 系统通知中心捕获、再回流进岛，不静音就会把开场卡顶掉。
            try { NotifyHub.MuteFor(4200); } catch { }

            if (notify)
            {
                // 托盘气泡延后到岛收束之后再弹。立刻弹的话它会被系统通知中心
                // 捕获、再回流进岛，把刚展开的开场卡顶成一张“系统通知”。
                var balloon = new Timer { Interval = 3200 };
                balloon.Tick += (s2, e2) =>
                {
                    balloon.Stop();
                    try { balloon.Dispose(); } catch { }
                    try
                    {
                        Tray.Balloon("暴力模式已开启",
                            "已开始压制非游戏后台进程，每 30 秒清一次。CPU 电源与显卡功率已拉到最高。杀毒软件可能会提示拦截，属正常现象。\n"
                            + "系统关键进程与安全软件不压制。岛已隐藏：鼠标移到屏幕顶端即可拉下来关闭。",
                            ToolTipIcon.Warning);
                    }
                    catch { }
                };
                balloon.Start();
            }

            // 1.9 秒后收束成隐藏：ApplyMode(false) 会走整岛滑出，不是硬切。
            _brutalFold?.Dispose();
            _brutalFold = new Timer { Interval = 1900 };
            _brutalFold.Tick += (s, e) =>
            {
                _brutalFold?.Stop();
                try { _brutalFold?.Dispose(); } catch { }
                _brutalFold = null;
                try
                {
                    if (!CFG.C.BrutalMode) return;
                    CFG.C.Mode = IslandMode.Hidden;
                    CFG.RequestSave();
                    // 直接滑出。不能只调 ApplyMode：那里的“隐藏”判定要求
                    // _kind == Idle，此刻岛上还挂着那张说明卡，会被判定拦住、
                    // 原地不动。BeginHideSlide 不看 _kind，整岛照样滑出去。
                    BeginHideSlide(VisualRect());
                    Log.I("暴力模式：界面已切黑色主题 + 隐藏模式");
                }
                catch (Exception ex) { Log.W("暴力模式收束失败：" + ex.Message); }
            };
            _brutalFold.Start();
        }

        internal void ExitBrutalMode()
        {
            BrutalMode.Stop();
            // CPU/GPU 还原跟模式走：退出时同步做完，宁可多花一秒，
            // 也不把机器留在“功率拉满 / 最小状态 100%”的状态里。
            try { Boost.Restore(); } catch (Exception ex) { Log.W("性能还原失败：" + ex.Message); }
            try { _brutalFold?.Stop(); _brutalFold?.Dispose(); } catch { }
            _brutalFold = null;
            CFG.C.BrutalMode = false;
            // 优先用配置里落盘的原值（跨进程可靠），没有就退回内存里的。
            var theme = CFG.C.BrutalPrevTheme >= 0 && Enum.IsDefined(typeof(IslandTheme), CFG.C.BrutalPrevTheme)
                ? (IslandTheme)CFG.C.BrutalPrevTheme : _brutalPrevTheme;
            var mode = CFG.C.BrutalPrevMode >= 0 && Enum.IsDefined(typeof(IslandMode), CFG.C.BrutalPrevMode)
                ? (IslandMode)CFG.C.BrutalPrevMode : _brutalPrevMode;
            CFG.C.Theme = theme;
            CFG.C.Mode = mode;
            CFG.C.BrutalPrevTheme = -1;
            CFG.C.BrutalPrevMode = -1;
            CFG.RequestSave();
            ApplyTheme();
            ApplyMode(false);
            try { Reveal(); } catch { }
            Log.I("暴力模式：已退出，主题/模式已还原");
        }

        /// <summary>隐藏模式下，鼠标压到屏幕顶端就把岛拉下来（暴力模式的退出入口）。</summary>
        private void PeekTopForBrutal()
        {
            if (!CFG.C.BrutalMode || CFG.C.Mode != IslandMode.Hidden) return;
            // 已经在屏上就别再召出。鼠标停在顶端时这个函数每 120ms 跑一次，
            // 若每次都 Show()，SetVisibleCore 会跟着每 120ms 跑一轮 ——
            // 白烧 CPU、刷爆日志，还会把正在播的开场动画打断。
            if (Visible && !_hidden && !_slideOut) return;
            long now = Environment.TickCount64;
            if (now - _lastPeekCheck < 120) return;
            _lastPeekCheck = now;
            try
            {
                var pt = Cursor.Position;
                if (pt.Y > 2) return;
                var scr = Screen.FromPoint(pt).Bounds;
                int cx = scr.Left + scr.Width / 2;
                if (Math.Abs(pt.X - cx) > 520) return;
                Reveal();
            }
            catch { }
        }

        internal void ApplyMode(bool immediate)
        {
            if (_gestureMorph || _gestureAnimating) CancelGestureMorph();
            // ui199：切换模式/分辨率时强制收掉任何残留拖动态；位置永远由 CalcRect 决定。
            _dragAllowed = false;
            _dragging = false;
            _softSettle = false;
            _softSx = _softSy = 1f;
            try { _softTimer?.Stop(); } catch { }
            CFG.C.OffsetX = 0;
            CFG.C.OffsetY = 0;
            bool modeChanged = _modeKnown && _shownMode != CFG.C.Mode;
            _modeSwitchIdleMorph = !immediate && modeChanged && _kind == Kind.Idle;
            _suppressModeOldSnapshot = !immediate && modeChanged && !_modeSwitchIdleMorph;
            _modeGeometryMorph = !immediate && modeChanged;
            if (!immediate && modeChanged)
            {
                _radiusFrom = RadiusForMode(_shownMode);
                _radiusTo = RadiusForMode(CFG.C.Mode);
                _preserveRadiusTransition = _radiusFrom != _radiusTo;
            }
            var from = _stableRect.Width > 0
                ? _stableRect
                : (_lastVisualRect.Width > 0 ? _lastVisualRect : CalcRect(HeightFor(_kind), _hidden));
            bool newHidden = CFG.C.Mode == IslandMode.Hidden && _kind == Kind.Idle
                             && Environment.TickCount64 >= _peekUntil;
            var target = CalcRect(HeightFor(_kind), newHidden);
            bool geometryChanged = from.Width > 0 && from != target;
            if (!immediate && (modeChanged || geometryChanged))
            {
                if (newHidden && !_hidden)
                {
                    // 从常驻/刘海切到“顶部隐藏”：先把整岛滑出屏幕。
                    BeginHideSlide(from);
                    return;
                }
                if (!newHidden && _hidden)
                {
                    // 从隐藏切回常驻/刘海：从屏幕外滑入，再做一次四边弹开。
                    _hidden = false;
                    _slideOut = false;
                    _slide = 1;
                    StopEdgeWatch();
                    StartPulse(from, CalcRect(HeightFor(_kind), false), 1.07);
                    return;
                }
                // 常驻 <-> 刘海：整岛按真实几何从旧形态弹到新形态，不再瞬间跳。
                _hidden = false;
                _slideOut = false;
                _slide = 1;
                _motion = false;
                _pressDrawRect = Rectangle.Empty;
                StopEdgeWatch();
                StartPulse(from, CalcRect(HeightFor(_kind), false), 1.07);
                return;
            }
            if (!immediate && newHidden && !_hidden && CFG.C.Mode != IslandMode.Notch)
            {
                // 自动隐藏也走整岛滑动，不再一帧直接跳走。窗口本身不动，
                // 只把绘制矩形向上滑，滑完再标记 hidden。
                BeginHideSlide(from);
                return;
            }
            _hidden = newHidden;
            _slideOut = false;
            _slide = 1;
            _motion = false;
            _pressDrawRect = Rectangle.Empty;
            _radiusFrom = _radiusTo = RadiusForMode(CFG.C.Mode);
            _preserveRadiusTransition = false;
            _suppressModeOldSnapshot = false;
            _modeSwitchIdleMorph = false;
            _modeGeometryMorph = false;
            if (_hidden) StartEdgeWatch(); else StopEdgeWatch();
            TopMost = CFG.C.Topmost;
            if (IsHandleCreated)
            {
                EnsureLayer(AnimCanvas());
                RenderLayer(VisualRect());
                _stableRect = VisualRect();
            }
        }

        internal void HideIsland()
        {
            if (_hidden) return;
            BeginHideSlide(VisualRect());
            StopHold();
        }

        private void BeginHideSlide(Rectangle from)
        {
            _preserveRadiusTransition = false;
            _suppressModeOldSnapshot = false;
            _modeSwitchIdleMorph = false;
            _modeGeometryMorph = false;
            _radiusFrom = _radiusTo = RadiusForMode(CFG.C.Mode);
            StopEdgeWatch();
            _slideOut = true;
            _slide = 0;
            _slideDur = 360;
            _slideFromRect = from;
            int extra = Math.Max(6, from.Height / 4);
            _slideToRect = new Rectangle(from.Left, from.Top - from.Height - extra, from.Width, from.Height);
            EnsureLayer(AnimCanvas());
            _pressDrawRect = from;
            _motion = true;
            // 先提交一帧“旧位”的画面，再把计时器从当前时刻开始，
            // 否则滑动首帧可能落在空画布上，看起来像整岛先消失再滑走。
            RenderLayer(from);
            Kick();
        }

        // ---------- 顶边手势 ----------
        // 隐藏态的岛完全在屏幕外，没有像素可以接 MouseDown。这里只做一个
        // 很轻的 16ms 轮询：检测到顶部中心“按下并向下拖”后，才开始逐帧拉回。
        // 不创建额外窗口、不铺透明拦截层，隐藏时仍然是真的消失。
        private void StartEdgeWatch()
        {
            if (!IsHandleCreated || _edgeTimer == null || _edgeTimer.Enabled) return;
            _edgeButtonDown = (Nat.GetAsyncKeyState(0x01) & 0x8000) != 0;
            _revealArmed = false;
            _edgeTimer.Start();
        }

        private void StopEdgeWatch()
        {
            try { _edgeTimer?.Stop(); } catch { }
            _revealArmed = false;
            _edgeButtonDown = false;
        }

        private void EdgeTick(object sender, EventArgs e)
        {
            if (!_hidden || _slideOut || _hideDrag) { StopEdgeWatch(); return; }
            var p = Cursor.Position;
            var wa = WorkArea();
            bool down = (Nat.GetAsyncKeyState(0x01) & 0x8000) != 0;

            if (_revealDrag)
            {
                if (!down) FinishRevealDrag();
                else UpdateRevealDrag(p);
                _edgeButtonDown = down;
                return;
            }

            // 隐藏期间只认“顶部中心”这一小段，且必须是新按下。
            var natural = _revealNaturalRect.Width > 0
                ? _revealNaturalRect
                : CalcRect(HeightFor(Kind.Idle), false);
            var zone = new Rectangle(natural.Left - 28, wa.Top - 2,
                Math.Max(120, natural.Width + 56), 12);
            if (down && !_edgeButtonDown && zone.Contains(p))
            {
                _revealArmed = true;
                _revealStartY = p.Y;
            }
            if (_revealArmed && down && p.Y - _revealStartY >= 4)
            {
                StartRevealDrag(p);
            }
            else if (_revealArmed && !down)
            {
                _revealArmed = false;
            }
            _edgeButtonDown = down;
        }

        private void StartRevealDrag(Point p)
        {
            _revealArmed = false;
            _revealDrag = true;
            _edgeButtonDown = true;
            _revealNaturalRect = CalcRect(HeightFor(Kind.Idle), false);
            _revealHiddenRect = CalcRect(HeightFor(Kind.Idle), true);
            _revealStartY = p.Y;
            _hiddenPinned = true;
            _gestureClickGuardUntil = Environment.TickCount64 + 1200;
            PrepareGestureMorph();
            _gestureP = 0;
            _gestureTravel = Math.Max(30, _gestureFullRect.Top + _gestureFullRect.Height - _gestureSeedRect.Top);
            _motion = true;
            _pressDrawRect = _gestureSeedRect;
            RenderLayer(_gestureSeedRect);
        }

        private void UpdateRevealDrag(Point p)
        {
            double t = Math.Max(0, Math.Min(1, (p.Y - _revealStartY) / _gestureTravel));
            // 不是把一张 38px 的整卡从屏幕外平移进来，而是从顶部 5px 光带
            // 一帧帧长成完整胶囊；任何中间帧都只存在一块连续的圆角面。
            _gestureP = t;
            var r = MorphRectFor(t);
            _pressDrawRect = r;
            _motion = true;
            RenderLayer(r);
        }

        private void FinishRevealDrag()
        {
            if (!_revealDrag) return;
            _revealDrag = false;
            StopEdgeWatch();
            _gestureClickGuardUntil = Environment.TickCount64 + 450;
            bool enough = _gestureP >= 0.45;
            var cur = _pressDrawRect.Width > 0 ? _pressDrawRect : _gestureSeedRect;
            if (enough)
            {
                // 过线：形态先落到 Floating，再从当前高度补长到完整卡。
                CFG.C.Mode = IslandMode.Floating;
                CFG.RequestSave();
                _shownMode = IslandMode.Floating;
                _modeKnown = true;
                _hiddenPinned = true;
                StartGestureSettle(cur, _gestureFullRect, false, 170);
                EnsureTopmost(false);
            }
            else
            {
                // 没过线：还是 Hidden，沿同一条形变曲线缩回顶部光带。
                _hidden = true;
                _hiddenPinned = false;
                StartGestureSettle(cur, _gestureSeedRect, true, 200);
            }
        }

        private void StartHideDrag(Point now)
        {
            _hideDragReady = false;
            _hideDrag = true;
            _hideDragStartY = _dragStart.Y;
            _dragging = false;
            _dragAllowed = false;
            _pressActive = false;
            _mouseDown = true;
            _gestureClickGuardUntil = Environment.TickCount64 + 1200;
            _ms = 1.0;
            _msTarget = 1.0;
            PrepareGestureMorph();
            _gestureP = 1;
            _hideDragRect = _gestureFullRect;
            _hideDragCurrent = _gestureFullRect;
            _gestureTravel = Math.Max(24, _dragStart.Y - WorkArea().Top);
            _motion = true;
            _pressDrawRect = _gestureFullRect;
            StopEdgeWatch();
            Capture = true;
            RenderLayer(_gestureFullRect);
        }

        private void UpdateHideDrag()
        {
            var now = Cursor.Position;
            double pulled = Math.Max(0, Math.Min(1, (_dragStart.Y - now.Y) / _gestureTravel));
            // pulled=0 是完整胶囊，pulled=1 是顶部光带；把整卡整体压扁/收窄，
            // 而不是把它往上平移出屏幕，所以不会出现半张卡挂在屏幕边缘。
            _gestureP = 1.0 - pulled;
            var r = MorphRectFor(_gestureP);
            _hideDragCurrent = r;
            _pressDrawRect = r;
            _motion = true;
            RenderLayer(r);
        }

        private void FinishHideDrag()
        {
            if (!_hideDrag) return;
            _hideDrag = false;
            _hideDragReady = false;
            _mouseDown = false;
            Capture = false;
            _gestureClickGuardUntil = Environment.TickCount64 + 350;
            bool atTop = Cursor.Position.Y <= WorkArea().Top + 1;
            bool enough = (1.0 - _gestureP) >= 0.45 || atTop;
            var cur = _hideDragCurrent.Width > 0 ? _hideDragCurrent : _gestureFullRect;
            if (enough)
            {
                CFG.C.Mode = IslandMode.Hidden;
                CFG.RequestSave();
                _shownMode = IslandMode.Hidden;
                _modeKnown = true;
                _hiddenPinned = false;
                StartGestureSettle(cur, _gestureSeedRect, true, 180);
            }
            else
            {
                // 没过线：沿同一条形变曲线长回完整胶囊，模式保持 Floating。
                StartGestureSettle(cur, _gestureFullRect, false, 220);
            }
        }

        private void PrepareGestureMorph()
        {
            DisposeGestureBmp();
            _gestureFullRect = CalcRect(HeightFor(Kind.Idle), false);
            var wa = WorkArea();
            int sw = Math.Min(_gestureFullRect.Width, 148);
            int sh = 5;
            _gestureSeedRect = new Rectangle(
                _gestureFullRect.Left + (_gestureFullRect.Width - sw) / 2,
                wa.Top, sw, sh);
            _gestureBmp = SnapshotGestureIdle(_gestureFullRect);
            _gestureMorph = _gestureBmp != null;
            _gestureAnimating = false;
            _gestureAlpha = 1;
            _gestureFromRect = _gestureToRect = Rectangle.Empty;
            _slide = 1;
            _slideOut = false;
            _growing = false;
            _pressActive = false;
            _closePulse = false;
            _morph = false;
            // 手势帧要同时覆盖自然位和隐藏位：先把画布按“隐藏位也属于
            // 动画范围”建好，否则松手最后一帧落到隐藏位时会被窗口裁掉。
            bool savedSlideOut = _slideOut;
            _slideOut = true;
            try { EnsureLayer(AnimCanvas()); }
            finally { _slideOut = savedSlideOut; }
        }

        private Bitmap SnapshotGestureIdle(Rectangle full)
        {
            var savedKind = _kind;
            var savedHidden = _hidden;
            var savedHover = _hover;
            var savedMs = _ms;
            var savedExtras = new List<Kind>(_extras);
            try
            {
                _kind = Kind.Idle;
                _hidden = false;
                _hover = false;
                _ms = 1.0;
                _extras.Clear();
                int w = Math.Max(2, full.Width), h = Math.Max(2, full.Height);
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    DrawContent(g, new Rectangle(0, 0, w, h));
                }
                return bmp;
            }
            catch (Exception ex)
            {
                Log.W("手势整卡快照失败：" + ex.Message);
                return null;
            }
            finally
            {
                _kind = savedKind;
                _hidden = savedHidden;
                _hover = savedHover;
                _ms = savedMs;
                _extras.Clear();
                _extras.AddRange(savedExtras);
            }
        }

        private Rectangle MorphRectFor(double grow)
        {
            grow = Math.Max(0, Math.Min(1, grow));
            var f = _gestureFullRect;
            var s = _gestureSeedRect;
            int w = Math.Max(4, (int)Math.Round(s.Width + (f.Width - s.Width) * grow));
            int h = Math.Max(3, (int)Math.Round(s.Height + (f.Height - s.Height) * grow));
            int x = f.Left + f.Width / 2 - w / 2;
            int y = (int)Math.Round(s.Top + (f.Top - s.Top) * grow);
            return new Rectangle(x, y, w, h);
        }

        private void StartGestureSettle(Rectangle from, Rectangle to, bool hideTarget, double dur)
        {
            _gestureFromRect = from;
            _gestureToRect = to;
            _gestureSettleT = 0;
            _gestureSettleDur = Math.Max(120, dur);
            _gestureSettleHide = hideTarget;
            _gestureAnimating = true;
            _gestureMorph = true;
            _gestureAlpha = 1;
            _motion = true;
            _pressDrawRect = from;
            Kick();
        }

        private bool StepGestureSettle(double dt)
        {
            if (!_gestureAnimating) return false;
            _gestureSettleT = Math.Min(1, _gestureSettleT + dt / _gestureSettleDur);
            double e = _gestureSettleT * _gestureSettleT * (3 - 2 * _gestureSettleT);
            var r = LerpRect(_gestureFromRect, _gestureToRect, e);
            _gestureAlpha = _gestureSettleHide
                ? 1.0 - SmoothStep(0.78, 1.0, _gestureSettleT) : 1.0;
            _pressDrawRect = r;
            _motion = true;
            RenderLayer(r);
            if (_gestureSettleT >= 1)
            {
                _gestureAnimating = false;
                _gestureMorph = false;
                _gestureAlpha = 1;
                _motion = false;
                _pressDrawRect = Rectangle.Empty;
                DisposeGestureBmp();
                if (_gestureSettleHide)
                {
                    _hidden = true;
                    _hiddenPinned = false;
                    _stableRect = VisualRect();
                    StartEdgeWatch();
                }
                else
                {
                    _hidden = false;
                    _hiddenPinned = true;
                    var full = _gestureFullRect.Width > 0
                        ? _gestureFullRect : CalcRect(HeightFor(Kind.Idle), false);
                    _stableRect = full;
                    RenderLayer(full);
                }
            }
            return true;
        }

        private void DisposeGestureBmp()
        {
            if (_gestureBmp != null)
            {
                try { _gestureBmp.Dispose(); } catch { }
                _gestureBmp = null;
            }
        }

        private void CancelGestureMorph()
        {
            _gestureAnimating = false;
            _gestureMorph = false;
            _gestureAlpha = 1;
            _hideDrag = false;
            _hideDragReady = false;
            _revealDrag = false;
            DisposeGestureBmp();
        }

        // ---------- theme ----------
        internal void ApplyTheme()
        {
            if (!IsHandleCreated) return;
            bool themeChanged = _appliedTheme != CFG.C.Theme;
            bool firstApply = (int)_appliedTheme < 0;
            _appliedTheme = CFG.C.Theme;
            if (themeChanged && !firstApply) ClearVisualCaches();
            try
            {
                _opaqueBg = true; _materialOk = true;
                // 首帧还没提交成功时不要碰 DWM：DisableAcrylic / DWMWA_* /
                // SWP_FRAMECHANGED 都会让合成器重新协商这个窗口的表面，实测把
                // 首次成功的 UpdateLayeredWindow 从“立刻”推迟到 Show 后 2.2 秒，
                // 这 2 秒屏幕上正是 BackColor 的整块黑矩形（用户报的启动黑块）。
                // 首帧提交成功后由 FlushFirstFrame 补做一次完整材质设置。
                bool firstFramePending = _layerSurface == null || !_layerSurface.LastCommitOk;
                if (!firstFramePending)
                {
                    // 主题材质以自绘为主：分层 UpdateLayeredWindow 窗口不能可靠合成
                    // DWM 系统背景；实测开启 Mica backdrop 会画出巨型黑块，故不启用。
                    Nat.DisableAcrylic(Handle);
                    int dark = 1;
                    Nat.DwmAttr(Handle, Nat.DWMWA_USE_IMMERSIVE_DARK_MODE, dark);
                    // 关键：分层窗口上启用 DWMSBT_MAINWINDOW 会让 DWM 在客户区外画出
                    // 一块巨大的系统背景（实测 340×44 的岛会变成 440×336 黑块），
                    // 因此这里始终关闭系统 backdrop，Mica 的像素由自绘材质回退。
                    Nat.DwmAttr(Handle, Nat.DWMWA_SYSTEMBACKDROP_TYPE, 1); // DWMSBT_NONE

                    // 整岛常驻 layered + per-pixel alpha，不再设置 WindowRgn，
                    // 圆形/胶囊边缘由 DIB 的 alpha 直接决定。
                    Nat.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0027);
                }
            }
            catch (Exception ex)
            {
                Log.E("材质应用失败：" + ex.Message);
                _materialOk = false;
                _opaqueBg = true;
            }
            RefreshBackdrop(true);
            ApplyCapture();
            // 主题一变，surface/finish/shade 的 key 全变；若只等下一张卡现场合成，
            // 第一次切卡会撞上 20+ 张重绘。这里在设置页那一下把新主题缓存补齐，
            // 把首次切换的峰值摊掉。
            if (_warmDone && IsHandleCreated && !IsDisposed)
                BeginInvoke((Action)(() => { try { WarmVisibleSurfaces(); } catch { } }));
            if (_layerMode) RenderLayer(VisualRect());
            else InvalidateIsland();
        }

        internal void ApplyCapture()
        {
            try
            {
                // 关键修复：窗口还没真正 Visible 时设 WDA_EXCLUDEFROMCAPTURE，
                // DWM 会把“排除捕获”表面挂到一次尚未发生的合成上；随后第一次
                // ShowWindow 在 DWM 侧同步等待这个表面，Show() 就永久不返回
                // （实测 Floating 模式必现、Hidden 模式不显窗所以从没触发）。
                // 只在窗口可见后设置；OnShown 会补一次。
                if (!Visible) return;
                uint a = (CFG.C.CaptureProtect && Environment.OSVersion.Version.Build >= 19041)
                    ? Nat.WDA_EXCLUDEFROMCAPTURE : 0;
                int ok = Nat.SetWindowDisplayAffinity(Handle, a);
                if (ok == 0) Log.W("防捕获设置返回失败，affinity=" + a);
            }
            catch (Exception ex) { Log.W("防捕获设置失败：" + ex.Message); }
        }

        /// <summary>
        /// 采岛背后的桌面取色。只抓岛自身范围外扩 18px 的一条，降到 64×36 后
        /// 只算一个代表色（_tintRaw / _tintLum）。这里刻意不再保留高清缩略图：
        /// 岛是“取色”，不是把整个屏幕搬上来——桌面上开着什么窗口、写着什么字，
        /// 都不应该出现在岛体内。
        /// </summary>
        private bool RefreshBackdrop(bool force = false)
        {
            if (_fseActive || XboxMode.IsActive) return false;
            if (!IsHandleCreated || !Visible || _hidden || CFG.C.Mode == IslandMode.Hidden) return false;
            if (!ThemePalette.UsesBackdrop(CFG.C.Theme)) return false;
            // 重采一次颜色要连材质带卡面缓存一起重烘（冷路径 20–80ms），
            // 交互结束时顺手重采也要限流，不能让“点一下卡”变成一次掉帧。
            long nowMs = Environment.TickCount64;
            if (!force && _bgBmp != null && nowMs - _tintAt < 4000) return false;
            var b = VisualRect();
            if (b.Width < 20 || b.Height < 10) return false;
            var screen = MonitorArea();
            int pad = 18;
            var cap = Rectangle.Intersect(new Rectangle(b.Left - pad, b.Top - pad,
                b.Width + pad * 2, b.Height + pad * 2), screen);
            if (cap.Width < 20 || cap.Height < 10) return false;
            bool changed = false;
            bool restore = !CFG.C.CaptureProtect;
            try
            {
                if (restore) Nat.SetWindowDisplayAffinity(Handle, Nat.WDA_EXCLUDEFROMCAPTURE);
                using (var shot = new Bitmap(cap.Width, cap.Height, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(shot))
                        g.CopyFromScreen(cap.Left, cap.Top, 0, 0, cap.Size, CopyPixelOperation.SourceCopy);
                    var small = new Bitmap(64, 36, PixelFormat.Format32bppPArgb);
                    using (var sg = Graphics.FromImage(small))
                    {
                        sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        sg.DrawImage(shot, new Rectangle(0, 0, 64, 36));
                    }
                    Color nt = BackdropBlur.AverageColor(small, out float nl);
                    changed = _bgBmp == null
                        || Math.Abs(nt.R - _tintRaw.R) + Math.Abs(nt.G - _tintRaw.G)
                           + Math.Abs(nt.B - _tintRaw.B) >= 10
                        || Math.Abs(nl - _tintLum) >= 0.025f;
                    if (changed)
                    {
                        _tintRaw = nt;
                        _tintLum = nl;
                        _tintAt = nowMs;
                        Log.I("桌面取色：" + nt.R.ToString("X2") + nt.G.ToString("X2") + nt.B.ToString("X2")
                            + " 亮度=" + nl.ToString("F2") + " 区域=" + cap.Width + "x" + cap.Height);
                        var old = _bgBmp;
                        _bgBmp = small;
                        _bgCap = cap;
                        _bgVer++;
                        old?.Dispose();
                    }
                    else small.Dispose();
                }
            }
            catch (Exception ex) { Log.W("桌面取色失败：" + ex.Message); }
            finally
            {
                if (restore) { try { Nat.SetWindowDisplayAffinity(Handle, 0); } catch { } }
            }
            return changed;
        }

        private void StartForegroundGuard()
        {
            if (_foregroundHook != IntPtr.Zero || !CFG.C.XgFlowCompat) return;
            try
            {
                _foregroundProc = OnForegroundChanged;
                _foregroundHook = Nat.SetWinEventHook(0x0003, 0x0003, IntPtr.Zero,
                    _foregroundProc, 0, 0, 0);
                if (_foregroundHook != IntPtr.Zero)
                    Log.I("XG Flow 联动：前台切换守卫已挂载");
            }
            catch (Exception ex) { Log.W("前台切换守卫挂载失败：" + ex.Message); }
        }

        private void StopForegroundGuard()
        {
            try
            {
                if (_foregroundHook != IntPtr.Zero) Nat.UnhookWinEvent(_foregroundHook);
            }
            catch { }
            _foregroundHook = IntPtr.Zero;
            _foregroundProc = null;
        }

        private void OnForegroundChanged(IntPtr hook, uint evt, IntPtr hwnd, int idObject,
            int idChild, uint thread, uint time)
        {
            if (evt != 0x0003 || _hidden || !CFG.C.XgFlowCompat || _fseActive || XboxMode.IsActive) return;
            // 只有 XG Flow 真的在跑时才抬 z-order；普通窗口切换不折腾 DWM。
            if (!XgFlowCompat.Link.Running) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (!IsHandleCreated || _hidden || _menuOpen) return;
                    EnsureTopmost(true);
                }));
            }
            catch { }
        }

        internal void EnsureTopmost(bool force)
        {
            // FSE 单窗口合成下任何 SetWindowPos(HWND_TOPMOST) 都只会被系统隐藏，
            // 既抢不到画面又白白重排 DWM；退出 FSE 后由 ClockTick 恢复。
            if (XboxMode.IsActive) { _fseActive = true; return; }
            _fseActive = false;
            long now = Environment.TickCount64;
            if (!force && now - _lastTopmostApply < 2500) return;
            try
            {
                int ex = Nat.GetWindowLong(Handle, Nat.GWL_EXSTYLE);
                bool missingTop = (ex & Nat.WS_EX_TOPMOST) == 0;
                // 有些壳层/样式重设会连 WS_EX_ACCEPTFILES 一起抹掉，拖入就静默失效。
                // 这里顺手校验，缺了就补回来（每 2.5 秒最多一次，开销可忽略）。
                if (CFG.C.PortalEnabled && (ex & Nat.WS_EX_ACCEPTFILES) == 0)
                {
                    ApplyPortalDrop();
                    ex = Nat.GetWindowLong(Handle, Nat.GWL_EXSTYLE);
                }
                // 样式已经在，也可能被别的 topmost 窗口（浏览器置顶、聊天工具浮窗）
                // 压在下层。每 2.5 秒抬一次 z-order 而不是完全跳过：间隔够长，
                // 不会像几百毫秒一次那样把 DWM 重排成周期性闪烁。
                if (!force && !missingTop)
                {
                    Nat.SetWindowPos(Handle, Nat.HWND_TOPMOST, 0, 0, 0, 0,
                        Nat.SWP_NOMOVE | Nat.SWP_NOSIZE | Nat.SWP_NOACTIVATE | 0x0200 | 0x0400);
                    _lastTopmostApply = now;
                    return;
                }
                if (missingTop)
                    Nat.SetWindowLong(Handle, Nat.GWL_EXSTYLE, ex | Nat.WS_EX_TOPMOST);
                if (_layerMode && (ex & 0x00080000) == 0)
                {
                    // XG Flow/壳层偶尔摘掉 layered；补回来，但只补一次。
                    Nat.SetLayered(Handle, true);
                    Nat.ClearRegion(Handle);
                    RenderLayer(VisualRect());
                }
                Nat.SetWindowPos(Handle, Nat.HWND_TOPMOST, 0, 0, 0, 0,
                    Nat.SWP_NOMOVE | Nat.SWP_NOSIZE | Nat.SWP_NOACTIVATE | 0x0200 | 0x0400);
                _lastTopmostApply = now;
            }
            catch (Exception ex) { Log.W("置顶失败：" + ex.Message); }
        }

        /// <summary>
        /// 兼容 XG Flow / 第三方壳层的窗口动效：对方偶尔会给 LDD 的窗口加
        /// WS_EX_LAYERED 或摘掉 topmost，动画没收尾时岛就会看不见。这里用
        /// 100ms 的轻量守卫把样式和置顶状态拉回来，不参与任何动画绘制。
        /// </summary>
        private bool IsCoveredByTopmost(Rectangle vis)
        {
            if (vis.Width <= 2 || vis.Height <= 2) return false;
            IntPtr h = Nat.GetTopWindow(IntPtr.Zero);
            int guard = 0;
            while (h != IntPtr.Zero && h != Handle && guard++ < 256)
            {
                if (Nat.IsWindowVisible(h))
                {
                    int ex = Nat.GetWindowLong(h, Nat.GWL_EXSTYLE);
                    if ((ex & Nat.WS_EX_TOPMOST) != 0)
                    {
                        var wr = new Nat.RECT();
                        if (Nat.GetWindowRect(h, out wr))
                        {
                            int ww = wr.Right - wr.Left, hh = wr.Bottom - wr.Top;
                            if (ww > 20 && hh > 20 &&
                                wr.Left < vis.Right && wr.Right > vis.Left &&
                                wr.Top < vis.Bottom && wr.Bottom > vis.Top)
                                return true;
                        }
                    }
                }
                h = Nat.GetWindow(h, Nat.GW_HWNDNEXT);
            }
            return false;
        }

        private void GuardTick(object s, EventArgs e)
        {
            if (!IsHandleCreated || _hidden || _fseActive) return;
            if (!CFG.C.XgFlowCompat) return;
            // 右键菜单开着时暂停置顶重排，否则 SetWindowPos 会把菜单顶掉。
            if (_menuOpen) return;
            long now = Environment.TickCount64;
            try
            {
                // DWM 重启不一定给窗口发 WM_DWMCOMPOSITIONCHANGED（远程桌面/
                // 虚拟显示适配器切换时尤其安静）。用 DWM 窗口进程号做 1s
                // 低频探针，进程号变了就整面重提，避免合成器保留旧快照。
                if (now - _lastDwmCheck >= 1000)
                {
                    _lastDwmCheck = now;
                    uint pid = Nat.DwmProcessId();
                    if (pid != 0 && _lastDwmPid != 0 && pid != _lastDwmPid)
                        RestoreLayerAfterComposition("dwm-pid " + _lastDwmPid + "->" + pid);
                    _lastDwmPid = pid;
                }

                // 运行时对账排除名单：XG Flow 重启/重写配置后不会再把岛交给
                // 全局窗口动效；本函数内部有 2.5s 磁盘节流。
                XgFlowCompat.EnsureExcluded();

                // 配置变化才重建卡面，避免每 100ms 查文件把磁盘/UI 线程拖慢。
                // 只有完全静止时重建；动画中沿用旧材质，等落位后再换，绝不在
                // 过渡帧里清缓存造成闪白。
                var xg = XgFlowCompat.Link;
                if (xg.Stamp != _lastXgLinkStamp)
                {
                    _lastXgLinkStamp = xg.Stamp;
                    if (!_animRunning && !_growing && !_morph && !_pressActive)
                    {
                        ClearVisualCaches();
                        if (IsHandleCreated && Visible) RenderLayer(VisualRect());
                    }
                }

                // 全屏 sink / 其他 XG 置顶层压住岛时，只在指针真的落在岛可见
                // 区域才抬回队首，不抢焦点。之前真实鼠标会点到 XG Flow 的
                // 全屏测试窗，正是这条守卫要解决的场景。
                if (now - _lastXgHitGuard >= 120)
                {
                    _lastXgHitGuard = now;
                    if (XgFlowCompat.ShouldReassertZOrder(Handle, VisualRect(), false) &&
                        now - _lastTopmostApply >= 600)
                        EnsureTopmost(true);
                }

                // XG SYSTEM ENGINE / 任务管理器这类同样带 TOPMOST 的窗口，
                // 不一定能通过 WindowFromPoint 发现（它们常设成鼠标穿透，
                // 但视觉上仍压在岛上）。直接沿 z-order 检查有没有 TOPMOST
                // 窗口盖住岛的可视矩形；有就抬回队首，400ms 节流，避免
                // 每次轮询都搬 DWM 队列。
                if (now - _lastCoverGuard >= 120)
                {
                    _lastCoverGuard = now;
                    if (now - _lastTopmostApply >= 400 && IsCoveredByTopmost(VisualRect()))
                        EnsureTopmost(true);
                }

                // 展开/动画时 XG Flow 等壳层可能把 LDD 重新压到它下面；只检查
                // WS_EX_TOPMOST 样式不够，样式还在但 z-order 已经在下面。
                // 统一时钟每 100ms 调一次这里，样式没丢就不重排。
                int ex = Nat.GetWindowLong(Handle, Nat.GWL_EXSTYLE);
                bool changed = false;

                // 分层窗口的几何必须等于当前画布：XG Flow / XG Work 等壳层的
                // 全局窗口动效可能把窗口改高、改窄或挪位，窗口一旦和 DIB
                // 尺寸不一致，UpdateLayeredWindow 就会 87，屏幕停在旧帧。
                // 这里每 100ms 只在真的不一致时拉回，静止时零开销。
                if (_layerMode && _layerWinRect.Width > 0 && _layerWinRect.Height > 0)
                {
                    var wr = new Nat.RECT();
                    if (Nat.GetWindowRect(Handle, out wr))
                    {
                        if (wr.Left != _layerWinRect.Left || wr.Top != _layerWinRect.Top ||
                            wr.Right - wr.Left != _layerWinRect.Width ||
                            wr.Bottom - wr.Top != _layerWinRect.Height)
                        {
                            Nat.SetWindowPos(Handle, IntPtr.Zero,
                                _layerWinRect.Left, _layerWinRect.Top,
                                _layerWinRect.Width, _layerWinRect.Height,
                                Nat.SWP_NOZORDER | Nat.SWP_NOACTIVATE);
                            changed = true;
                        }
                    }
                }

                if ((ex & Nat.WS_EX_TOPMOST) == 0)
                {
                    Nat.SetWindowLong(Handle, Nat.GWL_EXSTYLE, ex | Nat.WS_EX_TOPMOST);
                    changed = true;
                }
                if (_layerMode && (ex & 0x00080000) == 0)
                {
                    Nat.SetLayered(Handle, true);
                    Nat.ClearRegion(Handle);
                    RenderLayer(VisualRect());
                    changed = true;
                }
                if (changed)
                {
                    Nat.ClearRegion(Handle);
                    RenderLayer(VisualRect());
                }
                // 即使 topmost 样式还在，也要周期性重新插到 topmost 队首：
                // 否则 CapCut/其他同样置顶的窗口后激活时会压住常驻岛，
                // 用户就只看到上面一截黑、下面一片白。但绝不能每 100ms 都
                // SetWindowPos：DWM 每秒重排 10 次，动画会明显一卡一卡。
                if (changed || now - _lastTopmostApply >= 2500)
                {
                    Nat.SetWindowPos(Handle, Nat.HWND_TOPMOST, 0, 0, 0, 0,
                        Nat.SWP_NOMOVE | Nat.SWP_NOSIZE | Nat.SWP_NOACTIVATE | 0x0200 | 0x0400);
                    _lastTopmostApply = now;
                }
            }
            catch { }
        }

        private void CleanupExpiredNotify(long now)
        {
            if (_notify == null || now - _notifyAt < 15000) return;
            _notify = null;
            _notifyOldCount = 0;
            // 先收掉“另有 N 条消息”的计数行，避免主通知过期后被当成主内容提上来。
            while (_extras.Contains(Kind.NotifyMore)) _extras.Remove(Kind.NotifyMore);
            if (_kind == Kind.Notify) DismissContent(Kind.Notify, "消息已过时");
            else if (_extras.Contains(Kind.Notify)) RemoveExtra(Kind.Notify);
        }

        // ui195：AI 实时计时。AiWatch 只给锚点（客户端进行中秒数或本地起点），岛体按单调时钟每帧现算秒数，
// 避免 900ms 轮询节拍造成的跳秒/滞后；客户端有计时时直接跟客户端显示。
        private static string LiveStepText(AiItem ai, long now)
        {
            if (ai == null) return "";
            string s = (ai.StepText ?? "").Trim();
            if (!ai.ElapsedLive || ai.ElapsedAnchorSec < 0) return s;
            double cur = ai.ElapsedAnchorSec + Math.Max(0, now - ai.ElapsedAnchorMonoMs) / 1000.0;
            int sec = Math.Max(0, (int)Math.Floor(cur + 0.0001));
            string suffix = ai.ElapsedEnglish ? (" · " + sec + "s") : (" · " + sec + " 秒");
            return (s + suffix).Trim();
        }

        private static string FmtElapsedSec(int sec)
        {
            if (sec < 0) return "";
            if (sec < 60) return sec + " 秒";
            if (sec < 3600) return (sec / 60) + " 分 " + (sec % 60).ToString("00") + " 秒";
            return (sec / 3600) + " 小时 " + ((sec % 3600) / 60).ToString("00") + " 分";
        }

        private static int ElapsedSecNow(AiItem a)
        {
            if (a == null) return -1;
            if (a.ElapsedLive && a.ElapsedAnchorSec >= 0)
                return Math.Max(0, (int)Math.Floor(a.ElapsedAnchorSec + Math.Max(0, Environment.TickCount64 - a.ElapsedAnchorMonoMs) / 1000.0 + 0.0001));
            return a.FinalElapsedSec;
        }

        private static string FinalElapsedSuffix(AiItem ai)
        {
            if (ai == null || ai.FinalElapsedSec < 0) return "";
            return " · 用时 " + FmtElapsedSec(ai.FinalElapsedSec);
        }

        // ui180：working 幂等签名——状态、任务、步骤、进度、任务清单完全相同视为同一帧心跳。
        private static string AiSignature(AiItem ai)
        {
            var sb = new StringBuilder(96);
            sb.Append(ai.State ?? "").Append('|').Append(ai.Task ?? "").Append('|').Append(ai.StepText ?? "").Append('|').Append(ai.Phase ?? "")
              .Append('|').Append(ai.Progress).Append('|').Append(ai.StepIndex).Append('|').Append(ai.StepTotal);
            // ui195：计时锚点/最终用时进入签名，避免客户端计时每秒更新被幂等心跳吞掉。
            if (ai.ElapsedLive || ai.FinalElapsedSec >= 0)
                sb.Append("|e|").Append(ai.ElapsedLive ? '1' : '0').Append('|')
                  .Append(ai.ElapsedAnchorSec.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)).Append('|')
                  .Append(ai.ElapsedAnchorMonoMs).Append('|').Append(ai.ElapsedFromApp ? '1' : '0')
                  .Append('|').Append(ai.FinalElapsedSec).Append('|').Append(ai.ElapsedEnglish ? '1' : '0');
            // ui183：导出模式多出的字段也要进签名，否则 Detail/EtaSec 变化会被幂等心跳吞掉。
            if (ai.IsExport)
                sb.Append("|x|").Append(ai.Media ?? "").Append('|').Append(ai.Detail ?? "").Append('|').Append(ai.EtaSec);
            if (ai.Tasks != null)
            {
                for (int i = 0; i < ai.Tasks.Count; i++)
                {
                    var t = ai.Tasks[i];
                    if (t == null) continue;
                    sb.Append('|').Append(t.Name ?? "").Append('~').Append(t.Step ?? "").Append('~').Append(t.Progress).Append('~').Append(t.Done ? '1' : '0');
                }
            }
            return sb.ToString();
        }

        // ui180：预留插件通道的心跳超时兜底——发送方（如 XG Work 的 AI 插件）崩溃后不会让工作卡永久转圈。
        private void CheckAiStale(long now)
        {
            if (!Visible || _hidden) return;
            if (_ai == null || _aiTtlMs <= 0 || !_ai.Working) return;
            if (now - _aiStart <= _aiTtlMs) return;
            Log.W("AI 进度心跳超时：" + _ai.App + " 超过 " + _aiTtlMs + "ms 未上报，自动收起工作卡");
            _aiTtlMs = 0;
            _ai.State = "idle";
            _ai.Task = "";
            _ai.StepText = "";
            _ai.Progress = -1;
            _aiSig = "";
            _aiStart = now;
            if (_ai.Foreground) { InvalidateIsland(); return; }
            if (_kind == Kind.Ai) DismissContent(Kind.Ai, "AI 心跳超时");
            else if (_extras.Contains(Kind.Ai)) RemoveExtra(Kind.Ai);
            else InvalidateIsland();
        }

        // ui180：联调/诊断——IPC 命令 ai-state 返回岛当前持有的 AI 进度卡状态（JSON）。
        internal string AiStateJson()
        {
            var a = _ai;
            var tasks = new List<object>();
            if (a != null && a.Tasks != null)
            {
                for (int i = 0; i < a.Tasks.Count; i++)
                {
                    var t = a.Tasks[i];
                    if (t == null) continue;
                    tasks.Add(new { name = t.Name ?? "", step = t.Step ?? "", progress = t.Progress, done = t.Done });
                }
            }
            var o = new
            {
                app = a?.App ?? "",
                state = a?.State ?? "",
                working = a != null && a.Working,
                done = a != null && a.Done,
                failed = a != null && a.Failed,
                foreground = a != null && a.Foreground,
                task = a?.Task ?? "",
                stepText = a?.StepText ?? "",
                phase = a?.Phase ?? "",
                progress = a?.Progress ?? -1,
                stepIndex = a?.StepIndex ?? 0,
                stepTotal = a?.StepTotal ?? 0,
                tasks = tasks,
                ttlMs = _aiTtlMs,
                hasIcon = a != null && a.Icon != null,
                mode = a?.Mode ?? "",
                export = a != null && a.IsExport,
                media = a?.Media ?? "",
                detail = a?.Detail ?? "",
                etaSec = a?.EtaSec ?? -1,
                elapsedSec = ElapsedSecNow(a),
                elapsedLive = a != null && a.ElapsedLive,
                elapsedFromApp = a != null && a.ElapsedFromApp,
                finalElapsedSec = a?.FinalElapsedSec ?? -1,
                kind = _kind.ToString(),
                extras = _extras.ConvertAll(x => x.ToString())
            };
            return System.Text.Json.JsonSerializer.Serialize(o, new System.Text.Json.JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
        }

        // ui196：调试/验收口。返回岛当前持有的设备卡状态（仅真实字段，不含任何伪造电量/进度）。
        internal string DeviceStateJson()
        {
            var d = _device;
            long now = Environment.TickCount64;
            var vr = VisualRectSafe();
            var o = new
            {
                hasDevice = d != null,
                id = d?.Id ?? "",
                name = d?.Name ?? "",
                detail = d?.Detail ?? "",
                category = d?.Category ?? "",
                glyph = d?.Glyph ?? "",
                transport = d?.Transport ?? "",
                action = d?.Action ?? "",
                connected = d != null && d.Connected,
                eventKind = d?.EventKind ?? "",
                battery = d?.Battery ?? -1,
                lowBattery = d != null && d.LowBattery,
                aggregate = d != null && d.Aggregate,
                count = d?.Count ?? 0,
                glyphs = d?.Glyphs ?? new List<string>(),
                names = d?.Names ?? new List<string>(),
                test = d != null && d.Test,
                @virtual = d != null && d.Virtual,
                seq = d?.Seq ?? 0,
                bornMonoMs = _deviceAt,
                ageMs = _deviceAt > 0 ? Math.Max(0, now - _deviceAt) : -1,
                holdMs = _deviceHoldMs,
                active = DeviceActive(now),
                kind = _kind.ToString(),
                extras = _extras.ConvertAll(x => x.ToString()),
                rect = new { x = vr.X, y = vr.Y, w = vr.Width, h = vr.Height },
                notch = CFG.C.Mode == IslandMode.Notch,
                mode = CFG.C.Mode.ToString()
            };
            return System.Text.Json.JsonSerializer.Serialize(o, new System.Text.Json.JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
        }

        private Rectangle VisualRectSafe()
        {
            try { return CurrentVisualRect(); } catch { return Rectangle.Empty; }
        }

        internal void HideDeviceCard()
        {
            _device = null;
            if (_kind == Kind.Device)
            {
                if (_extras.Count > 0)
                {
                    Kind next = _extras[0];
                    _extras.RemoveAt(0);
                    Show(next, 6000);
                }
                else Collapse();
            }
            else if (_extras.Contains(Kind.Device)) RemoveExtra(Kind.Device);
            else InvalidateIsland();
        }

        // 持续动效：只在没有形变动画时补帧，按面板类型给帧率，避免静止也满帧空转
        private void FxTick(object s, EventArgs e)
        {
            if (!Visible || _hidden) return;
            long fxNow = Environment.TickCount64;
            CleanupExpiredNotify(fxNow);
            // 演示媒体只用于验证 UI，不能像真实 SMTC 会话一样常驻。
            // 6 秒内没有收到真实 media 更新就自动收掉，避免“没放音乐却一直有音波”。
            if (_demoMediaAt > 0 && fxNow - _demoMediaAt > 6000)
            {
                _demoMediaAt = 0;
                _media = null;
                if (_kind == Kind.Media) DismissContent(Kind.Media, "演示媒体结束");
                else if (_extras.Contains(Kind.Media)) RemoveExtra(Kind.Media);
                else InvalidateIsland();
            }
            // ui205：紧凑胶囊任务数变化（开始/结束/手动收回）时，常驻态只做横向伸缩。
            if (_kind == Kind.Idle && CFG.C.Mode != IslandMode.Notch && !_morph && !_growing && !_motion)
            {
                string csig = CompactLayoutSig();
                if (_idleLayoutSig.Length == 0) _idleLayoutSig = csig;
                else if (csig != _idleLayoutSig)
                {
                    _idleLayoutSig = csig;
                    RefreshIdleLayout();
                    return;
                }
            }
            // 由动画时钟负责重绘时不要重复 Invalidate；动态卡统一按
            // 60fps 预算给 12ms 间隔，Idle 无内容才退到 120ms 静态守卫。
            if (_animRunning) return;
            // ui209：双卡态里音乐暂停时整组是静态的，退到 120ms 静态守卫，避免 85fps 空烧两张完整卡。
            bool dualStatic = IsDualNow && (_media == null || !_media.Playing);
            int iv;
            switch (_kind)
            {
                case Kind.Idle:
                    // 无内容时常驻态是纯静态材质，不再为引导球/时钟做补帧；
                    // 只有右侧徽标或媒体动态存在时才保留 12ms 动态节拍。
                    bool idleActive = ActiveContentKinds().Count > 0 || CompactItems().Count > 0;
                    iv = idleActive ? 12 : 120;
                    break;
                case Kind.Media:
                case Kind.Game:
                case Kind.Perf:
                case Kind.Launch:
                case Kind.Ai: iv = dualStatic ? 120 : 12; break;
                default: iv = dualStatic ? 120 : 12; break;
            }
            _fxInterval = iv;
            // 12ms 这一档必须配合 1ms 系统定时器精度，否则 WinForms Timer
            // 仍按 15.6ms 节拍触发，叠加 3–4ms 绘制又掉回 50fps。
            if (!_hidden && !_slideOut) SetHighResolution(iv <= 20);
            if (_layerMode) RenderLayer(VisualRect());
            else InvalidateIsland();
        }

        // ---------- menu ----------
        private void BuildMenu()
        {
            _menu = new ContextMenuStrip();
            _menu.ShowImageMargin = false;
            _menu.ShowCheckMargin = false;
            _menu.Closed += (s, e) =>
            {
                _menuOpen = false;
                if (_kind != Kind.Idle && !_hover && _showHold > 0) StartHold(_showHold);
            };
            _menu.Items.Add("设置", null, (a, b) => BeginInvoke(new Action(UI.OpenSettings)));
            _menu.Items.Add("打开调试窗口", null, (a, b) => BeginInvoke(new Action(UI.OpenDebug)));
            var xboxExit = new ToolStripMenuItem("退出 Xbox 模式并显示 LDD（Win+F11）", null,
                (a, b) => { Log.I("托盘：请求退出 Xbox 模式"); XboxMode.RequestExit(); });
            xboxExit.Visible = XboxMode.IsActive;
            _menu.Opening += (s, e) => { xboxExit.Visible = XboxMode.IsActive; };
            _menu.Items.Add(xboxExit);
            _menu.Items.Add("隐藏", null, (a, b) => { HideIsland(); });
            _menu.Items.Add("重启", null, (a, b) => { App.Restart(); });
            _menu.Items.Add("退出", null, (a, b) => { App.Quit(); });
        }

        // ---------- bus ----------
        private void OnBus(string kind, object payload)
        {
            if (!IsHandleCreated) return;
            // 高频的频谱/性能只保留最新一帧，避免刷新率高于 UI 帧率时消息堆积；
            // 通知/媒体/游戏等状态事件仍按顺序排队，不能丢。
            if (kind == "spectrum" || kind == "perf")
            {
                _busLatest[kind] = payload;
            }
            else
            {
                _busQueue.Enqueue((kind, payload));
            }
            ScheduleBusDrain();
        }

        private void ScheduleBusDrain()
        {
            if (Interlocked.CompareExchange(ref _busDrainScheduled, 1, 0) != 0) return;
            try
            {
                BeginInvoke(new Action(DrainBus));
            }
            catch
            {
                Interlocked.Exchange(ref _busDrainScheduled, 0);
            }
        }

        private void DrainBus()
        {
            try
            {
                if (!IsHandleCreated) return;
                object payload;
                if (_busLatest.TryRemove("spectrum", out payload)) SafeHandleBus("spectrum", payload);
                if (_busLatest.TryRemove("perf", out payload)) SafeHandleBus("perf", payload);

                // 一次消息只处理有限条，连续事件下一轮继续，避免长时间占住 UI 线程。
                int budget = 48;
                while (budget-- > 0 && _busQueue.TryDequeue(out var evt))
                    SafeHandleBus(evt.Kind, evt.Payload);
            }
            finally
            {
                Interlocked.Exchange(ref _busDrainScheduled, 0);
                if (!_busQueue.IsEmpty || !_busLatest.IsEmpty) ScheduleBusDrain();
            }
        }

        private void SafeHandleBus(string kind, object payload)
        {
            try { HandleBus(kind, payload); }
            catch (Exception ex) { Log.E("岛处理事件失败 " + kind + "：" + ex.Message); }
        }

        private void HandleBus(string kind, object payload)
        {
            switch (kind)
            {
                case "notify":
                    if (!CFG.C.NotifyOn) return;
                {
                    long nnow = Environment.TickCount64;
                    bool oldActive = _notify != null && nnow - _notifyAt < 15000;
                    // 多条消息连续弹出时，最新一条占主面板，旧消息收成一条计数行，
                    // 不直接丢内容；计数行和主面板仍在同一块壳里。
                    if (oldActive) _notifyOldCount = Math.Min(3, _notifyOldCount + 1);
                    else _notifyOldCount = 0;
                    _notify = (NotifyItem)payload;
                    _notifyAt = nnow;
                    bool compactN = CompactPolicyFor(Kind.Notify);
                    // 手机“已连接”是握手事件，不降级成副卡：即使用户正在游戏/媒体/
                    // 清理，也把这张品牌握手卡提到主位，保证连接瞬间一定能看到。
                    if (_notify.PhoneConnect && _kind != Kind.Notify && _kind != Kind.Volume)
                    {
                        Show(Kind.Notify, CFG.C.ExpandHoldMs);
                        break;
                    }
                    // ui205：仅胶囊/免打扰策略下，新消息只在常驻胶囊右端显示消息图标+计数，不自动展开。
                    if (compactN && _kind != Kind.Notify)
                    {
                        if (_kind == Kind.Idle) RefreshIdleLayout();
                        else InvalidateIsland();
                        break;
                    }
                    if (_kind == Kind.Idle)
                    {
                        Show(Kind.Notify, CFG.C.ExpandHoldMs);
                        if (oldActive) AddExtra(Kind.NotifyMore, CFG.C.ExpandHoldMs);
                    }
                    else if (_kind != Kind.Notify)
                    {
                        AddExtra(Kind.Notify, CFG.C.ExpandHoldMs);
                        if (oldActive) AddExtra(Kind.NotifyMore, CFG.C.ExpandHoldMs);
                    }
                    else
                    {
                        _showStart = nnow;
                        _showHold = Math.Max(600, CFG.C.ExpandHoldMs);
                        if (oldActive) AddExtra(Kind.NotifyMore, CFG.C.ExpandHoldMs);
                        else InvalidateIsland();
                    }
                    break;
                }
                case "volume":
                    if (!CFG.C.VolumeWidget) return;
                    _volume = (int)payload;
                    _volAnim.Set(Math.Max(0, Math.Min(100, _volume)));
                    Show(Kind.Volume, 1800);
                    break;
                case "media":
                {
                    bool wasPlaying = _media != null && _media.Playing;
                    var media = payload as MediaItem;
                    bool sameTrackState = _media != null && media != null &&
                        string.Equals(_media.Title ?? "", media.Title ?? "", StringComparison.Ordinal) &&
                        string.Equals(_media.Artist ?? "", media.Artist ?? "", StringComparison.Ordinal) &&
                        _media.Playing == media.Playing;
                    // IPC 的“演示曲目”不是真实媒体会话，必须有自己的寿命；
                    // 否则用户没有播放音乐时，岛会一直挂着这张媒体卡和音波图标。
                    _demoMediaAt = media != null && media.Artist == "IPC" && media.Title == "演示曲目"
                        ? Environment.TickCount64 : 0;

                    // 暂停不是停止：保留当前曲目和面板，用户还能点播放键恢复。
                    // 只有会话真正结束（Title 为空）才清掉媒体对象。
                    bool hasTrack = media != null && !string.IsNullOrWhiteSpace(media.Title);
                    if (!hasTrack)
                    {
                        _media = null;
                        _manualCompactMedia = false;
                        if (_kind == Kind.Media) DismissContent(Kind.Media, "音乐已停止");
                        else if (_extras.Contains(Kind.Media)) RemoveExtra(Kind.Media);
                        else if (_kind == Kind.Idle) RefreshIdleLayout();
                        else InvalidateIsland();
                        break;
                    }

                    // 换了曲目：之前“手动收起不再展开”的记忆作废，新歌按正常策略来。
                    if (_manualCompactMedia && _media != null &&
                        !string.Equals(_media.Title ?? "", media.Title ?? "", StringComparison.Ordinal))
                        _manualCompactMedia = false;
                    _media = media;
                    _mediaAt = Environment.TickCount64;
                    bool compactM = CompactPolicyFor(Kind.Media) || IsManualCompact(Kind.Media);

                    if (_kind == Kind.Media)
                    {
                        // 暂停时不再让面板自动计时消失，保留“已暂停”状态；
                        // 用户点播放键或点常驻媒体徽标都能回来。
                        // ui213：同一首歌/同一播放状态的 500ms 例行刷新不能重置停留计时，
                        // 否则媒体卡会永远不自动收起。
                        if (!sameTrackState) _showStart = Environment.TickCount64;
                        if (!media.Playing) _showHold = 0;
                        InvalidateIsland();
                    }
                    else if (media.Playing && CFG.C.MusicAutoExpand && _kind == Kind.Idle && !wasPlaying)
                    {
                        if (compactM) { RefreshIdleLayout(); }
                        else Show(Kind.Media, 5000);
                    }
                    else if (_kind != Kind.Idle)
                    {
                        // ui213：媒体已经是副卡时只刷新画面，不重复 AddExtra（那会重置主卡停留计时）。
                        if (!compactM && !_extras.Contains(Kind.Media)) AddExtra(Kind.Media, 5000);
                        else InvalidateIsland();
                    }
                    else
                    {
                        RefreshIdleLayout(); // 暂停态/仅胶囊态在常驻胶囊里显示媒体图标，点开即可展开
                    }
                    break;
                }
                case "spectrum":
                    _bands = (float[])payload;
                    // ui208：展开媒体主卡/媒体副卡（如传送门+音乐双卡），以及常驻紧凑胶囊里媒体正在播放时，
                    // 实时频谱都要驱动重绘。紧凑态 _kind 是 Idle，之前漏了这一支，导致胶囊右侧柱子画了一次就冻结。
                    if (CFG.C.SpectrumOn && (_kind == Kind.Media || _extras.Contains(Kind.Media)
                        || (_kind == Kind.Idle && _media != null && _media.Playing)))
                        InvalidateIsland();
                    break;
                case "game":
                    if (!CFG.C.GameWidget) return;
                    _game = (GameItem)payload;
                    if (_game != null && _game.FpsReady && _game.Fps >= 0) _fpsAnim.Set(_game.Fps);
                    // FPS 每秒刷新一次，绝不能再把游戏卡当成“新事件”展开。
                    // 旧逻辑在 Idle 时 Show(Game,0) 会反复把刚收回（尤其隐藏模式
                    // 正在滑出）的岛重新顶出来，而且 hold=0 永远不自动收起。
                    // 这里只刷新数据/常驻徽标；用户点徽标时再按 ExpandHoldMs 展开。
                    if (_kind == Kind.Game || _kind == Kind.Launch) { Kick(); InvalidateIsland(); }
                    else if (_extras.Contains(Kind.Game)) InvalidateIsland();
                    else InvalidateIsland();
                    break;
                case "launch":
                    if (!CFG.C.GameWidget) return;
                    _game = (GameItem)payload;
                    _launchStart = Environment.TickCount64;
                    if (_kind == Kind.Idle || _kind == Kind.Game || _kind == Kind.Launch) Show(Kind.Launch, 1600);
                    else AddExtra(Kind.Launch, 1600);
                    break;
                case "clean-start":
                    Log.I("岛收到 clean-start：kind=" + _kind);
                    _clean = payload as CleanStat ?? new CleanStat { Note = "正在扫描后台进程" };
                    _cleanStart = Environment.TickCount64;
                    if (_kind != Kind.Notify && _kind != Kind.Volume) Show(Kind.Clean, 6000);
                    break;
                case "ai":
                {
                    var ai = payload as AiItem;
                    if (ai == null) return;

                    if (ai.Leaving)
                    {
                        Log.I("岛收到 AI 离开前台：" + ai.App);
                        if (_ai != null && string.Equals(_ai.App, ai.App, StringComparison.OrdinalIgnoreCase))
                        {
                            _ai.Foreground = false;
                            if (!_ai.Working && !_ai.Done && !_ai.Failed)
                            {
                                if (_kind == Kind.Ai) DismissContent(Kind.Ai, "AI 离开前台");
                                else if (_extras.Contains(Kind.Ai)) RemoveExtra(Kind.Ai);
                                else InvalidateIsland();
                            }
                            else if (_kind == Kind.Ai) InvalidateIsland();
                        }
                        break;
                    }

                    bool sameAi = _ai != null && string.Equals(_ai.App, ai.App, StringComparison.OrdinalIgnoreCase);
                    // 前台使用事件是“轻状态”，不能覆盖桥接正在上报的 working 任务；
                    // 反过来桥接的 idle 事件也不能把前台常驻标记抹掉。
                    if (sameAi && ai.Foreground && !ai.Working && !ai.Done && !ai.Failed && _ai.Working)
                    {
                        ai.State = _ai.State;
                        ai.Task = _ai.Task;
                        ai.StepText = _ai.StepText;
                        ai.Phase = _ai.Phase;
                        ai.Progress = _ai.Progress;
                        ai.StepIndex = _ai.StepIndex;
                        ai.StepTotal = _ai.StepTotal;
                        ai.Tasks = _ai.Tasks;
                        ai.TtlMs = _aiTtlMs;
                        ai.IconPath = _ai.IconPath;
                        // ui183：导出模式字段一并继承，避免前台轻状态把导出卡打回普通 AI 卡。
                        ai.Mode = _ai.Mode;
                        ai.Media = _ai.Media;
                        ai.Detail = _ai.Detail;
                        ai.EtaSec = _ai.EtaSec;
                        // ui195：计时锚点一并继承，避免前台轻状态把实时秒数打断。
                        ai.ElapsedAnchorSec = _ai.ElapsedAnchorSec;
                        ai.ElapsedAnchorMonoMs = _ai.ElapsedAnchorMonoMs;
                        ai.ElapsedLive = _ai.ElapsedLive;
                        ai.ElapsedFromApp = _ai.ElapsedFromApp;
                        ai.ElapsedEnglish = _ai.ElapsedEnglish;
                        ai.FinalElapsedSec = _ai.FinalElapsedSec;
                    }
                    if (sameAi && !ai.Foreground && !ai.Working && !ai.Done && !ai.Failed && _ai.Foreground)
                        ai.Foreground = true;
                    // ui188：AiWatch 自动探测（Mode=live）在同一前台 AI 上开始/更新/收尾任务时，保留原先的 Foreground 标记，
                    // 否则任务卡一覆盖就把“前台常驻”抹掉，完成后不会回到常驻使用卡。
                    if (sameAi && _ai.Foreground && !ai.Foreground && !ai.Leaving)
                        ai.Foreground = true;

                    // ui195：插件显式上报（XG Work 等非 live 来源）正在工作时，AiWatch 自动探测不抢写卡片，
                    // 避免自动识别覆盖插件自身更精确的阶段/进度。
                    if (ai.IsLive && _ai != null && !_ai.IsLive && _ai.Working && (ai.Working || ai.Done || ai.Failed))
                    {
                        Log.I("岛忽略自动探测（保留插件显式进度）：" + ai.App);
                        break;
                    }

                    // ui180：静默握手（如 XG Work 的 AI 插件加载时）只记录“已连接”，不弹卡、不打断当前界面。
                    if (ai.Silent)
                    {
                        if (!sameAi || (!_ai.Working && !_ai.Done && !_ai.Failed))
                        {
                            if (_ai != null && _ai.Icon != null && !ReferenceEquals(_ai.Icon, ai.Icon)) { try { _ai.Icon.Dispose(); } catch { } }
                            _ai = ai;
                            _aiStart = Environment.TickCount64;
                            _aiTtlMs = 0;
                            _aiSig = "";
                            _aiIconKey = "";
                        }
                        Log.I("岛收到 AI 静默握手：" + ai.App + " / " + ai.State);
                        if (_kind == Kind.Idle) InvalidateIsland();
                        break;
                    }

                    // ui181：其它 AI 软件（豆包等）的“前台使用”轻状态，不能顶掉正在进行的任务卡——
                    // XG Work 正在 working，或 done/error 还在 9 秒停留里时，用户切一下窗口进度就没了。
                    // 等本任务收尾后，前台状态再照常生效。
                    bool keepTaskCardOnForeground = _ai != null &&
                        (_ai.Working || ((_ai.Done || _ai.Failed) && _holdDeadline > 0));
                    if (!sameAi && ai.Foreground && !ai.Working && !ai.Done && !ai.Failed && keepTaskCardOnForeground)
                    {
                        Log.I("岛忽略前台轻状态（保留进行中的任务卡）：" + ai.App);
                        break;
                    }

                    // ui180：working 心跳幂等——内容完全相同的重复上报只刷新时间戳，不重排界面、不重置动画。
                    string aiSig = null;
                    if (ai.Working)
                    {
                        aiSig = AiSignature(ai);
                        if (sameAi && _ai != null && _ai.Working && aiSig == _aiSig && _aiTtlMs == ai.TtlMs)
                        {
                            _aiStart = Environment.TickCount64;
                            if (ai.Foreground) _ai.Foreground = true;
                            break;
                        }
                    }

                    // ui180：图标按 显式 iconPath > 应用名解析 取；同应用同来源沿用旧图标，换应用绝不拿错上一家的图标。
                    if (ai.Icon == null)
                    {
                        string ip = (ai.IconPath ?? "").Trim();
                        string iconKey = ip.Length > 0 ? "p:" + ip.ToLowerInvariant() : "a:" + (ai.App ?? "").Trim().ToLowerInvariant();
                        if (sameAi && _ai != null && _ai.Icon != null && iconKey == _aiIconKey)
                        {
                            ai.Icon = _ai.Icon;
                        }
                        else
                        {
                            if (_ai != null && _ai.Icon != null) { try { _ai.Icon.Dispose(); } catch { } _ai.Icon = null; }
                            ai.Icon = AiLaunchHub.LoadIcon(ai.App, ip);
                            _aiIconKey = ai.Icon != null ? iconKey : "";
                        }
                    }
                    else
                    {
                        if (_ai != null && _ai.Icon != null && !ReferenceEquals(ai.Icon, _ai.Icon)) { try { _ai.Icon.Dispose(); } catch { } }
                        _aiIconKey = "bmp:" + (ai.App ?? "").Trim().ToLowerInvariant();
                    }
                    bool aiLogImportant = !sameAi || _ai == null || _ai.State != ai.State || _ai.Phase != ai.Phase || _ai.Task != ai.Task || !ai.Working;
                    // ui205：任务结束或换成了另一个任务时，作废“手动收起...”的记忆。
                    if (_manualCompactAi && (!ai.Working || _ai == null
                        || !string.Equals(_ai.App ?? "", ai.App ?? "", StringComparison.OrdinalIgnoreCase)
                        || (_manualCompactAiTask.Length > 0 && (ai.Task ?? "").Length > 0 && _manualCompactAiTask != ai.Task)))
                        _manualCompactAi = false;
                    _ai = ai;
                    _aiStart = Environment.TickCount64;
                    _aiTtlMs = Math.Max(0, ai.TtlMs);
                    _aiSig = aiSig ?? AiSignature(ai);
                    int aiTarget = ai.Progress;
                    if (aiTarget < 0 && ai.Tasks != null && ai.Tasks.Count > 0)
                    {
                        int doneN = 0;
                        for (int i = 0; i < ai.Tasks.Count; i++) if (ai.Tasks[i].Done) doneN++;
                        aiTarget = (int)Math.Round(doneN * 100.0 / ai.Tasks.Count);
                    }
                    _aiProgAnim.Set(Math.Max(0, Math.Min(100, aiTarget)));
                    if (aiLogImportant) Log.I("岛收到 AI 状态：" + ai.App + " / " + ai.State + " / " + ai.Task + " / 进度 " + ai.Progress);
                    bool compactAiPolicy = CompactPolicyFor(Kind.Ai);
                    bool compactAi = compactAiPolicy || IsManualCompact(Kind.Ai);
                    if (ai.Foreground)
                    {
                        // 前台只是“轻状态”：AI 软件开着不等于有任务。这里不再
                        // 因为前台事件就自动展开整张 AI 卡，否则豆包只要在前台，
                        // 常驻胶囊就永远顶着一张展开面板，既不是纯空白，也让
                        // 用户看到“怎么老是往下展开”。真正有任务（Working）
                        // 或刚完成（Done）时仍然照常展开。
                        if (_kind == Kind.Ai) { StopHold(); _showHold = 0; Kick(); if (compactAi) InvalidateIsland(); }
                        else if (ai.Working && compactAi)
                        {
                            // ui205：仅胶囊/免打扰/手动收起 → 只在常驻胶囊两端显示运行图标。
                            if (_kind == Kind.Idle) RefreshIdleLayout(); else InvalidateIsland();
                        }
                        else if (ai.Working) Show(Kind.Ai, 0);
                        else if (ai.Done || ai.Failed)
                        {
                            if (compactAiPolicy)
                            {
                                if (_kind == Kind.Idle) RefreshIdleLayout(); else InvalidateIsland();
                            }
                            else Show(Kind.Ai, 9000);
                        }
                        else if (_kind == Kind.Idle)
                        {
                            if (compactAiPolicy) RefreshIdleLayout(); else InvalidateIsland();
                        }
                    }
                    else if (ai.Working)
                    {
                        // 工作期间常驻显示，不设停留计时；完成事件会把它收成任务列表。
                        if (compactAi && _kind != Kind.Ai)
                        {
                            if (_kind == Kind.Idle) RefreshIdleLayout(); else InvalidateIsland();
                        }
                        else if (_kind == Kind.Ai)
                        {
                            StopHold(); _showHold = 0;
                            // ui183：导出完成(100px) → 再次开始导出(104px) 时 BaseHeight 会变。
                            // 只 Kick 不重算目标矩形的话壳会停在 100px，DrawForeground 判定高度不足
                            // 直接跳过正文绘制（出现一张空卡）。这里在动画已落位且目标高度不同时重走 Show。
                            bool animating = _morph || _growing || _motion || _stackLive || _stackOut;
                            int wantH = CalcRect(HeightFor(Kind.Ai), false).Height;
                            var curR = CurrentVisualRect();
                            if (!animating && Math.Abs(curR.Height - wantH) > 2) Show(Kind.Ai, 0);
                            else Kick();
                        }
                        else Show(Kind.Ai, 0);
                    }
                    else if (ai.Done || ai.Failed)
                    {
                        if (compactAiPolicy)
                        {
                            if (_kind == Kind.Ai) DismissContent(Kind.Ai, "AI 任务完成（仅胶囊）");
                            else if (_kind == Kind.Idle) RefreshIdleLayout();
                            else InvalidateIsland();
                        }
                        else Show(Kind.Ai, 9000);
                    }
                    else if (_kind == Kind.Idle)
                    {
                        if (compactAiPolicy) RefreshIdleLayout();
                        else Show(Kind.Ai, 3600);
                    }
                    else if (_kind != Kind.Ai)
                    {
                        if (!compactAiPolicy) AddExtra(Kind.Ai, 3600);
                        else InvalidateIsland();
                    }
                    else InvalidateIsland();
                    Log.I("岛切换 AI 面板，kind=" + _kind);
                    break;
                }
                case "device":
                {
                    var di = payload as DeviceItem;
                    if (di == null) return;
                    if (!CFG.C.DeviceNotifyOn) return;
                    long dnow = Environment.TickCount64;
                    int dhold = Math.Max(1500, Math.Min(15000, CFG.C.DeviceHoldMs));
                    di.BornMonoMs = dnow;
                    bool sameDeviceCard = _device != null && string.Equals(_device.Id, di.Id, StringComparison.OrdinalIgnoreCase)
                        && _device.EventKind == di.EventKind;
                    _device = di;
                    _deviceAt = dnow;
                    _deviceHoldMs = dhold;
                    bool compactD = CompactPolicyFor(Kind.Device) || IsManualCompact(Kind.Device);
                    bool closing = _collapsePending || _closePulse || _hidden || _slideOut;
                    // ui199：U 盘插入会同时触发 Windows“自动播放”通知，旧逻辑只让手机/音频
                    // 越过 Notify，U 盘连接被塞进 AddExtra 后被通知卡吞掉，表现为“插上不弹、
                    // 拔掉才弹”。现在 storage 也属高优先级，且任何设备事件都可越过 Notify。
                    bool critical = di.Connected && (di.Category == "phone" || di.Category == "audio"
                        || di.Category == "storage" || di.EventKind == "lowbattery");
                    Log.I("岛收到设备事件：" + di.EventKind + " / " + di.Name + " [" + di.Category + "/" + di.Glyph + "] kind=" + _kind + " same=" + sameDeviceCard);
                    if (compactD && _kind != Kind.Device)
                    {
                        // ui205：仅胶囊/免打扰 → 只在常驻胶囊端显示设备图标（带电量），不自动展开连接卡。
                        if (_kind == Kind.Idle) RefreshIdleLayout(); else InvalidateIsland();
                        break;
                    }
                    if (_kind == Kind.Device && !closing)
                    {
                        // 同类型卡（或连点/连续设备事件）就地换内容，不把壳收回去重展，保证跟手。
                        _showStart = dnow;
                        _showHold = dhold;
                        StopHold();
                        if (!_hover) StartHold(dhold);
                        Kick();
                        InvalidateIsland();
                    }
                    else if (_kind == Kind.Idle || _kind == Kind.Volume || _kind == Kind.Notify
                        || (critical && _kind != Kind.Ai && _kind != Kind.Perf && _kind != Kind.Clean && _kind != Kind.Portal))
                    {
                        Show(Kind.Device, dhold);
                    }
                    else
                    {
                        AddExtra(Kind.Device, dhold);
                    }
                    break;
                }
                case "extract":
                {
                    var ex = payload as ExtractItem;
                    if (ex == null) return;
                    long enow = Environment.TickCount64;
                    bool sameEx = _extract != null && string.Equals(_extract.Key ?? "", ex.Key ?? "", StringComparison.OrdinalIgnoreCase);
                    if (!sameEx)
                    {
                        if (_manualCompactExtractKey.Length > 0 && !string.Equals(_manualCompactExtractKey, ex.Key ?? "", StringComparison.OrdinalIgnoreCase))
                            _manualCompactExtractKey = "";
                    }
                    _extract = ex;
                    _extractAt = enow;
                    // 应用图标（文件 → 位图）；同一任务沿用，换任务换图标。
                    string ikey = (ex.App ?? "") + "|" + (ex.ExePath ?? "") + "|" + ex.Pid;
                    if (!sameEx || _extractIcon == null || _extractIconKey != ikey)
                    {
                        Bitmap nb = AiLaunchHub.LoadIcon(ex.App, ex.ExePath);
                        if (_extractIcon != null) { try { _extractIcon.Dispose(); } catch { } }
                        _extractIcon = nb;
                        _extractIconKey = nb != null ? ikey : "";
                    }
                    _extractProgAnim.Set(ex.Percent >= 0 ? Math.Max(0, Math.Min(100, ex.Percent)) : 0);

                    if (ex.Working)
                    {
                        bool compactE = CompactPolicyFor(Kind.Extract) || IsManualCompact(Kind.Extract);
                        if (_kind == Kind.Extract)
                        {
                            StopHold(); _showHold = 0;
                            Kick();
                            InvalidateIsland();
                        }
                        else if (compactE)
                        {
                            // ui205：解压默认只在常驻胶囊两端显示压缩包图标+百分比，不抢屏。
                            if (_kind == Kind.Idle) RefreshIdleLayout(); else InvalidateIsland();
                        }
                        else if (_kind == Kind.Idle)
                        {
                            Show(Kind.Extract, 0);
                        }
                        else
                        {
                            // 正展开着别的卡：不硬抢主位，等收起后以紧凑图标呈现。
                            InvalidateIsland();
                        }
                        Log.I("岛收到解压进度：" + ex.App + " " + ex.Archive + " " + (ex.Percent >= 0 ? ex.Percent + "%" : "进度未知") + " kind=" + _kind);
                        break;
                    }

                    // 结束（Done / 已停止）
                    if (_kind == Kind.Extract)
                    {
                        DismissContent(Kind.Extract, ex.EndNote.Length > 0 ? ex.EndNote : "解压结束");
                    }
                    else if (!CompactPolicyFor(Kind.Extract) && ex.Done && _kind == Kind.Idle && !IsManualCompact(Kind.Extract))
                    {
                        // 极快的解压可能只来得及发一条完成事件：展开完成卡短暂停留一下。
                        Show(Kind.Extract, 4200);
                    }
                    else
                    {
                        if (_kind == Kind.Idle) RefreshIdleLayout(); else InvalidateIsland();
                    }
                    Log.I("岛收到解压结束：" + ex.App + " " + ex.EndNote + " " + (ex.Percent >= 0 ? ex.Percent + "%" : "进度未知") + " kind=" + _kind);
                    break;
                }
                case "clock":
                {
                    var snap = payload as ClockSnapshot;
                    if (snap == null) break;
                    var prev = _winClock ?? new ClockSnapshot();
                    long nowFt = ClockHub.NowFileTimeMs;
                    bool ringNow = snap.RingingTimer != null || snap.RingingAlarm != null;
                    bool ringPrev = prev.RingingTimer != null || prev.RingingAlarm != null;
                    bool runNow = HasRunningTimer(snap, nowFt);
                    bool runPrev = HasRunningTimer(prev, nowFt);
                    bool activeNow = ClockCompactActive(snap, nowFt);
                    bool activePrev = _winClockSeen && ClockCompactActive(prev, nowFt);
                    _winClock = snap;
                    _winClockSeen = true;
                    bool hasTimer = snap.PrimaryTimer(nowFt) != null;
                    if (ringNow && !ringPrev)
                    {
                        _clockRingSince = Environment.TickCount64;
                        Show(Kind.Clock, 0);
                    }
                    else if (!ringNow && runNow && !runPrev)
                    {
                        // 计时器刚开始（或从暂停恢复）：像流体云一样自动展开，运行期间保留在岛上。
                        if (_kind == Kind.Idle || _kind == Kind.Clock) Show(Kind.Clock, 0);
                        else { if (_kind == Kind.Idle) RefreshIdleLayout(); else InvalidateIsland(); }
                    }
                    else if (!activeNow && _kind == Kind.Clock)
                    {
                        DismissContent(Kind.Clock, "计时器已结束");
                    }
                    else
                    {
                        if (_kind == Kind.Clock)
                        {
                            if (ringNow || runNow) StopHold();
                            else StartHold(8000);
                            InvalidateIsland();
                        }
                        else if (_kind == Kind.Idle)
                        {
                            if (activeNow != activePrev) RefreshIdleLayout();
                            else InvalidateIsland();
                        }
                        else if (_extras.Contains(Kind.Clock)) InvalidateIsland();
                        else if (activeNow && hasTimer && _kind == Kind.Clock) InvalidateIsland();
                    }
                    break;
                }
                case "clean-done":
                    Log.I("岛收到 clean-done：kind=" + _kind);
                    _clean = (CleanStat)payload;
                    _cleanStart = Environment.TickCount64;
                    if (_kind == Kind.Notify || _kind == Kind.Volume) InvalidateIsland();
                    else Show(Kind.Clean, 4200);
                    break;
                case "game-end":
                    _game = null;
                    if (_kind == Kind.Game) DismissContent(Kind.Game, "游戏退出");
                    else if (_extras.Contains(Kind.Game)) RemoveExtra(Kind.Game);
                    break;
                case "perf":
                    _perf = (PerfItem)payload;
                    PushHist(_cpuHist, _perf.Cpu);
                    PushHist(_gpuHist, _perf.Gpu);
                    PushHist(_ramHist, _perf.Ram);
                    _cpuAnim.Set(_perf.Cpu);
                    _gpuAnim.Set(_perf.Gpu);
                    _ramAnim.Set(_perf.Ram);
                    if (_kind == Kind.Perf) { Kick(); InvalidateIsland(); }
                    break;
            }
        }

        internal void ResetRenderStats()
        {
            _renderMaxMs = 0;
            _renderEmaMs = 0;
            _lastAnimFrames = 0;
            _lastAnimMs = 0;
            _animHz = 0;
        }

        internal string DumpSurface(string path)
        {
            try
            {
                if (_layerBmp == null) return "no layer bitmap";
                _layerBmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                return "saved " + path + " " + _layerBmp.Width + "x" + _layerBmp.Height + " " + _lastDrawInfo;
            }
            catch (Exception ex) { return "dump failed: " + ex.Message; }
        }

        /// <summary>
        /// 调试探针：返回当前媒体卡真正会画出来的位置/时长（含播放外推），
        /// 用来和 SMTC 原始时间轴对账，验证“时间和声音对不上”。
        /// </summary>
        internal string CompactDebug()
        {
            var items = CompactItems();
            string its = "";
            for (int i = 0; i < items.Count; i++) its += items[i].Kind + ":" + items[i].Text + (i + 1 < items.Count ? "," : "");
            return "kind=" + _kind + " | mode=" + CFG.C.Mode + " | idleW=" + IdleBaseWidth() + " | idleLogicalW=" + IdleLogicalWidth() +
                   " | idleH=" + IdleBaseHeight() + " | items=[" + its + "] | dnd=" + (DndWatch.IsActive ? "on(" + DndWatch.Source + ")" : "off") +
                   " | compactOnly=" + CFG.C.CompactOnly + " | followDnd=" + CFG.C.CompactFollowDnd +
                   " | policy={notify:" + CompactPolicyFor(Kind.Notify) + ",device:" + CompactPolicyFor(Kind.Device) +
                   ",media:" + CompactPolicyFor(Kind.Media) + ",ai:" + CompactPolicyFor(Kind.Ai) + ",extract:" + CompactPolicyFor(Kind.Extract) + "}" +
                   " | manual={ai:" + _manualCompactAi + ",media:" + _manualCompactMedia + ",extract:" + (_manualCompactExtractKey.Length > 0) + ",device:" + (_manualCompactDeviceAt > 0) + "}" +
                   " | hitRects=" + _idleBadgeRects.Count;
        }

        internal string MediaDebug()
        {
            var m = _media;
            if (m == null) return "none";
            long pos = m.PositionMs;
            if (m.Playing) pos += Math.Max(0, Environment.TickCount64 - _mediaAt);
            if (m.DurationMs > 0) pos = Math.Max(0, Math.Min(m.DurationMs, pos));
            return m.Title + "|pos=" + pos + "|dur=" + m.DurationMs +
                   "|" + (m.Playing ? "playing" : "paused") + "|at=" + _mediaAt +
                   "|canSeek=" + m.CanSeek +
                   "|src=" + AudioHub.DurationSource +
                   "|dev=" + AudioHub.SpectrumDevice + "|rebuild=" + AudioHub.SpectrumRebuilds +
                   "|fft=" + AudioHub.FftCount + "|peak=" + AudioHub.BandsPeak.ToString("0.000") +
                   "|raw=" + AudioHub.RawPeak.ToString("0.0000") + "|feed=" + AudioHub.FeedCalls + "|fmt=" + AudioHub.FeedFormat +
                   "|bands=" + _bands.Length + "/" + (BandsMax()) +
                   "|bandsv=" + BandsDump() ;
        }

        private string BandsDump()
        {
            var b = _bands;
            if (b == null || b.Length == 0) return "";
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < b.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(b[i].ToString("0.00"));
            }
            return sb.ToString();
        }

        private float BandsMax()
        {
            float p = 0f;
            var b = _bands;
            if (b != null) foreach (var v in b) if (v > p) p = v;
            return p;
        }

        // ---------- 应用内连拍（真机复现过渡帧用，30ms 级，不受外部 IPC 往返拖慢） ----------
        private System.Windows.Forms.Timer _burstTimer;
        private System.Windows.Forms.Timer _tapSeqTimer;
        private int _tapSeqLeft;
        private string _burstDir;
        private int _burstLeft;
        private int _burstSeq;
        // 按下即跟手：动画途中鼠标按下的那一刻已经反向/重开过，这次松手不再算一次新点击。
        private bool _tapDownHandled;
        // 最近一次点击切换的时刻（用于挡掉 WinForms 双击在连点期间误触性能卡）。
        private long _lastTapAt;

        /// <summary>诊断：走真实“按下 + 松手”路径的一次点击（快速连点打断回归用）。</summary>
        internal void TapDemo()
        {
            if (_hidden || _slideOut) return;
            var lp = new Point(LogicalW() / 2, LogicalH() / 2);
            PressLeftCore(lp, false);
            bool idlePress = _mouseDown && _kind == Kind.Idle;
            _mouseDown = false;
            FinishLeftRelease(lp, idlePress, 1);
        }

        /// <summary>诊断：按固定间隔连点 n 次，验证每次点击都立刻响应、奇偶次数落位正确。</summary>
        internal string StartTapSeq(int n, int intervalMs)
        {
            try
            {
                if (_tapSeqTimer != null) return "tap-seq busy";
                _tapSeqLeft = Math.Max(1, Math.Min(40, n));
                int iv = Math.Max(20, Math.Min(2000, intervalMs));
                long t0 = Environment.TickCount64;
                long nextTap = 0;
                long stopAt = 0;
                var log = new System.Text.StringBuilder();
                log.AppendLine("tap-seq n=" + _tapSeqLeft + " iv=" + iv);
                _tapSeqTimer = new System.Windows.Forms.Timer { Interval = 16 };
                _tapSeqTimer.Tick += (s, e) =>
                {
                    long now = Environment.TickCount64;
                    var vis = VisualRect();
                    var sb = new System.Text.StringBuilder();
                    sb.Append("t=").Append(now - t0)
                      .Append(" kind=").Append(_kind)
                      .Append(" grow=").Append(_grow.ToString("F2"))
                      .Append(" close=").Append(_closePulse)
                      .Append(" growing=").Append(_growing)
                      .Append(" press=").Append(_pressActive)
                      .Append(" tapd=").Append(_tapDownHandled)
                      .Append(" vis=").Append(vis.Width).Append('x').Append(vis.Height);
                    if (_tapSeqLeft > 0 && now - t0 >= nextTap)
                    {
                        sb.Append("  <<TAP ").Append(_tapSeqLeft).Append(">>");
                        nextTap = now - t0 + iv;
                        try { TapDemo(); }
                        catch (Exception ex) { Log.W("tap-seq 点击失败：" + ex.Message); }
                        _tapSeqLeft--;
                        if (_tapSeqLeft <= 0) stopAt = now + 700;
                    }
                    log.AppendLine(sb.ToString());
                    if (stopAt > 0 && now >= stopAt)
                    {
                        _tapSeqTimer.Stop();
                        _tapSeqTimer.Dispose();
                        _tapSeqTimer = null;
                        try { File.WriteAllText(@"F:\LDD\shots\tapseq.txt", log.ToString()); } catch { }
                    }
                };
                _tapSeqTimer.Start();
                return "tap-seq start n=" + _tapSeqLeft + " iv=" + iv;
            }
            catch (Exception ex) { return "tap-seq failed: " + ex.Message; }
        }

        internal string StartBurst(string dir, int count, int intervalMs)
        {
            try
            {
                if (_burstTimer != null) return "burst busy";
                if (string.IsNullOrWhiteSpace(dir)) return "need dir";
                Directory.CreateDirectory(dir);
                _burstDir = dir;
                _burstLeft = Math.Max(1, Math.Min(400, count));
                _burstSeq = 0;
                int iv = Math.Max(8, Math.Min(500, intervalMs));
                _burstTimer = new System.Windows.Forms.Timer { Interval = iv };
                _burstTimer.Tick += (s, e) =>
                {
                    try
                    {
                        if (_layerBmp != null)
                            _layerBmp.Save(Path.Combine(_burstDir, "b" + _burstSeq.ToString("000") + ".png"),
                                System.Drawing.Imaging.ImageFormat.Png);
                    }
                    catch { }
                    _burstSeq++;
                    if (--_burstLeft <= 0)
                    {
                        _burstTimer.Stop();
                        _burstTimer.Dispose();
                        _burstTimer = null;
                    }
                };
                _burstTimer.Start();
                return "burst start " + dir + " n=" + _burstLeft + " iv=" + iv;
            }
            catch (Exception ex) { return "burst failed: " + ex.Message; }
        }

        internal string DumpBackdrop(string path)
        {
            try
            {
                if (_bgBmp == null) return "no backdrop";
                _bgBmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                return "saved " + path + " " + _bgBmp.Width + "x" + _bgBmp.Height + " cap=" + _bgCap;
            }
            catch (Exception ex) { return "dump backdrop failed: " + ex.Message; }
        }

        internal string DumpMaterial(string path)
        {
            try
            {
                if (_matBmp == null) return "no material";
                _matBmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                return "saved " + path + " " + _matBmp.Width + "x" + _matBmp.Height;
            }
            catch (Exception ex) { return "dump material failed: " + ex.Message; }
        }

        internal string RefreshBackdropNow()
        {
            try
            {
                ClearVisualCaches();
                RefreshBackdrop(true);
                Invalidate();
                return "backdrop refreshed " + (_bgBmp == null ? "none" : _bgBmp.Width + "x" + _bgBmp.Height + " cap=" + _bgCap);
            }
            catch (Exception ex) { return "refresh failed: " + ex.Message; }
        }

        /// <summary>设置页「关于」里的一行几何自检，方便在别的机器上直接读出数字。</summary>
        internal string GeometryDiag()
        {
            try
            {
                var mon = MonitorArea();
                var wa = WorkArea();
                var v = VisualRect();
                return "屏幕 " + mon.Width + "×" + mon.Height + " @ " + mon.Left + "," + mon.Top
                     + " · 缩放 " + (DeviceDpi / 96f * 100).ToString("F0") + "%"
                     + " · 任务栏顶让位 " + (wa.Top - mon.Top) + "px"
                     + " · 胶囊顶边 " + (v.Top - mon.Top) + "px"
                     + " · 胶囊 " + v.Width + "×" + v.Height + " @ " + v.Left + "," + v.Top;
            }
            catch { return "-"; }
        }

        internal string DebugUi()
        {            return "kind=" + _kind + ";hidden=" + _hidden + ";motion=" + _motion
                + ";dpi=" + DeviceDpi + ";uiScale=" + _uiScale.ToString("F2")
                + ";work=" + WorkArea() + ";monitor=" + MonitorArea()
                + ";topGap=" + (VisualRect().Top - MonitorArea().Top)
                + ";topInset=" + (WorkArea().Top - MonitorArea().Top)
                + ";vscreen=" + (_virtualScreen ? (_virtualW + "x" + _virtualH + "@" + _virtualScale.ToString("F2")) : "-")
                + ";grow=" + _grow.ToString("F2") + ";layer=" + _layerMode
                + ";ms=" + _ms.ToString("F3") + ";msT=" + _msTarget.ToString("F3")
                + ";down=" + _mouseDown + ";press=" + _pressActive + ";close=" + _closePulse
                + ";growing=" + _growing + ";slide=" + _slideOut + ";hover=" + _hover
                + ";pulse=" + _pulseFromRect + "/" + _pulsePeakRect + "/" + _pulseEndRect
                + ";visual=" + VisualRect() + ";ai=" + (_ai?.App ?? "")
                + ";layerRect=" + _layerWinRect + ";lastVisual=" + _lastVisualRect
                + ";drawInfo=" + _lastDrawInfo
                + ";surface=" + (_layerSurface == null ? "null" : (_layerSurface.Width + "x" + _layerSurface.Height))
                + ";commitOk=" + (_layerSurface?.LastCommitOk ?? false)
                + ";commitErr=" + (_layerSurface?.LastCommitError ?? 0)
                + ";resync=" + (_layerSurface?.WindowResyncs ?? 0)
                + ";dwm=" + _dwmRestores
                + ";commitN=" + (_layerSurface?.CommitAttempts ?? 0)
                + ";aiState=" + (_ai?.State ?? "") + ";aiProgress=" + (_ai?.Progress.ToString() ?? "")
                + ";extras=" + string.Join(",", _extras)
                + ";portal=" + PortalHub.Count + ";portalBytes=" + PortalHub.TotalBytes
                + ";badges=" + _idleBadgeKinds.Count
                + ";renderMs=" + _renderTotalMs.ToString("F2")
                + ";drawMs=" + _renderDrawMs.ToString("F2")
                + ";commitMs=" + _renderCommitMs.ToString("F2")
                + ";allocKB=" + _lastAllocKb
                + ";renderEma=" + _renderEmaMs.ToString("F2")
                + ";fps=" + _renderFps.ToString("F1")
                + ";animHz=" + _animHz.ToString("F1")
                + ";clockMs=" + _clock.Interval
                + ";lastAnimFrames=" + _lastAnimFrames
                + ";lastAnimMs=" + _lastAnimMs.ToString("F0")
                + ";animDt=" + (_animDtMin == 999 ? 0 : _animDtMin).ToString("F0") + "-" + _animDtMax.ToString("F0")
                + ";maxMs=" + _renderMaxMs.ToString("F2")
                + ";frames=" + _renderFrames
                + ";dirty=" + (_layerSurface?.UsesDirtyCommit == true);
        }

        private bool DeviceActive(long now)
        {
            if (_device == null) return false;
            if (_kind == Kind.Device || _extras.Contains(Kind.Device)) return true;
            return _deviceAt > 0 && now - _deviceAt < Math.Max(2500, _deviceHoldMs + 800);
        }

        private static bool HasRunningTimer(ClockSnapshot s, long nowFileTimeMs)
        {
            if (s == null || s.Timers == null) return false;
            for (int i = 0; i < s.Timers.Count; i++)
                if (s.Timers[i].IsRunning && s.Timers[i].RemainingMs(nowFileTimeMs) > 0) return true;
            return false;
        }

        private static bool ClockCompactActive(ClockSnapshot s, long nowFileTimeMs)
        {
            if (s == null) return false;
            if (s.RingingTimer != null || s.RingingAlarm != null) return true;
            if (s.PrimaryTimer(nowFileTimeMs) != null) return true;
            ClockAlarmItem a;
            DateTime next = s.NextAlarmAt(DateTime.Now, out a);
            if (a != null)
            {
                double hrs = (next - DateTime.Now).TotalHours;
                if (hrs >= -0.02 && hrs <= 10.0) return true;
            }
            return false;
        }

        private bool ClockShouldStayExpanded()
        {
            if (_kind != Kind.Clock) return false;
            var s = _winClock;
            if (s == null) return false;
            long nowFt = ClockHub.NowFileTimeMs;
            return s.RingingTimer != null || s.RingingAlarm != null || HasRunningTimer(s, nowFt);
        }

        private List<Kind> ActiveContentKinds()
        {
            var list = new List<Kind>(5);
            long now = Environment.TickCount64;
            // 传送门里只要还压着文件，常驻胶囊就保持一枚「传送门 N 个」徽标，
            // 提醒暂存的东西还没取走。
            if (PortalHub.Count > 0) list.Add(Kind.Portal);
            if (_media != null && !string.IsNullOrWhiteSpace(_media.Title)) list.Add(Kind.Media);
            if (ClockCompactActive(_winClock, ClockHub.NowFileTimeMs)) list.Add(Kind.Clock);
            if (_ai != null && (_ai.Working || ((_ai.Done || _ai.Failed) && (_kind == Kind.Ai || now - _aiStart < 120000))))
                list.Add(Kind.Ai);
            if (_extract != null && _extract.Working) list.Add(Kind.Extract);
            if (DeviceActive(now)) list.Add(Kind.Device);
            // 游戏 FPS 是“常驻徽标 + 点开查看”的按需卡，不属于会一直占着
            // 副卡槽的进行中内容；否则任何通知/媒体展开时都会自动叠一张
            // 永不收起的游戏副卡，整座岛就再也收不回去。
            if (_notify != null && now - _notifyAt < 15000)
                list.Add(Kind.Notify);
            return list;
        }

        private bool IsContentOngoing(Kind k)
        {
            switch (k)
            {
                case Kind.Media: return _media != null && !string.IsNullOrWhiteSpace(_media.Title);
                case Kind.Ai: return _ai != null && (_ai.Working || _ai.Foreground);
                case Kind.Game: return _game != null && !string.IsNullOrWhiteSpace(_game.Name);
                case Kind.Device: return DeviceActive(Environment.TickCount64);
                case Kind.Extract: return _extract != null && _extract.Working;
                case Kind.Portal: return PortalHub.Count > 0;
                case Kind.Clock: return ClockCompactActive(_winClock, ClockHub.NowFileTimeMs);
                default: return false;
            }
        }

        // ===================== ui205：紧凑胶囊 / 不自动展开策略 =====================

        /// <summary>分类自定义策略：0=跟随总开关（含跟随系统免打扰），1=始终仅胶囊，2=始终自动展开。</summary>
        private bool CompactPolicyFor(Kind k)
        {
            int mode;
            switch (k)
            {
                case Kind.Notify: mode = CFG.C.CompactNotifyMode; break;
                case Kind.Device: mode = CFG.C.CompactDeviceMode; break;
                case Kind.Media: mode = CFG.C.CompactMediaMode; break;
                case Kind.Ai: mode = CFG.C.CompactAiMode; break;
                case Kind.Extract: mode = CFG.C.CompactExtractMode; break;
                default: return false;
            }
            if (mode == 1) return true;
            if (mode == 2) return false;
            if (CFG.C.CompactOnly) return true;
            if (CFG.C.CompactFollowDnd && DndWatch.IsActive) return true;
            return false;
        }

        private bool IsManualCompact(Kind k)
        {
            switch (k)
            {
                case Kind.Ai:
                    if (!_manualCompactAi) return false;
                    if (_ai == null || !_ai.Working) { _manualCompactAi = false; return false; }
                    if (!string.Equals(_ai.App ?? "", _manualCompactAiApp ?? "", StringComparison.OrdinalIgnoreCase))
                    { _manualCompactAi = false; return false; }
                    if (_manualCompactAiTask.Length > 0 && _ai.Task.Length > 0 && _manualCompactAiTask != _ai.Task)
                    { _manualCompactAi = false; return false; }
                    return true;
                case Kind.Media:
                    if (!_manualCompactMedia) return false;
                    if (_media == null || string.IsNullOrWhiteSpace(_media.Title)) { _manualCompactMedia = false; return false; }
                    return true;
                case Kind.Extract:
                    if (_manualCompactExtractKey.Length == 0) return false;
                    if (_extract == null || !_extract.Working || !string.Equals(_extract.Key, _manualCompactExtractKey, StringComparison.OrdinalIgnoreCase))
                    { _manualCompactExtractKey = ""; return false; }
                    return true;
                case Kind.Device:
                    if (_manualCompactDeviceAt <= 0) return false;
                    if (_device == null || _manualCompactDeviceAt != _deviceAt) { _manualCompactDeviceAt = 0; return false; }
                    return true;
            }
            return false;
        }

        /// <summary>用户在展开态把进行中的任务手动收回：记住这一条，后续心跳/进度更新不再自动展开。</summary>
        private void RememberManualCompact(Kind k)
        {
            switch (k)
            {
                case Kind.Ai:
                    if (_ai != null && _ai.Working)
                    {
                        _manualCompactAi = true;
                        _manualCompactAiApp = _ai.App ?? "";
                        _manualCompactAiTask = _ai.Task ?? "";
                        Log.I("紧凑记忆：手动收回 AI 任务 " + _manualCompactAiApp + " / " + _manualCompactAiTask);
                    }
                    break;
                case Kind.Media:
                    if (_media != null && _media.Playing) { _manualCompactMedia = true; Log.I("紧凑记忆：手动收回媒体卡"); }
                    break;
                case Kind.Extract:
                    if (_extract != null && _extract.Working)
                    {
                        _manualCompactExtractKey = _extract.Key ?? "";
                        Log.I("紧凑记忆：手动收回解压卡 " + _extract.App + " / " + _extract.Archive);
                    }
                    break;
                case Kind.Device:
                    if (_device != null && _device.Connected) { _manualCompactDeviceAt = _deviceAt; Log.I("紧凑记忆：手动收回设备卡 " + _device.Name); }
                    break;
            }
        }

        private void ClearManualCompact(Kind k)
        {
            switch (k)
            {
                case Kind.Ai: _manualCompactAi = false; _manualCompactAiApp = ""; _manualCompactAiTask = ""; break;
                case Kind.Media: _manualCompactMedia = false; break;
                case Kind.Extract: _manualCompactExtractKey = ""; break;
                case Kind.Device: _manualCompactDeviceAt = 0; break;
            }
        }

        /// <summary>设置页改了紧凑开关 / 系统免打扰变化 / 外部 IPC 刷新时调用。</summary>
        internal void OnCompactEnvironmentChanged(string why)
        {
            try
            {
                DndWatch.Refresh();
                Log.I("紧凑策略变更：" + (why ?? "") + " dnd=" + DndWatch.IsActive +
                      " compactOnly=" + CFG.C.CompactOnly + " followDnd=" + CFG.C.CompactFollowDnd);
                if (_kind == Kind.Idle) RefreshIdleLayout();
                else InvalidateIsland();
            }
            catch { }
        }

        /// <summary>常驻态宽度变了（开始/结束紧凑图标、免打扰切换）时横向伸缩，高度不变。</summary>
        private void RefreshIdleLayout()
        {
            if (CFG.C.Mode == IslandMode.Notch || _kind != Kind.Idle || _hidden || _slideOut)
            {
                InvalidateIsland();
                return;
            }
            var from = CurrentVisualRect();
            var to = CalcRect(IdleBaseHeight(), false);
            _idleLayoutSig = CompactLayoutSig();
            if (Math.Abs(from.Width - to.Width) <= 1 && Math.Abs(from.Height - to.Height) <= 1)
            {
                InvalidateIsland();
                return;
            }
            StartPulse(from, to, 1.0, null, -1, Math.Max(150, Math.Min(240, CFG.C.AnimMs)));
        }

        /// <summary>常驻紧凑胶囊两端要展示的运行中任务；最多 3 个，其余折叠成 +N。</summary>
        private List<(Kind Kind, string Text, string Tip)> CompactItems()
        {
            var list = new List<(Kind, string, string)>(4);
            if (CFG.C.Mode == IslandMode.Notch) return list;
            long now = Environment.TickCount64;
            if (_ai != null && _ai.Working)
            {
                int p = _ai.Progress;
                string t = p >= 0 ? Math.Max(0, Math.Min(100, p)) + "%" : "";
                list.Add((Kind.Ai, t, "AI 运行中：" + (_ai.App ?? "") + (t.Length > 0 ? " " + t : "")));
            }
            if (_extract != null && _extract.Working)
            {
                string t = _extract.Percent >= 0 ? Math.Max(0, Math.Min(100, _extract.Percent)) + "%" : "";
                list.Add((Kind.Extract, t, "正在解压：" + (_extract.Archive ?? "") + (t.Length > 0 ? " " + t : "")));
            }
            if (_media != null && !string.IsNullOrWhiteSpace(_media.Title))
                list.Add((Kind.Media, _media.Playing ? "eq" : "pause", (_media.Playing ? "正在播放：" : "已暂停：") + _media.Title));
            long clockNowFt = ClockHub.NowFileTimeMs;
            if (ClockCompactActive(_winClock, clockNowFt))
            {
                var rt = _winClock.RingingTimer;
                var ra = _winClock.RingingAlarm;
                var ct = _winClock.PrimaryTimer(clockNowFt);
                string ctText; string ctTip;
                if (rt != null || ra != null)
                {
                    ctText = "响铃";
                    ctTip = ra != null && rt == null
                        ? "闹钟响铃中：" + (string.IsNullOrWhiteSpace(ra.Name) ? "时间到" : ra.Name)
                        : "计时器响铃中：" + (string.IsNullOrWhiteSpace(rt.Name) ? "时间到" : rt.Name);
                }
                else if (ct != null)
                {
                    ctText = ClockHub.FormatRemaining(ct.RemainingMs(clockNowFt), ct.IsRunning);
                    ctTip = "计时器：" + (string.IsNullOrWhiteSpace(ct.Name) ? "计时" : ct.Name) + (ct.IsPaused ? "（已暂停）" : " " + ctText);
                }
                else
                {
                    ClockAlarmItem ca;
                    DateTime next = _winClock.NextAlarmAt(DateTime.Now, out ca);
                    ctText = ca != null ? string.Format("{0:00}:{1:00}", ca.Hour, ca.Minute) : "";
                    ctTip = ca != null ? "下一个闹钟：" + ClockHub.AlarmLabel(ca, DateTime.Now) : "时钟";
                }
                list.Add((Kind.Clock, ctText, ctTip));
            }
            if (_device != null && _device.Connected && _deviceAt > 0)
            {
                string t = _device.Battery >= 0 ? _device.Battery + "%" : "";
                list.Add((Kind.Device, t, "已连接：" + (_device.Name ?? "设备") + (t.Length > 0 ? " 电量 " + t : "")));
            }
            if (PortalHub.Count > 0)
                list.Add((Kind.Portal, PortalHub.Count.ToString(), "传送门暂存 " + PortalHub.Count + " 个文件"));
            if (_notify != null && now - _notifyAt < 15000)
                list.Add((Kind.Notify, Math.Max(1, _notifyOldCount + 1).ToString(), "新消息：" + (_notify.App ?? "")));
            return list;
        }

        private string CompactLayoutSig()
        {
            var items = CompactItems();
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < items.Count; i++) sb.Append((int)items[i].Kind).Append(',');
            return sb.ToString();
        }

        /// <summary>
        /// 从一个内容打开时，把其它正在发生的内容收到同一个壳的下方。
        /// 只在 Floating 用；刘海本身空间只够一条，不做纵向堆叠。
        /// </summary>
        private void PrepareExtras(Kind primary)
        {
            var oldPrimary = _kind;
            _extras.Clear();
            // ui201：刘海展开态已与常驻胶囊 1:1 统一，同样支持多卡纵向堆叠。
            // 性能/清理/启动/音量是手动或瞬时面板，不再往下叠第二条；
            // 只有媒体、AI、通知三类真正“同时发生”的动态才做灵动多开；游戏卡是按需查看，不占副卡槽。
            if (primary == Kind.Perf || primary == Kind.Clean || primary == Kind.Launch || primary == Kind.Volume)
                return;
            // ui208：音乐（播放/暂停）与传送门同时存在时，走双重多消息展开——
            // 传送门做主卡时，媒体作为副卡一起下滑；反向由下方活动列表补进 Portal 副卡。
            if (primary == Kind.Portal)
            {
                if (_media != null && !string.IsNullOrWhiteSpace(_media.Title)) _extras.Add(Kind.Media);
                return;
            }
            if (primary == Kind.Device)
                return;
            // 解压卡展开时也不挂副卡：进度卡信息密度高，避免被其它行挤高。
            if (primary == Kind.Extract)
                return;
            var active = ActiveContentKinds();
            for (int i = 0; i < active.Count && _extras.Count < 3; i++)
            {
                if (active[i] == primary) continue;
                // ui208：媒体做主卡时，传送门暂存文件作为一张副卡一起下滑；
                // 其余主卡仍不挂传送门副卡，避免拖文件时被无关卡片挤高。
                if (active[i] == Kind.Portal)
                {
                    if (primary == Kind.Media) _extras.Add(Kind.Portal);
                    continue;
                }
                if (active[i] == Kind.Extract) continue; // 解压只在紧凑胶囊/主卡展示
                // 即将被替换的旧主内容，只有还在进行中才留成副行；
                // AI 已完成 / 通知已展示过的不允许在下一块面板里“复活”。
                if (active[i] == oldPrimary && !IsContentOngoing(active[i])) continue;
                _extras.Add(active[i]);
            }
        }

        private void AddExtra(Kind k, int holdMs)
        {
            if (k == Kind.Idle || k == _kind) return;
            // 传送门展开期间不叠任何副卡：正在拖文件时被别的卡挤高最碍事，
            // 其它内容先留在各自的 hub 里，等传送门收起后照常出现。
            if (_kind == Kind.Portal && k != Kind.Portal) return;
            var from = CurrentVisualRect();
            bool exists = _extras.Contains(k);
            Bitmap oldSnap = null;
            // 任何一次副卡新增，都先把上一帧整岛接住；普通“1→2 卡”
            // 如果只在 overflow 时抓帧，旧内容仍会瞬消。
            if (!exists)
            {
                // 旧帧只留壳，不把同一张主卡的标题/数字带进过渡层；否则新主卡
                // 在原位重画时，旧字会从半透明卡面下面透出来，形成两套字。
                try { oldSnap = SnapshotFull(true); } catch { oldSnap = null; }
            }
            if (!exists)
            {
                if (_extras.Count >= 3) _extras.RemoveAt(0);
                _extras.Add(k);
            }
            int oldH = from.Height;
            RefreshDualSecondary();
            int newH = HeightFor(_kind);
            _showStart = Environment.TickCount64;
            _showHold = Math.Max(_showHold, holdMs);
            if (!exists && UiLen(newH) > oldH + 2)
            {
                var target = CalcRect(newH, false);
                if (DualActive(_kind) && !_dualAnimActive)
                {
                    // ui212：单卡展开途中第二张卡到达：从当前真实卡面尺寸接续，底卡弹簧钻出。
                    if (oldSnap != null) { try { oldSnap.Dispose(); } catch { } oldSnap = null; }
                    StartDualOpen(from, true, null);
                    _t = 0; _expanding = true;
                    if (holdMs > 0 && !_hover) StartHold(holdMs);
                }
                else
                {
                    int focus = _extras.IndexOf(k);
                    StartPulse(from, target, 1.10, null, focus, 0, oldSnap);
                    oldSnap = null;
                    _t = 0; _expanding = true;
                    if (holdMs > 0 && !_hover) StartHold(holdMs);
                }
            }
            else
            {
                if (oldSnap != null) { try { oldSnap.Dispose(); } catch { } }
                if (_kind == Kind.Media || _kind == Kind.Ai || _kind == Kind.Game) InvalidateIsland();
            }
        }

        private void RemoveExtra(Kind k)
        {
            var from = CurrentVisualRect();
            Bitmap oldSnap = null;
            // 删副卡时旧帧只作为“壳/轮廓”留在下面：被删卡和仍在卡的旧正文
            // 都不能再带，否则新布局重画后会出现旧字影子和新字重叠。壳里
            // 的圆角、阴影、分隔仍保留，滑动过渡不会变成一块空白。
            try { oldSnap = SnapshotFull(true); } catch { oldSnap = null; }
            DisposeRemovedCardSnapshot();
            int removedIndex = _extras.IndexOf(k);
            Bitmap removedCard = null;
            Rectangle removedRect = Rectangle.Empty;
            var oldRemaining = new List<ExtraMorphSnap>();
            if (removedIndex >= 0 && oldSnap != null && _kind != Kind.Idle)
            {
                try
                {
                    int lw = PhysicalW();
                    int top = UiLen(ExtraTop(removedIndex));
                    int h = UiLen(ExtraCardHeight(k));
                    var src = new Rectangle(0, top, Math.Min(lw, oldSnap.Width), Math.Min(h, oldSnap.Height - top));
                    if (src.Height > 2)
                        removedCard = oldSnap.Clone(src, PixelFormat.Format32bppPArgb);
                    removedRect = new Rectangle(0, top, src.Width, src.Height);

                    // 同一张旧帧里把“没有被删掉、但会往上挪”的副卡各自裁出来。
                    for (int i = 0; i < _extras.Count; i++)
                    {
                        Kind ek = _extras[i];
                        if (ek == k) continue;
                        int et = UiLen(ExtraTop(i));
                        int eh = UiLen(ExtraCardHeight(ek));
                        var esrc = new Rectangle(0, et, Math.Min(lw, oldSnap.Width), Math.Min(eh, oldSnap.Height - et));
                        if (esrc.Height <= 2) continue;
                        var ebmp = oldSnap.Clone(esrc, PixelFormat.Format32bppPArgb);
                        oldRemaining.Add(new ExtraMorphSnap { Kind = ek, Bmp = ebmp, OldTop = et });
                    }
                }
                catch (Exception ex) { Log.W("删除副卡快照失败：" + ex.Message); }
            }
            bool removed = _extras.Remove(k);
            RefreshDualSecondary();
            if (!removed)
            {
                if (oldSnap != null) { try { oldSnap.Dispose(); } catch { } }
                if (removedCard != null) { try { removedCard.Dispose(); } catch { } }
                foreach (var s in oldRemaining) { try { s.Bmp.Dispose(); } catch { } }
                return;
            }
            // 删除后各剩余卡在目标布局里的落点，作为滑动终点。
            foreach (var s in oldRemaining)
            {
                int ni = _extras.IndexOf(s.Kind);
                if (ni >= 0) s.NewTop = UiLen(ExtraTop(ni));
                else { try { s.Bmp.Dispose(); } catch { } }
            }
            oldRemaining.RemoveAll(s => _extras.IndexOf(s.Kind) < 0);
            if (_kind == Kind.Idle)
            {
                if (oldSnap != null) { try { oldSnap.Dispose(); } catch { } }
                if (removedCard != null) { try { removedCard.Dispose(); } catch { } }
                foreach (var s in oldRemaining) { try { s.Bmp.Dispose(); } catch { } }
                return;
            }
            int oldH = from.Height;
            int newH = HeightFor(_kind);
            if (UiLen(newH) < oldH - 2)
            {
                // 删除一张卡时，其他卡保持原高度，只让整岛高度回收；
                // 999 是“无聚焦”哨兵，避免所有副卡重新长一遍。
                if (removedCard != null && removedRect.Width > 2 && removedRect.Height > 2)
                {
                    _morphRemovedCard = removedCard;
                    _morphRemovedRect = removedRect;
                    removedCard = null;
                }
                foreach (var s in oldRemaining) _morphExtraSnaps.Add(s);
                oldRemaining.Clear();
                StartPulse(from, CalcRect(newH, false), 1.0, null, 999, 0, oldSnap);
                oldSnap = null;
                _t = 0; _expanding = true;
            }
            else
            {
                if (oldSnap != null) { try { oldSnap.Dispose(); } catch { } }
                if (removedCard != null) { try { removedCard.Dispose(); } catch { } }
                foreach (var s in oldRemaining) { try { s.Bmp.Dispose(); } catch { } }
                InvalidateIsland();
            }
        }

        /// <summary>
        /// 某个内容自己消失时：它不是主面板就只收掉对应的一行；
        /// 它正是主面板就优先把下面的一行提上来，没有其它内容才整体反向关闭。
        /// </summary>
        private void DismissContent(Kind k, string reason)
        {
            if (_kind != k && !_extras.Contains(k)) return;
            if (_kind == k)
            {
                if (_extras.Count > 0)
                {
                    Kind next = _extras[0];
                    _extras.RemoveAt(0);
                    Log.I("灵动多开：主内容 " + k + " 结束，切到 " + next + "（" + reason + "）");
                    int hold = (next == Kind.Ai && _ai != null && (_ai.Working || _ai.Foreground)) ? 0 : 8000;
                    Show(next, hold);
                }
                else
                {
                    Log.I("灵动多开：主内容 " + k + " 结束，收起（" + reason + "）");
                    Collapse();
                }
                return;
            }
            Log.I("灵动多开：副内容 " + k + " 结束，收掉对应行（" + reason + "）");
            RemoveExtra(k);
        }

        private Rectangle CurrentVisualRect()
        {
            // 不能直接用 VisualRect()：Show 前已经替换了 _ai/_extra 数据，
            // CalcRect 会按“新数据”算出新高度，误以为旧面板已经这么高，
            // 于是跳过 pulse，窗口/分层画布也就没跟着长高，任务清单会被裁掉。
            if (_motion && _pressDrawRect.Width > 0) return _pressDrawRect;
            if (_stableRect.Width > 0 && _stableRect.Height > 0) return _stableRect;
            return VisualRect();
        }

        internal void Show(Kind k, int holdMs)
        {
            _mediaHot = -1;
            _extraHover = -1;
            // 新事件接管：上一次“展开走完再收”的延迟收起作废，不能让它
            // 在本次展开结束时突然把刚打开的新卡收掉。
            _closeAfterOpen = false;
            if (k == Kind.Portal) _portalHoverHoldUntil = Environment.TickCount64 + 320;
            // 刘海模式统一走“刘海停留”，浮动/隐藏走“展开停留”。之前
            // NotchHoldMs 在整个工程里没有读取点，滑杆是死的。
            if (holdMs > 0) holdMs = HoldMs(holdMs);
            if (_gestureMorph || _gestureAnimating) CancelGestureMorph();
            Kind oldKind = _kind;
            bool wasDualBefore = oldKind != Kind.Idle && DualActive(oldKind);
            if (k == Kind.Clean) Log.I("Show clean：old=" + oldKind + " hidden=" + _hidden + " extras=" + _extras.Count);
            var fromRect = CurrentVisualRect();
            int oldH = fromRect.Height;
            // 上一次展开/按压还没走完就又切卡：从当前真实矩形接续，缩短本次时长，
            // 不再拍旧整岛快照，也不叠第二层残影，避免快速点击时闪两次。
            bool interrupting = _growing || _pressActive;
            // 开新动画前先释放上一段“旧壳/旧字”过渡层；它们只属于上一段动画。
            DisposeCardSwitchSnapshots();
            DisposeRemovedCardSnapshot();
            // 在替换数据之前拍一张“旧整岛”。切卡时先让这张旧画面随壳一起
            // 缩放淡出，新材质在下面接上；第一帧就是旧画面，不再出现
            // “旧内容瞬间消失、只剩一张空材质”的硬切。
            Bitmap oldFullSnap = null;
            if (k != Kind.Idle)
            {
                try { oldFullSnap = CaptureLastFrame(); } catch { oldFullSnap = null; }
                if (oldFullSnap == null)
                {
                    // layered 裁剪失败时退回重绘快照，绝不让旧帧变成空卡；
                    // 这一路只在异常/非 layered 下发生，不进入正常切卡热路径。
                    try { oldFullSnap = SnapshotComposite(); } catch { oldFullSnap = null; }
                }
                // 打断上一段动画时也要保留“当前这一帧”作为旧帧：
                // 当前画面本身就是用户正在看的过渡态，叠上去不会跳；
                // 反而直接丢掉会在起点空出一张材质卡。
            }
            if (k == Kind.Idle)
            {
                Collapse();
                return;
            }
            // 多卡之间切换时先拍下旧整岛，新的卡片展开的同时旧画面淡出，
            // 不再出现“旧内容瞬间消失、新内容从 0 长出来”的硬切。
            // 卡与卡之间切换时不再保留旧卡材质残影；旧卡边缘和下半截会在新卡
            // 还没落位时露出来，看起来像两张卡叠在一起。只让新卡随壳缩放，
            // 正文单独淡入，既没有字叠字，也没有旧卡第二层轮廓。
            Bitmap switchBmp = null;
            // 目标如果是单卡瞬时面板（性能/清理/启动/音量），单独走“自然尺寸
            // 新旧卡交接”：先保存旧壳和旧正文，PrepareExtras 清空副卡后再决定是否使用。
            // 旧壳在动画后半段才退，旧正文只原位置短退，避免 4 卡高度瞬间塌成空材质。
            bool cardSwitchPath = k != Kind.Idle && oldKind != Kind.Idle && oldKind != k
                && (k == Kind.Perf || k == Kind.Clean || k == Kind.Launch || k == Kind.Volume);
            Bitmap switchShellSnap = null;
            if (cardSwitchPath)
            {
                try
                {
                    // 旧壳只能带材质，不能带旧正文。高斯/Mica 卡面本身是半透明的，
                    // 如果旧快照里还留着上一张卡的标题/大数字，它会从新卡下面透出来，
                    // 看起来就是“两套字叠在一起”。这里直接拍 materialOnly 旧壳，
                    // 圆角/阴影/旧副卡轮廓保留，旧字全部不进入过渡层。
                    if (oldFullSnap != null) { try { oldFullSnap.Dispose(); } catch { } oldFullSnap = null; }
                    switchShellSnap = SnapshotFull(true);
                }
                catch (Exception ex)
                {
                    Log.W("主卡交接快照失败：" + ex.Message);
                    if (switchShellSnap != null) { try { switchShellSnap.Dispose(); } catch { } switchShellSnap = null; }
                }
            }
            if (oldKind == Kind.Idle || oldKind != k) PrepareExtras(k);
            // ui209：广播/事件触发切主卡时也同步两张独立卡的归属（显示顺序固定，不受主副影响）。
            _dualSecondary = DualPartnerFor(k, _extras);
            if (!DualActive(k))
            {
                _dualAnimActive = false;
                _dualIdleOverlay = false;
                _dualSDelayMs = 0;
                _dualPDelayMs = 0;
                _dualRetargetBoostMs = 0;
            }
            // 旧帧只保留壳/圆角/旧卡轮廓，不把旧标题、旧大数字带进过渡层。
            // 高斯、Mica、XG Flow 的卡面都不是 100% 不透明，旧正文压在新卡下面
            // 会直接透出来；这正是“切卡/展开时两套字叠在一起”的来源。
            if (oldFullSnap != null && !(oldKind == Kind.Idle && DualActive(k)))
            {
                try { oldFullSnap.Dispose(); } catch { }
                oldFullSnap = null;
                try { oldFullSnap = SnapshotFull(true); } catch { oldFullSnap = null; }
            }
            int h = HeightFor(k);
            var r = CalcRect(h, false);
            bool pulse = oldKind != k || oldH != r.Height || (_dualAnimActive && !_dualTargetOpen);
            if (pulse && oldKind == Kind.Idle) r = EnsureExpandedRect(fromRect, r);
            // 卡与卡之间的缝隙不再铺任何连桥。用户看到的那条横线就是
            // DrawExtraGaps 在 8px 透明缝里补出来的阴影条；它既不属于
            // 上面卡也不属于下面卡，切换时最容易变成一条孤立的线。
            _gapBridge = false;
            bool stackSwitch = pulse && oldKind != Kind.Idle && oldKind != k && k != Kind.Idle
                && _extras.Count > 0 && oldFullSnap != null;
            _morphOldMainBase = stackSwitch ? BaseHeight(oldKind) : 0;
            // 新面板自己随壳缩放，旧面板不再参与交叉淡化，避免两套内容同帧叠影。
            Bitmap oldFg = null;
            _kind = k;
            // 如果上一次关闭还没走完就被新事件打断，必须清掉关闭标记，
            // 否则 AnimTick 会继续按 phase1 收缩，最后错误地切回 Idle。
            _collapsePending = false;
            _collapsePhase = 0;
            if (CFG.C.Mode == IslandMode.Hidden)
            {
                _hidden = false;
                _hiddenPinned = false;
                _slideOut = false;
                _slide = 1;
                StopEdgeWatch();
                _revealDrag = false;
            }
            else
            {
                _hidden = false;
            }
            _pressScale = 1.0; _pressTarget = 1.0;
            _ms = 1.0;
            _msVel = 0;
            _msTarget = 1.0;
            if (pulse && DualActive(k) && (_dualAnimActive || oldKind == Kind.Idle || !wasDualBefore))
            {
                // ui212：音乐+传送门双卡的展开/反向接续交给连续弹簧几何。
                if (switchBmp != null) { try { switchBmp.Dispose(); } catch { } switchBmp = null; }
                if (switchShellSnap != null) { try { switchShellSnap.Dispose(); } catch { } switchShellSnap = null; }
                oldFg?.Dispose();
                if (_switchBmp != null) DisposeSwap(ref _switchBmp);
                DisposeCardSwitchSnapshots();
                if (_dualAnimActive)
                {
                    // 关闭途中反向点开：保留当前几何/速度，只把弹簧目标翻回双卡落位。
                    if (oldFullSnap != null) { try { oldFullSnap.Dispose(); } catch { } oldFullSnap = null; }
                    RetargetDual(true);
                }
                else if (oldKind == Kind.Idle)
                {
                    StartDualOpen(fromRect, false, oldFullSnap);
                    oldFullSnap = null;
                }
                else
                {
                    if (oldFullSnap != null) { try { oldFullSnap.Dispose(); } catch { } oldFullSnap = null; }
                    StartDualOpen(fromRect, true, null);
                }
            }
            else if (pulse)
            {
                // 三种形态都走同一套整岛缩放：隐藏模式下从屏幕外缩回，
                // 刘海模式从刘海顶部向下展开，不再出现“只有文字变化”的空动画。
                if (_switchBmp != null) { try { _switchBmp.Dispose(); } catch { } }
                _switchBmp = switchBmp;
                // 目标单卡且旧壳/旧字快照都拿到了，才启用新的自然尺寸交接；
                // 否则回退到旧的整岛快照路径，保证任何异常情况下第一帧仍不是空卡。
                if (cardSwitchPath && switchShellSnap != null
                    && _kind != Kind.Idle && _extras.Count == 0)
                {
                    _morphSwitchShell = switchShellSnap;
                    _morphCardSwitch = true;
                    switchShellSnap = null;
                }
                else
                {
                    if (switchShellSnap != null) { try { switchShellSnap.Dispose(); } catch { } switchShellSnap = null; }
                }
                // 从常驻开启可以带一点回弹；卡与卡之间只做轻微过冲，快速打断时几乎不过冲，
                // 这样来回切卡不会每次都“弹一下”。回弹强度（设置页 0–200%）直接缩放
                // 过冲幅度：0% = 不过冲，100% = 原行为，200% = 双倍。
                double peak = oldKind == Kind.Idle ? BouncePeak(1.12) : BouncePeak(interrupting ? 1.015 : 1.03);
                int dur;
                if (oldKind == Kind.Idle)
                {
                    // ui209：双独立卡要同时下滑展开两张卡，给足 420ms 的观察窗口，不再沿用单卡 240ms 一闪而过。
                    dur = DualActive(k) ? Math.Max(420, CFG.C.AnimMs + 185) : Math.Max(240, CFG.C.AnimMs);
                }
                else if (interrupting && oldKind == k)
                {
                    // 关闭途中反向重开（连点打断）：从当前可见尺寸接续，已经接近全开就快
                    // （~110ms），几乎收没了就稍慢（~180ms）；过冲压到 1% 以内，不弹。
                    int idlePh = UiLen(HeightFor(Kind.Idle));
                    int fullSpan = Math.Max(1, r.Height - idlePh);
                    double frac = Math.Clamp((fromRect.Height - idlePh) / (double)fullSpan, 0.0, 1.0);
                    dur = (int)Math.Round(110 + 70 * (1.0 - frac));
                    peak = BouncePeak(1.008);
                }
                else if (interrupting)
                {
                    dur = Math.Max(180, CFG.C.AnimMs / 2 + 40);
                }
                else
                {
                    dur = Math.Max(300, CFG.C.AnimMs + 160);
                }
                StartPulse(fromRect, r, peak, oldFg, -1, dur, oldFullSnap, stackSwitch, true);
                oldFullSnap = null;
            }
            else
            {
                if (oldFullSnap != null) { try { oldFullSnap.Dispose(); } catch { } oldFullSnap = null; }
                if (switchBmp != null) { try { switchBmp.Dispose(); } catch { } }
                if (switchShellSnap != null) { try { switchShellSnap.Dispose(); } catch { } switchShellSnap = null; }
                oldFg?.Dispose();
                // 可见矩形已经在目标尺寸（例如关闭刚起步、还没离开整卡尺寸就被反向点回）：
                // 不再起新的脉冲，但必须把上一段动画的标记/快照清干净，否则残留的
                // _closePulse / _morph 会让下一帧仍按旧动画的透明曲线画，出现旧帧残影。
                _morph = false;
                _morphOut = false;
                _closePulse = false;
                _closeAfterOpen = false;
                _stackLive = false;
                _stackOut = false;
                _stackFocus = -1;
                _motion = false;
                _pressDrawRect = Rectangle.Empty;
                _growing = false;
                _grow = 1.0;
                _radiusFrom = _radiusTo = RadiusForMode(CFG.C.Mode);
                EnsureLayer(AnimCanvas());
                if (_layerMode) RenderLayer(r);
                else { Bounds = r; SetShape(r.Height); }
                _stableRect = r;
            }
            _t = 0; _expanding = true;
            _showStart = Environment.TickCount64;
            _showHold = Math.Max(0, holdMs);
            Kick();

            StopHold();
            if (holdMs > 0 && !_hover) StartHold(holdMs);

            EnsureTopmost(true);
            if (!_layerMode) InvalidateIsland();
        }

        /// <summary>托盘/IPC 的“显示”：隐藏状态从屏幕外滑回，不再只是把窗口 Visible 置 true。</summary>
        internal void Reveal()
        {
            if (!IsHandleCreated) return;
            if (_gestureMorph || _gestureAnimating) CancelGestureMorph();
            Show();
            StopEdgeWatch();
            _revealDrag = false;
            if (!_hidden && !_slideOut)
            {
                ApplyMode(true);
                return;
            }
            var from = _hidden ? VisualRect() : _slideFromRect;
            _hidden = false;
            _hiddenPinned = true;
            _slideOut = false;
            _slide = 1;
            _motion = false;
            _pressDrawRect = Rectangle.Empty;
            StopHold();
            StartPulse(from, CalcRect(HeightFor(_kind), false), 1.18);
            Kick();
            EnsureTopmost(false);
        }

        // ui205：与用户点按当前展开卡收起的同一条入口（点击收起 + 记住只留紧凑胶囊），
        // 供 ClickIsland 默认分支与 IPC 回归口共用。
        internal void DebugClick(int logicalX, int logicalY)
        {
            ClickIsland(new Point(logicalX, logicalY));
        }

        internal void UserCollapse()
        {
            RememberManualCompact(_kind);
            Collapse();
        }

        internal void Collapse()
        {
            if (_collapsePending || _closePulse) return;      // 已经在关闭途中：再点由 ClickIsland 的取消分支走 Show 重开，不在这里重启收缩
            if (_hidden || _slideOut) return;
            _hiddenPinned = false;
            var fromRect = CurrentVisualRect();
            int oldH = fromRect.Height;
            int idleH = HeightFor(Kind.Idle);
            var idleRect = CalcRect(idleH, false);
            _pressScale = 1.0; _pressTarget = 1.0;

            // 快速连点打断展开：ColorOS 17 的“可打断、从哪来回哪去”。
            // 旧实现要等 _grow 过 0.55 才反向，前半段挂 _closeAfterOpen 让展开先走完再收：
            // 第二下点击看起来像没反应，卡还继续长（连点还互相吞）。现在不管展开到哪一帧，
            // 都立刻从当前可见矩形原路反向：走过的距离越短时长越短（110–180ms），
            // 起步阶段不走 0.90 回弹（否则会看到一下莫名的“凹”）。
            if (_growing && !_closePulse && _kind != Kind.Idle)
            {
                if (_dualAnimActive)
                {
                    // ui212：展开途中收回——保留当前双卡几何和速度，只把弹簧目标切到胶囊。
                    RetargetDual(false);
                    _t = 0; _expanding = false;
                    Kick();
                    StopHold();
                    return;
                }
                int idlePh = UiLen(idleH);
                int fullSpan = Math.Max(1, CalcRect(HeightFor(_kind), false).Height - idlePh);
                double frac = Math.Clamp((oldH - idlePh) / (double)fullSpan, 0.0, 1.0);
                // ui178：打断收起不再“先凹到 0.90 常驻再弹回”，改为一口气单调收拢
                // （走多远收多快，80–150ms，ease-out 起步快、尾巴稳）。旧版凹一下
                // 比常驻还小（270×41）再回弹，快速连点时每一下都在“缩一下再弹”，
                // 还会让下一次重开从一个比常驻更小的空壳起步，观感更差。
                int dur = (int)Math.Round(80 + 70 * frac);
                StartCloseReverse(fromRect, idleRect, dur, false);
                _t = 0; _expanding = false;
                Kick();
                StopHold();
                return;
            }
            if (IsDualNow)
            {
                // ui212：静止双卡收回走同一套连续弹簧几何（底卡先缩回，顶卡再收成胶囊）。
                StartDualClose(fromRect);
                _t = 0; _expanding = false;
                Kick();
                StopHold();
                return;
            }
            if (oldH != UiLen(idleH) || _morph)
            {
                // 常驻态点击后的关闭，按打开动画的反向走：展开→略小于常驻→常驻。
                // 三种形态统一走这一套，刘海/隐藏也不再各自复制一套两段式收缩。
                StartCloseReverse(fromRect, idleRect, IsDualNow ? 320 : 180);
                _t = 0; _expanding = false;
                Kick();
                StopHold();
                return;
            }
            _kind = Kind.Idle;
            _extras.Clear();
            _dualSecondary = Kind.Idle;
            _ms = 1.0;
            _msVel = 0;
            _msTarget = 1.0;
            _grow = 1.0;
            if (_layerMode) EndLayer(idleRect);
            _t = 0; _expanding = false;
            Kick();
            StopHold();
        }

        // ui193：刘海展开的标准宽高比（横向拉长的宽胶囊）与统一设计空间。
        private const double NotchExpandedRatio = 10.8;
        private const float NotchDesignW = 560f;
        private const float NotchDesignH = 52f;

        private static int NotchExpandedLogicalWidth(int logicalH)
        {
            // 默认 52 → 约 562 逻辑宽；矮卡视作细长条，不再回落到 4:1 的方胖块。
            return Math.Max(460, (int)Math.Round(logicalH * NotchExpandedRatio));
        }

        private int LogicalW()
        {
            int h = HeightFor(_kind);
            if (CFG.C.Mode == IslandMode.Notch)
            {
                // ui201：常驻刘海保持 3.45:1 胶囊；展开态复用常驻胶囊模式的
                // ExpandedWidth（320 逻辑起），与 Floating 完全同宽同排版。
                if (h <= Math.Max(18, CFG.C.NotchHeight) + 2) return Math.Max(60, (int)Math.Round(h * 3.45));
                return ExpandedWidth();
            }
            // 这里必须是 96 DPI 逻辑画布宽度，不能再用 CalcRect(...).Width：
            // CalcRect 现在已经乘过 _uiScale，直接拿它会让 DrawContent / 命中 /
            // 快照在高 DPI 下二次放大，正是“窗口和字体一起挤”的根因。
            int logicalW = ExpandedWidth();
            if (h <= IdleBaseHeight() + 2) logicalW = IdleLogicalWidth();
            return logicalW;
        }

        private int LogicalH() => HeightFor(_kind);

        private int PhysicalW() => UiLen(LogicalW());
        private int PhysicalH() => UiLen(LogicalH());

        private Point ToLogical(Point p)
        {
            int lw = LogicalW(), lh = LogicalH();
            var vr = VisualRect();
            int vx = p.X - (vr.Left - Bounds.Left);
            int vy = p.Y - (vr.Top - Bounds.Top);
            int x = vr.Width > 0 ? (int)Math.Round(vx * lw / (double)vr.Width) : vx;
            int y = vr.Height > 0 ? (int)Math.Round(vy * lh / (double)vr.Height) : vy;
            return new Point(x, y);
        }

        /// <summary>
        /// 鼠标消息的客户区坐标先在屏幕坐标里落一次，再按岛的可见矩形换算。
        /// 分层画布四周有一圈透明 padding，直接用客户区坐标减去 Bounds 会在
        /// 高 DPI/阴影区产生偏移，表现为点副卡却命中主卡、点播放键没反应。
        /// </summary>
        private Point EventLogical(MouseEventArgs e)
        {
            try
            {
                var sp = PointToScreen(e.Location);
                var vr = VisualRect();
                int lw = LogicalW(), lh = LogicalH();
                if (vr.Width <= 0 || vr.Height <= 0) return ToLogical(e.Location);
                return new Point(
                    (int)Math.Round((sp.X - vr.Left) * lw / (double)vr.Width),
                    (int)Math.Round((sp.Y - vr.Top) * lh / (double)vr.Height));
            }
            catch { return ToLogical(e.Location); }
        }

        private static Rectangle LerpRect(Rectangle a, Rectangle b, double t)
        {
            t = Math.Max(-0.05, Math.Min(1.22, t));
            return new Rectangle(
                (int)Math.Round(a.Left + (b.Left - a.Left) * t),
                (int)Math.Round(a.Top + (b.Top - a.Top) * t),
                (int)Math.Round(a.Width + (b.Width - a.Width) * t),
                (int)Math.Round(a.Height + (b.Height - a.Height) * t));
        }

        private static Rectangle ScaleRect(Rectangle r, double s)
        {
            int nw = Math.Max(60, (int)Math.Round(r.Width * s));
            int nh = Math.Max(18, (int)Math.Round(r.Height * s));
            int cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;
            return new Rectangle(cx - nw / 2, cy - nh / 2, nw, nh);
        }

        private static Rectangle ScaleRectXY(Rectangle r, double sx, double sy)
        {
            int nw = Math.Max(60, (int)Math.Round(r.Width * sx));
            int nh = Math.Max(18, (int)Math.Round(r.Height * sy));
            int cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;
            return new Rectangle(cx - nw / 2, cy - nh / 2, nw, nh);
        }

        private static double SmoothStep(double edge0, double edge1, double x)
        {
            return IslandMotion.SmoothStep(edge0, edge1, x);
        }

        private int RadiusForMode(IslandMode mode)
        {
            // ui201：刘海常驻胶囊的真实圆角是半高（32→16），展开卡与常驻模式
            // 一样是 22px 大圆角；展开态的圆角由 CardRadius 按 _kind 分流。
            return mode == IslandMode.Notch ? Math.Max(18, CFG.C.NotchHeight) / 2 : 22;
        }

        private int CardRadius()
        {
            // 刘海展开卡 1:1 复用常驻展开的 22px 圆角，不参与三态圆角插值。
            if (CFG.C.Mode == IslandMode.Notch && _kind != Kind.Idle) return 22;
            // 静息/普通开合时直接用当前模式圆角；只有三态几何切换才插值。
            if (!_growing || _radiusFrom == _radiusTo)
                return RadiusForMode(CFG.C.Mode);
            double p = _grow * _grow * (3 - 2 * _grow);
            int r = (int)Math.Round(_radiusFrom + (_radiusTo - _radiusFrom) * p);
            return Math.Max(6, Math.Min(22, r));
        }

        private static Rectangle UnionRect(params Rectangle[] rs)
        {
            int l = int.MaxValue, t = int.MaxValue, r = int.MinValue, b = int.MinValue;
            foreach (var x in rs)
            {
                if (x.Width <= 0 || x.Height <= 0) continue;
                l = Math.Min(l, x.Left); t = Math.Min(t, x.Top);
                r = Math.Max(r, x.Right); b = Math.Max(b, x.Bottom);
            }
            return new Rectangle(l, t, Math.Max(1, r - l), Math.Max(1, b - t));
        }

        private Rectangle VisualRect()
        {
            if (_motion && _pressDrawRect.Width > 0) return _pressDrawRect;
            return CalcRect(HeightFor(_kind), _hidden);
        }

        /// <summary>
        /// 动画画布固定覆盖“所有面板的最大轮廓 + 峰值 + 隐藏位”，一次动画期间绝不改
        /// 窗口大小。旧实现每帧改 Bounds/重设 region，是闪烁和卡顿的最大来源。
        /// </summary>
        private Rectangle AnimCanvas()
        {
            var wa = WorkArea();
            var mon = MonitorArea();
            // 关键：画布高度不再跟着当前面板/副卡数量变化。一次会话内
            // 窗口始终是这张固定最大画布，展开、换卡、加副卡只在同一张
            // DIB 里重绘，再也不需要 SetWindowPos/改窗口尺寸。
            // 这样 DWM 不会在过渡中拿到“旧窗口高度 + 新内容”的半帧，
            // XG Flow / XG Work 也没有机会在窗口 resize 时插入自己的动效。
            // ui201：刘海展开已与常驻展开同尺寸同排版，画布最大高度统一 300，
            // 多卡堆叠（主卡+最多 3 张副卡）也不会被旧 240 高的画布裁掉底部。
            int maxH = 300;
            var baseR = CalcRect(maxH, false);
            var peak = ScaleRect(baseR, 1.22);
            // 隐藏态只按“常驻高度”的滑出位置算，不再用 300 高的最大卡去并集。
            // 之前把 CalcRect(300, true) 并进来，画布会变成 622×1001、y=-483：
            // 这么高又带负原点的分层窗口在 150% 缩放下 UpdateLayeredWindow 直接
            // 报 87，整块画布停在黑色底图上——就是“一打开黑一下，切模式才好”。
            var hidden = (CFG.C.Mode == IslandMode.Hidden || _slideOut)
                ? CalcRect(IdleBaseHeight(), true)
                : Rectangle.Empty;
            var u = UnionRect(baseR, peak, hidden);
            u.Inflate(UiLen(12), UiLen(12));
            // 4K 200%/异形小屏上，固定最大画布的峰值可能比显示器还宽。
            // 画布一旦超出屏幕，UpdateLayeredWindow 的窗口会跑到屏幕外，
            // 命中/裁切/阴影都会偏。这里把画布本身夹进当前显示器。
            int capW = CFG.C.Mode == IslandMode.Notch ? mon.Width : wa.Width;
            int capH = CFG.C.Mode == IslandMode.Notch ? mon.Height : wa.Height;
            if (u.Width > capW) { u.Width = Math.Max(60, capW); u.X = CFG.C.Mode == IslandMode.Notch ? mon.Left : wa.Left; }
            if (u.Height > capH) { u.Height = Math.Max(18, capH); u.Y = CFG.C.Mode == IslandMode.Notch ? mon.Top : wa.Top; }
            if (CFG.C.Mode == IslandMode.Notch)
            {
                if (u.Left < mon.Left) u.X = mon.Left;
                if (u.Right > mon.Right) u.X = mon.Right - u.Width;
            }
            else
            {
                if (u.Left < wa.Left) u.X = wa.Left;
                if (u.Right > wa.Right) u.X = wa.Right - u.Width;
            }
            return u;
        }

        private void StartLayer(Rectangle winRect)
        {
            _layerMode = true;
            _layerWinRect = winRect;
            _lastVisualRect = Rectangle.Empty;   // 新画布/新窗口位置先提交整面
            try { Nat.SetLayered(Handle, true); Nat.ClearRegion(Handle); } catch { }
            Bounds = winRect;
            if (_layerSurface == null || _layerSurface.Width != winRect.Width || _layerSurface.Height != winRect.Height)
            {
                try { _layerSurface?.Dispose(); } catch { }
                try { _fallbackLayerGraphics?.Dispose(); } catch { }
                _fallbackLayerGraphics = null;
                _layerSurface = null;
                _layerBmp = null;
                try
                {
                    _layerSurface = new LayeredSurface(winRect.Width, winRect.Height);
                    _layerBmp = _layerSurface.Bitmap;
                }
                catch (Exception ex)
                {
                    // 极少数显卡/GDI+ 环境创建 DIB 失败时退回旧位图路径，至少保证岛可见。
                    Log.W("分层画布创建失败：" + ex.Message);
                    _layerBmp = new Bitmap(winRect.Width, winRect.Height, PixelFormat.Format32bppPArgb);
                }
            }
            else
            {
                _layerBmp = _layerSurface.Bitmap;
            }
            // 启动时窗口先在屏幕外完成 Show + 首帧提交（见 ForceOffscreen /
            // RestoreOnscreen），这里不再用 SetLayeredWindowAttributes 压 alpha：
            // 实测 LWA_ALPHA 常量 alpha 和 UpdateLayeredWindow 逐像素提交混用，
            // 会让逐像素提交持续返回 87 达 2 秒以上，反而把黑块拖长。
            if (!_bootAlphaSet) _bootAlphaSet = true;
        }

        // 一次动画从开始到结束使用同一张固定画布；只有画布确实不同才重建。
        private void EnsureLayer(Rectangle win)
        {
            if (_layerMode && _layerWinRect == win && _layerBmp != null) return;
            StartLayer(win);
        }

        /// <summary>
        /// layered 画布使用固定 DIB + 常驻 Graphics；每帧只重置状态，不再 new Graphics。
        /// 仅在 LayeredSurface 不可用时退回普通 Bitmap 路径。
        /// </summary>
        private Graphics BeginLayerDraw()
        {
            Graphics g = null;
            try { if (_layerSurface != null) g = _layerSurface.Graphics; } catch { }
            if (g == null && _layerBmp != null)
            {
                // 普通位图兜底路径也缓存 Graphics，避免退化为每帧 new + 不释放。
                if (_fallbackLayerGraphics == null) _fallbackLayerGraphics = Graphics.FromImage(_layerBmp);
                g = _fallbackLayerGraphics;
            }
            if (g == null) return null;
            g.ResetTransform();
            g.ResetClip();
            g.CompositingMode = CompositingMode.SourceOver;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.CompositingQuality = CompositingQuality.Default;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            return g;
        }

        /// <summary>
        /// 渲染入口只做两件事：托管分配计数 + 转给真正的绘制实现。
        /// allocKB 只统计当前线程的托管分配，用来验证“固定画布复用”没有每帧新对象。
        /// </summary>
        /// <summary>
        /// 分层窗口下 Invalidate() 不会进入 OnPaint（画面完全由 UpdateLayeredWindow
        /// 提交），如果直接把状态改了却只 Invalidate，就会留下“数据已变、画面还是
        /// 旧卡”的假死帧。所有状态驱动的重绘统一走这里：常驻用可见矩形重提交。
        /// </summary>
        private void InvalidateIsland()
        {
            if (_layerMode)
            {
                try { RenderLayer(CurrentVisualRect()); }
                catch (Exception ex) { Log.W("分层重绘失败：" + ex.Message); }
            }
            else
            {
                this.Invalidate();
            }
        }

        private void RenderLayer(Rectangle drawAbs)
        {
            long alloc0 = GC.GetAllocatedBytesForCurrentThread();
            try
            {
                RenderLayerCore(drawAbs);
            }
            catch (Exception ex)
            {
                long now = Environment.TickCount64;
                if (now - _lastSafeDrawLog > 1500)
                {
                    _lastSafeDrawLog = now;
                    Log.E("分层提交保护触发：" + ex.Message);
                }
            }
            finally
            {
                long allocated = GC.GetAllocatedBytesForCurrentThread() - alloc0;
                if (allocated < 0) allocated = 0;
                _lastAllocKb = allocated / 1024;
            }
        }

        private void DrawGestureSeedBar(Graphics g, Rectangle r, double alpha)
        {
            if (r.Width < 4 || r.Height < 2 || alpha <= 0.002) return;
            int a = (int)Math.Round(255 * Math.Min(1, alpha));
            if (a <= 1) return;
            int radius = Math.Max(1, Math.Min(4, r.Height / 2));
            using (var path = RoundPath(r, radius))
            using (var fill = new LinearGradientBrush(
                new Rectangle(r.X, r.Y, r.Width, Math.Max(2, r.Height)),
                Color.FromArgb(a, 39, 46, 60), Color.FromArgb(a, 9, 12, 18),
                LinearGradientMode.Vertical))
            {
                g.FillPath(fill, path);
                if (r.Height >= 4)
                {
                    using (var top = new Pen(Color.FromArgb((int)(a * 0.84), 223, 233, 246), 1))
                        g.DrawLine(top, r.Left + radius + 1, r.Top + 0.7f,
                            r.Right - radius - 1, r.Top + 0.7f);
                    using (var glow = new Pen(Color.FromArgb((int)(a * 0.42), 82, 174, 235),
                        Math.Max(1, r.Height / 3)))
                        g.DrawLine(glow, r.Left + radius + 2, r.Bottom - 1.2f,
                            r.Right - radius - 2, r.Bottom - 1.2f);
                }
                using (var border = new Pen(Color.FromArgb((int)(a * 0.46), 140, 172, 202), 1))
                    g.DrawPath(border, path);
            }
        }

        /// <summary>
        /// 手势变形帧：只把一张完整的常驻卡快照按当前矩形做整体缩放。
        /// 壳、描边、文字、状态点来自同一张图，所以任何比例下都是一块完整的岛；
        /// 不做分区回贴，也不在屏幕边缘裁半张卡。
        /// </summary>
        private void RenderGestureMorphCore(Rectangle drawAbs)
        {
            if (!_layerMode || _layerSurface == null || _layerBmp == null) return;
            long t0 = Stopwatch.GetTimestamp();
            var g = BeginLayerDraw();
            if (g == null) return;
            try
            {
                g.Clear(Color.Transparent);
                if (drawAbs.Width > 0 && drawAbs.Height > 0 && _gestureAlpha > 0.002)
                {
                    int ox = drawAbs.Left - _layerWinRect.Left;
                    int oy = drawAbs.Top - _layerWinRect.Top;
                    var dest = new Rectangle(ox, oy, drawAbs.Width, drawAbs.Height);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingMode = CompositingMode.SourceOver;
                    double grow = (_gestureFullRect.Height - _gestureSeedRect.Height) > 0
                        ? (drawAbs.Height - _gestureSeedRect.Height)
                            / (double)(_gestureFullRect.Height - _gestureSeedRect.Height)
                        : 1.0;
                    grow = Math.Max(0, Math.Min(1, grow));
                    // 光带态不再把整卡文字压成 3px 高的糊字：文字随高度快速
                    // 淡出，底部换成一整条带镜面高光/品牌色反光的实心光带。
                    double snapAlpha = _gestureAlpha * SmoothStep(0.06, 0.30, grow);
                    double barAlpha = _gestureAlpha * (1.0 - SmoothStep(0.14, 0.36, grow));
                    if (snapAlpha > 0.002)
                    {
                        var cm = new ColorMatrix();
                        cm.Matrix33 = (float)Math.Max(0, Math.Min(1, snapAlpha));
                        using (var ia = new ImageAttributes())
                        {
                            ia.SetColorMatrix(cm);
                            g.DrawImage(_gestureBmp, dest, 0, 0, _gestureBmp.Width, _gestureBmp.Height,
                                GraphicsUnit.Pixel, ia);
                        }
                    }
                    if (barAlpha > 0.002)
                        DrawGestureSeedBar(g, dest, barAlpha);
                }
                long tc0 = Stopwatch.GetTimestamp();
                _layerSurface.Commit(Handle, _layerWinRect.Left, _layerWinRect.Top, Rectangle.Empty);
                long tc1 = Stopwatch.GetTimestamp();
                long te = Stopwatch.GetTimestamp();
                _renderDrawMs = Stopwatch.GetElapsedTime(t0, tc0).TotalMilliseconds;
                _renderCommitMs = Stopwatch.GetElapsedTime(tc0, tc1).TotalMilliseconds;
                _renderTotalMs = Stopwatch.GetElapsedTime(t0, te).TotalMilliseconds;
                _renderFrames++;
                if (_renderTotalMs > _renderMaxMs) _renderMaxMs = _renderTotalMs;
                long now = Environment.TickCount64;
                if (_renderTotalMs >= 18 && now - _lastSlowRenderLog > 2000)
                {
                    _lastSlowRenderLog = now;
                    Log.W("慢帧：draw=" + _renderDrawMs.ToString("F1")
                        + "ms commit=" + _renderCommitMs.ToString("F1")
                        + "ms total=" + _renderTotalMs.ToString("F1") + "ms dirty=True");
                }
            }
            catch (Exception ex)
            {
                Log.W("手势变形帧失败：" + ex.Message);
            }
            finally
            {
                _lastVisualRect = drawAbs;
            }
        }

        private void RenderLayerCore(Rectangle drawAbs)
        {
            if (!_layerMode || _layerBmp == null) return;
            // 拖动/回弹期间禁用所有静态缓存：卡片被非均匀拉伸，缓存位图套不上去。
            bool softNow = _dragging || _softSettle;
            // 已经滑出屏幕、且没有正在进行的滑出动画：整张画布提交透明。
            // 之前隐藏态仍会走卡片绘制，材质采样失败时整块画布变成不透明黑，
            // 屏幕上就是一条“黑带”，直到切模式才重建。
            if (_hidden && !_slideOut && _slide >= 1 && !_gestureMorph)
            {
                var gh = BeginLayerDraw();
                if (gh != null)
                {
                    gh.Clear(Color.Transparent);
                    _layerSurface?.Commit(Handle, _layerWinRect.Left, _layerWinRect.Top, Rectangle.Empty);
                }
                _lastVisualRect = drawAbs;
                return;
            }
            if (_gestureMorph && _gestureBmp != null)
            {
                RenderGestureMorphCore(drawAbs);
                return;
            }
            // ui209：音乐 + 传送门双独立展开卡走专用合成路径（两张各自完整圆角壳、各自渲染与热区）。
            if (DualActive(_kind))
            {
                RenderDualLayerCore(drawAbs);
                return;
            }
            long t0 = Stopwatch.GetTimestamp();
            long t1 = t0;
            long t2 = t0;
            try
            {
                int lw = PhysicalW(), lh = PhysicalH();
                // 收尾帧整面清：上一次大卡/多卡留在可见矩形外的像素必须由
                // 一次整面提交抹掉，否则会以半透明糊块的形式长期压在桌面上。
                bool entryFull = _needFullFrame;
                if (entryFull) _needFullFrame = false;
                bool forceFull = entryFull || _lastVisualRect.Width <= 0 || _lastVisualRect.Height <= 0;
                // 新画布的第一帧先把整面刷透明，任何分支漏画都不会留下黑底。
                if (forceFull)
                {
                    var g0 = BeginLayerDraw();
                    if (g0 != null) g0.Clear(Color.Transparent);
                }
                Rectangle dirty = forceFull ? new Rectangle(0, 0, _layerBmp.Width, _layerBmp.Height)
                    : LayerDirty(_lastVisualRect, drawAbs);
                // 动画期间窗口在移动/改高，分区提交会让 DWM 短暂合成“只更新了
                // 材质、正文还没到”的半帧（表现为整张卡空白/发灰）。动画和尺寸
                // 变化一律整面清、整面提交，代价只有 340×300 一次拷贝，但绝不会
                // 出现半张旧帧/空壳残留在屏幕上。
                bool fullFrame = _morph || _growing || _motion || _pressActive || _slide < 1
                    || _lastVisualRect != drawAbs
                    // 传送门的鼓包/吸入图标画在卡片矩形之外，只提 dirty 区域会
                    // 留下上一帧的月牙残影，所以投放态一律整面清、整面提交。
                    || _portalDropActive || _portalSwallowAt > 0;
                bool full = fullFrame || dirty.Width >= _layerBmp.Width && dirty.Height >= _layerBmp.Height;

                // 常驻态只有左侧光球在动。整张静态卡面+文字缓存一次，
                // 每帧把整卡从缓存原样回贴，再叠一颗新的光球：不再只更新
                // 左侧 34px 分区。分区回贴在分层窗口边缘会留下一条竖向接缝，
                // 也会让新的玻璃光球看起来像被裁进一只旧式小胶囊里。
                if (!softNow && CanUseIdleCache(drawAbs))
                {
                    bool rebuilt = EnsureIdleBase(drawAbs);
                    bool fullCommit = rebuilt || _lastVisualRect != drawAbs;
                    var ornLocal = new Rectangle(0, 0, Math.Max(1, drawAbs.Width), Math.Max(1, drawAbs.Height));
                    var offX = drawAbs.Left - _layerWinRect.Left;
                    var offY = drawAbs.Top - _layerWinRect.Top;
                    int cx = offX + ornLocal.X, cy = offY + ornLocal.Y;
                    var ornDirty = new Rectangle(cx, cy, ornLocal.Width, ornLocal.Height);

                    {
                        var g = BeginLayerDraw();
                        if (g == null) return;
                        if (fullCommit)
                        {
                            g.Clear(Color.Transparent);
                            g.CompositingMode = CompositingMode.SourceOver;
                            g.InterpolationMode = InterpolationMode.NearestNeighbor;
                            g.PixelOffsetMode = PixelOffsetMode.Half;
                            g.DrawImageUnscaled(_idleBase, offX, offY);
                        }
                        else
                        {
                            // SourceCopy 原样回贴缓存像素，避免透明卡片叠在自身上变暗。
                            g.CompositingMode = CompositingMode.SourceCopy;
                            g.DrawImage(_idleBase, new Rectangle(cx, cy, ornLocal.Width, ornLocal.Height),
                                ornLocal.X, ornLocal.Y, ornLocal.Width, ornLocal.Height, GraphicsUnit.Pixel);
                        }
                        g.CompositingMode = CompositingMode.SourceOver;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.TranslateTransform(offX, offY);
                        DrawIdleOrnaments(g, new Rectangle(0, 0, drawAbs.Width, drawAbs.Height));
                    }

                    t1 = Stopwatch.GetTimestamp();
                    bool ok = _layerSurface != null
                        ? _layerSurface.Commit(Handle, _layerWinRect.Left, _layerWinRect.Top,
                            fullCommit ? Rectangle.Empty : ornDirty)
                        : Nat.PushLayeredBitmap(Handle, _layerBmp, _layerWinRect.Left, _layerWinRect.Top);
                    t2 = Stopwatch.GetTimestamp();
                    if (ok)
                    {
                        _lastVisualRect = drawAbs;
                        _shownMode = CFG.C.Mode;
                        _modeKnown = true;
                    }
                    return;
                }

                // 媒体卡同理：封面/标题/播放键只画一次，每帧只把均衡器、进度、时间和
                // 底部频谱这几个动态区域重新画，静态文字不再参与 30fps 重绘。
                if (!softNow && CanUseMediaCache(drawAbs))
                {
                    bool rebuilt = EnsureMediaBase(drawAbs);
                    bool fullCommit = rebuilt || _lastVisualRect != drawAbs ||
                                      Math.Abs(_ms - 1.0) > 0.001;
                    var dynLocal = MediaDirtyRect(drawAbs);
                    var offX = drawAbs.Left - _layerWinRect.Left;
                    var offY = drawAbs.Top - _layerWinRect.Top;
                    int cx = offX + dynLocal.X, cy = offY + dynLocal.Y;
                    var dynDirty = new Rectangle(cx, cy, dynLocal.Width, dynLocal.Height);

                    {
                        var g = BeginLayerDraw();
                        if (g == null) return;
                        if (fullCommit)
                        {
                            g.Clear(Color.Transparent);
                            g.CompositingMode = CompositingMode.SourceOver;
                            g.InterpolationMode = InterpolationMode.NearestNeighbor;
                            g.PixelOffsetMode = PixelOffsetMode.Half;
                            g.DrawImageUnscaled(_mediaBase, offX, offY);
                        }
                        else
                        {
                            g.CompositingMode = CompositingMode.SourceCopy;
                            g.DrawImage(_mediaBase, new Rectangle(cx, cy, dynLocal.Width, dynLocal.Height),
                                dynLocal.X, dynLocal.Y, dynLocal.Width, dynLocal.Height, GraphicsUnit.Pixel);
                        }
                        g.CompositingMode = CompositingMode.SourceOver;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.TranslateTransform(offX, offY);

                        var m = _media;
                        // 必须和 DrawMedia 里完全同一套几何：旧代码这里写的是
                        // (W-58,12,42,42)，会让缓存路径的进度条比正常路径长 12px，
                        // 时间行也跟着右移——一动一静两套坐标，画面上就是条和字来回跳。
                        var play = new Rectangle(drawAbs.Width - 70, 16, 34, 34);
                        DrawMediaDynamic(g, new Rectangle(0, 0, drawAbs.Width, drawAbs.Height), m, play,
                            Mono, Color.FromArgb(150, 155, 165), AudioHub.CoverColors);
                    }

                    t1 = Stopwatch.GetTimestamp();
                    bool ok = _layerSurface != null
                        ? _layerSurface.Commit(Handle, _layerWinRect.Left, _layerWinRect.Top,
                            fullCommit ? Rectangle.Empty : dynDirty)
                        : Nat.PushLayeredBitmap(Handle, _layerBmp, _layerWinRect.Left, _layerWinRect.Top);
                    t2 = Stopwatch.GetTimestamp();
                    if (ok)
                    {
                        _lastVisualRect = drawAbs;
                        _shownMode = CFG.C.Mode;
                        _modeKnown = true;
                    }
                    return;
                }

                // AI 面板：头像/应用名/任务文字/任务清单/进度条全部静态，工作态
                // 只有右上角 spinner 在动。基图只建一次，每帧只提交 34×34 的转圈。
                if (!softNow && CanUseAiCache(drawAbs))
                {
                    bool rebuilt = EnsureAiBase(drawAbs);
                    bool spinning = _ai != null && _ai.Working;
                    bool fullCommit = rebuilt || _lastVisualRect != drawAbs ||
                                      Math.Abs(_ms - 1.0) > 0.001;
                    var statusLocal = AiStatusRect(new Rectangle(0, 0, drawAbs.Width, drawAbs.Height));
                    var offX = drawAbs.Left - _layerWinRect.Left;
                    var offY = drawAbs.Top - _layerWinRect.Top;
                    int cx = offX + statusLocal.X, cy = offY + statusLocal.Y;
                    var spinDirty = new Rectangle(cx, cy, statusLocal.Width, statusLocal.Height);

                    {
                        var g = BeginLayerDraw();
                        if (g == null) return;
                        if (fullCommit)
                        {
                            g.Clear(Color.Transparent);
                            g.CompositingMode = CompositingMode.SourceOver;
                            g.InterpolationMode = InterpolationMode.NearestNeighbor;
                            g.PixelOffsetMode = PixelOffsetMode.Half;
                            g.DrawImageUnscaled(_aiBase, offX, offY);
                        }
                        else if (spinning)
                        {
                            g.CompositingMode = CompositingMode.SourceCopy;
                            g.DrawImage(_aiBase, new Rectangle(cx, cy, statusLocal.Width, statusLocal.Height),
                                statusLocal.X, statusLocal.Y, statusLocal.Width, statusLocal.Height, GraphicsUnit.Pixel);
                        }
                        else
                        {
                            // 完成态没有动态区域，基图没变就不提交，避免空转刷新。
                            _lastVisualRect = drawAbs;
                            _shownMode = CFG.C.Mode;
                            _modeKnown = true;
                            return;
                        }

                        if (spinning)
                        {
                            g.CompositingMode = CompositingMode.SourceOver;
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.TranslateTransform(offX, offY);
                            DrawSpinner(g, statusLocal, 1.8f, Mono, true);
                        }
                    }

                    t1 = Stopwatch.GetTimestamp();
                    bool ok = _layerSurface != null
                        ? _layerSurface.Commit(Handle, _layerWinRect.Left, _layerWinRect.Top,
                            fullCommit ? Rectangle.Empty : spinDirty)
                        : Nat.PushLayeredBitmap(Handle, _layerBmp, _layerWinRect.Left, _layerWinRect.Top);
                    t2 = Stopwatch.GetTimestamp();
                    if (ok)
                    {
                        _lastVisualRect = drawAbs;
                        _shownMode = CFG.C.Mode;
                        _modeKnown = true;
                    }
                    return;
                }

                // 性能卡只有条形高光/曲线末端呼吸点在动，文字、数值、曲线主体
                // 全部缓存；每帧只回贴三个条形与右侧曲线区域。
                if (!softNow && CanUsePerfCache(drawAbs))
                {
                    bool rebuilt = EnsurePerfBase(drawAbs);
                    bool fullCommit = rebuilt || _lastVisualRect != drawAbs ||
                                      Math.Abs(_ms - 1.0) > 0.001;
                    var dynLocal = PerfDirtyRect(drawAbs);
                    var offX = drawAbs.Left - _layerWinRect.Left;
                    var offY = drawAbs.Top - _layerWinRect.Top;
                    int cx = offX + dynLocal.X, cy = offY + dynLocal.Y;

                    {
                        var g = BeginLayerDraw();
                        if (g == null) return;
                        if (fullCommit)
                        {
                            g.Clear(Color.Transparent);
                            g.CompositingMode = CompositingMode.SourceOver;
                            g.InterpolationMode = InterpolationMode.NearestNeighbor;
                            g.PixelOffsetMode = PixelOffsetMode.Half;
                            g.DrawImageUnscaled(_perfBase, offX, offY);
                        }
                        else
                        {
                            g.CompositingMode = CompositingMode.SourceCopy;
                            g.DrawImage(_perfBase, new Rectangle(cx, cy, dynLocal.Width, dynLocal.Height),
                                dynLocal.X, dynLocal.Y, dynLocal.Width, dynLocal.Height, GraphicsUnit.Pixel);
                        }
                        g.CompositingMode = CompositingMode.SourceOver;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.TranslateTransform(offX, offY);
                        DrawPerfDynamic(g, new Rectangle(0, 0, drawAbs.Width, drawAbs.Height));
                    }

                    t1 = Stopwatch.GetTimestamp();
                    bool ok = _layerSurface != null
                        ? _layerSurface.Commit(Handle, _layerWinRect.Left, _layerWinRect.Top,
                            fullCommit ? Rectangle.Empty : new Rectangle(cx, cy, dynLocal.Width, dynLocal.Height))
                        : Nat.PushLayeredBitmap(Handle, _layerBmp, _layerWinRect.Left, _layerWinRect.Top);
                    t2 = Stopwatch.GetTimestamp();
                    if (ok)
                    {
                        _lastVisualRect = drawAbs;
                        _shownMode = CFG.C.Mode;
                        _modeKnown = true;
                    }
                    return;
                }

                {
                    var g = BeginLayerDraw();
                    if (g == null) return;
                    if (full)
                    {
                        g.Clear(Color.Transparent);
                    }
                    else if (dirty.Width > 0 && dirty.Height > 0)
                    {
                        // 只清上一帧和这一帧的并集，不再整张固定画布 Clear；
                        // 未变化区域保留原像素，后面只提交 dirty 区域。
                        g.CompositingMode = CompositingMode.SourceCopy;
                        using (var clear = new SolidBrush(Color.Transparent))
                            g.FillRectangle(clear, dirty);
                        g.CompositingMode = CompositingMode.SourceOver;
                    }

                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.InterpolationMode = _animRunning
                        ? InterpolationMode.HighQualityBilinear : InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = _animRunning
                        ? CompositingQuality.HighSpeed : CompositingQuality.HighQuality;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                    int dx = drawAbs.Left - _layerWinRect.Left;
                    int dy = drawAbs.Top - _layerWinRect.Top;
                    // 接近屏幕顶部时先画落位预览：松手会吸到哪，拖的时候就要看见。
                    if (_dragging) DrawSoftSnapGhost(g, drawAbs);
                    g.TranslateTransform(dx, dy);
                    // 软体拖拽：捏住哪里就从哪里长。只在拖动的 200~400ms 窗口生效，
                    // 静止时恒为 1:1，不污染任何正常排版。
                    if (softNow &&
                        (Math.Abs(_softSx - 1f) > 0.0015f || Math.Abs(_softSy - 1f) > 0.0015f))
                    {
                        g.TranslateTransform(_softAnchor.X, _softAnchor.Y);
                        g.ScaleTransform(_softSx, _softSy);
                        g.TranslateTransform(-_softAnchor.X, -_softAnchor.Y);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    }
                    if (_morph)
                        RenderMorph(g, drawAbs, lw, lh);
                    else
                    {
                        if (!full && dirty.Width > 0 && dirty.Height > 0)
                        {
                            // 这里已经是 1:1 的物理像素坐标；DrawContent 内部再乘
                            // _uiScale，不能在这一层提前 ScaleTransform，否则高 DPI
                            // 会二次放大、低 DPI 会二次缩小。
                            g.SetClip(new Rectangle(dirty.Left - dx, dirty.Top - dy,
                                dirty.Width, dirty.Height), CombineMode.Replace);
                        }
                        // 展开中：正文固定按最终卡片尺寸排版，壳长多大就露多少。
                        if (_growing && !_closePulse && _pulseEndRect.Width > 0)
                        {
                            _fgLayoutOverride = new Rectangle(
                                _pulseEndRect.Left - drawAbs.Left,
                                _pulseEndRect.Top - drawAbs.Top,
                                _pulseEndRect.Width, _pulseEndRect.Height);
                            try { DrawContent(g, new Rectangle(0, 0, drawAbs.Width, drawAbs.Height)); }
                            finally { _fgLayoutOverride = Rectangle.Empty; }
                        }
                        else
                        {
                            DrawContent(g, new Rectangle(0, 0, drawAbs.Width, drawAbs.Height));
                        }
                    }
                }

                t1 = Stopwatch.GetTimestamp();
                bool committed = _layerSurface != null
                    ? _layerSurface.Commit(Handle, _layerWinRect.Left, _layerWinRect.Top, full ? Rectangle.Empty : dirty)
                    : Nat.PushLayeredBitmap(Handle, _layerBmp, _layerWinRect.Left, _layerWinRect.Top);
                t2 = Stopwatch.GetTimestamp();

                if (committed)
                {
                    _lastVisualRect = drawAbs;
                    _shownMode = CFG.C.Mode;
                    _modeKnown = true;
                }
            }
            catch (Exception ex) { Log.E("分层绘制失败：" + ex.Message); }
            finally
            {
                if (t1 == t0) t1 = Stopwatch.GetTimestamp();
                if (t2 == t0) t2 = Stopwatch.GetTimestamp();
                RecordRender(t0, t1, t2);
            }
        }

        private bool CanIdleCacheAnimate()
        {
            bool settled = Math.Abs(_ms - _msTarget) < 0.0015 &&
                           (Math.Abs(_ms - 1.0) < 0.0015 || Math.Abs(_ms - 1.06) < 0.0015);
            bool hoverSettled = _hover && _pressDrawRect.Width > 0 &&
                                Math.Abs(_ms - 1.06) < 0.0015 &&
                                Math.Abs(_msTarget - 1.06) < 0.0015;
            return _layerMode && _layerSurface != null && _layerBmp != null &&
                   _kind == Kind.Idle && CFG.C.Mode != IslandMode.Notch &&
                   !_morph && !_animRunning && !_hidden && !_slideOut &&
                   !_growing && !_pressActive && !_mouseDown && !_closePulse && settled &&
                   (!_motion || hoverSettled);
        }

        private bool CanUseIdleCache(Rectangle drawAbs)
        {
            // 非 100% DPI 时静态卡面缓存会按物理尺寸建图，而动态装饰仍按逻辑
            // 坐标绘制；这里直接绕过缓存，统一走 DrawContent 的整帧缩放路径，
            // 保证光环、时钟、数字和边框在 125/150/200% 下同一比例。
            if (Math.Abs(_uiScale - 1f) > 0.02f) return false;
            return CanIdleCacheAnimate() && drawAbs.Width > 0 && drawAbs.Height > 0;
        }

        private bool CanMediaCacheAnimate()
        {
            return _layerMode && _layerSurface != null && _layerBmp != null &&
                   _kind == Kind.Media && _media != null && _extras.Count == 0 &&
                   !_morph && !_animRunning && !_hidden && !_slideOut &&
                   !_growing && !_pressActive && !_mouseDown && !_closePulse &&
                   Math.Abs(_ms - 1.0) < 0.0015 && Math.Abs(_msTarget - 1.0) < 0.0015;
        }

        private bool CanUseMediaCache(Rectangle drawAbs)
        {
            if (Math.Abs(_uiScale - 1f) > 0.02f) return false;
            return CanMediaCacheAnimate() && drawAbs.Width > 0 && drawAbs.Height > 0;
        }

        private bool CanUseAiCache(Rectangle drawAbs)
        {
            if (Math.Abs(_uiScale - 1f) > 0.02f) return false;
            if (!_layerMode || _layerSurface == null || _layerBmp == null ||
                _kind != Kind.Ai || _ai == null || _extras.Count > 0 ||
                drawAbs.Width < 170 || drawAbs.Height < 96 ||
                _hidden || _slideOut || _morph ||
                _growing || _pressActive || _mouseDown || _closePulse || _motion ||
                _rel < 1 || Math.Abs(_ms - 1.0) >= 0.0015 ||
                Math.Abs(_msTarget - 1.0) >= 0.0015)
                return false;
            // 工作态的 spinner 会在 ClockTick 里一直把 _animRunning 置真；
            // 那是唯一允许缓存期间保留的“动画”，其余开合形变仍必须走普通路径。
            // 进度/数字正在趋近目标时不能命中缓存，否则会冻在上一格。
            return (!_animRunning || _ai.Working) && !_aiProgAnim.Moving;
        }

        private bool CanUsePerfCache(Rectangle drawAbs)
        {
            if (Math.Abs(_uiScale - 1f) > 0.02f) return false;
            return _layerMode && _layerSurface != null && _layerBmp != null &&
                   _kind == Kind.Perf && _perf != null && _extras.Count == 0 &&
                   drawAbs.Width >= 170 && drawAbs.Height >= 70 &&
                   !_hidden && !_slideOut && !_morph && !_animRunning &&
                   !_growing && !_pressActive && !_mouseDown && !_closePulse && !_motion &&
                   _rel >= 1 && Math.Abs(_ms - 1.0) < 0.0015 &&
                   Math.Abs(_msTarget - 1.0) < 0.0015 &&
                   !_cpuAnim.Moving && !_gpuAnim.Moving && !_ramAnim.Moving;
        }

        private bool EnsureMediaBase(Rectangle drawAbs)
        {
            string key = MediaBaseKey(drawAbs);
            if (_mediaBase != null && _mediaBaseKey == key &&
                _mediaBaseW == drawAbs.Width && _mediaBaseH == drawAbs.Height)
                return false;

            if (_mediaBase != null) { _mediaBase.Dispose(); _mediaBase = null; }
            _mediaBase = new Bitmap(drawAbs.Width, drawAbs.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(_mediaBase))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                _mediaStaticBuild = true;
                try { DrawContent(g, new Rectangle(0, 0, drawAbs.Width, drawAbs.Height)); }
                finally { _mediaStaticBuild = false; }
            }
            _mediaBaseKey = key;
            _mediaBaseW = drawAbs.Width;
            _mediaBaseH = drawAbs.Height;
            return true;
        }

        private string MediaBaseKey(Rectangle r)
        {
            var m = _media;
            string cover = "";
            var cc = AudioHub.CoverColors;
            if (cc != null) for (int i = 0; i < cc.Length; i++) cover += cc[i].ToArgb().ToString("X8");
            return r.Width + "x" + r.Height + "|" + CFG.C.Mode + "|" + CFG.C.Theme + "|" + _mediaHot + "|" +
                   (m == null ? "" : m.Title + "|" + m.Artist + "|" + m.Playing + "|" + m.CanControl + "|" + m.DurationMs) +
                   "|" + cover + "|" + AudioHub.CoverVersion + "|" + _bgVer;
        }

        private Rectangle MediaDirtyRect(Rectangle r)
        {
            var tile = new Rectangle(10, 10, 48, 48);
            var bar = new Rectangle(64, 52, Math.Max(80, r.Width - 64 - 58), Math.Max(20, r.Height - 52 - 3));
            var u = Rectangle.Union(tile, bar);
            u.Intersect(new Rectangle(0, 0, r.Width, r.Height));
            u.Inflate(2, 2);
            u.Intersect(new Rectangle(0, 0, r.Width, r.Height));
            return u;
        }

        private static Rectangle AiStatusRect(Rectangle r)
        {
            bool compact = r.Height < 96;
            int badgeS = compact ? 24 : 30;
            var status = new Rectangle(r.Width - badgeS - (compact ? 12 : 16),
                compact ? (r.Height - badgeS) / 2 : 10, badgeS, badgeS);
            status.Inflate(2, 2);
            status.Intersect(new Rectangle(0, 0, r.Width, r.Height));
            return status;
        }

        private bool EnsureAiBase(Rectangle drawAbs)
        {
            string key = AiBaseKey(drawAbs);
            if (_aiBase != null && _aiBaseKey == key &&
                _aiBaseW == drawAbs.Width && _aiBaseH == drawAbs.Height)
                return false;

            if (_aiBase != null) { _aiBase.Dispose(); _aiBase = null; }
            _aiBase = new Bitmap(drawAbs.Width, drawAbs.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(_aiBase))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                _aiStaticBuild = true;
                try { DrawContent(g, new Rectangle(0, 0, drawAbs.Width, drawAbs.Height)); }
                finally { _aiStaticBuild = false; }
            }
            _aiBaseKey = key;
            _aiBaseW = drawAbs.Width;
            _aiBaseH = drawAbs.Height;
            return true;
        }

        private string AiBaseKey(Rectangle r)
        {
            var a = _ai;
            var sb = new StringBuilder();
            sb.Append(r.Width).Append('x').Append(r.Height)
              .Append('|').Append(CFG.C.Mode).Append('|').Append(CFG.C.Theme)
              .Append('|').Append(_bgVer).Append('|').Append(AudioHub.CoverVersion)
              .Append('|').Append(_media != null && _media.Playing);
            if (a != null)
            {
                sb.Append('|').Append(a.App).Append('|').Append(a.State)
                  .Append('|').Append(a.Task).Append('|').Append(a.StepText)
                  .Append('|').Append(a.Progress).Append('|').Append(a.StepIndex)
                  .Append('|').Append(a.StepTotal).Append('|').Append(a.Icon == null ? 0 : a.Icon.GetHashCode());
                if (a.Tasks != null)
                    for (int i = 0; i < a.Tasks.Count; i++)
                        sb.Append('|').Append(a.Tasks[i].Name).Append('~')
                          .Append(a.Tasks[i].Step).Append('~').Append(a.Tasks[i].Done);
            }
            return sb.ToString();
        }

        private bool EnsurePerfBase(Rectangle drawAbs)
        {
            string key = PerfBaseKey(drawAbs);
            if (_perfBase != null && _perfBaseKey == key &&
                _perfBaseW == drawAbs.Width && _perfBaseH == drawAbs.Height)
                return false;

            if (_perfBase != null) { _perfBase.Dispose(); _perfBase = null; }
            _perfBase = new Bitmap(drawAbs.Width, drawAbs.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(_perfBase))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                _perfStaticBuild = true;
                try { DrawContent(g, new Rectangle(0, 0, drawAbs.Width, drawAbs.Height)); }
                finally { _perfStaticBuild = false; }
            }
            _perfBaseKey = key;
            _perfBaseW = drawAbs.Width;
            _perfBaseH = drawAbs.Height;
            return true;
        }

        private string PerfBaseKey(Rectangle r)
        {
            var p = _perf;
            var sb = new StringBuilder();
            sb.Append(r.Width).Append('x').Append(r.Height)
              .Append('|').Append(CFG.C.Mode).Append('|').Append(CFG.C.Theme)
              .Append('|').Append(_bgVer).Append('|').Append(AudioHub.CoverVersion)
              .Append('|').Append(_media != null && _media.Playing);
            if (p != null)
            {
                sb.Append('|').Append(p.Cpu).Append('|').Append(p.Gpu).Append('|').Append(p.Ram)
                  .Append('|').Append(p.Battery).Append('|').Append(p.Ac).Append('|').Append(p.Plan);
            }
            sb.Append("|C:").Append(string.Join(",", _cpuHist))
              .Append("|G:").Append(string.Join(",", _gpuHist))
              .Append("|R:").Append(string.Join(",", _ramHist));
            return sb.ToString();
        }

        private Rectangle PerfDirtyRect(Rectangle r)
        {
            int bw = Math.Max(120, r.Width - 192);
            int sparkW = Math.Max(36, r.Width - (22 + bw) - 32);
            var u = Rectangle.Empty;
            int[] ys = { 22, 54, 82 };
            for (int i = 0; i < ys.Length; i++)
            {
                var bar = new Rectangle(22, ys[i] + 18, bw, 5);
                var spark = new Rectangle(22 + bw + 10, ys[i] + 9, sparkW, 16);
                u = u.IsEmpty ? Rectangle.Union(bar, spark) : Rectangle.Union(u, Rectangle.Union(bar, spark));
            }
            u.Inflate(2, 2);
            u.Intersect(new Rectangle(0, 0, r.Width, r.Height));
            return u;
        }

        private void DrawPerfDynamic(Graphics g, Rectangle r)
        {
            var p = _perf;
            if (p == null) return;
            int bw = Math.Max(120, r.Width - 192);
            int sparkW = Math.Max(36, r.Width - (22 + bw) - 32);
            int[] ys = { 22, 54, 82 };
            int[] vals = { p.Cpu, p.Gpu, p.Ram };
            var hists = new[] { _cpuHist, _gpuHist, _ramHist };
            for (int i = 0; i < ys.Length; i++)
            {
                int v = vals[i];
                var hist = hists[i];
                var bar = new Rectangle(22, ys[i] + 18, bw, 5);
                if (v >= 0)
                {
                    int fw = Math.Max(1, (int)(bar.Width * Math.Min(100, v) / 100.0));
                    double t = (Environment.TickCount64 % 1800) / 1800.0;
                    int sx = bar.X + (int)(t * Math.Max(1, fw - 12));
                    using (var b = new SolidBrush(Color.FromArgb(48, 255, 255, 255)))
                        DrawRound(g, b, new Rectangle(sx, bar.Y, Math.Min(12, fw), bar.Height), 3);
                }
                if (hist == null || hist.Count < 2) continue;
                var spark = new Rectangle(22 + bw + 10, ys[i] + 9, sparkW, 16);
                float lx = spark.Right;
                float ly = spark.Bottom - spark.Height * Math.Max(0, Math.Min(100, hist[hist.Count - 1])) / 100f;
                int pulse = (int)(3 + 2 * Math.Abs(Math.Sin(Environment.TickCount64 / 600.0)));
                using (var b = new SolidBrush(Color.FromArgb(120, Mono)))
                    g.FillEllipse(b, lx - pulse, ly - pulse, pulse * 2, pulse * 2);
                using (var b = new SolidBrush(Mono))
                    g.FillEllipse(b, lx - 1.8f, ly - 1.8f, 3.6f, 3.6f);
            }
        }

        private bool EnsureIdleBase(Rectangle drawAbs)
        {
            string key = IdleBaseKey(drawAbs);
            if (_idleBase != null && _idleBaseKey == key &&
                _idleBaseW == drawAbs.Width && _idleBaseH == drawAbs.Height)
                return false;

            if (_idleBase != null) { _idleBase.Dispose(); _idleBase = null; }
            _idleBase = new Bitmap(drawAbs.Width, drawAbs.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(_idleBase))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                _idleStaticBuild = true;
                try { DrawContent(g, new Rectangle(0, 0, drawAbs.Width, drawAbs.Height)); }
                finally { _idleStaticBuild = false; }
            }
            _idleBaseKey = key;
            _idleBaseW = drawAbs.Width;
            _idleBaseH = drawAbs.Height;
            return true;
        }

        private string IdleBaseKey(Rectangle r)
        {
            // ui205：紧凑胶囊的静态内容（图标种类、百分比/电量文字）必须进缓存键，
            // 否则 100% DPI 走缓存时解压 45%→46% 或换成音频图标，基图不会重建。
            var active = ActiveContentKinds();
            var items = CompactItems();
            string labels = "";
            for (int i = 0; i < items.Count; i++) labels += items[i].Kind + ":" + (items[i].Kind == Kind.Clock ? "clock" : items[i].Text) + "|";
            string dyn = (_ai != null && _ai.Icon != null ? "aiI" : "") + (_extractIcon != null ? "exI" : "") +
                         (_media != null && _media.Playing ? "play" : "paused") + (_device != null ? "d" + _device.Glyph + _device.Battery : "");
            return r.Width + "x" + r.Height + "|" + CFG.C.Mode + "|" + CFG.C.Theme + "|" +
                   _hover + "|" + labels + "|" + dyn + "|" + string.Join(",", active) + "|" + _bgVer;
        }

        private Rectangle LayerDirty(Rectangle previousAbs, Rectangle currentAbs)
        {
            var win = _layerWinRect;
            var prev = new Rectangle(previousAbs.X - win.X, previousAbs.Y - win.Y,
                Math.Max(0, previousAbs.Width), Math.Max(0, previousAbs.Height));
            var cur = new Rectangle(currentAbs.X - win.X, currentAbs.Y - win.Y,
                Math.Max(0, currentAbs.Width), Math.Max(0, currentAbs.Height));
            var u = prev.IsEmpty ? cur : Rectangle.Union(prev, cur);
            // 抗锯齿/缩放会在轮廓外溢 1–2px，多清一点避免边缘残影。
            u.Inflate(3, 3);
            u.Intersect(new Rectangle(0, 0, _layerBmp.Width, _layerBmp.Height));
            return u;
        }

        private void RecordRender(long t0, long t1, long t2)
        {
            double draw = Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds;
            double commit = Stopwatch.GetElapsedTime(t1, t2).TotalMilliseconds;
            double total = draw + commit;
            _renderDrawMs = draw;
            _renderCommitMs = commit;
            _renderTotalMs = total;
            _renderFrames++;
            if (total > _renderMaxMs) _renderMaxMs = total;
            // 指数平滑给帧率调度器用：偶发一帧慢不立刻降帧，连续慢才降到 30/20fps。
            _renderEmaMs = _renderEmaMs <= 0 ? total : _renderEmaMs * 0.82 + total * 0.18;

            long now = Environment.TickCount64;
            if (_fpsWindowAt == 0) { _fpsWindowAt = now; _fpsFrames = 0; }
            _fpsFrames++;
            long span = now - _fpsWindowAt;
            if (span >= 1000)
            {
                _renderFps = _fpsFrames * 1000.0 / span;
                _fpsFrames = 0;
                _fpsWindowAt = now;
            }
            if (total > 18 && now - _lastSlowRenderLog > 2000)
            {
                _lastSlowRenderLog = now;
                Log.W("慢帧：draw=" + draw.ToString("F1") + "ms commit=" + commit.ToString("F1")
                    + "ms total=" + total.ToString("F1") + "ms dirty=" + (_lastVisualRect.Width > 0));
            }
        }

        private Rectangle MorphOldDest(Rectangle drawAbs)
        {
            // 展开时旧快照如果直接拉满新高度，会把旧标题/数字纵向拉长，
            // 88ms 这一帧会明显看到“+1965 MB”被抻大。旧帧保持原尺寸、
            // 顶部对齐、水平居中，只让它淡出；新壳由下面的新材质接管。
            if (_morphOldFull == null) return drawAbs;
            bool expanding = (_pulseEndRect.Width > _pulseFromRect.Width + 2)
                          || (_pulseEndRect.Height > _pulseFromRect.Height + 2);
            if (expanding
                && drawAbs.Width >= _morphOldFull.Width - 2
                && drawAbs.Height >= _morphOldFull.Height - 2)
            {
                // 注意：这里是绘制缓冲区的局部坐标，不能带 drawAbs 的屏幕 X/Y；
                // 带出去会把旧帧画到 775,8 的缓冲区外，整段动画只剩空材质。
                int x = (drawAbs.Width - _morphOldFull.Width) / 2;
                return new Rectangle(x, 0, _morphOldFull.Width, _morphOldFull.Height);
            }
            return new Rectangle(0, 0, drawAbs.Width, drawAbs.Height);
        }

        private RenderScratch EnsureStackScratch(int lw, int lh)
        {
            if (_stackScratch == null)
                _stackScratch = new RenderScratch(Math.Max(400, CFG.C.Width + 80), 448);
            _stackScratch.Ensure(lw, lh);
            return _stackScratch;
        }

        private void RenderStackMorph(Graphics g, Rectangle drawAbs, int lw, int lh)
        {
            try
            {
                // 整栈换主卡：新栈不能一上来就露出完整高度。旧主卡还占着
                // 0..oldMain 的顶部区域，下面的新副卡区若立刻铺满，会在旧卡
                // 下方留出一大块“没有字的深色空壳”，用户看到的就是断开。
                // 这里让新栈从旧主卡高度开始向下长出，底部始终带圆角收边，
                // 旧主卡退场时新栈刚好接管，随后再长到完整目标高度。
                int revealH = lh;
                if (_morphStackSwitch)
                {
                    int fromH = Math.Max(1, Math.Min(lh, _morphOldMainBase > 0
                        ? UiLen(_morphOldMainBase) : UiLen(BaseHeight(_kind))));
                    double e = SmoothStep(0.08, 0.60, _grow);
                    revealH = (int)Math.Round(fromH + (lh - fromH) * e);
                    revealH = Math.Max(1, Math.Min(lh, revealH));
                    // 新栈下方那张副卡还没长到能完整显示文字时，壳先停在主卡
                    // 高度。否则 60–120ms 会出现一块没有字的深色空壳，用户看到
                    // 的就是“断开”。等第一张副卡能整行放下时再一次性让壳长到
                    // 目标高度，副卡文字和壳底在同一帧到位。
                    int holdH = Math.Max(1, Math.Min(lh, UiLen(BaseHeight(_kind))));
                    int needH = holdH + 8 + 38;
                    if (_grow < 0.22)
                        revealH = Math.Min(revealH, fromH);
                    else if (revealH < needH)
                        revealH = holdH;
                }
                var rect = new Rectangle(0, 0, lw, revealH);
                var scratch = EnsureStackScratch(lw, lh);
                var stackBmp = scratch.Material;
                var stackFg = scratch.Foreground;

                // 材质和正文分开合成：材质保持不透明，正文单独淡入。
                // 整张岛一起降透明度会把桌面上的字透出来，看起来也像字叠字。
                bool oldSuppress = _suppressForeground;
                _suppressForeground = true;
                try
                {
                    var sg = scratch.BeginMaterial();
                    if (sg != null)
                    {
                        DrawContent(sg, rect);
                    }
                }
                finally
                {
                    _suppressForeground = oldSuppress;
                }

                bool oldGap = _suppressGap;
                _suppressGap = true;
                try
                {
                    var sg = scratch.BeginForeground();
                    if (sg != null) DrawForegroundPhysical(sg, rect);
                }
                finally
                {
                    _suppressGap = oldGap;
                }

                // 收缩方向（删副卡/多卡关闭）时，新卡按目标布局的自然高度画，
                // 不铺到当前还很高的壳上；否则最后一张副卡会被纵向拉长/挤压。
                // 旧整岛放在新卡下面，只被壳裁底，不参与缩放，删掉的那张卡会
                // 随壳一起自然收掉，不会提前消失，也不会把剩余卡挤成影子。
                // 展开/收缩都按目标布局的自然高度画：窗口矩形只负责裁掉还没
                // 长出来的部分，绝不把整组卡纵向压进当前较矮的窗口。之前
                // dest 用 drawAbs.Height 会把主卡压扁、圆角被裁平，副卡跟着
                // 重叠，是加卡中段“卡被挤在一起”的根因。
                bool shrinking = drawAbs.Height > lh + 2 && !_morphStackSwitch;
                var dest = new Rectangle(0, 0, Math.Max(1, drawAbs.Width), Math.Max(1, revealH));

                // 新材质先铺底；旧卡（被删的、往上挪的）全部压在材质上方，
                // 否则新布局的卡面会立即盖住旧卡，看起来像旧卡“瞬间消失”。
                // 新材质压到 99%：切换早期也不让桌面正文透出来，淡入只保留极轻的一层。
                double tMat = Math.Max(0, Math.Min(0.48, _grow));
                float matAlpha = (float)(0.99 + 0.01 * SmoothStep(0.0, 0.48, tMat));
                if (matAlpha < 0.995f || shrinking)
                    DrawImageAlphaPart(g, stackBmp, dest, lw, revealH, matAlpha);
                else
                    g.DrawImage(stackBmp, dest, 0, 0, lw, revealH, GraphicsUnit.Pixel);

                // 关闭多卡时，先铺目标常驻胶囊材质，旧卡面淡出后不会透出桌面；
                // 它的正文在最后 40% 淡入，避免最后一帧从面板文字直接跳成居中文案。
                if (_closePulse) DrawCloseTargetUnderlay(g, drawAbs);

                int mainH = Math.Min(lh, Math.Max(1, UiLen(BaseHeight(_kind))));
                int mainDestH = Math.Min(revealH, mainH);

                // 展开方向仍让旧整岛覆盖在新材质上方做 0–30% 退场；
                // 收缩方向旧整岛已经在下面，不能再叠一次。
                if (!shrinking && _morphOldFull != null && !_morphStackSwitch)
                {
                    float oldA = (float)IslandMotion.OldAlpha(_grow);
                    if (oldA > 0.01f)
                    {
                        var oldDest = MorphOldDest(drawAbs);
                        // 旧整岛里的主卡正文不能再露出来：新主卡已经铺满。
                        // 但旧主卡底边也不能在新主卡下面留一条“旧卡残边”，
                        // 所以裁切点取 max(新主卡底, 旧主卡底)，只保留旧副卡区。
                        int oldMainDestH = 0;
                        if (_morphStackSwitch && _morphOldMainBase > 0)
                        {
                            oldMainDestH = (int)Math.Round(
                                UiLen(_morphOldMainBase) * oldDest.Height / (double)Math.Max(1, _morphOldFull.Height));
                        }
                        int clipTop = Math.Max(mainDestH, oldMainDestH);
                        var stOldTop = g.Save();
                        g.SetClip(new Rectangle(0, clipTop, dest.Width,
                            Math.Max(1, dest.Height - clipTop)), CombineMode.Intersect);
                        DrawImageAlpha(g, _morphOldFull, oldDest, oldA);
                        g.Restore(stOldTop);
                    }
                }

                // 主卡换人不能被旧帧的 24% 早退切成硬切：旧主卡在同一个
                // 主卡区域里向上让位并淡出，新主卡从下方 8px 接上。
                // 两套正文不同时停在同一基线，不会出现双字重影。
                float oldMainA = 0f;
                int oldMainDY = 0;
                if (_morphStackSwitch && _morphOldFull != null)
                {
                    // 旧主卡先退、新主卡后进，两段不重叠。之前旧卡淡出到 22%
                    // 时新卡已经从 20% 开始淡入，两套标题/进度在同一基线交叉，
                    // 看起来就是“元素自己叠在一起”。现在旧卡 0–12% 退干净，
                    // 新卡 14–30% 再接上，中间只隔一帧空材质，不会双字重影。
                    float e = (float)SmoothStep(0.0, 0.12, _grow);
                    oldMainA = 1f - e;
                    oldMainDY = (int)Math.Round(-e * 18.0);
                    if (oldMainA > 0.01f)
                    {
                        var oldDest = MorphOldDest(drawAbs);
                        int srcH = Math.Min(UiLen(_morphOldMainBase), _morphOldFull.Height);
                        int dstH = (int)Math.Round(srcH * oldDest.Height / (double)Math.Max(1, _morphOldFull.Height));
                        if (srcH > 2 && dstH > 2)
                        {
                            var stOldMain = g.Save();
                            g.SetClip(new Rectangle(0, 0, dest.Width, Math.Max(1, mainDestH)),
                                CombineMode.Intersect);
                            DrawImageAlphaCrop(g, _morphOldFull,
                                new Rectangle(0, oldMainDY, dest.Width, dstH),
                                new Rectangle(0, 0, _morphOldFull.Width, srcH), oldMainA);
                            g.Restore(stOldMain);
                        }
                    }
                }

                // 主卡正文始终满亮度：无论加减副卡，主卡都不能先空一下。
                // 关闭反向是例外：旧面板标题/进度要在窗口收到胶囊大小前先退，
                // 让目标常驻正文接上，而不是最后一帧硬切。
                // 整栈换主卡时配合上面的旧主卡让位，新主卡从下方接上。
                float stackMainA = _closePulse
                    ? (float)(1 - SmoothStep(0.06, 0.34, _grow))
                    : 1f;
                int stackMainDY = 0;
                if (_morphStackSwitch)
                {
                    float e = (float)SmoothStep(0.14, 0.30, _grow);
                    stackMainA = e;
                    stackMainDY = (int)Math.Round((1f - e) * 16.0);
                }
                if (stackMainA > 0.01f)
                {
                    var stMain = g.Save();
                    g.SetClip(new Rectangle(0, 0, dest.Width, Math.Max(1, mainDestH)));
                    DrawImageAlphaCrop(g, stackFg,
                        new Rectangle(0, stackMainDY, dest.Width, Math.Min(dest.Height, mainDestH)),
                        new Rectangle(0, 0, lw, mainH), stackMainA);
                    g.Restore(stMain);
                }

                if (shrinking)
                {
                    var stOld = g.Save();
                    g.SetClip(new Rectangle(0, 0, dest.Width, Math.Max(1, drawAbs.Height)));

                    if (_morphRemovedCard != null)
                    {
                        float removedA = (float)(1 - SmoothStep(0.04, 0.62, _grow));
                        if (removedA > 0.01f)
                        {
                            var rr = new Rectangle(0, _morphRemovedRect.Y, dest.Width, _morphRemovedRect.Height);
                            DrawImageAlpha(g, _morphRemovedCard, rr, removedA);
                        }
                    }

                    // 仍保留的副卡从旧位置整体滑到新位置，卡面高度不变，
                    // 不做任何纵向缩放；滑到位后再让新正文接上。
                    float slide = (float)SmoothStep(0.12, 0.80, _grow);
                    float oldExtraA = (float)(1 - SmoothStep(0.04, 0.30, _grow));
                    foreach (var s in _morphExtraSnaps)
                    {
                        if (s.Bmp == null || oldExtraA <= 0.01f) continue;
                        int y = (int)Math.Round(s.OldTop + (s.NewTop - s.OldTop) * slide);
                        var rr = new Rectangle(0, y, dest.Width, s.Bmp.Height);
                        DrawImageAlpha(g, s.Bmp, rr, oldExtraA);
                    }
                    g.Restore(stOld);

                    float newExtraA = (float)SmoothStep(0.80, 0.96, _grow);
                    if (newExtraA > 0.01f && dest.Height > mainDestH)
                    {
                        int extraDestH = dest.Height - mainDestH;
                        int extraSrcH = Math.Max(1, revealH - mainH);
                        DrawImageAlphaCrop(g, stackFg,
                            new Rectangle(0, mainDestH, dest.Width, extraDestH),
                            new Rectangle(0, mainH, lw, extraSrcH), newExtraA);
                    }
                }
                else
                {
                    // 加副卡时主卡和原副卡的正文都没有换内容，保持满亮度；
                    // 新副卡自己的高度从 0 长上来，DrawForeground 会在
                    // 30px 之后按高度淡入，不需要再让整组文字一起闪一下。
                    if (dest.Height > mainDestH)
                    {
                        int extraDestH = dest.Height - mainDestH;
                        int extraSrcH = Math.Max(1, revealH - mainH);
                        DrawImageAlphaCrop(g, stackFg,
                            new Rectangle(0, mainDestH, dest.Width, extraDestH),
                            new Rectangle(0, mainH, lw, extraSrcH), 1f);
                    }
                }
                if (_closePulse) DrawCloseTargetOverlay(g, drawAbs);
            }
            catch (Exception ex)
            {
                Log.W("多卡实时合成失败：" + ex.Message);
            }
        }

        // ---------- ui209：音乐 + 传送门 · 双独立展开卡 ----------
        private void RenderDualLayerCore(Rectangle drawAbs)
        {
            long t0 = Stopwatch.GetTimestamp();
            long t1 = t0, t2 = t0;
            try
            {
                _needFullFrame = false;
                var g = BeginLayerDraw();
                if (g == null) return;
                // 两张卡 + 透明缝每帧整面重画：画布只有 622×585，避免增量提交留下旧壳残影。
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                int dx = drawAbs.Left - _layerWinRect.Left;
                int dy = drawAbs.Top - _layerWinRect.Top;
                g.TranslateTransform(dx, dy);
                RenderDual(g, drawAbs);
                t1 = Stopwatch.GetTimestamp();
                bool ok = _layerSurface != null
                    ? _layerSurface.Commit(Handle, _layerWinRect.Left, _layerWinRect.Top, Rectangle.Empty)
                    : Nat.PushLayeredBitmap(Handle, _layerBmp, _layerWinRect.Left, _layerWinRect.Top);
                t2 = Stopwatch.GetTimestamp();
                if (ok)
                {
                    _lastVisualRect = drawAbs;
                    _shownMode = CFG.C.Mode;
                    _modeKnown = true;
                }
            }
            catch (Exception ex) { Log.E("双卡分层绘制失败：" + ex.Message); }
            finally
            {
                if (t1 == t0) t1 = Stopwatch.GetTimestamp();
                if (t2 == t0) t2 = Stopwatch.GetTimestamp();
                RecordRender(t0, t1, t2);
            }
        }

        private static void EnsureDualBmp(ref Bitmap bmp, int w, int h)
        {
            w = Math.Max(1, w); h = Math.Max(1, h);
            if (bmp != null && bmp.Width == w && bmp.Height == h) return;
            try { bmp?.Dispose(); } catch { }
            bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        }

        private static Rectangle OffsetRectY(Rectangle r, int dy)
        {
            return r.IsEmpty ? r : new Rectangle(r.X, r.Y + dy, r.Width, r.Height);
        }

        /// <summary>
        /// 把单张卡按完整卡面渲染进离屏位图（临时清掉副卡，绝不走 stacked 连续壳），
        /// 同时记录它在整岛逻辑坐标里的热区（卡片顶部 topLog 偏移）。
        /// 动画帧与静止帧共用同一张完整卡精灵，文字/图标不会被壳形变拉伸或裁成半截。
        /// </summary>
        private void RenderDualCardSprite(Bitmap bmp, Kind kind, int wLog, int hLog, int topLog)
        {
            if (bmp == null) return;
            using (var gs = Graphics.FromImage(bmp))
            {
                gs.ResetTransform();
                gs.CompositingMode = CompositingMode.SourceOver;
                gs.SmoothingMode = SmoothingMode.AntiAlias;
                gs.InterpolationMode = InterpolationMode.HighQualityBicubic;
                gs.PixelOffsetMode = PixelOffsetMode.HighQuality;
                gs.CompositingQuality = CompositingQuality.HighQuality;
                gs.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                gs.Clear(Color.Transparent);
                var oldKind = _kind;
                var oldDual = _dualSecondary;
                var savedExtras = new List<Kind>(_extras);
                bool oldG = _growing, oldM = _morph, oldCP = _closePulse, oldOut = _morphOut;
                var oldFg = _fgLayoutOverride;
                int oldDW = _detachCardW, oldDH = _detachCardH;
                try
                {
                    _kind = kind;
                    _extras.Clear();
                    _dualSecondary = Kind.Idle;
                    _growing = false; _morph = false; _closePulse = false; _morphOut = false;
                    _fgLayoutOverride = Rectangle.Empty;
                    _detachCardW = wLog;
                    _detachCardH = hLog;
                    DrawContent(gs, new Rectangle(0, 0, bmp.Width, bmp.Height));
                }
                finally
                {
                    _kind = oldKind;
                    _dualSecondary = oldDual;
                    _extras.Clear();
                    _extras.AddRange(savedExtras);
                    _growing = oldG; _morph = oldM; _closePulse = oldCP; _morphOut = oldOut;
                    _fgLayoutOverride = oldFg;
                    _detachCardW = oldDW;
                    _detachCardH = oldDH;
                }
            }
            if (kind == Kind.Media)
            {
                _dualMediaPrevRect = OffsetRectY(_mediaPrevRect, topLog);
                _dualMediaPlayRect = OffsetRectY(_mediaPlayRect, topLog);
                _dualMediaNextRect = OffsetRectY(_mediaNextRect, topLog);
                _dualMediaBarRect = OffsetRectY(_mediaBarRect, topLog);
            }
            else if (kind == Kind.Portal)
            {
                _dualPortalClearRect = OffsetRectY(_portalClearRect, topLog);
                _dualPortalMoreRect = OffsetRectY(_portalMoreRect, topLog);
                _dualPortalRows.Clear();
                for (int i = 0; i < _portalRows.Count; i++) _dualPortalRows.Add(OffsetRectY(_portalRows[i], topLog));
                _dualPortalDelRects.Clear();
                for (int i = 0; i < _portalDelRects.Count; i++) _dualPortalDelRects.Add(OffsetRectY(_portalDelRects[i], topLog));
            }
        }

        private static double DualSpring(double t) => DualSpringTuned(t, 0.80, 8.5);

        /// <summary>标准欠阻尼二阶阶跃响应：不同 ζ / ωn 组合出快慢、回弹幅度不同的弹簧手感。</summary>
        private static double DualSpringTuned(double t, double zeta, double wn)
        {
            if (t <= 0) return 0;
            if (t >= 1) return 1;
            double wd = wn * Math.Sqrt(1.0 - zeta * zeta);
            double sigma = zeta * wn;
            return 1.0 - Math.Exp(-sigma * t) * (Math.Cos(wd * t) + (sigma / wd) * Math.Sin(wd * t));
        }

        private static Rectangle DualFitRect(double cx, double top, double w, double h)
        {
            return new Rectangle(
                (int)Math.Round(cx - w / 2.0),
                (int)Math.Round(top),
                Math.Max(1, (int)Math.Round(w)),
                Math.Max(1, (int)Math.Round(h)));
        }

        private static void DrawDualSpriteInRect(Graphics g, Bitmap bmp, Rectangle r, float alpha)
        {
            if (bmp == null || alpha <= 0.004f || r.Width < 1 || r.Height < 1) return;
            if (alpha >= 0.996f && r.Width == bmp.Width && r.Height == bmp.Height)
                g.DrawImageUnscaled(bmp, r.X, r.Y);
            else
                DrawImageAlpha(g, bmp, r, alpha);
        }

        /// <summary>
        /// ui210 双卡展开（从常驻胶囊）：分两拍错峰。
        /// 第一拍顶卡（音乐）先拉宽再落高、带轻过冲回弹；第二拍底卡（传送门）从顶卡背后滞后钻出，
        /// 边下滑边撑开自己的高度和缝隙，弹簧回弹比顶卡更明显。
        /// </summary>
        private void DrawDualOpenMorph(Graphics g, Rectangle drawAbs, Rectangle pillAbs, Rectangle mediaRect, Rectangle portalRect, double t)
        {
            if (_dualBmpPrimary == null || _dualBmpSecondary == null) return;
            int px = pillAbs.Left - drawAbs.Left, py = pillAbs.Top - drawAbs.Top;
            int pw = pillAbs.Width, ph = pillAbs.Height;
            if (pw < 2 || ph < 2) return;
            int gp = Math.Max(1, portalRect.Y - (mediaRect.Y + mediaRect.Height));

            // 第一拍：顶卡 0~0.60 完成弹性展开（宽度略领先高度）。
            double uTop = Math.Clamp(t / 0.60, 0.0, 1.0);
            double sw = DualSpringTuned(uTop, 0.68, 8.2);
            double sh = DualSpringTuned(uTop, 0.75, 7.8);
            double pillCx = px + pw / 2.0;
            double finCx = mediaRect.X + mediaRect.Width / 2.0;
            double topCx = pillCx + (finCx - pillCx) * sw;
            double topW = pw + (mediaRect.Width - pw) * sw;
            double topH = ph + (mediaRect.Height - ph) * sh;
            double topY = py + (mediaRect.Y - py) * Math.Clamp(sh, 0.0, 1.02);
            var mrect = DualFitRect(topCx, topY, topW, topH);

            // 第二拍：底卡 0.22 后启动，从顶卡背后滑出（弹簧 ζ=0.62，约 8% 过冲后回稳）。
            double uP = Math.Clamp((t - 0.22) / 0.78, 0.0, 1.0);
            double sp = DualSpringTuned(uP, 0.62, 8.8);
            double swp = DualSpringTuned(uP, 0.68, 9.2);
            float portalA = (float)SmoothStep(0.0, 0.10, uP);
            double gapNow = gp * SmoothStep(0.05, 0.70, t);
            double portalW = pw + (portalRect.Width - pw) * swp;
            double portalH = portalRect.Height * Math.Max(0.0, Math.Min(1.10, sp));
            double portalTop = topY + topH + gapNow + (1.0 - sp) * (-portalRect.Height * 0.45);
            double portalCx = pillCx + ((portalRect.X + portalRect.Width / 2.0) - pillCx) * swp;
            var prect = DualFitRect(portalCx, portalTop, portalW, portalH);

            // 底卡先画在顶卡下面，自然形成“从顶卡背后钻出来”的遮挡关系。
            if (uP > 0 && portalA > 0.01f) DrawDualSpriteInRect(g, _dualBmpSecondary, prect, portalA);
            DrawDualSpriteInRect(g, _dualBmpPrimary, mrect, 1f);

            // 旧胶囊只在最开头约 50ms 做一次短促交叉淡出，之后完全交给实心卡片。
            float pillA = (float)(1.0 - SmoothStep(0.0, 0.12, t));
            if (pillA > 0.01f)
            {
                var pr = new Rectangle(px, py, pw, ph);
                if (_morphOldFull != null)
                    DrawImageAlpha(g, _morphOldFull, pr, pillA);
                else
                    DrawCardSurface(g, pr, Kind.Idle, true, pillA);
            }
        }

        /// <summary>
        /// ui210 单卡展开期间第二张卡到达：顶卡轻微下压蓄力回弹，底卡收窄从背后下滑钻出，
        /// 缝隙逐渐撑开——避免上一版“只是机械向下平移”的单调感。
        /// </summary>
        private void DrawDualSecondSlideOpen(Graphics g, Rectangle mediaRect, Rectangle portalRect, double t)
        {
            if (_dualBmpPrimary == null || _dualBmpSecondary == null) return;
            int gp = Math.Max(1, portalRect.Y - (mediaRect.Y + mediaRect.Height));
            double u = Math.Clamp(t / 0.88, 0.0, 1.0);
            double sp = DualSpringTuned(u, 0.64, 8.8);
            double sw = DualSpringTuned(u, 0.70, 9.0);
            double dipBell = Math.Sin(Math.PI * Math.Clamp(t / 0.78, 0.0, 1.0));
            int mw = (int)Math.Round(mediaRect.Width * (1.0 - 0.010 * dipBell));
            int mh = (int)Math.Round(mediaRect.Height * (1.0 - 0.050 * dipBell));
            var mNow = new Rectangle(mediaRect.X + (mediaRect.Width - mw) / 2, mediaRect.Y, mw, mh);

            double gapNow = gp * SmoothStep(0.04, 0.72, t);
            double pW = portalRect.Width * (0.94 + 0.06 * sw);
            double pH = portalRect.Height * Math.Max(0.0, Math.Min(1.10, sp));
            double pTop = mNow.Bottom + gapNow + (1.0 - sp) * (-portalRect.Height * 0.55);
            var prect = DualFitRect(portalRect.X + portalRect.Width / 2.0, pTop, pW, pH);
            float pAlpha = (float)SmoothStep(0.0, 0.10, u);
            if (pH > 1) DrawDualSpriteInRect(g, _dualBmpSecondary, prect, pAlpha);
            DrawDualSpriteInRect(g, _dualBmpPrimary, mNow, 1f);
        }

        /// <summary>
        /// ui210 双卡收回（反向错峰）：底卡先向上缩回顶卡背后、缝隙先合拢；
        /// 顶卡随后像吸入胶囊一样平滑收窄收高，末段把真实胶囊淡入盖回，落点与常驻帧完全一致。
        /// </summary>
        private void DrawDualCloseMorph(Graphics g, Rectangle drawAbs, Rectangle pillAbs, Rectangle mediaRect, Rectangle portalRect, double t)
        {
            if (_dualBmpPrimary == null || _dualBmpSecondary == null) return;
            int px = pillAbs.Left - drawAbs.Left, py = pillAbs.Top - drawAbs.Top;
            int pw = pillAbs.Width, ph = pillAbs.Height;
            if (pw < 2 || ph < 2) return;
            int gp = Math.Max(1, portalRect.Y - (mediaRect.Y + mediaRect.Height));

            // 底卡：0~0.56 先行缩回（被顶卡吞没），缝隙同步合拢。
            double cp = SmoothStep(0.0, 0.56, t);
            double gapNow = gp * (1.0 - SmoothStep(0.0, 0.30, t));

            // 顶卡：0.16 之后才启动，带一点“先微微鼓一下再吸入”的蓄力。
            double swell = Math.Sin(Math.PI * Math.Clamp(t / 0.22, 0.0, 1.0)) * 0.018;
            double k = Math.Clamp((t - 0.16) / 0.84, 0.0, 1.0);
            double eW = (1.0 - SmoothStep(0.0, 1.0, k)) * (1.0 + swell);
            double eH = (1.0 - SmoothStep(0.06, 1.0, k)) * (1.0 + swell);
            double pillCx = px + pw / 2.0;
            double finCx = mediaRect.X + mediaRect.Width / 2.0;
            double topCx = pillCx + (finCx - pillCx) * eW;
            double topW = pw + (mediaRect.Width - pw) * eW;
            double topH = ph + (mediaRect.Height - ph) * eH;
            double topY = py + (mediaRect.Y - py) * eH;
            var mrect = DualFitRect(topCx, topY, topW, topH);

            if (cp < 0.995)
            {
                double pH = portalRect.Height * (1.0 - cp);
                double pCx = topCx + ((portalRect.X + portalRect.Width / 2.0) - topCx) * cp;
                double pW = portalRect.Width + (topW - portalRect.Width) * cp;
                double pTop = topY + topH + gapNow;
                var prect = DualFitRect(pCx, pTop, pW, Math.Max(1, pH));
                DrawDualSpriteInRect(g, _dualBmpSecondary, prect, 1f);
            }
            DrawDualSpriteInRect(g, _dualBmpPrimary, mrect, 1f);

            float pa = (float)SmoothStep(0.80, 1.0, t);
            if (pa > 0.01f)
            {
                var pr = new Rectangle(px, py, pw, ph);
                if (_morphOldFull != null)
                    DrawImageAlpha(g, _morphOldFull, pr, pa);
                else
                    DrawCardSurface(g, pr, Kind.Idle, true, pa);
            }
        }

        private static void DrawDualSpriteAt(Graphics g, Bitmap bmp, double cx, double cy, double sx, double sy, float alpha)
        {
            if (bmp == null || alpha <= 0.005f) return;
            int w = Math.Max(1, (int)Math.Round(bmp.Width * sx));
            int h = Math.Max(1, (int)Math.Round(bmp.Height * sy));
            var dest = new Rectangle((int)Math.Round(cx - w / 2.0), (int)Math.Round(cy - h / 2.0), w, h);
            if (alpha >= 0.996f && w == bmp.Width && h == bmp.Height)
                g.DrawImageUnscaled(bmp, dest.X, dest.Y);
            else
                DrawImageAlpha(g, bmp, dest, alpha);
        }

        private static void DrawOpeningCard(Graphics g, Bitmap bmp, Rectangle finalRect, double pillCx, double pillCy,
            double e, double sc, float alpha)
        {
            if (bmp == null) return;
            double finCx = finalRect.X + finalRect.Width / 2.0;
            double finCy = finalRect.Y + finalRect.Height / 2.0;
            double cx = finCx + (pillCx - finCx) * (1.0 - e) * 0.35;
            double cy = finCy + (pillCy - finCy) * (1.0 - e);
            DrawDualSpriteAt(g, bmp, cx, cy, sc, sc, alpha);
        }

        private static void DrawClosingCard(Graphics g, Bitmap bmp, Rectangle fromRect, double pillCx, double pillCy,
            double es, double sc, float alpha)
        {
            if (bmp == null) return;
            double fx = fromRect.X + fromRect.Width / 2.0;
            double fy = fromRect.Y + fromRect.Height / 2.0;
            double cx = fx + (pillCx - fx) * es;
            double cy = fy + (pillCy - fy) * es;
            DrawDualSpriteAt(g, bmp, cx, cy, sc, sc, alpha);
        }

        // ---------- ui212：双卡连续弹簧几何（可打断、原路接续） ----------
        private Rectangle DualAbsCardRect(int cxIdx)
        {
            return DualFitRect(_dualGeo[cxIdx], _dualGeo[cxIdx + 1], _dualGeo[cxIdx + 2], _dualGeo[cxIdx + 3]);
        }

        private Rectangle DualVisualUnion()
        {
            var pr = DualAbsCardRect(DualPCx);
            var sr = DualAbsCardRect(DualSCx);
            var u = Rectangle.Union(pr, sr);
            return Rectangle.Inflate(u, 2, 2);
        }

        private Rectangle DualFullUnion()
        {
            FillDualTargets(true);
            var full = CalcRect(BaseHeight(Kind.Media) + DualGap + BaseHeight(Kind.Portal), false);
            return full;
        }

        private void FillDualTargets(bool open)
        {
            int wLog = ExpandedWidth();
            int hML = BaseHeight(Kind.Media), hPL = BaseHeight(Kind.Portal);
            int wP = UiLen(wLog), hm = UiLen(hML), hp = UiLen(hPL), gap = UiLen(DualGap);
            var full = CalcRect(hML + DualGap + hPL, false);
            var media = new Rectangle(full.Left, full.Top, wP, hm);
            var portal = new Rectangle(full.Left, full.Top + hm + gap, wP, hp);
            var idle = CalcRect(HeightFor(Kind.Idle), false);
            _dualIdleRect = idle;
            if (open)
            {
                _dualTgt[DualPCx] = media.Left + media.Width / 2.0;
                _dualTgt[DualPTop] = media.Top;
                _dualTgt[DualPW] = media.Width;
                _dualTgt[DualPH] = media.Height;
                _dualTgt[DualSCx] = portal.Left + portal.Width / 2.0;
                _dualTgt[DualSTop] = portal.Top;
                _dualTgt[DualSW] = portal.Width;
                _dualTgt[DualSH] = portal.Height;
            }
            else
            {
                _dualTgt[DualPCx] = idle.Left + idle.Width / 2.0;
                _dualTgt[DualPTop] = idle.Top;
                _dualTgt[DualPW] = idle.Width;
                _dualTgt[DualPH] = idle.Height;
                _dualTgt[DualSCx] = idle.Left + idle.Width / 2.0;
                _dualTgt[DualSTop] = idle.Top;
                _dualTgt[DualSW] = idle.Width;
                _dualTgt[DualSH] = idle.Height;
            }
        }

        /// <summary>标准阻尼弹簧解析步进（位置/速度严格连续），dt 限制在 40ms 内。</summary>
        private static void DualSpringStep(ref double x, ref double v, double target, double zeta, double omega, double dt)
        {
            if (dt <= 0) return;
            if (zeta < 0.15) zeta = 0.15;
            if (zeta >= 0.999)
            {
                double e = Math.Exp(-omega * dt);
                double d0 = x - target;
                double dv = v + omega * d0;
                x = target + (d0 + dv * dt) * e;
                v = (v - omega * dv * dt) * e;
                return;
            }
            double sigma = zeta * omega;
            double wd = omega * Math.Sqrt(1.0 - zeta * zeta);
            double exp = Math.Exp(-sigma * dt);
            double d = x - target;
            double s = (v + sigma * d) / wd;
            double cos = Math.Cos(wd * dt), sin = Math.Sin(wd * dt);
            double nd = exp * (d * cos + s * sin);
            double nv = exp * ((-sigma * d + wd * s) * cos + (-sigma * s - wd * d) * sin);
            x = target + nd;
            v = nv;
        }

        private static void DisposeSwap(ref Bitmap bmp)
        {
            if (bmp != null) { try { bmp.Dispose(); } catch { } bmp = null; }
        }

        private void SetDualIdleSnapshot(Bitmap idleFull)
        {
            if (_morphOldFull != null) { try { _morphOldFull.Dispose(); } catch { } _morphOldFull = null; }
            _morphOldFull = idleFull;
        }

        private void PrepDualAnimFlags()
        {
            _pressActive = false;
            _collapsePending = false;
            _collapsePhase = 0;
            _closeAfterOpen = false;
            _morph = true;
            _morphOut = false;
            _motion = true;
            _growing = true;
            _stackLive = false;
            _stackOut = false;
            _stackFocus = -1;
            _radiusFrom = _radiusTo = RadiusForMode(CFG.C.Mode);
            if (_closeBmp != null) DisposeSwap(ref _closeBmp);
            DisposeCloseTargetSnapshot();
            DisposeSwap(ref _openOldFg);
            DisposeSwap(ref _openNewFg);
            DisposeSwap(ref _openFull);
            DisposeSwap(ref _switchBmp);
            DisposeCardSwitchSnapshots();
            DisposeRemovedCardSnapshot();
        }

        private void StartDualOpen(Rectangle from, bool secondCard, Bitmap idleFull)
        {
            PrepDualAnimFlags();
            _dualAnimActive = true;
            _dualTargetOpen = true;
            _dualIdleOverlay = !secondCard;
            _dualAnimSpritesValid = false;
            _dualAnimMs = 0;
            _dualSDelayMs = secondCard ? 0 : 48;
            _dualPDelayMs = 0;
            _dualRetargetBoostMs = 0;
            _dualGeo[DualPCx] = from.Left + from.Width / 2.0;
            _dualGeo[DualPTop] = from.Top;
            _dualGeo[DualPW] = from.Width;
            _dualGeo[DualPH] = from.Height;
            if (secondCard)
            {
                // 底卡先完整藏在顶卡背后（同一矩形内），再靠弹簧从顶卡下缘钻出。
                _dualGeo[DualSCx] = _dualGeo[DualPCx];
                _dualGeo[DualSTop] = from.Top + from.Height * 0.45;
                _dualGeo[DualSW] = from.Width * 0.94;
                _dualGeo[DualSH] = Math.Max(2, from.Height * 0.50);
            }
            else
            {
                _dualGeo[DualSCx] = _dualGeo[DualPCx];
                _dualGeo[DualSTop] = from.Top;
                _dualGeo[DualSW] = from.Width;
                _dualGeo[DualSH] = from.Height;
            }
            Array.Clear(_dualVel, 0, _dualVel.Length);
            if (secondCard) _dualVel[DualPH] = -90; // 顶卡被新卡顶到，先轻压再回弹
            SetDualIdleSnapshot(idleFull);
            FillDualTargets(true);
            _pressDrawRect = from;
            _pulseFromRect = from;
            _pulsePeakRect = DualFullUnion();
            _pulseEndRect = _pulsePeakRect;
            _growDur = Math.Max(520, CFG.C.AnimMs + 285);
            _grow = 0;
            _closePulse = false;
            EnsureLayer(AnimCanvas());
            EnsureTopmost(true);
            RenderLayer(from);
            Kick();
        }

        private void StartDualClose(Rectangle from)
        {
            PrepDualAnimFlags();
            DisposeSwap(ref _morphOldFull);
            _dualAnimActive = true;
            _dualTargetOpen = false;
            _dualIdleOverlay = true;
            _dualAnimSpritesValid = false;
            _dualAnimMs = 0;
            _dualSDelayMs = 0;
            _dualPDelayMs = 46;
            _dualRetargetBoostMs = 0;
            FillDualTargets(true);
            // 从静止双卡落位态开始：几何精确等于两张整卡。
            Array.Copy(_dualTgt, _dualGeo, 8);
            Array.Clear(_dualVel, 0, _dualVel.Length);
            var idleRect = CalcRect(HeightFor(Kind.Idle), false);
            _dualIdleRect = idleRect;
            _pressDrawRect = from;
            _pulseFromRect = from;
            _pulsePeakRect = idleRect;
            _pulseEndRect = idleRect;
            _growDur = Math.Max(420, CFG.C.AnimMs + 185);
            _grow = 0;
            _closePulse = true;
            EnsureLayer(AnimCanvas());
            EnsureTopmost(true);
            RenderLayer(from);
            Kick();
        }

        /// <summary>只翻弹簧目标，保留当前几何与速度（打断/反向时的连续接续点）。</summary>
        private void RetargetDual(bool open)
        {
            bool reversing = _dualTargetOpen != open;
            _dualTargetOpen = open;
            _dualAnimMs = 0;
            _dualSDelayMs = 0;
            _dualPDelayMs = 0;
            // ui218：打断时不再把速度硬砍到 35%（速度突变会带来一帧顿挫）。
            // 完整保留当前速度，靠随后 ~120ms 的刚度提升自然减速并折返：
            // 位置与速度都连续，同时转向仍然干脆。
            _dualRetargetBoostMs = reversing ? 120 : 0;
            _closePulse = !open;
            _morph = true;
            _morphOut = false;
            _motion = true;
            _growing = true;
            _pressActive = false;
            _collapsePending = false;
            _collapsePhase = 0;
            _closeAfterOpen = false;
            _dualIdleOverlay = true;
            var idleRect = CalcRect(HeightFor(Kind.Idle), false);
            _dualIdleRect = idleRect;
            _pressDrawRect = DualVisualUnion();
            _pulseFromRect = _pressDrawRect;
            _pulseEndRect = open ? DualFullUnion() : idleRect;
            _pulsePeakRect = _pulseEndRect;
            _growDur = open ? Math.Max(520, CFG.C.AnimMs + 285) : Math.Max(420, CFG.C.AnimMs + 185);
            EnsureLayer(AnimCanvas());
            Kick();
        }

        private bool DualNearTarget(double posTol, double velTol)
        {
            for (int i = 0; i < 8; i++)
                if (Math.Abs(_dualGeo[i] - _dualTgt[i]) > posTol || Math.Abs(_dualVel[i]) > velTol) return false;
            return true;
        }

        private void StepDualAnim(double dtMs)
        {
            double dt = Math.Max(0.001, Math.Min(0.04, dtMs / 1000.0));
            _dualAnimMs += dtMs;
            bool open = _dualTargetOpen;
            FillDualTargets(open);
            double b = Math.Max(0, Math.Min(200, CFG.C.Bounce)) / 200.0;
            // ui218：反向打断后的短时刚度加成。加速度可以突变，位置/速度保持连续，
            // 所以看不出跳帧，但折返比纯阻尼弹簧更及时。
            double boost = 1.0;
            if (_dualRetargetBoostMs > 0)
            {
                double bk = Math.Clamp(_dualRetargetBoostMs / 120.0, 0.0, 1.0);
                boost = 1.0 + 0.30 * bk;
                _dualRetargetBoostMs = Math.Max(0, _dualRetargetBoostMs - (int)Math.Round(dtMs));
            }
            double zP, zS, wCxP, wTopP, wWP, wHP, wCxS, wTopS, wWS, wHS;
            if (open)
            {
                // 顶卡先柔顺铺开（欠阻尼轻回弹），底卡略软、55ms 后从背后钻出。
                zP = 0.88 - 0.09 * b;
                zS = 0.92 - 0.09 * b;
                wCxP = 15.8; wTopP = 15.8; wWP = 16.4; wHP = 14.6;
                wCxS = 13.8; wTopS = 13.4; wWS = 14.0; wHS = 13.0;
            }
            else
            {
                // 底卡先快速缩回顶卡背后，顶卡随后收成胶囊；两者速度连续。
                zP = 0.90 - 0.06 * b;
                zS = 0.94 - 0.04 * b;
                wCxP = 16.5; wTopP = 17.0; wWP = 15.5; wHP = 18.0;
                wCxS = 19.0; wTopS = 18.0; wWS = 18.0; wHS = 17.0;
            }
            wCxP *= boost; wTopP *= boost; wWP *= boost; wHP *= boost;
            wCxS *= boost; wTopS *= boost; wWS *= boost; wHS *= boost;

            // ui218：与展开（顶卡先、底卡迟 48ms）互逆，收回时底卡先走、顶卡迟 46ms。
            bool pWaiting = !open && _dualPDelayMs > 0;
            if (pWaiting)
            {
                _dualPDelayMs = (int)Math.Max(0, _dualPDelayMs - dtMs);
                _dualVel[DualPCx] = _dualVel[DualPTop] = _dualVel[DualPW] = _dualVel[DualPH] = 0;
            }
            else
            {
                DualSpringStep(ref _dualGeo[DualPCx], ref _dualVel[DualPCx], _dualTgt[DualPCx], zP, wCxP, dt);
                DualSpringStep(ref _dualGeo[DualPTop], ref _dualVel[DualPTop], _dualTgt[DualPTop], zP, wTopP, dt);
                DualSpringStep(ref _dualGeo[DualPW], ref _dualVel[DualPW], _dualTgt[DualPW], zP, wWP, dt);
                DualSpringStep(ref _dualGeo[DualPH], ref _dualVel[DualPH], _dualTgt[DualPH], zP, wHP, dt);
            }

            bool sWaiting = open && _dualSDelayMs > 0;
            if (sWaiting)
            {
                _dualSDelayMs = (int)Math.Max(0, _dualSDelayMs - dtMs);
                _dualVel[DualSCx] = _dualVel[DualSTop] = _dualVel[DualSW] = _dualVel[DualSH] = 0;
            }
            else
            {
                DualSpringStep(ref _dualGeo[DualSCx], ref _dualVel[DualSCx], _dualTgt[DualSCx], zS, wCxS, dt);
                DualSpringStep(ref _dualGeo[DualSTop], ref _dualVel[DualSTop], _dualTgt[DualSTop], zS, wTopS, dt);
                DualSpringStep(ref _dualGeo[DualSW], ref _dualVel[DualSW], _dualTgt[DualSW], zS, wWS, dt);
                DualSpringStep(ref _dualGeo[DualSH], ref _dualVel[DualSH], _dualTgt[DualSH], zS, wHS, dt);
            }

            // 进度只用于诊断/悬浮显隐；真实卡片几何完全由弹簧状态决定。
            int wP = UiLen(ExpandedWidth());
            int hm = UiLen(BaseHeight(Kind.Media));
            double fullW = Math.Max(1, wP), fullH = Math.Max(1, hm);
            double iw = Math.Max(1, _dualIdleRect.Width), ih = Math.Max(1, _dualIdleRect.Height);
            double pwN = Math.Clamp((_dualGeo[DualPW] - iw) / Math.Max(1.0, fullW - iw), 0, 1.25);
            double phN = Math.Clamp((_dualGeo[DualPH] - ih) / Math.Max(1.0, fullH - ih), 0, 1.25);
            _grow = Math.Clamp(pwN * 0.55 + phN * 0.45, 0, 1);

            var vr = DualVisualUnion();
            _pressDrawRect = vr;
            RenderLayer(vr);

            bool near = DualNearTarget(0.9, 70.0);
            if ((near && _dualAnimMs >= 70) || _dualAnimMs > 1800)
                CompleteDualAnim(open);
        }

        private void CompleteDualAnim(bool open)
        {
            if (!open)
            {
                _dualAnimActive = false;
                _dualIdleOverlay = false;
                _growing = false;
                _closePulse = false;
                _morph = false;
                _morphOut = false;
                _motion = false;
                _pressDrawRect = Rectangle.Empty;
                _kind = Kind.Idle;
                _extras.Clear();
                _dualSecondary = Kind.Idle;
                _pressActive = false;
                _ms = 1.0;
                _msVel = 0;
                _msTarget = _hover && !_mouseDown ? 1.06 : 1.0;
                _t = 0;
                _expanding = false;
                var idleRect = CalcRect(HeightFor(Kind.Idle), false);
                _stableRect = idleRect;
                _bgWantAt = Environment.TickCount64 + 900;
                EndLayer(idleRect);
                _stableRect = idleRect;
                return;
            }
            // 展开完成：把几何精确吸附到落位目标，交回静止双卡绘制。
            FillDualTargets(true);
            Array.Copy(_dualTgt, _dualGeo, 8);
            Array.Clear(_dualVel, 0, _dualVel.Length);
            _dualAnimActive = false;
            _dualIdleOverlay = false;
            _growing = false;
            _closePulse = false;
            _morph = false;
            _morphOut = false;
            _motion = false;
            _pressDrawRect = Rectangle.Empty;
            _closeAfterOpen = false;
            _grow = 1.0;
            _bgWantAt = Environment.TickCount64 + 900;
            var full = CalcRect(BaseHeight(Kind.Media) + DualGap + BaseHeight(Kind.Portal), false);
            _stableRect = full;
            EndLayer(full);
            _stableRect = full;
        }

        /// <summary>每帧按当前弹簧几何绘制：底卡在下、顶卡在上；从常驻开始/结束时叠真实胶囊遮罩。</summary>
        private void RenderDualPhysics(Graphics g, Rectangle drawAbs)
        {
            if (_dualBmpPrimary == null || _dualBmpSecondary == null) return;
            var pr = DualAbsCardRect(DualPCx);
            var sr = DualAbsCardRect(DualSCx);
            pr.Offset(-drawAbs.Left, -drawAbs.Top);
            sr.Offset(-drawAbs.Left, -drawAbs.Top);
            DrawDualSpriteInRect(g, _dualBmpSecondary, sr, 1f);
            DrawDualSpriteInRect(g, _dualBmpPrimary, pr, 1f);
            if (_dualIdleOverlay)
            {
                int wP = UiLen(ExpandedWidth());
                int hm = UiLen(BaseHeight(Kind.Media));
                double iw = Math.Max(1, _dualIdleRect.Width), ih = Math.Max(1, _dualIdleRect.Height);
                double pwN = Math.Clamp((_dualGeo[DualPW] - iw) / Math.Max(1.0, wP - iw), 0, 1);
                double phN = Math.Clamp((_dualGeo[DualPH] - ih) / Math.Max(1.0, hm - ih), 0, 1);
                double pGeo = pwN * 0.55 + phN * 0.45;
                float pillA = (float)(1.0 - SmoothStep(0.0, 0.16, pGeo));
                if (pillA > 0.01f)
                {
                    var pill = _dualIdleRect;
                    pill.Offset(-drawAbs.Left, -drawAbs.Top);
                    if (_morphOldFull != null)
                        DrawImageAlpha(g, _morphOldFull, pill, pillA);
                    else
                        DrawCardSurface(g, pill, Kind.Idle, true, pillA);
                }
            }
        }

        private void RenderDual(Graphics g, Rectangle drawAbs)
        {
            if (!DualActive(_kind)) return;
            int wLog = ExpandedWidth();
            int hMediaLog = BaseHeight(Kind.Media);
            int hPortalLog = BaseHeight(Kind.Portal);
            int wP = UiLen(wLog), hpM = UiLen(hMediaLog), hpP = UiLen(hPortalLog), gp = UiLen(DualGap);
            int totalLogH = hMediaLog + DualGap + hPortalLog;
            var finalRect = CalcRect(totalLogH, false);
            bool sliding = _slide < 1 || _hidden || _slideOut;
            int localX = sliding ? 0 : finalRect.Left - drawAbs.Left;
            int localY = sliding ? 0 : finalRect.Top - drawAbs.Top;

            // 固定 Media 在上、Portal 在下（主副切换不搬位置）。
            EnsureDualBmp(ref _dualBmpPrimary, wP, hpM);
            EnsureDualBmp(ref _dualBmpSecondary, wP, hpP);
            // 双卡弹簧动画期间缓存整卡精灵，不再每帧重画两张卡面（原先单帧 ~20ms，只有 30fps）；
            // 动画结束/数据变化后的静止帧再恢复逐帧刷新。
            if (!(_dualAnimActive && _dualAnimSpritesValid))
            {
                RenderDualCardSprite(_dualBmpPrimary, Kind.Media, wLog, hMediaLog, 0);
                RenderDualCardSprite(_dualBmpSecondary, Kind.Portal, wLog, hPortalLog, hMediaLog + DualGap);
                _dualAnimSpritesValid = true;
            }

            var mediaRect = new Rectangle(localX, localY, wP, hpM);
            var portalRect = new Rectangle(localX, localY + hpM + gp, wP, hpP);
            _lastDrawInfo = "Dual|Media+Portal|" + wLog + "x" + totalLogH + "|cards=" + hMediaLog + "," + hPortalLog
                + "|primary=" + _kind + "|grow=" + _grow.ToString("0.00")
                + "|static=" + (!_dualAnimActive) + "|phys=" + (_dualAnimActive ? (_dualTargetOpen ? "open" : "close") : "none");

            if (_dualAnimActive)
            {
                RenderDualPhysics(g, drawAbs);
                return;
            }

            bool opening = _morph && _growing && !_closePulse && !_morphOut && _pulseEndRect.Width > 0;
            bool closing = _morph && _growing && (_closePulse || _morphOut) && _pulseEndRect.Width > 0;
            if (opening)
            {
                bool fromIdle = _pulseFromRect.Height <= UiLen(IdleBaseHeight() + 6);
                // 注意：首帧 drawAbs 就是 fromRect，不能用 _pulseFromRect == drawAbs 判断“原地切主副”，
                // 必须和双卡目标尺寸比较；否则从胶囊展开的第一帧会直接画成落位态，再跳回小尺寸重演下滑。
                bool sameRect = Math.Abs(_pulseFromRect.Height - UiLen(totalLogH)) <= UiLen(4)
                    && Math.Abs(_pulseFromRect.Width - wP) <= UiLen(4);
                if (sameRect)
                {
                    // 已经在双卡态里切主副：顺序/位置不变，直接按落位绘制，不重复做“从胶囊下滑”。
                    g.DrawImageUnscaled(_dualBmpPrimary, mediaRect.X, mediaRect.Y);
                    g.DrawImageUnscaled(_dualBmpSecondary, portalRect.X, portalRect.Y);
                    return;
                }
                double t = Math.Clamp(_grow, 0.0, 1.0);
                if (fromIdle)
                {
                    // ui209：两张独立卡从常驻胶囊位置整体弹性展开（零初速弹簧），顶卡+底卡一起向下长大、
                    // 缝隙同步撑开；旧胶囊只在最初约 40ms 盖一层遮住早期压扁的精灵，随后完全露出实心卡片，
                    // 不再出现“半透明大卡残影 + 旧胶囊压在中间”的糊状过渡。
                    // ui210：顶卡先弹性展开，底卡滞后从背后下滑钻出并回弹，错峰双拍。
                    DrawDualOpenMorph(g, drawAbs, _pulseFromRect, mediaRect, portalRect, t);
                    return;
                }
                // 单卡展开期间第二张卡到达：顶卡下压蓄力回弹，底卡收窄从背后下滑钻出。
                DrawDualSecondSlideOpen(g, mediaRect, portalRect, t);
                return;
            }
            if (closing)
            {
                // ui210：反向错峰收回——底卡先缩回顶卡背后，顶卡再吸入成胶囊，末段淡入真实胶囊。
                double t = Math.Clamp(_grow, 0.0, 1.0);
                DrawDualCloseMorph(g, drawAbs, _pulseEndRect, mediaRect, portalRect, t);
                return;
            }
            // 静止/滑动：两张 1:1 完整卡，中间是真实的透明缝隙。
            g.DrawImageUnscaled(_dualBmpPrimary, mediaRect.X, mediaRect.Y);
            g.DrawImageUnscaled(_dualBmpSecondary, portalRect.X, portalRect.Y);
        }

        private void RenderMorph(Graphics g, Rectangle drawAbs, int lw, int lh)
        {
            // 多卡实时合成：每帧按当前 _grow 重画主卡 + 各副卡，
            // 让副卡能各自长高/下沉，而不是一张快照整体缩放。
            if (_stackLive && _extras.Count > 0)
            {
                RenderStackMorph(g, drawAbs, lw, lh);
                return;
            }

            // 主卡直接切换：旧壳按自然高度留在下面，新卡也只按自然高度画，
            // 不再把新内容纵向拉伸到旧壳/峰值矩形的高度。
            if (_morphCardSwitch && _morphSwitchShell != null && _openNewFg != null)
            {
                RenderCardSwitch(g, drawAbs, lw, lh);
                return;
            }

            // 关闭：用开始收缩时拍下的整岛快照，一次性缩放 + 淡出。
            // 旧路径每帧两张 Bitmap 重画文字/材质，是关闭卡顿的主要原因。
            if (_morphOut && _closeBmp != null)
            {
                float alpha = (float)Math.Max(0, 1 - _grow);
                if (alpha > 0.01)
                {
                    var snapDest = new Rectangle(0, 0, _closeBmp.Width, _closeBmp.Height);
                    using (var attr = new ImageAttributes())
                    {
                        var cm = new ColorMatrix { Matrix33 = alpha };
                        attr.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                        g.DrawImage(_closeBmp, snapDest, 0, 0, _closeBmp.Width, _closeBmp.Height,
                            GraphicsUnit.Pixel, attr);
                    }
                }
                return;
            }

            // 多开整岛快照：连卡片背景、圆角、8px 缝一起缩放，
            // 不再用“单张壳材质 + 只含文字的前景”冒充多岛。
            if (_openFull != null)
            {
                var fullDest = new Rectangle(0, 0, Math.Max(1, drawAbs.Width), Math.Max(1, drawAbs.Height));
                g.DrawImage(_openFull, fullDest, 0, 0, _openFull.Width, _openFull.Height, GraphicsUnit.Pixel);
                return;
            }

            // 壳层随矩形四边外扩；旧前景留在顶部淡出，新前景在壳层内淡入。
            // 这里不再每帧新建 shell Bitmap，材质直接用缓存 9-slice 缩放。
            // 圆角按当前帧矩形走 ShellRadius：刘海展开途中是“从小圆角长成半圆胶囊”，
            // 和常驻胶囊长度展开的圆角变化一致。
            var morphRect = new Rectangle(0, 0, drawAbs.Width, drawAbs.Height);
            using (var path = RoundPath(morphRect, ShellRadius(morphRect)))
            {
                var st = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                var ms = g.Save();
                g.ScaleTransform(drawAbs.Width / (float)lw, drawAbs.Height / (float)lh);
                DrawMaterial(g, new Rectangle(0, 0, lw, lh));
                g.Restore(ms);
                // 壳层也压同一层主题深色。否则动画期间是亮材质，结束的最后一帧
                // 突然换成不透明深色，用户看到的就是展开/收起时闪一下。
                DrawCardShade(g, new Rectangle(0, 0, Math.Max(1, drawAbs.Width), Math.Max(1, drawAbs.Height)), ThemePalette.CardAlpha(CFG.C.Theme));
                DrawCardFrame(g, new Rectangle(0, 0, Math.Max(1, drawAbs.Width), Math.Max(1, drawAbs.Height)),
                    true, 1f, _kind);

                if (_closePulse) DrawCloseTargetUnderlay(g, drawAbs);

                // 旧整岛 0–30% 随壳退，新正文 16% 起接上；
                // 两段重叠很低且旧帧已淡，不会出现高对比双字或空材质窗口。
                // 传送门卡不走“旧整岛快照缩放退场”：旧帧若也是一张传送门卡，
                // 会被压进当前壳里拉出重影大字，看起来像文字糊了一层。
                if (_morphOldFull != null && _kind != Kind.Portal)
                {
                    float oldA = (float)IslandMotion.OldAlpha(_grow);
                    if (oldA > 0.01f)
                    {
                        var oldDest = MorphOldDest(drawAbs);
                        DrawImageAlpha(g, _morphOldFull, oldDest, oldA);
                    }
                }

                // 开合时只画新面板：新内容随壳同比例放大，避免旧面板和新面板
                // 在同一帧叠成“双影”，也避免壳已经变大、内容还停在 44px 的闪空。
                if (_openNewFg != null)
                {
                    // 新内容从 16% 开始淡入，旧帧到 30% 退完；
                    // 先旧壳后新字，不让两套高对比正文正面相撞。
                    float alpha = 1f;
                    if (_closePulse)
                    {
                        // 关闭反向：正文保持到 52% 再快速退场，常驻正文 58% 起接着淡入。
                        // 旧窗口（28–42% 退、38–62% 起）在快速打断的短动画里会露出
                        // 一段“只剩暗壳、没有字”的空档，连点闪一下黑。现在两段在
                        // 56–64% 重叠交接，任何一帧都有完整正文。
                        alpha = (float)(1 - SmoothStep(0.50, 0.64, _grow));
                    }
                    else if (!_morphOut && _modeGeometryMorph && _kind == Kind.Idle && _radiusTo < 20)
                    {
                        // 去刘海：旧正文在 24% 已基本退完，状态点必须更早接上。
                        // 旧版到 20% 才开始淡入，正好落在旧字消失后的空档里，
                        // 看上去就是一整条没有内容的黑壳。这里 3.5% 起、12% 就满。
                        alpha = (float)SmoothStep(0.035, 0.12, _grow);
                    }
                    else if (!_morphOut && _modeGeometryMorph && _kind == Kind.Idle && _radiusTo >= 20)
                    {
                        // 回 Floating：新正文从 16% 起淡入，壳到 28% 已有宽度，
                        // 太晚会出现 120ms 左右一整条没有字的空黑壳。
                        alpha = (float)SmoothStep(0.16, 0.52, _grow);
                    }
                    else if (!_morphOut && _kind == Kind.Notify)
                    {
                        // 通知卡不跟壳做“空材质先出、文字后到”的门控：
                        // 快照已是稳定态，直接整块正文随壳长出，第一帧就有内容。
                        alpha = 1f;
                    }
                    else if (!_morphOut && _morphOldFull != null)
                    {
                        // 卡与卡之间切换仍有旧整岛要淡出：新正文按原有节奏淡入，避免双字。
                        alpha = (float)IslandMotion.TextAlpha(_grow);
                    }
                    else
                    {
                        // ui178：从常驻展开 / 收起途中反向重开时没有旧整岛要交叉淡化，
                        // 新正文从第一帧就满不透明度、随壳的裁剪窗口自然露出。
                        // 旧版走 TextAlpha（4%–26% 淡入），每段动画头一两帧都是一张
                        // 没有字的暗壳（连点时反复闪黑，观感比旧版更差）。
                        alpha = 1f;
                    }
                    if (alpha > 0.02)
                    {
                        // 新正文按目标逻辑尺寸画，壳还没长到位时只裁掉边缘，
                        // 不再把整张正文拉进 drawAbs 做非等比缩放。否则从
                        // 胶囊 272×38 打开到 340×104 时，标题和进度条会被
                        // 纵向抻长再压回，用户一眼就能看到“挤压”。
                        int nx = 0;
                        var dest = new Rectangle(nx, 0, Math.Max(1, lw), Math.Max(1, lh));
                        // 三态几何切换例外：正文和卡面一起做整岛缩放，
                        // 不再按目标宽度硬裁。否则刘海 110px 长到 Floating
                        // 272px 的中段会看到“待机 09:”半截时间；展开卡从
                        // 刘海 276×80 长到 340×108 时右侧控件也会被切掉。
                        if (_modeGeometryMorph)
                            dest = new Rectangle(nx, 0, Math.Max(1, drawAbs.Width), Math.Max(1, drawAbs.Height));
                        using (var attr = new ImageAttributes())
                        {
                            attr.SetColorMatrix(new ColorMatrix { Matrix33 = alpha }, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                            g.DrawImage(_openNewFg, dest, 0, 0, lw, lh, GraphicsUnit.Pixel, attr);
                        }
                    }
                }
                if (_closePulse) DrawCloseTargetOverlay(g, drawAbs);
                g.Restore(st);
            }
        }

        private void RenderCardSwitch(Graphics g, Rectangle drawAbs, int lw, int lh)
        {
            int W = Math.Max(1, drawAbs.Width);
            int H = Math.Max(1, drawAbs.Height);
            int cardH = Math.Max(1, Math.Min(H, lh));
            var cardRect = new Rectangle(0, 0, W, cardH);
            var st = g.Save();
            try
            {
                g.SetClip(new Rectangle(0, 0, W, H));

                // 1) 旧壳留在下面，不在动画开头瞬间清空。它按旧自然高度画，
                //    只被当前窗口高度裁切；2%–14% 内快速退场，避免 4 卡下方
                //    的旧副卡长时间拖成半透明灰壳。
                float oldShellA = (float)(1 - SmoothStep(0.02, 0.14, _grow));
                if (oldShellA > 0.01f)
                {
                    var oldShellDest = new Rectangle(0, 0, W, Math.Max(1, _morphSwitchShell.Height));
                    DrawImageAlpha(g, _morphSwitchShell, oldShellDest, oldShellA);
                }

                // 2) 新卡按目标自然高度直接画在顶部。壳在收缩/长高，但卡本身
                //    不再被 drawAbs 纵向拉伸；高度不够时只裁底部，不压扁内容。
                //    新卡必须等新正文已开始淡入才出现，否则第一帧会先亮一块
                //    没有标题/数值的空材质壳。
                float newTextA = (float)SmoothStep(0.04, 0.26, _grow);
                if (newTextA > 0.01f)
                {
                    DrawCardSurface(g, cardRect, _kind, true);
                    DrawCardFrame(g, cardRect, true, 1f, _kind);
                }

                // 3) 旧主卡和旧副卡都已在旧壳快照里；旧壳按一个整体淡出，
                //    不再额外叠一层旧正文。这样不会出现“壳退了字还在”的残影，
                //    也不会在切换中途叠出第二套高对比正文。
                // 4) 新正文按自然目标高度淡入；旧壳退到 28% 时新字已有足够可读性。
                if (newTextA > 0.01f)
                {
                    var src = new Rectangle(0, 0, Math.Max(1, lw), Math.Max(1, lh));
                    var dst = new Rectangle(0, 0, W, Math.Min(cardH, lh));
                    DrawImageAlphaCrop(g, _openNewFg, dst, src, newTextA);
                }
            }
            catch (Exception ex)
            {
                Log.W("主卡自然交接失败：" + ex.Message);
            }
            finally
            {
                g.Restore(st);
            }
        }

        private static void DrawImageAlphaCrop(Graphics g, Image img, Rectangle dst, Rectangle src, float alpha)
        {
            if (img == null || alpha <= 0f || src.Width <= 0 || src.Height <= 0) return;
            if (alpha > 1f) alpha = 1f;
            src.Intersect(new Rectangle(0, 0, img.Width, img.Height));
            if (src.Width <= 0 || src.Height <= 0) return;
            using (var attr = new ImageAttributes())
            {
                attr.SetColorMatrix(new ColorMatrix { Matrix33 = alpha }, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                g.DrawImage(img, dst, src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, attr);
            }
        }

        private void DisposeCardSwitchSnapshots()
        {
            if (_morphSwitchShell != null) { try { _morphSwitchShell.Dispose(); } catch { } _morphSwitchShell = null; }
            _morphCardSwitch = false;
        }

        private void DisposeRemovedCardSnapshot()
        {
            if (_morphRemovedCard != null) { try { _morphRemovedCard.Dispose(); } catch { } _morphRemovedCard = null; }
            _morphRemovedRect = Rectangle.Empty;
            foreach (var s in _morphExtraSnaps) { try { s.Bmp.Dispose(); } catch { } }
            _morphExtraSnaps.Clear();
        }

        private void DrawCloseTargetUnderlay(Graphics g, Rectangle drawAbs)
        {
            if (!_closePulse || _closeNewFg == null || _closeNewW < 2 || _closeNewH < 2) return;
            if (drawAbs.Width < 2 || drawAbs.Height < 2) return;
            float ua = (float)SmoothStep(0.42, 0.66, _grow);
            if (ua <= 0.01f) return;
            // 目标壳直接铺满“当前窗口”：窗口还在收的过程中只允许一颗壳存在，
            // 不能再在里面画一颗固定尺寸的小胶囊，否则会看到内外两层圆角。
            DrawCardSurface(g, drawAbs, Kind.Idle, true, ua);
            DrawCardFrame(g, drawAbs, true, ua, Kind.Idle);
        }

        private void DrawCloseTargetOverlay(Graphics g, Rectangle drawAbs)
        {
            if (!_closePulse || _closeNewFg == null || _closeNewW < 2 || _closeNewH < 2) return;
            // 常驻正文紧跟着旧面板退场落字（旧面板 34% 退干净），
            // 位置按最终胶囊居中，落字后不再漂移。
            float a = (float)SmoothStep(0.58, 0.78, _grow);
            if (a <= 0.01f) return;
            int tw = Math.Min(drawAbs.Width, _closeNewW);
            int th = Math.Min(drawAbs.Height, _closeNewH);
            if (tw < 2 || th < 2) return;
            var dst = new Rectangle((drawAbs.Width - tw) / 2, Math.Max(0, (drawAbs.Height - th) / 2), tw, th);
            var src = new Rectangle(0, 0, Math.Min(tw, _closeNewFg.Width), Math.Min(th, _closeNewFg.Height));
            DrawImageAlphaCrop(g, _closeNewFg, dst, src, a);
        }

        private void DisposeCloseTargetSnapshot()
        {
            if (_closeNewFg != null) { try { _closeNewFg.Dispose(); } catch { } _closeNewFg = null; }
            _closeNewW = 0;
            _closeNewH = 0;
        }

        private void EndLayer(Rectangle final)
        {
            if (!_layerMode) return;
            if (!_warmDone) WarmVisualCaches();
            if (_animStartAt > 0)
            {
                _lastAnimMs = Math.Max(1, Environment.TickCount64 - _animStartAt);
                _lastAnimFrames = _animFrames;
                _animHz = _lastAnimFrames * 1000.0 / _lastAnimMs;
                _animStartAt = 0;
                _animFrames = 0;
            }
            _morph = false;
            _morphOut = false;
            _gapBridge = false;
            _morphStackSwitch = false;
            _morphOldMainBase = 0;
            _growing = false;
            _closePulse = false;
            _pressActive = false;
            _motion = false;
            _closeAfterOpen = false;
            _dualAnimActive = false;
            _dualIdleOverlay = false;
            _dualAnimSpritesValid = false;
            _dualSDelayMs = 0;
            _dualPDelayMs = 0;
            _dualRetargetBoostMs = 0;
            // 动画结束进度统一归 1：残留的 0 会被 get-ui/半径插值读到，
            // 快速连点后日志里一直显示 grow=0.00 就是它。
            _grow = 1.0;
            _stackLive = false;
            _stackOut = false;
            _stackFocus = -1;
            _pressDrawRect = Rectangle.Empty;
            _radiusFrom = _radiusTo = RadiusForMode(CFG.C.Mode);
            _preserveRadiusTransition = false;
            _suppressModeOldSnapshot = false;
            _modeSwitchIdleMorph = false;
            _modeGeometryMorph = false;
            if (_closeBmp != null) { try { _closeBmp.Dispose(); } catch { } _closeBmp = null; }
            DisposeCloseTargetSnapshot();
            if (_openOldFg != null) { try { _openOldFg.Dispose(); } catch { } _openOldFg = null; }
            if (_openNewFg != null) { try { _openNewFg.Dispose(); } catch { } _openNewFg = null; }
            if (_openFull != null) { try { _openFull.Dispose(); } catch { } _openFull = null; }
            if (_morphOldFull != null) { try { _morphOldFull.Dispose(); } catch { } _morphOldFull = null; }
            if (_switchBmp != null) { try { _switchBmp.Dispose(); } catch { } _switchBmp = null; }
            DisposeCardSwitchSnapshots();
            DisposeRemovedCardSnapshot();
            // 窗口始终是同一张 layered 画布，结束时只回到静息矩形重画一帧，
            // 绝不再切回普通窗口/改 Bounds，从根源消掉开合首尾的闪屏。
            // 这一帧必须整面清 + 整面提交：卡身原来占的区域落在常驻矩形之外，
            // 增量提交覆盖不到，会在桌面上留下一块“消息卡大小的糊影”。
            _needFullFrame = true;
            RenderLayer(VisualRect());
            _stableRect = VisualRect();
        }

        private void StartShrink(Rectangle from, Rectangle target)
        {
            _pressActive = false;
            _closePulse = false;
            _gapBridge = false;
            _morph = true;
            _morphOut = true;
            _motion = true;
            _pressDrawRect = from;
            _pulseFromRect = from;
            _pulsePeakRect = target;
            _pulseEndRect = target;
            _growDur = Math.Max(240, CFG.C.AnimMs);
            if (_openOldFg != null) { try { _openOldFg.Dispose(); } catch { } _openOldFg = null; }
            if (_openNewFg != null) { try { _openNewFg.Dispose(); } catch { } _openNewFg = null; }
            if (_openFull != null) { try { _openFull.Dispose(); } catch { } _openFull = null; }
            if (_morphOldFull != null) { try { _morphOldFull.Dispose(); } catch { } _morphOldFull = null; }
            DisposeCardSwitchSnapshots();
            DisposeRemovedCardSnapshot();
            _stackLive = false;
            _stackOut = false;
            _stackFocus = -1;
            // 关闭前把当前整岛拍成一张快照，之后每帧只做一次缩放 + 透明度合成，
            // 不再每帧新建 shell/fg 两张位图重画文字，快速关闭时不会卡。
            try
            {
                if (_closeBmp != null) { _closeBmp.Dispose(); _closeBmp = null; }
                int lw = PhysicalW(), lh = PhysicalH();
                _closeBmp = new Bitmap(lw, lh, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(_closeBmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    DrawContent(g, new Rectangle(0, 0, lw, lh));
                }
            }
            catch (Exception ex) { Log.W("关闭快照失败：" + ex.Message); }
            EnsureLayer(AnimCanvas());
            _grow = 0;
            _growing = true;
            RenderLayer(from);
        }

        /// <summary>
        /// 常驻态第二次点击的“原路返回”：展开面板先收向略小于常驻岛的矩形，
        /// 再回落到常驻尺寸。和打开时的“展开偏大一点再回落”互为反向。
        /// </summary>
        private void StartCloseReverse(Rectangle from, Rectangle to, int minMs = 0, bool dip = true)
        {
            _pressActive = false;
            _collapsePending = false;
            _collapsePhase = 0;
            _closePulse = true;
            _closeAfterOpen = false;
            _morph = true;
            _morphOut = false;
            _motion = true;
            _pressDrawRect = from;
            _pulseFromRect = from;
            // dip=true 是常规“展开→略小于常驻→常驻”的回弹收尾；
            // dip=false 用于收起刚起步就被打断的极小尺寸，直接单调收拢，
            // 不再先缩到 90% 再涨回来（那会看到一下莫名的“凹”）。
            _pulsePeakRect = dip ? ScaleRect(to, 0.90) : to;
            _pulsePeakRect.Y = to.Y;
            _pulseEndRect = to;
            _growDur = minMs > 0 ? Math.Max(100, minMs) : Math.Max(220, CFG.C.AnimMs);

            if (_closeBmp != null) { try { _closeBmp.Dispose(); } catch { } _closeBmp = null; }
            DisposeCloseTargetSnapshot();
            if (_openOldFg != null) { try { _openOldFg.Dispose(); } catch { } _openOldFg = null; }
            if (_openNewFg != null) { try { _openNewFg.Dispose(); } catch { } _openNewFg = null; }
            if (_openFull != null) { try { _openFull.Dispose(); } catch { } _openFull = null; }
            if (_morphOldFull != null) { try { _morphOldFull.Dispose(); } catch { } _morphOldFull = null; }
            DisposeCardSwitchSnapshots();
            DisposeRemovedCardSnapshot();
            // 多卡关闭：和打开方向相反，最下面的卡先下沉收掉，上面的卡后收。
            // 不能再拍整组快照，否则所有卡会在同一张图里同步缩小。
            if (_kind != Kind.Idle && _extras.Count > 0)
            {
                _stackLive = true;
                _stackOut = true;
                _stackFocus = -1;
                _openNewFg = null;
            }
            else
            {
                _stackLive = false;
                _stackOut = false;
                _stackFocus = -1;
                _openNewFg = SnapshotForeground(_kind);
            }
            _closeNewFg = SnapshotForegroundAt(Kind.Idle, to.Width, to.Height);
            _closeNewW = to.Width;
            _closeNewH = to.Height;
            EnsureLayer(AnimCanvas());
            _grow = 0;
            _growing = true;
            EnsureTopmost(true);
            RenderLayer(from);
            Kick();
        }

        private void StartPulse(Rectangle from, Rectangle to, double peakScale, Bitmap oldFg = null, int stackFocus = -1, int durationMs = 0, Bitmap oldFull = null, bool stackSwitch = false, bool suppressAutoOld = false)
        {
            _pressActive = false;
            _closePulse = false;
            _closeAfterOpen = false;
            _morphStackSwitch = stackSwitch;
            if (!stackSwitch) _morphOldMainBase = 0;
            // 普通开合/切卡时圆角保持当前模式；只有 ApplyMode 标记了
            // “三态几何切换”才保留上面设置的 22↔8 插值起点。
            if (!_preserveRadiusTransition)
                _radiusFrom = _radiusTo = RadiusForMode(CFG.C.Mode);
            _preserveRadiusTransition = false;
            bool suppressOldFrame = _suppressModeOldSnapshot;
            bool keepIdleOldFrame = _modeSwitchIdleMorph;
            _modeSwitchIdleMorph = false;
            if (suppressOldFrame)
            {
                if (oldFull != null) { try { oldFull.Dispose(); } catch { } oldFull = null; }
                _suppressModeOldSnapshot = false;
            }
            if (!suppressOldFrame && !suppressAutoOld && oldFull == null && from.Width > 2 && from.Height > 2 && !_morphOut)
            {
                // 几何/模式动画如果调用方没带旧帧，也抓当前画面；
                // 空白起点比多保留 90ms 的旧材质更难看。
                try { oldFull = CaptureLastFrame(); } catch { oldFull = null; }
            }
            if (_morphOldFull != null) { try { _morphOldFull.Dispose(); } catch { } _morphOldFull = null; }
            // 从常驻胶囊打开面板时，旧胶囊里的歌名/时间只有一行，留着它做
            // 旧帧淡出会和顶部新标题叠成两套字；胶囊壳本身又几乎不占空间，
            // 直接不保留旧帧，让新面板从第一帧就在壳里按自然尺寸被裁出。
            if (!keepIdleOldFrame && oldFull != null && !DualActive(_kind) && from.Height <= UiLen(IdleBaseHeight() + 6)
                && from.Width <= UiLen(IdleBaseWidth() + 6))
            {
                try { oldFull.Dispose(); } catch { }
                oldFull = null;
            }
            _morphOldFull = oldFull;
            if (_closeBmp != null) { try { _closeBmp.Dispose(); } catch { } _closeBmp = null; }
            DisposeCloseTargetSnapshot();
            if (_openOldFg != null) { try { _openOldFg.Dispose(); } catch { } _openOldFg = null; }
            if (_openNewFg != null) { try { _openNewFg.Dispose(); } catch { } _openNewFg = null; }
            if (_openFull != null) { try { _openFull.Dispose(); } catch { } _openFull = null; }
            _openOldFg = oldFg;
            // 多卡打开：不再把整组卡片拍成一张快照整体缩放。
            // 保留每张副卡的独立壳层，按 stagger 逐张长高；只有单卡才用前景快照。
            if (_kind != Kind.Idle && _extras.Count > 0)
            {
                _stackLive = true;
                _stackOut = false;
                // -2 是“整栈换主卡”的哨兵：所有新副卡从第一帧就按完整高度
                // 参与排布，不再逐张 stagger。否则旧栈 24% 已退完、新副卡
                // 还不到 30px，中间会只剩主卡和一条缝隙线。
                _stackFocus = stackSwitch ? -2 : stackFocus;
                _openNewFg = null;
                _openFull = null;
            }
            else
            {
                _stackLive = false;
                _stackOut = false;
                _stackFocus = -1;
                _openNewFg = SnapshotForeground(_kind);
                _openFull = null;
            }
            // 壳层做四边整岛缩放；只画新前景，避免旧/新两套内容在过渡帧叠影。
            _morph = true;
            _morphOut = false;
            _motion = true;
            _pressDrawRect = from;
            _pulseFromRect = from;
            _pulsePeakRect = ScaleRect(to, peakScale);
            if (CFG.C.Mode == IslandMode.Notch)
            {
                // 刘海从屏幕顶边向下长，峰值不能往上顶到屏幕外。
                _pulsePeakRect.Y = to.Y;
            }
            _pulseEndRect = to;
            _growDur = durationMs > 0 ? durationMs : Math.Max(220, CFG.C.AnimMs);
            EnsureLayer(AnimCanvas());
            _grow = 0;
            _growing = true;
            EnsureTopmost(true);
            RenderLayer(from);
            Kick();
        }

        private void StartPressLayer()
        {
            var baseR = CalcRect(HeightFor(_kind), false);
            _morph = false;
            _morphOut = false;
            _closePulse = false;
            _ms = 1.0;
            _msTarget = 1.0;
            var vr = VisualRect();
            _pressFromRect = vr.Width > 0 ? vr : (_pressDrawRect.Width > 0 ? _pressDrawRect : Bounds);
            _pressToRect = ScaleRectXY(baseR, 0.966, 0.938);
            if (CFG.C.Mode == IslandMode.Notch) _pressToRect.Y = baseR.Y;
            _pressDrawRect = _pressFromRect;
            _pressT = 0;
            _pressActive = true;
            _motion = true;
            _growing = false;
            _collapsePending = false;
            EnsureLayer(AnimCanvas());
            RenderLayer(_pressDrawRect);
            Kick();
        }

        /// <summary>
        /// 常驻idle的鼠标微缩放：进入 1.06 倍，按下回到 1.00。
        /// 走固定画布、只改绘制矩形，不移动窗口本身。
        /// </summary>
        private bool StepHover(double dt)
        {
            if (_kind != Kind.Idle || _hidden || _slideOut || _growing || _pressActive || _closePulse)
                return false;

            // 分层画布 Resize / 点击后可能补发 MouseLeave，不能只信 _hover 标志。
            // 常驻态每帧按真实光标和可见岛矩形重新判定，保证“移上去就轻微放大、
            // 移开就回常驻”，既不依赖鼠标必须再动一下，也不会在按下时抢回 1.06。
            if (!_mouseDown)
            {
                bool over = VisualRect().Contains(Cursor.Position);
                if (over != _hover)
                {
                    _hover = over;
                    _msTarget = over ? 1.06 : 1.0;
                    Kick();
                }
            }
            if (Math.Abs(_ms - _msTarget) < 0.0008 && Math.Abs(_msVel) < 0.03)
            {
                _ms = _msTarget;
                _msVel = 0;
                return false;
            }

            // ui218：鼠标微缩放从线性进度改为临界阻尼弹簧，带真实速度、可中途折返。
            // 悬停进入/离开与按下回弹共用同一条连续轨迹，不会再以固定斜率机械移动。
            double omega = _mouseDown ? 24.0 : 15.0;
            DualSpringStep(ref _ms, ref _msVel, _msTarget, 0.90, omega,
                Math.Max(0.001, Math.Min(0.04, dt / 1000.0)));
            if (Math.Abs(_msTarget - _ms) < 0.0008 && Math.Abs(_msVel) < 0.03)
            {
                _ms = _msTarget;
                _msVel = 0;
            }

            var baseR = CalcRect(HeightFor(Kind.Idle), false);
            var rr = ScaleRect(baseR, _ms);
            if (CFG.C.Mode == IslandMode.Notch) rr.Y = baseR.Y;
            EnsureLayer(AnimCanvas());
            _morph = false;
            _morphOut = false;
            _motion = true;
            _pressDrawRect = rr;
            RenderLayer(rr);
            Kick();

            if (Math.Abs(_ms - 1.0) < 0.0015 && !_mouseDown && Math.Abs(_msTarget - 1.0) < 0.0015)
            {
                _motion = false;
                _pressDrawRect = Rectangle.Empty;
                EndLayer(baseR);
                _stableRect = baseR;
            }
            return true;
        }

        private void ApplyWindowScale(double scale)
        {
            var br = CalcRect(HeightFor(_kind), false);
            int nw = Math.Max(80, (int)Math.Round(br.Width * scale));
            int nh = Math.Max(18, (int)Math.Round(br.Height * scale));
            int cx = br.Left + br.Width / 2;
            int cy = br.Top + br.Height / 2;
            int x = cx - nw / 2;
            int y = cy - nh / 2;
            var wa = WorkArea();
            if (x < wa.Left) x = wa.Left;
            if (x + nw > wa.Right) x = wa.Right - nw;
            Bounds = new Rectangle(x, y, nw, nh);
            SetShape(nh);
        }

        private void SetShape(int h, bool redraw = true)
        {
            try
            {
                // 常驻 layered 模式不使用 WindowRgn；alpha 命中测试本身就按像素透明度
                // 穿透，设置 region 反而会在动画中产生边缘闪烁。
                if (_layerMode) return;
                Nat.SetPillRegion(Handle, Width, h, CFG.C.Mode == IslandMode.Notch, redraw);
            }
            catch { }
        }

        private void BeginSlide()
        {
            _slide = 0;
            StartAnimTimer();
        }

        private void StartHold(int ms)
        {
            if (ms <= 0) { StopHold(); return; }
            _holdDeadline = Environment.TickCount64 + Math.Max(600, ms);
        }

        private void StopHold()
        {
            _holdDeadline = 0;
        }

        /// <summary>
        /// 统一时钟：动画、补帧、置顶守卫、停留计时都在这一个 Tick 里分流，
        /// 不再让 5 个 WinForms Timer 在 UI 线程互相抢占。
        /// </summary>
        private void ClockTick(long now, long dt)
        {
            try
            {
                // ui180：AI 工作卡心跳超时检查放在统一时钟里——AI 转圈期间 _animRunning 常真，
                // 那时 ClockTick 只走 AnimTick 不调 FxTick，放在 FxTick 里永远等不到超时。
                CheckAiStale(now);
                // Xbox FSE 状态切换：进入时停掉桌面守卫，退出时立刻把置顶/几何拉回来。
                bool fse = XboxMode.IsActive;
                if (fse != _fseActive)
                {
                    _fseActive = fse;
                    if (!fse && IsHandleCreated && !_hidden)
                    {
                        _lastTopmostApply = 0;
                        EnsureTopmost(true);
                        RefreshBackdrop(true);
                        if (_layerMode) RenderLayer(VisualRect());
                    }
                }
                if (_animRunning) AnimTick(null, EventArgs.Empty);
                else if (now - _lastFx >= _fxInterval)
                {
                    _lastFx = now;
                    FxTick(null, EventArgs.Empty);
                }

                if (!_fseActive && now - _lastGuard >= 100)
                {
                    _lastGuard = now;
                    GuardTick(null, EventArgs.Empty);
                }

                if (!_fseActive && now - _lastTopmostCheck >= 3000)
                {
                    _lastTopmostCheck = now;
                    if (!_menuOpen) EnsureTopmost(false);
                }

                // 底色不做秒级轮询：_bgVer 一变，材质和全部卡面缓存都要重烘，
                // 背后有视频时平均色一直在动，会周期性掉帧。取色只在换主题、
                // 换 DPI、每次交互结束（Collapse）时刷新，常驻位置本来就固定。

                // 暴力模式：隐藏态下鼠标压到屏幕顶端就把岛拉下来，这是唯一的退出入口。
                PeekTopForBrutal();

                if (_holdDeadline > 0 && now >= _holdDeadline)
                {
                    // 指针还停在岛上时不能把 deadline 清 0 —— 那样会永久停在展开态，
                    // 之后鼠标移开也不会再收（用户实测就是“卡死在那边”）。
                    if (!_hover && !_menuOpen) { _holdDeadline = 0; Collapse(); }
                    else _holdDeadline = now + 400;
                }

                // 动画看门狗：只在“应该由 AnimTick 推进”的形变阶段生效。
                // 拖拽/隐藏手势/滑动都有自己的绘制循环，不能算停滞。
                // 超过 1.2s 没有任何动画帧推进（时钟异常、异常分支把 _growing
                // 留下没清），强制落位到当前卡片的静息矩形，避免岛停在半开
                // 尺寸或一张空透明画布上“卡住”。
                if ((_growing || _morph || _pressActive) && !_dragging && !_hideDrag
                    && !_gestureMorph && !_gestureAnimating && now - _lastAnim > 1200)
                {
                    SettleAnimationAfterFault("watchdog " + (now - _lastAnim) + "ms");
                }

                // 延迟的常驻底色重采：只有岛完全静止、没在动画、没被悬停时才做。
                // 早到就往后顺延，宁可晚一点换色，也不在形变帧上叠一次全表重烘。
                if (_bgWantAt > 0 && now >= _bgWantAt)
                {
                    if (!_growing && !_closePulse && !_morph && !_pressActive && !_motion
                        && _kind == Kind.Idle && !_hidden && !_slideOut && !_hover && !_menuOpen)
                    {
                        _bgWantAt = 0;
                        if (RefreshBackdrop()) InvalidateIsland();
                    }
                    else _bgWantAt = now + 400;
                }

                // 切到别的程序就收回临时卡：点进浏览器/资源管理器后岛不该一直挂着。
                // 拖出文件期间（_portalDragging）和按住态不打断，避免把正在拖的卡收掉。
                if (now - _lastFgCheck >= 400)
                {
                    _lastFgCheck = now;
                    var fg = Nat.GetForegroundWindow();
                    // ui181：AI 任务卡（working 进行中 / done·error 的 9 秒停留）不随焦点切换收掉——
                    // XG Work 在后台跑、用户点别处是常态，进度卡必须留在屏幕上；
                    // 它们由 done/error 停留计时或心跳超时收尾。
                    bool aiTaskCard = _kind == Kind.Ai && _ai != null &&
                        (_ai.Working || ((_ai.Done || _ai.Failed) && _holdDeadline > 0));
                    // 设备连接卡属于短时系统提示：在 hold 停留期内不随焦点切换提前收掉，
                    // 否则用户刚切去设置/其他窗口看设备，通知就瞬间消失。
                    bool devTaskCard = _kind == Kind.Device && _deviceAt > 0 &&
                        now - _deviceAt < _deviceHoldMs + 600;
                    // ui215：运行中的计时器 / 正在响铃的闹钟是持续活动卡，切到别的窗口不收起。
                    bool clockTaskCard = ClockShouldStayExpanded();
                    if (_fgWatch != IntPtr.Zero && fg != _fgWatch && fg != Handle
                        && _kind != Kind.Idle && !_hover && !_menuOpen
                        && !_portalDragging && !_pressActive && !_growing && !_morph
                        && !aiTaskCard && !devTaskCard && !clockTaskCard)
                    {
                        Collapse();
                    }
                    _fgWatch = fg;
                }

                int next = _animRunning ? AnimationInterval() : _fxInterval;
                // AI 工作态 spinner 也按 60fps 预算；不要为了一个小转圈
                // 把整座岛压回 55ms/18fps。
                bool aiOnly = _ai != null && _ai.Working &&
                              !_growing && !_morph && !_pressActive && !_motion && _rel >= 1;
                if (aiOnly) next = Math.Max(next, 12);
                if (next > 100) next = 100;                 // 置顶/样式守卫最低 100ms 一次
                if (_holdDeadline > 0 && _holdDeadline > now)
                    next = Math.Min(next, Math.Max(15, (int)(_holdDeadline - now)));
                _clock.SetInterval(next);
            }
            catch (Exception ex) {
                Log.E("UI 时钟异常：" + ex.Message);
                // 异常如果发生在 AnimTick 里，_growing/_morph 会残留成 true，
                // 下一帧继续抛同一处异常 —— 岛就永远停在半开、点不动。
                // 这里立刻归位，保证异常后仍然是一颗能正常点击的岛。
                try { SettleAnimationAfterFault("clock-ex " + ex.Message); } catch { }
            }
        }

        /// <summary>
        /// 动画状态异常时强制落位：清掉所有过渡标记，按当前 kind 的静息矩形
        /// 整面重画一帧。只在动画/按压阶段调用，静止态直接跳过。
        /// </summary>
        private void SettleAnimationAfterFault(string why)
        {
            if (!_growing && !_morph && !_pressActive && !_motion) return;
            try
            {
                Log.W("动画异常归位：" + why + " kind=" + _kind + " grow=" + _grow.ToString("F2"));
                _growing = false;
                _morph = false;
                _morphOut = false;
                _closePulse = false;
                _pressActive = false;
                _motion = false;
                _closeAfterOpen = false;
                _stackLive = false;
                _stackOut = false;
                _stackFocus = -1;
                _pressDrawRect = Rectangle.Empty;
                _grow = 1.0;
                _radiusFrom = _radiusTo = RadiusForMode(CFG.C.Mode);
                if (_layerMode && IsHandleCreated && Visible)
                {
                    var r = CalcRect(HeightFor(_kind), false);
                    EndLayer(r);
                    _stableRect = r;
                    InvalidateIsland();
                }
                else
                {
                    _animRunning = false;
                    SetHighResolution(false);
                    _lastAnim = 0;
                    InvalidateIsland();
                }
            }
            catch (Exception ex) { Log.E("动画归位失败：" + ex.Message); }
        }

        private void StartAnimTimer()
        {
            _animRunning = true;
            SetHighResolution(true);
            _clock.SetInterval(AnimationInterval());
            // 动画由统一 UiClock 驱动；渲染慢时自动降到 30/20fps，避免 60fps 下持续掉帧。
        }

        private void SetHighResolution(bool on)
        {
            if (_timerHighRes == on) return;
            _timerHighRes = on;
            try
            {
                // 只在形变动画期间把系统定时器精度提到 1ms。WinForms Timer 默认
                // 受 15.6ms 系统节拍影响，16ms 间隔常被打成 31ms，看起来就是卡顿；
                // 动画结束立即恢复，常驻低帧率不付这份功耗。
                if (on) Nat.timeBeginPeriod(1);
                else Nat.timeEndPeriod(1);
            }
            catch { }
        }

        private int AnimationInterval()
        {
            // 目标固定为 60fps：单帧绘制越贵，定时器等待就越短，让
            // “等待 + 绘制”尽量贴近 16ms。旧写法按 EMA 直接跳到 30/50ms，
            // 一张 480 宽的高 DPI 卡只要首帧 14ms，整段动画就被压到 20fps，
            // 看起来就是“所有动画都发涩”。
            double ms = _renderEmaMs;
            int wait = (int)Math.Round(16.0 - ms);
            if (wait < 8) wait = 8;
            if (wait > 15) wait = 15;
            return wait;
        }

        private void Kick()
        {
            _lastAnim = Environment.TickCount64;
            StartAnimTimer();
        }

        private void AnimTick(object s, EventArgs e)
        {
            bool busy = false;
            long now = Environment.TickCount64;
            if (_lastAnim == 0) _lastAnim = now;
            double dt = Math.Max(1, Math.Min(40, now - _lastAnim));
            if (_peekUntil > 0 && now > _peekUntil)
            {
                _peekUntil = 0;
                ApplyMode(true);
            }
            if ((_growing || _morph || _motion) && _animStartAt == 0)
            {
                _animStartAt = now;
                _animDtMin = 999;
                _animDtMax = 0;
            }
            if (_growing || _morph || _motion)
            {
                _animFrames++;
                if (dt < _animDtMin) _animDtMin = dt;
                if (dt > _animDtMax) _animDtMax = dt;
            }
            _lastAnim = now;
            // 连续量走统一时基：音量/帧率/AI 进度/性能三项在 180–260ms 内
            // 趋近目标，既不会数字硬跳，也不会脱离壳动画另开一条时间线。
            bool valuesMoving = _volAnim.Step(dt, 55);
            valuesMoving |= _fpsAnim.Step(dt, 110);
            valuesMoving |= _aiProgAnim.Step(dt, 90);
            valuesMoving |= _extractProgAnim.Step(dt, 120);
            valuesMoving |= _cpuAnim.Step(dt, 130);
            valuesMoving |= _gpuAnim.Step(dt, 130);
            valuesMoving |= _ramAnim.Step(dt, 130);
            if (valuesMoving) busy = true;
            double step = dt / Math.Max(80, CFG.C.AnimMs);

            // 手势形变帧由鼠标/边缘轮询驱动，动画计时器在这里只负责“松手后的
            // 短落位”；拖动期间绝不能走 EndLayer 把正在变形的按压帧清掉。
            if (_gestureAnimating)
            {
                StepGestureSettle(dt);
                return;
            }
            if (_gestureMorph)
            {
                _motion = true;
                return;
            }

            // XG Flow 等壳层偶尔会把 WS_EX_LAYERED 摘掉；动画中一旦被摘，
            // UpdateLayeredWindow 就不会显示新帧。这里每帧只做一次极轻的样式校验。
            if (_layerMode)
            {
                try
                {
                    int ex = Nat.GetWindowLong(Handle, Nat.GWL_EXSTYLE);
                    if ((ex & 0x00080000) == 0)
                    {
                        Nat.SetLayered(Handle, true);
                        Nat.ClearRegion(Handle);
                    }
                }
                catch { }
            }

            if (_t < 1)
            {
                _t = Math.Min(1, _t + step);
                busy = true;
            }

            if (_slide < 1)
            {
                _slide = Math.Min(1, _slide + dt / Math.Max(160, _slideDur));
                busy = true;
                _motion = true;
                var r = _slideFromRect.Width > 0 ? _slideFromRect : CalcRect(HeightFor(_kind), false);
                var off = _slideToRect.Width > 0 ? _slideToRect : CalcRect(HeightFor(_kind), true);
                if (_slideOut)
                {
                    // 隐藏：整岛向上滑出屏幕，两端都收速度，避免起步被“拽走”的硬感。
                    double eo = _slide * _slide * (3 - 2 * _slide);
                    int y = (int)(r.Top + (off.Top - r.Top) * eo);
                    _pressDrawRect = new Rectangle(r.Left, y, r.Width, r.Height);
                    RenderLayer(_pressDrawRect);
                    if (_slide >= 1)
                    {
                        _slideOut = false; _hidden = true; _motion = false; _pressDrawRect = Rectangle.Empty;
                        _stableRect = VisualRect();
                        StartEdgeWatch();
                    }
                }
                else
                {
                    // 滑入：从屏幕外回到可见位，使用同一条 smoothstep，首尾速度为零。
                    double e2 = _slide * _slide * (3 - 2 * _slide);
                    int y = (int)(off.Top + (r.Top - off.Top) * e2);
                    _pressDrawRect = new Rectangle(r.Left, y, r.Width, r.Height);
                    RenderLayer(_pressDrawRect);
                    if (_slide >= 1)
                    {
                        _motion = false; _pressDrawRect = Rectangle.Empty; _stableRect = VisualRect();
                        if (_hidden) StartEdgeWatch(); else StopEdgeWatch();
                    }
                }
            }

            bool hoverBusy = StepHover(dt);
            if (hoverBusy) busy = true;

            if (_growing)
            {
                if (_dualAnimActive)
                {
                    // ui212：双卡弹簧动画自己推进几何/渲染/收尾，不按 _grow 线性进度缩放整岛。
                    busy = true;
                    StepDualAnim(dt);
                }
                else
                {
                _grow = Math.Min(1, _grow + dt / _growDur);
                busy = true;
                double t = _grow;
                double se;
                if (_closePulse)
                {
                    // 第二次点击关闭：展开面板 → 略小于常驻 → 常驻，和打开方向相反。
                    var under = _pulsePeakRect;
                    var rr = t <= 0.70
                        ? LerpRect(_pulseFromRect, under, 1 - Math.Pow(1 - t / 0.70, 3.0))
                        : LerpRect(under, _pulseEndRect, SmoothStep(0.70, 1.0, t));
                    rr.Y = _pulseEndRect.Y;
                    // 高度先压到位：卡是 480×240、胶囊是 300×46，宽高同曲线插值时
                    // 中段会出现 375×140 这种“又窄又高”的怪形状，看起来像旧卡
                    // 没退干净。让高度在 62% 前基本压平，宽度再慢慢收窄。
                    double seH = SmoothStep(0.0, 0.38, t);
                    int biasH = (int)Math.Round(_pulseFromRect.Height
                        + (_pulseEndRect.Height - _pulseFromRect.Height) * seH);
                    if (biasH < rr.Height) rr.Height = Math.Max(1, biasH);
                    RenderLayer(rr);
                    _pressDrawRect = rr;
                    if (_grow >= 1)
                    {
                        _growing = false;
                        _closePulse = false;
                        _kind = Kind.Idle;
                        _extras.Clear();
                        _dualSecondary = Kind.Idle;
                        _pressActive = false;
                        _ms = 1.0;
                        _msVel = 0;
                        _msTarget = _hover && !_mouseDown ? 1.06 : 1.0;
                        var idleRect = CalcRect(HeightFor(Kind.Idle), false);
                        EndLayer(idleRect);
                        _stableRect = idleRect;
                        _t = 0;
                        _expanding = false;
                    }
                }
                else if (_collapsePending && _collapsePhase == 1)
                {
                    se = t * t * (3 - 2 * t);                    // 关闭：整体收缩，干脆不弹
                    var cr = LerpRect(_pulseFromRect, _pulseEndRect, se);
                    // 高度必须先到位：收起时如果宽高同曲线，会出现“又窄又高”的空壳，
                    // 看上去就是一张旧卡还挂在胶囊上面。让高度在 62% 前压到胶囊高度，
                    // 之后只剩宽度收窄，视觉上就是一颗胶囊被捏回去。
                    double seH = SmoothStep(0.0, 0.38, t);
                    cr.Height = (int)Math.Round(_pulseFromRect.Height
                        + (_pulseEndRect.Height - _pulseFromRect.Height) * seH);
                    cr.Height = Math.Max(1, cr.Height);
                    cr.Y = _pulseEndRect.Y;
                    RenderLayer(cr);
                    _pressDrawRect = cr;
                }
                else
                {
                    // 整岛四边缩放：用 smoothstep 让前 30% 更轻，避免第一帧就把
                    // 新卡几乎撑到目标尺寸；后段再靠轻微过冲回落。
                    se = t * t * (3 - 2 * t);
                    double peak = Math.Max(1.0, (double)_pulsePeakRect.Width / Math.Max(1, _pulseEndRect.Width));
                    var baseRect = LerpRect(_pulseFromRect, _pulseEndRect, se);
                    double wT = SmoothStep(0.55, 1.0, t);
                    double late = Math.Sin(Math.PI * wT);
                    double overH = Math.Max(0, peak - 1) * _pulseEndRect.Height;
                    double overW = Math.Max(0, peak - 1) * _pulseEndRect.Width * 0.70;
                    int nw = Math.Max(60, (int)Math.Round(baseRect.Width + overW * late));
                    int nh = Math.Max(18, (int)Math.Round(baseRect.Height + overH * late));
                    int cx = baseRect.Left + baseRect.Width / 2;
                    int cy = baseRect.Top + baseRect.Height / 2;
                    var rr = new Rectangle(cx - nw / 2, cy - nh / 2, nw, nh);
                    if (CFG.C.Mode == IslandMode.Notch)
                        rr.Y = _pulseEndRect.Y;
                    else
                    {
                        // 浮岛靠近屏幕上/下边缘时，四边过冲也必须夹在工作区：
                        // 否则圆角顶部会伸到屏幕外，看起来像被平切。
                        var wa = WorkArea();
                        if (rr.Top < wa.Top) rr.Y = wa.Top;
                        else if (rr.Bottom > wa.Bottom) rr.Y = wa.Bottom - rr.Height;
                    }
                    RenderLayer(rr);
                    _pressDrawRect = rr;
                }
                if (_grow >= 1)
                {
                    _growing = false;
                    if (_collapsePending && _collapsePhase == 1)
                    {
                        // 面板已经整体缩到 58%，现在切回常驻胶囊并弹一下
                        _collapsePending = false;
                        _collapsePhase = 0;
                        _kind = Kind.Idle;
                        _extras.Clear();
                        _dualSecondary = Kind.Idle;
                        _pressActive = false;
                        _t = 0; _expanding = false;
                        var fromSmall = _pressDrawRect;
                        var idleRect = CalcRect(HeightFor(Kind.Idle), false);
                        StartPulse(fromSmall, idleRect, 1.18);
                    }
                    else
                    {
                        // 展开脉冲自然走完：整体落位到目标矩形，清掉所有过渡快照。
                        // 连点打断已在 Collapse() 里当场反向（StartCloseReverse），
                        // 不再有“等展开走完再自动收”的延迟路径。
                        _closeAfterOpen = false;
                        EndLayer(_pulseEndRect);
                        // 回到常驻后要重采一次底色：卡片展开时采的是“卡背后那张桌面”，
                        // 收起来应该换成胶囊背后那一条的颜色，否则常驻会一直带着
                        // 展开时的色。但绝不能在这一帧采 —— 这里是动画收尾，正好叠上
                        // 重烘全表缓存的冷路径。只登记一个时间点，交给守卫时钟在
                        // 岛彻底静止后再采。
                        _bgWantAt = Environment.TickCount64 + 900;
                    }
                }
                }
            }
            else if (_pressActive)
            {
                _pressT = Math.Min(1, _pressT + dt / 70.0);
                double pe = 1 - Math.Pow(1 - _pressT, 3);
                _pressDrawRect = LerpRect(_pressFromRect, _pressToRect, pe);
                RenderLayer(_pressDrawRect);
                busy = true;
                if (_pressT >= 1)
                {
                    // 按住期间停在压下的矩形上，不能自动 EndLayer 弹回预设大小；
                    // 松开时再由 ClickIsland / Collapse 走反向关闭。
                    _pressT = 1;
                    _pressDrawRect = _pressToRect;
                    RenderLayer(_pressDrawRect);
                }
            }

            if (_rel < 1)
            {
                _rel = Math.Min(1, _rel + dt / 220.0);
                busy = true;
            }

            // AI 正在工作时，转圈必须真的在转。分层窗口不会自己重绘，
            // 这里以约 18fps 重提交同一张面板，只换 spinner 的角度，不再触发整岛形变。
            bool aiSpinning = !_hidden && _ai != null && _ai.Working;
            if (aiSpinning)
            {
                busy = true;
                if (_lastSpin == 0) _lastSpin = now;
                if (now - _lastSpin >= 55)
                {
                    _lastSpin = now;
                    if (_layerMode) RenderLayer(CurrentVisualRect());
                    else InvalidateIsland();
                }
            }
            // ui196：设备图标到场微动效（约 0.98s）需要自己的补帧，否则分层窗口在形变结束后
            // 直接停表，开盖/声波/打印出纸动效只会停在第一帧。只跑一次，不循环。
            // ui197：改为“设备卡 / 展开卡内含设备副卡时持续循环补帧”（约 30fps），
            // 让 TWS 开盖旋转、打印机吐纸、键盘背光波等专属动画在卡片停留期间真正播完循环；
            // 常驻空闲胶囊里的 20px 徽标仍使用静态英雄帧，避免常驻态无意义地持续重绘。
            bool devAnim = !_hidden && !_slideOut && _device != null
                && (_kind == Kind.Device || _extras.Contains(Kind.Device));
            if (devAnim)
            {
                busy = true;
                if (now - _lastDevAnim >= 33 && !_morph && !_growing && !_stackLive && !_stackOut && !_motion && !_pressActive)
                {
                    _lastDevAnim = now;
                    if (_layerMode) RenderLayer(CurrentVisualRect());
                    else InvalidateIsland();
                }
            }

            if (!busy)
            {
                // 悬停放大停在 1.06 时不要做结束清理，否则会一帧弹回 1.00。
                bool holdHover = _kind == Kind.Idle && !_hidden && !_mouseDown &&
                                 Math.Abs(_ms - 1.0) > 0.0015;
                if (holdHover)
                {
                    // 之前这里直接 return，会让 16ms 动画时钟永远空转，
                    // 其他补帧也被 _animRunning 挡住，表现为“鼠标移上去后常驻动效全停”。
                    // 现在交给统一时钟：关掉动画相位，只保留低频补帧。
                    _animRunning = false;
                    SetHighResolution(false);
                    _lastAnim = 0;
                    return;
                }

                // 保险：按下动画/异常分支结束后若还残留在分层模式，恢复成普通窗口，
                // 否则会留下一个 alpha 全空的分层窗口（表现就是岛完全消失）。
                if (_layerMode) EndLayer(CalcRect(HeightFor(_kind), false));
                _animRunning = false;
                SetHighResolution(false);
                _lastAnim = 0;
                if (_kind == Kind.Idle && CFG.C.Mode == IslandMode.Hidden && !_hiddenPinned)
                {
                    ApplyMode(false);
                }
            }
            // 分层模式由 UpdateLayeredWindow 直接提交，不需要 WinForms 再走一遍 OnPaint。
            if (!_layerMode) InvalidateIsland();
        }

        // ---------- input ----------
        protected override void OnMouseDown(MouseEventArgs e)
        {
            var lp = EventLogical(e);
            // 隐藏态没有可见岛，不接收任何点击；手势唤回后的 450ms 也不接，
            // 否则松手那一帧会把刚回到常驻位的胶囊点成性能卡。
            if (_hidden || Environment.TickCount64 < _gestureClickGuardUntil)
            {
                base.OnMouseDown(e);
                return;
            }
            // 动画中（_growing）也允许点清空：它就是“立刻收掉”，幂等且不会打断别的状态；
            // 之前把 _growing 挡在外面，展开那 140ms 里连点会觉得按钮完全没反应。
            if (e.Button == MouseButtons.Left && _kind == Kind.Portal && !_pressActive && !IsDualNow)
            {
                // 右上「清空」：只清缓存，不动源文件。
                if (_portalClearRect.Contains(lp))
                {
                    PortalHub.Clear();
                    StopHold();
                    Log.I("传送门已清空");
                    _mouseDown = false;
                    Collapse();
                    base.OnMouseDown(e);
                    return;
                }
                // 行尾 ×：直接删掉这一条暂存，不进入拖出。
                for (int i = 0; i < _portalDelRects.Count && i < _portalView.Count; i++)
                {
                    if (!_portalDelRects[i].Contains(lp)) continue;
                    var victim = _portalView[i];
                    PortalHub.Remove(victim.Id);
                    Log.I("传送门删除：" + victim.Name);
                    // 这次点击已在按下时处理完，松手不要再走一遍卡片点击（否则会误点下一行）。
                    _portalDragJustDone = true;
                    _mouseDown = false;
                    if (PortalHub.Count == 0) Collapse();
                    else InvalidateIsland();
                    base.OnMouseDown(e);
                    return;
                }
                // 按住某一行：先记下来，移动超过阈值才真正 DoDragDrop，
                // 原地松手仍然是一次普通点击（定位文件）。
                int pi = HitPortalRow(lp);
                if (pi >= 0)
                {
                    _portalDragIndex = pi;
                    _portalDragging = false;
                    _portalDragJustDone = false;
                    _portalPressPos = Cursor.Position;
                    Capture = true;
                    InvalidateIsland();
                    base.OnMouseDown(e);
                    return;
                }
                // 点进了 Portal 卡但没命中任何热区：留一行诊断（用户报“点了没反应”时
                // 能分清是热区没建还是别的东西挡住了）。
                if (!_portalClearRect.IsEmpty && !_portalClearRect.Contains(lp) && HitPortalRow(lp) < 0)
                    Log.I("PortalClick miss lp=" + lp.X + "," + lp.Y + " clear=" + _portalClearRect);
            }
            if (e.Button == MouseButtons.Left && IsDualNow && !_pressActive && !_growing && !_closePulse)
            {
                // ui209：两张独立卡各自的热区（音乐播放键/进度条、传送门清空/翻页/删除/按住拖出）。
                if (HandleDualDown(lp)) { base.OnMouseDown(e); return; }
            }
            if (e.Button == MouseButtons.Left && _kind == Kind.Media && _media != null && !IsDualNow)
            {
                if (_media.CanControl && _mediaPrevRect.Contains(lp))
                {
                    _mediaPrevPressed = true;
                    Capture = true;
                    return;
                }
                if (_media.CanControl && _mediaNextRect.Contains(lp))
                {
                    _mediaNextPressed = true;
                    Capture = true;
                    return;
                }
                if (_mediaPlayRect.Contains(lp))
                {
                    _mediaPlayPressed = true;
                    Capture = true;
                    return;
                }
                var hit = Rectangle.Inflate(_mediaBarRect, 4, 10);
                if (_media.CanSeek && _media.DurationMs > 0 && _mediaBarRect.Width > 32 && hit.Contains(lp))
                {
                    _mediaScrubbing = true;
                    Capture = true;
                    MediaScrubAt(lp.X);
                    return;
                }
            }
            if (e.Button == MouseButtons.Left && _kind == Kind.Clock && !IsDualNow && !_growing && !_closePulse)
            {
                if (!_clockMainRect.IsEmpty && _clockMainRect.Contains(lp))
                {
                    _clockMainPressed = true;
                    _clockSubPressed = false;
                    Capture = true;
                    Kick();
                    InvalidateIsland();
                    base.OnMouseDown(e);
                    return;
                }
                if (!_clockSubRect.IsEmpty && _clockSubRect.Contains(lp))
                {
                    _clockSubPressed = true;
                    _clockMainPressed = false;
                    Capture = true;
                    Kick();
                    InvalidateIsland();
                    base.OnMouseDown(e);
                    return;
                }
            }
            if (e.Button == MouseButtons.Left)
            {
                bool ctrl = (ModifierKeys & Keys.Control) == Keys.Control;
                PressLeftCore(lp, ctrl);
            }
            base.OnMouseDown(e);
        }

        /// <summary>
        /// 左键按下的通用分支（OnMouseDown 与 tap-seq 诊断共用同一条路径）。
        /// 跟手的关键：展开/收起动画途中按下这一下就**当场**反向，不等松手；
        /// WinForms 在双击间隔内的第二、三下会带 e.Clicks≥2，这里不再特殊对待，
        /// 连点每一都在按下瞬间得到响应。
        /// </summary>
        private void PressLeftCore(Point lp, bool ctrl)
        {
            _dragging = false;
            _hideDrag = false;
            _hideDragReady = false;
            _dragStart = Cursor.Position;
            _dragRect = VisualRect();
            _mouseDownAt = Environment.TickCount64;
            // 默认锁定位移：只有按住 Ctrl 再拖才允许改位置，
            // 避免普通点击/滑动时把岛拖到屏幕边上。常驻态另有“向上拖隐藏”
            // 手势，只改变绘制位置，不动 OffsetY。
            // ui199：位置锁定 —— 灵动岛/常驻胶囊不允许拖动到任何其它位置。
            // 旧版默认常驻态可拖、Ctrl+拖也可拖，正是 OffsetX 被写成 291 的入口；
            // 这里彻底关闭（保留参数只为不改调用方签名）。向上快滑隐藏手势仍可用。
            _dragAllowed = false;
            _tapDownHandled = false;
            if (_mouseDown || _pressActive) return;
            _mouseDown = true;
            _hideDragReady = !ctrl && _kind == Kind.Idle && !_hidden && !_slideOut
                && CFG.C.Mode == IslandMode.Floating;
            if (_growing && _kind != Kind.Idle)
            {
                // 动画途中按下（展开中 → 当场反向缩回；收起中 → 当场取消收起重新展开）。
                // _tapDownHandled 让这次松手不再当成一次新的点击重复触发。
                _tapDownHandled = true;
                _lastTapAt = Environment.TickCount64;
                _msTarget = 1.0;
                if (_dualAnimActive)
                {
                    if (_dualTargetOpen)
                    {
                        RetargetDual(false);
                        _t = 0; _expanding = false;
                        StopHold();
                    }
                    else
                    {
                        Show(_kind, 6000);
                    }
                    return;
                }
                if (_closePulse) Show(_kind, 6000);
                else Collapse();
                return;
            }
            if (_kind == Kind.Idle && !_hidden && !_slideOut)
            {
                // 快速连点节奏中，打断后的某一击可能正好落回常驻态：以前这一下
                // 按下没反应、要等松手才重开，连点里就出现“空一拍”。距上一击
                // 不到 560ms 时按下即直接从常驻打开（拖拽手势仍由 4px 死区兜底）。
                if (!_portalDragJustDone && Environment.TickCount64 - _lastTapAt < 560)
                {
                    var now2 = Environment.TickCount64;
                    _tapDownHandled = true;
                    _lastTapAt = now2;
                    _msTarget = 1.0;
                    _ms = 1.0;
                    _msVel = 0;
                    var from = CurrentVisualRect();
                    _motion = from.Width > 0;
                    _pressDrawRect = from;
                    _stableRect = from;
                    if (_layerMode && from.Width > 0) RenderLayer(from);
                    _pressTarget = 1.0;
                    _rel = 1.0;
                    Kick();
                    ClickIsland(lp);
                    return;
                }
                // 悬停是 1.06，按下先回到预设常驻 1.00；不额外缩到 0.94。
                _msTarget = 1.0;
                Kick();
            }
            else
            {
                // 已展开的面板按下轻微压一下，松开再走反向关闭。
                StartPressLayer();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_mediaScrubbing)
            {
                MediaScrubAt(EventLogical(e).X);
                return;
            }

            if ((_kind == Kind.Portal || IsDualNow) && !_hidden && !_slideOut && !(IsDualNow && _growing))
            {
                if (_portalDragIndex >= 0 && e.Button == MouseButtons.Left && !_portalDragging)
                {
                    var pnow = Cursor.Position;
                    if (Math.Abs(pnow.X - _portalPressPos.X) > 6 || Math.Abs(pnow.Y - _portalPressPos.Y) > 6)
                    {
                        StartPortalDrag();
                        base.OnMouseMove(e);
                        return;
                    }
                }
                var lpP = EventLogical(e);
                int hov = IsDualNow ? HitDualPortalRow(lpP) : HitPortalRow(lpP);
                if (hov != _portalHover) { _portalHover = hov; InvalidateIsland(); }
            }

            // 常驻态正常左键向上拖：只认“明显向上”，避免横向微动误触。
            // 快速连点时手指/鼠标会轻微上飘，旧阈值 -4px 一碰就进入隐藏手势，
            // 岛会直接滑走并被切成 Hidden 模式（表现就是“闪退、点不回来”）。
            // ColorOS 17 的柔性反馈是“拖到哪跟到哪”，所以隐藏手势只接
            // **快速上甩**（220ms 内、上移 32px 以上）；慢慢往上拖是移动岛，
            // 不能一碰就往回缩。
            if (e.Button == MouseButtons.Left && _hideDragReady && !_hideDrag && !_dragging)
            {
                var now = Cursor.Position;
                int dx = now.X - _dragStart.X;
                int dy = now.Y - _dragStart.Y;
                long held = Environment.TickCount64 - _mouseDownAt;
                if (held <= 220 && dy <= -32 && Math.Abs(dy) > Math.Abs(dx) * 1.25)
                    StartHideDrag(now);
            }
            if (_hideDrag)
            {
                UpdateHideDrag();
                base.OnMouseMove(e);
                return;
            }

            // 媒体三键/进度条与副卡行的悬停反馈。只在命中区变化时重绘，
            // 不在每次 MouseMove 都刷整岛，保证拖动/划过时仍然轻。
            if (!_hidden && !_slideOut)
            {
                var lpH = EventLogical(e);
                int hot = -1;
                if ((_kind == Kind.Media || IsDualNow) && _media != null)
                {
                    Rectangle pr = IsDualNow ? _dualMediaPrevRect : _mediaPrevRect;
                    Rectangle py = IsDualNow ? _dualMediaPlayRect : _mediaPlayRect;
                    Rectangle nx = IsDualNow ? _dualMediaNextRect : _mediaNextRect;
                    Rectangle br = IsDualNow ? _dualMediaBarRect : _mediaBarRect;
                    if (pr.Contains(lpH)) hot = 1;
                    else if (py.Contains(lpH)) hot = 2;
                    else if (nx.Contains(lpH)) hot = 3;
                    else if (Rectangle.Inflate(br, 4, 10).Contains(lpH)) hot = 4;
                }
                if (hot != _mediaHot) { _mediaHot = hot; InvalidateIsland(); }

                int extra = -1;
                if (_kind != Kind.Idle && _extras.Count > 0 && !IsDualNow)
                {
                    for (int i = 0; i < _extras.Count; i++)
                    {
                        int eh = ExtraVisibleHeight(i);
                        if (eh <= 1) continue;
                        var hit = new Rectangle(0, ExtraTop(i), LogicalW(), eh);
                        if (hit.Contains(lpH)) { extra = i; break; }
                    }
                }
                if (extra != _extraHover) { _extraHover = extra; InvalidateIsland(); }
            }

            // 分层画布比岛本身大，不能只按 Form 的 Enter/Leave 判定悬停；
            // 只有指针真正落在可见岛矩形里才放大，避免在透明画布上误触发。
            if (!_mouseDown && _kind == Kind.Idle &&
                !_hidden && !_slideOut && !_growing && !_pressActive)
            {
                bool onIsland = VisualRect().Contains(PointToScreen(e.Location));
                _hover = onIsland;
                if (onIsland && _msTarget < 1.05)
                {
                    _msTarget = 1.06;
                    Kick();
                }
                else if (!onIsland && Math.Abs(_msTarget - 1.0) > 0.001)
                {
                    _msTarget = 1.0;
                    Kick();
                }
            }

            if (e.Button == MouseButtons.Left || _dragging) SoftDragFrame(Cursor.Position);
            base.OnMouseMove(e);
        }

        /// <summary>
        /// 软体拖拽的一帧：先判是否该接管（按下 + 超过 4px 死区 + 不是上甩），
        /// 接管后 1:1 跟手。抽成独立方法，鼠标路径和诊断入口共用同一份判定，
        /// 避免“诊断能跑、真机不跟手”的分叉。
        /// </summary>
        private void SoftDragFrame(Point now)
        {
            // ColorOS 17 的柔性反馈是「按下即响应、拖拽贴合指尖」：
            // 不再等长按 200ms 才接管，位移超过 4px 就进入拖动；而且
            // **不重置 _dragStart** —— 位移从按下点算，进入拖动的第一帧
            // 就已经对齐指针。旧写法把起点重置成当前点，前面移动的那几像素
            // 被吞掉，看起来就是“手先走、岛后追”。
            // ui199：位置锁定，任何鼠标/触控拖动都不改变岛的位置；只保留向上快滑隐藏。
            bool canSoftDrag = false;
            if (!_dragging && !_softSettle && !_hideDrag && canSoftDrag)
            {
                int ddx = now.X - _dragStart.X, ddy = now.Y - _dragStart.Y;
                bool mostlyUp = ddy < -32 && Math.Abs(ddy) > Math.Abs(ddx) * 1.25;
                if (!mostlyUp && (Math.Abs(ddx) > 4 || Math.Abs(ddy) > 4))
                {
                    _dragging = true;
                    if (CFG.C.Mode == IslandMode.Notch) return;
                    _pressActive = false; _pressScale = 1.0; _pressTarget = 1.0;
                    _growing = false;
                    // 用目标尺寸而不是当前动画尺寸：按下时悬停放大正在收回，
                    // 直接拿 VisualRect() 会把 1.06 的中间宽高带进拖动，
                    // 松手后又缩回 1.00，看起来大小抖一下。
                    _dragRect = CalcRect(HeightFor(_kind), false);
                    _motion = true;
                    _pressDrawRect = _dragRect;
                    // 软体状态初始化：抓取点锚定（捏住哪里就从哪里长）。
                    _softX = _dragRect.Left; _softY = _dragRect.Top;
                    _softSx = _softSy = 1f; _softVX = _softVY = 0f;
                    _softHomeTop = _dragRect.Top;
                    _dragPrevPos = now;
                    _dragPrevAt = Environment.TickCount64;
                    // 锚点必须是物理像素：ScaleTransform 作用在已 Translate 到
                    // 物理坐标的 Graphics 上，除以 _uiScale 会让缩放中心偏左/偏上。
                    _softAnchor = new PointF(
                        _dragStart.X - _dragRect.Left,
                        _dragStart.Y - _dragRect.Top);
                    // 进入拖动的这一帧就对齐指针，别等下一次 MouseMove。
                    ApplySoftDrag(now);
                    return;
                }
            }
            if (_dragging) ApplySoftDrag(now);
        }

        /// <summary>
        /// 软体拖动的一帧：算速度、按方向拉伸、把岛贴到指针上。
        /// 抽出来是为了让诊断入口也能走同一条路径——注入鼠标事件在
        /// 非交互会话里会被系统丢掉，没法验证“拖一下就跑”的位移链路。
        /// </summary>
        private void ApplySoftDrag(Point now)
        {
            long tNow = Environment.TickCount64;
            float dtv = Math.Max(8, tNow - _dragPrevAt) / 1000f;
            float ivx = (now.X - _dragPrevPos.X) / dtv;
            float ivy = (now.Y - _dragPrevPos.Y) / dtv;
            _dragPrevPos = now; _dragPrevAt = tNow;
            _softVX += (ivx - _softVX) * 0.35f;
            _softVY += (ivy - _softVY) * 0.35f;
            float sp = Math.Min(1f, (float)Math.Sqrt(_softVX * _softVX + _softVY * _softVY) / 2200f);
            float axv = Math.Abs(_softVX), ayv = Math.Abs(_softVY);
            float tot = axv + ayv + 0.001f;
            float wx = axv / tot, wy = ayv / tot;
            // 沿运动方向拉伸、垂直方向压缩；±20% 封顶（鸿蒙 7 液态玻璃同款口径）。
            _softSx = 1f + 0.16f * sp * wx - 0.06f * sp * wy;
            _softSy = 1f + 0.16f * sp * wy - 0.06f * sp * wx;

            var r = new Rectangle(_dragRect.Left + (now.X - _dragStart.X),
                _dragRect.Top + (now.Y - _dragStart.Y), _dragRect.Width, _dragRect.Height);
            var wa = WorkArea();
            if (r.Left < wa.Left) r.X = wa.Left;
            if (r.Right > wa.Right) r.X = wa.Right - r.Width;
            if (r.Top < wa.Top) r.Y = wa.Top;
            if (r.Bottom > wa.Bottom) r.Y = wa.Bottom - r.Height;
            _softX = r.Left; _softY = r.Top;
            _pressDrawRect = r;
            _motion = true;
            // ui199：诊断演示只改这一帧的绘制矩形，绝不写 CFG.OffsetX/OffsetY。
            RenderLayer(r);
        }

        /// <summary>
        /// 诊断：把岛“按住”并拖到 原位+(dx,dy) 物理像素处，走真实的位移链路。
        /// 用来复现/回归“一拖就跑”——注入鼠标事件在非交互会话里不可靠。
        /// </summary>
        internal void SoftDragDemo(int dx, int dy)
        {
            if (_kind != Kind.Idle) Show(Kind.Idle, 0);
            _dragRect = VisualRect();
            _dragStart = new Point(_dragRect.Left + _dragRect.Width / 2, _dragRect.Top + _dragRect.Height / 2);
            _dragPrevPos = _dragStart;
            _dragPrevAt = Environment.TickCount64 - 24;
            _softX = _dragRect.Left; _softY = _dragRect.Top;
            _softSx = _softSy = 1f; _softVX = _softVY = 0f;
            _softHomeTop = _dragRect.Top;
            _softAnchor = new PointF(_dragRect.Width * 0.5f, _dragRect.Height * 0.5f);
            _dragging = true; _motion = true;
            ApplySoftDrag(new Point(_dragStart.X + dx, _dragStart.Y + dy));
        }

        /// <summary>诊断：结束上面的拖动态，交给弹簧吸附/回位。</summary>
        internal void SoftDragDemoRelease() => SoftRelease();

        /// <summary>
        /// 诊断：模拟「按下 → 指针移到 +dx,+dy」，走真实的接管判定
        /// （4px 死区、起点不重置）。注入鼠标事件在后台会话里会被丢弃，
        /// 只能用它回归“按住就跟着走”。
        /// </summary>
        internal void SoftPressDemo(int dx, int dy, bool release)
        {
            if (_kind != Kind.Idle) Show(Kind.Idle, 0);
            var vr = VisualRect();
            _dragStart = new Point(vr.Left + vr.Width / 2, vr.Top + vr.Height / 2);
            _mouseDown = true;
            _mouseDownAt = Environment.TickCount64;
            _dragAllowed = false;
            _hideDragReady = false;
            _hideDrag = false;
            _softSettle = false;
            SoftDragFrame(new Point(_dragStart.X + dx, _dragStart.Y + dy));
            if (release) SoftRelease();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _dragAllowed = false;
            if (_hideDrag)
            {
                _hideDragReady = false;
                FinishHideDrag();
                return;
            }
            _hideDragReady = false;
            if ((_kind == Kind.Portal || IsDualNow) && (_portalDragIndex >= 0 || _portalDragging || _portalDragJustDone))
            {
                // 拖出结束或普通点击结束：清掉按住状态，普通点击仍交给 ClickIsland。
                _portalDragIndex = -1;
                _portalDragging = false;
                Capture = false;
                InvalidateIsland();
            }
            if (_hidden || Environment.TickCount64 < _gestureClickGuardUntil)
            {
                _mouseDown = false;
                base.OnMouseUp(e);
                return;
            }
            if (_mediaScrubbing)
            {
                _mediaScrubbing = false;
                Capture = false;
                if (_mediaScrubPos >= 0)
                {
                    AudioHub.SeekTo(_mediaScrubPos);
                    _mediaAt = Environment.TickCount64;
                }
                _mediaScrubPos = -1;
                InvalidateIsland();
                return;
            }
            if (_clockMainPressed || _clockSubPressed)
            {
                bool isMain = _clockMainPressed;
                _clockMainPressed = false;
                _clockSubPressed = false;
                Capture = false;
                InvalidateIsland();
                HandleClockButton(isMain);
                return;
            }
            if (_mediaPrevPressed)
            {
                _mediaPrevPressed = false;
                Capture = false;
                AudioHub.SkipPrevious();
                return;
            }
            if (_mediaNextPressed)
            {
                _mediaNextPressed = false;
                Capture = false;
                AudioHub.SkipNext();
                return;
            }
            if (_mediaPlayPressed)
            {
                _mediaPlayPressed = false;
                Capture = false;
                AudioHub.TogglePlayPause();
                return;
            }
            if (_dragging)
            {
                _mouseDown = false;
                _pressTarget = 1.0; _pressScale = 1.0;
                _rel = 1.0;
                // 交给弹簧：继承释放速度，先投影落点，再吸附/回位。
                SoftRelease();
                return;
            }
            bool idlePress = _mouseDown && _kind == Kind.Idle;
            base.OnMouseUp(e);
            _mouseDown = false;
            if (e.Button == MouseButtons.Left)
            {
                FinishLeftRelease(EventLogical(e), idlePress, e.Clicks);
            }
            else if (e.Button == MouseButtons.Right)
            {
                if (_menuOpen) { _menu.Close(); return; }
                _pressActive = false;
                _pressTarget = 1.0; _pressScale = 1.0;
                if (_layerMode) EndLayer(CalcRect(HeightFor(_kind), false));
                StopHold();
                _menuOpen = true;
                // 必须带 owner 显示。之前无 owner 的 Show(Cursor.Position) 在
                // layered/topmost 工具窗上会被 100ms 置顶守卫立刻挤掉，表现为菜单一闪而过。
                _menu.Show(this, PointToClient(Cursor.Position));
            }
        }

        /// <summary>
        /// 左键松开后的点击处理：OnMouseUp 与诊断入口（tap / tap-seq）共用同一条路径，
        /// 保证快速连点回归测的是用户真实点击的判定。
        /// </summary>
        private void FinishLeftRelease(Point lp, bool idlePress, int clicks)
        {
            if (_tapDownHandled)
            {
                // 按下的那一刻已经反向/重开过（跟手），这次松手不再当成新点击重复触发。
                _tapDownHandled = false;
                _pressTarget = 1.0;
                _rel = 1.0;
                Kick();
                return;
            }
            if (idlePress)
            {
                // 不把悬停/按下的尺寸硬跳回 1.00 再展开；从松手当帧的真实尺寸接着长，
                // 快点击和长按都不会出现“先缩一下再弹开”的断裂。
                var from = CurrentVisualRect();
                _ms = 1.0;
                _msVel = 0;
                _msTarget = 1.0;
                _motion = from.Width > 0;
                _pressDrawRect = from;
                _stableRect = from;
                if (_layerMode && from.Width > 0) RenderLayer(from);
            }
            // ui201：刘海展开已与常驻展开同交互，松手统一恢复按压缩放并续跑时钟。
            _pressTarget = 1.0;
            _rel = 1.0;
            Kick();
            // 刚拖出过文件：这一次松手不再当成卡片点击，避免拖完立刻收起。
            _lastTapAt = Environment.TickCount64;
            if (_portalDragJustDone) _portalDragJustDone = false;
            else ClickIsland(lp);
        }

        private void MediaScrubAt(int x)
        {
            if (_media == null || _media.DurationMs <= 0 || !_media.CanSeek) return;
            var bar = IsDualNow ? _dualMediaBarRect : _mediaBarRect;
            if (bar.Width <= 0) return;
            double p = (x - bar.Left) / (double)bar.Width;
            p = Math.Max(0, Math.Min(1, p));
            _mediaScrubPos = p;
            _media.PositionMs = (long)(p * _media.DurationMs);
            _mediaAt = Environment.TickCount64;
            InvalidateIsland();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            StopHold();
            bool onIsland = _kind == Kind.Idle && !_mouseDown &&
                            VisualRect().Contains(Cursor.Position);
            _hover = onIsland;
            if (onIsland)
            {
                _msTarget = 1.06;   // 悬停未点击：轻微放大
                _rel = 1.0;
                Kick();
            }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            if (_mediaHot != -1) { _mediaHot = -1; InvalidateIsland(); }
            if (_extraHover != -1) { _extraHover = -1; InvalidateIsland(); }
            _msTarget = 1.0;
            _rel = 1.0;
            Kick();
            // 游戏卡也必须有停留计时：鼠标移开就重新计时并收回，不能因为
            // kind==Game 被永久排除在自动收起之外。
            // 暂存卡例外地给一个短计时：它的 12 秒是“够把文件一条条拖出去”，
            // 但指针已经离开岛了就不该再等 12 秒，否则看起来像卡死。
            if (_kind != Kind.Idle && !(_ai != null && _ai.Foreground))
                StartHold(_kind == Kind.Portal ? 2200 : (_showHold > 0 ? _showHold : 6000));
            base.OnMouseLeave(e);
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            // 双击只在“什么都没有的常驻胶囊”上打开性能卡。
            // 在展开卡 / 副卡 / 常驻徽标上双击时，第一下已经完成了切卡或收起，
            // 第二下再弹性能卡会显得像误触，快速连点尤其明显。
            if (Environment.TickCount64 < _gestureClickGuardUntil) return;
            // 快速连点期间（上一次点击切换才过去几十~几百毫秒）不抢成双击性能卡；
            // 连点的每一都应该被当作单击来响应（展开↔收起）。
            if (Environment.TickCount64 - _lastTapAt < 700) return;
            if (!CFG.C.PerfWidget) return;   // 设置页“性能面板”关闭后双击不再弹卡
            if (_kind == Kind.Idle && !_hidden && !_slideOut && _idleBadgeRects.Count == 0)
                Show(Kind.Perf, 6000);
            base.OnDoubleClick(e);
        }

        // ---------- ui209：双独立卡热区 ----------
        private int HitDualPortalRow(Point lp)
        {
            for (int i = 0; i < _dualPortalRows.Count; i++)
                if (_dualPortalRows[i].Contains(lp)) return i;
            return -1;
        }

        private void HandlePortalGoneInDual()
        {
            if (_kind == Kind.Portal)
            {
                if (_media != null && !string.IsNullOrWhiteSpace(_media.Title)) Show(Kind.Media, 8000);
                else Collapse();
            }
            else
            {
                RemoveExtra(Kind.Portal);
            }
        }

        /// <summary>双卡态按下：分别命中音乐卡（播放/上下曲/进度条）与传送门卡（清空/翻页/删除/按住行）。</summary>
        private bool HandleDualDown(Point lp)
        {
            if (!IsDualNow) return false;
            if (_dualPortalClearRect.Contains(lp))
            {
                PortalHub.Clear();
                StopHold();
                Log.I("传送门已清空（双卡）");
                HandlePortalGoneInDual();
                _portalDragJustDone = true;
                _mouseDown = false;
                return true;
            }
            for (int i = 0; i < _dualPortalDelRects.Count && i < _portalView.Count; i++)
            {
                if (!_dualPortalDelRects[i].Contains(lp)) continue;
                var victim = _portalView[i];
                PortalHub.Remove(victim.Id);
                Log.I("传送门删除：" + victim.Name);
                _portalDragJustDone = true;
                _mouseDown = false;
                if (PortalHub.Count == 0) HandlePortalGoneInDual();
                else InvalidateIsland();
                return true;
            }
            if (!_dualPortalMoreRect.IsEmpty && _dualPortalMoreRect.Contains(lp))
            {
                int total = PortalHub.Count;
                _portalScroll += 3;
                if (_portalScroll >= total) _portalScroll = 0;
                RefreshPortalView();
                InvalidateIsland();
                StartHold(12000);
                _portalDragJustDone = true;
                _mouseDown = false;
                return true;
            }
            int pi = HitDualPortalRow(lp);
            if (pi >= 0)
            {
                _portalDragIndex = pi;
                _portalDragging = false;
                _portalDragJustDone = false;
                _portalPressPos = Cursor.Position;
                Capture = true;
                InvalidateIsland();
                return true;
            }
            if (_media != null)
            {
                if (_media.CanControl && _dualMediaPrevRect.Contains(lp))
                {
                    _mediaPrevPressed = true;
                    Capture = true;
                    return true;
                }
                if (_media.CanControl && _dualMediaNextRect.Contains(lp))
                {
                    _mediaNextPressed = true;
                    Capture = true;
                    return true;
                }
                if (_dualMediaPlayRect.Contains(lp))
                {
                    _mediaPlayPressed = true;
                    Capture = true;
                    return true;
                }
                var hit = Rectangle.Inflate(_dualMediaBarRect, 4, 10);
                if (_media.CanSeek && _media.DurationMs > 0 && _dualMediaBarRect.Width > 32 && hit.Contains(lp))
                {
                    _mediaScrubbing = true;
                    Capture = true;
                    _tapDownHandled = true;
                    MediaScrubAt(lp.X);
                    return true;
                }
            }
            return false;
        }

        private void HandleDualClick(Point lp)
        {
            var portalRect = DualLogicalCardRect(Kind.Portal);
            if (portalRect.Contains(lp))
            {
                int pi = HitDualPortalRow(lp);
                if (pi >= 0)
                {
                    var it = PortalHub.GetAt(_portalScroll + pi);
                    if (it != null && (File.Exists(it.CachePath) || Directory.Exists(it.CachePath)))
                    {
                        try { Process.Start("explorer.exe", "/select,\"" + it.CachePath + "\""); }
                        catch (Exception ex) { Log.W("传送门定位失败：" + ex.Message); }
                    }
                    return;
                }
            }
            // 两张卡各自完整；点任意卡片空白或两张卡之间的缝隙 = 整体收起。
            // 不做主副换位（换位会把两张卡上下对调，观感像内容突然跳走）。
            Collapse();
        }

        private void ClickIsland(Point lp)
        {
            // ui209：双独立卡态自己处理热区/行定位/收起，不走“副卡摘要行点击提主卡”。
            if (IsDualNow && !_growing && !_closePulse)
            {
                HandleDualClick(lp);
                return;
            }
            // 多卡态：点哪张副卡就把它提成主卡，走中间的交叉淡出/展开过渡，
            // 不再让副卡点击直接收起整组。
            if (_kind != Kind.Idle && _extras.Count > 0 && !IsDualNow)
            {
                for (int i = 0; i < _extras.Count; i++)
                {
                    Kind ek = _extras[i];
                    if (ek == Kind.NotifyMore) continue;
                    int eh = ExtraVisibleHeight(i);
                    if (eh <= 1) continue;
                    var hit = new Rectangle(0, ExtraTop(i), LogicalW(), eh);
                    if (hit.Contains(lp))
                    {
                        int ehold = ek == Kind.Game ? Math.Max(600, CFG.C.ExpandHoldMs)
                            : (ek == Kind.Ai ? (_ai != null && (_ai.Working || _ai.Foreground) ? 0 : 9000)
                            : (ek == Kind.Media ? 8000
                            : (ek == Kind.Portal ? 12000
                            : (ek == Kind.Device ? Math.Max(1500, Math.Min(15000, CFG.C.DeviceHoldMs))
                            : (ek == Kind.Clock ? ((HasRunningTimer(_winClock, ClockHub.NowFileTimeMs) || _winClock.RingingTimer != null || _winClock.RingingAlarm != null) ? 0 : 9000)
                            : 6000)))));
                        Show(ek, ehold);
                        return;
                    }
                }
            }
            // 暴力模式把岛藏起来之后，用户拉到顶端的岛就是唯一出口。
            // 不管此刻岛上是一张说明卡还是空白胶囊，点一下都退出 ——
            // 召出的目的本来就只有一个。
            if (CFG.C.BrutalMode && CFG.C.Mode == IslandMode.Hidden)
            {
                ExitBrutalMode();
                return;
            }
            switch (_kind)
            {
                case Kind.Portal:
                {
                    // 点行 = 在资源管理器里定位这份暂存；点空白 = 收回；点「清空」= 清缓存。
                    if (_portalClearRect.Contains(lp))
                    {
                        PortalHub.Clear();
                        Log.I("传送门已清空");
                        Collapse();
                        break;
                    }
                    if (_portalMoreRect.Contains(lp) && !_portalMoreRect.IsEmpty)
                    {
                        // 翻页：一页 3 行，翻到底再点回第一页。列表内容多时这是
                        // 看到第 4 个以后文件的唯一入口，比“打开目录”更顺手。
                        int total = PortalHub.Count;
                        _portalScroll += 3;
                        if (_portalScroll >= total) _portalScroll = 0;
                        RefreshPortalView();
                        InvalidateIsland();
                        StartHold(12000);
                        break;
                    }
                    int pi = HitPortalRow(lp);
                    if (pi >= 0)
                    {
                        var it = PortalHub.GetAt(_portalScroll + pi);
                        if (it != null && (File.Exists(it.CachePath) || Directory.Exists(it.CachePath)))
                        {
                            try { Process.Start("explorer.exe", "/select,\"" + it.CachePath + "\""); }
                            catch (Exception ex) { Log.W("传送门定位失败：" + ex.Message); }
                        }
                    }
                    else Collapse();
                    break;
                }
                case Kind.Notify:
                    NotifyHub.Jump(_notify);
                    Collapse();
                    break;
                case Kind.Device:
                    RememberManualCompact(Kind.Device);
                    if (_device != null && !string.IsNullOrWhiteSpace(_device.Action))
                    {
                        try { Process.Start(new ProcessStartInfo(_device.Action) { UseShellExecute = true }); }
                        catch (Exception ex) { Log.W("打开设备设置失败：" + ex.Message); }
                    }
                    Collapse();
                    break;
                case Kind.Idle:
                {
                    // 常驻紧凑胶囊里的图标：点哪个就展开哪个，并解除这条“手动收起”记忆。
                    for (int i = 0; i < _idleBadgeRects.Count && i < _idleBadgeKinds.Count; i++)
                    {
                        if (_idleBadgeRects[i].Contains(lp))
                        {
                            Kind k = _idleBadgeKinds[i];
                            ClearManualCompact(k);
                            int hold = k == Kind.Game ? Math.Max(600, CFG.C.ExpandHoldMs)
                                : (k == Kind.Ai ? (_ai != null && _ai.Working ? 0 : 9000)
                                : (k == Kind.Media ? 8000 : (k == Kind.Portal ? 12000
                                : (k == Kind.Device ? Math.Max(1500, Math.Min(15000, CFG.C.DeviceHoldMs))
                                : (k == Kind.Extract ? (_extract != null && _extract.Working ? 0 : 6000)
                                : (k == Kind.Clock ? ((HasRunningTimer(_winClock, ClockHub.NowFileTimeMs) || _winClock.RingingTimer != null || _winClock.RingingAlarm != null) ? 0 : 9000)
                                : 6000))))));
                            Show(k, hold);
                            return;
                        }
                    }
                    if (_extract != null && _extract.Working) Show(Kind.Extract, 0);
                    else if (_media != null && !string.IsNullOrEmpty(_media.Title)) Show(Kind.Media, 8000);
                    else if (_ai != null && (_ai.Working || _ai.Foreground || ((_ai.Done || _ai.Failed) && Environment.TickCount64 - _aiStart < 120000)))
                        Show(Kind.Ai, (_ai.Working || _ai.Foreground) ? 0 : 9000);
                    else if (_device != null && _device.Connected && _deviceAt > 0) Show(Kind.Device, Math.Max(1500, Math.Min(15000, CFG.C.DeviceHoldMs)));
                    else if (_game != null && !string.IsNullOrWhiteSpace(_game.Name)) Show(Kind.Game, Math.Max(600, CFG.C.ExpandHoldMs));
                    else if (_notify != null && Environment.TickCount64 - _notifyAt < 15000) Show(Kind.Notify, 6000);
                    else if (PortalHub.Count > 0) Show(Kind.Portal, 12000);
                    else if (DeviceActive(Environment.TickCount64)) Show(Kind.Device, Math.Max(1500, Math.Min(15000, CFG.C.DeviceHoldMs)));
                    else Show(Kind.Perf, 8000);
                    break;
                }
                default:
                    if (_collapsePending || _closePulse)
                    {
                        // 关闭动画途中再点一下：立刻取消收缩，按当前视觉尺寸重新展开，
                        // 不再被防重复保护吞掉点击。
                        _collapsePending = false;
                        _collapsePhase = 0;
                        Show(_kind, 6000);
                    }
                    else
                    {
                        // ui205：用户手动把进行中的任务收回 → 记住“只留紧凑胶囊”，后续进度心跳不再自动展开。
                        UserCollapse();
                    }
                    break;
            }
        }

        // ---------- painting ----------
        protected override void OnPaint(PaintEventArgs e)
        {
            if (_layerMode) return;
            try
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var client = ClientRectangle;
                // 这里不要再手动 ScaleTransform：DrawContent 已经按 _uiScale 把
                // 逻辑坐标映射到物理像素。提前缩放会和内部缩放叠乘，普通窗口
                // 兜底路径在高 DPI 下会把字体画大 2.25 倍并挤在一起。
                DrawContent(g, client);
            }
            catch (Exception ex)
            {
                Log.E("绘制异常：" + ex.Message);
            }
        }

        private int StackVisibleEnd(Rectangle r)
        {
            int mainH = Math.Max(1, Math.Min(r.Height, BaseHeight(_kind)));
            int end = mainH;
            for (int i = 0; i < _extras.Count; i++)
            {
                int h = ExtraVisibleHeight(i);
                if (h < 28) continue;
                int top = ExtraTop(i);
                int bottom = Math.Min(r.Bottom, top + h);
                if (bottom > end) end = bottom;
            }
            return Math.Max(mainH, Math.Min(r.Height, end));
        }

        private void DrawContent(Graphics g, Rectangle rPhysical)
        {
            if (g == null) return;
            float s = _uiScale <= 0.001f ? 1f : _uiScale;
            var st = g.Save();
            try
            {
                if (Math.Abs(s - 1f) > 0.001f) g.ScaleTransform(s, s);
                int lx = (int)Math.Round(rPhysical.X / s);
                int ly = (int)Math.Round(rPhysical.Y / s);
                int lw = Math.Max(1, (int)Math.Round(rPhysical.Width / s));
                int lh = Math.Max(1, (int)Math.Round(rPhysical.Height / s));
                DrawContentCore(g, new Rectangle(lx, ly, lw, lh));
            }
            finally { g.Restore(st); }
        }

        private void DrawContentCore(Graphics g, Rectangle r)
        {
            _lastDrawInfo = _kind + "|" + r + "|extras=" + string.Join(",", _extras) +
                            "|end=" + StackVisibleEnd(r) + "|static=" + (_idleStaticBuild || _mediaStaticBuild || _aiStaticBuild);
            bool stacked = _kind != Kind.Idle && _extras.Count > 0;
            var shell = r;
            var fgRect = r;
            if (_fgLayoutOverride.Width > 0)
            {
                float fs = _uiScale <= 0.001f ? 1f : _uiScale;
                fgRect = new Rectangle(
                    (int)Math.Round(_fgLayoutOverride.X / fs),
                    (int)Math.Round(_fgLayoutOverride.Y / fs),
                    Math.Max(1, (int)Math.Round(_fgLayoutOverride.Width / fs)),
                    Math.Max(1, (int)Math.Round(_fgLayoutOverride.Height / fs)));
            }
            // 传送门的边缘鼓包不在这里画：DrawContent 内部会被卡片圆角裁剪，
            // 画在这里只能得到卡内一团雾。真正的鼓包在 RenderLayerCore 里、
            // 排除卡矩形之后绘制，才能凸出卡边。
            if (stacked)
            {
                // 多开时不再是“一张大壳里的几行”，而是主岛 + 下方一张张独立圆角岛。
                // 所有卡片仍画在同一个分层窗口/同一张画布上，窗口没有增加。
                // 但 8px 的 ExtraGap 是透明的，桌面一亮就会在两张卡之间露出一条
                // 白线（用户说的“中间又出现了这个线”）。这里整组卡只铺一张连续
                // 主卡材质，副卡不再各自铺圆角卡面，也没有内描边——从第一行到
                // 最后一行就是同一块岛，缝隙里不会再有桌面或第二条亮边。
                int end = StackVisibleEnd(r);
                shell = new Rectangle(r.X, r.Y, Math.Max(1, r.Width), Math.Min(r.Height, end));
                DrawCardSurface(g, shell, _kind, true);
                DrawCardFrame(g, shell, true, 1f, _kind);
            }
            else
            {
                DrawCardSurface(g, r, _kind, true);
                DrawCardFrame(g, r, true, 1f, _kind);
            }
            if (!_suppressForeground)
            {
                // 正文/图标/进度条全部裁进当前整岛壳。卡片长高过程中的旧布局、
                // 通知底边、AI 任务行即使算错，也不会越出胶囊或叠到下一张卡。
                var fgState = g.Save();
                try
                {
                    if (CFG.C.Mode == IslandMode.Notch && _kind == Kind.Idle)
                    {
                        // 只有刘海常驻胶囊按半高半圆轮廓裁切。
                        using (var clipPath = ShellPath(shell, _kind))
                            g.SetClip(clipPath, CombineMode.Intersect);
                    }
                    else
                    {
                        // 刘海展开与常驻展开一致：22px 大圆角卡片。
                        using (var clipPath = RoundPath(shell, CardRadius()))
                            g.SetClip(clipPath, CombineMode.Intersect);
                    }
                    // 单张卡绘制异常不能让整张岛变成空窗：先把壳提交出去，再画一个
                    // 极简安全态，并记录一次（同一次异常只记一条，避免日志刷屏）。
                    try
                    {
                        float fgA = 1f;
                        if (_fgLayoutOverride.Width > 0 && _growing && !_closePulse)
                            fgA = (float)SmoothStep(0.30, 0.92, _grow);
                        if (fgA >= 0.995f) DrawForeground(g, fgRect);
                        else if (fgA > 0.01f)
                        {
                            // 展开中正文随壳一起淡入，而不是在某个高度突然整块出现。
                            // 这一步只在动画的那十几帧里多一张小位图。
                            using (var tmp = new Bitmap(Math.Max(1, shell.Width), Math.Max(1, shell.Height),
                                       System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                            using (var gb = Graphics.FromImage(tmp))
                            {
                                gb.SmoothingMode = SmoothingMode.AntiAlias;
                                gb.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                                gb.TranslateTransform(-shell.X, -shell.Y);
                                DrawForeground(gb, fgRect);
                                DrawImageAlpha(g, tmp, shell, fgA);
                            }
                        }
                        _safeDrawFaults = 0;
                    }
                    catch (Exception ex)
                    {
                        _safeDrawFaults++;
                        long now = Environment.TickCount64;
                        if (now - _lastSafeDrawLog > 1500)
                        {
                            _lastSafeDrawLog = now;
                            Log.E("绘制保护触发：" + ex.Message);
                        }
                        try { DrawSafeFallback(g, shell); } catch { }
                    }
                }
                finally { g.Restore(fgState); }
            }
        }

        private void DrawSafeFallback(Graphics g, Rectangle r)
        {
            // 不依赖任何业务对象的最小画面：壳已经画完，这里只补一个状态点，
            // 用户仍能点击收起/重开，不会看到整岛消失。
            try
            {
                int cx = 18, cy = r.Height / 2;
                using (var b = new SolidBrush(Color.FromArgb(215, Mono)))
                    g.FillEllipse(b, cx - 3, cy - 3, 6, 6);
                Txt(g, "界面正在恢复", _fSmall, Color.FromArgb(160, 170, 184), new Rectangle(32, cy - 9, Math.Max(40, r.Width - 50), 18));
            }
            catch { }
        }

        private void ClearVisualCaches()
        {
            try
            {
                foreach (var kv in _surfaceCache) { try { kv.Value.Dispose(); } catch { } }
                _surfaceCache.Clear();
                foreach (var kv in _finishCache) { try { kv.Value.Dispose(); } catch { } }
                _finishCache.Clear();
                foreach (var kv in _shadeCache) { try { kv.Value.Dispose(); } catch { } }
                _shadeCache.Clear();
                if (_matBmp != null) { _matBmp.Dispose(); _matBmp = null; }
                _matW = _matH = 0;
                _matXg = "\u0000";
            }
            catch { }
        }

        private void WarmVisualCaches(bool includeMaterial = true)
        {
            // 首次切到某个卡种时，如果临时生成 420x240 的 finish 源图，会在切卡
            // 第一帧插入 5~7ms 的重绘。这里在启动静息阶段把所有卡种预先烘好，
            // 真正切换时只做缓存命中，动画就不会被首帧材质生成拖慢。
            try
            {
                int w = Math.Max(1, ExpandedWidth());
                using (var bmp = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    foreach (Kind k in Enum.GetValues(typeof(Kind)))
                    {
                        if (k == Kind.Idle) continue;
                        DrawCardFinish(g, new Rectangle(0, 0, w, Math.Max(1, BaseHeight(k))), k, true);
                        DrawCardFinish(g, new Rectangle(0, 0, w, Math.Max(1, ExtraCardHeight(k))), k, false);
                        DrawCardShade(g, new Rectangle(0, 0, w, Math.Max(1, BaseHeight(k))), ThemePalette.CardAlpha(CFG.C.Theme));
                    }
                    if (includeMaterial) DrawMaterial(g, new Rectangle(0, 0, w, MatCacheH));
                    // 真正切到某个卡种时，第一次 DrawCardSurface 会做“不透明底 + shade +
                    // 材质 + finish”的整张合成；4 卡→Perf 的首帧曾在这里多花 6–7ms。
                    // 静息阶段先把所有卡种的主卡面烘进 _surfaceCache，副卡按需合成。
                    if (includeMaterial) WarmCardSurfaces(g, w);
                }
                _warmDone = true;
                Log.I($"卡面预热完成：{_finishCache.Count} 张 finish / {_shadeCache.Count} 张 shade / {_surfaceCache.Count} 张 surface");
            }
            catch (Exception ex) { Log.W("预热卡面失败：" + ex.Message); }
        }

        private void WarmVisibleSurfaces()
        {
            // 主题切换后只补当前可见的卡面，别在设置页把 20+ 张全部烘一遍；
            // 其余卡种仍由首次绘制按需合成，缓存上限保证不会被无限堆积。
            try
            {
                int w = Math.Max(1, ExpandedWidth());
                using (var bmp = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    DrawCardSurface(g, new Rectangle(0, 0, w, Math.Max(1, BaseHeight(_kind))), _kind, true);
                    foreach (var k in _extras)
                        DrawCardSurface(g, new Rectangle(0, 0, w, Math.Max(1, ExtraCardHeight(k))), k, false);
                }
            }
            catch (Exception ex) { Log.W("预热可见卡面失败：" + ex.Message); }
        }

        private void WarmCardSurfaces(Graphics g, int width)
        {
            // 只预烘“主卡”卡面：主卡切换是最容易被看见的首帧，所有 Kind 的主卡
            // 都提前合成；副卡没有预热，首次加副卡最多只多合成一张，成本远小于
            // 启动时把 20 张 surface 一次性烘完造成的 18ms 首帧。
            foreach (Kind k in Enum.GetValues(typeof(Kind)))
            {
                try
                {
                    int ph = Math.Max(1, BaseHeight(k));
                    DrawCardSurface(g, new Rectangle(0, 0, width, ph), k, true);
                }
                catch { }
            }
            // 最常同时出现的三条副卡也提前烘好：首次从单卡展开成
            // Media/Game/Notify 三连栈时，不再在动画第一帧现合成三张卡面。
            // 只预热三种，不把 Volume/AI/Perf 也塞进启动，避免启动首帧变慢。
            foreach (Kind k in new[] { Kind.Media, Kind.Game, Kind.Notify })
            {
                try { DrawCardSurface(g, new Rectangle(0, 0, width, Math.Max(1, ExtraCardHeight(k))), k, false); }
                catch { }
            }
        }

        private Bitmap CaptureLastFrame()
        {
            // 切卡时不要再重画一整帧旧内容：直接裁上一帧已经提交的 layered 画布。
            // 这是一次纯位图拷贝，比 SnapshotComposite 的整岛重绘快一个数量级，
            // 也不会在按下/快速连点的瞬间插入一帧卡顿。
            try
            {
                if (_layerMode && _layerBmp != null && _lastVisualRect.Width > 2 && _lastVisualRect.Height > 2)
                {
                    int ox = _lastVisualRect.Left - _layerWinRect.Left;
                    int oy = _lastVisualRect.Top - _layerWinRect.Top;
                    var src = new Rectangle(ox, oy, _lastVisualRect.Width, _lastVisualRect.Height);
                    var bounds = new Rectangle(0, 0, _layerBmp.Width, _layerBmp.Height);
                    src.Intersect(bounds);
                    if (src.Width > 2 && src.Height > 2)
                        return _layerBmp.Clone(src, PixelFormat.Format32bppPArgb);
                }
            }
            catch { }
            return SnapshotComposite();
        }

        private Bitmap SnapshotFull(bool materialOnly = false)
        {
            bool oldSuppress = _suppressForeground;
            _suppressForeground = materialOnly;
            try
            {
                int lw = PhysicalW(), lh = PhysicalH();
                if (lw < 2 || lh < 2) return null;
                var bmp = new Bitmap(lw, lh, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    DrawContent(g, new Rectangle(0, 0, lw, lh));
                }
                return bmp;
            }
            catch (Exception ex)
            {
                Log.W("多卡切换快照失败：" + ex.Message);
                return null;
            }
            finally
            {
                _suppressForeground = oldSuppress;
            }
        }

        /// <summary>
        /// 把当前形态的“前景”单独拍成一张透明位图，供开合动画做交叉淡化。
        /// 展开时旧内容保持原尺寸停在顶部，新内容在壳层内淡入，不再把新面板
        /// 压扁到 44px 高度（那种做法看起来就像闪一下）。
        /// </summary>
        private Bitmap SnapshotForeground(Kind kind)
        {
            var old = _kind;
            try
            {
                _kind = kind;
                int lw = Math.Max(60, PhysicalW()), lh = Math.Max(18, PhysicalH());
                return SnapshotForegroundAt(kind, lw, lh);
            }
            finally
            {
                _kind = old;
            }
        }

        /// <summary>
        /// 按指定逻辑尺寸拍前景。关闭反向动画的目标是常驻胶囊，不能再用
        /// 当前面板的 340×100 尺寸，否则最后一帧换内容会跳。
        /// </summary>
        private Bitmap SnapshotForegroundAt(Kind kind, int w, int h)
        {
            var old = _kind;
            try
            {
                _kind = kind;
                _foregroundSnapshot = true;
                int lw = Math.Max(60, w), lh = Math.Max(18, h);
                var bmp = new Bitmap(lw, lh, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    DrawForegroundPhysical(g, new Rectangle(0, 0, lw, lh));
                }
                return bmp;
            }
            catch (Exception ex)
            {
                Log.W("前景快照失败：" + ex.Message);
                return null;
            }
            finally
            {
                _kind = old;
                _foregroundSnapshot = false;
            }
        }

        private Bitmap SnapshotComposite()
        {
            // 多开时“主岛 + 下方多张独立副岛”的整张画面快照。
            // 如果只快照前景，开合动画期间会被当成一张连续的大黑卡，
            // 动画最后一帧再切成多张带缝卡片，看起来就是一闪。
            try
            {
                int lw = Math.Max(60, PhysicalW()), lh = Math.Max(18, PhysicalH());
                var bmp = new Bitmap(lw, lh, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    DrawContent(g, new Rectangle(0, 0, lw, lh));
                }
                return bmp;
            }
            catch (Exception ex)
            {
                Log.W("整岛快照失败：" + ex.Message);
                return null;
            }
        }

        private void DrawForegroundPhysical(Graphics g, Rectangle rPhysical)
        {
            if (g == null) return;
            float s = _uiScale <= 0.001f ? 1f : _uiScale;
            var st = g.Save();
            try
            {
                if (Math.Abs(s - 1f) > 0.001f) g.ScaleTransform(s, s);
                DrawForeground(g, new Rectangle(
                    Math.Max(0, (int)Math.Round(rPhysical.X / s)),
                    Math.Max(0, (int)Math.Round(rPhysical.Y / s)),
                    Math.Max(1, (int)Math.Round(rPhysical.Width / s)),
                    Math.Max(1, (int)Math.Round(rPhysical.Height / s))));
            }
            finally { g.Restore(st); }
        }

        private void DrawForeground(Graphics g, Rectangle r)
        {            if (CFG.C.Mode != IslandMode.Notch && _kind == Kind.Idle && _hover)
            {
                using (var pen = new Pen(Color.FromArgb(28, 238, 242, 248), 1))
                    DrawRound(g, pen, r, 22);
            }

            if (CFG.C.Mode == IslandMode.Notch && _kind == Kind.Idle)
            {
                // ui201：刘海只有静息胶囊走专用半圆 Idle；所有展开内容不再走
                // ui193 的 10.8:1 DrawNotch 细长排版，而是落到下方与「常驻胶囊」
                // 完全相同的 DrawForeground 分支（同卡片、同圆角、同副卡）。
                DrawTopBar(g, r);
                DrawNotchIdle(g, r);
                return;
            }

            // 主卡还没长到目标高度时只画顶栏，不把进度条/任务行/大数字
            // 裁成半截。之前 Clean/Launch 被特批提前画，从 60px 音量卡切到
            // 108px 清理卡时会先露出半截“+MB”，看起来也像数字叠在旧字上。
            if (_kind != Kind.Idle && r.Height + 2 < BaseHeight(_kind))
            {
                DrawTopBar(g, new Rectangle(r.X, r.Y, r.Width, Math.Max(1, Math.Min(r.Height, 34))));
                return;
            }

            // 主内容只占顶部 BaseHeight；灵动多开的下方行仍画在同一个圆角壳里，
            // 壳始终是一整块，动画也只改这一个绘制矩形，不切窗口/不切页面。
            var primary = new Rectangle(r.X, r.Y, r.Width, Math.Min(r.Height, BaseHeight(_kind)));
            DrawTopBar(g, primary);
            switch (_kind)
            {
                case Kind.Notify: DrawNotify(g, primary); break;
                case Kind.Volume: DrawVolume(g, primary); break;
                case Kind.Media: DrawMedia(g, primary); break;
                case Kind.Game: DrawGame(g, primary); break;
                case Kind.Perf: DrawPerf(g, primary); break;
                case Kind.Launch: DrawLaunch(g, primary); break;
                case Kind.Clean: DrawClean(g, primary); break;
                case Kind.Portal: DrawPortal(g, primary); break;
                case Kind.Device: DrawDevice(g, primary); break;
                case Kind.Extract: DrawExtract(g, primary); break;
                case Kind.Clock: DrawClock(g, primary); break;
                case Kind.Ai:
                    // 构建静态基图时，工作态的 spinner 必须留给每帧动态叠加；
                    // 完成态的打勾是静态的，仍然画进基图。
                    DrawAi(g, primary, !_aiStaticBuild || (_ai != null && !_ai.Working));
                    break;
                default: DrawIdle(g, r); break;
            }
            if (_kind == Kind.Idle && CFG.C.Mode != IslandMode.Notch && !_idleStaticBuild)
                DrawIdleOrnaments(g, r);
            if (_kind != Kind.Idle && _extras.Count > 0)
            {
                DrawExtraCards(g, r);
            }
        }

        private void DrawExtraCards(Graphics g, Rectangle r)
        {
            for (int i = 0; i < _extras.Count; i++)
            {
                Kind k = _extras[i];
                int h = ExtraVisibleHeight(i);
                if (h <= 1) continue;
                int top = ExtraTop(i);
                if (top + h > r.Bottom) h = Math.Max(8, r.Bottom - top);
                if (h <= 1) continue;
                // 卡片还没长到能放下文字的高度时不要先画半截字，否则切换早期
                // 会看到一条被裁成横线的标题，像字叠在卡片边缘上。阈值必须
                // 放在按当前壳底裁过之后判断，否则目标高度够了、实际只露出
                // 20px 时仍会把文字画出来并被圆角切成半截。
                int need = k == Kind.Notify ? 64 : (k == Kind.NotifyMore ? 34 : (k == Kind.Device ? 48 : 38));
                if (h < need) continue;
                var card = new Rectangle(r.X, top, r.Width, h);
                // 每张副岛独立裁到自己的圆角范围，卡片之间留透明缝；
                // 不再画成同一张大壳里的分隔行。
                float reveal = (float)Math.Max(0, Math.Min(1, ExtraReveal(i)));
                float textAlpha = (float)IslandMotion.SmoothStep(0.56, 0.98, reveal);
                // 整栈换主卡时旧副卡不再保留，新副卡的壳从第一帧就在位；
                // 正文用 0–45% 快速淡入，避免旧副卡文字和新副卡文字正面叠加。
                if (_morphStackSwitch) textAlpha *= (float)SmoothStep(0.0, 0.45, _grow);
                if (textAlpha <= 0.02f) continue;
                float rowShift = (1f - Math.Min(1f, (float)reveal)) * 9f;
                using (var path = RoundPath(card, CardRadius()))
                {
                    // 不能用 ResetClip：那会把 DrawContent 给整座岛设的父裁切一起
                    // 清掉，后面的副卡/正文就会越过壳底，出现“元素自己重叠/越界”。
                    var cardState = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    var tr = g.Save();
                    g.TranslateTransform(rowShift, 0);
                    if (textAlpha >= 0.995f) DrawExtraRow(g, card, k, i);
                    else
                    {
                        // 副卡还在长高时把文字单独渲染到透明层再按高度淡入，
                        // 避免“半截字先出现、卡片后长高”的硬切感。
                        using (var row = new Bitmap(Math.Max(1, card.Width), Math.Max(1, card.Height), PixelFormat.Format32bppPArgb))
                        {
                            using (var sg = Graphics.FromImage(row))
                            {
                                sg.SmoothingMode = SmoothingMode.AntiAlias;
                                sg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                                sg.Clear(Color.Transparent);
                                DrawExtraRow(sg, new Rectangle(0, 0, card.Width, card.Height), k, i);
                            }
                            DrawImageAlpha(g, row, card, textAlpha);
                        }
                    }
                    g.Restore(tr);
                    g.Restore(cardState);
                }
            }
        }

        private void DrawExtraRow(Graphics g, Rectangle r, Kind k, int index = -1)
        {
            var c1 = Color.FromArgb(230, 235, 243);
            var c2 = Color.FromArgb(174, 183, 197);
            // 副卡整行可点：悬停时只点亮行内一层很淡的玻璃，不画分隔线，
            // 这样仍然是“一整块连续壳”，但有明确的命中反馈。
            if (index == _extraHover)
            {
                using (var hb = new SolidBrush(Color.FromArgb(20, 255, 255, 255)))
                    DrawRound(g, hb, new Rectangle(r.X + 7, r.Y + 3, Math.Max(8, r.Width - 14), Math.Max(6, r.Height - 6)), 10);
            }
            // 下方每张都是独立的单行摘要岛；完整任务/进度留在主岛。
            int y = r.Top + Math.Max(6, (r.Height - 20) / 2);
            int x = 18;
            switch (k)
            {
                case Kind.Media:
                {
                    var m = _media;
                    // ui208：副卡媒体行 = 音符 + 标题；播放中右侧画 3 根实时频谱柱（跟随真实音乐），
                    // 暂停显示“已暂停”，不再只留一个静态“播放中”标签。
                    IslandGlyphs.MusicNote(g, new RectangleF(x, y - 1, 22, 22), Color.FromArgb(232, Mono));
                    bool playing = m != null && m.Playing;
                    Txt(g, m == null ? "音乐" : m.Title, _fNormal, c1,
                        new Rectangle(x + 36, y, r.Width - (playing ? 108 : 180), 21));
                    if (playing)
                        DrawMiniEq(g, new Rectangle(r.Width - 50, r.Top + Math.Max(6, (r.Height - 20) / 2) - 1, 32, 22), Mono);
                    else
                        Txt(g, m == null ? "" : "已暂停", _fSmall, c2, new Rectangle(r.Width - 112, y + 1, 90, 18));
                    break;
                }
                case Kind.Portal:
                {
                    // ui208：传送门可作为副卡与媒体同栈显示，一行摘要：托盘图标 + 数量 + 占用。
                    IslandGlyphs.TrayIn(g, new RectangleF(x, y - 1, 22, 22), Color.FromArgb(232, Mono));
                    Txt(g, "传送门 · " + PortalHub.Count + " 个文件", _fNormal, c1,
                        new Rectangle(x + 36, y, Math.Max(80, r.Width - 200), 21));
                    Txt(g, FmtBytes(PortalHub.TotalBytes), _fSmall, c2,
                        new Rectangle(r.Width - 112, y + 1, 90, 18),
                        new StringFormat { Alignment = StringAlignment.Far });
                    break;
                }
                case Kind.Ai:
                {
                    var ai = _ai;
                    bool aiExport = ai != null && ai.IsExport;
                    if (ai != null && ai.Failed) IslandGlyphs.CrossBadge(g, new Rectangle(x, y, 20, 20), Mono, true, 1f);
                    else DrawSpinner(g, new Rectangle(x, y, 20, 20), 1.1f, Mono, ai != null && ai.Working);
                    string state;
                    if (aiExport)
                    {
                        string em = string.IsNullOrWhiteSpace(ai.Media) ? "" : " " + ai.Media.Trim();
                        state = ai.Working ? " · 正在导出" + em
                            : (ai.Done ? " · 导出完成"
                            : (ai.Failed ? " · 导出未完成"
                            : (ai.Foreground ? " · 使用中" : " · 已连接")));
                    }
                    else
                    {
                        state = ai == null ? ""
                            : (ai.Working ? " · 正在工作"
                            : (ai.Done ? " · 已完成"
                            : (ai.Failed ? " · 未完成"
                            : (ai.Foreground ? " · 使用中" : " · 已连接"))));
                    }
                    string title = (ai?.App ?? "AI") + state;
                    Txt(g, title, _fNormal, c1, new Rectangle(x + 32, y, r.Width - 170, 21));
                    string right = ai == null ? ""
                        : (ai.Working ? Math.Max(0, Math.Min(100, _aiProgAnim.Int)) + "%"
                        : (ai.Done ? "完成" : (ai.Failed ? "未完成" : (ai.Foreground ? "前台" : ""))));
                    Txt(g, right, _fSmall, c2, new Rectangle(r.Width - 96, y + 1, 72, 18),
                        new StringFormat { Alignment = StringAlignment.Far });
                    break;
                }
                case Kind.Game:
                {
                    var gm = _game;
                    using (var dot = new SolidBrush(Color.FromArgb(190, CardAccent(Kind.Game))))
                        g.FillEllipse(dot, x, y + 8, 4, 4);
                    Txt(g, gm?.Name ?? "游戏", _fNormal, c1, new Rectangle(x + 12, y, r.Width - 170, 21));
                    string fps = gm != null && gm.FpsReady && gm.Fps >= 0 ? Math.Max(0, _fpsAnim.Int) + " FPS" : (App.IsAdmin ? "帧率待就绪" : "需管理员");
                    TxtNum(g, fps, _fBold, Mono, new Rectangle(r.Width - 136, y, 116, 21), new StringFormat { Alignment = StringAlignment.Far, Trimming = StringTrimming.None, FormatFlags = StringFormatFlags.NoWrap });
                    break;
                }
                case Kind.Notify:
                {
                    var n = _notify;
                    // 副岛里的通知保留 App、标题和一行正文，不再只剩“IPC · 外部触发”
                    // 这种看不到消息内容的摘要。手机消息左侧补一个迷你手机标记。
                    bool phone = n != null && n.Phone;
                    int tx = x;
                    if (phone)
                    {
                        DrawPhoneMini(g, new Rectangle(x, r.Top + 12, 18, 22), PhoneAccent(n.Brand));
                        tx = x + 24;
                    }
                    Txt(g, n?.App ?? "通知", _fSmall, c2, new Rectangle(tx, r.Top + 7, r.Width - tx - 20, 16));
                    Txt(g, n?.Title ?? "", _fNormal, c1, new Rectangle(tx, r.Top + 23, r.Width - tx - 20, 22));
                    Txt(g, n?.Body ?? "", _fSmall, c2, new Rectangle(tx, r.Top + 44, r.Width - tx - 20, 17));
                    break;
                }
                case Kind.NotifyMore:
                {
                    int more = Math.Max(1, _notifyOldCount);
                    Txt(g, "另有 " + more + " 条消息已收进同一块灵动岛", _fSmall, c1,
                        new Rectangle(x, y, r.Width - 36, 16));
                    break;
                }
                case Kind.Volume:
                {
                    Txt(g, "音量 " + Math.Max(0, Math.Min(100, _volAnim.Int)) + "%", _fNormal, c1, new Rectangle(x, y, 160, 21));
                    DrawMiniEq(g, new Rectangle(r.Width - 118, y + 1, 46, 18), Mono);
                    break;
                }
                case Kind.Perf:
                {
                    var p = _perf;
                    Txt(g, p == null ? "性能 · 采集未就绪" : ("性能 · CPU " + Math.Max(0, _cpuAnim.Int) + "% · GPU " + Math.Max(0, _gpuAnim.Int) + "% · RAM " + Math.Max(0, _ramAnim.Int) + "%"),
                        _fNormal, c1, new Rectangle(x, y, r.Width - 60, 21));
                    break;
                }
                case Kind.Launch:
                {
                    // 启动加速的摘要行：之前落到 default 直接画出枚举名“Launch”。
                    DrawBoostGlyph(g, x + 9, y + 10, 0.5f, Environment.TickCount64, 1);
                    Txt(g, "引擎已加速", _fNormal, c1, new Rectangle(x + 22, y, r.Width - 140, 21));
                    Txt(g, _game?.Name ?? "游戏", _fSmall, c2, new Rectangle(r.Width - 116, y + 1, 96, 18),
                        new StringFormat { Alignment = StringAlignment.Far });
                    break;
                }
                case Kind.Device:
                {
                    var d = _device;
                    if (d == null) break;
                    long dn = Environment.TickCount64;
                    Color dac = DeviceGlyphs.Accent(d);
                    var dtile = new RectangleF(7, r.Top + (r.Height - 40) / 2f, 40, 40);
                    DeviceGlyphs.DrawTile(g, dtile, d, dn, _foregroundSnapshot);
                    string catLine = DeviceGlyphs.CategoryLabel(d);
                    Txt(g, catLine, _fSmall, WithAlpha(dac, 0.95f), new Rectangle(x + 38, r.Top + 7, r.Width - 190, 16));
                    Txt(g, d.Name ?? "设备", _fNormal, c1, new Rectangle(x + 38, r.Top + 24, r.Width - 200, 21));
                    string right = d.Battery >= 0 ? ("电量 " + Math.Max(0, Math.Min(100, d.Battery)) + "%") : (d.Connected ? "已连接" : "已断开");
                    Txt(g, right, _fSmall, d.LowBattery ? Color.FromArgb(255, 190, 110) : c2,
                        new Rectangle(r.Width - 136, r.Top + 25, 112, 18), new StringFormat { Alignment = StringAlignment.Far });
                    break;
                }
                case Kind.Clock:
                {
                    var s = _winClock;
                    long nowFt = ClockHub.NowFileTimeMs;
                    var ringT = s != null ? s.RingingTimer : null;
                    var ringA = s != null ? s.RingingAlarm : null;
                    bool ringing = ringT != null || ringA != null;
                    Color ac = ringing ? Color.FromArgb(255, 132, 96) : CardAccent(Kind.Clock);
                    DrawClockGlyph(g, new RectangleF(x - 1, y - 1, 22, 22), ringA != null && ringT == null, ac);
                    string label;
                    string right = "";
                    if (ringing)
                    {
                        label = ringA != null && ringT == null
                            ? "闹钟响铃中 · " + (string.IsNullOrWhiteSpace(ringA.Name) ? "时间到" : ringA.Name)
                            : "计时器响铃中 · " + (string.IsNullOrWhiteSpace(ringT.Name) ? "时间到" : ringT.Name);
                    }
                    else
                    {
                        var t = s != null ? s.PrimaryTimer(nowFt) : null;
                        if (t != null)
                        {
                            label = "计时器 · " + (string.IsNullOrWhiteSpace(t.Name) ? "计时" : t.Name) + (t.IsPaused ? " · 已暂停" : "");
                            right = ClockHub.FormatRemaining(t.RemainingMs(nowFt), t.IsRunning);
                        }
                        else
                        {
                            ClockAlarmItem a = null;
                            DateTime next = s != null ? s.NextAlarmAt(DateTime.Now, out a) : DateTime.MaxValue;
                            label = a != null ? ("闹钟 · " + (string.IsNullOrWhiteSpace(a.Name) ? "已开启" : a.Name)) : "时钟";
                            right = a != null ? string.Format("{0:00}:{1:00}", a.Hour, a.Minute) : "";
                        }
                    }
                    Txt(g, label, _fNormal, c1, new Rectangle(x + 30, y, Math.Max(60, r.Width - 190), 21));
                    if (right.Length > 0)
                        TxtNum(g, right, _fBold, ringing ? ac : c1, new Rectangle(r.Width - 126, y, 104, 21),
                            new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap });
                    break;
                }
                default:
                    Txt(g, k.ToString(), _fNormal, c1, new Rectangle(x, y, r.Width - 60, 21));
                    break;
            }
        }

        private Color CardEdgeColor(bool primary = false)
        {
            var c = ThemePalette.Edge(CFG.C.Theme);
            if (primary) return c;
            return Color.FromArgb((int)Math.Round(c.A * 0.62), c.R, c.G, c.B);
        }

        private static Color Tint(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)Math.Round(a.A * (1 - t) + b.A * t),
                (int)Math.Round(a.R * (1 - t) + b.R * t),
                (int)Math.Round(a.G * (1 - t) + b.G * t),
                (int)Math.Round(a.B * (1 - t) + b.B * t));
        }

        private static Color FrameTintAlpha(Color c, float alpha)
        {
            int a = (int)Math.Round(c.A * Math.Max(0f, Math.Min(1f, alpha)));
            return Color.FromArgb(a, c.R, c.G, c.B);
        }

        /// <summary>
        /// 现代动态岛收边：外圈上下渐变描边 + 内圈柔光 + 顶部镜面线 +
        /// 底边品牌色回弹；动画期间再叠一道很淡的高光扫过。
        /// 这些线按当前实际矩形画，不随 240px 材质缓存裁切，因此 38px 胶囊
        /// 和 162px 展开卡都能看到完整的底边收口。
        /// </summary>
        private void DrawCardFrame(Graphics g, Rectangle r, bool primary, float opacity = 1f, Kind kind = Kind.Idle)
        {
            if (r.Width <= 10 || r.Height <= 6 || opacity <= 0.01f) return;
            if (opacity > 1f) opacity = 1f;
            var theme = CFG.C.Theme;
            var accent = LinkedCardAccent(kind);
            var edge = ThemePalette.Edge(theme);
            int rad = ShellRadius(r);
            var rr = new Rectangle(r.X, r.Y, r.Width, r.Height);
            using (var path = ShellPath(rr, kind))
            {
                // 外圈：上亮下暗的冷色描边，给岛一个“被屏幕光打亮”的边。
                // 传送门投放态：整条边线转成品牌色并提亮，鼓包的轮廓才会“发光”，
                // 否则凸起只是一个哑光疙瘩，看不出被吸出去的张力。
                bool lit = kind == Kind.Portal && _portalDropActive && _portalDropPtSet;
                var topEdge = FrameTintAlpha(Tint(edge, lit ? PortalGlow : accent,
                        lit ? 0.88f : (primary ? 0.22f : 0.14f)),
                    opacity * (lit ? 1f : (primary ? 0.72f : 0.42f)));
                var bottomEdge = FrameTintAlpha(Tint(edge, Color.FromArgb(8, 12, 18), 0.55f),
                    opacity * (primary ? 0.30f : 0.18f));
                if (topEdge.A > 155) topEdge = Color.FromArgb(155, topEdge.R, topEdge.G, topEdge.B);
                if (bottomEdge.A > 90) bottomEdge = Color.FromArgb(90, bottomEdge.R, bottomEdge.G, bottomEdge.B);
                bool notchClean = CFG.C.Mode == IslandMode.Notch && _kind == Kind.Idle;
                if (notchClean)
                {
                    // ui192：刘海常驻胶囊用单层细渐变外圈，压低白边/底边反光，避免像塑料按钮。
                    // ui201：刘海展开卡与常驻展开一致，不压暗描边/内圈。
                    topEdge = Color.FromArgb(Math.Min((int)topEdge.A, 56), topEdge.R, topEdge.G, topEdge.B);
                    bottomEdge = Color.FromArgb(Math.Min((int)bottomEdge.A, 24), bottomEdge.R, bottomEdge.G, bottomEdge.B);
                }
                using (var b = new LinearGradientBrush(
                    new Rectangle(rr.X, rr.Y, Math.Max(1, rr.Width), Math.Max(2, rr.Height)),
                    topEdge, bottomEdge, LinearGradientMode.Vertical))
                using (var pen = new Pen(b, 1f) { Alignment = PenAlignment.Inset })
                    g.DrawPath(pen, path);

                // 内圈：顶部 1px 冷白柔光 + 底边 1px 品牌色反光。刘海胶囊不加内圈。
                if (!notchClean && rr.Width > 8 && rr.Height > 8)
                {
                    var inner = new Rectangle(rr.X + 1, rr.Y + 1, rr.Width - 2, rr.Height - 2);
                    if (inner.Width > 4 && inner.Height > 4)
                    {
                        using (var ip = ShellPath(inner, kind))
                        {
                            var it = Color.FromArgb((int)Math.Round((primary ? 62 : 34) * opacity), 236, 242, 252);
                            var ib = Color.FromArgb((int)Math.Round((primary ? 18 : 10) * opacity), accent.R, accent.G, accent.B);
                            using (var b = new LinearGradientBrush(
                                new Rectangle(inner.X, inner.Y, Math.Max(1, inner.Width), Math.Max(2, inner.Height)),
                                it, ib, LinearGradientMode.Vertical))
                            using (var pen = new Pen(b, 1f) { Alignment = PenAlignment.Inset })
                                g.DrawPath(pen, ip);
                        }
                    }
                }

                // 顶部镜面线：中间亮、两头透明，避免整条白边显得像旧式描边。
                int sx = rr.X + Math.Max(3, rad / 2);
                int sw = rr.Width - Math.Max(6, rad);
                if (sw > 4)
                {
                    var line = new Rectangle(sx, rr.Y + 2, sw, 1);
                    using (var b = new LinearGradientBrush(
                        new Rectangle(sx, rr.Y + 2, Math.Max(1, sw), 1),
                        Color.FromArgb(0, 255, 255, 255), Color.FromArgb(0, 255, 255, 255),
                        LinearGradientMode.Horizontal))
                    {
                        b.InterpolationColors = new ColorBlend
                        {
                            Colors = new[]
                            {
                                Color.FromArgb(0, 255, 255, 255),
                                Color.FromArgb((int)Math.Round((primary ? 52 : 28) * opacity * (notchClean ? 0.45f : 1f)), 244, 249, 255),
                                Color.FromArgb((int)Math.Round((primary ? 30 : 16) * opacity * (notchClean ? 0.55f : 1f)), accent.R, accent.G, accent.B),
                                Color.FromArgb(0, 255, 255, 255)
                            },
                            Positions = new[] { 0f, 0.34f, 0.62f, 1f }
                        };
                        g.FillRectangle(b, line);
                    }
                }

                // 底边回弹：只在底部 1px，色温跟当前内容走，避免“上色下死黑”。
                int by = rr.Y + rr.Height - 2;
                if (by > rr.Y + 6)
                {
                    using (var b = new SolidBrush(Color.FromArgb(
                        (int)Math.Round((primary ? 26 : 14) * opacity * (notchClean ? 0.55f : 1f)), accent.R, accent.G, accent.B)))
                        g.FillRectangle(b, rr.X + Math.Max(3, rad / 2), by,
                            Math.Max(1, rr.Width - Math.Max(6, rad)), 1);
                }

                // 动画高光扫过：只存在于开合/三态变形期间，静止时完全不出现。
                if (_growing || _morph)
                {
                    float p = (float)Math.Max(0, Math.Min(1, _grow));
                    float cx = rr.X + rr.Width * (0.12f + 0.76f * p);
                    float swp = Math.Max(26f, rr.Width * 0.30f);
                    var e = new GraphicsPath();
                    e.AddEllipse(cx - swp / 2f, rr.Y - rr.Height * 0.22f, swp, rr.Height * 1.44f);
                    using (var b = new PathGradientBrush(e))
                    {
                        b.CenterColor = Color.FromArgb((int)Math.Round((primary ? 30 : 16) * opacity), 232, 242, 255);
                        b.SurroundColors = new[] { Color.FromArgb(0, 232, 242, 255) };
                        var st = g.Save();
                        g.SetClip(path);
                        g.FillPath(b, e);
                        g.Restore(st);
                    }
                    e.Dispose();
                }
            }
        }

        private void DrawCardShade(Graphics g, Rectangle r, int alpha)
        {
            // 三套主题各自的不透明深色渐变：不会透出桌面亮字，但纯黑、Mica、
            // 玻璃的色温和层次能分辨。色值与设置页预览统一取自 ThemePalette。
            if (r.Width <= 0 || r.Height <= 0) return;
            if (CFG.C.Mode == IslandMode.Notch && _kind == Kind.Idle)
            {
                // 刘海常驻胶囊：圆角由绘制时的壳层裁切（半高半圆）决定，底图铺满整块矩形。
                var ns = ThemePalette.Shade(CFG.C.Theme, alpha);
                using (var solid = new SolidBrush(Color.FromArgb(255, ns.Top.R, ns.Top.G, ns.Top.B)))
                    g.FillRectangle(solid, r);
                using (var nb = new LinearGradientBrush(
                    new Rectangle(r.X, r.Y, Math.Max(1, r.Width), Math.Max(1, r.Height)),
                    Color.FromArgb(150, ns.Bottom.R, ns.Bottom.G, ns.Bottom.B),
                    Color.FromArgb(0, ns.Bottom.R, ns.Bottom.G, ns.Bottom.B),
                    LinearGradientMode.Vertical))
                    g.FillRectangle(nb, r);
                return;
            }
            if (!_morph && !_animRunning && !_slideOut)
            {
                // 正常面板是固定尺寸，30fps 下每帧新建 LinearGradientBrush/Path 很浪费；
                // 按主题、尺寸、圆角缓存成一张带 alpha 的卡面，之后只做一次位图叠加。
                string key = CFG.C.Theme + "|" + CFG.C.Mode + "|" + r.Width + "x" + r.Height + "|" + alpha;
                Bitmap bmp = _shadeCache.TryGetValue(key, out var hit) ? hit : null;
                if (bmp == null)
                {
                    bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppPArgb);
                    using (var sg = Graphics.FromImage(bmp))
                    {
                        sg.SmoothingMode = SmoothingMode.AntiAlias;
                        sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        sg.Clear(Color.Transparent);
                        var sc = ThemePalette.Shade(CFG.C.Theme, alpha);
                        using (var path = RoundPath(new Rectangle(0, 0, r.Width, r.Height),
                                   CardRadius()))
                        {
                            // 先铺一层实色底，保证任何桌面亮字都不会透过卡片；
                            // 再用半透明纵向渐变补回上浅下深的层次。
                            using (var solid = new SolidBrush(Color.FromArgb(255, sc.Top.R, sc.Top.G, sc.Top.B)))
                                sg.FillPath(solid, path);
                            using (var b = new LinearGradientBrush(
                                new Rectangle(0, 0, Math.Max(1, r.Width), Math.Max(1, r.Height)),
                                Color.FromArgb(150, sc.Bottom.R, sc.Bottom.G, sc.Bottom.B),
                                Color.FromArgb(0, sc.Bottom.R, sc.Bottom.G, sc.Bottom.B),
                                LinearGradientMode.Vertical))
                                sg.FillPath(b, path);
                        }
                    }
                    if (_shadeCache.Count >= ShadeCacheLimit)
                    {
                        foreach (var kv in _shadeCache) { try { kv.Value.Dispose(); } catch { } }
                        _shadeCache.Clear();
                    }
                    _shadeCache[key] = bmp;
                }
                g.DrawImageUnscaled(bmp, r.X, r.Y);
                return;
            }

            var shade = ThemePalette.Shade(CFG.C.Theme, alpha);
            using (var path = RoundPath(r, CardRadius()))
            {
                using (var solid = new SolidBrush(Color.FromArgb(255, shade.Top.R, shade.Top.G, shade.Top.B)))
                    g.FillPath(solid, path);
                using (var b = new LinearGradientBrush(
                    new Rectangle(r.X, r.Y, Math.Max(1, r.Width), Math.Max(1, r.Height)),
                    Color.FromArgb(150, shade.Bottom.R, shade.Bottom.G, shade.Bottom.B),
                    Color.FromArgb(0, shade.Bottom.R, shade.Bottom.G, shade.Bottom.B),
                    LinearGradientMode.Vertical))
                    g.FillPath(b, path);
            }
        }

        private void DrawCardSurface(Graphics g, Rectangle r, Kind kind, bool primary, float alpha = 1f)
        {
            if (r.Width <= 8 || r.Height <= 6 || alpha <= 0.01f) return;
            // 把卡面（材质 + 实色底 + finish + 内发光）合成到一张缓存图。
            // 多卡时每张卡只做一次 DrawImage，而不是每帧重复铺 3~4 层，
            // 这是 3~4 张卡同时出现时不再掉帧的关键。
            int fullW = SurfaceCacheWidth(r.Width);
            int fullH = primary ? Math.Max(BaseHeight(kind), 240) : Math.Max(ExtraCardHeight(kind), 80);
            int cardAlpha = ThemePalette.CardAlpha(CFG.C.Theme);
            bool playing = _media != null && _media.Playing;
            string key = CFG.C.Theme + "|" + CFG.C.Mode + "|" + kind + "|" + fullW + "x" + fullH + "|" + cardAlpha
                + "|" + (primary ? 1 : 0) + "|" + _bgVer + "|" + AudioHub.CoverVersion + "|" + playing
                + "|L" + LinkedCardAccent(kind).ToArgb()
                + "|X" + XgFlowCompat.NativeMaterialPath;
            Bitmap bmp = _surfaceCache.TryGetValue(key, out var hit) ? hit : null;
            if (bmp == null)
            {
                bmp = new Bitmap(fullW, fullH, PixelFormat.Format32bppPArgb);
                using (var sg = Graphics.FromImage(bmp))
                {
                    sg.SmoothingMode = SmoothingMode.AntiAlias;
                    sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    sg.Clear(Color.Transparent);
                    var sc = ThemePalette.Shade(CFG.C.Theme, cardAlpha);
                    // 先铺满整块矩形，保证缩放/裁剪后四角不会露出透明缺口；
                    // 真正的圆角由外层的 RoundPath 裁切和卡边线负责。
                    using (var solid = new SolidBrush(Color.FromArgb(255, sc.Top.R, sc.Top.G, sc.Top.B)))
                        sg.FillRectangle(solid, 0, 0, fullW, fullH);
                    var full = new Rectangle(0, 0, fullW, fullH);
                    // 顺序必须是“不透明底 → shade → 材质 → finish”。
                    // 之前 DrawMaterial 在 DrawCardShade 之前，shade 的 255 实色顶
                    // 会把整层高斯/Mica 完全盖掉，卡面只剩一层纯色渐变。
                    DrawCardShade(sg, full, cardAlpha);
                    float materialA = ThemePalette.MaterialOverlay(CFG.C.Theme);
                    if (materialA > 0.01f && ThemePalette.UsesBackdrop(CFG.C.Theme) && _bgBmp != null)
                    {
                        // 亮桌面（白窗口/浅色壁纸）上材质层会发灰发奶；按真实桌面
                        // 平均亮度自动收一点透明度，暗桌面保持完整玻璃层次。
                        float lum = BackdropBlur.AverageLuminance(_bgBmp);
                        float bright = Math.Max(0f, Math.Min(1f, (lum - 0.34f) / 0.62f));
                        // 高斯主题要留住“底下文字透出的张力”，亮桌面也只收
                        // 25%，不把透镜层压回一块不透明的灰板。
                        materialA *= 1f - (ThemePalette.UsesGaussianBlur(CFG.C.Theme) ? 0.25f : 0.42f) * bright;
                    }
                    if (kind == Kind.Idle) materialA *= 0.84f;
                    DrawMaterialOverlay(sg, full, materialA);
                    DrawCardFinish(sg, full, kind, primary);
                }
                if (_surfaceCache.Count >= SurfaceCacheLimit)
                {
                    foreach (var kv in _surfaceCache) { try { kv.Value.Dispose(); } catch { } }
                    _surfaceCache.Clear();
                }
                _surfaceCache[key] = bmp;
            }
            using (var path = ShellPath(r, kind))
            {
                var st = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                // 鼓包凸出到 r 之外，缓存图覆盖不到，不补就是透明缺口。
                // 这里用卡面纹理本身做镜像平铺去填，凸出去的那块才会和卡面
                // 同一材质、同一亮度；用纯色或自算渐变都会比卡面暗一档，
                // 看起来像贴了一块黑胶布。
                if (kind == Kind.Portal && _portalDropActive && _portalDropPtSet)
                {
                    using (var tb = new TextureBrush(bmp, WrapMode.TileFlipXY))
                    {
                        tb.ScaleTransform(r.Width / (float)Math.Max(1, bmp.Width),
                                          r.Height / (float)Math.Max(1, bmp.Height));
                        tb.TranslateTransform(r.X, r.Y);
                        g.FillPath(tb, path);
                    }
                    if (alpha >= 0.999f)
                        g.DrawImage(bmp, r, 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel);
                    else
                        DrawImageAlpha(g, bmp, r, alpha);
                    // 凝光：文件贴着哪条边，那条边内侧就有一团品牌色光晕，
                    // 跟着指针滑动，和 ColorOS 的“光随手指流动”对齐。
                    var lp0 = PortalLocal();
                    var acc0 = PortalGlow;
                    // 只在边缘内侧压一条很薄的紫线，不做粗描边——
                    // 3px 以上的紫会把整个鼓包染成一颗紫蘑菇。
                    using (var gp2 = new Pen(Color.FromArgb(40, acc0.R, acc0.G, acc0.B), 2f))
                        g.DrawPath(gp2, path);
                    // 凝光必须贴在边上：指针在卡面深处时不能把光晕留在卡中央，
                    // 否则看起来是一颗孤立的紫色葡萄，而不是“边缘被吸住”。
                    float lgx = Math.Max(r.Left + 8, Math.Min(r.Right - 8, lp0.X));
                    float lgy = Math.Max(r.Top + 8, Math.Min(r.Bottom - 8, lp0.Y));
                    float el = lp0.X - r.Left, er = r.Right - lp0.X;
                    float et = lp0.Y - r.Top, eb = r.Bottom - lp0.Y;
                    float em = Math.Min(Math.Min(el, er), Math.Min(et, eb));
                    if (em == el) lgx = r.Left + 4;
                    else if (em == er) lgx = r.Right - 4;
                    else if (em == et) lgy = r.Top + 4;
                    else lgy = r.Bottom - 4;
                    var gp = new PointF(lgx, lgy);
                    for (int gi = 4; gi >= 1; gi--)
                    {
                        float gr = 3 + gi * 3.5f;
                        using (var gb = new SolidBrush(Color.FromArgb(8, acc0.R, acc0.G, acc0.B)))
                            g.FillEllipse(gb, gp.X - gr, gp.Y - gr, gr * 2, gr * 2);
                    }
                    g.Restore(st);
                    return;
                }
                if (alpha >= 0.999f)
                    g.DrawImage(bmp, r, 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel);
                else
                    DrawImageAlpha(g, bmp, r, alpha);
                g.Restore(st);
            }
        }

        private void DrawCardFinish(Graphics g, Rectangle r, Kind kind, bool primary)
        {
            if (r.Width <= 8 || r.Height <= 6) return;
            // 动画期间壳宽和卡高每帧都在变；如果按当前尺寸缓存 finish，就会每帧
            // 重新铺柔光/颗粒。这里固定一块“最大卡面”源图，动画只做裁切和缩放，
            // 让过渡帧复用同一张材质，不再掉帧。
            int fullH = Math.Max(primary ? BaseHeight(_kind) : ExtraCardHeight(kind), 240);
            int fullW = SurfaceCacheWidth(r.Width);
            string key = CFG.C.Theme + "|" + CFG.C.Mode + "|" + kind + "|" + fullW + "x" + fullH + "|" + (primary ? 1 : 0)
                + "|L" + LinkedCardAccent(kind).ToArgb()
                + "|X" + XgFlowCompat.NativeMaterialPath;
            Bitmap bmp = _finishCache.TryGetValue(key, out var hit) ? hit : null;
            if (bmp == null)
            {
                bmp = new Bitmap(fullW, fullH, PixelFormat.Format32bppPArgb);
                using (var sg = Graphics.FromImage(bmp))
                {
                    sg.SmoothingMode = SmoothingMode.AntiAlias;
                    sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    sg.Clear(Color.Transparent);
                    DrawCardFinishRaw(sg, new Rectangle(0, 0, fullW, fullH), kind, primary);
                }
                if (_finishCache.Count >= FinishCacheLimit)
                {
                    foreach (var kv in _finishCache) { try { kv.Value.Dispose(); } catch { } }
                    _finishCache.Clear();
                }
                _finishCache[key] = bmp;
            }
            using (var path = ShellPath(r, kind))
            {
                var st = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                g.DrawImage(bmp, new Rectangle(r.X, r.Y, r.Width, r.Height),
                    0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel);
                g.Restore(st);
            }
        }

        private void DrawCardFinishRaw(Graphics g, Rectangle r, Kind kind, bool primary)
        {
            var theme = CFG.C.Theme;
            // 刘海常驻不预切角（交给半高半圆 ShellPath）；刘海展开卡与常驻展开同为 22px。
            int rad = CFG.C.Mode == IslandMode.Notch && _kind == Kind.Idle ? 0 : CardRadius();
            using (var path = RoundPath(new Rectangle(0, 0, r.Width, r.Height), rad))
            {
                g.SetClip(path);

                // 主卡比副卡多一层顶部雾面高光，副卡压一层很薄的暗色雾面：
                // 这样一眼能分出“前台卡 / 背景卡”，又不会破坏同一套材质语言。
                if (primary)
                {
                    using (var b = new LinearGradientBrush(
                        new Rectangle(0, 0, r.Width, Math.Max(4, r.Height / 3)),
                        Color.FromArgb(theme == IslandTheme.Black ? 12 : (theme == IslandTheme.Mica ? 21 : 25), 236, 242, 252),
                        Color.FromArgb(0, 236, 242, 252), LinearGradientMode.Vertical))
                        g.FillRectangle(b, 0, 0, r.Width, Math.Max(4, r.Height / 3));
                }
                else
                {
                    using (var b = new SolidBrush(Color.FromArgb(14, 2, 3, 6)))
                        g.FillRectangle(b, 0, 0, r.Width, r.Height);
                }

                // 斜向柔光：让同一主题的卡面不再是单一竖直渐变，静态也有玻璃的层次。
                int sheen = theme == IslandTheme.Black ? 7 :
                    (theme == IslandTheme.XgfLow ? 4 : (theme == IslandTheme.Gaussian ? 18 : 13));
                sheen += primary ? 5 : 0;
                // 主卡和副卡用不同方向的柔光，避免所有卡片像同一张贴图平铺。
                float sheenAngle = kind == Kind.Media ? -28f :
                    (kind == Kind.Notify ? 90f : (kind == Kind.Volume ? 12f : 33f));
                using (var b = new LinearGradientBrush(
                    new Rectangle(-r.Width / 2, -r.Height / 2, r.Width * 2, r.Height * 2),
                    Color.FromArgb(0, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), sheenAngle))
                {
                    b.InterpolationColors = new ColorBlend
                    {
                        Colors = new[]
                        {
                            Color.FromArgb(0, 255, 255, 255),
                            Color.FromArgb(sheen, 255, 255, 255),
                            Color.FromArgb(sheen / 2, 255, 255, 255),
                            Color.FromArgb(0, 255, 255, 255)
                        },
                        Positions = new[] { 0f, 0.24f, 0.56f, 1f }
                    };
                    g.FillRectangle(b, 0, 0, r.Width, r.Height);
                }

                // 按内容类型给一层很淡的顶部色温，主卡比副卡略明显。
                var accent = LinkedCardAccent(kind);
                // Mica 本身已经带桌面色，彩色洗底再强就会发紫；按主题收一点。
                int accentAlpha = primary
                    ? (theme == IslandTheme.XgfLow ? 10 : (theme == IslandTheme.Mica ? 34 : (theme == IslandTheme.Black ? 44 : 40)))
                    : (theme == IslandTheme.XgfLow ? 6 : (theme == IslandTheme.Mica ? 18 : 24));
                if (primary && theme == IslandTheme.Mica) accentAlpha = (int)(accentAlpha * 0.92f);
                using (var b = new LinearGradientBrush(
                    new Rectangle(0, 0, r.Width, Math.Max(3, r.Height / 2)),
                    Color.FromArgb(accentAlpha, accent), Color.FromArgb(0, accent), LinearGradientMode.Vertical))
                    g.FillRectangle(b, 0, 0, r.Width, Math.Max(3, r.Height / 2));

                // 底部一点极弱的同色反光，让卡面不是“上色下黑”的两段式。
                using (var b = new LinearGradientBrush(
                    new Rectangle(0, Math.Max(0, r.Height * 2 / 3), r.Width, Math.Max(3, r.Height / 3)),
                    Color.FromArgb(0, accent), Color.FromArgb(primary ? 18 : 10, accent), LinearGradientMode.Vertical))
                    g.FillRectangle(b, 0, Math.Max(0, r.Height * 2 / 3), r.Width, Math.Max(3, r.Height / 3));

                // 新的“极光层”：左上角一团几乎看不见的冷色柔光 + 右下角更深的
                // 墨色收束。它不是第二个背景，只在材质缓存里烘一次，用来给纯黑/
                // Mica 卡面增加方向感，避免所有卡都像同一张纯色渐变图。
                if (theme != IslandTheme.XgfLow)
                {
                    var bloom = new Rectangle(-r.Width / 3, -r.Height / 2,
                        Math.Max(40, r.Width * 3 / 4), Math.Max(40, (int)(r.Height * 1.45f)));
                    DrawSoftBlob(g, bloom, Color.FromArgb(primary ? 20 : 12, accent));
                    using (var b = new LinearGradientBrush(
                        new Rectangle(0, Math.Max(0, r.Height / 2), Math.Max(1, r.Width), Math.Max(3, r.Height / 2)),
                        Color.FromArgb(0, 4, 6, 10), Color.FromArgb(primary ? 24 : 14, 4, 6, 10), LinearGradientMode.Vertical))
                        g.FillRectangle(b, 0, Math.Max(0, r.Height / 2), r.Width, Math.Max(3, r.Height / 2));
                }

                // XGF 主题的 finish 不是 LDD 自己编的第二套皮肤：边缘光强度、
                // 环境光强度、skin 色温都直接来自 XG Flow 的共享配置。这样卡面
                // 和任务栏是同一套 UI 共生材质，而不是“看起来像”的近似色。
                if (theme == IslandTheme.XgfLow && XgFlowCompat.IsNativeActive())
                {
                    try
                    {
                        var link = XgFlowCompat.Link;
                        var skin = link.SkinColor.IsEmpty ? accent : link.SkinColor;
                        int edge = Math.Max(0, Math.Min(100, link.EdgeLight));
                        int ambient = Math.Max(0, Math.Min(100, link.AmbientLight));
                        if (edge > 0)
                        {
                            var edgeColor = Tint(skin, Color.White, 0.30f);
                            using (var inner = RoundPath(new Rectangle(1, 1, Math.Max(3, r.Width - 2), Math.Max(3, r.Height - 2)),
                                Math.Max(3, rad - 1)))
                            using (var pen = new Pen(Color.FromArgb(14 + edge * 3 / 5, edgeColor), 1.15f))
                                g.DrawPath(pen, inner);
                        }
                        if (ambient > 0)
                        {
                            var bloom = new Rectangle(-r.Width / 4, -r.Height / 3,
                                Math.Max(30, r.Width * 2 / 3), Math.Max(30, r.Height * 2 / 3));
                            DrawSoftBlob(g, bloom, Color.FromArgb(8 + ambient / 2, skin));
                        }
                    }
                    catch { }
                }

                // 低对比细颗粒：只做静态纹理，不在动画帧里重新采样，避免卡顿。
                if (theme != IslandTheme.XgfLow)
                {
                    var rnd = new Random(20261128 + (int)kind * 37);
                    using (var b = new SolidBrush(Color.FromArgb(theme == IslandTheme.Black ? 4 : 5, 255, 255, 255)))
                    {
                        for (int y = 2; y < r.Height - 2; y += 3)
                            for (int x = 2; x < r.Width - 2; x += 3)
                                if (rnd.Next(100) < 20) g.FillRectangle(b, x, y, 1, 1);
                    }
                }

                // 收边改由 DrawCardFrame 按当前实际卡片高度绘制：
                // 原来的固定 240px 缓存只会画出顶边，38px 胶囊没有底边收口，
                // 展开卡也会在 240px 处提前出现一条假的底边。
                g.ResetClip();
            }
        }

        private static Color CardAccent(Kind kind)
        {
            switch (kind)
            {
                case Kind.Media: return Color.FromArgb(172, 126, 255);
                case Kind.Ai: return Color.FromArgb(80, 218, 204);
                case Kind.Game: return Color.FromArgb(255, 178, 92);
                case Kind.Notify: return Color.FromArgb(102, 166, 255);
                case Kind.Perf: return Color.FromArgb(116, 226, 150);
                case Kind.Clean: return Color.FromArgb(92, 214, 194);
                case Kind.Volume: return Color.FromArgb(244, 132, 178);
                case Kind.Device: return Color.FromArgb(110, 204, 255);
                case Kind.Extract: return Color.FromArgb(255, 196, 120);
                case Kind.Clock: return Color.FromArgb(255, 198, 92);
                default: return Color.FromArgb(152, 186, 238);
            }
        }

        /// <summary>
        /// 与 XG Flow 任务栏材质共色：只把对方 skin.r/g/b 以 16% 混进当前
        /// 内容的原色，不改变 LDD 的单色强调体系；视觉上两套产品像同一套
        /// 桌面光感，而不是互相抢色。
        /// </summary>
        private static Color LinkedCardAccent(Kind kind)
        {
            var baseColor = CardAccent(kind);
            try
            {
                var linked = XgFlowCompat.LinkedAccent;
                if (!linked.IsEmpty) return Tint(baseColor, linked, 0.16f);
            }
            catch { }
            return baseColor;
        }

        private static int CacheWidth(int w) => Math.Max(16, ((Math.Max(1, w) + 15) / 16) * 16);

        private int SurfaceCacheWidth(int width)
        {
            // 常驻 272、悬停 288、展开 340 共用同一张固定宽度的卡面/材质源图。
            // 否则宽度每跨 16px 就重建一次高斯材质和 surface，悬停动画每帧
            // 多花 20ms，看起来就是整座岛的动效都发涩。
            int baseLogical = CFG.C.Mode == IslandMode.Notch
                ? Math.Max((int)Math.Round(Math.Max(18, CFG.C.NotchHeight) * 3.45), ExpandedWidth())
                : ExpandedWidth();
            int physicalBase = (int)Math.Round(baseLogical * Math.Max(0.75f, _uiScale));
            return CacheWidth(Math.Max(Math.Max(16, width), physicalBase));
        }

        private void DrawMaterialOverlay(Graphics g, Rectangle r, float alpha)
        {
            if (g == null || r.Width <= 8 || r.Height <= 6 || alpha <= 0.01f) return;
            if (alpha > 1f) alpha = 1f;
            // 材质层要整张按统一透明度叠，不能对九宫格三片各自乘 alpha：
            // 三片分别叠加会在上下圆角接缝出现两条亮度差。这里只在卡面缓存
            // 重建时做一张临时层，稳态每帧仍然只是一次 DrawImage。
            using (var layer = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppPArgb))
            {
                using (var lg = Graphics.FromImage(layer))
                {
                    lg.SmoothingMode = SmoothingMode.AntiAlias;
                    lg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    DrawMaterial(lg, new Rectangle(0, 0, r.Width, r.Height));
                }
                DrawImageAlpha(g, layer, r, alpha);
            }
        }

        private void DrawMaterial(Graphics g, Rectangle r)
        {
            // 材质层缓存固定 180px 高，按九宫格方式取上下圆角、纵向拉伸中间段。
            // 动画改变窗口高度时不再每帧重建渐变/磨砂纹理，这是之前“卡顿”的主要根因之一。
            bool notch = CFG.C.Mode == IslandMode.Notch && _kind == Kind.Idle;
            bool playing = _media != null && _media.Playing;
            string xgMat = XgFlowCompat.NativeMaterialPath;
            int fullW = SurfaceCacheWidth(r.Width);
            if (_matBmp == null || _matW != fullW || _matH != MatCacheH || _matTheme != CFG.C.Theme || _matNotch != notch
                || _matBgVer != _bgVer || _matCoverVer != AudioHub.CoverVersion || _matPlaying != playing
                || !string.Equals(_matXg, xgMat, StringComparison.Ordinal))
            {
                if (_matBmp != null) { _matBmp.Dispose(); _matBmp = null; }
                if (fullW > 0)
                {
                    _matBmp = new Bitmap(fullW, MatCacheH, PixelFormat.Format32bppPArgb);
                    using (var mg = Graphics.FromImage(_matBmp))
                    {
                        mg.SmoothingMode = SmoothingMode.AntiAlias;
                        mg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        DrawMaterialRaw(mg, new Rectangle(0, 0, fullW, MatCacheH));
                    }
                    _matW = fullW; _matH = MatCacheH; _matTheme = CFG.C.Theme; _matNotch = notch;
                    _matBgVer = _bgVer; _matCoverVer = AudioHub.CoverVersion; _matPlaying = playing;
                    _matXg = xgMat;
                }
            }
            if (_matBmp == null) return;
            int ih = _matBmp.Height;
            int slice = 22;
            if (r.Height < slice * 2)
            {
                // 比胶囊还矮（刘海 32px）：上下圆角各占一半，纵向轻微压缩
                int half = Math.Max(1, r.Height / 2);
                g.DrawImage(_matBmp, new Rectangle(r.X, r.Y, r.Width, half), 0, 0, _matBmp.Width, slice, GraphicsUnit.Pixel);
                g.DrawImage(_matBmp, new Rectangle(r.X, r.Y + half, r.Width, r.Height - half), 0, ih - slice, _matBmp.Width, slice, GraphicsUnit.Pixel);
                return;
            }
            // 上圆角
            g.DrawImage(_matBmp, new Rectangle(r.X, r.Y, r.Width, slice), 0, 0, _matBmp.Width, slice, GraphicsUnit.Pixel);
            // 中段纵向拉伸
            int midH = r.Height - slice * 2;
            g.DrawImage(_matBmp, new Rectangle(r.X, r.Y + slice, r.Width, midH), 0, slice, _matBmp.Width, ih - slice * 2, GraphicsUnit.Pixel);
            // 下圆角
            g.DrawImage(_matBmp, new Rectangle(r.X, r.Y + r.Height - slice, r.Width, slice), 0, ih - slice, _matBmp.Width, slice, GraphicsUnit.Pixel);
        }

        private void DrawMaterialRaw(Graphics g, Rectangle r)
        {
            // 刘海常驻不预切角（展开后交给半圆壳层裁切）；刘海展开卡与常驻展开同为 22px。
            int rad = CFG.C.Mode == IslandMode.Notch && _kind == Kind.Idle ? 0 : CardRadius();
            using (var path = RoundPath(new Rectangle(0, 0, r.Width, r.Height), rad))
            {
                var clipState = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                var theme = CFG.C.Theme;
                Bitmap lens = null;

                // 基底只取色，不铺画面：把岛背后的代表色压到受控亮度，
                // 得到这块玻璃的上下两段底色。桌面开着什么窗口、写着什么字，
                // 都不会被搬进岛里；岛只是“染上了那片桌面的颜色”。
                var mat = ThemePalette.MaterialShade(theme);
                Color shadeTop = mat.Top, shadeBottom = mat.Bottom;
                bool tinted = ThemePalette.UsesBackdrop(theme) && _bgBmp != null;
                if (tinted)
                {
                    // 亮度也跟场景走：暗桌面给更深的玻璃，亮桌面才抬一点，
                    // 免得在纯黑窗口上岛体像一块浮起来的灰板。
                    float lumK = Math.Max(0f, Math.Min(1f, _tintLum));
                    float topL = (ThemePalette.UsesGaussianBlur(theme) ? 0.098f : 0.140f)
                                 + (ThemePalette.UsesGaussianBlur(theme) ? 0.115f : 0.090f) * lumK;
                    float botL = 0.034f + 0.060f * lumK;
                    shadeTop = TintShade(_tintRaw, topL, 0.80f);
                    shadeBottom = TintShade(_tintRaw, botL, 0.68f);
                }
                using (var b = new LinearGradientBrush(new Rectangle(0, -r.Height / 3, r.Width, r.Height * 2), shadeTop, shadeBottom, LinearGradientMode.Vertical))
                    g.FillRectangle(b, r);

                if (theme == IslandTheme.Mica)
                {
                    // 云母：左上柔光 + 顶部高光 + 冷灰收边；静态纹理体现云母的层叠感，
                    // 不引入液态玻璃的扫光/封面柔光。
                    DrawSoftBlob(g, new Rectangle(-r.Width / 3, -r.Height * 2, r.Width, r.Height * 4),
                        Color.FromArgb(24, 222, 230, 244));
                    using (var b = new LinearGradientBrush(new Rectangle(0, 0, r.Width, Math.Max(2, r.Height / 2)),
                        Color.FromArgb(30, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical))
                        g.FillRectangle(b, 0, 0, r.Width, Math.Max(2, r.Height / 2));
                }
                else if (ThemePalette.UsesGaussianBlur(theme))
                {
                    // 高斯模糊：底色已经是采来的桌面色调，这里只补玻璃自身的
                    // 端部收口、内沿折射和顶光颗粒，不再叠任何桌面像素。
                    // 胶囊两端的透镜收口：不是左右各贴一块亮片，而是两团
                    // 被端部弧面压出来的冷光，让玻璃有“被撑住”的张力。
                    DrawGaussianEndGlow(g, r);
                    DrawGaussianLensRim(g, r);
                    var rnd = new Random(20261126);
                    using (var b = new SolidBrush(Color.FromArgb(8, 240, 244, 250)))
                    {
                        for (int y = 0; y < r.Height; y += 4)
                        {
                            int x = (y % 8 == 0) ? 0 : 2;
                            for (; x < r.Width; x += 5)
                                if (rnd.Next(100) < 46) g.FillRectangle(b, x, y, 1, 1);
                        }
                    }
                    using (var b = new LinearGradientBrush(new Rectangle(0, 0, r.Width, Math.Max(4, r.Height / 2)),
                        Color.FromArgb(24, 244, 247, 252), Color.FromArgb(0, 244, 247, 252), LinearGradientMode.Vertical))
                        g.FillRectangle(b, 0, 0, r.Width, Math.Max(4, r.Height / 2));
                }
                else if (theme == IslandTheme.XgfLow)
                {
                    // XGF low 的低开销档：一道极淡的顶边，不做噪点、柔光、扫光。
                    using (var b = new LinearGradientBrush(new Rectangle(0, 0, r.Width, Math.Max(2, r.Height / 3)),
                        Color.FromArgb(18, 160, 174, 184), Color.FromArgb(0, 160, 174, 184), LinearGradientMode.Vertical))
                        g.FillRectangle(b, 0, 0, r.Width, Math.Max(2, r.Height / 3));

                    // 只有主题真的切到 XGF low，才把 XG Flow 的 UI 共生材质
                    // 原样接进 LDD：同一张 L1–L4 纹理、同一个色温/边缘光/环境光。
                    // 其它主题不走这里，避免两套材质交叉叠加。
                    string xgMat = XgFlowCompat.NativeMaterialPath;
                    if (XgFlowCompat.IsNativeActive() && !string.IsNullOrEmpty(xgMat))
                    {
                        try
                        {
                            using (var img = Image.FromFile(xgMat))
                            {
                                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                DrawImageAlpha(g, img, r, 0.62f);
                            }
                        }
                        catch { }
                    }
                }

                if (lens != null) lens.Dispose();
                g.Restore(clipState);
            }
        }

        /// <summary>
        /// 把采样到的桌面色做成玻璃底色：先降饱和，再整体缩放到目标亮度。
        /// 只动明度不动色相，所以蓝壁纸给岛一层冷蓝、暖壁纸给一层暖褐，
        /// 但不会亮到吃掉白字，也不会鲜艳到抢内容。
        /// </summary>
        private static Color TintShade(Color raw, float targetLuma, float saturation)
        {
            float l = (raw.R * 0.299f + raw.G * 0.587f + raw.B * 0.114f) / 255f;
            float gray = l * 255f;
            float r = gray + (raw.R - gray) * saturation;
            float g = gray + (raw.G - gray) * saturation;
            float b = gray + (raw.B - gray) * saturation;
            float cur = Math.Max(0.004f, (r * 0.299f + g * 0.587f + b * 0.114f) / 255f);
            float k = targetLuma / cur;
            if (k > 3.4f) k = 3.4f;
            if (k < 0.06f) k = 0.06f;
            r *= k; g *= k; b *= k;
            // 一点冷偏：暗部不要发黄发绿，这是玻璃的冷底，不是壁纸原色。
            r += 1.2f; g += 2.2f; b += 4.0f;
            return Color.FromArgb(Clamp255(r), Clamp255(g), Clamp255(b));
        }

        private static int Clamp255(float v) => (int)(v < 0f ? 0f : (v > 255f ? 255f : v));

        private void DrawGaussianEndGlow(Graphics g, Rectangle r)
        {
            // 只画在胶囊内部靠两端的椭圆冷光，模拟玻璃端部的折射焦散。
            // 两团的 alpha 很低，不会变成左右两盏灯；主要作用是把端部弧面
            // 的“厚度”提出来，衬出底下文字被吸进去的方向感。
            float ew = Math.Max(18f, r.Height * 1.15f);
            float eh = Math.Max(12f, r.Height * 0.92f);
            var centers = new[] { r.X + 1.5f, r.Right - 1.5f };
            foreach (float cx in centers)
            {
                using (var p = new GraphicsPath())
                {
                    p.AddEllipse(cx - ew / 2f, r.Y + r.Height / 2f - eh / 2f, ew, eh);
                    using (var pg = new PathGradientBrush(p))
                    {
                        pg.CenterColor = Color.FromArgb(30, 235, 245, 255);
                        pg.SurroundColors = new[] { Color.FromArgb(0, 235, 245, 255) };
                        g.FillPath(pg, p);
                    }
                }
            }
        }

        private void DrawGaussianLensRim(Graphics g, Rectangle r)
        {
            // 一圈只出现在左右端部的内沿折射：中间透明，端部有一道很窄的
            // 冷白弧光，像胶囊玻璃的厚度被桌面文字顶出来。它和 DrawCardFrame
            // 的外描边分工不同：外描边收边，这一圈负责透镜的曲率。
            int rad = CardRadius();
            using (var outer = RoundPath(r, rad))
            using (var inner = RoundPath(new Rectangle(r.X + 2, r.Y + 2, Math.Max(4, r.Width - 4), Math.Max(4, r.Height - 4)),
                Math.Max(3, rad - 2)))
            using (var ring = new GraphicsPath())
            {
                ring.FillMode = FillMode.Alternate;
                ring.AddPath(outer, false);
                ring.AddPath(inner, false);
                using (var b = new LinearGradientBrush(
                    new Rectangle(r.X, r.Y, Math.Max(2, r.Width), Math.Max(2, r.Height)),
                    Color.FromArgb(0, 220, 235, 255), Color.FromArgb(0, 220, 235, 255),
                    LinearGradientMode.Horizontal))
                {
                    b.InterpolationColors = new ColorBlend
                    {
                        Colors = new[]
                        {
                            Color.FromArgb(72, 224, 238, 255),
                            Color.FromArgb(16, 224, 238, 255),
                            Color.FromArgb(0, 224, 238, 255),
                            Color.FromArgb(0, 224, 238, 255),
                            Color.FromArgb(16, 224, 238, 255),
                            Color.FromArgb(72, 224, 238, 255)
                        },
                        Positions = new[] { 0f, 0.10f, 0.30f, 0.70f, 0.90f, 1f }
                    };
                    g.FillPath(b, ring);
                }
            }
        }

        private static void DrawImageAlpha(Graphics g, Image img, Rectangle r, float alpha)
        {
            if (img == null || alpha <= 0f) return;
            DrawImageAlphaPart(g, img, r, img.Width, img.Height, alpha);
        }

        /// <summary>
        /// 从固定容量离屏画布中只取有效区域 (srcW/srcH) 合成，
        /// 避免把容量边缘的 64px 对齐留白带进最终画面。
        /// </summary>
        private static void DrawImageAlphaPart(Graphics g, Image img, Rectangle r, int srcW, int srcH, float alpha)
        {
            if (img == null || alpha <= 0f || srcW <= 0 || srcH <= 0) return;
            if (alpha > 1f) alpha = 1f;
            using (var attr = new ImageAttributes())
            {
                attr.SetColorMatrix(new ColorMatrix { Matrix33 = alpha }, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                g.DrawImage(img, r, 0, 0, srcW, srcH, GraphicsUnit.Pixel, attr);
            }
        }

        private static void DrawSoftBlob(Graphics g, Rectangle r, Color c)
        {
            using (var p = new GraphicsPath())
            {
                p.AddEllipse(r);
                using (var pg = new PathGradientBrush(p))
                {
                    pg.CenterColor = c;
                    pg.SurroundColors = new[] { Color.FromArgb(0, c.R, c.G, c.B) };
                    g.FillPath(pg, p);
                }
            }
        }

        private static GraphicsPath RoundPath(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 2) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>
        /// 边缘鼓包版圆角矩形：文件拖到卡边附近时，最近的那条边被“吸”出一个
        /// 月牙状凸起，指针沿边移动时凸起跟着滑。这是传送门“把图标塞进去”的
        /// 核心观感，必须在壳层（Surface/Finish/Frame）生效——叠加一层图形
        /// 做不到，卡面会把凸出卡外的那部分直接裁掉。
        /// </summary>
        private static GraphicsPath BulgedRoundPath(Rectangle r, int radius, PointF attract, float bulge)
        {
            int side;
            float dist;
            float dl = attract.X - r.Left, dr = r.Right - attract.X;
            float dt = attract.Y - r.Top, db = r.Bottom - attract.Y;
            if (dl <= dr && dl <= dt && dl <= db) { side = 1; dist = dl; }
            else if (dr <= dt && dr <= db) { side = 3; dist = dr; }
            else if (dt <= db) { side = 2; dist = dt; }
            else { side = 4; dist = db; }

            // 150px 之外不再变形，避免卡片无端抖动；越近凸得越狠。
            // 这里用线性而不是平方：文件被拖到卡上方 50~70px 时平方衰减只剩
            // 四分之一，鼓包几乎看不见，用户会觉得“边缘没跟着动”。
            float k = 1f - dist / 150f;
            if (k <= 0.02f || bulge < 0.4f) return RoundPath(r, radius);
            float b = bulge * k;
            float ctl = b * 1.34f;

            int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 6) return RoundPath(r, radius);
            float rad = d / 2f;
            bool vertical = side == 1 || side == 3;
            float lim = vertical ? r.Height : r.Width;
            // 鼓包半宽不能超过边的 1/4，否则在 152 高的卡上中心只剩 26px
            // 可动范围，看起来就像钉在中间不跟手。
            float half = Math.Min(34f, Math.Max(10f, lim * 0.24f));
            float lo = (vertical ? r.Top : r.Left) + rad + half;
            float hi = (vertical ? r.Bottom : r.Right) - rad - half;
            float c = Math.Max(lo, Math.Min(hi, vertical ? attract.Y : attract.X));
            float c1 = c - half, c2 = c + half;
            float x0 = r.Left + rad, x1 = r.Right - rad;
            float y0 = r.Top + rad, y1 = r.Bottom - rad;

            var p = new GraphicsPath();
            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            if (side == 2)
            {
                p.AddLine(x0, r.Top, c1, r.Top);
                p.AddBezier(new PointF(c1, r.Top),
                    new PointF(c1 + half * 0.42f, r.Top - ctl),
                    new PointF(c2 - half * 0.42f, r.Top - ctl),
                    new PointF(c2, r.Top));
                p.AddLine(c2, r.Top, x1, r.Top);
            }
            else p.AddLine(x0, r.Top, x1, r.Top);

            p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            if (side == 3)
            {
                p.AddLine(r.Right, y0, r.Right, c1);
                p.AddBezier(new PointF(r.Right, c1),
                    new PointF(r.Right + ctl, c1 + half * 0.42f),
                    new PointF(r.Right + ctl, c2 - half * 0.42f),
                    new PointF(r.Right, c2));
                p.AddLine(r.Right, c2, r.Right, y1);
            }
            else p.AddLine(r.Right, y0, r.Right, y1);

            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            if (side == 4)
            {
                p.AddLine(x1, r.Bottom, c2, r.Bottom);
                p.AddBezier(new PointF(c2, r.Bottom),
                    new PointF(c2 - half * 0.42f, r.Bottom + ctl),
                    new PointF(c1 + half * 0.42f, r.Bottom + ctl),
                    new PointF(c1, r.Bottom));
                p.AddLine(c1, r.Bottom, x0, r.Bottom);
            }
            else p.AddLine(x1, r.Bottom, x0, r.Bottom);

            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            if (side == 1)
            {
                p.AddLine(r.Left, y1, r.Left, c2);
                p.AddBezier(new PointF(r.Left, c2),
                    new PointF(r.Left - ctl, c2 - half * 0.42f),
                    new PointF(r.Left - ctl, c1 + half * 0.42f),
                    new PointF(r.Left, c1));
                p.AddLine(r.Left, c1, r.Left, y0);
            }
            else p.AddLine(r.Left, y1, r.Left, y0);
            p.CloseFigure();
            return p;
        }

        /// <summary>指针在这张卡里的局部逻辑坐标。</summary>
        private PointF PortalLocal()
        {
            float sc = _uiScale > 0.01f ? _uiScale : 1f;
            var vr = VisualRect();
            return new PointF((_portalDropPt.X - vr.Left) / sc, (_portalDropPt.Y - vr.Top) / sc);
        }

        /// <summary>
        /// ui192：刘海模式全程保持真胶囊（两端半圆，圆角 = 半高）。常驻、生长中、
        /// 展开、收起都是同一条几何规则，不再出现 8px 方角或高 DPI 下圆角失效。
        /// 其它形态仍走原来的 CardRadius（Floating 22 / 三态切换插值）。
        /// </summary>
        private int RadiusForRect(Rectangle r)
        {
            // ui201：只有刘海常驻 Idle 是半高半圆胶囊；刘海展开卡与常驻展开
            // 1:1 一致，使用 CardRadius（22px 大圆角）。
            if (CFG.C.Mode == IslandMode.Notch && _kind == Kind.Idle)
                return Math.Max(1, r.Height / 2);
            return CardRadius();
        }

        /// <summary>当前绘制用的壳层圆角：刘海走胶囊化公式，三态几何切换时仍用旧的插值。</summary>
        private int ShellRadius(Rectangle r)
        {
            if (CFG.C.Mode == IslandMode.Notch && !_modeGeometryMorph) return RadiusForRect(r);
            return CardRadius();
        }

        /// <summary>卡片外壳路径：传送门投放态走鼓包，其余一律标准圆角（刘海展开是半圆胶囊）。</summary>
        private GraphicsPath ShellPath(Rectangle r, Kind kind)
        {
            if (kind != Kind.Portal || !_portalDropActive || !_portalDropPtSet)
                return RoundPath(r, ShellRadius(r));
            return BulgedRoundPath(r, CardRadius(), PortalLocal(), 14f);
        }

        private void Txt(Graphics g, string text, Font f, Color c, Rectangle r, StringFormat sf = null)
        {
            // GDI+ 的 EllipsisCharacter 在“文字其实没超宽”时也会按行高做一次
            // 顶部裁切：7.5pt 标签放进 16px 框，只剩汉字下半截；20pt 标题放进
            // 20px 框，顶部笔画也会消失。这里不再让 GDI+ 自己裁：先量真实宽度，
            // 放得下就无裁剪直绘；真的超宽才手工裁字并补一个省略号，横向不越界，
            // 纵向也永远不会被行高截掉半截。
            string t = text ?? "";
            StringFormat fmt = sf;
            if (fmt == null)
            {
                float needW = 0f;
                try { needW = g.MeasureString(t, f, new PointF(0, 0), _sfNum).Width; } catch { }
                if (needW <= r.Width + 0.5f)
                {
                    fmt = _sfNum;
                }
                else
                {
                    fmt = _sfNum;
                    for (int n = t.Length - 1; n >= 0; n--)
                    {
                        string cand = n == 0 ? "…" : t.Substring(0, n) + "…";
                        float cw = 0f;
                        try { cw = g.MeasureString(cand, f, new PointF(0, 0), _sfNum).Width; } catch { }
                        if (cw <= r.Width + 0.5f) { t = cand; break; }
                        if (n == 0) t = "…";
                    }
                }
            }
            using (var b = new SolidBrush(c))
                g.DrawString(t, f, b, r, fmt);
        }

        /// <summary>
        /// 单行动态数值专用：禁用省略号裁剪，并把绘制矩形补到字体真实行高。
        /// 所有百分比、FPS、时长、MB 都必须走这里，避免字体行高比文本框高时
        /// 顶部/底部被裁成两层笔画，视觉上像数字叠在一起。
        /// </summary>
        private void TxtNum(Graphics g, string text, Font f, Color c, Rectangle r, StringFormat sf = null)
        {
            int needH = Math.Max(1, f.Height + 1);
            if (r.Height < needH) r = new Rectangle(r.X, r.Y, r.Width, needH);
            using (var b = new SolidBrush(c))
                g.DrawString(text ?? "", f, b, r, sf ?? _sfNum);
        }

        private void DrawTopBar(Graphics g, Rectangle r)
        {
            // ui205：常驻顶栏的紧凑胶囊改由 DrawIdle（静态基图）+ DrawIdleOrnaments（动态叠加）
            // 统一绘制，这里不再提前画，避免动态图标被基准图层盖住或重复画两遍。
            if (_kind == Kind.Idle) return;
        }

        private void DrawIdleOrnaments(Graphics g, Rectangle r)
        {
            // 暴力模式：岛被藏起来后，鼠标压顶端拉下来的这枚胶囊就是唯一出口。
            // 必须写明“点一下退出”，否则用户拉下来只看到一枚空胶囊。
            if (CFG.C.BrutalMode)
            {
                string s = "暴力模式 · 点击退出";
                var sz = g.MeasureString(s, _fSmall);
                using (var b = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
                    g.DrawString(s, _fSmall, b,
                        r.Left + (r.Width - sz.Width) / 2f,
                        r.Top + (r.Height - sz.Height) / 2f);
                return;
            }
            // ui205：Apple 灵动岛式紧凑胶囊的动态叠加层。静态图标在 DrawIdle/缓存基图中，
            // 这里每帧只在同一坐标重画会动的部分（AI 转圈/音频均衡/未知进度脉冲/铃铛摆动），
            // 不动任务数量时绝不改变胶囊尺寸。
            var items = CompactItems();
            if (items.Count == 0) return;
            DrawCompactCapsule(g, r, items, false);
        }

        private void DrawIdle(Graphics g, Rectangle r)
        {
            var c2 = Color.FromArgb(ThemePalette.UsesBackdrop(CFG.C.Theme) ? 250 : 218, Mono);
            _idleBadgeKinds.Clear();
            _idleBadgeRects.Clear();
            // 暴力模式文字由 DrawIdleOrnaments 每帧画，基图保持空白。
            if (CFG.C.BrutalMode) return;
            var items = CompactItems();
            string activeKey = "";
            for (int i = 0; i < items.Count; i++) activeKey += (int)items[i].Kind + ":" + (items[i].Kind == Kind.Clock ? "clock" : items[i].Text) + ",";
            long now = Environment.TickCount64;
            if (!_idleStaticBuild && activeKey != _badgeKey)
            {
                _badgeKey = activeKey;
                _badgeBurstAt = now;
                if (items.Count > 0) Kick();
            }
            // 没有任何运行中的内容：常驻胶囊保持纯空白，只留材质壳。
            if (items.Count == 0) return;
            DrawCompactCapsule(g, r, items, true);
        }

        // ---------- ui205：Apple 灵动岛式紧凑胶囊绘制 ----------

        private void CompactMetrics(Rectangle r, int n, out float id, out float inset, out float cy)
        {
            id = Math.Max(10f, Math.Min(30f, (float)Math.Round(r.Height * 0.60f)));
            if (n >= 3) id = Math.Min(id, r.Width / 5.2f);
            else if (n == 2) id = Math.Min(id, r.Width / 4.4f);
            else id = Math.Min(id, r.Width / 3.4f);
            inset = Math.Max(5f, (float)Math.Round(r.Height * 0.34f));
            inset = Math.Min(inset, Math.Max(5f, r.Width * 0.12f));
            cy = r.Top + r.Height / 2f;
        }

        private bool CompactItemDynamic(Kind k)
        {
            // ui207：媒体主图标固定是静态音乐符号（MusicNote），不再因播放中变动态均衡条。
            // 播放律动只画在右侧状态位/尾部图标上，避免胶囊两端都出现音律条。
            if (k == Kind.Media) return false;
            if (k == Kind.Ai && _ai != null) return _ai.Working && _ai.Icon == null;
            return false;
        }

        private bool CompactTrailDynamic(Kind k)
        {
            // 多任务时媒体只可能出现在右侧尾随图标位：播放中由真实频谱驱动，走动态层。
            if (k == Kind.Media && _media != null) return _media.Playing;
            // 时钟尾随文字每秒变化，图标+文字都走动态层，避免静态缓存里的旧秒数。
            if (k == Kind.Clock) return true;
            return CompactItemDynamic(k);
        }

        // 左侧主图标：媒体永远是静态音符；其余沿用 DrawCompactGlyph 的分支。
        private void DrawCompactMainGlyph(Graphics g, RectangleF box, Kind k)
        {
            if (k == Kind.Media)
            {
                var gb = new RectangleF(box.X + box.Width * 0.05f, box.Y + box.Height * 0.05f,
                    box.Width * 0.90f, box.Height * 0.90f);
                IslandGlyphs.MusicNote(g, gb, Color.FromArgb(240, Mono));
                return;
            }
            DrawCompactGlyph(g, box, k);
        }

        private void DrawBitmapRound(Graphics g, Bitmap bmp, RectangleF box, float rad)
        {
            if (bmp == null || box.Width < 2f || box.Height < 2f) return;
            var oldIm = g.InterpolationMode;
            var st = g.Save();
            try
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                using (var path = IslandGlyphs.RRect(box, rad))
                {
                    g.SetClip(path, CombineMode.Intersect);
                    g.DrawImage(bmp, box);
                }
            }
            catch { }
            finally { g.Restore(st); g.InterpolationMode = oldIm; }
        }

        private void DrawCompactGlyph(Graphics g, RectangleF box, Kind k)
        {
            var ink = Color.FromArgb(240, Mono);
            long now = Environment.TickCount64;
            if (k == Kind.Ai && _ai != null && _ai.Icon != null)
            {
                DrawBitmapRound(g, _ai.Icon, box, box.Width * 0.27f);
                return;
            }
            if (k == Kind.Extract && _extractIcon != null)
            {
                DrawBitmapRound(g, _extractIcon, box, box.Width * 0.27f);
                return;
            }
            var gb = new RectangleF(box.X + box.Width * 0.05f, box.Y + box.Height * 0.05f, box.Width * 0.90f, box.Height * 0.90f);
            switch (k)
            {
                case Kind.Media:
                    // 右侧/尾随的媒体状态：播放中画真实频谱律动条，暂停画暂停双竖线；
                    // 左侧主图标由 DrawCompactMainGlyph 固定画 MusicNote。
                    if (_media != null && _media.Playing)
                        DrawMiniEq(g, new Rectangle((int)box.X, (int)box.Y, (int)box.Width, (int)box.Height), Mono);
                    else
                        DrawPauseGlyph(g, box, ink);
                    break;
                case Kind.Ai:
                    if (_ai != null && _ai.Done) IslandGlyphs.CheckBadge(g, gb, ink, true, 1f);
                    else if (_ai != null && _ai.Failed) IslandGlyphs.CrossBadge(g, gb, ink, true, 1f);
                    else if (_ai != null && _ai.Working)
                    {
                        if (!_idleStaticBuild && !_foregroundSnapshot)
                            IslandGlyphs.Spinner(g, new Rectangle((int)gb.X, (int)gb.Y, (int)gb.Width, (int)gb.Height), 1.5f, ink, true);
                    }
                    else IslandGlyphs.Sparkle(g, gb, ink, 0.95f, 1f);
                    break;
                case Kind.Extract:
                    IslandGlyphs.ArchiveBox(g, gb, ink, 1f);
                    break;
                case Kind.Device:
                    if (_device != null)
                        DeviceGlyphs.DrawTile(g, new RectangleF(box.X - 0.5f, box.Y - 0.5f, box.Width + 1f, box.Height + 1f), _device, now, _idleStaticBuild);
                    else
                    {
                        using (var br = new SolidBrush(ink)) g.FillEllipse(br, gb);
                    }
                    break;
                case Kind.Notify:
                    IslandGlyphs.Bell(g, gb, ink, 0f);
                    break;
                case Kind.Portal:
                    IslandGlyphs.TrayIn(g, gb, ink);
                    break;
                case Kind.Game:
                    IslandGlyphs.Gamepad(g, gb, ink);
                    break;
                case Kind.Perf:
                {
                    float val = _perf != null && _perf.Cpu >= 0 ? Math.Min(100, _perf.Cpu) / 100f : 0.32f;
                    IslandGlyphs.Gauge(g, gb, ink, val);
                    break;
                }
                case Kind.Clock:
                {
                    var s = _winClock;
                    bool ringing = s != null && (s.RingingTimer != null || s.RingingAlarm != null);
                    bool alarm = s == null || (s.PrimaryTimer(ClockHub.NowFileTimeMs) == null);
                    Color cac = ringing
                        ? Color.FromArgb(255, 150, 112)
                        : CardAccent(Kind.Clock);
                    DrawClockGlyph(g, new RectangleF(box.X - 0.5f, box.Y - 0.5f, box.Width + 1f, box.Height + 1f), alarm, cac);
                    break;
                }
                default:
                    IslandGlyphs.Sparkle(g, gb, ink, 0.95f, 1f);
                    break;
            }
        }

        private void DrawCompactText(Graphics g, string s, float x, float cy, Font f, Color c, bool rightAlign)
        {
            if (string.IsNullOrEmpty(s)) return;
            var sz = g.MeasureString(s, f);
            float dx = rightAlign ? x - sz.Width : x;
            float dy = cy - sz.Height / 2f;
            using (var sh = new SolidBrush(Color.FromArgb(110, 0, 0, 0)))
                g.DrawString(s, f, sh, dx + 0.7f, dy + 0.8f);
            using (var br = new SolidBrush(c))
                g.DrawString(s, f, br, dx, dy);
        }

        private void DrawCompactStatus(Graphics g, RectangleF box, Kind k, string text, bool staticPass)
        {
            var ink = Color.FromArgb(236, Mono);
            long now = Environment.TickCount64;
            if (k == Kind.Device)
            {
                if (staticPass) return; // 无电量文字时空心点每帧动态画
                float r = Math.Max(1.8f, box.Width * 0.16f);
                float breath = (float)(0.5 + 0.5 * Math.Sin((now % 2000) / 2000.0 * Math.PI * 2));
                using (var b = new SolidBrush(Color.FromArgb(150 + (int)(90 * breath), Mono)))
                    g.FillEllipse(b, box.X + box.Width / 2f - r, box.Y + box.Height / 2f - r, r * 2f, r * 2f);
                return;
            }
            if (staticPass)
            {
                if (k == Kind.Media && (_media == null || !_media.Playing))
                    DrawPauseGlyph(g, box, ink);
                else if (k == Kind.Ai && _ai != null && _ai.Done) IslandGlyphs.CheckBadge(g, box, ink, true, 1f);
                else if (k == Kind.Ai && _ai != null && _ai.Failed) IslandGlyphs.CrossBadge(g, box, ink, true, 1f);
                else if (k == Kind.Extract && _extract != null && !_extract.Working) IslandGlyphs.CheckBadge(g, box, ink, true, 1f);
                return;
            }
            // 动态状态：未知进度转圈 / 播放均衡器
            if (k == Kind.Media && _media != null && _media.Playing)
                DrawMiniEq(g, new Rectangle((int)box.X, (int)box.Y, (int)box.Width, (int)box.Height), Mono);
            else if ((k == Kind.Ai && _ai != null && _ai.Working) || (k == Kind.Extract && _extract != null && _extract.Working))
                IslandGlyphs.Spinner(g, new Rectangle((int)box.X, (int)box.Y, (int)box.Width, (int)box.Height), 1.5f, ink, true);
        }

        private void DrawCompactCapsule(Graphics g, Rectangle r, List<(Kind Kind, string Text, string Tip)> items, bool staticPass)
        {
            int total = items.Count;
            if (total <= 0) return;
            int n = Math.Min(3, total);
            float id, inset, cy;
            CompactMetrics(r, n, out id, out inset, out cy);
            float gap = Math.Max(3f, (float)Math.Round(r.Height * 0.12f));
            Font font = r.Height >= 34 ? _fNormal : _fSmall;
            var ink = Color.FromArgb(238, Mono);
            float iy = cy - id / 2f;
            float leftX = r.Left + inset;

            // 左侧主图标：缓存基图或非缓存整帧都画（动态项只在动态层画，避免残影）。
            var left = items[0];
            bool leftDyn = CompactItemDynamic(left.Kind);
            if (staticPass)
            {
                if (!leftDyn) DrawCompactMainGlyph(g, new RectangleF(leftX, iy, id, id), left.Kind);
            }
            else
            {
                if (leftDyn) DrawCompactMainGlyph(g, new RectangleF(leftX, iy, id, id), left.Kind);
            }

            if (n == 1)
            {
                bool hasText = !string.IsNullOrEmpty(left.Text) && left.Text != "eq" && left.Text != "pause";
                float rightEdge = r.Right - inset;
                float statusSize = Math.Max(10f, id * 0.82f);
                // ui208：媒体右侧律动条略放宽，和左侧音符图标视觉等重，三根柱不挤成一条。
                float statusW = left.Kind == Kind.Media ? Math.Max(11f, id) : statusSize;
                var statusBox = new RectangleF(rightEdge - statusW, cy - statusSize / 2f, statusW, statusSize);
                if (hasText)
                {
                    if (left.Kind == Kind.Clock)
                    {
                        if (!staticPass) DrawCompactText(g, left.Text, rightEdge, cy, font, ink, true);
                    }
                    else if (staticPass) DrawCompactText(g, left.Text, rightEdge, cy, font, ink, true);
                }
                else
                {
                    DrawCompactStatus(g, statusBox, left.Kind, left.Text, staticPass);
                }
                if (staticPass)
                {
                    _idleBadgeKinds.Add(left.Kind);
                    _idleBadgeRects.Add(new Rectangle(r.Left, r.Top, r.Width, r.Height));
                }
                return;
            }

            // 多任务：左 1 + 右侧最多 2 个图标（文本贴图标左侧），超出显示 +N。
            string leftText = (left.Text == "eq" || left.Text == "pause") ? "" : left.Text;
            float leftTextW = 0f;
            if (!string.IsNullOrEmpty(leftText))
            {
                leftTextW = g.MeasureString(leftText, font).Width;
                if (left.Kind == Kind.Clock)
                {
                    if (!staticPass) DrawCompactText(g, leftText, leftX + id + gap, cy, font, ink, false);
                }
                else if (staticPass) DrawCompactText(g, leftText, leftX + id + gap, cy, font, ink, false);
            }
            float leftHitW = Math.Max(r.Width / 2f, inset + id + gap + leftTextW + gap);
            if (staticPass)
            {
                _idleBadgeKinds.Add(left.Kind);
                _idleBadgeRects.Add(new Rectangle(r.Left, r.Top, Math.Min(r.Width, (int)Math.Ceiling(leftHitW)), r.Height));
            }

            float rightCursor = r.Right - inset;
            var trailRects = new Rectangle[n];
            for (int i = n - 1; i >= 1; i--)
            {
                var it = items[i];
                string txt = (it.Text == "eq" || it.Text == "pause") ? "" : it.Text;
                float tw = 0f;
                if (!string.IsNullOrEmpty(txt)) tw = g.MeasureString(txt, font).Width;
                float ix = rightCursor - id;
                bool dyn = CompactTrailDynamic(it.Kind);
                if (staticPass)
                {
                    if (!dyn) DrawCompactGlyph(g, new RectangleF(ix, iy, id, id), it.Kind);
                }
                else
                {
                    if (dyn) DrawCompactGlyph(g, new RectangleF(ix, iy, id, id), it.Kind);
                }
                if (!string.IsNullOrEmpty(txt))
                {
                    if (it.Kind == Kind.Clock) { if (!staticPass) DrawCompactText(g, txt, ix - gap, cy, font, ink, true); }
                    else if (staticPass) DrawCompactText(g, txt, ix - gap, cy, font, ink, true);
                }
                float rectLeft = ix - (tw > 0 ? tw + gap : 0) - 3f;
                trailRects[i] = new Rectangle((int)Math.Floor(rectLeft), r.Top,
                    (int)Math.Ceiling(rightCursor - rectLeft), r.Height);
                rightCursor = ix - (tw > 0 ? tw + gap : 0) - gap;
            }
            if (total > n)
            {
                string more = "+" + (total - n);
                float moreW = staticPass ? g.MeasureString(more, font).Width : 16f;
                if (staticPass)
                {
                    DrawCompactText(g, more, rightCursor - moreW, cy, font, Color.FromArgb(200, Mono), false);
                    _idleBadgeKinds.Add(items[n].Kind);
                    var mr = new Rectangle((int)Math.Floor(rightCursor - moreW - 2), r.Top, (int)Math.Ceiling(moreW + 4), r.Height);
                    _idleBadgeRects.Add(mr);
                }
                rightCursor -= moreW + gap;
            }
            if (staticPass)
            {
                for (int i = 1; i < n; i++)
                {
                    _idleBadgeKinds.Add(items[i].Kind);
                    _idleBadgeRects.Add(trailRects[i]);
                }
            }
        }

        private string BadgeLabel(Kind k)
        {
            switch (k)
            {
                case Kind.Media: return _media == null || string.IsNullOrEmpty(_media.Title) ? "音乐" : _media.Title;
                case Kind.Ai:
                {
                    if (_ai != null && _ai.IsExport)
                    {
                        string em = string.IsNullOrWhiteSpace(_ai.Media) ? "" : " " + _ai.Media.Trim();
                        return _ai.App + (_ai.Working ? " 正在导出" + em : (_ai.Done ? " 导出完成" : (_ai.Failed ? " 导出未完成" : (_ai.Foreground ? " 使用中" : " 已连接"))));
                    }
                    return (_ai?.App ?? "AI") + (_ai != null && _ai.Working ? " 工作中" : (_ai != null && _ai.Done ? " 已完成" : (_ai != null && _ai.Failed ? " 未完成" : (_ai != null && _ai.Foreground ? " 使用中" : " 已连接"))));
                }
                case Kind.Game: return _game?.Name ?? "游戏";
                case Kind.Notify: return _notifyOldCount > 0 ? ((_notifyOldCount + 1) + " 条通知") : (_notify?.Title ?? "通知");
                case Kind.Portal: return PortalHub.Count + " 项";
                case Kind.Device:
                {
                    if (_device == null) return "设备连接";
                    string label = DeviceGlyphs.CategoryLabel(_device);
                    if (_device.Connected && _device.Battery >= 0 && !_device.Aggregate)
                        label += " " + Math.Max(0, Math.Min(100, _device.Battery)) + "%";
                    return label;
                }
                default: return "动态";
            }
        }

        private void DrawIdleBadge(Graphics g, Rectangle r, Kind k, float scale = 1f)
        {
            var st = g.Save();
            try
            {
                if (Math.Abs(scale - 1f) > 0.01f)
                {
                    float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
                    g.TranslateTransform(cx, cy);
                    g.ScaleTransform(scale, scale);
                    g.TranslateTransform(-cx, -cy);
                }
                // ui179：统一为圆形玻璃底片（无描边方框），内部只放一枚 24 栅格矢量图标。
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int d = Math.Min(r.Width, r.Height);
                // ui197：设备图标是独立的白瓷立体件（无底托），空闲徽标不再垫圆形玻璃底片。
                bool bareDevice = k == Kind.Device && _device != null;
                if (!bareDevice)
                {
                    using (var b = new SolidBrush(Color.FromArgb(34, 238, 242, 248)))
                        g.FillEllipse(b, r.X, r.Y, d, d);
                    using (var pen = new Pen(Color.FromArgb(40, 238, 242, 248), 1f))
                        g.DrawEllipse(pen, r.X + 0.5f, r.Y + 0.5f, d - 1f, d - 1f);
                }
                var gb = new RectangleF(r.X + 3f, r.Y + 3f, d - 6f, d - 6f);
                var ink = Color.FromArgb(236, Mono);
                long now = Environment.TickCount64;
                switch (k)
                {
                    case Kind.Media:
                        DrawMiniEq(g, new Rectangle(r.X + 4, r.Y + 5, d - 8, d - 10), Mono);
                        break;
                    case Kind.Ai:
                        if (_ai != null && _ai.Done)
                            IslandGlyphs.CheckBadge(g, gb, ink, true, 1f);
                        else if (_ai != null && _ai.Failed)
                            IslandGlyphs.CrossBadge(g, gb, ink, true, 1f);
                        else if (_ai != null && _ai.Working)
                            IslandGlyphs.Spinner(g, new Rectangle(r.X + 3, r.Y + 3, d - 6, d - 6), 1.5f, ink, true);
                        else
                            IslandGlyphs.Sparkle(g, gb, ink, 0.92f, 1f);
                        break;
                    case Kind.Game:
                        IslandGlyphs.Gamepad(g, gb, ink);
                        break;
                    case Kind.Notify:
                    {
                        float swing = 0f;
                        if (_notifyAt > 0 && now - _notifyAt < 780)
                        {
                            float u = (now - _notifyAt) / 780f;
                            swing = 15f * (float)Math.Sin(u * Math.PI * 4) * (1f - u) * (1f - u);
                        }
                        IslandGlyphs.Bell(g, gb, ink, swing);
                        break;
                    }
                    case Kind.Portal:
                        IslandGlyphs.TrayIn(g, gb, ink);
                        break;
                    case Kind.Perf:
                    {
                        float val = _perf != null && _perf.Cpu >= 0 ? Math.Min(100, _perf.Cpu) / 100f : 0.32f;
                        IslandGlyphs.Gauge(g, gb, ink, val);
                        break;
                    }
                    case Kind.Device:
                        if (_device != null)
                            DeviceGlyphs.DrawTile(g, bareDevice
                                ? new RectangleF(r.X - 1.5f, r.Y - 1.5f, d + 3f, d + 3f)
                                : new RectangleF(r.X + 1.5f, r.Y + 1.5f, d - 3f, d - 3f), _device, now, _idleStaticBuild);
                        break;
                    default:
                        IslandGlyphs.Sparkle(g, gb, ink, 0.92f, 1f);
                        break;
                }
            }
            finally { g.Restore(st); }
        }

        private void DrawPauseGlyph(Graphics g, RectangleF box, Color c)
        {
            float bw = Math.Max(2.2f, box.Width * 0.25f);
            float gap = Math.Max(1.2f, box.Width * 0.16f);
            float h = box.Height * 0.64f;
            float total = bw * 2f + gap;
            float x0 = box.X + (box.Width - total) / 2f;
            float y0 = box.Y + (box.Height - h) / 2f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Color.FromArgb(236, c)))
            {
                using (var p1 = IslandGlyphs.RRect(new RectangleF(x0, y0, bw, h), bw / 2f)) g.FillPath(b, p1);
                using (var p2 = IslandGlyphs.RRect(new RectangleF(x0 + bw + gap, y0, bw, h), bw / 2f)) g.FillPath(b, p2);
            }
        }

        private void DrawMiniEq(Graphics g, Rectangle r, Color c)
        {
            // ui211：三根圆头柱 = 低/中/高 三段各自真实频谱的 RMS。
            // AudioHub 已改成“每段相对自身慢速均值”的 0..1 归一，三组都落在相近的中等
            // 高度并各自起伏；不再用 (bv-0.62)/0.36 那种固定门槛把高频压成一个小圆点。
            int n = 3;
            float gap = Math.Max(1.0f, r.Width * 0.085f);
            float bw = Math.Max(2.0f, (r.Width - (n - 1) * gap) / n);
            float[] bands = _bands;
            Span<float> gv = stackalloc float[3];
            float peak = 0f;
            if (bands != null && bands.Length >= 3)
            {
                // 28 段按频率大致分为：低 0..7（55~250Hz）、中 8..16（250Hz~2kHz）、高 17..27（2k~16kHz）。
                int[] cuts = { 0, 8, 17, bands.Length };
                for (int i = 0; i < n; i++)
                {
                    int a0 = Math.Min(bands.Length - 1, cuts[i]);
                    int a1 = Math.Min(bands.Length, cuts[i + 1]);
                    double sq = 0; int cnt = 0;
                    for (int j = a0; j < a1; j++)
                    {
                        float bv = (float)Math.Max(0f, Math.Min(1f, bands[j]));
                        sq += bv * bv; cnt++;
                    }
                    gv[i] = cnt > 0 ? (float)Math.Sqrt(sq / cnt) : 0f;
                    if (gv[i] > peak) peak = gv[i];
                }
            }
            // 整排静音时 AudioHub 输出已经归零；极低电平时退回较矮的静态基线（半透明）。
            bool live = bands != null && bands.Length >= 3 && peak > 0.075f;
            float[] gGain = { 1.00f, 1.04f, 1.08f };
            float[] rest = { 0.16f, 0.26f, 0.20f };
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Color.FromArgb(live ? 236 : 120, c)))
            {
                for (int i = 0; i < n; i++)
                {
                    double v;
                    if (live)
                    {
                        double shape = Math.Min(1.0, gv[i] * gGain[i % gGain.Length]);
                        // ui211：底 0.10、幂 1.35 的折中——三根柱能拉开高低差（约 28%~90%），
                        // 又不会把安静的频段压成一个小圆点。三根都持续可见、各自跟随律动。
                        v = 0.10 + 0.90 * Math.Pow(shape, 1.35);
                        if (v < 0.10) v = 0.10;
                        if (v > 1.0) v = 1.0;
                    }
                    else v = rest[i % rest.Length];
                    float h = Math.Max(3f, (float)Math.Round(r.Height * v));
                    var bar = new RectangleF(r.X + i * (bw + gap), r.Bottom - h, bw, h);
                    using (var p = IslandGlyphs.RRect(bar, bw / 2f)) g.FillPath(b, p);
                }
            }
        }

        private void DrawNotchIdle(Graphics g, Rectangle r)
        {
            var active = ActiveContentKinds();
            _idleBadgeKinds.Clear();
            _idleBadgeRects.Clear();
            if (active.Count > 0)
            {
                // 刘海常驻也把多条动态收进同一颗黑胶囊：最多 3 枚 20px 图标，
                // 不展开第二块面板，也不在岛中央显示产品名。
                int n = Math.Min(3, active.Count);
                int iw = 20, gap = 4;
                int total = n * iw + (n - 1) * gap;
                int x = (r.Width - total) / 2;
                int y = (r.Height - iw) / 2;
                for (int i = 0; i < n; i++)
                {
                    var box = new Rectangle(x + i * (iw + gap), y, iw, iw);
                    DrawIdleBadge(g, box, active[i]);
                    _idleBadgeKinds.Add(active[i]);
                    _idleBadgeRects.Add(box);
                }
                return;
            }
            // 无动态时刘海中央保持纯空白：不再画呼吸光晕、
            // 中心圆点或高光点，避免看起来像一直在转的加载指示。
            return;
        }

        // 半圆胶囊（刘海展开态，半径 R=高/2）的安全内缩：给出文字行 [y1,y2] 在胶囊
        // 左端圆弧内不越界所需的最小水平留白（按圆方程反解，预留 margin 像素边距）。
        private static int PillRowPad(int h, double y1, double y2, double margin = 4.0)
        {
            double R = Math.Max(1.0, h / 2.0);
            double dy = Math.Max(Math.Abs(y1 - R), Math.Abs(y2 - R));
            double safe = Math.Max(0.0, R - margin);
            if (dy >= safe) return (int)Math.Ceiling(R);
            double dx = Math.Sqrt(Math.Max(0.0, safe * safe - dy * dy));
            return (int)Math.Ceiling(R - dx);
        }

        // 刘海内部事件页：紧凑两/三行，全部落在刘海轮廓内
private void DrawNotch(Graphics g, Rectangle r)
        {
            // ui193：刘海展开改为“横向拉长的细长宽胶囊”统一设计系统。
            // 全部卡片按 560×52 设计空间排版（36px 图标砖 + 两行信息 + 横向分栏 + 底部细进度轨），
            // 再由 min(W/560, H/52) 等比映射；展开宽高比约 10.8:1，高度只从常驻 32 长到 52，
            // 不会再等比放大成矮胖块。常驻、生长、展开全程仍是两端半圆的真胶囊。
            const float DW = NotchDesignW, DH = NotchDesignH;
            var c1 = Color.FromArgb(240, 242, 248);
            var c2 = Color.FromArgb(178, 184, 196);
            var c3 = Color.FromArgb(214, 219, 228);

            // 非媒体卡不能沿用上一张媒体卡的热区，否则点空白处会误触上一首/下一首。
            if (_kind != Kind.Media)
            {
                _mediaPrevRect = Rectangle.Empty;
                _mediaPlayRect = Rectangle.Empty;
                _mediaNextRect = Rectangle.Empty;
                _mediaBarRect = Rectangle.Empty;
            }

            var media0 = _media;
            if (_kind == Kind.Media && media0 != null && (r.Width < 360 || r.Height < 40))
            {
                // 展开/收起动画中的窄帧：只保留音符 + 标题，不让三键挤成一团。
                int noteS = Math.Max(14, Math.Min(20, r.Height - 10));
                var note = new Rectangle(14, Math.Max(2, (r.Height - noteS) / 2), noteS, noteS);
                IslandGlyphs.MusicNote(g, note, Mono);
                int tx = 14 + noteS + 8, tw = Math.Max(20, r.Width - tx - 14);
                Txt(g, media0.Title ?? "", _fSmall, c1,
                    new Rectangle(tx, Math.Max(2, (r.Height - 14) / 2), tw, 15));
                return;
            }

            float k = Math.Min(r.Width / DW, r.Height / DH);
            if (k < 0.35f) k = 0.35f;
            else if (k > 3.0f) k = 3.0f;
            float ox = r.X + (r.Width - DW * k) / 2f;
            float oy = r.Y + (r.Height - DH * k) / 2f;
            long now = Environment.TickCount64;
            var tile = new Rectangle(12, 8, 36, 36);

            Rectangle MapL(Rectangle q)
            {
                return new Rectangle(
                    (int)Math.Round(ox + q.X * k),
                    (int)Math.Round(oy + q.Y * k),
                    Math.Max(1, (int)Math.Round(q.Width * k)),
                    Math.Max(1, (int)Math.Round(q.Height * k)));
            }

            void RedrawTileShell(Graphics gx, Rectangle tileRect, Color ac)
            {
                using (var glow = new SolidBrush(Color.FromArgb(22, ac)))
                    DrawRound(gx, glow, new Rectangle(tileRect.X - 3, tileRect.Y - 3, tileRect.Width + 6, tileRect.Height + 6), 13);
                using (var fill = new SolidBrush(Color.FromArgb(40, 255, 255, 255)))
                    DrawRound(gx, fill, tileRect, 10);
                using (var pen = new Pen(Color.FromArgb(84, ac), 1f))
                    DrawRound(gx, pen, tileRect, 10);
            }

            void BottomBar(double pct, Color ac)
            {
                pct = Math.Max(0, Math.Min(1, pct));
                var track = new Rectangle(58, 46, 478, 3);
                using (var b = new SolidBrush(Color.FromArgb(34, 36, 42))) DrawRound(g, b, track, 2);
                int fill = Math.Max(1, (int)Math.Round(track.Width * pct));
                using (var b = new SolidBrush(ac))
                    DrawRound(g, b, new Rectangle(track.X, track.Y, Math.Min(track.Width, fill), track.Height), 2);
            }

            // ui193：AI / 导出卡的细长刘海专用排版。与 DrawAi 共用同一套语义与字段，
            // 但把三行信息压成“顶部状态短语 + 主标题 + 右侧百分比 + 底部进度轨”，
            // 左右铺满 560 宽的设计空间，不再把 42px 砖和三行字挤在左上角。
            void DrawAiSlim()
            {
                var ai = _ai;
                string aiApp = string.IsNullOrWhiteSpace(ai?.App) ? "AI" : ai.App;
                Color aiAc = Mono;
                bool aiWorking = ai != null && ai.Working;
                bool aiDone = ai != null && ai.Done;
                bool aiFailed = ai != null && ai.Failed;
                bool aiExport = ai != null && ai.IsExport;
                string aiMedia = ai == null ? "" : (ai.Media ?? "").Trim();
                string aiTask = ai == null ? "" : (ai.Task ?? "").Trim();
                string aiStep = LiveStepText(ai, Environment.TickCount64);
                string aiDetail = ai == null ? "" : (ai.Detail ?? "").Trim();
                bool aiLive = ai != null && ai.IsLive;

                RedrawTileShell(g, tile, aiAc);
                if (ai?.Icon != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(ai.Icon, new Rectangle(tile.X + 4, tile.Y + 4, tile.Width - 8, tile.Height - 8));
                }
                else
                {
                    Txt(g, Inits(aiApp), _fBold, WithAlpha(aiAc, 0.96f), tile,
                        new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
                }

                var aiStatus = new Rectangle(516, 12, 28, 28);
                if (aiDone)
                    DrawCheckBadge(g, aiStatus, aiAc, false,
                        _aiStaticBuild || _foregroundSnapshot ? 1f : (float)Math.Max(0, Math.Min(1, (now - _aiStart) / 280.0)));
                else if (aiFailed)
                    IslandGlyphs.CrossBadge(g, aiStatus, aiAc, false,
                        _aiStaticBuild || _foregroundSnapshot ? 1f : (float)Math.Max(0, Math.Min(1, (now - _aiStart) / 280.0)));
                else
                    DrawSpinner(g, aiStatus, 1.4f, aiAc, aiWorking);

                string aiPhase = "正在思考";
                switch ((ai?.Phase ?? "").Trim().ToLowerInvariant())
                {
                    case "search": aiPhase = "正在搜索"; break;
                    case "read": aiPhase = "正在阅读"; break;
                    case "analyze": aiPhase = "正在分析"; break;
                    case "generate": aiPhase = "正在生成"; break;
                    case "execute": aiPhase = "正在执行"; break;
                    case "work": aiPhase = "正在推进"; break;
                }

                string aiMain;
                if (aiExport)
                    aiMain = aiApp + (aiWorking ? (" 正在导出" + aiMedia) : (aiDone ? " 导出完成" : (aiFailed ? " 导出未完成" : (ai != null && ai.Foreground ? " 正在使用" : " 已连接"))));
                else if (aiLive)
                {
                    if (aiWorking) aiMain = aiApp + " " + aiPhase;
                    else aiMain = aiApp + (aiDone ? " 已完成" : (aiFailed ? " 未完成" : (ai != null && ai.Foreground ? " 正在使用" : " 已连接")));
                }
                else
                    aiMain = aiApp + (aiWorking ? " 正在工作" : (aiDone ? " 已完成" : (aiFailed ? " 未完成" : (ai != null && ai.Foreground ? " 正在使用" : " 已连接"))));

                int aiDoneTasks = 0;
                if (ai != null && ai.Tasks != null)
                    for (int ti = 0; ti < ai.Tasks.Count; ti++) if (ai.Tasks[ti].Done) aiDoneTasks++;
                int aiTotalTasks = ai?.Tasks?.Count ?? 0;
                int aiProgress = ai?.Progress ?? -1;
                if (aiProgress < 0 && aiTotalTasks > 0)
                    aiProgress = (int)Math.Round(aiDoneTasks * 100.0 / aiTotalTasks);
                if (aiExport && aiDone && aiProgress < 0) aiProgress = 100;
                int aiShown = aiProgress;
                if (aiProgress >= 0 && !_aiStaticBuild && !_foregroundSnapshot)
                    aiShown = Math.Max(0, Math.Min(100, _aiProgAnim.Int));

                string aiSecond;
                if (aiExport)
                {
                    if (aiWorking)
                    {
                        aiSecond = aiTask.Length > 0 ? aiTask : (aiStep.Length > 0 ? aiStep : ("正在导出" + (aiMedia.Length > 0 ? aiMedia : "…")));
                        if (ai != null && ai.EtaSec > 0) aiSecond += " · 剩余 " + FmtEta(ai.EtaSec);
                    }
                    else if (aiDone)
                        aiSecond = aiDetail.Length > 0 ? aiDetail : ("已导出" + (aiMedia.Length > 0 ? aiMedia : ""));
                    else if (aiFailed)
                        aiSecond = aiTask.Length > 0 ? aiTask : (aiDetail.Length > 0 ? aiDetail : "导出未完成，请到应用内查看");
                    else aiSecond = (ai != null && ai.Foreground) ? "前台使用中" : "可以开始导出";
                }
                else if (aiLive)
                {
                    if (aiWorking)
                    {
                        string stepMeta = aiStep.Length > 0 ? aiStep : (ai != null && ai.StepIndex > 0 ? ("第 " + ai.StepIndex + " 步") : "");
                        aiSecond = aiTask.Length > 0 ? aiTask : (stepMeta.Length > 0 ? stepMeta : aiPhase);
                        if (aiTask.Length > 0 && stepMeta.Length > 0 && !aiTask.Contains("步") && !stepMeta.Contains("%"))
                            aiSecond += " · " + stepMeta;
                    }
                    else if (aiDone) aiSecond = "任务已完成" + FinalElapsedSuffix(ai);
                    else if (aiFailed) aiSecond = "任务未完成";
                    else aiSecond = (ai != null && ai.Foreground) ? "前台使用中" : "随时可以开始对话";
                }
                else if (aiWorking)
                {
                    aiSecond = aiTask.Length > 0 ? aiTask : (aiStep.Length > 0 ? aiStep : "正在处理任务");
                    if (aiTask.Length > 0 && aiStep.Length > 0 && !aiTask.Contains("步"))
                        aiSecond += " · " + aiStep;
                }
                else if (aiDone)
                    aiSecond = aiTotalTasks > 0 ? ("已完成 " + aiTotalTasks + " 项工作") : "任务已完成";
                else if (aiFailed)
                    aiSecond = aiTask.Length > 0 ? aiTask : "任务未完成";
                else
                    aiSecond = (ai != null && ai.Foreground) ? "前台使用中" : "随时可以开始对话";

                Txt(g, aiSecond, _fSmall, c3, new Rectangle(58, 6, 448, 14));
                Txt(g, aiMain, _fBold, c1, new Rectangle(58, 21, 342, 20));
                if (aiProgress >= 0 && (aiWorking || aiDone || aiFailed))
                {
                    string pctText = (aiExport && aiDone ? aiProgress : aiShown) + "%";
                    Txt(g, pctText, _fBold, aiDone ? c1 : WithAlpha(aiAc, 0.95f),
                        new Rectangle(406, 23, 100, 20),
                        new StringFormat { Alignment = StringAlignment.Far });
                    BottomBar(aiShown / 100.0, aiAc);
                }
                else if (_showHold > 0)
                {
                    double aiRemain = 1 - (now - _showStart) / (double)_showHold;
                    BottomBar(aiRemain, aiAc);
                }
            }

            // ui196：设备连接中心 · 刘海细长胶囊专用排版（560×52 设计空间）。
            // 36px 设备专属矢量图标砖（含一次性到场动效） + 顶部类别/状态 + 主标题 + 右侧电量/状态 + 打开设置圆钮；
            // 底部细条只在有真实电量时显示电量条，绝不放假进度。
            void DrawDeviceSlim()
            {
                var d = _device;
                if (d == null) return;
                bool staticSnap = _foregroundSnapshot;
                Color dac = DeviceGlyphs.Accent(d);
                // ui197：无底托独立图标在 560×52 卡内放大到 42px，文字列 x=58 不动，右侧动作钮/电量条保持原位。
                DeviceGlyphs.DrawTile(g, new RectangleF(10, 6, 40, 40), d, now, staticSnap);

                string catLine;
                string mainLine;
                if (d.Aggregate)
                {
                    string names = d.Names != null && d.Names.Count > 0 ? string.Join("、", d.Names.ToArray()) : (d.Detail ?? "");
                    catLine = "多设备 · " + names;
                    mainLine = d.Count + " 台设备已连接";
                }
                else
                {
                    string tr = (d.Transport ?? "").Trim();
                    catLine = (tr.Length > 0 ? tr + " · " : "") + DeviceGlyphs.CategoryLabel(d);
                    mainLine = (d.Name ?? "设备").Trim();
                    string detail = (d.Detail ?? "").Trim();
                    if (detail.Length > 0 && detail != "外设" && detail != "USB" && !detail.StartsWith("测试事件", StringComparison.Ordinal))
                        mainLine += " · " + detail;
                }
                if (d.Test) catLine = "测试事件 · " + catLine;

                Txt(g, catLine, _fSmall, WithAlpha(dac, d.Connected ? 0.95f : 0.72f), new Rectangle(58, 6, 448, 14));
                Txt(g, mainLine, _fBold, d.Connected ? c1 : Color.FromArgb(186, 192, 204), new Rectangle(58, 21, 360, 20));

                string rightText;
                Color rightColor = c1;
                if (d.Battery >= 0 && d.Battery <= 100 && d.Connected)
                {
                    rightText = "电量 " + d.Battery + "%";
                    rightColor = d.Battery <= 15 ? Color.FromArgb(255, 150, 126)
                        : (d.Battery <= 35 ? Color.FromArgb(255, 200, 112) : WithAlpha(dac, 0.98f));
                }
                else
                {
                    rightText = d.Connected ? "已连接" : "已断开";
                    rightColor = d.Connected ? WithAlpha(dac, 0.98f) : Color.FromArgb(164, 172, 186);
                }
                Txt(g, rightText, _fBold, rightColor, new Rectangle(410, 22, 98, 20),
                    new StringFormat { Alignment = StringAlignment.Far });

                // 右侧 28px 圆形动作钮：已连接→右侧箭头（打开对应设置页）；已断开→短横；测试→小点。
                var go = new Rectangle(516, 12, 28, 28);
                using (var b = new SolidBrush(Color.FromArgb(d.Connected ? 30 : 18, dac)))
                    DrawRound(g, b, go, 14);
                using (var pen = new Pen(Color.FromArgb(d.Connected ? 130 : 70, dac), 1.2f))
                    DrawRound(g, pen, go, 14);
                using (var pen = new Pen(Color.FromArgb(d.Connected ? 236 : 140, d.Connected ? dac : Color.FromArgb(160, 168, 182)), 1.8f))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                    if (d.Connected)
                    {
                        g.DrawLines(pen, new[]
                        {
                            new PointF(go.X + 11.5f, go.Y + 9.0f),
                            new PointF(go.X + 17.0f, go.Y + 14.0f),
                            new PointF(go.X + 11.5f, go.Y + 19.0f)
                        });
                    }
                    else
                    {
                        g.DrawLine(pen, go.X + 9.5f, go.Y + 14.0f, go.X + 18.5f, go.Y + 14.0f);
                    }
                }

                // 底部细条：仅真实电量（0–100）。
                if (d.Battery >= 0 && d.Battery <= 100 && !d.Aggregate)
                {
                    double bp = staticSnap ? 1 : Math.Max(0, Math.Min(1, (now - _deviceAt) / 520.0));
                    bp = 1 - Math.Pow(1 - bp, 3);
                    var bar = new Rectangle(58, 46, 478, 3);
                    using (var b = new SolidBrush(Color.FromArgb(44, 46, 56))) DrawRound(g, b, bar, 2);
                    int fill = Math.Max(1, (int)Math.Round(bar.Width * (d.Battery / 100.0) * bp));
                    using (var b = new SolidBrush(rightColor))
                        DrawRound(g, b, new Rectangle(bar.X, bar.Y, Math.Min(bar.Width, fill), bar.Height), 2);
                }
            }

            var ts = g.Save();
            try
            {
                g.TranslateTransform(ox, oy);
                g.ScaleTransform(k, k);

                switch (_kind)
                {
                    case Kind.Notify:
                    {
                        var n = _notify;
                        if (n == null) break;
                        bool phone = n.Phone || PhoneNotifyHub.IsBridgeName(n.App, n.Brand);
                        bool connect = n.PhoneConnect;
                        Color ac = phone ? PhoneAccent(n.Brand) : CardAccent(Kind.Notify);
                        RedrawTileShell(g, tile, ac);
                        if (phone)
                            DrawPhoneGlyph(g, tile, ac, connect, 1f);
                        else
                            Txt(g, Inits(n.App), _fBold, WithAlpha(ac, 0.96f), tile,
                                new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });

                        string appLine = (n.App ?? "通知") + (_notifyOldCount > 0 ? " · 另有 " + _notifyOldCount + " 条消息" : "");
                        if (phone)
                        {
                            bool phoneStartup = !connect
                                && ((n.Title ?? "").Contains("启动") || (n.Body ?? "").Contains("进程"));
                            appLine = (string.IsNullOrWhiteSpace(n.Brand) ? (n.App ?? "手机") : n.Brand)
                                + (connect ? " · 互联已就绪" : phoneStartup ? " · 互联已启动"
                                    : ((n.Title ?? "").Contains("已断开") ? " · 互联已断开" : " · 手机消息"))
                                + (_notifyOldCount > 0 ? " · 另有 " + _notifyOldCount + " 条" : "");
                        }
                        string title = connect ? "手机已连接" : (n.Title ?? "");
                        string body = n.Body ?? "";
                        if (connect && string.IsNullOrWhiteSpace(body))
                            body = "互联通道已建立，通知与文件可以继续同步。";

                        bool jump = n.Hwnd != IntPtr.Zero;
                        Txt(g, appLine, _fSmall, c2, new Rectangle(58, 6, 446, 14));
                        // 标题与正文按标题实测宽度自适应分栏：短标题（手机已连接/外部触发）正文左移，
                        // 长正文能完整显示，不再在右侧被截成省略号；正文右缘止于状态圆钮前 10px。
                        float titleMeasured = 0f;
                        try { titleMeasured = g.MeasureString(title ?? "", _fBold, new PointF(0, 0), _sfNum).Width; } catch { }
                        int bodyX = Math.Max(200, Math.Min(300, 58 + (int)Math.Ceiling(titleMeasured) + 22));
                        Txt(g, title, _fBold, c1, new Rectangle(58, 21, 236, 20));
                        if (!string.IsNullOrWhiteSpace(body))
                            Txt(g, body, _fSmall, c3, new Rectangle(bodyX, 25, Math.Max(80, 506 - bodyX), 15));

                        // 右侧 28px 状态圆钮：可跳转→呼吸箭头，手机已连接→对勾，普通通知→轻摆铃铛。
                        var go = new Rectangle(516, 12, 28, 28);
                        using (var b = new SolidBrush(Color.FromArgb(30, ac))) DrawRound(g, b, go, 14);
                        using (var pen = new Pen(Color.FromArgb(120, ac), 1.2f)) DrawRound(g, pen, go, 14);
                        if (jump)
                        {
                            int dx = (int)Math.Round(1.2 * Math.Abs(Math.Sin(now / 520.0)));
                            using (var pen = new Pen(WithAlpha(ac, 0.95f), 1.8f))
                            {
                                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                                g.DrawLines(pen, new[]
                                {
                                    new PointF(526 + dx, 20.5f), new PointF(531 + dx, 26f), new PointF(526 + dx, 31.5f)
                                });
                            }
                        }
                        else if (connect)
                        {
                            using (var pen = new Pen(WithAlpha(ac, 0.98f), 1.9f))
                            {
                                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                                g.DrawLine(pen, 523.5f, 26.3f, 528.2f, 30.8f);
                                g.DrawLine(pen, 528.2f, 30.8f, 535.5f, 22f);
                            }
                        }
                        else
                        {
                            IslandGlyphs.Bell(g, new RectangleF(523, 19, 14, 14), WithAlpha(ac, 0.95f),
                                (float)Math.Sin(now / 900.0) * 5f);
                        }
                        if (_showHold > 0)
                        {
                            double remain = 1 - (now - _showStart) / (double)_showHold;
                            BottomBar(remain, ac);
                        }
                        break;
                    }
                    case Kind.Ai:
                    {
                        DrawAiSlim();
                        break;
                    }
                    case Kind.Device:
                    {
                        DrawDeviceSlim();
                        break;
                    }
                    case Kind.Volume:
                    {
                        int v = Math.Max(0, Math.Min(100, _volAnim.Int));
                        Color ac = CardAccent(Kind.Volume);
                        RedrawTileShell(g, tile, ac);
                        IslandGlyphs.Speaker(g, tile.X + tile.Width / 2f, tile.Y + tile.Height / 2f, v, WithAlpha(ac, 0.97f));
                        TxtNum(g, v + "%", _fBig, c1, new Rectangle(58, 10, 118, 34));
                        Txt(g, "音量", _fSmall, WithAlpha(ac, 0.95f), new Rectangle(184, 7, 90, 14));
                        var bar = new Rectangle(184, 23, 326, 8);
                        using (var b = new SolidBrush(Color.FromArgb(58, 60, 68))) DrawRound(g, b, bar, 4);
                        int fill = Math.Max(2, (int)Math.Round(bar.Width * v / 100.0));
                        using (var b = new SolidBrush(ac))
                            DrawRound(g, b, new Rectangle(bar.X, bar.Y, fill, bar.Height), 4);
                        // 流动高光：低音量时也能看出控件是活的。
                        double ht = (now % 1500) / 1500.0;
                        int hx = bar.X + (int)(ht * Math.Max(1, fill - 16));
                        using (var b = new SolidBrush(Color.FromArgb(54, 255, 255, 255)))
                            DrawRound(g, b, new Rectangle(hx, bar.Y, Math.Min(16, fill), bar.Height), 4);
                        int kx = bar.X + fill;
                        using (var b = new SolidBrush(Color.FromArgb(40, ac)))
                            g.FillEllipse(b, kx - 10, 20, 20, 18);
                        using (var b = new SolidBrush(Color.FromArgb(248, 250, 252, 255)))
                            g.FillEllipse(b, kx - 6, 21, 12, 12);
                        using (var pen = new Pen(Color.FromArgb(180, ac), 1.4f))
                            g.DrawEllipse(pen, kx - 6, 21, 12, 12);
                        break;
                    }
                    case Kind.Media:
                    {
                        var m = _media;
                        if (m == null)
                        {
                            Txt(g, "无媒体会话", _fSmall, c2, new Rectangle(58, 18, 420, 16));
                            break;
                        }
                        Color ac = Mono;
                        // 36px 专辑封面砖：双色柔光 + 均衡器/音符。
                        Color[] cover = AudioHub.CoverColors;
                        using (var path = IslandGlyphs.RRect(new RectangleF(tile.X, tile.Y, tile.Width, tile.Height), 10f))
                        {
                            using (var b = new SolidBrush(Color.FromArgb(34, 36, 44))) g.FillPath(b, path);
                            if (cover != null && cover.Length > 0)
                            {
                                using (var pg = new PathGradientBrush(path))
                                {
                                    pg.CenterPoint = new PointF(tile.X + tile.Width * 0.36f, tile.Y + tile.Height * 0.32f);
                                    pg.CenterColor = Color.FromArgb(150, cover[0]);
                                    pg.SurroundColors = new[] { Color.FromArgb(28, cover.Length > 1 ? cover[1] : cover[0]) };
                                    g.FillPath(pg, path);
                                }
                            }
                            using (var pen = new Pen(Color.FromArgb(64, 255, 255, 255), 1f))
                                g.DrawPath(pen, path);
                        }
                        DrawAlbumGlyph(g, new Rectangle(19, 17, 22, 22), ac, m.Playing);

                        var prev = new Rectangle(452, 14, 24, 24);
                        var play = new Rectangle(480, 10, 32, 32);
                        var next = new Rectangle(516, 14, 24, 24);
                        _mediaPrevRect = MapL(prev);
                        _mediaPlayRect = MapL(play);
                        _mediaNextRect = MapL(next);

                        DrawMediaControl(g, prev, 0, ac, m.CanControl, false, m.Playing, _mediaHot == 1, _mediaPrevPressed);
                        DrawMediaControl(g, play, m.Playing ? 1 : 2, ac, m.CanControl, true, m.Playing, _mediaHot == 2, _mediaPlayPressed);
                        DrawMediaControl(g, next, 3, ac, m.CanControl, false, m.Playing, _mediaHot == 3, _mediaNextPressed);

                        long dur = Math.Max(0, m.DurationMs);
                        long pos = m.PositionMs;
                        if (_mediaScrubbing) pos = (long)(Math.Max(0, Math.Min(1, _mediaScrubPos)) * dur);
                        else if (m.Playing) pos += Math.Max(0, now - _mediaAt);
                        if (dur > 0) pos = Math.Max(0, Math.Min(dur, pos));
                        double pct = dur > 0 ? pos / (double)dur : 0;

                        string artist = (m.Artist ?? "").Length == 0 ? "" : m.Artist + " · ";
                        Txt(g, artist + (m.Playing ? "播放中" : "已暂停"), _fSmall, c2, new Rectangle(58, 6, 232, 14));
                        string timeText = dur > 0 ? FormatMs(pos) + " / " + FormatMs(dur) : "时长未知";
                        Txt(g, timeText, _fSmall, dur > 0 ? c3 : Color.FromArgb(125, 130, 140),
                            new Rectangle(300, 6, 144, 14), new StringFormat { Alignment = StringAlignment.Far });
                        Txt(g, m.Title ?? "", _fBold, c1, new Rectangle(58, 21, 386, 20));

                        var bar = new Rectangle(58, 46, 478, 3);
                        _mediaBarRect = MapL(bar);
                        using (var b = new SolidBrush(Color.FromArgb(74, 78, 90))) DrawRound(g, b, bar, 2);
                        if (dur > 0)
                        {
                            int fill = Math.Max(1, (int)Math.Round(bar.Width * pct));
                            using (var b = new SolidBrush(ac))
                                DrawRound(g, b, new Rectangle(bar.X, bar.Y, fill, bar.Height), 2);
                            int kx = bar.X + fill;
                            if (m.CanSeek)
                            {
                                using (var b = new SolidBrush(Color.FromArgb(44, ac)))
                                    g.FillEllipse(b, kx - 8, 40, 16, 15);
                                using (var b = new SolidBrush(Color.FromArgb(248, 250, 252, 255)))
                                    g.FillEllipse(b, kx - 4, 44, 8, 8);
                                using (var pen = new Pen(Color.FromArgb(170, ac), 1.2f))
                                    g.DrawEllipse(pen, kx - 4, 44, 8, 8);
                            }
                        }
                        else
                        {
                            // 没有时长：用循环光带表示正在播放，不伪造进度。
                            int sw = 72;
                            double tt = (now % 1800) / 1800.0;
                            int xx = bar.X - sw + (int)(tt * (bar.Width + sw));
                            using (var path = RoundPath(bar, 2))
                            {
                                var oldClip = g.Clip.Clone();
                                try
                                {
                                    g.SetClip(path, CombineMode.Intersect);
                                    using (var b = new SolidBrush(Color.FromArgb(140, ac)))
                                        g.FillRectangle(b, xx, bar.Y, sw, bar.Height);
                                }
                                finally { g.Clip = oldClip; oldClip.Dispose(); }
                            }
                        }
                        break;
                    }
                    case Kind.Game:
                    {
                        var gm = _game;
                        Color ac = CardAccent(Kind.Game);
                        RedrawTileShell(g, tile, ac);
                        IslandGlyphs.Gamepad(g, new RectangleF(19, 17, 22, 22), WithAlpha(ac, 0.96f));
                        bool ready = gm != null && gm.FpsReady && gm.Fps >= 0;
                        Txt(g, gm?.Name ?? "游戏", _fSmall, c2, new Rectangle(58, 6, 410, 14));
                        string fpsNum = ready ? gm.Fps.ToString() : "—";
                        TxtNum(g, fpsNum, _fBig, c1, new Rectangle(58, 11, 116, 34));
                        if (ready)
                        {
                            int sx = 58 + (int)(fpsNum.Length * 15.5f) + 6;
                            Txt(g, "FPS", _fSmall, c2, new Rectangle(Math.Min(170, sx), 27, 42, 15));
                        }
                        else
                        {
                            Txt(g, App.IsAdmin ? "帧率待就绪" : "需管理员运行", _fSmall, c2, new Rectangle(170, 27, 160, 15));
                        }
                        // 右侧仪表环：底弧 + 按帧率填充的强调弧（240 FPS 为满圈）+ 中央闪电。
                        float cx = 512f, cy = 26f, rad = 17f;
                        float ratio = ready ? Math.Max(0, Math.Min(1, gm.Fps / 240f)) : 0f;
                        using (var pen = new Pen(Color.FromArgb(44, 255, 255, 255), 3f))
                        {
                            pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                            g.DrawArc(pen, cx - rad, cy - rad, rad * 2, rad * 2, 138f, 264f);
                        }
                        if (ratio > 0.001f)
                        {
                            using (var pen = new Pen(ac, 3f))
                            {
                                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                                g.DrawArc(pen, cx - rad, cy - rad, rad * 2, rad * 2, 138f, Math.Max(5f, 264f * ratio));
                            }
                        }
                        IslandGlyphs.Bolt(g, new RectangleF(cx - 7.5f, cy - 7.5f, 15, 15),
                            ready ? WithAlpha(ac, 0.96f) : Color.FromArgb(100, 255, 255, 255));
                        BottomBar(ratio, ac);
                        break;
                    }
                    case Kind.Launch:
                    {
                        long el = now - _launchStart;
                        double p = Math.Min(1, el / 1000.0);
                        Color ac = CardAccent(Kind.Game);
                        RedrawTileShell(g, tile, ac);
                        IslandGlyphs.Bolt(g, new RectangleF(19, 15, 22, 24), WithAlpha(ac, 0.96f));
                        Txt(g, "引擎已加速", _fSmall, ac, new Rectangle(58, 6, 210, 14));
                        Txt(g, _game?.Name ?? "游戏", _fBold, c1, new Rectangle(58, 21, 214, 20));
                        Txt(g, "调度器已接管 · 资源整理中", _fSmall, c2, new Rectangle(282, 24, 254, 15));
                        BottomBar(p, ac);
                        break;
                    }
                    case Kind.Clean:
                    {
                        bool done = _clean != null && _clean.Done;
                        Color ac = CardAccent(Kind.Clean);
                        long el = now - _cleanStart;
                        double p = done ? 1 : Math.Max(0.06, Math.Min(0.96, el / 1900.0));
                        RedrawTileShell(g, tile, ac);
                        IslandGlyphs.MemoryChip(g, new RectangleF(21, 17, 18, 18), WithAlpha(ac, 0.96f));
                        Txt(g, done ? "清理完成" : "正在清理内存", _fSmall, ac, new Rectangle(58, 6, 230, 14));
                        TxtNum(g, done ? "+" + (_clean?.Mb ?? 0) + " MB" : "清理中", _fBig, c1,
                            new Rectangle(58, 10, 236, 34));
                        Txt(g, done ? (_clean?.Count ?? 0) + " 个进程已整理" : "正在释放后台缓存", _fSmall, c2,
                            new Rectangle(304, 25, 232, 15));
                        BottomBar(p, ac);
                        break;
                    }
                    case Kind.Portal:
                    {
                        // 刘海空间：数量/总量、最新文件名、可拖出提示，横向分栏展示。
                        RefreshPortalView();
                        Color ac = CardAccent(Kind.Portal);
                        RedrawTileShell(g, tile, ac);
                        IslandGlyphs.TrayIn(g, new RectangleF(21, 17, 18, 18), WithAlpha(ac, 0.96f));
                        Txt(g, PortalHub.Count + " 项 · 共 " + FmtBytes(PortalHub.TotalBytes), _fSmall, ac,
                            new Rectangle(58, 6, 260, 14));
                        var first = PortalHub.GetAt(0);
                        if (first == null)
                        {
                            Txt(g, "把文件拖到刘海里暂存", _fBold, c1, new Rectangle(58, 21, 286, 20));
                            Txt(g, "浮岛模式下可拖出使用", _fSmall, c2, new Rectangle(356, 25, 180, 15),
                                new StringFormat { Alignment = StringAlignment.Far });
                        }
                        else
                        {
                            Txt(g, first.Name, _fBold, c1, new Rectangle(58, 21, 286, 20));
                            Txt(g, "浮岛模式下可拖出使用", _fSmall, c2, new Rectangle(356, 25, 180, 15),
                                new StringFormat { Alignment = StringAlignment.Far });
                        }
                        break;
                    }
                    default:
                    {
                        // 性能监视：图标砖内三根迷你负载柱 + 三列大数字（CPU/GPU/RAM）与底部负载条。
                        var p = _perf;
                        Color ac = CardAccent(Kind.Perf);
                        RedrawTileShell(g, tile, ac);
                        int[] mini = p == null ? new[] { 0, 0, 0 } : new[] { p.Cpu, p.Gpu, p.Ram };
                        for (int i = 0; i < 3; i++)
                        {
                            int vv = Math.Max(0, Math.Min(100, mini[i]));
                            int bh = 5 + (int)Math.Round(15 * vv / 100.0);
                            using (var b = new SolidBrush(WithAlpha(ac, 0.92f)))
                                DrawRound(g, b, new Rectangle(20 + i * 7, 36 - bh, 5, bh), 2);
                        }
                        if (p == null)
                        {
                            Txt(g, "采集未就绪", _fSmall, c2, new Rectangle(58, 18, 420, 16));
                            break;
                        }
                        int[] vals = { p.Cpu, p.Gpu, p.Ram };
                        string[] labs = { "CPU", "GPU", "RAM" };
                        int[] xs = { 58, 230, 402 };
                        for (int i = 0; i < 3; i++)
                        {
                            int vv = vals[i];
                            Txt(g, labs[i], _fSmall, c2, new Rectangle(xs[i], 5, 120, 14));
                            TxtNum(g, vv < 0 ? "—" : vv + "%", _fBig, c1, new Rectangle(xs[i], 10, 142, 34));
                            var bar = new Rectangle(xs[i], 46, 136, 3);
                            using (var b = new SolidBrush(Color.FromArgb(38, 42, 50))) DrawRound(g, b, bar, 2);
                            if (vv >= 0)
                            {
                                int fw = Math.Max(2, (int)Math.Round(bar.Width * Math.Min(100, vv) / 100.0));
                                using (var b = new SolidBrush(ac)) DrawRound(g, b, new Rectangle(bar.X, bar.Y, fw, bar.Height), 2);
                            }
                            if (i < 2)
                            {
                                using (var pen = new Pen(Color.FromArgb(28, 255, 255, 255), 1f))
                                    g.DrawLine(pen, xs[i] + 155, 9, xs[i] + 155, 37);
                            }
                        }
                        break;
                    }
                }
            }
            finally { g.Restore(ts); }
        }

private void DrawNotify(Graphics g, Rectangle r)
        {
            if (_notify == null) return;
            long now = Environment.TickCount64;
            long age = Math.Max(0, now - _notifyAt);
            bool phone = _notify.Phone || PhoneNotifyHub.IsBridgeName(_notify.App, _notify.Brand);
            bool connect = _notify.PhoneConnect;
            var accent = phone ? PhoneAccent(_notify.Brand) : Mono;

            // 厂商通知的到达节奏：图标先弹进来，标题随后上浮，正文最后接上。
            // 前景快照例外：静态快照必须直接画稳定态，否则展开首帧会是一条空材质。
            float iconT = _foregroundSnapshot ? 1f : EaseOutBack(Math.Min(1f, age / 560f));
            float titleT = _foregroundSnapshot ? 1f : EaseOutCubic(Math.Min(1f, age / 430f));
            float bodyT = _foregroundSnapshot ? 1f : EaseOutCubic(Math.Min(1f, (age - 55) / 470f));
            float textA = Math.Max(0f, Math.Min(1f, titleT));
            float bodyA = Math.Max(0f, Math.Min(1f, bodyT));
            float scale = 0.70f + 0.30f * iconT;

            // 手机互联卡在左上压一层很淡的品牌色雾，既保留玻璃材质，
            // 又能让 OPPO 绿 / 华为红 / 小米橙在第一时间区分出来。
            if (phone)
            {
                using (var b = new LinearGradientBrush(
                    new Rectangle(0, 0, r.Width, Math.Min(r.Height, 66)),
                    Color.FromArgb(connect ? 26 : 14, accent),
                    Color.FromArgb(0, accent),
                    LinearGradientMode.Horizontal))
                using (var path = RoundPath(new Rectangle(0, 0, r.Width, r.Height), CardRadius()))
                {
                    g.FillPath(b, path);
                }
            }

            var badge = new Rectangle(10, 12, 34, 34);
            var badgeC = new PointF(badge.X + badge.Width / 2f, badge.Y + badge.Height / 2f);
            var oldT = g.Save();
            g.TranslateTransform(badgeC.X, badgeC.Y);
            g.ScaleTransform(scale, scale);
            g.TranslateTransform(-badgeC.X, -badgeC.Y);
            using (var b = new SolidBrush(Color.FromArgb(20, accent)))
                DrawRound(g, b, new Rectangle(badge.X - 5, badge.Y - 5, badge.Width + 10, badge.Height + 10), 13);
            using (var b = new SolidBrush(Color.FromArgb(34, 255, 255, 255)))
                DrawRound(g, b, badge, 11);
            using (var pen = new Pen(Color.FromArgb(72, accent), 1f))
                DrawRound(g, pen, badge, 11);
            using (var pen = new Pen(Color.FromArgb(34, 255, 255, 255), 1f))
                DrawRound(g, pen, new Rectangle(badge.X + 1, badge.Y + 1, badge.Width - 2, badge.Height - 2), 10);
            if (phone)
                DrawPhoneGlyph(g, badge, accent, connect, iconT);
            else
                Txt(g, Inits(_notify.App), _fBold, Color.FromArgb(240, accent), badge,
                    new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            g.Restore(oldT);

            // 到达时从图标外扩一圈，随后由停留倒计时弧接管外围。
            if (!_foregroundSnapshot && age < 560)
            {
                float u = age / 560f;
                float rr = 18 + 22 * u;
                int a = (int)(58 * (1 - u));
                if (a > 0)
                    using (var pen = new Pen(Color.FromArgb(a, accent), 1.6f))
                        g.DrawEllipse(pen, badgeC.X - rr, badgeC.Y - rr, rr * 2, rr * 2);
            }

            var c1 = Color.FromArgb(240, 240, 245);
            var c2 = Color.FromArgb(160, 165, 175);
            int textX = 50, hintW = 66, textW = Math.Max(1, r.Width - textX - 14 - hintW - 14);
            int slideX = (int)((1 - titleT) * 9);
            int slideY = (int)((1 - titleT) * 7);
            string appLine = _notify.App + (_notifyOldCount > 0 ? " · 另有 " + _notifyOldCount + " 条消息" : "");
            bool phoneStartup = phone && !connect
                && ((_notify.Title ?? "").Contains("启动") || (_notify.Body ?? "").Contains("进程"));
            if (phone)
                appLine = (string.IsNullOrWhiteSpace(_notify.Brand) ? _notify.App : _notify.Brand)
                    + (connect ? " · 互联已就绪" : phoneStartup ? " · 互联已启动" : (_notify.Title ?? "").Contains("已断开") ? " · 互联已断开" : " · 手机消息")
                    + (_notifyOldCount > 0 ? " · 另有 " + _notifyOldCount + " 条" : "");
            string title = connect ? "手机已连接" : _notify.Title;
            string body = _notify.Body;
            if (connect && string.IsNullOrWhiteSpace(body))
                body = "互联通道已建立，通知与文件可以继续同步。";

            Txt(g, appLine, _fSmall, WithAlpha(c2, textA), new Rectangle(textX + slideX, 9 + slideY, textW, 17));
            Txt(g, title, _fBold, WithAlpha(c1, textA), new Rectangle(textX + slideX, 26 + slideY, textW, 20));
            Txt(g, body, _fNormal, WithAlpha(Color.FromArgb(205, 210, 218), bodyA),
                new Rectangle(textX + slideX, 48 + (int)((1 - bodyA) * 10), textW, 38), _sfWrap);

            if (_notify.Hwnd != IntPtr.Zero)
            {
                int dx = (int)(3 * Math.Abs(Math.Sin(now / 420.0)));
                Txt(g, "点击跳转 ›", _fSmall, WithAlpha(accent, textA),
                    new Rectangle(r.Width - 12 - hintW + dx, 9, hintW, 17),
                    new StringFormat { Alignment = StringAlignment.Far });
            }

            // 手机握手卡：在图标下沿补一个“链路已通”的小勾，和厂商连接弹窗的首帧语义一致。
            if (connect && (_foregroundSnapshot || age > 120))
            {
                float ct = _foregroundSnapshot ? 1f : EaseOutBack(Math.Min(1f, (age - 120) / 360f));
                var cb = new Rectangle(badge.Right - 5, badge.Bottom - 5, 12, 12);
                using (var b = new SolidBrush(Color.FromArgb((int)(180 * Math.Min(1f, ct)), accent)))
                    g.FillEllipse(b, cb);
                using (var pen = new Pen(Color.FromArgb((int)(230 * Math.Min(1f, ct)), 246, 250, 255), 1.2f))
                {
                    g.DrawLine(pen, cb.X + 2, cb.Y + 6, cb.X + 5, cb.Y + 9);
                    g.DrawLine(pen, cb.X + 5, cb.Y + 9, cb.X + 10, cb.Y + 3);
                }
            }

            // 一条很薄的到达扫光，不改变材质，只给“新消息”一个方向感。
            if (!_foregroundSnapshot && age < 620)
            {
                float sp = age / 620f;
                float sx = r.X - 60 + (r.Width + 120) * sp;
                using (var path = RoundPath(new Rectangle(r.X, r.Y, r.Width, r.Height), 22))
                using (var b = new SolidBrush(Color.FromArgb((int)(22 * (1 - sp)), 255, 255, 255)))
                {
                    var state = g.Save();
                    g.SetClip(path);
                    for (int i = 0; i < 3; i++)
                        g.FillRectangle(b, sx - i * 9, r.Y, 3, r.Height);
                    g.Restore(state);
                }
            }

            // ui179：移除外圈 40px 的倒计时弧——它套在圆角方图标外面像一圈断掉的
            // 怪环；停留倒计时只由底部细进度条表达。
            if (_showHold > 0)
            {
                double remain = 1 - (now - _showStart) / (double)_showHold;
                remain = Math.Max(0, Math.Min(1, remain));
                var track = new Rectangle(14, r.Height - 6, r.Width - 28, 3);
                using (var b = new SolidBrush(Color.FromArgb(38, 38, 44))) DrawRound(g, b, track, 2);
                using (var b = new SolidBrush(accent))
                    DrawRound(g, b, new Rectangle(track.X, track.Y, Math.Max(1, (int)(track.Width * remain)), track.Height), 2);
            }
        }

        private static float EaseOutCubic(float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return 1f - (float)Math.Pow(1f - t, 3);
        }

        private static float EaseOutBack(float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            const float c1 = 1.70158f;
            return 1f + (c1 + 1f) * (float)Math.Pow(t - 1f, 3) + c1 * (float)Math.Pow(t - 1f, 2);
        }

        private static Color WithAlpha(Color c, float a)
        {
            a = Math.Max(0f, Math.Min(1f, a));
            return Color.FromArgb((int)(c.A * a), c.R, c.G, c.B);
        }

        private Color PhoneAccent(string brand)
        {
            string s = (brand ?? "").ToLowerInvariant();
            if (s.Contains("oppo")) return Color.FromArgb(116, 207, 158);
            if (s.Contains("华为")) return Color.FromArgb(232, 112, 105);
            if (s.Contains("荣耀")) return Color.FromArgb(112, 170, 255);
            if (s.Contains("小米")) return Color.FromArgb(244, 154, 76);
            if (s.Contains("vivo")) return Color.FromArgb(100, 157, 255);
            if (s.Contains("三星")) return Color.FromArgb(110, 168, 255);
            return Color.FromArgb(116, 178, 255);
        }

        private void DrawPhoneMini(Graphics g, Rectangle box, Color accent)
        {
            var body = new Rectangle(box.X + 5, box.Y + 2, 8, 16);
            using (var pen = new Pen(Color.FromArgb(190, accent), 1f))
                DrawRound(g, pen, body, 3);
            using (var b = new SolidBrush(Color.FromArgb(38, accent)))
                DrawRound(g, b, new Rectangle(body.X + 2, body.Y + 3, body.Width - 4, body.Height - 6), 2);
            using (var b = new SolidBrush(Color.FromArgb(160, accent)))
            {
                g.FillEllipse(b, body.X + 3, body.Y + 1, 2, 2);
                g.FillEllipse(b, body.X + 3, body.Bottom - 2, 2, 2);
            }
            using (var pen = new Pen(Color.FromArgb(45, accent), 1f))
                g.DrawArc(pen, body.Right - 3, body.Y + 5, 9, 9, -55, 110);
        }

        private void DrawPhoneGlyph(Graphics g, Rectangle box, Color accent, bool connect, float t)
        {
            // 手机本体：圆角机身 + 屏幕 + 底部 Home 线；连接态在右侧补两道外扩信号弧。
            var body = new Rectangle(box.X + 10, box.Y + 7, 12, 22);
            using (var pen = new Pen(Color.FromArgb(210, accent), 1.15f))
                DrawRound(g, pen, body, 4);
            using (var b = new SolidBrush(Color.FromArgb(42, accent)))
                DrawRound(g, b, new Rectangle(body.X + 2, body.Y + 3, body.Width - 4, body.Height - 7), 2);
            using (var b = new SolidBrush(Color.FromArgb(210, accent)))
            {
                g.FillEllipse(b, body.X + body.Width / 2 - 1, body.Y + 1, 2, 2);
                g.FillEllipse(b, body.X + body.Width / 2 - 2, body.Bottom - 3, 4, 2);
            }
            float pulse = 0.35f + 0.65f * Math.Max(0f, Math.Min(1f, t));
            for (int i = 0; i < 2; i++)
            {
                float rr = 5 + i * 4 + pulse * 2;
                int a = (int)((connect ? 120 : 62) * (1 - i * 0.42f) * pulse);
                using (var pen = new Pen(Color.FromArgb(a, accent), 1f))
                    g.DrawArc(pen, body.Right - rr + 4, body.Y + body.Height / 2 - rr, rr * 2, rr * 2, -58, 116);
            }
            if (connect)
            {
                using (var b = new SolidBrush(Color.FromArgb(120, accent)))
                    g.FillEllipse(b, body.X - 7, body.Y + 7, 3, 3);
                using (var b = new SolidBrush(Color.FromArgb(90, accent)))
                    g.FillEllipse(b, body.X - 9, body.Y + 14, 2, 2);
            }
        }


        // ui183：导出进度卡的预计剩余时间短文案（0 不显示；<60 秒显示秒，否则 m:ss）。
        private static string FmtEta(int sec)
        {
            if (sec <= 0) return "";
            if (sec < 60) return sec + " 秒";
            int m = sec / 60, s = sec % 60;
            if (m >= 60) { int hh = m / 60; m %= 60; return hh + " 小时 " + m + " 分"; }
            return m + ":" + s.ToString("00");
        }

        private void DrawDevice(Graphics g, Rectangle r)
        {
            var d = _device;
            if (d == null) { DrawIdle(g, r); return; }
            long now = Environment.TickCount64;
            bool compact = r.Height < 96;
            bool staticSnap = _foregroundSnapshot;
            Color ac = DeviceGlyphs.Accent(d);
            var c1 = d.Connected ? Color.FromArgb(243, 245, 250) : Color.FromArgb(192, 198, 210);
            var c2 = Color.FromArgb(190, 197, 210);

            // ui197：独立白瓷图标不再需要内边距，放大到 80px（约 2/3 卡高，去掉彩色底砖后仍要一眼抓眼），
            // 文字列起点随图标右边 10px 对齐；副卡（高度 <96）按行高自适应。
            int tileS = compact ? Math.Max(38, Math.Min(48, r.Height - 8)) : 76;
            int tileX = compact ? 5 : 6;
            int tileY = compact ? Math.Max(2, (r.Height - tileS) / 2) : Math.Max(8, (r.Height - tileS) / 2);
            var tile = new Rectangle(tileX, tileY, tileS, tileS);
            DeviceGlyphs.DrawTile(g, tile, d, now, staticSnap);
            if (r.Width < 180)
            {
                // 宽度还没长开时只保留图标，避免文字挤成半截。
                return;
            }

            int tx = tile.Right + (compact ? 6 : 9);
            int topY = compact ? 7 : 16;
            string tr = (d.Transport ?? "").Trim();
            string eyebrow;
            if (d.Aggregate) eyebrow = "多设备 · 批量接入";
            else eyebrow = (tr.Length > 0 ? tr + " · " : "") + DeviceGlyphs.CategoryLabel(d);
            if (d.Test) eyebrow = "测试事件 · " + eyebrow;
            Txt(g, eyebrow, _fSmall, WithAlpha(ac, d.Connected ? 0.95f : 0.72f),
                new Rectangle(tx, topY, Math.Max(40, r.Width - tx - 44), 16));

            string title = d.Aggregate ? (d.Count + " 台设备已连接") : (d.Name ?? "设备");
            Txt(g, title, _fBold, c1, new Rectangle(tx, topY + 17, Math.Max(40, r.Width - tx - 44), 24));

            string detail;
            if (d.Aggregate)
                detail = d.Names != null && d.Names.Count > 0 ? string.Join(" · ", d.Names.ToArray()) : (d.Detail ?? "");
            else
                detail = (d.Detail ?? "").Trim();
            if (detail.Length == 0) detail = d.Connected ? "设备已就绪" : "连接已断开";

            bool hasBat = d.Battery >= 0 && d.Battery <= 100 && d.Connected && !d.Aggregate;
            Color batCol = d.Battery <= 15 ? Color.FromArgb(255, 150, 126) : (d.Battery <= 35 ? Color.FromArgb(255, 200, 112) : ac);
            int detailW = hasBat ? Math.Max(50, r.Width - tx - 112) : Math.Max(40, r.Width - tx - 20);
            Txt(g, detail, _fSmall, c2, new Rectangle(tx, topY + 43, detailW, 17));
            if (hasBat)
            {
                Txt(g, "电量 " + d.Battery + "%", _fBold, batCol,
                    new Rectangle(r.Width - 104, topY + 43, 88, 17),
                    new StringFormat { Alignment = StringAlignment.Far });
            }

            int barY = compact ? r.Height - 8 : r.Height - 21;
            var bar = new Rectangle(tx, barY, Math.Max(30, r.Width - tx - 20), compact ? 3 : 4);
            if (hasBat)
            {
                double bp = staticSnap ? 1 : Math.Max(0, Math.Min(1, (now - _deviceAt) / 520.0));
                bp = 1 - Math.Pow(1 - bp, 3);
                using (var tb = new SolidBrush(Color.FromArgb(44, 46, 58))) DrawRound(g, tb, bar, 2);
                int fill = Math.Max(2, (int)Math.Round(bar.Width * (d.Battery / 100.0) * bp));
                using (var fb = new SolidBrush(batCol))
                    DrawRound(g, fb, new Rectangle(bar.X, bar.Y, Math.Min(bar.Width, fill), bar.Height), 2);
            }
            else if (!staticSnap)
            {
                // 无电量读数时不显示数字；仅在连接/断开动效的 0.98s 内用细条表达“建立连接”一次。
                double ep = Math.Max(0, Math.Min(1, (now - _deviceAt) / (d.Connected ? 980.0 : 240.0)));
                if (ep < 1.0)
                {
                    using (var tb = new SolidBrush(Color.FromArgb(34, 46, 50, 62))) DrawRound(g, tb, bar, 2);
                    using (var fb = new SolidBrush(WithAlpha(ac, 0.9f)))
                        DrawRound(g, fb, new Rectangle(bar.X, bar.Y, Math.Max(2, (int)Math.Round(bar.Width * ep)), bar.Height), 2);
                }
            }

            // 右上角动作钮（打开对应系统设置页）
            var go = new Rectangle(r.Width - 38, topY, 24, 24);
            using (var b = new SolidBrush(Color.FromArgb(d.Connected ? 30 : 16, ac))) DrawRound(g, b, go, 12);
            using (var pen = new Pen(Color.FromArgb(d.Connected ? 120 : 64, ac), 1.1f)) DrawRound(g, pen, go, 12);
            using (var pen = new Pen(Color.FromArgb(d.Connected ? 232 : 140, d.Connected ? ac : Color.FromArgb(160, 168, 182)), 1.7f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                if (d.Connected)
                {
                    g.DrawLines(pen, new[]
                    {
                        new PointF(go.X + 9.6f, go.Y + 7.6f),
                        new PointF(go.X + 14.6f, go.Y + 12.2f),
                        new PointF(go.X + 9.6f, go.Y + 16.8f)
                    });
                }
                else
                {
                    g.DrawLine(pen, go.X + 8.0f, go.Y + 12.2f, go.X + 16.0f, go.Y + 12.2f);
                }
            }
        }

        private void DrawAi(Graphics g, Rectangle r, bool includeStatus = true)
        {
            var ai = _ai;
            string app = string.IsNullOrWhiteSpace(ai?.App) ? "AI" : ai.App;
            var accent = Mono;
            long now = Environment.TickCount64;
            bool compact = r.Height < 96;
            bool working = ai != null && ai.Working;
            bool done = ai != null && ai.Done;
            bool failed = ai != null && ai.Failed;
            // ui183：导出进度模式（Mode="export"）——同一张浮窗，换成导出的措辞与第三行信息。
            bool export = ai != null && ai.IsExport;
            string media = ai == null ? "" : (ai.Media ?? "").Trim();
            string detail = ai == null ? "" : (ai.Detail ?? "").Trim();
            // 宽度还没长开时只留一个居中的 App 图标，避免窄胶囊里文字被硬裁成半截。
            if (compact && r.Width < 170)
            {
                int s = Math.Max(22, Math.Min(32, r.Height - 8));
                var st = new Rectangle((r.Width - s) / 2, (r.Height - s) / 2, s, s);
                using (var b = new SolidBrush(Color.FromArgb(34, 255, 255, 255)))
                    DrawRound(g, b, st, 8);
                if (ai?.Icon != null)
                {
                    int ip = 3;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(ai.Icon, new Rectangle(st.X + ip, st.Y + ip, st.Width - ip * 2, st.Height - ip * 2));
                }
                else
                {
                    Txt(g, Inits(app), _fBold, accent, st, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
                }
                if (working && includeStatus)
                    DrawSpinner(g, new Rectangle(r.Width - 20, 5, 13, 13), 1.2f, accent, true);
                return;
            }
            // 宽度从 180→250 的过程中平滑长大，避免打开动画里内容突然换档。
            float wf = Math.Max(0, Math.Min(1, (r.Width - 180) / 70f));
            wf = wf * wf * (3 - 2 * wf);

            int iconS = compact ? 32 + (int)Math.Round(10 * wf) : 40;
            int iconX = compact ? 8 + (int)Math.Round(4 * wf) : 14;
            int iconY = compact ? (r.Height - iconS) / 2 : 10;
            var tile = new Rectangle(iconX, iconY, iconS, iconS);
            using (var b = new SolidBrush(Color.FromArgb(34, 255, 255, 255)))
                DrawRound(g, b, tile, compact ? 9 + (int)Math.Round(2 * wf) : 14);
            if (ai?.Icon != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                int pad = compact ? 4 + (int)Math.Round(wf) : 6;
                g.DrawImage(ai.Icon, new Rectangle(tile.X + pad, tile.Y + pad, tile.Width - pad * 2, tile.Height - pad * 2));
            }
            else
            {
                Txt(g, Inits(app), _fBold, accent, new Rectangle(tile.X, tile.Y + (compact ? 6 : 9), tile.Width, compact ? 22 : 30),
                    new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            }

            // 右侧状态区：工作时转圈，完成时打勾，待命时呼吸点。全部是单色线稿。
            int badgeS = compact ? 24 : 30;
            var status = new Rectangle(r.Width - badgeS - (compact ? 12 : 16),
                compact ? (r.Height - badgeS) / 2 : 10, badgeS, badgeS);
            if (includeStatus)
            {
                if (done) DrawCheckBadge(g, status, accent, false,
                    _aiStaticBuild || _foregroundSnapshot ? 1f : (float)Math.Max(0, Math.Min(1, (now - _aiStart) / 280.0)));
                else if (failed) IslandGlyphs.CrossBadge(g, status, accent, false,
                    _aiStaticBuild || _foregroundSnapshot ? 1f : (float)Math.Max(0, Math.Min(1, (now - _aiStart) / 280.0)));
                else DrawSpinner(g, status, compact ? 1.4f : 1.8f, accent, working);
            }

            int tx = tile.Right + (compact ? 8 : 10);
            int tw = Math.Max(24, status.Left - tx - 8);
            var c1 = Color.FromArgb(243, 245, 250);
            var c2 = Color.FromArgb(194, 200, 212);
            string line1;
            bool live = ai != null && ai.IsLive;
            if (export)
                line1 = app + (working ? (" 正在导出" + media) : (done ? " 导出完成" : (failed ? " 导出未完成" : (ai != null && ai.Foreground ? " 正在使用" : " 已连接"))));
            else if (live)
            {
                if (working)
                {
                    string pt = "正在思考";
                    switch ((ai?.Phase ?? "").Trim().ToLowerInvariant())
                    {
                        case "search": pt = "正在搜索"; break;
                        case "read": pt = "正在阅读"; break;
                        case "analyze": pt = "正在分析"; break;
                        case "generate": pt = "正在生成"; break;
                        case "execute": pt = "正在执行"; break;
                        case "work": pt = "正在推进"; break;
                    }
                    line1 = app + " " + pt;
                }
                else line1 = app + (done ? " 已完成" : (failed ? " 未完成" : (ai != null && ai.Foreground ? " 正在使用" : " 已连接")));
            }
            else
                line1 = app + (working ? " 正在工作" : (done ? " 已完成" : (failed ? " 未完成" : (ai != null && ai.Foreground ? " 正在使用" : " 已连接"))));
            Txt(g, line1, _fBold, c1, new Rectangle(tx, compact ? 5 : 7, tw, 20));

            string step = LiveStepText(ai, Environment.TickCount64);
            string line2;
            if (export)
            {
                if (working)
                    line2 = !string.IsNullOrWhiteSpace(ai.Task) ? ai.Task
                        : (step.Length > 0 ? step
                        : (detail.Length > 0 ? detail
                        : ("正在导出" + (media.Length > 0 ? media : "…"))));
                else if (done)
                    line2 = !string.IsNullOrWhiteSpace(ai.Task) ? ai.Task
                        : ("已导出" + (media.Length > 0 ? media : ""));
                else if (failed)
                    line2 = !string.IsNullOrWhiteSpace(ai.Task) ? ai.Task : (detail.Length > 0 ? detail : "导出未完成");
                else line2 = (ai != null && ai.Foreground) ? "前台使用中" : "可以开始导出";
            }
            else if (live)
            {
                if (working) line2 = !string.IsNullOrWhiteSpace(ai.Task) ? ai.Task : (step.Length > 0 ? step : "正在思考中");
                else if (done) line2 = "任务已完成" + FinalElapsedSuffix(ai);
                else if (failed) line2 = "任务未完成";
                else line2 = (ai != null && ai.Foreground) ? "前台使用中" : "随时可以开始对话";
            }
            else if (working)
                line2 = string.IsNullOrWhiteSpace(ai.Task) ? (string.IsNullOrWhiteSpace(step) ? "正在处理任务" : step) : ai.Task;
            else if (done)
            {
                int taskN = ai.Tasks == null ? 0 : ai.Tasks.Count;
                line2 = taskN > 0 ? ("已完成 " + taskN + " 项工作") : "任务已完成";
            }
            else if (failed)
            {
                line2 = string.IsNullOrWhiteSpace(ai.Task) ? "任务未完成" : ai.Task;
            }
            else line2 = (ai != null && ai.Foreground) ? "前台使用中" : "随时可以开始对话";
            Txt(g, line2, _fSmall, c2, new Rectangle(tx, compact ? 25 : 28, tw, 16));

            int doneTasks = 0;
            if (ai != null && ai.Tasks != null)
                for (int i = 0; i < ai.Tasks.Count; i++) if (ai.Tasks[i].Done) doneTasks++;
            int totalTasks = ai?.Tasks?.Count ?? 0;
            int progress = ai?.Progress ?? -1;
            if (progress < 0 && totalTasks > 0) progress = (int)Math.Round(doneTasks * 100.0 / totalTasks);
            // 导出完成但发送方没给百分比时，进度条直接走满，避免“完成却没进度条”。
            if (export && done && progress < 0) progress = 100;
            // 进度条与百分比共用同一个数值动画；第一帧从 0 起步会让“已完成”
            // 看起来倒退，所以静态快照/首帧直接用稳定目标。
            int shownProgress = progress;
            if (progress >= 0 && !_aiStaticBuild && !_foregroundSnapshot)
                shownProgress = Math.Max(0, Math.Min(100, _aiProgAnim.Int));

            if (!compact || (r.Width >= 255 && r.Height >= 70))
            {
                string line3;
                if (export)
                {
                    if (working)
                    {
                        string p = progress >= 0 ? (shownProgress + "%") : "导出中";
                        string tail = (ai != null && ai.EtaSec > 0) ? ("剩余 " + FmtEta(ai.EtaSec))
                            : (step.Length > 0 ? step : detail);
                        line3 = tail.Length > 0 ? (p + " · " + tail) : p;
                    }
                    else if (done)
                    {
                        string head = detail.Length > 0 ? detail : ("已导出" + (media.Length > 0 ? media : ""));
                        // 完成态文案直接用目标值 100%，不让进度条缓动的中间值（如 99%）出现在“导出完成”上。
                        line3 = head + (progress >= 0 ? " · " + progress + "%" : "");
                    }
                    else if (failed)
                    {
                        line3 = step.Length > 0 ? step : (detail.Length > 0 ? detail : "导出未完成，请到应用内查看");
                    }
                    else line3 = (ai != null && ai.Foreground) ? "正在使用" : "可以开始导出";
                }
                else if (live)
                {
                    if (working)
                    {
                        string p = progress >= 0 ? (shownProgress + "%") : (totalTasks > 0 ? (doneTasks + "/" + totalTasks) : "");
                        string head = step.Length > 0 ? step : (ai != null && ai.StepIndex > 0 ? ("第 " + ai.StepIndex + " 步") : "正在推进");
                        line3 = p.Length > 0 ? (head + " · " + p) : head;
                    }
                    else if (done) line3 = (ai != null && ai.StepTotal > 0 ? ("共 " + ai.StepTotal + " 步") : "已完成") + (progress >= 0 ? " · " + progress + "%" : "");
                    else if (failed) line3 = "任务未完成";
                    else line3 = (ai != null && ai.Foreground) ? "离开 AI 前台后自动收起" : "已连接，随时可以开始对话";
                }
                else if (working)
                {
                    string p = progress >= 0 ? (shownProgress + "%") : (totalTasks > 0 ? (doneTasks + "/" + totalTasks) : "进行中");
                    line3 = (ai != null && ai.StepIndex > 0 ? ("第 " + ai.StepIndex + " 步") : "正在推进") + " · " + p;
                }
                else if (done)
                {
                    line3 = (ai != null && ai.StepTotal > 0 ? ("共 " + ai.StepTotal + " 步") : "全部步骤完成") +
                        (progress >= 0 ? " · " + shownProgress + "%" : "");
                }
                else if (failed)
                {
                    line3 = string.IsNullOrWhiteSpace(step) ? "任务未完成" : step;
                }
                else line3 = (ai != null && ai.Foreground) ? "离开 AI 前台后自动收起" : "已连接，随时可以开始对话";
                Txt(g, line3, compact ? _fSmall : _fSmall, Color.FromArgb(196, 202, 212),
                    new Rectangle(tx, compact ? 42 : 46, tw, 16));
            }

            if ((done || failed) && !compact && ai.Tasks != null && ai.Tasks.Count > 0)
            {
                // 两列小任务行，最多显示 4 项；总高 108px，避免被顶部常驻窗口截断。
                int rows = Math.Min(4, ai.Tasks.Count);
                int colW = (r.Width - 44) / 2;
                for (int i = 0; i < rows; i++)
                {
                    var t = ai.Tasks[i];
                    int col = i % 2, row = i / 2;
                    int x = 18 + col * (colW + 8);
                    int ry = 63 + row * 18;
                    var dot = new Rectangle(x, ry + 2, 10, 10);
                    if (t.Done) DrawCheckBadge(g, dot, accent, true);
                    else
                    {
                        using (var b = new SolidBrush(Color.FromArgb(30, 238, 242, 248)))
                            DrawRound(g, b, dot, 5);
                        using (var b = new SolidBrush(Color.FromArgb(170, accent)))
                            g.FillEllipse(b, dot.X + 3, dot.Y + 3, 4, 4);
                    }
                    string nm = t.Name;
                    if (!string.IsNullOrEmpty(t.Step)) nm += " · " + t.Step;
                    Txt(g, nm, _fSmall, t.Done ? c1 : c2, new Rectangle(x + 14, ry, colW - 14, 16));
                }
                int more = ai.Tasks.Count - rows;
                if (more > 0)
                    Txt(g, "+" + more, _fSmall, c2, new Rectangle(r.Width - 38, 63, 26, 16),
                        new StringFormat { Alignment = StringAlignment.Far });
            }

            if (progress >= 0 && (working || done || failed))
            {
                // ui201：刘海展开与常驻展开 1:1，AI 卡也走统一的底部进度轨，
            // 不再按刘海模式切换到 67px 的旧宽条位置。
            var bar = new Rectangle(18, r.Height - 9, Math.Max(40, r.Width - 36), 3);
            using (var b = new SolidBrush(Color.FromArgb(34, 36, 42))) DrawRound(g, b, bar, 2);
                int fill = Math.Max(1, (int)(bar.Width * Math.Max(0, Math.Min(100, shownProgress)) / 100.0));
                using (var b = new SolidBrush(accent))
                    DrawRound(g, b, new Rectangle(bar.X, bar.Y, Math.Min(bar.Width, fill), bar.Height), 2);
            }
            else if (_showHold > 0)
            {
                double remain = 1 - (now - _showStart) / (double)_showHold;
                remain = Math.Max(0, Math.Min(1, remain));
                var track = new Rectangle(16, r.Height - 6, r.Width - 32, 3);
                using (var b = new SolidBrush(Color.FromArgb(34, 36, 42))) DrawRound(g, b, track, 2);
                using (var b = new SolidBrush(accent))
                    DrawRound(g, b, new Rectangle(track.X, track.Y, Math.Max(1, (int)(track.Width * remain)), track.Height), 2);
            }
        }

        private static void DrawSpinner(Graphics g, Rectangle r, float width, Color c, bool spinning)
        {
            // ui179：交给统一矢量图标系统（渐细拖尾环 / 呼吸四角星）。
            IslandGlyphs.Spinner(g, r, width, c, spinning);
        }

        private static void DrawCheckBadge(Graphics g, Rectangle r, Color c, bool small = false, float draw = 1f)
        {
            IslandGlyphs.CheckBadge(g, r, c, small, draw);
        }

        private void DrawVolume(Graphics g, Rectangle r)
        {
            var accent = Mono;
            int v = Math.Max(0, Math.Min(100, _volAnim.Int));
            Txt(g, "音量", _fSmall, Color.FromArgb(200, 205, 215), new Rectangle(24, 4, 90, 16));
            // 20pt 字体的真实行高约 36px；旧的 34px 文本框会把 100% 顶部裁掉。
            TxtNum(g, v + "%", _fBig, Color.White, new Rectangle(20, 21, 92, 37));
            // 扬声器必须让开百分号：20pt 的“100%”最宽约 86px，扬声器左缘
            // 从 124 起才不会和 % 的最后一笔压在一起。
            DrawSpeaker(g, 124, 40, v, accent);
            var bar = new Rectangle(152, 33, Math.Max(60, r.Width - 184), 8);
            using (var b = new SolidBrush(Color.FromArgb(60, 60, 66))) DrawRound(g, b, bar, 4);
            int fill = Math.Max(1, (int)(bar.Width * v / 100.0));
            using (var b = new SolidBrush(accent)) DrawRound(g, b, new Rectangle(bar.X, bar.Y, fill, bar.Height), 4);
            // 流动高光
            double t = (Environment.TickCount64 % 1600) / 1600.0;
            int hx = bar.X + (int)(t * Math.Max(1, fill - 10));
            using (var b = new SolidBrush(Color.FromArgb(70, 255, 255, 255)))
                DrawRound(g, b, new Rectangle(hx, bar.Y, Math.Min(10, fill), bar.Height), 4);
        }

        private void DrawSpeaker(Graphics g, float cx, float cy, int v, Color c)
        {
            // ui179：实心圆角喇叭 + 随音量分层、带呼吸相位的两道声波。
            IslandGlyphs.Speaker(g, cx, cy, v, c);
        }


        private void DrawMedia(Graphics g, Rectangle r)
        {
            var m = _media;
            var accent = Mono;
            var c1 = Color.FromArgb(240, 240, 245);
            var c2 = Color.FromArgb(150, 155, 165);
            if (m == null) { Txt(g, "无媒体会话", _fNormal, c2, new Rectangle(20, 40, r.Width - 40, 20)); return; }

            // ui179 专辑块：深色圆角底 + 取自专辑封面的双色柔光，内嵌均衡器/音符图标
            var tile = new Rectangle(14, 14, 44, 44);
            Color[] cover = AudioHub.CoverColors;
            using (var path = IslandGlyphs.RRect(new RectangleF(tile.X, tile.Y, tile.Width, tile.Height), 12f))
            {
                using (var b = new SolidBrush(Color.FromArgb(34, 36, 44))) g.FillPath(b, path);
                if (cover != null && cover.Length > 0)
                {
                    using (var pg = new PathGradientBrush(path))
                    {
                        pg.CenterPoint = new PointF(tile.X + tile.Width * 0.36f, tile.Y + tile.Height * 0.32f);
                        pg.CenterColor = Color.FromArgb(150, cover[0]);
                        pg.SurroundColors = new[] { Color.FromArgb(28, cover.Length > 1 ? cover[1] : cover[0]) };
                        g.FillPath(pg, path);
                    }
                }
                using (var pen = new Pen(Color.FromArgb(64, 255, 255, 255), 1f))
                    g.DrawPath(pen, path);
            }
            if (_mediaStaticBuild)
                DrawAlbumGlyph(g, new Rectangle(22, 22, 28, 28), accent, m.Playing);

            // 右侧三键：上一首 / 播放暂停 / 下一首。播放键保持主按钮，
            // 两侧用低对比幽灵按钮，既够大能点，又不抢标题。
            var prev = new Rectangle(r.Width - 104, 20, 26, 26);
            var play = new Rectangle(r.Width - 70, 16, 34, 34);
            var next = new Rectangle(r.Width - 32, 20, 26, 26);
            _mediaPrevRect = prev;
            _mediaPlayRect = play;
            _mediaNextRect = next;

            DrawMediaControl(g, prev, 0, accent, m.CanControl, false, m.Playing, _mediaHot == 1, _mediaPrevPressed);
            DrawMediaControl(g, play, m.Playing ? 1 : 2, accent, m.CanControl, true, m.Playing, _mediaHot == 2, _mediaPlayPressed);
            DrawMediaControl(g, next, 3, accent, m.CanControl, false, m.Playing, _mediaHot == 3, _mediaNextPressed);

            var textW = Math.Max(1, prev.X - 10 - 68);
            Txt(g, m.Title, _fBold, c1, new Rectangle(68, 8, textW, 22));
            Txt(g, (m.Artist.Length == 0 ? "" : m.Artist + " · ") + (m.Playing ? "播放中" : "已暂停"),
                _fSmall, c2, new Rectangle(68, 30, textW, 16));

            if (!_mediaStaticBuild)
                DrawMediaDynamic(g, r, m, play, accent, c2, cover);
        }

        private void DrawMediaControl(Graphics g, Rectangle btn, int glyph, Color accent,
            bool enabled, bool main, bool playing, bool hot = false, bool pressed = false)
        {
            // ui179：三键全部改为圆形按钮——播放/暂停是实心亮圆 + 深色图标，上一首/
            // 下一首是幽灵圆（平时无底，悬停/按下才浮出淡圆），不再画一排圆角方框。
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = btn.X + btn.Width / 2f, cy = btn.Y + btn.Height / 2f;
            float R = btn.Width / 2f;
            float k = pressed && enabled ? 0.92f : (hot && enabled ? 1.04f : 1f);
            R *= k;
            float s = btn.Width / 34f;
            if (main)
            {
                if (hot && enabled)
                    using (var b = new SolidBrush(Color.FromArgb(40, accent)))
                        g.FillEllipse(b, cx - R - 3f, cy - R - 3f, (R + 3f) * 2f, (R + 3f) * 2f);
                int ca = enabled ? (hot ? 250 : 236) : 96;
                using (var b = new SolidBrush(Color.FromArgb(ca, accent)))
                    g.FillEllipse(b, cx - R, cy - R, R * 2f, R * 2f);
            }
            else if ((hot || pressed) && enabled)
            {
                using (var b = new SolidBrush(Color.FromArgb(pressed ? 40 : 28, accent)))
                    g.FillEllipse(b, cx - R, cy - R, R * 2f, R * 2f);
            }

            Color ink = main
                ? Color.FromArgb(enabled ? 235 : 140, 20, 22, 28)
                : Color.FromArgb(enabled ? (hot ? 250 : 214) : 92, accent);
            if (main)
            {
                using (var br = new SolidBrush(ink))
                using (var rp = new Pen(ink, 2.2f * s) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    if (glyph == 2)
                    {
                        // 播放：圆角三角，视觉重心右移 1px
                        using (var p = new GraphicsPath())
                        {
                            p.AddPolygon(new[]
                            {
                                new PointF(cx - 4.0f * s, cy - 6.2f * s),
                                new PointF(cx + 6.6f * s, cy),
                                new PointF(cx - 4.0f * s, cy + 6.2f * s)
                            });
                            g.FillPath(br, p);
                            g.DrawPath(rp, p);
                        }
                    }
                    else
                    {
                        // 暂停：两根圆头竖条
                        float bw = 3.6f * s, bh = 12.4f * s;
                        using (var p1 = IslandGlyphs.RRect(new RectangleF(cx - 5.2f * s, cy - bh / 2f, bw, bh), bw / 2f))
                            g.FillPath(br, p1);
                        using (var p2 = IslandGlyphs.RRect(new RectangleF(cx + 1.6f * s, cy - bh / 2f, bw, bh), bw / 2f))
                            g.FillPath(br, p2);
                    }
                }
            }
            else
            {
                // 上一首 / 下一首：竖条 + 圆角三角；prev 镜像为 next
                float dir = glyph == 0 ? -1f : 1f;
                using (var br = new SolidBrush(ink))
                using (var rp = new Pen(ink, 1.8f * s) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    float barX = cx + dir * 7.0f * s;
                    var bar = new RectangleF(barX - 1.4f * s, cy - 5.6f * s, 2.8f * s, 11.2f * s);
                    using (var bp = IslandGlyphs.RRect(bar, 1.4f * s)) g.FillPath(br, bp);
                    using (var p = new GraphicsPath())
                    {
                        p.AddPolygon(new[]
                        {
                            new PointF(cx + dir * 5.2f * s, cy),
                            new PointF(cx - dir * 4.4f * s, cy - 5.8f * s),
                            new PointF(cx - dir * 4.4f * s, cy + 5.8f * s)
                        });
                        g.FillPath(br, p);
                        g.DrawPath(rp, p);
                    }
                }
            }
        }

        private void DrawMediaDynamic(Graphics g, Rectangle r, MediaItem m, Rectangle play,
            Color accent, Color c2, Color[] cover)
        {
            DrawAlbumGlyph(g, new Rectangle(22, 21, 28, 30), accent, m.Playing);
            if (cover != null && cover.Length > 0)
            {
                using (var b = new SolidBrush(Color.FromArgb(180, cover[0])))
                    DrawRound(g, b, new Rectangle(20, 49, 12, 3), 1);
                if (cover.Length > 1)
                    using (var b = new SolidBrush(Color.FromArgb(150, cover[1])))
                        DrawRound(g, b, new Rectangle(34, 49, 8, 3), 1);
            }

            long dur = Math.Max(0, m.DurationMs);
            long pos = m.PositionMs;
            if (_mediaScrubbing) pos = (long)(Math.Max(0, Math.Min(1, _mediaScrubPos)) * dur);
            else if (m.Playing) pos += Math.Max(0, Environment.TickCount64 - _mediaAt);
            if (dur > 0) pos = Math.Max(0, Math.Min(dur, pos));
            double pct = dur > 0 ? pos / (double)dur : 0;

            var bar = new Rectangle(68, 56, Math.Max(80, play.X - 12 - 68), 7);
            _mediaBarRect = bar;
            using (var b = new SolidBrush(Color.FromArgb(86, 88, 98))) DrawRound(g, b, bar, 4);
            if (dur > 0)
            {
                int fill = Math.Max(1, (int)(bar.Width * pct));
                using (var b = new SolidBrush(accent)) DrawRound(g, b, new Rectangle(bar.X, bar.Y, fill, bar.Height), 4);
                // 流体云式追光 + 可拖动圆形把手：只有播放器真的支持 SMTC 跳转时才画，
                // 否则给了把手却拖不动，会让人以为 LDD 坏了（网易云时间轴全 0，不支持跳转）。
                int kx = bar.X + (int)(bar.Width * pct);
                if (m.CanSeek)
                {
                    if (m.Playing)
                    {
                        double glowPh = (Environment.TickCount64 % 1400) / 1400.0;
                        float pulse = 0.5f + 0.5f * (float)Math.Sin(glowPh * Math.PI * 2);
                        int a1 = 18 + (int)(14 * pulse);
                        int a2 = 36 + (int)(22 * pulse);
                        using (var b = new SolidBrush(Color.FromArgb(a1, accent)))
                            g.FillEllipse(b, kx - 11, bar.Y - 6, 22, 19);
                        using (var b = new SolidBrush(Color.FromArgb(a2, accent)))
                            g.FillEllipse(b, kx - 7, bar.Y - 4, 14, 15);
                        using (var b = new SolidBrush(Color.FromArgb(190, 245, 250, 255)))
                            g.FillEllipse(b, kx - 2, bar.Y + 1, 4, 4);
                    }
                    using (var b = new SolidBrush(Color.FromArgb(245, 250, 252, 255)))
                        g.FillEllipse(b, kx - 5, bar.Y - 2, 11, 11);
                    using (var pen = new Pen(Color.FromArgb(150, accent), 1))
                        g.DrawEllipse(pen, kx - 5, bar.Y - 2, 11, 11);
                }
            }
            else
            {
                // 播放器没有上报时长：不做假进度，画一条循环的细光带表示正在播放
                int sw = Math.Max(26, (int)(bar.Width * 0.24));
                double tt = (Environment.TickCount64 % 1800) / 1800.0;
                int xx = bar.X - sw + (int)(tt * (bar.Width + sw));
                var clip = g.Clip.Clone();
                using (var path = RoundPath(bar, 4))
                {
                    g.SetClip(path, CombineMode.Intersect);
                    using (var b = new SolidBrush(Color.FromArgb(130, accent)))
                        g.FillRectangle(b, xx, bar.Y, sw, bar.Height);
                    g.Clip = clip;
                }
                clip.Dispose();
            }

            // 左右时间与进度条两端严格对齐：左端贴 bar.Left，右端贴 bar.Right。
            // 旧写法用 "左对齐 100 宽 / 右对齐 96 宽" 两个不同尺寸的框，加上 GDI+
            // 默认留白，左端进 2px、右端进 4px，看上去就是时间不对称。
            string tCur = FormatMs(pos);
            // 读不到时长时不写“时长未知”（四个字太沉、也占宽），
            // 直接标「流」：直播/未知长度，右侧保持空白。
            string tDur = dur > 0 ? FormatMs(dur) : "流";
            float wDur = 0f;
            try { wDur = g.MeasureString(tDur, _fSmall, new PointF(0, 0), _sfTight).Width; } catch { }
            using (var b = new SolidBrush(c2))
                g.DrawString(tCur, _fSmall, b, bar.Left, 68f, _sfTight);
            using (var b = new SolidBrush(dur > 0 ? c2 : Color.FromArgb(125, 130, 140)))
                g.DrawString(tDur, _fSmall, b, bar.Right - wDur, 68f, _sfTight);

            // 紧凑多任务态高度只够“标题/进度/时间”，频谱属于主卡独享的
            // 呼吸空间，不在这里硬塞成一条被底边裁断的柱子。
            if (r.Height >= 100)
                // 频谱高度 14→17：14px 在 150% DPI 下只有 21 物理像素，
                // 28 段挤在里面像一排小牙，这是“效果不明显”的主要原因之一。
                DrawBars(g, new Rectangle(68, 84, Math.Max(60, play.X - 12 - 68), 20), _bands, accent);
        }

        private static string FormatMs(long ms)
        {
            if (ms <= 0) return "00:00";
            int total = (int)(ms / 1000);
            return (total / 60).ToString("00") + ":" + (total % 60).ToString("00");
        }

        private void DrawSheen(Graphics g, Rectangle r)
        {
            int bw = 90;
            int h = Math.Max(1, r.Height);
            if (_sheenBmp == null || _sheenH != h)
            {
                if (_sheenBmp != null) { _sheenBmp.Dispose(); _sheenBmp = null; }
                _sheenBmp = new Bitmap(bw, h, PixelFormat.Format32bppPArgb);
                using (var sg = Graphics.FromImage(_sheenBmp))
                using (var b = new LinearGradientBrush(new Rectangle(0, 0, bw, h), Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal))
                {
                    b.InterpolationColors = new ColorBlend(3)
                    {
                        Colors = new[] { Color.FromArgb(0, 255, 255, 255), Color.FromArgb(20, 255, 255, 255), Color.FromArgb(0, 255, 255, 255) },
                        Positions = new[] { 0f, 0.5f, 1f }
                    };
                    sg.FillRectangle(b, 0, 0, bw, h);
                }
                _sheenH = h;
            }
            double t = (Environment.TickCount64 % 5200) / 5200.0;
            int x = (int)(-bw + t * (r.Width + bw * 2));
            g.DrawImageUnscaled(_sheenBmp, x, 0);
        }

        private void DrawLaunch(Graphics g, Rectangle r)
        {
            var accent = Mono;
            long el = Environment.TickCount64 - _launchStart;
            double p = Math.Min(1.0, el / 1250.0);
            double ease = 1 - Math.Pow(1 - p, 3);
            float cx = (float)(58 + 8 * ease);
            float cy = 54;
            var gm = _game;
            var c1 = Color.FromArgb(240, 242, 248);
            var c2 = Color.FromArgb(160, 166, 178);

            DrawBoostGlyph(g, cx, cy, 1.0f, el, p);

            Txt(g, "引擎已加速", _fSmall, accent, new Rectangle(122, 12, 220, 16));
            Txt(g, gm?.Name ?? "游戏", _fBold, c1, new Rectangle(122, 30, r.Width - 146, 22));
            Txt(g, "正在为游戏让出内存", _fNormal, Color.FromArgb(205, 210, 220), new Rectangle(122, 58, r.Width - 146, 18));
            Txt(g, "调度器已接管 · 资源整理中", _fSmall, c2, new Rectangle(122, 80, r.Width - 146, 16));

            var track = new Rectangle(122, r.Height - 8, r.Width - 148, 3);
            using (var b = new SolidBrush(Color.FromArgb(42, 44, 50))) DrawRound(g, b, track, 2);
            using (var b = new SolidBrush(accent))
                DrawRound(g, b, new Rectangle(track.X, track.Y, Math.Max(1, (int)(track.Width * p)), track.Height), 2);
        }

        private void DrawBoostGlyph(Graphics g, float cx, float cy, float s, long now, double p)
        {
            // ui179：取消“三道 >>> + 星芒”的怪符号，改为柔光圆徽 + 圆角闪电 + 向左滑出的速度短线。
            var accent = Mono;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float R = 19f * s;
            double bp = (now % 1900) / 1900.0;
            float br = (float)(0.5 + 0.5 * Math.Sin(bp * Math.PI * 2));
            using (var b = new SolidBrush(Color.FromArgb(30, accent)))
                g.FillEllipse(b, cx - R, cy - R, R * 2f, R * 2f);
            using (var pen = new Pen(Color.FromArgb(84 + (int)(44 * br), accent), Math.Max(1f, 1.2f * s)))
                g.DrawEllipse(pen, cx - R + 0.6f, cy - R + 0.6f, R * 2f - 1.2f, R * 2f - 1.2f);

            float bs = 1f + 0.035f * br;
            var st = g.Save();
            g.TranslateTransform(cx, cy);
            g.ScaleTransform(bs, bs);
            g.TranslateTransform(-cx, -cy);
            IslandGlyphs.Bolt(g, new RectangleF(cx - 9.5f * s, cy - 11f * s, 19f * s, 22f * s),
                Color.FromArgb(242, accent));
            g.Restore(st);

            for (int i = 0; i < 3; i++)
            {
                double ph = ((now % 1100) / 1100.0 + i * 0.33) % 1.0;
                float x0 = cx - R - 4f * s - (float)(ph * 10f * s);
                float len = (float)((1 - ph) * 7f * s);
                float y = cy + (i - 1) * 5.5f * s;
                int a = (int)(112 * (1 - ph) * (1 - ph));
                if (a > 3 && len > 1f)
                    using (var pen = new Pen(Color.FromArgb(a, accent), Math.Max(1f, 1.4f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLine(pen, x0, y, x0 - len, y);
            }
        }

        private void DrawMemoryGlyph(Graphics g, float cx, float cy, float rad, bool done, long now, long el, Color accent)
        {
            // ui179：去掉“芯片 + 双向扫描弧 + 尘点”的杂烩；统一成单一进度环包住内存芯片：
            // 清理中 = 渐细拖尾弧旋转 + 芯片内三根工作集条逐条收短；完成 = 闭合圆环 + 实心对勾。
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float ringR = Math.Min(rad, 23f);
            IslandGlyphs.RingProgress(g, cx, cy, ringR, 2.6f, done, accent);
            if (done)
            {
                float draw = (float)Math.Max(0, Math.Min(1, el / 420.0));
                IslandGlyphs.CheckBadge(g, new RectangleF(cx - 12f, cy - 12f, 24f, 24f), accent, false, draw);
            }
            else
            {
                IslandGlyphs.MemoryChip(g, new RectangleF(cx - 12f, cy - 12f, 24f, 24f), Color.FromArgb(230, accent));
            }
        }

        private void DrawExtract(Graphics g, Rectangle r)
        {
            var ex = _extract;
            if (ex == null) { DrawIdle(g, r); return; }
            var accent = CardAccent(Kind.Extract);
            bool done = ex.Done;
            bool stopped = !ex.Working && !ex.Done;
            Color ac = done ? Color.FromArgb(150, 232, 176) : (stopped ? Color.FromArgb(255, 150, 126) : accent);
            var c1 = Color.FromArgb(242, 244, 250);
            var c2 = Color.FromArgb(172, 178, 190);
            long now = Environment.TickCount64;

            // 左侧应用/压缩包图标瓦片
            int tileS = 68;
            var tile = new Rectangle(16, Math.Max(8, (r.Height - tileS) / 2), tileS, tileS);
            using (var b = new SolidBrush(Color.FromArgb(26, ac))) DrawRound(g, b, tile, 20);
            using (var pen = new Pen(Color.FromArgb(78, ac), 1f)) DrawRound(g, pen, tile, 20);
            if (_extractIcon != null)
                DrawBitmapRound(g, _extractIcon, new RectangleF(tile.X + 9, tile.Y + 9, tile.Width - 18, tile.Height - 18), 12f);
            else
                IslandGlyphs.ArchiveBox(g, new RectangleF(tile.X + 11, tile.Y + 11, tile.Width - 22, tile.Height - 22), ac, 1f);

            int tx = 98;
            int right = Math.Max(tx + 80, r.Width - 16);
            string eyebrow = (string.IsNullOrWhiteSpace(ex.App) ? "解压" : ex.App) +
                             (done ? " · 解压完成" : (stopped ? " · 解压已停止" : " · 正在解压"));
            Txt(g, eyebrow, _fSmall, WithAlpha(ac, 0.96f), new Rectangle(tx, 7, right - tx, 16));
            string title = string.IsNullOrWhiteSpace(ex.Archive) ? "压缩包" : ex.Archive;
            Txt(g, title, _fBold, c1, new Rectangle(tx, 22, right - tx, 22));

            bool known = ex.Percent >= 0 || done;
            int pct = done ? 100 : Math.Max(0, Math.Min(100, _extractProgAnim.Int));
            if (known)
                TxtNum(g, pct + "%", _fBig, ac, new Rectangle(tx, 41, 130, 38));
            else
                Txt(g, "解压中…", _fBig, ac, new Rectangle(tx, 41, 130, 38));

            string det = done ? "全部文件已解压完成"
                : (stopped ? "解压窗口已关闭，未读到完成进度"
                : (string.IsNullOrWhiteSpace(ex.Detail) ? "正在解压…" : ex.Detail));
            Txt(g, det, _fSmall, c2, new Rectangle(Math.Min(tx + 112, right - 24), 55, Math.Max(20, right - Math.Min(tx + 112, right - 24)), 17));

            // 底部进度条：已知百分比走平滑数值，未知时走不定长滑动段（不伪造百分比）。
            int barW = Math.Max(40, right - tx);
            var track = new Rectangle(tx, Math.Max(10, r.Height - 13), barW, 5);
            using (var tb = new SolidBrush(Color.FromArgb(44, 48, 60))) DrawRound(g, tb, track, 3);
            if (known)
            {
                double target = done ? 100.0 : pct;
                int fill = target <= 0 ? 0 : Math.Max(3, (int)Math.Round(track.Width * target / 100.0));
                if (fill > 0)
                {
                    fill = Math.Min(track.Width, fill);
                    using (var fb = new SolidBrush(ac))
                        DrawRound(g, fb, new Rectangle(track.X, track.Y, fill, track.Height), 3);
                    // 进度头一颗小亮点，让条更像 ColorOS/Apple 的流动进度而不是死色块
                    if (!done && !_foregroundSnapshot)
                    {
                        float glowR = 4.2f + (float)(0.8 * Math.Sin((now % 1200) / 1200.0 * Math.PI * 2));
                        int hx = track.X + fill;
                        using (var gb = new SolidBrush(Color.FromArgb(90, 255, 255, 255)))
                            g.FillEllipse(gb, hx - glowR, track.Y + track.Height / 2f - glowR, glowR * 2f, glowR * 2f);
                    }
                }
            }
            else
            {
                int w = Math.Max(24, track.Width / 4);
                double t = (now % 1150) / 1150.0;
                double e = t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2;
                int x = track.X + (int)((track.Width - w) * e);
                using (var fb = new SolidBrush(WithAlpha(ac, 0.95f)))
                    DrawRound(g, fb, new Rectangle(x, track.Y, w, track.Height), 3);
            }
        }

        // ===================== ui215：ColorOS 流体云风格 时钟卡 =====================

        private void DrawClockGlyph(Graphics g, RectangleF box, bool alarm, Color c)
        {
            float cx = box.X + box.Width / 2f;
            float cy = box.Y + box.Height / 2f;
            float s = Math.Min(box.Width, box.Height);
            float r = s * 0.30f;
            float pw = Math.Max(1.3f, s * 0.09f);
            var st = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(c, pw))
                using (var cap = new Pen(c, pw))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    if (alarm)
                    {
                        // 双铃闹钟：表盘 + 两只铃 + 时针分针
                        float ry = cy + s * 0.06f;
                        g.DrawEllipse(pen, cx - r, ry - r, r * 2, r * 2);
                        g.DrawLine(pen, cx, ry, cx, ry - r * 0.58f);
                        g.DrawLine(pen, cx, ry, cx + r * 0.48f, ry + r * 0.18f);
                        float br = r * 0.46f;
                        g.DrawArc(pen, cx - r * 1.12f, ry - r * 1.42f, br * 2, br * 2, 150, 120);
                        g.DrawArc(pen, cx + r * 1.12f - br * 2, ry - r * 1.42f, br * 2, br * 2, 270, 120);
                        g.DrawLine(pen, cx - r * 0.55f, ry + r * 1.18f, cx - r * 0.82f, ry + r * 1.55f);
                        g.DrawLine(pen, cx + r * 0.55f, ry + r * 1.18f, cx + r * 0.82f, ry + r * 1.55f);
                    }
                    else
                    {
                        // 计时器：秒表表盘 + 顶部按键 + 指针
                        float ry = cy + s * 0.055f;
                        g.DrawEllipse(pen, cx - r, ry - r, r * 2, r * 2);
                        g.DrawLine(pen, cx, ry, cx, ry - r * 0.62f);
                        g.DrawLine(pen, cx, ry, cx + r * 0.46f, ry + r * 0.12f);
                        g.DrawLine(pen, cx - r * 0.30f, ry - r * 1.24f, cx + r * 0.30f, ry - r * 1.24f);
                        g.DrawLine(pen, cx, ry - r * 1.24f, cx, ry - r * 1.55f);
                        g.DrawLine(pen, cx + r * 0.96f, ry - r * 0.94f, cx + r * 1.16f, ry - r * 0.72f);
                    }
                }
            }
            finally { g.Restore(st); }
        }

        private void DrawClockPill(Graphics g, Rectangle rect, string text, Color accent, bool filled, bool pressed)
        {
            var rr = rect;
            if (pressed) rr.Inflate(-1, -1);
            Color fill = filled ? accent : Color.FromArgb(pressed ? 64 : 30, accent);
            using (var b = new SolidBrush(fill)) DrawRound(g, b, rr, Math.Min(17, rr.Height / 2));
            if (!filled)
            {
                using (var pen = new Pen(Color.FromArgb(pressed ? 140 : 82, accent), 1f))
                    DrawRound(g, pen, rr, Math.Min(17, rr.Height / 2));
            }
            Color tc = filled ? Color.FromArgb(28, 22, 14) : Color.FromArgb(238, 242, 248);
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                Txt(g, text, _fNormal, tc, rr, sf);
        }

        private static void DrawClockCircleGlyph(Graphics g, RectangleF box, int kind, Color c)
        {
            // kind: 0=暂停(双竖条) 1=播放三角 2=重置(环形箭头)
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f;
            float s = Math.Min(box.Width, box.Height);
            var st = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (kind == 0)
                {
                    float w = Math.Max(2.4f, s * 0.16f), h = s * 0.46f;
                    float gap = s * 0.18f;
                    using (var b = new SolidBrush(c))
                    {
                        using (var p = IslandGlyphs.RRect(new RectangleF(cx - gap - w, cy - h / 2f, w, h), w / 2f))
                            g.FillPath(b, p);
                        using (var p = IslandGlyphs.RRect(new RectangleF(cx + gap, cy - h / 2f, w, h), w / 2f))
                            g.FillPath(b, p);
                    }
                }
                else if (kind == 1)
                {
                    float r = s * 0.25f;
                    using (var b = new SolidBrush(c))
                    using (var path = new GraphicsPath())
                    {
                        path.AddPolygon(new[]
                        {
                            new PointF(cx - r * 0.72f, cy - r),
                            new PointF(cx + r * 1.05f, cy),
                            new PointF(cx - r * 0.72f, cy + r)
                        });
                        g.FillPath(b, path);
                    }
                }
                else
                {
                    float r = s * 0.25f;
                    using (var pen = new Pen(c, Math.Max(1.8f, s * 0.105f)))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        g.DrawArc(pen, cx - r, cy - r, r * 2, r * 2, -55, 285);
                        // 箭头
                        double a = (-55) * Math.PI / 180.0;
                        float ax = cx + r * (float)Math.Cos(a);
                        float ay = cy + r * (float)Math.Sin(a);
                        g.FillPolygon(new SolidBrush(c), new[]
                        {
                            new PointF(ax - r * 0.18f, ay - r * 0.52f),
                            new PointF(ax + r * 0.52f, ay - r * 0.10f),
                            new PointF(ax - r * 0.25f, ay + r * 0.22f)
                        });
                    }
                }
            }
            finally { g.Restore(st); }
        }

        private void DrawClock(Graphics g, Rectangle r)
        {
            _clockMainRect = Rectangle.Empty;
            _clockSubRect = Rectangle.Empty;
            var s = _winClock;
            long nowFt = ClockHub.NowFileTimeMs;
            var rt = s != null ? s.RingingTimer : null;
            var ra = s != null ? s.RingingAlarm : null;
            var t = s != null ? s.PrimaryTimer(nowFt) : null;
            ClockAlarmItem nextA = null;
            DateTime nextAt = s != null ? s.NextAlarmAt(DateTime.Now, out nextA) : DateTime.MaxValue;
            bool ringing = rt != null || ra != null;
            var accent = ringing ? Color.FromArgb(255, 132, 96) : CardAccent(Kind.Clock);
            var c1 = Color.FromArgb(244, 246, 252);
            var c2 = Color.FromArgb(172, 178, 190);
            long tick = Environment.TickCount64;
            float pulse = ringing ? (float)(0.5 + 0.5 * Math.Sin((tick % 850) / 850.0 * Math.PI * 2)) : 0f;

            // 左侧圆环：计时器按剩余比例收缩；闹钟/响铃状态用完整或呼吸光环
            float cx = 48f, cy = 56f, ringR = 27f, ringW = 5f;
            if (ringing)
            {
                float er = ringR + 4f + pulse * 3.2f;
                using (var eb = new SolidBrush(Color.FromArgb((int)(18 + pulse * 36), accent)))
                    g.FillEllipse(eb, cx - er, cy - er, er * 2, er * 2);
            }
            using (var track = new Pen(Color.FromArgb(34, 255, 255, 255), ringW))
                g.DrawEllipse(track, cx - ringR, cy - ringR, ringR * 2, ringR * 2);

            float progress = -1f;
            if (rt != null) progress = 0f;
            else if (t != null && t.InitialMs > 0)
                progress = (float)Math.Max(0, Math.Min(1, t.RemainingMs(nowFt) / (double)t.InitialMs));
            if (progress >= 0f)
            {
                if (progress > 0.001f)
                {
                    using (var ap = new Pen(t != null && t.IsPaused ? Color.FromArgb(170, accent) : accent, ringW))
                    {
                        ap.StartCap = LineCap.Round;
                        ap.EndCap = LineCap.Round;
                        g.DrawArc(ap, cx - ringR, cy - ringR, ringR * 2, ringR * 2, -90f, 360f * progress);
                        if (t != null && t.IsRunning && progress > 0.03f)
                        {
                            double ang = (-90.0 + 360.0 * progress) * Math.PI / 180.0;
                            float dx = cx + ringR * (float)Math.Cos(ang);
                            float dy = cy + ringR * (float)Math.Sin(ang);
                            float dr = 3.6f + (float)(0.7 * Math.Sin(tick / 260.0));
                            using (var dot = new SolidBrush(Color.FromArgb(250, 255, 255, 255)))
                                g.FillEllipse(dot, dx - dr, dy - dr, dr * 2, dr * 2);
                        }
                    }
                }
            }
            else
            {
                // 闹钟态：完整暖色环 + 轻微流动亮点，像 ColorOS 的待响铃流体云
                using (var ap = new Pen(Color.FromArgb(ringing ? 255 : 150, accent), ringW))
                {
                    ap.StartCap = LineCap.Round;
                    ap.EndCap = LineCap.Round;
                    g.DrawArc(ap, cx - ringR, cy - ringR, ringR * 2, ringR * 2, -90f, 360f);
                }
            }
            bool glyphAlarm = ra != null || (rt == null && t == null);
            DrawClockGlyph(g, new RectangleF(cx - 12.5f, cy - 12.5f, 25f, 25f), glyphAlarm, ringing ? accent : Color.FromArgb(245, accent));

            int W = r.Width, H = r.Height;
            if (rt != null)
            {
                Txt(g, "计时器 · 时间到", _fSmall, accent, new Rectangle(90, 8, W - 108, 16));
                Txt(g, "00:00", _fClockBig, Color.FromArgb((int)(210 + pulse * 45), accent), new Rectangle(88, 22, 150, 46));
                Txt(g, (string.IsNullOrWhiteSpace(rt.Name) ? "计时器" : rt.Name) + " · 正在响铃", _fSmall, c2,
                    new Rectangle(92, 70, W - 108, 18));
                _clockMainRect = new Rectangle(W - 104, 40, 88, 34);
                DrawClockPill(g, _clockMainRect, "关闭响铃", accent, true, _clockMainPressed);
                var bar = new Rectangle(92, H - 10, W - 108, 3);
                using (var b = new SolidBrush(Color.FromArgb((int)(50 + pulse * 70), accent))) DrawRound(g, b, bar, 2);
            }
            else if (ra != null)
            {
                // ui216：响铃闹钟改右列双按钮，大号时间只占左列，避免与「稍后 / 关闭」重叠
                string nm = string.IsNullOrWhiteSpace(ra.Name) ? "闹钟" : ra.Name;
                Txt(g, "闹钟 · 响铃中 · " + nm, _fSmall, accent, new Rectangle(90, 4, W - 108, 15));
                TxtNum(g, string.Format("{0:00}:{1:00}", ra.Hour, ra.Minute), _fClockBig,
                    Color.FromArgb((int)(210 + pulse * 45), accent), new Rectangle(88, 21, 118, 48));
                Txt(g, "时间到了", _fSmall, c2, new Rectangle(92, 72, W - 204, 18));
                _clockSubRect = new Rectangle(W - 108, 24, 92, 30);
                _clockMainRect = new Rectangle(W - 108, 60, 92, 30);
                DrawClockPill(g, _clockSubRect, "稍后 " + Math.Max(1, ra.SnoozeInterval) + "分", accent, false, _clockSubPressed);
                DrawClockPill(g, _clockMainRect, "关闭", accent, true, _clockMainPressed);
            }
            else if (t != null)
            {
                bool paused = !t.IsRunning;
                string nm = string.IsNullOrWhiteSpace(t.Name) ? "计时器" : t.Name;
                Txt(g, "计时器 · " + nm + (paused ? " · 已暂停" : " · 进行中"), _fSmall,
                    paused ? c2 : accent, new Rectangle(90, 8, W - 108, 16));
                long rem = t.RemainingMs(nowFt);
                string digits = ClockHub.FormatRemaining(rem, t.IsRunning);
                TxtNum(g, digits, _fClockBig, paused ? Color.FromArgb(206, 214, 226) : c1,
                    new Rectangle(88, 20, 168, 48));
                string sub = paused ? "已暂停 · 剩余 " + ClockHub.FormatRemainingWords(rem, false)
                    : "剩余 " + ClockHub.FormatRemainingWords(rem, true);
                Txt(g, sub, _fSmall, c2, new Rectangle(92, 70, W - 108, 18));

                _clockMainRect = new Rectangle(W - 98, 34, 40, 40);
                _clockSubRect = new Rectangle(W - 50, 37, 34, 34);
                // 暂停/继续主按钮
                float mr = _clockMainPressed ? 0.92f : 1f;
                int mw = (int)Math.Round(_clockMainRect.Width * mr);
                var mainR = new Rectangle(_clockMainRect.X + (_clockMainRect.Width - mw) / 2,
                    _clockMainRect.Y + (_clockMainRect.Height - mw) / 2 + (_clockMainPressed ? 1 : 0), mw, mw);
                Color mfill = paused ? accent : Color.FromArgb(242, 246, 252);
                using (var b = new SolidBrush(mfill)) g.FillEllipse(b, mainR);
                if (paused)
                    DrawClockCircleGlyph(g, new RectangleF(mainR.X + 11, mainR.Y + 10, 18, 20), 1, Color.FromArgb(30, 24, 14));
                else
                    DrawClockCircleGlyph(g, new RectangleF(mainR.X + 9, mainR.Y + 10, 22, 20), 0, Color.FromArgb(24, 26, 34));
                // 重置幽灵按钮
                using (var b = new SolidBrush(Color.FromArgb(_clockSubPressed ? 58 : 26, 255, 255, 255)))
                    g.FillEllipse(b, _clockSubRect);
                using (var pen = new Pen(Color.FromArgb(74, 255, 255, 255), 1f))
                    g.DrawEllipse(pen, _clockSubRect.X + 0.5f, _clockSubRect.Y + 0.5f, _clockSubRect.Width - 1, _clockSubRect.Height - 1);
                DrawClockCircleGlyph(g, new RectangleF(_clockSubRect.X + 8, _clockSubRect.Y + 8, 18, 18), 2, Color.FromArgb(232, c2));

                var bar = new Rectangle(92, H - 11, Math.Max(40, W - 108), 4);
                using (var b = new SolidBrush(Color.FromArgb(40, 255, 255, 255))) DrawRound(g, b, bar, 2);
                float pr = t.InitialMs > 0 ? (float)Math.Max(0, Math.Min(1, rem / (double)t.InitialMs)) : 0f;
                if (pr > 0.002f)
                {
                    int fw = Math.Max(3, (int)Math.Round(bar.Width * pr));
                    using (var b = new SolidBrush(paused ? Color.FromArgb(150, accent) : accent))
                        DrawRound(g, b, new Rectangle(bar.X, bar.Y, Math.Min(bar.Width, fw), bar.Height), 2);
                }
            }
            else if (nextA != null)
            {
                string nm = string.IsNullOrWhiteSpace(nextA.Name) ? "已开启" : nextA.Name;
                Txt(g, "闹钟 · " + nm, _fSmall, accent, new Rectangle(90, 8, W - 108, 16));
                TxtNum(g, string.Format("{0:00}:{1:00}", nextA.Hour, nextA.Minute), _fClockBig, c1,
                    new Rectangle(88, 20, 150, 48));
                string full = ClockHub.AlarmLabel(nextA, DateTime.Now);
                int sp = full.IndexOf(' ');
                string day = sp > 0 ? full.Substring(sp + 1).Trim() : "";
                Txt(g, "下一个闹钟 · " + day, _fSmall, c2, new Rectangle(92, 70, W - 108, 18));
                _clockMainRect = new Rectangle(W - 100, 40, 84, 32);
                DrawClockPill(g, _clockMainRect, "关闭闹钟", accent, false, _clockMainPressed);
            }
            else
            {
                Txt(g, "时钟", _fSmall, accent, new Rectangle(90, 8, W - 108, 16));
                Txt(g, "暂无活动计时器", _fBold, c1, new Rectangle(90, 30, W - 106, 22));
                Txt(g, "Windows 时钟的闹钟与计时器会显示在这里", _fSmall, c2,
                    new Rectangle(90, 56, W - 106, 18));
            }
        }

        private void HandleClockButton(bool main)
        {
            long now = Environment.TickCount64;
            if (now - _clockActionAt < 450) return;
            _clockActionAt = now;
            var s = _winClock;
            if (s == null) return;
            long nowFt = ClockHub.NowFileTimeMs;
            var rt = s.RingingTimer;
            var ra = s.RingingAlarm;
            if (rt != null)
            {
                if (main) ClockHub.DismissTimer(rt);
                return;
            }
            if (ra != null)
            {
                if (main) ClockHub.DismissAlarm(ra);
                else ClockHub.SnoozeAlarm(ra);
                return;
            }
            var t = s.PrimaryTimer(nowFt);
            if (t != null)
            {
                if (main) ClockHub.ToggleTimer(t);
                else ClockHub.ResetTimer(t);
                return;
            }
            ClockAlarmItem a;
            s.NextAlarmAt(DateTime.Now, out a);
            if (a != null && main) ClockHub.ToggleAlarm(a);
        }

        private void DrawClean(Graphics g, Rectangle r)
        {
            bool done = _clean != null && _clean.Done;
            var accent = done ? Color.FromArgb(154, 226, 190) : Mono;
            float cx = 66, cy = 54, rad = 30;
            long el = Environment.TickCount64 - _cleanStart;
            long now = Environment.TickCount64;

            DrawMemoryGlyph(g, cx, cy, rad, done, now, el, accent);

            var c1 = Color.FromArgb(240, 242, 248);
            var c2 = Color.FromArgb(155, 161, 172);
            // 108px 主卡只放四行：标签/标题/大数字/说明。每行高度按字体
            // 真实行高留足，不再让 20pt 的 +MB 压进 34px 文本框里被裁掉上半截。
            Txt(g, "内存清理", _fSmall, accent, new Rectangle(122, 3, 220, 16));
            string title = done ? "清理完成" : "正在清理内存";
            if (!done)
            {
                int dots = (int)(now / 350 % 4);
                title += new string('.', dots);
            }
            Txt(g, title, _fBold, c1, new Rectangle(122, 19, Math.Max(1, r.Width - 146), 20));
            if (done)
                TxtNum(g, "+" + (_clean?.Mb ?? 0) + " MB", _fBig, accent,
                    new Rectangle(120, 39, Math.Max(1, r.Width - 140), 41));
            else
                Txt(g, "内存压缩中", _fNormal, c2, new Rectangle(122, 50, 180, 22));
            string sub = done
                ? (_clean?.Count ?? 0) + " 个后台进程已整理"
                : (_clean?.Note ?? "正在释放后台进程工作集");
            Txt(g, sub, _fSmall, c2, new Rectangle(122, 82, Math.Max(1, r.Width - 146), 16));

            var track = new Rectangle(122, r.Height - 4, Math.Max(4, r.Width - 148), 3);
            using (var b = new SolidBrush(Color.FromArgb(42, 44, 50))) DrawRound(g, b, track, 2);
            if (done)
                using (var b = new SolidBrush(accent)) DrawRound(g, b, track, 2);
            else
            {
                int w = Math.Max(1, Math.Min(track.Width, track.Width / 4));
                double t = (now % 1200) / 1200.0;
                int x = track.X + (int)((track.Width - w) * t);
                using (var b = new SolidBrush(accent))
                    DrawRound(g, b, new Rectangle(x, track.Y, w, track.Height), 2);
            }
        }

        private void DrawEqTile(Graphics g, Rectangle r, Color c, bool playing)
        {
            DrawAlbumGlyph(g, r, c, playing);
        }

        /// <summary>
        /// ui208 专辑块图标：播放中=3 根真实频谱律动柱（与紧凑胶囊右侧同一套算法），
        /// 暂停=干净的双音符；不再合成 sin 呼吸波冒充满声音跳动。
        /// </summary>
        private void DrawAlbumGlyph(Graphics g, Rectangle r, Color accent, bool playing)
        {
            if (!playing)
            {
                IslandGlyphs.MusicNote(g, new RectangleF(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2),
                    Color.FromArgb(236, accent));
                return;
            }
            DrawMiniEq(g, r, Color.FromArgb(246, accent));
        }

        private void DrawBars(Graphics g, Rectangle r, float[] bands, Color c)
        {
            if (bands == null || bands.Length == 0) return;
            float peak = 0;
            foreach (var x in bands) peak = Math.Max(peak, x);
            // 整排真静音（AudioHub 已把全部段归零）才隐藏；只要有声音，28 根就连续铺满，
            // 弱段画低亮度的矮柱/底点，不再跳过导致中间大片空洞、只剩孤零零几根。
            if (peak <= 0.020f) return;
            int n = bands.Length;                       // 28 段
            float gap = Math.Max(0.9f, r.Width * 0.010f);
            float bw = Math.Max(1.8f, (r.Width - (n - 1) * gap) / n);
            using (var b = new SolidBrush(Color.FromArgb(232, c)))
            using (var dim = new SolidBrush(Color.FromArgb(104, c)))
            using (var hi = new SolidBrush(Color.FromArgb(150, 255, 255, 255)))
            {
                for (int i = 0; i < n; i++)
                {
                    float v = Math.Max(0f, Math.Min(1f, bands[i]));
                    int h = (int)Math.Round(r.Height * (0.06f + 0.94f * v));
                    if (h < 2) h = 2;
                    if (h > r.Height) h = r.Height;
                    var bar = new Rectangle((int)Math.Round(r.X + i * (bw + gap)),
                        r.Bottom - h, Math.Max(2, (int)Math.Round(bw)), h);
                    DrawRound(g, dim, bar, Math.Max(1, (int)Math.Round(bw / 2f)));
                    // 活跃段叠一层正常亮度（弱段保留低亮度底柱，整排连续不断档）。
                    if (v >= 0.12f)
                    {
                        DrawRound(g, b, bar, Math.Max(1, (int)Math.Round(bw / 2f)));
                        if (v > 0.22f) g.FillRectangle(hi, bar.X, bar.Y, bar.Width, 1);
                    }
                }
            }
        }

        private void DrawGame(Graphics g, Rectangle r)
        {
            var gm = _game;
            var accent = Mono;
            var tile = new Rectangle(14, 16, 34, 34);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Color.FromArgb(34, 36, 44)))
                g.FillEllipse(b, tile.X, tile.Y, tile.Width, tile.Height);
            using (var pen = new Pen(Color.FromArgb(56, 255, 255, 255), 1f))
                g.DrawEllipse(pen, tile.X + 0.5f, tile.Y + 0.5f, tile.Width - 1f, tile.Height - 1f);
            IslandGlyphs.Gamepad(g, new RectangleF(21, 23, 20, 20), Color.FromArgb(236, accent));
            Txt(g, gm?.Name ?? "游戏", _fBold, Color.FromArgb(240, 240, 245), new Rectangle(58, 14, Math.Max(1, r.Width - 140), 20));
            long now = Environment.TickCount64;
            string fps = gm != null && gm.FpsReady && gm.Fps >= 0 ? Math.Max(0, _fpsAnim.Int) + " FPS"
                : (App.IsAdmin ? "帧率待就绪" : "需管理员运行");
            TxtNum(g, fps, _fBold, accent, new Rectangle(58, 36, Math.Max(1, r.Width - 72), 20));
            Txt(g, gm != null && gm.FpsReady ? "实时采集" : "需管理员/PresentMon", _fSmall,
                Color.FromArgb(140, 145, 155), new Rectangle(58, 58, Math.Max(1, r.Width - 80), 16));

            // 右下角加速楔形：轻微浮动，替代旧的细线火箭
            double phase = (now % 2200) / 2200.0;
            int boostY = r.Height - 40 - (int)(Math.Sin(phase * Math.PI) * 5);
            DrawBoostGlyph(g, r.Width - 36, boostY, 0.72f, now, 0.72);
        }

        private void DrawPerf(Graphics g, Rectangle r)
        {
            var p = _perf;
            if (p == null) { Txt(g, "采集模块未就绪", _fNormal, Color.FromArgb(160, 165, 175), new Rectangle(20, 40, r.Width - 40, 20)); return; }
            var c1 = Color.FromArgb(238, 240, 245);
            var c2 = Color.FromArgb(150, 155, 165);
            // 标题前加一枚小强调点，和常驻指示点同一套语言。
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Color.FromArgb(210, Mono)))
                g.FillEllipse(b, 22f, 14.5f, 4.4f, 4.4f);
            Txt(g, "性能", _fSmall, c2, new Rectangle(31, 8, 100, 16));
            int bw = Math.Max(120, r.Width - 192);
            int dc = _cpuAnim.Int, dg = _gpuAnim.Int, dr = _ramAnim.Int;
            Row(g, 22, 25, "CPU", dc, "%", Mono, c1, c2, bw, _cpuHist, r.Width);
            Row(g, 22, 52, "GPU", dg, "%", Mono, c1, c2, bw, _gpuHist, r.Width);
            Row(g, 22, 79, "RAM", dr, "%", Mono, c1, c2, bw, _ramHist, r.Width);            string bat = p.Battery < 0 ? "台式机" : (p.Battery + "%" + (p.Ac ? " · 交流" : " · 电池"));
            if (CFG.C.BatteryUi && p.Battery >= 0 && r.Height >= 124)
            {
                Txt(g, "电池", _fSmall, c2, new Rectangle(20, 110, 60, 16));
                Txt(g, bat, _fSmall, c1, new Rectangle(80, 110, r.Width - 100, 16));
            }
        }

        private void Row(Graphics g, int x, int y, string label, int v, string unit, Color accent, Color c1, Color c2, int barW = 180, List<int> hist = null, int panelW = 360)
        {
            Txt(g, label, _fSmall, c2, new Rectangle(x, y, 50, 16));
            TxtNum(g, v < 0 ? "—" : (v + unit), _fSmall, c1, new Rectangle(x + 50, y, 70, 16));
            var bar = new Rectangle(x, y + 18, barW, 6);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Color.FromArgb(48, 52, 60))) DrawRound(g, b, bar, 3);
            if (v >= 0)
            {
                // ui179：去掉在进度条上来回扫的白色高光块，填充本身干净利落。
                int fw = Math.Max(1, (int)(bar.Width * Math.Min(100, v) / 100.0));
                using (var b = new SolidBrush(accent)) DrawRound(g, b, new Rectangle(bar.X, bar.Y, fw, bar.Height), 3);
            }
            // 右侧历史面积曲线，采样点持续左移
            int sparkW = Math.Max(36, panelW - bar.Right - 32);
            var spark = new Rectangle(bar.Right + 10, y + 9, sparkW, 16);
            DrawSpark(g, spark, hist, accent);
        }

        private void DrawSpark(Graphics g, Rectangle r, List<int> hist, Color c)
        {
            if (r.Width < 20) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Color.FromArgb(44, c), 1f))
                g.DrawLine(pen, r.Left, r.Bottom, r.Right, r.Bottom);
            if (hist == null || hist.Count < 2) return;
            int n = hist.Count;
            var pts = new PointF[n];
            for (int i = 0; i < n; i++)
            {
                float x = r.Left + r.Width * i / (float)(n - 1);
                float y = r.Bottom - 2f - (r.Height - 3f) * Math.Max(0, Math.Min(100, hist[i])) / 100f;
                pts[i] = new PointF(x, y);
            }
            // 折线下方渐隐的面积，比一根裸折线更有层次；终点用静态小圆点，不再脉动闪烁。
            using (var area = new GraphicsPath())
            {
                area.AddLines(pts);
                area.AddLine(pts[n - 1].X, r.Bottom, pts[0].X, r.Bottom);
                area.CloseFigure();
                using (var lg = new LinearGradientBrush(
                    new RectangleF(r.Left, r.Top, Math.Max(1, r.Width), Math.Max(2, r.Height)),
                    Color.FromArgb(54, c), Color.FromArgb(0, c), 90f))
                    g.FillPath(lg, area);
            }
            using (var pen = new Pen(Color.FromArgb(212, c), 1.6f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLines(pen, pts);
            var last = pts[n - 1];
            using (var b = new SolidBrush(Color.FromArgb(54, c)))
                g.FillEllipse(b, last.X - 4.5f, last.Y - 4.5f, 9f, 9f);
            using (var b = new SolidBrush(c))
                g.FillEllipse(b, last.X - 2f, last.Y - 2f, 4f, 4f);
        }

        private static void PushHist(List<int> list, int v)
        {
            list.Add(v < 0 ? 0 : Math.Min(100, v));
            if (list.Count > 26) list.RemoveAt(0);
        }

        // ---------- 传送门 ----------
        private void RefreshPortalView()
        {
            _portalView.Clear();
            var snap = PortalHub.Snapshot();
            int max = Math.Max(0, snap.Count - 3);
            if (_portalScroll > max) _portalScroll = max;
            if (_portalScroll < 0) _portalScroll = 0;
            for (int i = _portalScroll; i < snap.Count && _portalView.Count < 3; i++) _portalView.Add(snap[i]);
        }

        /// <summary>托盘菜单用的兜底清空：卡片上的按钮点不到时也能把暂存清干净。</summary>
        internal void ClearPortalNow()
        {
            PortalHub.Clear();
            RefreshPortalView();
            if (_kind == Kind.Portal) Collapse();
            InvalidateIsland();
        }

        private static string FmtBytes(long b)
        {
            if (b < 1024) return b + " B";
            double kb = b / 1024.0;
            if (kb < 1024) return kb.ToString("F0") + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return mb.ToString("F1") + " MB";
            return (mb / 1024.0).ToString("F2") + " GB";
        }

        private static string ExtTag(string name)
        {
            try
            {
                string ext = Path.GetExtension(name ?? "").TrimStart('.').ToUpperInvariant();
                if (ext.Length == 0) return "·";
                return ext.Length > 3 ? ext.Substring(0, 3) : ext;
            }
            catch { return "·"; }
        }

        /// <summary>
        /// 投放槽的四角 L 标：比虚线框更像“一个能装东西的槽”，也不会在深色卡面上发灰。
        /// </summary>
        private static void DrawPortalCorners(Graphics g, Rectangle box, Color accent)
        {
            using (var pen = new Pen(Color.FromArgb(205, accent), 1.6f))
            {
                int L = 9, pad = 4;
                g.DrawLine(pen, box.Left + pad, box.Top + pad, box.Left + pad + L, box.Top + pad);
                g.DrawLine(pen, box.Left + pad, box.Top + pad, box.Left + pad, box.Top + pad + L);
                g.DrawLine(pen, box.Right - pad, box.Top + pad, box.Right - pad - L, box.Top + pad);
                g.DrawLine(pen, box.Right - pad, box.Top + pad, box.Right - pad, box.Top + pad + L);
                g.DrawLine(pen, box.Left + pad, box.Bottom - pad, box.Left + pad + L, box.Bottom - pad);
                g.DrawLine(pen, box.Left + pad, box.Bottom - pad, box.Left + pad, box.Bottom - pad - L);
                g.DrawLine(pen, box.Right - pad, box.Bottom - pad, box.Right - pad - L, box.Bottom - pad);
                g.DrawLine(pen, box.Right - pad, box.Bottom - pad, box.Right - pad, box.Bottom - pad - L);
            }
        }

        /// <summary>
        /// 悬停文件的真实图标预览列（最多 4 个，第 5 个起显示 +N）。
        /// 返回图标列底部 y；没有可画图标时返回 0。
        /// </summary>
        private int DrawPortalHoverIcons(Graphics g, Rectangle box)
        {
            var accent = Mono;
            var paths = _portalHoverPaths;
            int n = paths?.Length ?? 0;
            if (n <= 0) return 0;
            int show = Math.Min(4, n);
            int sz = Math.Min(34, Math.Max(22, box.Height / 3));
            int step = (int)(sz * 0.82f);
            int totalW = sz + (show - 1) * step;
            int x0 = box.X + Math.Max(6, (box.Width - totalW) / 2);
            int cy = box.Y + sz / 2 + 4;
            for (int i = 0; i < show; i++)
            {
                string p = paths[i];
                bool dir = false;
                try { dir = Directory.Exists(p); } catch { }
                var bmp = ShellIcons.Get(p, dir);
                var dst = new Rectangle(x0 + i * step, cy - sz / 2, sz, sz);
                if (bmp != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(bmp, dst);
                }
                else
                {
                    using (var b = new SolidBrush(Color.FromArgb(40, 255, 255, 255)))
                        DrawRound(g, b, dst, 7);
                }
            }
            if (n > show)
            {
                int bw = 38;
                var badge = new Rectangle(box.Right - bw - 8, cy - 9, bw, 18);
                using (var b = new SolidBrush(Color.FromArgb(46, 255, 255, 255)))
                    DrawRound(g, b, badge, 9);
                using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    Txt(g, "+" + (n - show), _fSmall, Color.FromArgb(238, accent), badge, sfC);
            }
            return cy + sz / 2;
        }

        /// <summary>
        /// 边缘鼓包：文件拖到岛边时，最近的一条边被“吸”出一个圆润的包，
        /// 并有一道凝光沿边跟着指针滑动。必须画在卡面之前——画在之后会被
        /// RoundPath 裁掉，只剩卡内的一条弧。
        /// </summary>
        private void DrawPortalBulge(Graphics g, Rectangle r, Point lp, Color accent)
        {
            if (r.Width < 80 || r.Height < 24) return;
            int dl = lp.X - r.Left, dr = r.Right - lp.X;
            int dt = lp.Y - r.Top, db = r.Bottom - lp.Y;
            // 底边不参与：那里是文件列表，被顶变形会让人以为排版坏了。
            int side;
            int dist;
            float along;
            float edgeLen;
            if (dt <= dl && dt <= dr && dt <= db) { side = 2; dist = Math.Max(0, dt); along = lp.X - r.Left; edgeLen = r.Width; }
            else if (dl <= dr && dl <= db) { side = 0; dist = Math.Max(0, dl); along = lp.Y - r.Top; edgeLen = r.Height; }
            else if (dr <= db) { side = 1; dist = Math.Max(0, dr); along = lp.Y - r.Top; edgeLen = r.Height; }
            else return;

            // 距离衰减：150px 内开始有反应，贴边最强；平方衰减让近处更“黏”。
            float k = 1f - Math.Min(1f, dist / 150f);
            k *= k;
            if (k < 0.03f) return;

            float bulge = 13f * k;
            float half = Math.Min(48f, edgeLen * 0.24f);
            float c = Math.Max(half + 4, Math.Min(edgeLen - half - 4, along));

            // 关键：画“从卡边拉出去的月牙”，不是贴一个椭圆。
            // 路径起点和终点都落在卡边上，填色用卡面同色——看起来才是同一块
            // 材质被文件吸起来，而不是卡角长了一个黑瘤。
            using (var path = new GraphicsPath())
            {
                if (side == 0)
                {
                    path.AddBezier(new PointF(r.Left, c - half),
                        new PointF(r.Left - bulge * 1.7f, c - half * 0.5f),
                        new PointF(r.Left - bulge * 1.7f, c + half * 0.5f),
                        new PointF(r.Left, c + half));
                    path.AddLine(r.Left, c + half, r.Left, c - half);
                }
                else if (side == 1)
                {
                    path.AddBezier(new PointF(r.Right, c - half),
                        new PointF(r.Right + bulge * 1.7f, c - half * 0.5f),
                        new PointF(r.Right + bulge * 1.7f, c + half * 0.5f),
                        new PointF(r.Right, c + half));
                    path.AddLine(r.Right, c + half, r.Right, c - half);
                }
                else
                {
                    path.AddBezier(new PointF(c - half, r.Top),
                        new PointF(c - half * 0.5f, r.Top - bulge * 1.7f),
                        new PointF(c + half * 0.5f, r.Top - bulge * 1.7f),
                        new PointF(c + half, r.Top));
                    path.AddLine(c + half, r.Top, c - half, r.Top);
                }
                path.CloseFigure();
                // 不用卡面色填充：卡面是“渐变 + 环境光”，Shade().Top 取到的是
                // 最深的底色，铺到卡外会变成一块黑瘤。改用半透明白——看起来是
                // 同一块玻璃被拉薄、边缘被光顶起来，叠在深色卡上也不会发黑。
                using (var b = new SolidBrush(Color.FromArgb((int)(52 * k), 255, 255, 255)))
                    g.FillPath(b, path);
                using (var pen = new Pen(Color.FromArgb((int)(108 * k), accent), 1.2f)) g.DrawPath(pen, path);
            }

            int a = (int)(150 * k);
            if (a <= 8) return;
            using (var b = new LinearGradientBrush(
                new RectangleF(c - half, r.Top - 2, Math.Max(8f, half * 2), Math.Max(4f, r.Height + 4)),
                Color.FromArgb(0, accent), Color.FromArgb(0, accent), LinearGradientMode.Horizontal))
            {
                b.InterpolationColors = new ColorBlend
                {
                    Colors = new[] { Color.FromArgb(0, accent), Color.FromArgb(a, accent), Color.FromArgb(0, accent) },
                    Positions = new[] { 0f, 0.5f, 1f }
                };
                if (side == 2) g.FillRectangle(b, c - half, r.Top - 1.2f, half * 2, 2.2f);
                else if (side == 0) g.FillRectangle(b, r.Left - 1.2f, c - half, 2.2f, half * 2);
                else g.FillRectangle(b, r.Right - 1f, c - half, 2.2f, half * 2);
            }
        }

        private void DrawPortal(Graphics g, Rectangle r)
        {
            RefreshPortalView();
            var accent = Mono;
            var c1 = Color.FromArgb(240, 242, 248);
            var c2 = Color.FromArgb(152, 160, 172);

            // 左侧：一扇门 + 向外箭头，表示“文件从这里进出”。
            // 松手瞬间门先胀后收：ColorOS 的“受力挤压—灵动回弹”，
            // 也让“文件被吞进去”有一个落点，而不是静默消失。
            long nowFx = Environment.TickCount64;
            double pop = 0;
            if (_portalSwallowAt > 0)
            {
                double tp = (nowFx - _portalSwallowAt) / 300.0;
                if (tp >= 0 && tp < 1) pop = Math.Sin(Math.PI * tp);
            }
            var tile = new Rectangle(14, 12, 32, 32);
            var stTile = g.Save();
            float tileScale = 1f + (float)(0.24 * pop);
            g.TranslateTransform(tile.X + 16f, tile.Y + 16f);
            g.ScaleTransform(tileScale, tileScale);
            g.TranslateTransform(-(tile.X + 16f), -(tile.Y + 16f));
            using (var b = new SolidBrush(Color.FromArgb(30, 34, 41))) DrawRound(g, b, tile, 10);
            using (var pen = new Pen(Color.FromArgb(92, 100, 112), 1)) DrawRound(g, pen, tile, 10);
            // ui179：和常驻徽标同一枚“托盘落入”矢量图标，替换之前不对称的门拱+斜箭头。
            IslandGlyphs.TrayIn(g, new RectangleF(tile.X + 6f, tile.Y + 6f, 20f, 20f), Color.FromArgb(240, accent));
            g.Restore(stTile);

            Txt(g, "暂存", _fBold, c1, new Rectangle(56, 9, Math.Max(1, r.Width - 150), 20));
            string sub = _portalDropActive
                ? ("松手即收进传送门" + (_portalDropCount > 1 ? " · " + _portalDropCount + " 项" : ""))
                : (_portalView.Count == 0
                    ? "把文件或文件夹拖到岛上暂存"
                    : (PortalHub.Count + " 个文件 · 共 " + FmtBytes(PortalHub.TotalBytes)));
            Txt(g, sub, _fSmall, _portalDropActive ? Color.FromArgb(240, accent) : c2,
                new Rectangle(56, 31, Math.Max(1, r.Width - 160), 16));

            // 松手吸入：图标从指针位置飞进门里（220ms，带上抛弧线），
            // 落地时门里荡开一圈涟漪。这是“把图标塞进去”的最后一帧证据。
            if (_portalSwallowAt > 0 && _portalSwallowPaths != null && _portalSwallowPaths.Length > 0)
            {
                double st = (nowFx - _portalSwallowAt) / 220.0;
                if (st >= 0 && st < 1)
                {
                    const int cxT = 30, cyT = 28;
                    var p0 = new Point(r.Width / 2, 60);
                    if (_portalDropPtSet)
                    {
                        var vrS = VisualRect();
                        float scS = _uiScale > 0.01f ? _uiScale : 1f;
                        p0 = new Point((int)((_portalDropPt.X - vrS.Left) / scS),
                                       (int)((_portalDropPt.Y - vrS.Top) / scS));
                    }
                    int nFly = Math.Min(3, _portalSwallowPaths.Length);
                    // 起点不能留在卡面里：文件是放在标题/行上的，直接从那里起飞
                    // 会有一帧图标压着文字，看起来就是“元素重叠”。先推到最近边外。
                    if (p0.X > 8 && p0.X < r.Width - 8 && p0.Y > 8 && p0.Y < r.Height - 8)
                    {
                        int dl0 = p0.X, dr0 = r.Width - p0.X, dt0 = p0.Y, db0 = r.Height - p0.Y;
                        int mn = Math.Min(Math.Min(dl0, dr0), Math.Min(dt0, db0));
                        if (mn == dl0) p0.X = -6;
                        else if (mn == dr0) p0.X = r.Width + 6;
                        else if (mn == dt0) p0.Y = -6;
                        else p0.Y = r.Height + 6;
                    }
                    for (int i = 0; i < nFly; i++)
                    {
                        double tt = Math.Max(0, Math.Min(1, st * 1.15 - i * 0.16));
                        float e = (float)(tt * tt * (3 - 2 * tt));
                        float x = p0.X + (cxT - p0.X) * e;
                        float y = p0.Y + (cyT - p0.Y) * e - (float)(Math.Sin(Math.PI * e) * 22);
                        // 中段就收到很小很淡：门在卡内左上，飞行必然经过列表行，
                        // 只有让碎片在 1/3 路程后迅速缩成小点，才不会看到图标
                        // 压着文件名走。
                        int sz = 26 - (int)(20 * e);
                        float fade = 1f - (float)Math.Pow(e, 1.1) * 0.95f;
                        bool dir = false;
                        try { dir = Directory.Exists(_portalSwallowPaths[i]); } catch { }
                        var fb = ShellIcons.Get(_portalSwallowPaths[i], dir);
                        if (fb != null)
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            DrawImageAlpha(g, fb, new Rectangle((int)x - sz / 2, (int)y - sz / 2, sz, sz), fade);
                        }
                    }
                    double rp = Math.Min(1, st * 1.5);
                    if (rp > 0.35)
                    {
                        float rr = (float)(6 + 24 * (rp - 0.35) / 0.65);
                        int aa = (int)(120 * (1 - (rp - 0.35) / 0.65));
                        if (aa > 4)
                            using (var pen = new Pen(Color.FromArgb(aa, accent), 1.4f))
                                g.DrawEllipse(pen, cxT - rr, cyT - rr, rr * 2, rr * 2);
                    }
                }
            }

            // 有东西悬在岛上但还没松手：整卡描一圈亮边，明确“这里能放”。
            if (_portalDropActive && _portalView.Count > 0)
            {
                using (var pen = new Pen(Color.FromArgb(170, accent), 1.4f))
                    DrawRound(g, pen, new Rectangle(1, 1, Math.Max(1, r.Width - 2), Math.Max(1, r.Height - 2)), 22);
            }

            _portalRows.Clear();
            _portalDelRects.Clear();
            _portalClearRect = Rectangle.Empty;
            _portalMoreRect = Rectangle.Empty;
            if (_portalView.Count == 0)
            {
                if (_portalDropActive)
                {
                    // 投放槽：不再是“虚线框 + 一句话”，而是一个真能装东西的凹槽——
                    // 实心浅色底、四角 L 标、以及悬停文件的真实图标预览列。
                    var box = new Rectangle(12, 46, Math.Max(60, r.Width - 24), Math.Max(40, r.Height - 58));
                    using (var b = new SolidBrush(Color.FromArgb(22, accent))) DrawRound(g, b, box, 14);
                    using (var pen = new Pen(Color.FromArgb(150, accent), 1.2f)) DrawRound(g, pen, box, 14);
                    DrawPortalCorners(g, box, accent);
                    int iconBottom = DrawPortalHoverIcons(g, box);
                    int ty = iconBottom > 0 ? iconBottom + 2 : box.Y + (box.Height - 18) / 2;
                    using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        Txt(g, _portalDropCount > 1 ? "松手把 " + _portalDropCount + " 个一起收进来" : "松手就收进来",
                            _fSmall, Color.FromArgb(242, accent),
                            new Rectangle(box.X, ty, box.Width, Math.Max(16, box.Bottom - ty - 2)), sfC);
                    return;
                }
                Txt(g, "把文件或文件夹拖到岛上暂存", _fSmall, c2,
                    new Rectangle(16, r.Height - 30, Math.Max(1, r.Width - 32), 16));
                return;
            }

            // 用“当前屏幕上的真实壳”而不是目标矩形判断可见范围：
            // 动画中 _grow 已经到 1 时壳可能还差几帧没长到位，按目标宽度画
            // 会让清空按钮/底注在中间帧被壳边裁掉半截。
            var vr = VisualRect();
            float sc = _uiScale > 0.01f ? _uiScale : 1f;
            // ui209：双独立卡离屏渲染时，可见范围是这张 Portal 卡自己的尺寸，不是整组高度。
            int visW = _detachCardW > 0 ? _detachCardW : (int)(vr.Width / sc);
            int visH = _detachCardH > 0 ? _detachCardH : (int)(vr.Height / sc);
            if (visH < 46) visH = 46;
            _portalClearRect = Rectangle.Empty;
            if (visW >= 250)
            {
                var clr = new Rectangle(r.Width - 62, 11, 50, 22);
                // 命中区比视觉胶囊大一圈：圆角小按钮在手点上经常“点边缘不响”，
                // 4px 的宽容度能救回大部分投诉，视觉尺寸保持不变。
                _portalClearRect = new Rectangle(r.Width - 70, 5, 66, 34);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                // ui179：幽灵胶囊按钮（细亮边 + 文字），不再是灰色实心方块。
                using (var pen = new Pen(Color.FromArgb(74, 238, 242, 248), 1f)) DrawRound(g, pen, clr, 11);
                using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    Txt(g, "清空", _fSmall, Color.FromArgb(224, 232, 244), clr, sfC);
            }

            int rowH = 24;
            int top = 52;
            // 行跟着“当前可见高度”一条条露出来：按目标高度算行数会把三行
            // 先画在还没长开的壳里，下沿被裁成半截字。
            int fit = (visH - top - 26) / rowH;
            // 高度刚够放一行时先露一条，别让中间帧出现“只有标题的空卡”。
            if (fit <= 0 && visH >= 96 && _portalView.Count > 0) fit = 1;
            int shown = Math.Min(3, Math.Min(_portalView.Count, Math.Max(0, fit)));
            bool hovOn = Environment.TickCount64 >= _portalHoverHoldUntil;
            for (int i = 0; i < shown; i++)
            {
                var it = _portalView[i];
                var row = new Rectangle(10, top + i * rowH, Math.Max(60, r.Width - 20), rowH - 2);
                _portalRows.Add(row);
                if (i == _portalHover && hovOn)
                {
                    using (var b = new SolidBrush(Color.FromArgb(24, 255, 255, 255))) DrawRound(g, b, row, 9);
                }
                var chip = new Rectangle(row.X + 2, row.Y + 1, 22, 22);
                // 行首放真实文件图标：这是“收进来的是一份文件”最直接的证据。
                // 取不到图标时才退回原来的扩展名文字 chip。
                string iconPath = "";
                try { iconPath = !string.IsNullOrEmpty(it.CachePath) ? it.CachePath : it.Source; } catch { }
                var fileIcon = string.IsNullOrEmpty(iconPath) ? null : ShellIcons.Get(iconPath, it.IsFolder);
                if (fileIcon != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(fileIcon, new Rectangle(chip.X + 1, chip.Y + 1, 20, 20));
                }
                else
                {
                    using (var b = new SolidBrush(Color.FromArgb(34, 39, 47))) DrawRound(g, b, chip, 6);
                    using (var pen = new Pen(Color.FromArgb(72, 80, 92), 1)) DrawRound(g, pen, chip, 6);
                    using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip })
                        Txt(g, it.IsFolder ? "DIR" : ExtTag(it.Name), _fChip,
                            it.IsFolder ? Color.FromArgb(240, accent) : Color.FromArgb(204, 212, 224), chip, sfC);
                }
                Txt(g, it.Name, _fNormal, c1,
                    new Rectangle(row.X + 31, row.Y + 2, Math.Max(40, row.Width - 143), 18));
                using (var sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Near })
                    TxtNum(g, FmtBytes(it.Size), _fSmall, c2,
                        new Rectangle(row.Right - 96, row.Y + 3, 68, 16), sfR);
                // 行尾删除：只在鼠标停在该行时出现，平时不抢文件名的地方。
                var del = new Rectangle(row.Right - 24, row.Y + 2, 18, 18);
                _portalDelRects.Add(del);
                if (i == _portalHover && hovOn)
                {
                    float cx = del.X + del.Width / 2f, cy = del.Y + del.Height / 2f;
                    using (var pen = new Pen(Color.FromArgb(210, 176, 186, 200), 1.4f))
                    {
                        g.DrawLine(pen, cx - 3.5f, cy - 3.5f, cx + 3.5f, cy + 3.5f);
                        g.DrawLine(pen, cx + 3.5f, cy - 3.5f, cx - 3.5f, cy + 3.5f);
                    }
                }
            }
            // 分页：卡里固定 3 行，第 4 个起要翻页；这一行本身是热区，点一下翻下一页。
            int moreCount = PortalHub.Count - (_portalScroll + shown);
            if (shown > 0 && moreCount > 0)
            {
                var more = new Rectangle(14, top + shown * rowH - 1, Math.Max(1, r.Width - 28), 14);
                _portalMoreRect = more;
                int pages = Math.Max(1, (PortalHub.Count + 2) / 3);
                Txt(g, "+" + moreCount + " 个 · 点击翻页 " + (_portalScroll / 3 + 1) + "/" + pages, _fSmall, c2, more);
            }
            else if (shown > 0 && _portalScroll > 0)
            {
                var more = new Rectangle(14, top + shown * rowH - 1, Math.Max(1, r.Width - 28), 14);
                _portalMoreRect = more;
                Txt(g, "回到第 1 页", _fSmall, c2, more);
            }
            if (visH >= 142)
            {
                // 拖出结果优先占这行：成功 / 被目标拒绝都直接写出来，2.6 秒后回到常规提示。
                bool tipOn = _portalTip != null && Environment.TickCount64 < _portalTipUntil;
                if (_portalDropActive)
                {
                    // 悬停时底部换成为“松手就收进来”，右侧排最多 3 个 16px 预览图标，
                    // 让“即将收进来的是哪几个文件”在松手前就能看见。
                    Txt(g, _portalDropCount > 1 ? "松手一起收进来 · " + _portalDropCount + " 个" : "松手就收进来",
                        _fSmall, Color.FromArgb(238, accent),
                        new Rectangle(14, r.Height - 19, Math.Max(1, r.Width - 78), 14));
                    int nPrev = Math.Min(3, _portalHoverPaths?.Length ?? 0);
                    int ix = r.Right - 22;
                    for (int pi = nPrev - 1; pi >= 0; pi--)
                    {
                        bool pdir = false;
                        try { pdir = Directory.Exists(_portalHoverPaths[pi]); } catch { }
                        var pfb = ShellIcons.Get(_portalHoverPaths[pi], pdir);
                        if (pfb != null) g.DrawImage(pfb, new Rectangle(ix, r.Height - 20, 16, 16));
                        ix -= 18;
                    }
                }
                else
                {
                    Txt(g, tipOn ? _portalTip : "按住一行拖到桌面即复制 · 点行定位 · 悬停行点 × 删除",
                        _fSmall, tipOn ? Color.FromArgb(238, accent) : Color.FromArgb(176, 184, 196),
                        new Rectangle(14, r.Height - 19, Math.Max(1, r.Width - 28), 14));
                }
            }
        }

        private int HitPortalRow(Point lp)
        {
            for (int i = 0; i < _portalRows.Count; i++)
                if (_portalRows[i].Contains(lp)) return i;
            return -1;
        }

        private static void DrawRound(Graphics g, Brush b, Rectangle r, int radius)
        {
            using (var path = new GraphicsPath())
            {
                int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
                if (d <= 2) { g.FillRectangle(b, r); return; }
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                g.FillPath(b, path);
            }
        }

        private static void DrawRound(Graphics g, Pen pen, Rectangle r, int radius)
        {
            using (var path = new GraphicsPath())
            {
                int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
                if (d <= 2) { g.DrawRectangle(pen, r); return; }
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                g.DrawPath(pen, path);
            }
        }

        private static string Inits(string s)
        {
            if (string.IsNullOrEmpty(s)) return "?";
            return s.Substring(0, 1).ToUpperInvariant();
        }

        internal void Notify(string app, string title, string body, IntPtr hwnd)
        {
            Mods.Raise("notify", new NotifyItem { App = app, Title = title, Body = body, Hwnd = hwnd });
        }
    }
}



















