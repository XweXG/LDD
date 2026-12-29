// File: Notify/AiWatch.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace LDD
{
    /// <summary>
    /// ui188：其它 AI 软件「思考 / 执行到哪一步」自动探测，结果以 AiItem（Mode="live"）送入灵动岛。
    /// ui190：补全「边想边搜」多阶段推进——阶段化（思考/搜索/阅读/分析/生成/执行）、
    ///        每秒计时推进、无状态行时的推理流与宽限保持、完成信号识别、更多中英文状态词。
    ///
    /// 探测方式（只读、不发送任何输入）：
    ///  1) EnumWindows 枚举目标进程（或浏览器/Electron 宿主里标题命中 AI 名称）的可见顶层窗口；
    ///     同一进程的多个窗口全部采样（例：豆包主窗口 + 桌面操作状态浮层）。
    ///  2) 每个窗口：UIA 有界广度遍历（最多 700 个文本 / 120 个按钮、1.5 秒超时）+ 按钮定向查找
    ///     （停止生成/Stop generating 等按钮是网页版最可靠的“正在生成”信号）+ Win32 子窗口文本 + ProgressBar。
    ///     同时计算整窗文本指纹（长度 + FNV 哈希），用于判断“推理文本仍在流式增长”。
    ///  3) 只保留「状态样式」的短文本，聊天正文不会当作状态行，也不落盘；只取窗口文本哈希用于活跃判断。
    ///
    /// ui193：刘海拉长重构后保持 AI 状态采集不变。
    /// ui194：收紧识别精度——只采信可见主窗口有效内容区（排除左侧侧栏、菜单/标签/工具栏、离屏节点、后台浮窗、
    ///        模式切换按钮文字）的文本/按钮/进度条；逐窗独立取证、弱状态（思考中/搜索中…）需底部锚定；
    ///        正文指纹只统计有效内容区节点，避免无关界面元素把普通页面/空闲窗口误判成正在思考或无限续期。
    ///
    /// 状态机：连续 2 次命中才进入 working；working 期间阶段切换立即上报，同阶段每秒随计时推进上报一次（ttlMs=9000）；
    /// 状态行消失但窗口仍在且（仍在流式输出 或 尚在宽限期内）时继续保持工作并转入下一阶段（搜索→深入思考），
    /// 不会在搜索结束后两秒就误判“思考结束”；窗口关闭/最小化连续 3 次消失或明确完成信号才收尾。
    /// </summary>
    internal static class AiWatch
    {
        private sealed class Target
        {
            public string App;
            public string[] Procs;      // 进程名（小写，可前缀匹配）
            public string[] TitleKeys;  // 浏览器/Electron 标题命中键（小写）
            public string[] Hosts;      // ui195：网页版允许的地址栏域名（后缀匹配），空=不做域名约束
        }

        private sealed class Sample
        {
            public bool Working;
            public string Task = "";
            public string Step = "";          // 状态原文（不含本地计时）
            public string StatusLine = "";    // 命中“活跃状态行”的原文（如 正在搜索网页…）
            public string Phase = "";         // think / search / read / analyze / generate / execute / work
            public int Progress = -1;
            public int StepIndex;
            public int StepTotal;
            public string Raw = "";
            public bool StopBtn;
            public string StopName = "";
            public string Summary = "";       // 仅最终摘要：已深度思考（用时 24 秒）/ Thought for 12s
            public int SummarySec = -1;
            public string RefInfo = "";       // 找到 14 篇参考资料 / 引用 7 篇资料作为参考
            public bool ThoughtDone;          // 已完成思考 / 思考完成
            public bool Complete;             // 明确的完成行（已完成 / Done），不含“已完成思考”
            public string CompleteText = "";
            public double StatusNy = -1, StepNy = -1, CompleteNy = -1;
            public string Fingerprint = "";   // 整窗文本指纹（hash:chars:longTexts）
            public string FpBody = "";        // 正文指纹：只混入长度 ≥20 的 Text 节点（推理/回答正文），过滤计时器、光标等短文本噪声
            public int FpChars;               // 全部 Text 字符数
            // ui195：计时与诊断字段
            public string LiveTimerText = ""; // 进行中计时原文：深度求索中，用时 24 秒 / Thinking... 12s
            public double LiveTimerSec = -1;  // 客户端进行中计时（秒）
            public string TimerPhase = "";    // 计时行自身暗示的阶段（think/search/...）
            public string Host = "";          // 浏览器地址栏域名（仅诊断/拦截用）
            public bool HostBlocked;          // 域名不属于当前 AI 产品
            public string ScanScope = "";     // window / document
            public string Reject = "";        // 关键拒绝理由（诊断）
            // ui221：豆包 Agent 任务结束头“已处理 X 分 Y 秒”+ 与状态行同排的具体步骤标题（如“明确白膜抠取要求”）
            public bool DoubaoDoneHeader;
            public string StatusDetail = "";
        }

        private sealed class Track
        {
            public int Miss;
            public int Hits;
            public int CompleteHits;
            public bool Working;
            public string LastTask = "";
            public string LastStep = "";
            public string LastStepBase = "";
            public string PhaseBase = "";
            public string LastPhase = "";
            public int LastProgress = -1;
            public int LastStepIndex;
            public int LastStepTotal;
            public long LastEmitAt;
            public long DoneHoldUntil;
            public long PhaseStart;
            public long LastHardAt;
            public long LastChangeAt;
            public int PhaseCount;
            public int LastElapsedSec = -1;
            public int LastTimerSec = -1;
            public string LastFingerprint = "";
            public string LastFpBody = "";
            public int LastFpChars;
            public double LastStatusNy = -1;
            public double LastStepNy = -1;
            public string StateName = "idle";
            public string LastIconPath = "";
            public bool Foreground;
            public int NoStatusTicks;
            // ui195：计时锚点、客户端计时与活性/候选闸
            public long TaskStartMono;
            public double AnchorSec = -1;
            public long AnchorMono;
            public bool AnchorFromApp;
            public double LastSrcSec = -1;
            public double LastAppSec = -1;
            public int FinalElapsedSec = -1;
            public string LastStatusCore = "";
            public string LastTimerSig = "";
            public string LastCandidateStatus = "";
            public string LastCandidateTimer = "";
            public string LastCandidateBody = "";
            public int LastCandidateProgress = -1;
            public int CandidateHits;
            public bool CandidateFresh;
            public long CandidateSince;
            public long LastStateChangeAt;
            public int FinalSrcSec = -1;
            public string LastHost = "";
            public string LastReject = "";
            public string LastScope = "";
            // ui221：任务开始时窗口里已经存在的旧“已处理…”摘要，防止把上一轮完成头当成本轮完成。
            public string InitialFinalSummary = "";
            public string LastStatusDetail = "";
        }

        private sealed class Item
        {
            public string Text = "";
            public bool Button;
            // ui194：只有位于主窗口有效内容区、脱离侧栏/菜单/工具栏且可见的短文本才进入判定；
            // Tail 由视觉纵坐标排序得出（不是 UIA DOM 下标），避免把侧栏历史/旧消息正文当当前状态。
            public bool Tail = true;
            public double Nx, Ny;         // 相对窗口的归一化中心坐标（0..1）
            public double Bottom = 0.5;   // 相对窗口的归一化底边（0..1）
            public bool Topmost = true;   // ui195：按钮中心点是否真的处于该窗口顶层（防被弹窗盖住的假按钮）
        }

        private struct RectD
        {
            public double L, T, R, B;
            public double W { get { return R - L; } }
            public double H { get { return B - T; } }
        }

        // 顺序即抢占优先级：DeepSeek、ChatGPT 最优先，其后豆包与其它全部 AI 软件。
        private static readonly Target[] Targets = new[]
        {
            new Target { App = "DeepSeek", Procs = new[] { "deepseek" }, TitleKeys = new[] { "deepseek" } },
            new Target { App = "DeepSeek 启境版", Procs = new[] { "dsh", "deepseekharness" }, TitleKeys = new[] { "deepseek 启境", "dsh" } },
            new Target { App = "ChatGPT", Procs = new[] { "chatgpt", "openai" }, TitleKeys = new[] { "chatgpt", "openai" } },
            new Target { App = "豆包", Procs = new[] { "doubao" }, TitleKeys = new[] { "豆包", "doubao" } },
            new Target { App = "Kimi", Procs = new[] { "kimi", "moonshot" }, TitleKeys = new[] { "kimi", "moonshot" } },
            new Target { App = "通义千问", Procs = new[] { "qwen", "qianwen", "tongyi" }, TitleKeys = new[] { "通义", "千问", "qwen" } },
            new Target { App = "腾讯元宝", Procs = new[] { "yuanbao" }, TitleKeys = new[] { "元宝", "yuanbao" } },
            new Target { App = "文心一言", Procs = new[] { "wenxin", "ernie", "yiyan" }, TitleKeys = new[] { "文心", "yiyan" } },
            new Target { App = "讯飞星火", Procs = new[] { "xinghuo", "sparkdesk" }, TitleKeys = new[] { "星火", "讯飞星火" } },
            new Target { App = "智谱清言", Procs = new[] { "zhipu", "chatglm", "qingyan" }, TitleKeys = new[] { "智谱", "清言", "chatglm" } },
            new Target { App = "扣子", Procs = new[] { "coze" }, TitleKeys = new[] { "扣子", "coze" } },
            new Target { App = "Claude", Procs = new[] { "claude", "anthropic" }, TitleKeys = new[] { "claude" } },
            new Target { App = "Gemini", Procs = new[] { "gemini" }, TitleKeys = new[] { "gemini" } },
            new Target { App = "Grok", Procs = new[] { "grok" }, TitleKeys = new[] { "grok" } },
            new Target { App = "Copilot", Procs = new[] { "copilot" }, TitleKeys = new[] { "copilot" } },
            new Target { App = "Perplexity", Procs = new[] { "perplexity" }, TitleKeys = new[] { "perplexity" } },
            new Target { App = "Mistral", Procs = new[] { "mistral", "lechat" }, TitleKeys = new[] { "mistral", "le chat" } },
            new Target { App = "Poe", Procs = new[] { "poe" }, TitleKeys = new[] { "poe" } },
            new Target { App = "Monica", Procs = new[] { "monica" }, TitleKeys = new[] { "monica" } },
            new Target { App = "Sider", Procs = new[] { "sider" }, TitleKeys = new[] { "sider" } },
            new Target { App = "Cursor", Procs = new[] { "cursor" }, TitleKeys = new[] { "cursor" } },
            new Target { App = "Windsurf", Procs = new[] { "windsurf" }, TitleKeys = new[] { "windsurf" } },
            new Target { App = "Cherry Studio", Procs = new[] { "cherrystudio", "cherry" }, TitleKeys = new[] { "cherry studio" } },
            new Target { App = "Chatbox", Procs = new[] { "chatbox" }, TitleKeys = new[] { "chatbox" } },
            new Target { App = "LM Studio", Procs = new[] { "lmstudio", "lms" }, TitleKeys = new[] { "lm studio" } },
            new Target { App = "Ollama", Procs = new[] { "ollama" }, TitleKeys = new[] { "ollama" } }
        };

        private static readonly HashSet<string> Browsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "360se", "360chrome", "qqbrowser", "arc"
        };

        // ui195：浏览器网页版允许的域名（按后缀匹配）。只有读到地址栏域名且明确不属于该产品时才否决；
        // 读不到地址栏时不强行否决，保留标题+结构兜底，避免新版浏览器 UIA 变化导致全部失灵。
        private static readonly Dictionary<string, string[]> AllowedHosts = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "DeepSeek", new[] { "deepseek.com" } },
            { "DeepSeek 启境版", new[] { "deepseek.com" } },
            { "ChatGPT", new[] { "chatgpt.com", "chat.com", "openai.com" } },
            { "豆包", new[] { "doubao.com" } },
            { "Kimi", new[] { "kimi.com", "kimi.moonshot.cn", "moonshot.cn" } },
            { "通义千问", new[] { "tongyi.aliyun.com", "qianwen.com", "qianwen.aliyun.com", "tongyi.com" } },
            { "腾讯元宝", new[] { "yuanbao.tencent.com" } },
            { "文心一言", new[] { "yiyan.baidu.com", "wenxin.baidu.com" } },
            { "讯飞星火", new[] { "sparkdesk.com", "xinghuo.xfyun.cn", "xfyun.cn" } },
            { "智谱清言", new[] { "chatglm.cn", "zhipuai.cn", "bigmodel.cn" } },
            { "扣子", new[] { "coze.cn", "coze.com" } },
            { "Claude", new[] { "claude.ai", "claude.com" } },
            { "Gemini", new[] { "gemini.google.com" } },
            { "Grok", new[] { "grok.com", "x.ai" } },
            { "Copilot", new[] { "copilot.microsoft.com" } },
            { "Perplexity", new[] { "perplexity.ai" } },
            { "Mistral", new[] { "mistral.ai", "lechat.mistral.ai" } },
            { "Poe", new[] { "poe.com" } },
            { "Monica", new[] { "monica.im" } },
            { "Sider", new[] { "sider.ai" } }
        };

        private static bool HostAllowed(string app, string url)
        {
            string host = HostOf(url);
            if (host.Length == 0) return true;
            string[] list;
            if (!AllowedHosts.TryGetValue(app ?? "", out list) || list == null || list.Length == 0) return true;
            for (int i = 0; i < list.Length; i++)
            {
                string h = list[i];
                if (host == h || host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string HostOf(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "";
            try
            {
                Uri u;
                if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out u)) return (u.Host ?? "").ToLowerInvariant();
            }
            catch { }
            return "";
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, Track> Tracks = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        private static System.Threading.Timer _timer;
        private static volatile bool _enabled = true;
        private static int _busy;
        private static readonly object _probeGate = new object();
        private static readonly Dictionary<string, long> _probeStarts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private static string _owner = "";
        private static long _lastLogAt;

        // 过渡宽限：搜索/思考状态行消失但窗口仍在时，不立刻判完成。
        private const long GraceThinkMs = 12000;
        private const long GraceGenerateMs = 4500;
        private const long NoWindowGraceTicks = 3;
        private const long DoneHoldMs = 2600;   // 完成卡最短停留（期间其它 AI 等待，不抢归属）

        // ---------- 生命周期 ----------

        internal static void Start()
        {
            lock (Gate)
            {
                if (_timer != null) return;
                foreach (var tg in Targets)
                    if (!Tracks.ContainsKey(tg.App)) Tracks[tg.App] = new Track();
                Mods.Register("ai-watch", "其它 AI 软件思考/步骤探测");
                Mods.Set("ai-watch", MState.Ready, "DeepSeek·ChatGPT·豆包及全部 AI 软件 · 分阶段推进");
                _timer = new System.Threading.Timer(Tick, null, 3200, 900);
            }
        }

        internal static void Stop()
        {
            System.Threading.Timer t;
            lock (Gate) { t = _timer; _timer = null; }
            try { t?.Dispose(); } catch { }
        }

        internal static bool Enabled
        {
            get { return _enabled; }
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                Log.I("AiWatch " + (value ? "开启" : "关闭"));
                try { Mods.Set("ai-watch", value ? MState.Ready : MState.Disabled, value ? "DeepSeek·ChatGPT·豆包及全部 AI 软件 · 分阶段推进" : "已关闭"); } catch { }
            }
        }

        // ---------- 定时轮询 ----------

        private static void Tick(object state)
        {
            if (Interlocked.Exchange(ref _busy, 1) != 0) return;
            try { RunTick(); }
            catch (Exception ex) { LogThrottled("AiWatch 轮询异常：" + ex.Message); }
            finally { Interlocked.Exchange(ref _busy, 0); }
        }

        private sealed class WinInfo
        {
            public IntPtr Hwnd;
            public int Pid;
            public string Title = "";
            public string Proc = "";
            public bool Foreground;
        }

        private static void RunTick()
        {
            long now = Environment.TickCount64;
            if (!_enabled) return;

            // 1) 枚举可见顶层窗口，按目标应用分组。
            var winsByApp = new Dictionary<string, List<WinInfo>>(StringComparer.OrdinalIgnoreCase);
            var procNames = new Dictionary<int, string>();
            IntPtr fgRoot = Nat.GetForegroundWindow();
            if (fgRoot != IntPtr.Zero)
            {
                IntPtr r = Nat.GetAncestor(fgRoot, Nat.GA_ROOT);
                if (r != IntPtr.Zero) fgRoot = r;
            }
            uint fgPidU; Nat.GetWindowThreadProcessId(fgRoot, out fgPidU);
            int fgPid = (int)fgPidU;

            EnumWindows((h, l) =>
            {
                try
                {
                    if (!IsWindowVisible(h)) return true;
                    // ui221：被最小化的主窗（IsIconic）即使窗口矩形被移到 -21333 屏外也要保留，用来区分
                    // “应用只是最小化/被隐藏”与“应用退出/关闭”，避免最小化豆包 3 拍就被误判完成；
                    // 只过滤非最小化、完全位于显示器外的可见幽灵窗（如豆包离屏辅窗）。
                    bool iconicNow = IsIconic(h);
                    if (!iconicNow && MonitorFromWindow(h, 0) == IntPtr.Zero) return true;
                    uint pidU; GetWindowThreadProcessId(h, out pidU);
                    if (pidU == 0) return true;
                    int pid = (int)pidU;
                    string proc;
                    if (!procNames.TryGetValue(pid, out proc))
                    {
                        proc = "";
                        try { using (var p = Process.GetProcessById(pid)) proc = (p.ProcessName ?? "").ToLowerInvariant(); }
                        catch { }
                        procNames[pid] = proc;
                    }
                    if (proc.Length == 0 || proc == "ldd") return true;
                    var tb = new StringBuilder(512);
                    GetWindowText(h, tb, tb.Capacity);
                    string title = tb.ToString();
                    string app = Resolve(proc, title);
                    if (string.IsNullOrEmpty(app)) return true;
                    List<WinInfo> list;
                    if (!winsByApp.TryGetValue(app, out list)) { list = new List<WinInfo>(); winsByApp[app] = list; }
                    if (list.Count < 4) list.Add(new WinInfo { Hwnd = h, Pid = pid, Title = title, Proc = proc, Foreground = h == fgRoot });
                }
                catch { }
                return true;
            }, IntPtr.Zero);

            // 2) 采样各应用；前台 AI 优先。
            var samples = new Dictionary<string, Sample>(StringComparer.OrdinalIgnoreCase);
            var skippedApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var hiddenApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in winsByApp)
            {
                bool fg = false;
                for (int i = 0; i < kv.Value.Count; i++) if (kv.Value[i].Foreground) { fg = true; break; }
                bool skipped;
                Sample s = ProbeAppSafe(kv.Key, kv.Value, out skipped);
                if (skipped) { skippedApps.Add(kv.Key); continue; }
                if (s != null) samples[kv.Key] = s;
                else if (HasHiddenMainWindow(kv.Value)) hiddenApps.Add(kv.Key);
                Track tr;
                lock (Gate) Tracks.TryGetValue(kv.Key, out tr);
                if (tr != null) tr.Foreground = fg;
            }
            // 没有窗口的 AI（退出/关闭）按 miss 处理；被最小化到托盘而窗口不可见的也走 miss → 收尾。
            var order = new List<Target>(Targets);
            order.Sort((a, b) =>
            {
                bool fa = false, fb = false;
                lock (Gate)
                {
                    Track ta, tb2;
                    if (Tracks.TryGetValue(a.App, out ta)) fa = ta.Foreground;
                    if (Tracks.TryGetValue(b.App, out tb2)) fb = tb2.Foreground;
                }
                if (fa != fb) return fa ? -1 : 1;
                return Array.IndexOf(Targets, a).CompareTo(Array.IndexOf(Targets, b));
            });
            foreach (var tg in order)
            {
                // ui219：本轮扫描超时/进行中不当作“窗口消失”，保留原状态，避免一轮卡顿就把工作卡打完成或闪断。
                if (skippedApps.Contains(tg.App)) continue;
                // ui221：豆包主窗被最小化/被 DWM cloaked 时只是隐藏，不代表任务完成；保持工作态，恢复窗口后再取真实状态。
                if (hiddenApps.Contains(tg.App)) { ApplyHidden(tg, now); continue; }
                Sample s;
                samples.TryGetValue(tg.App, out s);
                Apply(tg, s, now);
            }
        }

        private static void Apply(Target tg, Sample s, long now)
        {
            List<AiItem> raises = null;
            lock (Gate)
            {
                Track tr;
                if (!Tracks.TryGetValue(tg.App, out tr)) { tr = new Track(); Tracks[tg.App] = tr; }
                // 完成卡保留期结束：释放归属，让等待中的其它 AI 可以接手上岛。
                if (_owner.Length > 0)
                {
                    Track ot0;
                    if (Tracks.TryGetValue(_owner, out ot0) && !ot0.Working && now >= ot0.DoneHoldUntil) _owner = "";
                }
                if (now < tr.DoneHoldUntil) return;

                bool hasWindow = s != null;
                bool fpChanged = hasWindow && !string.IsNullOrEmpty(s.Fingerprint) && s.Fingerprint != tr.LastFingerprint;
                bool bodyChanged = hasWindow && !string.IsNullOrEmpty(s.FpBody) && s.FpBody != tr.LastFpBody;
                bool textChanged = bodyChanged;
                string statusCore = hasWindow ? CoreStatus(s.StatusLine) : "";
                string timerSig = hasWindow && s.LiveTimerSec >= 0
                    ? s.LiveTimerSec.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "";
                int progNow = hasWindow ? s.Progress : -1;
                bool statusChanged = statusCore.Length > 0 && !string.Equals(statusCore, tr.LastStatusCore, StringComparison.Ordinal);
                bool timerChanged = timerSig.Length > 0 && !string.Equals(timerSig, tr.LastTimerSig, StringComparison.Ordinal);
                bool progressChanged = progNow >= 0 && progNow != tr.LastProgress;
                bool freshNow = hasWindow && (s.StopBtn || bodyChanged || statusChanged || timerChanged || progressChanged || fpChanged);
                bool hard = hasWindow && s.Working;
                // 闸 3：已在 working、但既没有停止按钮也没有状态行、又长时间没有任何文本/计时/进度变化 → 不再无限把残留信号当活跃证据。
                // ui221：只要“正在思考/正在工作中”这类活跃状态行仍真实存在，就不得因正文暂时不跳而在 9s 后强行降级
                //（豆包静默思考时正文不变，旧逻辑会在这里把仍显示“正在思考”的任务误判为完成）。
                if (hard && tr.Working && string.IsNullOrWhiteSpace(s.StatusLine) && !s.StopBtn && !freshNow && tr.LastHardAt > 0 && now - tr.LastHardAt > 9000)
                    hard = false;

                if (hard)
                {
                    tr.Miss = 0;
                    tr.CompleteHits = 0;
                    tr.Hits++;
                    if (bodyChanged) tr.LastChangeAt = now;
                    if (!string.IsNullOrEmpty(s.Fingerprint)) tr.LastFingerprint = s.Fingerprint;
                    if (!string.IsNullOrEmpty(s.FpBody)) tr.LastFpBody = s.FpBody;
                    tr.LastFpChars = s.FpChars;
                    tr.LastHost = s.Host ?? "";
                    tr.LastScope = s.ScanScope ?? "";
                    tr.LastReject = s.Reject ?? "";

                    if (!tr.Working)
                    {
                        if (_owner.Length > 0 && !string.Equals(_owner, tg.App, StringComparison.OrdinalIgnoreCase))
                        {
                            Track ot;
                            if (Tracks.TryGetValue(_owner, out ot) && (ot.Working || now < ot.DoneHoldUntil) && now - ot.LastEmitAt < 7000)
                            {
                                if (!tr.Foreground)
                                {
                                    tr.Hits = Math.Min(tr.Hits, 1);
                                    tr.StateName = "waiting(其它 AI 进行中)";
                                    return;
                                }
                                // 前台 AI 正在工作：接替旧的（旧任务转入等待，停止心跳后自行收尾）。
                                ot.Working = false;
                                ot.StateName = "preempted";
                                ot.DoneHoldUntil = now;
                            }
                        }

                        // 闸 3 候选期：没有停止按钮的纯状态行，至少连续两帧里出现计时推进/文本变化/正文增长/进度变化之一，
                        // 否则视为旧消息/静态标签，不进入 working。
                        // ui221：候选比较改用整窗文本指纹（含豆包“明确白膜抠取要求”这类短步骤标题），短步骤跳动也算新鲜。
                        if (tr.CandidateHits == 0 || now - tr.CandidateSince > 7000)
                        {
                            tr.LastCandidateStatus = statusCore;
                            tr.LastCandidateTimer = timerSig;
                            tr.LastCandidateBody = s.Fingerprint ?? "";
                            tr.LastCandidateProgress = progNow;
                            tr.CandidateHits = 1;
                            tr.CandidateFresh = s.StopBtn;
                            tr.CandidateSince = now;
                        }
                        else
                        {
                            bool cChanged = (statusCore.Length > 0 && !string.Equals(statusCore, tr.LastCandidateStatus, StringComparison.Ordinal))
                                || (timerSig.Length > 0 && !string.Equals(timerSig, tr.LastCandidateTimer, StringComparison.Ordinal))
                                || (!string.IsNullOrEmpty(s.Fingerprint) && !string.Equals(s.Fingerprint, tr.LastCandidateBody, StringComparison.Ordinal))
                                || (progNow >= 0 && progNow != tr.LastCandidateProgress);
                            if (s.StopBtn || cChanged) tr.CandidateFresh = true;
                            if (statusCore.Length > 0) tr.LastCandidateStatus = statusCore;
                            if (timerSig.Length > 0) tr.LastCandidateTimer = timerSig;
                            if (!string.IsNullOrEmpty(s.Fingerprint)) tr.LastCandidateBody = s.Fingerprint;
                            tr.LastCandidateProgress = progNow;
                        }
                        if (tr.Hits < 2) { tr.StateName = s.StopBtn ? "sampling" : "candidate"; return; }
                        if (!tr.CandidateFresh)
                        {
                            tr.StateName = "staleStatus";
                            tr.LastReject = "staleStatus";
                            tr.Hits = 1;
                            return;
                        }

                        if (freshNow || s.StopBtn) tr.LastHardAt = now;
                        tr.Working = true;
                        _owner = tg.App;
                        tr.LastTask = s.Task ?? "";
                        tr.LastProgress = s.Progress;
                        tr.LastStepIndex = s.StepIndex;
                        tr.LastStepTotal = s.StepTotal;
                        tr.LastTimerSec = s.SummarySec;
                        tr.LastPhase = ResolveHardPhase(s, null);
                        tr.NoStatusTicks = string.IsNullOrWhiteSpace(s.StatusLine) ? 1 : 0;
                        tr.PhaseBase = BaseOfHard(s, tr.LastPhase);
                        if (!string.IsNullOrEmpty(s.StatusDetail) && tr.PhaseBase.IndexOf(s.StatusDetail, StringComparison.Ordinal) < 0)
                            tr.PhaseBase = Clip(tr.PhaseBase + " · " + s.StatusDetail, 40);
                        tr.LastStepBase = s.Step ?? "";
                        tr.PhaseStart = now;
                        tr.PhaseCount = 1;
                        tr.LastStatusNy = s.StatusNy;
                        tr.LastStepNy = s.StepNy;
                        tr.LastElapsedSec = -1;
                        tr.LastIconPath = FindExePath(tg.Procs);
                        // ui195：初始化计时锚点。客户端有进行中计时就直接以它为准；否则用单调时钟从任务起点本地计时。
                        tr.TaskStartMono = now - 250; // 有界检测延迟补偿（最多 250ms）
                        tr.AnchorFromApp = s.LiveTimerSec >= 0;
                        tr.AnchorSec = s.LiveTimerSec >= 0 ? s.LiveTimerSec : 0;
                        tr.AnchorMono = now;
                        tr.LastSrcSec = s.LiveTimerSec;
                        tr.LastAppSec = s.LiveTimerSec;
                        tr.FinalSrcSec = s.SummarySec >= 0 ? s.SummarySec : -1;
                        tr.FinalElapsedSec = -1;
                        tr.LastStatusCore = statusCore;
                        tr.LastTimerSig = timerSig;
                        tr.InitialFinalSummary = s.DoubaoDoneHeader ? (s.Summary ?? "") : "";
                        tr.LastStatusDetail = s.StatusDetail ?? "";
                        tr.CandidateHits = 0;
                        tr.CandidateFresh = false;
                        tr.LastStateChangeAt = now;
                        string step0 = ComposeStep(tr, now);
                        tr.LastStep = step0;
                        raises = new List<AiItem>();
                        raises.Add(Build(tg, "working", tr.LastTask, step0, tr.LastProgress, tr.LastStepIndex, tr.LastStepTotal, 9000, tr.LastPhase, tr.LastIconPath, tr, now));
                        tr.LastEmitAt = now;
                        tr.StateName = "working";
                        Log.I("AiWatch 开始：" + tg.App + " → " + tr.LastStep + (tr.LastPhase.Length > 0 ? " [" + PhaseName(tr.LastPhase) + "]" : "")
                            + " elapsed=" + (tr.AnchorFromApp ? "app " : "local ") + tr.AnchorSec.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "s"
                            + (s.Host.Length > 0 ? " host=" + s.Host : "") + (tr.LastScope.Length > 0 ? " scope=" + tr.LastScope : ""));
                    }
                    else
                    {
                        int p = s.Progress;
                        if (p >= 0 && tr.LastProgress >= 0) p = Math.Max(p, tr.LastProgress);
                        else if (p < 0) p = tr.LastProgress;
                        // ui219：任务名在一轮任务内锁定，窗口标题/会话列表切换不再把任务名改来改去；仅首帧为空时允许补填。
                        string task = tr.LastTask;
                        if (task.Length == 0 && !string.IsNullOrEmpty(s.Task)) task = s.Task;
                        int si = s.StepIndex > 0 ? s.StepIndex : tr.LastStepIndex;
                        int st = s.StepTotal > 0 ? s.StepTotal : tr.LastStepTotal;

                        // ui219：状态行消失的持续节拍。短促抖动（1~2 拍）不立即改阶段，避免“搜索→思考”闪跳误报。
                        if (!string.IsNullOrWhiteSpace(s.StatusLine)) tr.NoStatusTicks = 0;
                        else if (s.StopBtn) tr.NoStatusTicks++;
                        string phase = ResolveHardPhase(s, tr);
                        string baseText = BaseOfHard(s, phase);
                        if (!string.IsNullOrEmpty(s.StatusDetail) && baseText.IndexOf(s.StatusDetail, StringComparison.Ordinal) < 0)
                            baseText = Clip(baseText + " · " + s.StatusDetail, 40);
                        if (s.StatusNy >= 0) tr.LastStatusNy = s.StatusNy;
                        if (s.StepNy >= 0) tr.LastStepNy = s.StepNy;
                        tr.LastStatusDetail = s.StatusDetail ?? "";
                        if (s.StopBtn || bodyChanged || statusChanged || timerChanged || progressChanged || fpChanged) tr.LastHardAt = now;
                        if (statusCore.Length > 0) tr.LastStatusCore = statusCore;
                        if (timerSig.Length > 0) tr.LastTimerSig = timerSig;
                        if (s.SummarySec >= 0) tr.FinalSrcSec = s.SummarySec;
                        UpdatePhase(tr, phase, baseText, now, tg.App, s);
                        bool timingChanged = UpdateTiming(tr, s, now);
                        string step = ComposeStep(tr, now);

                        bool changed = p != tr.LastProgress || task != tr.LastTask || step != tr.LastStep || si != tr.LastStepIndex || st != tr.LastStepTotal
                            || timingChanged || timerChanged;
                        if (changed)
                        {
                            tr.LastTask = task; tr.LastStep = step; tr.LastProgress = p; tr.LastStepIndex = si; tr.LastStepTotal = st;
                            raises = new List<AiItem>();
                            raises.Add(Build(tg, "working", task, step, p, si, st, 9000, tr.LastPhase, tr.LastIconPath, tr, now));
                            tr.LastEmitAt = now;
                        }
                        tr.StateName = "working";
                    }
                }
                else if (tr.Working)
                {
                    tr.Hits = 0;
                    if (!hasWindow)
                    {
                        tr.CompleteHits = 0;
                        tr.Miss++;
                        if (tr.Miss >= NoWindowGraceTicks)
                        {
                            raises = Finish(tg, tr, now);
                        }
                    }
                    else
                    {
                        bool finishNow = false;
                        if (s.SummarySec >= 0) tr.FinalSrcSec = s.SummarySec;
                        // 明确完成行：需连续两次（期间文本不再变化）才收尾，避免流式输出中把普通“完成”字样当结束。
                        bool completeUsable = s.Complete;
                        // ui221：豆包 Agent 任务真实结束时会把“正在思考/正在工作中”换成“已处理 X 分 Y 秒”完成头；
                        // 同一行同时是可用的最终用时。任务开始时已存在的旧完成头记在 InitialFinalSummary，不重复使用。
                        bool doneHeader = s.DoubaoDoneHeader && s.SummarySec >= 0
                            && !string.Equals(s.Summary ?? "", tr.InitialFinalSummary ?? "", StringComparison.Ordinal)
                            && (s.CompleteNy < 0 || tr.LastStatusNy < 0.45 || s.CompleteNy >= tr.LastStatusNy - 0.15);
                        if (doneHeader) completeUsable = true;
                        // 完成行如果明显高于刚才活跃状态/步骤所在区域，多半是旧消息里的“已完成”字样，忽略。
                        if (completeUsable && !doneHeader && s.CompleteNy >= 0 && tr.LastStatusNy >= 0.45 && s.CompleteNy < tr.LastStatusNy - 0.15)
                            completeUsable = false;
                        if (completeUsable)
                        {
                            if (bodyChanged) { tr.CompleteHits = 0; tr.LastChangeAt = now; tr.LastHardAt = now; }
                            else tr.CompleteHits++;
                            if (tr.CompleteHits >= 2 && !bodyChanged) finishNow = true;
                        }
                        else tr.CompleteHits = 0;

                        if (!finishNow)
                        {
                            // 只有正文真的在流式变化（长文本指纹变化 / 文本量明显增减）才算“仍在输出”；
                            if (textChanged) { tr.LastChangeAt = now; tr.Miss = 0; }
                            if (bodyChanged) tr.LastHardAt = now;
                            if (!string.IsNullOrEmpty(s.Fingerprint)) tr.LastFingerprint = s.Fingerprint;
                            if (!string.IsNullOrEmpty(s.FpBody)) tr.LastFpBody = s.FpBody;
                            tr.LastFpChars = s.FpChars;
                            if (s.SummarySec >= 0) tr.FinalSrcSec = s.SummarySec;

                            long lastActivity = Math.Max(tr.LastHardAt, tr.LastChangeAt);
                            if (lastActivity == 0) lastActivity = tr.PhaseStart;
                            long grace = tr.LastPhase == "generate" ? GraceGenerateMs : GraceThinkMs;
                            long idleMs = now - lastActivity;

                            if (idleMs <= grace)
                            {
                                // 状态行暂时消失（例如搜索结束、模型转入下一轮推理）：继续推进而不是判完成。
                                tr.NoStatusTicks++;
                                string phase = InferGracePhase(s, tr, tr.NoStatusTicks);
                                string baseText = BaseOfGrace(s, phase);
                                UpdatePhase(tr, phase, baseText, now, tg.App, s, true);
                                bool timingChanged = UpdateTiming(tr, s, now);
                                string step = ComposeStep(tr, now);
                                string gtask = tr.LastTask;
                                if (gtask.Length == 0 && !string.IsNullOrEmpty(s.Task)) gtask = s.Task;
                                if (step != tr.LastStep || gtask != tr.LastTask || timingChanged)
                                {
                                    tr.LastTask = gtask;
                                    tr.LastStep = step;
                                    raises = new List<AiItem>();
                                    raises.Add(Build(tg, "working", tr.LastTask, step, tr.LastProgress, tr.LastStepIndex, tr.LastStepTotal, 9000, tr.LastPhase, tr.LastIconPath, tr, now));
                                    tr.LastEmitAt = now;
                                }
                                tr.StateName = "working(过渡)";
                            }
                            else
                            {
                                finishNow = true;
                            }
                        }
                        if (finishNow) raises = Finish(tg, tr, now);
                    }
                }
                else
                {
                    tr.Hits = 0;
                    tr.CompleteHits = 0;
                    tr.CandidateHits = 0;
                    tr.CandidateFresh = false;
                    tr.LastStatusCore = "";
                    tr.LastTimerSig = "";
                    // 幂等完成卡保留期已过（或本来就没有活跃任务）：清掉上一轮计时，避免 ai-watch 诊断里的陈旧 final 污染下一轮。
                    if (tr.StateName == "done") { tr.DoneHoldUntil = 0; tr.StateName = "idle"; }
                    tr.FinalElapsedSec = -1;
                    tr.FinalSrcSec = -1;
                    tr.LastTimerSec = -1;
                    tr.LastElapsedSec = -1;
                    tr.LastProgress = -1;
                    tr.LastStepIndex = 0;
                    tr.LastStepTotal = 0;
                    tr.LastTask = "";
                    tr.InitialFinalSummary = "";
                    tr.LastStatusDetail = "";
                    if (fpChanged && !string.IsNullOrEmpty(s.Fingerprint)) tr.LastFingerprint = s.Fingerprint;
                    if (hasWindow && s != null)
                    {
                        if (!string.IsNullOrEmpty(s.FpBody)) tr.LastFpBody = s.FpBody;
                        tr.LastFpChars = s.FpChars;
                        tr.LastHost = s.Host ?? "";
                        tr.LastScope = s.ScanScope ?? "";
                        if (!string.IsNullOrEmpty(s.Reject)) tr.LastReject = s.Reject;
                    }
                    tr.StateName = s != null && s.HostBlocked ? "hostBlocked" : "idle";
                }
                // ui219：工作中心跳——即使阶段/进度/文案都没变，也每 2.4s 重报一次（ttl=9s），
                // 防止长思考/长生成时 IslandForm 因 9000ms 收不到上报而把仍在进行的工作卡自动收起。
                if (tr.Working && raises == null && now - tr.LastEmitAt >= 2400)
                {
                    string hstep = ComposeStep(tr, now);
                    raises = new List<AiItem>();
                    raises.Add(Build(tg, "working", tr.LastTask, hstep, tr.LastProgress, tr.LastStepIndex, tr.LastStepTotal, 9000, tr.LastPhase, tr.LastIconPath, tr, now));
                    tr.LastEmitAt = now;
                }
            }
            if (raises != null)
            {
                foreach (var it in raises)
                {
                    try { Mods.Raise("ai", it); } catch (Exception ex) { Log.W("AiWatch 派发失败：" + ex.Message); }
                }
            }
        }

        private static string CoreStatus(string status)
        {
            string s = (status ?? "").Trim();
            if (s.Length == 0) return "";
            // 把计时数字归一成 #，用于区分“状态文案变了”与“同一状态仅计时递增”。
            s = Regex.Replace(s, @"\d+(\.\d+)?", "#");
            return s;
        }

        private static double CurrentElapsedSec(Track tr, long now)
        {
            if (tr == null) return 0;
            double anchor = tr.AnchorSec >= 0 ? tr.AnchorSec : 0;
            long mono = tr.AnchorMono > 0 ? tr.AnchorMono : (tr.TaskStartMono > 0 ? tr.TaskStartMono : now);
            return Math.Max(0, anchor + Math.Max(0, now - mono) / 1000.0);
        }

        // 客户端显示进行中计时时跟客户端；客户端不显示时用本地单调时钟连续累计（跨阶段不清零）。
        private static bool UpdateTiming(Track tr, Sample s, long now)
        {
            if (tr == null) return false;
            bool changed = false;
            double appSec = s != null ? s.LiveTimerSec : -1;
            if (appSec >= 0)
            {
                bool newReading = !tr.AnchorFromApp || tr.LastSrcSec < 0 || Math.Abs(appSec - tr.LastSrcSec) > 0.001;
                if (newReading)
                {
                    tr.AnchorFromApp = true;
                    tr.AnchorSec = appSec;
                    tr.AnchorMono = now;
                    tr.LastSrcSec = appSec;
                    changed = true;
                }
                tr.LastAppSec = appSec;
            }
            else if (tr.AnchorFromApp)
            {
                // 客户端计时行消失：把当前值冻结为本地新锚点，继续单调走，不归零。
                double cur = CurrentElapsedSec(tr, now);
                tr.AnchorFromApp = false;
                tr.AnchorSec = cur;
                tr.AnchorMono = now;
                tr.LastSrcSec = -1;
                changed = true;
            }
            if (s != null && s.SummarySec >= 0) tr.FinalSrcSec = s.SummarySec;
            return changed;
        }

        private static List<AiItem> Finish(Target tg, Track tr, long now)
        {
            int total = tr.LastStepTotal > 0 ? tr.LastStepTotal : Math.Max(1, tr.PhaseCount);
            int si = tr.LastStepTotal > 0 ? tr.LastStepTotal : tr.LastStepIndex;
            if (si <= 0) si = total;
            // ui195：完成卡回填客户端最终用时（已深度思考（用时 N 秒）/ Thought for ...）；没有则冻结当前计时值。
            int finalSec = tr.FinalSrcSec >= 0 ? tr.FinalSrcSec : (int)Math.Floor(CurrentElapsedSec(tr, now));
            tr.FinalElapsedSec = Math.Max(0, finalSec);
            tr.LastElapsedSec = tr.FinalElapsedSec;
            var raises = new List<AiItem>();
            raises.Add(Build(tg, "done", tr.LastTask, "已完成 · 共 " + total + " 步", 100, si, total, 0, tr.LastPhase, tr.LastIconPath, tr, now));
            Log.I("AiWatch 完成：" + tg.App + "，共 " + total + " 步（" + PhaseName(tr.LastPhase) + "结束）最终用时 " + tr.FinalElapsedSec + " 秒"
                + (tr.FinalSrcSec >= 0 ? " [客户端]" : " [本地]"));
            tr.Working = false;
            tr.LastProgress = 100;
            tr.StateName = "done";
            tr.DoneHoldUntil = now + DoneHoldMs;
            tr.Miss = 0;
            tr.CompleteHits = 0;
            // 完成卡在 DoneHoldMs 内保留归属，避免另一款同时在跑/刚唤醒的 AI 把“已完成”瞬间顶掉；
            // 到期后由 Apply 顶部统一释放 _owner（仅当 _owner 仍是本应用）。
            return raises;
        }

        // ---------- 阶段与文案 ----------

        // 硬信号（停止按钮/状态行仍在）下的阶段判定。
        // 关键：DeepSeek 等客户端在“静默思考”时按钮仍叫“停止生成”，不能仅凭按钮含“生成”就判成生成回答；
        // 若上一阶段是搜索/阅读/分析且状态行已消失、也没有“已深度思考（用时 N 秒）”摘要，则转入深入思考阶段。
        private static string ResolveHardPhase(Sample s, Track tr)
        {
            if (s == null) return "work";
            if (!string.IsNullOrEmpty(s.StatusLine)) return ClassifyPhase(s.StatusLine);
            if (s.SummarySec >= 0 || !string.IsNullOrEmpty(s.Summary)) return "generate";
            if (!string.IsNullOrEmpty(s.RefInfo)) return "analyze";
            if (s.ThoughtDone) return "think";
            string last = tr != null ? (tr.LastPhase ?? "") : "";
            if (s.StopBtn)
            {
                string n = s.StopName ?? "";
                if (n.IndexOf("思考", StringComparison.Ordinal) >= 0 || n.IndexOf("推理", StringComparison.Ordinal) >= 0) return "think";
                if (n.IndexOf("搜索", StringComparison.Ordinal) >= 0 || n.IndexOf("检索", StringComparison.Ordinal) >= 0) return "search";
                if (n.IndexOf("操作", StringComparison.Ordinal) >= 0 || n.IndexOf("执行", StringComparison.Ordinal) >= 0) return "execute";
                bool genericStop = n.IndexOf("生成", StringComparison.Ordinal) >= 0 || n.IndexOf("回答", StringComparison.Ordinal) >= 0
                    || n.IndexOf("响应", StringComparison.Ordinal) >= 0 || n.IndexOf("输出", StringComparison.Ordinal) >= 0;
                if (genericStop)
                {
                    // ui219：状态行短暂消失不立刻把搜索/阅读/分析改成“思考”；需连续 ≥3 拍（约 2.7s）仍无状态行才推断为思考。
                    if (last == "search" || last == "read" || last == "analyze")
                        return (tr != null && tr.NoStatusTicks >= 3) ? "think" : last;
                    if (last.Length > 0) return last;
                    return "generate";
                }
                if (last.Length > 0) return last;   // 通用“停止/Stop”：沿用上一阶段
            }
            return PhaseOfSample(s);
        }

        private static string BaseOfHard(Sample s, string phase)
        {
            if (s != null)
            {
                if (!string.IsNullOrEmpty(s.StatusLine))
                {
                    string n = NormalizeStatus(s.StatusLine);
                    if (n.Length > 0) return n;
                }
                if (s.SummarySec >= 0 || !string.IsNullOrEmpty(s.Summary)) return "正在生成回答";
                if (!string.IsNullOrEmpty(s.RefInfo)) return "正在分析资料";
                if (s.ThoughtDone) return "正在深入思考";
                if (s.StopBtn)
                {
                    string n2 = s.StopName ?? "";
                    if (n2.IndexOf("思考", StringComparison.Ordinal) >= 0 || n2.IndexOf("推理", StringComparison.Ordinal) >= 0) return "正在深入思考";
                    if (n2.IndexOf("搜索", StringComparison.Ordinal) >= 0 || n2.IndexOf("检索", StringComparison.Ordinal) >= 0) return "正在搜索";
                    if (n2.IndexOf("操作", StringComparison.Ordinal) >= 0 || n2.IndexOf("执行", StringComparison.Ordinal) >= 0) return "正在执行任务";
                }
            }
            return DefaultBase(phase);
        }

        private static string PhaseOfSample(Sample s)
        {
            if (s == null) return "work";
            if (!string.IsNullOrEmpty(s.Phase)) return s.Phase;
            if (!string.IsNullOrEmpty(s.Summary) || s.SummarySec >= 0) return "generate";
            if (!string.IsNullOrEmpty(s.RefInfo)) return "analyze";
            if (s.ThoughtDone) return "think";
            if (s.StopBtn)
            {
                string n = s.StopName ?? "";
                if (n.IndexOf("思考", StringComparison.Ordinal) >= 0 || n.IndexOf("推理", StringComparison.Ordinal) >= 0) return "think";
                if (n.IndexOf("搜索", StringComparison.Ordinal) >= 0) return "search";
                if (n.IndexOf("生成", StringComparison.Ordinal) >= 0 || n.IndexOf("回答", StringComparison.Ordinal) >= 0
                    || n.IndexOf("响应", StringComparison.Ordinal) >= 0 || n.IndexOf("输出", StringComparison.Ordinal) >= 0) return "generate";
                if (n.IndexOf("操作", StringComparison.Ordinal) >= 0 || n.IndexOf("执行", StringComparison.Ordinal) >= 0) return "execute";
            }
            return "work";
        }

        private static string BaseOfSample(Sample s, string phase)
        {
            if (s != null)
            {
                if (!string.IsNullOrEmpty(s.StatusLine))
                {
                    string n = NormalizeStatus(s.StatusLine);
                    if (n.Length > 0) return n;
                }
                if (s.SummarySec >= 0) return "正在生成回答";
                if (!string.IsNullOrEmpty(s.RefInfo)) return "正在分析资料";
                if (s.Summary.Length > 0) return "正在生成回答";
                if (s.ThoughtDone) return "正在深入思考";
                if (s.StopBtn)
                {
                    string n2 = s.StopName ?? "";
                    if (n2.IndexOf("思考", StringComparison.Ordinal) >= 0 || n2.IndexOf("推理", StringComparison.Ordinal) >= 0) return "正在深入思考";
                    if (n2.IndexOf("搜索", StringComparison.Ordinal) >= 0) return "正在搜索";
                    if (n2.IndexOf("生成", StringComparison.Ordinal) >= 0 || n2.IndexOf("回答", StringComparison.Ordinal) >= 0
                        || n2.IndexOf("响应", StringComparison.Ordinal) >= 0 || n2.IndexOf("输出", StringComparison.Ordinal) >= 0) return "正在生成回答";
                    if (n2.IndexOf("操作", StringComparison.Ordinal) >= 0 || n2.IndexOf("执行", StringComparison.Ordinal) >= 0) return "正在执行任务";
                }
            }
            return DefaultBase(phase);
        }

        private static string InferGracePhase(Sample s, Track tr, int noStatusTicks)
        {
            if (s != null)
            {
                if (!string.IsNullOrEmpty(s.StatusLine)) return ClassifyPhase(s.StatusLine);
                if (s.SummarySec >= 0 || !string.IsNullOrEmpty(s.Summary)) return "generate";
                if (!string.IsNullOrEmpty(s.RefInfo)) return "analyze";
                if (s.ThoughtDone) return "think";
            }
            string last = tr.LastPhase ?? "";
            // ui219：没有新证据时先保持现阶段的步骤文案；只有连续 ≥4 拍（约 3.6s）都没有状态行，
            // 才把“搜索/阅读/分析”平滑推进到“深入思考”。单纯扫描抖动/状态行延迟不再制造假阶段切换。
            if (last == "search" || last == "read" || last == "analyze")
                return noStatusTicks >= 4 ? "think" : last;
            return last.Length > 0 ? last : "work";
        }

        private static string BaseOfGrace(Sample s, string phase)
        {
            if (s != null)
            {
                if (!string.IsNullOrEmpty(s.StatusLine))
                {
                    string n = NormalizeStatus(s.StatusLine);
                    if (n.Length > 0) return n;
                }
                if (s.SummarySec >= 0 || !string.IsNullOrEmpty(s.Summary)) return "正在生成回答";
                if (!string.IsNullOrEmpty(s.RefInfo)) return "正在分析资料";
                if (s.ThoughtDone) return "正在深入思考";
            }
            return DefaultBase(phase);
        }

        private static string DefaultBase(string phase)
        {
            switch ((phase ?? "").ToLowerInvariant())
            {
                case "think": return "正在深入思考";
                case "search": return "正在搜索";
                case "read": return "正在阅读";
                case "analyze": return "正在分析资料";
                case "generate": return "正在生成回答";
                case "execute": return "正在执行任务";
                default: return "正在推进任务";
            }
        }

        private static string PhaseName(string phase)
        {
            switch ((phase ?? "").ToLowerInvariant())
            {
                case "think": return "思考";
                case "search": return "搜索";
                case "read": return "阅读";
                case "analyze": return "分析";
                case "generate": return "生成";
                case "execute": return "执行";
                case "work": return "推进";
                default: return "未知";
            }
        }

        private static string ClassifyPhase(string text)
        {
            string l = (text ?? "").ToLowerInvariant();
            if (l.Contains("生成") || l.Contains("撰写") || l.Contains("编写") || l.Contains("写作") || l.Contains("回答") || l.Contains("响应")
                || l.Contains("输出") || l.Contains("润色") || l.Contains("排版") || l.Contains("generate") || l.Contains("generating")
                || l.Contains("writing") || l.Contains("drafting") || l.Contains("composing") || l.Contains("answering") || l.Contains("responding")
                || l.Contains("streaming") || l.Contains("output")) return "generate";
            if (l.Contains("阅读") || l.Contains("浏览") || l.Contains("打开网页") || l.Contains("read") || l.Contains("browsing")) return "read";
            if (l.Contains("分析") || l.Contains("整理") || l.Contains("汇总") || l.Contains("归纳") || l.Contains("总结") || l.Contains("比较")
                || l.Contains("评估") || l.Contains("整合") || l.Contains("理解") || l.Contains("解析") || l.Contains("校验") || l.Contains("验证")
                || l.Contains("审查") || l.Contains("审核") || l.Contains("analy") || l.Contains("summar") || l.Contains("synthes") || l.Contains("review")
                || l.Contains("checking") || l.Contains("verif")) return "analyze";
            if (l.Contains("搜索") || l.Contains("检索") || l.Contains("联网") || l.Contains("查找") || l.Contains("查询")
                || l.Contains("search") || l.Contains("find sources")) return "search";
            if (l.Contains("思考") || l.Contains("推理") || l.Contains("推演") || l.Contains("思索") || l.Contains("构思") || l.Contains("复盘")
                || l.Contains("think") || l.Contains("reason")) return "think";
            if (l.Contains("执行") || l.Contains("运行") || l.Contains("调用") || l.Contains("操作") || l.Contains("规划") || l.Contains("处理")
                || l.Contains("编译") || l.Contains("部署") || l.Contains("安装") || l.Contains("下载") || l.Contains("上传") || l.Contains("等待")
                || l.Contains("加载") || l.Contains("准备") || l.Contains("初始化") || l.Contains("修复") || l.Contains("调试") || l.Contains("测试")
                || l.Contains("构建") || l.Contains("创建") || l.Contains("编辑") || l.Contains("写入") || l.Contains("保存") || l.Contains("点击")
                || l.Contains("run") || l.Contains("execut") || l.Contains("tool") || l.Contains("plan") || l.Contains("process") || l.Contains("applying")
                || l.Contains("edit") || l.Contains("build") || l.Contains("compil") || l.Contains("install") || l.Contains("download") || l.Contains("upload")
                || l.Contains("wait") || l.Contains("reading files") || l.Contains("working")) return "execute";
            return "work";
        }

        private static string NormalizeStatus(string status)
        {
            string s = (status ?? "").Trim();
            s = s.TrimEnd('…', '.', '。', '！', '!', ' ');
            if (s == "正在思考中") s = "正在深入思考";
            if (s == "深度思考中") s = "正在深入思考";
            if (s == "深度思考") s = "正在深入思考";
            if (s == "Thinking..." || s == "Thinking…") s = "Thinking";
            return s;
        }

        private static bool HasOwnDuration(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsDigit(s[i]))
                {
                    int j = i;
                    while (j < s.Length && (char.IsDigit(s[j]) || s[j] == '.')) j++;
                    while (j < s.Length && s[j] == ' ') j++;
                    string rest = s.Substring(j).ToLowerInvariant();
                    if (rest.StartsWith("秒") || rest.StartsWith("s") || rest.StartsWith("sec") || rest.StartsWith("second")) return true;
                    i = j - 1;
                }
            }
            return false;
        }

        private static bool MostlyLatin(string s)
        {
            int latin = 0, cn = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z') latin++;
                else if (c >= 0x4e00 && c <= 0x9fff) cn++;
            }
            return latin > 0 && cn == 0;
        }

        private static void UpdatePhase(Track tr, string phase, string baseText, long now, string app, Sample s, bool inferred = false)
        {
            if (string.IsNullOrEmpty(phase)) phase = "work";
            bool changed = !string.Equals(tr.LastPhase, phase, StringComparison.OrdinalIgnoreCase) || tr.PhaseStart == 0;
            if (changed)
            {
                string old = tr.LastPhase;
                if (!string.IsNullOrEmpty(old)) tr.PhaseCount++;
                else tr.PhaseCount = 1;
                tr.LastPhase = phase;
                tr.PhaseBase = baseText ?? "";
                tr.PhaseStart = now;
                tr.LastElapsedSec = -1;
                Log.I("AiWatch 阶段：" + app + " 第 " + tr.PhaseCount + " 步 " + PhaseName(phase)
                    + (old.Length > 0 ? "（" + PhaseName(old) + "→" + PhaseName(phase) + "）" : "")
                    + (inferred ? " [推断]" : "") + " " + tr.PhaseBase);
            }
            else
            {
                tr.PhaseBase = baseText ?? "";
                if (s != null && s.SummarySec > 0) tr.LastTimerSec = s.SummarySec;
            }
        }

        private static string ComposeStep(Track tr, long now)
        {
            string b = tr.PhaseBase ?? "";
            if (b.Length == 0) b = DefaultBase(tr.LastPhase);
            tr.LastElapsedSec = (int)Math.Floor(CurrentElapsedSec(tr, now));
            // ui195：StepText 只存纯阶段文案，秒数由 IslandForm 用锚点每帧现算，避免轮询节拍导致的跳秒/滞后。
            return Clip(b, 40);
        }

        private static AiItem Build(Target tg, string state, string task, string step, int progress, int stepIndex, int stepTotal, int ttlMs, string phase, string iconPath = null, Track tr = null, long now = 0)
        {
            var it = new AiItem
            {
                App = tg.App,
                Mode = "live",
                State = state,
                Task = Clip(task ?? "", 40),
                StepText = Clip(step ?? "", 40),
                Progress = progress,
                StepIndex = stepIndex,
                StepTotal = stepTotal,
                Phase = phase ?? "",
                IconPath = !string.IsNullOrEmpty(iconPath) ? iconPath : FindExePath(tg.Procs),
                TtlMs = ttlMs,
                ElapsedEnglish = MostlyLatin(step ?? "")
            };
            if (tr != null)
            {
                bool working = string.Equals(state, "working", StringComparison.OrdinalIgnoreCase);
                it.ElapsedLive = working;
                it.ElapsedAnchorSec = working ? (tr.AnchorSec >= 0 ? tr.AnchorSec : 0) : -1;
                it.ElapsedAnchorMonoMs = working ? (tr.AnchorMono > 0 ? tr.AnchorMono : now) : 0;
                it.ElapsedFromApp = tr.AnchorFromApp;
                it.FinalElapsedSec = tr.FinalElapsedSec;
                if (!working && tr.FinalElapsedSec < 0 && tr.LastElapsedSec >= 0)
                    it.FinalElapsedSec = tr.LastElapsedSec;
            }
            return it;
        }

        // ---------- 窗口采样 ----------

        private static Sample ProbeAppSafe(string app, List<WinInfo> wins, out bool skipped)
        {
            skipped = false;
            Sample result = null;
            // ui219：同一应用同一时刻只允许一个 UIA 探测线程在跑（按应用隔离，不拖累其它 AI）。
            // 上一轮卡死时不再堆叠新线程，本轮直接跳过并保留原状态（不再把超时当“窗口消失”）。
            long nowMs = Environment.TickCount64;
            lock (_probeGate)
            {
                long prev;
                if (_probeStarts.TryGetValue(app ?? "", out prev) && nowMs - prev < 12000)
                {
                    skipped = true;
                    return null;
                }
                _probeStarts[app ?? ""] = nowMs;
            }
            var th = new Thread(() =>
            {
                try
                {
                    if (wins == null || wins.Count == 0) return;
                    // ui219：主窗优先、同为主窗时“真正的前台窗口”优先（不再按整个进程判前台）、再按面积降序。
                    var ordered = new List<WinInfo>(wins);
                    ordered.Sort((a, b) =>
                    {
                        RECT ra, rb;
                        bool ha = GetWindowRect(a.Hwnd, out ra), hb = GetWindowRect(b.Hwnd, out rb);
                        int wa = ha ? ra.Right - ra.Left : 0, hga = ha ? ra.Bottom - ra.Top : 0;
                        int wb = hb ? rb.Right - rb.Left : 0, hgb = hb ? rb.Bottom - rb.Top : 0;
                        bool ma = IsMainWindowSize(wa, hga), mb = IsMainWindowSize(wb, hgb);
                        int sa = (ma ? 2 : 0) + (a.Foreground ? 1 : 0);
                        int sb = (mb ? 2 : 0) + (b.Foreground ? 1 : 0);
                        if (sa != sb) return sb.CompareTo(sa);
                        long aa = (long)wa * hga, ab = (long)wb * hgb;
                        return ab.CompareTo(aa);
                    });

                    Sample bestWorking = null;
                    int bestScore = -1;
                    Sample mainBase = null;
                    int mainScanned = 0, auxScanned = 0;
                    for (int wi = 0; wi < ordered.Count; wi++)
                    {
                        var w = ordered[wi];
                        if (w.Hwnd == IntPtr.Zero || IsIconic(w.Hwnd)) continue;
                        if (MonitorFromWindow(w.Hwnd, 0) == IntPtr.Zero) continue;   // 离屏幽灵窗不采样
                        if (IsWindowCloaked(w.Hwnd)) continue;                       // ui221：DWM 隐藏（最小化/切虚拟桌面）不采样
                        RECT wr; if (!GetWindowRect(w.Hwnd, out wr)) continue;
                        int ww = wr.Right - wr.Left, wh = wr.Bottom - wr.Top;
                        if (ww < 160 || wh < 100) continue;
                        bool main = IsMainWindowSize(ww, wh);
                        bool fg = w.Foreground;
                        // 后台小窗/浮层/提示框不采样；前台同进程的浮窗（如豆包桌面操作状态条）仍保留，
                        // 但只允许 1 个，防止历史提示/自动补全窗口混入。
                        if (!main && !fg) continue;
                        // 小窗还必须自带该 AI 的标题（如“豆包 - 桌面操作”）；无标题的 tooltip/自动补全/通知窗一律不采样。
                        if (!main && !WindowTitleAuthorizedAux(w.Title, app)) continue;
                        // ui219：同应用只采信 1 个主窗（前台优先）。同时开着多个对话窗时不再两个窗混采，
                        // 杜绝 A 窗的正文状态配 B 窗的标题、任务名一秒一跳的问题。
                        if (main && mainScanned >= 1) continue;
                        if (!main && auxScanned >= 1) continue;
                        if (main) mainScanned++; else auxScanned++;

                        var items = new List<Item>();
                        int bp = -1;
                        ulong fpHash = 14695981039346656037UL, bodyHash = 14695981039346656037UL;
                        int fpChars = 0, fpLong = 0, bodyChars = 0;
                        string scope = "window";
                        try
                        {
                            ScanWindowBounded(w.Hwnd, app, items, ref bp, ref fpHash, ref fpChars, ref fpLong, ref bodyHash, ref bodyChars, out scope);
                        }
                        catch { }
                        string fp = fpHash.ToString("x16") + ":" + fpChars + ":" + fpLong;
                        // 只用当前窗口自己的标题，绝不从同进程其它窗口借标题（否则会把另一个会话名当成本窗口任务）。
                        string title = CleanTitle(w.Title, app);
                        Sample one = Analyze(items, bp, title, app, fp);
                        if (one == null) continue;
                        one.FpBody = bodyHash.ToString("x16") + ":" + bodyChars;
                        one.FpChars = fpChars;
                        one.ScanScope = scope;

                        // ui195 闸 5：浏览器宿主校验当前地址栏域名；文章页/教程页/搜索结果页即使标题命中也不识别。
                        bool browserHost = !string.IsNullOrEmpty(w.Proc) && Browsers.Contains(w.Proc);
                        if (browserHost)
                        {
                            string url = TryReadBrowserUrl(w.Hwnd);
                            if (url.Length > 0)
                            {
                                string host = HostOf(url);
                                one.Host = host;
                                if (one.Working && !HostAllowed(app, url))
                                {
                                    one.HostBlocked = true;
                                    one.Reject = "wrongHost:" + host;
                                    one.Working = false;
                                    LogThrottled("AiWatch 拒绝非产品域名：" + app + " @" + host);
                                }
                            }
                        }

                        if (main && mainBase == null) mainBase = one;
                        if (one.Working)
                        {
                            int score = (main ? 10 : 0) + (fg ? 3 : 0) + (one.StopBtn ? 2 : 0) + (!string.IsNullOrEmpty(one.StatusLine) ? 1 : 0);
                            if (score > bestScore) { bestScore = score; bestWorking = one; }
                        }
                        if (main && one.Working) break;
                    }
                    result = bestWorking ?? mainBase;
                }
                catch { result = null; }
                finally { lock (_probeGate) _probeStarts.Remove(app ?? ""); }
            });
            th.IsBackground = true;
            th.Name = "AiWatch.UIA";
            th.Start();
            if (th.Join(2500)) return result;
            skipped = true;
            LogThrottled("UIA 扫描超时（" + app + "），本 Tick 跳过并保留原状态");
            return null;
        }

        private static bool IsMainWindowSize(int w, int h)
        {
            return w >= 480 && h >= 320;
        }

        private static bool WindowTitleAuthorizedAux(string title, string app)
        {
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(app)) return false;
            string low = title.ToLowerInvariant();
            if (low.IndexOf(app.ToLowerInvariant(), StringComparison.Ordinal) >= 0) return true;
            for (int i = 0; i < Targets.Length; i++)
            {
                if (!string.Equals(Targets[i].App, app, StringComparison.OrdinalIgnoreCase)) continue;
                for (int k = 0; k < Targets[i].TitleKeys.Length; k++)
                    if (low.IndexOf(Targets[i].TitleKeys[k].ToLowerInvariant(), StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        private static bool HasVisibleMainWindow(List<WinInfo> wins)
        {
            if (wins == null) return false;
            for (int i = 0; i < wins.Count; i++)
            {
                var w = wins[i];
                if (w.Hwnd == IntPtr.Zero || IsIconic(w.Hwnd)) continue;
                RECT r;
                if (!GetWindowRect(w.Hwnd, out r)) continue;
                if (IsMainWindowSize(r.Right - r.Left, r.Bottom - r.Top)) return true;
            }
            return false;
        }

        // ui221：主窗只是最小化/被 DWM 隐藏（不是退出）。空标题的离屏幽灵窗不算隐藏主窗，否则关窗到托盘后永远收不了尾。
        private static bool HasHiddenMainWindow(List<WinInfo> wins)
        {
            if (wins == null) return false;
            for (int i = 0; i < wins.Count; i++)
            {
                var w = wins[i];
                if (w.Hwnd == IntPtr.Zero) continue;
                if (string.IsNullOrWhiteSpace(w.Title)) continue;
                if (IsIconic(w.Hwnd) || IsWindowCloaked(w.Hwnd)) return true;
            }
            return false;
        }

        private static bool IsWindowCloaked(IntPtr hWnd)
        {
            try
            {
                int cloaked = 0;
                if (DwmGetWindowAttribute(hWnd, 14, out cloaked, 4) == 0) return cloaked != 0;
            }
            catch { }
            return false;
        }

        // ui221：窗口被最小化/隐藏时保持当前工作状态并继续心跳（不再 3 拍判“已完成”）；恢复窗口后由真实状态决定收尾或继续。
        private static void ApplyHidden(Target tg, long now)
        {
            List<AiItem> raises = null;
            lock (Gate)
            {
                Track tr;
                if (!Tracks.TryGetValue(tg.App, out tr)) return;
                if (!tr.Working) return;
                tr.Miss = 0;
                tr.CompleteHits = 0;
                tr.StateName = "working(hidden)";
                if (now - tr.LastEmitAt >= 2400)
                {
                    string step = ComposeStep(tr, now);
                    tr.LastStep = step;
                    raises = new List<AiItem>();
                    raises.Add(Build(tg, "working", tr.LastTask, step, tr.LastProgress, tr.LastStepIndex, tr.LastStepTotal, 9000, tr.LastPhase, tr.LastIconPath, tr, now));
                    tr.LastEmitAt = now;
                }
            }
            if (raises != null)
            {
                foreach (var it in raises)
                {
                    try { Mods.Raise("ai", it); } catch (Exception ex) { Log.W("AiWatch 派发失败：" + ex.Message); }
                }
            }
        }

        private static readonly HashSet<string> ChromeTexts = new HashSet<string>(StringComparer.Ordinal)
        {
            "深度思考", "深入思考", "联网搜索", "搜索", "思考", "推理", "分析", "生成",
            "新对话", "开启新对话", "复制", "重新生成", "分享", "更多", "编辑", "朗读",
            "思考模式", "搜索模式", "工具", "自动", "画布", "DeepThink", "Deep Think"
        };

        // ui195：模式按钮/输入区标签的各种变体（如“深度思考 (R1)”“联网搜索（Beta）”）统一按前缀归一过滤，不再只做精确词表。
        private static bool IsChromeText(string name)
        {
            string t = (name ?? "").Trim();
            if (t.Length == 0) return false;
            if (ChromeTexts.Contains(t)) return true;
            // 含计时/完成语义的文本绝不能当模式标签过滤（如“深度思考（用时 24 秒）”）。
            if (t.IndexOf("用时", StringComparison.Ordinal) >= 0 || t.IndexOf("耗时", StringComparison.Ordinal) >= 0 ||
                t.IndexOf("秒", StringComparison.Ordinal) >= 0 || t.IndexOf("分", StringComparison.Ordinal) >= 0 ||
                t.IndexOf("Thought", StringComparison.OrdinalIgnoreCase) >= 0 || t.IndexOf("Worked", StringComparison.OrdinalIgnoreCase) >= 0 ||
                t.IndexOf("thinking", StringComparison.OrdinalIgnoreCase) >= 0 || t.IndexOf("中", StringComparison.Ordinal) >= 0) return false;
            string core = t;
            int cut = core.IndexOfAny(new[] { '（', '(', '[', '【', '·', '|' });
            if (cut > 0) core = core.Substring(0, cut).Trim();
            if (ChromeTexts.Contains(core)) return true;
            string low = core.ToLowerInvariant();
            if (low == "r1" || low == "beta" || low == "联网" || low == "深度思考r1" || low == "deepthink r1") return true;
            if (core.Length >= 4 && (core.StartsWith("深度思考", StringComparison.Ordinal) || core.StartsWith("深入思考", StringComparison.Ordinal)
                || core.StartsWith("联网搜索", StringComparison.Ordinal)) && core.IndexOf("中", StringComparison.Ordinal) < 0 && core.IndexOf("正在", StringComparison.Ordinal) < 0
                && core.IndexOf("第", StringComparison.Ordinal) < 0)
            {
                // 只过滤纯模式标签，不误伤“深度思考（用时 24 秒）”这类摘要（摘要会先由用时正则接走，且此处仅用于 Text 节点过滤）。
                if (core.Length <= 12) return true;
            }
            return false;
        }

        private static bool TryGetRect(AutomationElement el, out RectD rd)
        {
            rd = new RectD();
            try
            {
                var r = el.Current.BoundingRectangle;
                if (double.IsNaN(r.Left) || double.IsNaN(r.Top) || double.IsNaN(r.Width) || double.IsNaN(r.Height)) return false;
                if (double.IsInfinity(r.Left) || double.IsInfinity(r.Top) || r.Width <= 0 || r.Height <= 0) return false;
                rd.L = r.Left; rd.T = r.Top; rd.R = r.Left + r.Width; rd.B = r.Top + r.Height;
                return true;
            }
            catch { return false; }
        }

        private static bool InContentZone(double cx, double cy, int w, int h, bool button, double scale)
        {
            if (w <= 0 || h <= 0 || scale <= 0) return false;
            double lw = w / scale;
            // 宽窗口直接切掉左侧 22%（逻辑像素最多 300px）的导航/侧栏带；窄窗口只切很窄的边缘，主要靠 List 祖先判定。
            double sideLogical = lw >= 1200 ? Math.Min(300.0, lw * 0.22) : lw * 0.08;
            double side = sideLogical * scale;
            if (cx < side || cx > w - 4 * scale) return false;
            double top = h * (h / scale >= 500 ? 0.055 : 0.03);
            if (cy < top || cy > h - 6 * scale) return false;
            if (button && (cy < h * 0.26 || cy > h * 0.98)) return false;
            return true;
        }

        private static bool IsBlockedAncestor(AutomationElement el, AutomationElement root, RECT wr, double scale)
        {
            try
            {
                var walker = TreeWalker.ControlViewWalker;
                AutomationElement cur = el;
                int ww = wr.Right - wr.Left;
                for (int depth = 0; depth < 5 && cur != null; depth++)
                {
                    ControlType ct = null;
                    try { ct = cur.Current.ControlType; } catch { }
                    if (ct != null)
                    {
                        if (ct == ControlType.Tab || ct == ControlType.TabItem || ct == ControlType.Menu || ct == ControlType.MenuBar ||
                            ct == ControlType.MenuItem || ct == ControlType.ToolBar || ct == ControlType.TitleBar || ct == ControlType.StatusBar ||
                            ct == ControlType.ScrollBar || ct == ControlType.Header || ct == ControlType.HeaderItem || ct == ControlType.DataGrid ||
                            ct == ControlType.Tree || ct == ControlType.TreeItem || ct == ControlType.ComboBox || ct == ControlType.Hyperlink ||
                            ct == ControlType.Thumb)
                            return true;
                        if (ct == ControlType.List || ct == ControlType.ListItem)
                        {
                            // 只有明显位于左侧且宽度不过半的列表才当作侧栏/历史会话；聊天消息流自身也可能是 List。
                            try
                            {
                                var br = cur.Current.BoundingRectangle;
                                if (!double.IsNaN(br.Width) && br.Width > 0)
                                {
                                    double rightRel = br.Left + br.Width - wr.Left;
                                    if (br.Width < ww * 0.52 && rightRel < ww * 0.38) return true;
                                }
                            }
                            catch { }
                        }
                        // 没有标准 List 语义的自绘侧栏（WinForms Panel/Qt Pane）：窄、贴左、纵贯大半窗口的容器也算侧栏。
                        if (cur != root && (ct == ControlType.Pane || ct == ControlType.Group || ct == ControlType.Custom))
                        {
                            try
                            {
                                var pb = cur.Current.BoundingRectangle;
                                if (!double.IsNaN(pb.Width) && pb.Width > 0 && pb.Height > 0)
                                {
                                    double leftRel = pb.Left - wr.Left;
                                    double rightRel = pb.Left + pb.Width - wr.Left;
                                    double hh = wr.Bottom - wr.Top;
                                    if (leftRel <= 48 * scale && rightRel <= Math.Min(330.0 * scale, ww * 0.30) && pb.Height >= hh * 0.45) return true;
                                }
                            }
                            catch { }
                        }
                    }

                    if (cur == root) break;
                    AutomationElement parent = null;
                    try { parent = walker.GetParent(cur); } catch { }
                    if (parent == null) break;
                    cur = parent;
                }
            }
            catch { }
            return false;
        }

        private static AutomationElementCollection FindAllCached(AutomationElement root, ControlType type, CacheRequest cache)
        {
            var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, type);
            if (cache == null) return root.FindAll(TreeScope.Descendants, cond);
            using (cache.Activate()) { return root.FindAll(TreeScope.Descendants, cond); }
        }

        private static bool TryGetCachedRect(AutomationElement el, out RectD rd)
        {
            rd = new RectD();
            try
            {
                var r = el.Cached.BoundingRectangle;
                if (double.IsNaN(r.Left) || double.IsNaN(r.Top) || double.IsNaN(r.Width) || double.IsNaN(r.Height)) return false;
                if (double.IsInfinity(r.Left) || double.IsInfinity(r.Top) || r.Width <= 0 || r.Height <= 0) return false;
                rd.L = r.Left; rd.T = r.Top; rd.R = r.Left + r.Width; rd.B = r.Top + r.Height;
                return true;
            }
            catch { return false; }
        }

        private static bool IsPointTopmostForWindow(IntPtr hwnd, double sx, double sy)
        {
            try
            {
                var pt = new POINT { X = (int)Math.Round(sx), Y = (int)Math.Round(sy) };
                IntPtr hit = WindowFromPoint(pt);
                if (hit == IntPtr.Zero) return false;
                IntPtr ra = GetAncestor(hwnd, GA_ROOT);
                IntPtr rb = GetAncestor(hit, GA_ROOT);
                if (ra != IntPtr.Zero && rb == ra) return true;
                uint pa, pb;
                GetWindowThreadProcessId(hwnd, out pa);
                GetWindowThreadProcessId(hit, out pb);
                // 同进程但不同顶层窗：多为同应用弹窗/浮层盖住了按钮 → 不算可点。
                // 不同进程：只是别的窗口压在后台 AI 上，后台任务仍应保留探测。
                if (pa != 0 && pa == pb) return false;
                return true;
            }
            catch { return true; }
        }

        private static AutomationElement PickMainDocument(AutomationElement root, RECT wr, CacheRequest cache)
        {
            try
            {
                var docs = FindAllCached(root, ControlType.Document, cache);
                if (docs == null || docs.Count == 0) return root;
                int ww = wr.Right - wr.Left, wh = wr.Bottom - wr.Top;
                AutomationElement best = null;
                double bestArea = 0;
                int n = Math.Min(docs.Count, 10);
                for (int i = 0; i < n; i++)
                {
                    try
                    {
                        var de = docs[i];
                        bool off = false;
                        try { off = de.Cached.IsOffscreen; } catch { }
                        if (off) continue;
                        RectD rd;
                        if (!TryGetCachedRect(de, out rd)) continue;
                        if (rd.W < ww * 0.55 || rd.H < wh * 0.45) continue;
                        double area = rd.W * rd.H;
                        if (area > bestArea) { bestArea = area; best = de; }
                    }
                    catch { }
                }
                return best ?? root;
            }
            catch { return root; }
        }

        private static string TryReadBrowserUrl(IntPtr hwnd)
        {
            try
            {
                var root = AutomationElement.FromHandle(hwnd);
                if (root == null) return "";
                CacheRequest cache = null;
                try
                {
                    cache = new CacheRequest();
                    cache.Add(AutomationElement.NameProperty);
                    cache.Add(AutomationElement.ControlTypeProperty);
                    cache.Add(AutomationElement.AutomationIdProperty);
                    cache.Add(AutomationElement.HelpTextProperty);
                    cache.Add(AutomationElement.IsOffscreenProperty);
                }
                catch { cache = null; }
                var edits = FindAllCached(root, ControlType.Edit, cache);
                if (edits == null) return "";
                int bestScore = 0;
                string best = "";
                int n = Math.Min(edits.Count, 24);
                for (int i = 0; i < n; i++)
                {
                    try
                    {
                        var e = edits[i];
                        bool off = false;
                        try { off = e.Cached.IsOffscreen; } catch { }
                        if (off) continue;
                        string nm = "";
                        string aid = "";
                        try { nm = (e.Cached.Name ?? "").ToLowerInvariant(); } catch { }
                        try { aid = (e.Cached.AutomationId ?? "").ToLowerInvariant(); } catch { }
                        string hint = nm + " " + aid;
                        int score = 0;
                        if (hint.IndexOf("address", StringComparison.Ordinal) >= 0 || hint.IndexOf("地址") >= 0 ||
                            hint.IndexOf("omnibox", StringComparison.Ordinal) >= 0 || hint.IndexOf("search bar", StringComparison.Ordinal) >= 0 ||
                            hint.IndexOf("url", StringComparison.Ordinal) >= 0) score = 2;
                        object vp;
                        if (!e.TryGetCurrentPattern(ValuePattern.Pattern, out vp)) continue;
                        string val = "";
                        try { val = (((ValuePattern)vp).Current.Value ?? "").Trim(); } catch { }
                        if (val.Length == 0) continue;
                        bool urlLike = val.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || val.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                        if (score == 0)
                        {
                            if (!urlLike) continue;
                            score = 1;
                        }
                        if (score > bestScore) { bestScore = score; best = val; }
                        if (score >= 2 && urlLike) break;
                    }
                    catch { }
                }
                return best;
            }
            catch { return ""; }
        }

        private static void ScanWindowBounded(IntPtr hwnd, string app, List<Item> items, ref int barPct, ref ulong fpHash, ref int fpChars, ref int fpLong, ref ulong bodyHash, ref int bodyChars, out string scope)
        {
            scope = "window";
            RECT wr;
            if (!GetWindowRect(hwnd, out wr)) return;
            int ww = wr.Right - wr.Left, wh = wr.Bottom - wr.Top;
            if (ww < 160 || wh < 100) return;
            double scale = 1.0;
            try
            {
                uint dpi = GetDpiForWindow(hwnd);
                if (dpi >= 72) scale = Math.Max(0.75, Math.Min(3.5, dpi / 96.0));
            }
            catch { }

            AutomationElement root = null;
            try { root = AutomationElement.FromHandle(hwnd); } catch { }
            int validText = 0;
            CacheRequest cache = null;
            try
            {
                cache = new CacheRequest();
                cache.Add(AutomationElement.NameProperty);
                cache.Add(AutomationElement.ControlTypeProperty);
                cache.Add(AutomationElement.IsOffscreenProperty);
                cache.Add(AutomationElement.IsEnabledProperty);
                cache.Add(AutomationElement.BoundingRectangleProperty);
                cache.Add(AutomationElement.HelpTextProperty);
                cache.Add(AutomationElement.AutomationIdProperty);
            }
            catch { cache = null; }

            if (root != null)
            {
                AutomationElement scanRoot = PickMainDocument(root, wr, cache);
                if (scanRoot != null && !ReferenceEquals(scanRoot, root)) scope = "document";
                if (scanRoot == null) scanRoot = root;
                var btnList = new List<AutomationElement>();
                var textList = new List<AutomationElement>();
                var barList = new List<AutomationElement>();
                try
                {
                    // 分类型 FindAll（兼容 WinForms/Qt/Chromium 各 UIA 提供者），属性读取全部走 CacheRequest 的 Cached 快照，
                    // 避免逐节点跨进程 Current 查询；实测同等噪声场景 1.4–1.8s → 0.5–0.85s。
                    var btns = FindAllCached(scanRoot, ControlType.Button, cache);
                    if (btns != null) { int n = Math.Min(btns.Count, 140); for (int i = 0; i < n; i++) btnList.Add(btns[i]); }
                    var texts = FindAllCached(scanRoot, ControlType.Text, cache);
                    if (texts != null) { int n = Math.Min(texts.Count, 800); for (int i = 0; i < n; i++) textList.Add(texts[i]); }
                    var bars = FindAllCached(scanRoot, ControlType.ProgressBar, cache);
                    if (bars != null) { int n = Math.Min(bars.Count, 12); for (int i = 0; i < n; i++) barList.Add(bars[i]); }
                }
                catch { }

                // 1) 按钮：只收可见、可用、位于内容区、且不在工具栏/侧栏列表里的按钮。
                try
                {
                    int bn = btnList.Count;
                    for (int i = 0; i < bn; i++)
                    {
                        try
                        {
                            var be = btnList[i];
                            bool en = true;
                            try { en = be.Cached.IsEnabled; } catch { }
                            if (!en) continue;
                            string name = "";
                            try { name = (be.Cached.Name ?? "").Trim(); } catch { }
                            if (name.Length == 0)
                            {
                                // 图标型按钮：aria-label 可能落在 HelpText / AutomationId。
                                try { name = (be.Cached.HelpText ?? "").Trim(); } catch { }
                                if (name.Length == 0) { try { name = (be.Cached.AutomationId ?? "").Trim(); } catch { } }
                            }
                            if (name.Length < 2 || name.Length > 60) continue;
                            bool off = false;
                            try { off = be.Cached.IsOffscreen; } catch { }
                            if (off) continue;
                            RectD rd;
                            if (!TryGetCachedRect(be, out rd)) continue;
                            double cx = (rd.L + rd.R) / 2.0 - wr.Left;
                            double cy = (rd.T + rd.B) / 2.0 - wr.Top;
                            if (!InContentZone(cx, cy, ww, wh, true, scale)) continue;
                            if (IsBlockedAncestor(be, scanRoot, wr, scale)) continue;
                            bool topmost = IsPointTopmostForWindow(hwnd, (rd.L + rd.R) / 2.0, (rd.T + rd.B) / 2.0);
                            items.Add(new Item { Text = name, Button = true, Tail = true, Topmost = topmost, Nx = cx / ww, Ny = cy / wh, Bottom = (rd.B - wr.Top) / wh });
                        }
                        catch { }
                    }
                }
                catch { }

                // 2) 文本：只统计可见且在内容区的节点；短文本再做祖先容器校验。
                //    指纹也只基于这些节点，侧栏历史/后台浮窗/离屏虚拟列表的文本不再影响“仍在输出”的判断。
                try
                {
                    int tn = textList.Count;
                    var temp = new List<Item>();
                    for (int i = 0; i < tn; i++)
                    {
                        try
                        {
                            var te = textList[i];
                            string name = (te.Cached.Name ?? "").Trim();
                            if (name.Length < 2) continue;
                            RectD rd;
                            if (!TryGetCachedRect(te, out rd)) continue;
                            double cx = (rd.L + rd.R) / 2.0 - wr.Left;
                            double cy = (rd.T + rd.B) / 2.0 - wr.Top;
                            if (!InContentZone(cx, cy, ww, wh, false, scale)) continue;
                            bool off = false;
                            try { off = te.Cached.IsOffscreen; } catch { }
                            if (off) continue;
                            if (IsChromeText(name)) continue;
                            bool shortCand = name.Length <= 60;
                            if (shortCand && IsBlockedAncestor(te, scanRoot, wr, scale)) continue;
                            validText++;
                            // 指纹覆盖所有长度文本（含 >60 的长推理/回答正文），仅用于活跃/流式变化判断，不落盘。
                            fpChars += name.Length;
                            if (name.Length > 60) fpLong++;
                            fpHash = FpMix(fpHash, name);
                            // 正文指纹只收长文本（≥20 字），用于区分“推理/回答真的在流式增长”与“计时器/光标闪动”。
                            if (name.Length >= 20) { bodyChars += name.Length; bodyHash = FpMix(bodyHash, name); }
                            if (shortCand)
                                temp.Add(new Item { Text = name, Button = false, Nx = cx / ww, Ny = cy / wh, Bottom = (rd.B - wr.Top) / wh });
                        }
                        catch { }
                    }
                        // 按视觉纵坐标排序，只有靠下、靠后的短文本才视为当前状态行（不再依赖 UIA 遍历下标）。
                    temp.Sort((a, b) => a.Bottom.CompareTo(b.Bottom));
                    int tailStart = temp.Count < 6 ? 0 : (int)(temp.Count * 0.58);
                    for (int i = 0; i < temp.Count; i++)
                    {
                        var it = temp[i];
                        it.Tail = i >= tailStart && it.Ny >= 0.14;
                        items.Add(it);
                    }
                }
                catch { }

                // 3) 进度条：只认内容区下半部分、横向长条形状的进度条，排除侧栏额度条/下载小图标。
                try
                {
                    int cn = barList.Count;
                    for (int i = 0; i < cn; i++)
                    {
                        try
                        {
                            var ba = barList[i];
                            bool off = false;
                            try { off = ba.Cached.IsOffscreen; } catch { }
                            if (off) continue;
                            RectD rd;
                            if (!TryGetCachedRect(ba, out rd)) continue;
                            double cx = (rd.L + rd.R) / 2.0 - wr.Left;
                            double cy = (rd.T + rd.B) / 2.0 - wr.Top;
                            if (!InContentZone(cx, cy, ww, wh, false, scale)) continue;
                            // 任务进度条通常是内容列底部一条较宽的居中横条；窄小的下载/额度/播放条不算。
                            if (cy < wh * 0.35 || cy > wh * 0.94 || rd.H > 26 * scale) continue;
                            if (rd.W < Math.Max(220.0 * scale, ww * 0.35) || rd.W > ww * 0.95) continue;
                            if (cx < ww * 0.20 || cx > ww * 0.82) continue;
                            if (IsBlockedAncestor(ba, scanRoot, wr, scale)) continue;
                            object rp;
                            if (ba.TryGetCurrentPattern(RangeValuePattern.Pattern, out rp))
                            {
                                var rv = (RangeValuePattern)rp;
                                double val = rv.Current.Value, max = rv.Current.Maximum, min = rv.Current.Minimum;
                                if (max > min)
                                {
                                    int p = (int)Math.Round((val - min) * 100.0 / (max - min));
                                    if (p >= 0 && p <= 100 && p > barPct) barPct = p;
                                }
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }

            // 仅在 UIA 完全拿不到文本时回退到 Win32 子窗口（经典 Win32/部分 Qt 浮窗）。
            if (validText == 0)
                ScanWin32Fallback(hwnd, wr, scale, items, ref barPct, ref fpHash, ref fpChars, ref fpLong, ref bodyHash, ref bodyChars);
        }

        private static void ScanWin32Fallback(IntPtr hwnd, RECT wr, double scale, List<Item> items, ref int barPct, ref ulong fpHash, ref int fpChars, ref int fpLong, ref ulong bodyHash, ref int bodyChars)
        {
            int ww = wr.Right - wr.Left, wh = wr.Bottom - wr.Top;
            int winBarPct = barPct;
            var temp = new List<Item>();
            ulong lfpHash = fpHash, lbodyHash = bodyHash;
            int lfpChars = fpChars, lfpLong = fpLong, lbodyChars = bodyChars;
            EnumChildWindows(hwnd, (c, l) =>
            {
                try
                {
                    if (!IsWindowVisible(c)) return true;
                    RECT cr;
                    if (!GetWindowRect(c, out cr)) return true;
                    int cw = cr.Right - cr.Left, ch = cr.Bottom - cr.Top;
                    if (cw <= 0 || ch <= 0) return true;
                    double cx = (cr.Left + cr.Right) / 2.0 - wr.Left;
                    double cy = (cr.Top + cr.Bottom) / 2.0 - wr.Top;
                    var cls = new StringBuilder(64);
                    GetClassName(c, cls, cls.Capacity);
                    string cn = cls.ToString();
                    bool isButton = string.Equals(cn, "Button", StringComparison.OrdinalIgnoreCase);
                    if (!InContentZone(cx, cy, ww, wh, isButton, scale)) return true;

                    int len = GetWindowTextLength(c);
                    string t = "";
                    if (len > 0 && len < 160)
                    {
                        var sb = new StringBuilder(len + 2);
                        GetWindowText(c, sb, sb.Capacity);
                        t = sb.ToString().Trim();
                    }
                    if (t.Length >= 2 && t.Length <= 60 && !IsChromeText(t))
                    {
                        if (isButton)
                            items.Add(new Item { Text = t, Button = true, Tail = true, Topmost = IsPointTopmostForWindow(hwnd, (cr.Left + cr.Right) / 2.0, (cr.Top + cr.Bottom) / 2.0), Nx = cx / ww, Ny = cy / wh, Bottom = (cr.Bottom - wr.Top) / wh });
                        else
                        {
                            lfpChars += t.Length;
                            if (t.Length > 60) lfpLong++;
                            lfpHash = FpMix(lfpHash, t);
                            if (t.Length >= 20) { lbodyChars += t.Length; lbodyHash = FpMix(lbodyHash, t); }
                            temp.Add(new Item { Text = t, Button = false, Nx = cx / ww, Ny = cy / wh, Bottom = (cr.Bottom - wr.Top) / wh });
                        }
                    }
                    if (cn == "msctls_progress32" && cy >= wh * 0.35 && cy <= wh * 0.94 && ch <= 26 * scale &&
                        (cr.Right - cr.Left) >= Math.Max(220 * scale, ww * 0.35) && (cr.Right - cr.Left) <= ww * 0.95 && cx >= ww * 0.20 && cx <= ww * 0.82)
                    {
                        long pos = SendMessage(c, PBM_GETPOS, IntPtr.Zero, IntPtr.Zero).ToInt64();
                        long hi = SendMessage(c, PBM_GETRANGE, (IntPtr)1, IntPtr.Zero).ToInt64();
                        long lo = SendMessage(c, PBM_GETRANGE, IntPtr.Zero, IntPtr.Zero).ToInt64();
                        if (hi > lo)
                        {
                            int p = (int)Math.Round((pos - lo) * 100.0 / (hi - lo));
                            if (p >= 0 && p <= 100 && p > winBarPct) winBarPct = p;
                        }
                    }
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            barPct = winBarPct;
            fpHash = lfpHash; bodyHash = lbodyHash; fpChars = lfpChars; fpLong = lfpLong; bodyChars = lbodyChars;
            temp.Sort((a, b) => a.Bottom.CompareTo(b.Bottom));
            int tailStart = temp.Count < 6 ? 0 : (int)(temp.Count * 0.58);
            for (int i = 0; i < temp.Count; i++)
            {
                var it = temp[i];
                it.Tail = i >= tailStart && it.Ny >= 0.14;
                items.Add(it);
            }
        }

        private static ulong FpMix(ulong h, string s)
        {
            unchecked
            {
                for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 1099511628211UL; }
                h ^= 10; h *= 1099511628211UL;
            }
            return h;
        }

        
        // ---------- 文本判定 ----------

        // 停止按钮：各客户端文案不一，允许“停止/终止/中断/取消+生成/回答/思考/搜索/任务”等常见组合。
        private static readonly Regex StopBtnRx = new Regex(
            @"^(停止(生成|发送|回答|内容|响应|输出|流式传输|回复|思考|深度思考|推理|任务|执行|运行|操作|搜索|播放|分析|检索|调用|编辑|编译|运行代码|生成回答|生成内容|回答问题)?|" +
            @"终止(生成|回答|任务|执行|输出|运行)?|中断(生成|回答|输出|思考|任务|执行)?|中止(生成|回答|输出|任务)?|" +
            @"取消(生成|回答|响应|任务|运行)|暂停(生成|回答|输出)?|" +
            @"Stop( generation| generating| streaming| responding| response| output| thinking| reasoning| searching| browsing| agent| task| run| coding)?" +
            @"( response)?|Cancel( generation| response| task| run)|Interrupt( generation| response)?|Abort( generation| response)?)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // 只接受“状态样式”的整行短文本（锚定），聊天句子不会整行命中。
        private static readonly Regex StatusCnRx = new Regex(
            @"^((正在)?(深度|深入)?思考中|思索中|正在思索|推理中|正在推理|推演中|正在推演|复盘中|正在构思|构思中|" +
            @"搜索中|检索中|查询中|正在查询|阅读中|正在阅读|浏览中|正在浏览|分析中|正在分析|整理中|正在整理|汇总中|正在汇总|归纳中|正在归纳|" +
            @"生成中|正在生成|执行中|正在执行|运行中|正在运行|处理中|正在处理|规划中|正在规划|任务执行中|执行任务中|正在压缩上下文|正在工作中|工作中|" +
            @"正在检索|正在查资料|正在查找资料|正在查找|正在搜索|正在联网搜索|正在搜索网页|正在深入搜索|深度搜索中|联网搜索中|正在浏览网页|正在阅读网页|正在打开网页|正在分析资料|正在理解|正在解析|正在消化|" +
            @"正在整合信息|正在处理搜索结果|正在总结|正在比较|正在评估|正在校验|正在审核|正在审查|正在验证|正在撰写|撰写中|正在编写|正在编写代码|正在写作|写作中|正在输出|正在回答|正在响应|正在润色|正在排版|正在组织语言|" +
            @"正在调用工具|调用工具中|正在调用|正在操作电脑|正在操作|正在检查|正在修复|正在调试|正在测试|正在编译|正在部署|正在安装|正在下载|正在上传|正在加载|正在等待|等待中|正在等待工具|正在等待响应|正在同步|正在准备|正在初始化|正在连接|正在尝试|正在优化|正在重构|正在构建|正在创建|正在生成回答|正在生成内容|" +
            @"思考中|推理中|分析中)[.。…\s]*$|" +
            @"^豆包正在(思考|操作电脑|执行|搜索|推理|分析|生成)[^，。,.!?！？]{0,10}[.。…\s]*$|" +
            @"^正在(搜索网页|搜索|深入搜索|深度搜索|联网搜索|联网|分析|深入分析|推理|深度思考|思考|工作|生成|生成回答|回答|响应|撰写|写作|编写|编写代码|执行|运行|操作电脑|操作|读取|查看|编辑|润色|整理|检索|查找|浏览|浏览网页|规划|处理|总结|归纳|汇总|整合|比较|评估|验证|调用工具|调用|压缩上下文|翻译)[^，。,.!?！？;；]{0,14}[.。…\s]*$",
            RegexOptions.Compiled);

        private static readonly Regex StatusEnRx = new Regex(
            @"^(Thinking( harder| longer| deeper| deeply)?( for \d+(\.\d+)?\s*(s|sec|seconds?))?|Reasoning|Analyzing( request| results| data)?|Reviewing( sources| results)?|" +
            @"Searching( the web| for sources| deeper| for information)?|Browsing( the web| sources| pages)?|Reading( page| sources| files| results)?|" +
            @"Generating( response| answer| content| code)?|Responding|Answering|Drafting|Composing|Writing( response| answer| code)?|Summarizing|Synthesizing|" +
            @"Working( on it)?|Running|Executing( code| command| task)?|Running (command|code|tests|task)|Applying changes|Making edits|Editing|Planning|Processing|Streaming|" +
            @"Calling tool|Using tool|Verifying|Testing|Checking|Debugging|Building|Compiling|Installing|Downloading|Uploading|Waiting( for tool| for response)?|Loading|Compacting context|" +
            @"Thought for \d+(\.\d+)?\s*(s|sec|seconds?)|Worked for \d+(\.\d+)?\s*(s|sec|seconds?)|Searching for \d+)"
            + @"(\s*(\.\.\.|…))?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex StepCnRx = new Regex(
            @"第\s*(\d{1,2})\s*步(?:\s*[/／]\s*(?:共\s*)?(\d{1,2})\s*步?)?",
            RegexOptions.Compiled);
        private static readonly Regex StepEnRx = new Regex(
            @"(?:Step|步骤)\s*(\d{1,2})\s*(?:[/／]|of|共)\s*(\d{1,2})|Step\s*(\d{1,2})\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex PctRx = new Regex(@"(\d{1,3})\s*[%％]", RegexOptions.Compiled);

        // ui195：把“进行中计时”和“完成态最终用时”彻底拆开。
        // 进行中：深度求索中，用时 24 秒 / 已思考 12 秒?? 不，已思考属最终态；见 FinalSummaryRx。
        // 支持 12 秒、1 分 24 秒、1m 05s、4m 16s、1h 02m 03s、12.3s、01:24。
        private const string DurationPat = @"(?:\d+\s*(?:小时|h|hr|hrs)\s*)?(?:\d+\s*(?:分钟|分|m|min|mins)\s*)?(?:\d+(?:\.\d+)?\s*(?:秒钟|秒|seconds?|secs?|s))|(?:\d{1,2}:)?\d{1,2}:\d{2}";

        private static readonly Regex LiveTimerRx = new Regex(
            @"^(?:豆包)?(?:正在)?(?:深度|深入)?(?:思考|求索|推理|分析|搜索|检索|阅读|浏览|处理)中?\s*[，,·|｜:：]?\s*(?:已?用时|已?耗时|已思考|共用了?|用了)\s*[:：]?\s*(?<d>" + DurationPat + @")\s*$|" +
            @"^(?:Thinking|Reasoning|Searching|Reading|Analyzing|Working|Generating|Reviewing)(?:(?:\s+(?:for|harder|deeper|longer|the web|sources|files|pages|code))|\s*\.{2,3}|\s*…)*\s*(?<d>\d+(?:\.\d+)?\s*(?:s|sec|secs|seconds?))\s*$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // 完成态/过去时用时：已深度思考（用时 24 秒）/ 已思考 12 秒 / Thought for 12s / Worked for 1m 5s
        private static readonly Regex FinalSummaryRx = new Regex(
            @"^(?:已|已经)?(?:(?:深度|深入)思考|思考)\s*[（(]?\s*(?:用时|耗时|共用了?|用了)?\s*[:：]?\s*(?<d>" + DurationPat + @")\s*[)）]?\s*$|" +
            @"^(?:用时|耗时)\s*[:：]?\s*(?<d>" + DurationPat + @")\s*$|" +
            // ui221：豆包 Agent 任务完成头“已处理 18 分 11 秒”
            @"^已处理\s*(?<d>" + DurationPat + @")\s*$|" +
            @"^(?:Thought|Worked|Reasoned|Searched|Ran)\s+for\s+(?<d>" + DurationPat + @")(?:\s+.*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static double ParseDurationSec(string raw)
        {
            string s = (raw ?? "").Trim().ToLowerInvariant();
            if (s.Length == 0) return -1;
            try
            {
                var cm = Regex.Match(s, @"^(?:(\d{1,2}):)?(\d{1,2}):(\d{2})$");
                if (cm.Success)
                {
                    double hh = cm.Groups[1].Success ? int.Parse(cm.Groups[1].Value) : 0;
                    double mm = int.Parse(cm.Groups[2].Value);
                    double ss = int.Parse(cm.Groups[3].Value);
                    return hh * 3600 + mm * 60 + ss;
                }
                double total = 0;
                Match m;
                m = Regex.Match(s, @"(\d+(?:\.\d+)?)\s*(?:小时|h|hr|hrs)");
                if (m.Success) total += double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 3600;
                m = Regex.Match(s, @"(\d+(?:\.\d+)?)\s*(?:分钟|分|m|min|mins)");
                if (m.Success) total += double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 60;
                m = Regex.Match(s, @"(\d+(?:\.\d+)?)\s*(?:秒钟|秒|seconds?|secs?|s)");
                if (m.Success) total += double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (total > 0) return total;
                m = Regex.Match(s, @"(\d+(?:\.\d+)?)");
                if (m.Success) return double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch { }
            return -1;
        }

        // 思考完成标记（不是整项任务完成！例如豆包“已完成思考”之后还会继续边想边搜）。
        private static readonly Regex ThoughtDoneRx = new Regex(
            @"^(?:已完成|完成)(?:深度|深入)?(?:思考|推理)\s*[（(].*[)）]?\s*[>›\s]*$|" +
            @"^已(?:深度|深入)?(?:思考|推理)\s*[>›\s]*$|" +
            @"^(?:思考完成|思考完毕|深度思考完成|深入思考完成|推理完成|思考结束)\s*[>›\s]*$",
            RegexOptions.Compiled);

        // 搜索/阅读结果计数行。
        private static readonly Regex RefInfoRx = new Regex(
            @"^(?:已)?(?:找到|搜索到|检索到|搜集到|查找到|引用|参考|阅读了?|浏览了?)\s*\d+\s*(?:篇|个|条|份)?\s*(?:参考)?(?:资料|网页|来源|文献|结果|页面|文章)(?:作为参考)?\s*[>›\s]*$|" +
            @"^(?:已)?(?:搜索|检索|搜索网页|联网搜索|阅读|浏览)(?:完成|完毕|结束)\s*[>›\s]*$|" +
            @"^\d+\s*(?:sources?|references?|pages?|results?)(?:\s+(?:found|searched|read|used|reviewed))?\s*$|" +
            @"^(?:Found|Searched|Read|Used|Reviewed)\s+\d+\s+(?:sources?|references?|pages?|results?|websites?)(?:\s+.*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // 明确整项任务完成（不含“已完成思考/思考完成”）。
        private static readonly Regex CompletionRx = new Regex(
            @"^(?:已完成|完成|回答完成|生成完成|回复完成|任务完成|任务已完成|全部完成|处理完成|执行完成|对话完成|Done|Completed|Finished|Response complete|Generation complete|Task complete|All done)[.。!！\s]*$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex StepActionRx = new Regex(
            @"(正在|执行|调用|搜索|读取|浏览|分析|生成|写入|编辑|操作|运行|处理|检查|打开|点击|等待|规划|思考)",
            RegexOptions.Compiled);

        private static bool IsWeakStatus(string s)
        {
            string t = (s ?? "").Trim();
            if (t.Length == 0) return false;
            if (t.IndexOf("正在", StringComparison.Ordinal) >= 0 || t.IndexOf("仍在", StringComparison.Ordinal) >= 0) return false;
            bool hasCjk = false;
            for (int i = 0; i < t.Length; i++)
            {
                if (t[i] >= 0x4E00 && t[i] <= 0x9FFF) { hasCjk = true; break; }
            }
            if (!hasCjk)
            {
                if (t.EndsWith("...", StringComparison.Ordinal) || t.EndsWith("…", StringComparison.Ordinal)) return false;
                string low = t.ToLowerInvariant();
                if (low.IndexOf(" for ") >= 0 || low.IndexOf(" the ") >= 0 || low.IndexOf(" on ") >= 0 ||
                    low.IndexOf(" tool") >= 0 || low.IndexOf(" code") >= 0 || low.IndexOf(' ') >= 0) return false;
                return true;
            }
            // 无“正在”的短状态（思考中/搜索中/任务执行中…）只算弱证据，必须在窗口下半区（≥50% 高度）才采信。
            return true;
        }

        private static Sample Analyze(List<Item> items, int barPct, string title, string app, string fingerprint)
        {
            var sample = new Sample { Task = CleanTitle(title, app), Fingerprint = fingerprint ?? "" };
            if (items == null || items.Count == 0) return sample;

            bool stopBtn = false;
            string stopName = "";
            string status = "";
            string summary = "";
            int summarySec = -1;
            string refInfo = "";
            bool thoughtDone = false;
            bool complete = false;
            string completeText = "";
            string stepLine = "";
            bool stepHasAction = false;
            int stepN = 0, stepM = 0;
            int pct = barPct;
            int textPct = -1;
            double textPctY = -1;
            int bestStatusRank = -1;
            double bestStatusNy = -1;
            double statusNy = -1, stepNy = -1, completeNy = -1;
            string liveTimerText = "";
            double liveTimerSec = -1;
            string timerPhase = "";
            bool doubaoDoneHeader = false;
            string statusDetail = "";
            var detailCandidates = new List<Item>();

            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                string s = (it.Text ?? "").Trim();
                if (s.Length == 0 || s.Length > 60) continue;
                if (it.Button)
                {
                    // 停止按钮也必须在窗口下半区（底部输入区/消息尾部），顶部工具栏里的“停止/取消”不算；
                    // ui195：还必须真实处于顶层可点（被同应用弹窗/浮层盖住的按钮不算），避免假停止按钮误判。
                    if (StopBtnRx.IsMatch(s) && it.Ny >= 0.24 && it.Topmost)
                    {
                        if (!stopBtn) { stopBtn = true; stopName = s; }
                    }
                    continue;
                }
                if (!it.Tail || it.Ny < 0.14) continue;

                if (s.Length <= 48)
                {
                    // ui195：先区分“最终用时摘要”和“进行中计时”。
                    // 最终摘要仅在窗口下半区采信；进行中计时单独记录，不置 thoughtDone、不强行切 generate。
                    Match sm0 = FinalSummaryRx.Match(s);
                    bool isSummary = false;
                    if (sm0.Success)
                    {
                        isSummary = true;
                        if (it.Ny >= 0.50)
                        {
                            double fsec = sm0.Groups["d"].Success ? ParseDurationSec(sm0.Groups["d"].Value) : -1;
                            summary = s;
                            if (fsec >= 0) summarySec = (int)Math.Round(fsec);
                            thoughtDone = true;
                            // ui221：豆包 Agent 完成头“已处理 18 分 11 秒”（与“已深度思考（用时…）”区分，单独交给状态机核查新旧）
                            if (s.StartsWith("已处理", StringComparison.Ordinal)) { doubaoDoneHeader = true; completeNy = it.Ny; }
                        }
                    }
                    if (!isSummary)
                    {
                        Match lm = LiveTimerRx.Match(s);
                        if (lm.Success && it.Ny >= 0.38)
                        {
                            double lsec = lm.Groups["d"].Success ? ParseDurationSec(lm.Groups["d"].Value) : -1;
                            if (lsec >= 0)
                            {
                                liveTimerText = s;
                                liveTimerSec = lsec;
                                string tl = s.ToLowerInvariant();
                                if (tl.IndexOf("搜索") >= 0 || tl.IndexOf("检索") >= 0 || tl.IndexOf("search") >= 0) timerPhase = "search";
                                else if (tl.IndexOf("阅读") >= 0 || tl.IndexOf("浏览") >= 0 || tl.IndexOf("read") >= 0) timerPhase = "read";
                                else if (tl.IndexOf("分析") >= 0 || tl.IndexOf("分析") >= 0 || tl.IndexOf("analy") >= 0) timerPhase = "analyze";
                                else if (tl.IndexOf("生成") >= 0 || tl.IndexOf("回答") >= 0 || tl.IndexOf("generate") >= 0) timerPhase = "generate";
                                else timerPhase = "think";
                                // 计时行本身也是活跃状态；前缀里有明确阶段词才写入 StatusLine，纯用时行交给计时/停止按钮判定。
                                string lbase = timerPhase == "think" ? "正在深入思考"
                                    : (timerPhase == "search" ? "正在搜索"
                                    : (timerPhase == "read" ? "正在阅读"
                                    : (timerPhase == "analyze" ? "正在分析"
                                    : (timerPhase == "generate" ? "正在生成回答" : "正在深入思考"))));
                                if (status.Length == 0 || it.Ny >= bestStatusNy)
                                {
                                    status = lbase; statusNy = it.Ny; bestStatusNy = Math.Max(bestStatusNy, it.Ny);
                                    if (bestStatusRank < 2) bestStatusRank = 2;
                                }
                            }
                        }
                        else
                        {
                            if (CompletionRx.IsMatch(s))
                            {
                                // 完成行只在窗口下半区采信，避免顶部状态标签/历史消息里的“已完成”提前收尾。
                                if (it.Ny >= 0.50) { complete = true; completeText = s; completeNy = it.Ny; }
                            }
                            else if (ThoughtDoneRx.IsMatch(s)) { if (it.Ny >= 0.50) thoughtDone = true; }
                            else if (RefInfoRx.IsMatch(s)) { if (it.Ny >= 0.50) refInfo = s; }
                            else if (StatusCnRx.IsMatch(s) || StatusEnRx.IsMatch(s))
                            {
                                bool weak = IsWeakStatus(s);
                                if (!weak || it.Ny >= 0.50)
                                {
                                    int rank = weak ? 1 : 2;
                                    // 强证据优先；同强度取视觉位置最靠下的那条，避免被历史/上方状态行覆盖。
                                    if (rank > bestStatusRank || (rank == bestStatusRank && it.Ny >= bestStatusNy))
                                    {
                                        status = s; bestStatusRank = rank; bestStatusNy = it.Ny; statusNy = it.Ny;
                                    }
                                }
                            }
                        }
                    }
                }

                if (s.Length <= 48 && it.Ny >= 0.25)
                {
                    Match sm = StepCnRx.Match(s);
                    if (sm.Success && int.TryParse(sm.Groups[1].Value, out int n1))
                    {
                        int m1 = 0;
                        if (sm.Groups[2].Success) int.TryParse(sm.Groups[2].Value, out m1);
                        if (StepActionRx.IsMatch(s) || s.Length <= 6)
                        {
                            stepLine = s; stepN = n1; stepM = m1; stepHasAction = StepActionRx.IsMatch(s); stepNy = it.Ny;
                        }
                    }
                    else
                    {
                        Match em = StepEnRx.Match(s);
                        if (em.Success)
                        {
                            string g = em.Groups[1].Success ? em.Groups[1].Value : em.Groups[3].Value;
                            if (int.TryParse(g, out int n2))
                            {
                                int m2 = 0;
                                if (em.Groups[2].Success) int.TryParse(em.Groups[2].Value, out m2);
                                if (StepActionRx.IsMatch(s) || s.Length <= 10)
                                {
                                    stepLine = s; stepN = n2; stepM = m2; stepHasAction = StepActionRx.IsMatch(s); stepNy = it.Ny;
                                }
                            }
                        }
                    }
                }

                if (s.Length <= 24 && it.Ny >= 0.25)
                {
                    Match pm = PctRx.Match(s);
                    if (pm.Success && int.TryParse(pm.Groups[1].Value, out int pv) && pv >= 0 && pv <= 100 && it.Ny >= textPctY)
                    {
                        textPct = pv; textPctY = it.Ny;
                    }
                }
                if (s.Length >= 2 && s.Length <= 24 && it.Ny >= 0.25 && it.Ny <= 0.96) detailCandidates.Add(it);
            }
            // ui221：豆包 Agent 在“正在思考/正在工作中”右侧同一排显示当前具体动作（如“明确白膜抠取要求”“执行菜单操作并截图”）。
            // 只取与状态行同一视觉横带、无句末标点/数字的短文本作为步骤副标题，避免把正文/时间戳当步骤。
            if (status.Length > 0 && string.Equals(app, "豆包", StringComparison.OrdinalIgnoreCase) && statusNy >= 0)
            {
                string normStatus = NormalizeStatus(status);
                double bestDy = 0.045;
                for (int di = 0; di < detailCandidates.Count; di++)
                {
                    var dc = detailCandidates[di];
                    string dt = (dc.Text ?? "").Trim();
                    if (dt.Length < 2 || dt.Length > 24) continue;
                    if (dt == status || dt == normStatus || dt == summary || dt == completeText || dt == refInfo || dt == stepLine) continue;
                    if (StatusCnRx.IsMatch(dt) || StatusEnRx.IsMatch(dt) || ThoughtDoneRx.IsMatch(dt) || CompletionRx.IsMatch(dt)) continue;
                    if (dt.IndexOfAny(new[] { '。', '！', '？', '!', '?', '，', ',', '；', ';', '：', ':' }) >= 0) continue;
                    if (Regex.IsMatch(dt, @"\d")) continue;
                    if (dt.StartsWith("已", StringComparison.Ordinal) || dt.StartsWith("正在", StringComparison.Ordinal)
                        || dt.IndexOf("用时", StringComparison.Ordinal) >= 0 || dt.IndexOf("耗时", StringComparison.Ordinal) >= 0
                        || dt.IndexOf("秒", StringComparison.Ordinal) >= 0) continue;
                    double dy = Math.Abs(dc.Ny - statusNy);
                    if (dy <= bestDy) { bestDy = dy; statusDetail = dt; }
                }
            }
            if (pct < 0 && textPct >= 0) pct = textPct;

            // 只有“停止生成按钮”或“靠后的活跃状态整行”才算正在工作的硬证据；
            // 单独的“已完成思考/找到 N 篇参考资料/已深度思考（用时 N 秒）”只在过渡宽限里辅助推断，避免历史消息误报。
            // ui195：静态状态行在 Apply 的候选闸里还会再验一次“新鲜度”，这里先保留视觉判定。
            bool working = stopBtn || status.Length > 0;
            string phase = status.Length > 0 ? ClassifyPhase(status) : (stopBtn ? "" : "");
            if (stopBtn && phase.Length == 0)
            {
                string sn = stopName ?? "";
                if (sn.IndexOf("思考", StringComparison.Ordinal) >= 0 || sn.IndexOf("推理", StringComparison.Ordinal) >= 0) phase = "think";
                else if (sn.IndexOf("搜索", StringComparison.Ordinal) >= 0) phase = "search";
                else if (sn.IndexOf("生成", StringComparison.Ordinal) >= 0 || sn.IndexOf("回答", StringComparison.Ordinal) >= 0
                    || sn.IndexOf("响应", StringComparison.Ordinal) >= 0 || sn.IndexOf("输出", StringComparison.Ordinal) >= 0) phase = "generate";
                else if (sn.IndexOf("操作", StringComparison.Ordinal) >= 0 || sn.IndexOf("执行", StringComparison.Ordinal) >= 0) phase = "execute";
            }
            if (timerPhase.Length > 0 && (phase.Length == 0 || phase == "work")) phase = timerPhase;

            string step = "";
            if (working)
            {
                if (status.Length > 0) step = NormalizeStatus(status);
                else if (stepHasAction && stepLine.Length > 0) step = stepLine;
                else if (stopBtn)
                {
                    if (stopName.IndexOf("思考", StringComparison.Ordinal) >= 0) step = "正在深入思考";
                    else if (stopName.IndexOf("回答", StringComparison.Ordinal) >= 0 || stopName.IndexOf("响应", StringComparison.Ordinal) >= 0) step = "正在生成回答";
                    else step = "正在生成回答";
                }
            }
            if (stepN == 0 && stepLine.Length > 0)
            {
                Match em2 = StepEnRx.Match(stepLine);
                if (em2.Success)
                {
                    string g = em2.Groups[1].Success ? em2.Groups[1].Value : em2.Groups[3].Value;
                    int.TryParse(g, out stepN);
                    if (em2.Groups[2].Success) int.TryParse(em2.Groups[2].Value, out stepM);
                }
            }
            if (pct < 0 && stepM > 0 && stepN > 0)
                pct = (int)Math.Round(stepN * 100.0 / stepM);

            sample.Working = working;
            sample.StopBtn = stopBtn;
            sample.StopName = stopName;
            sample.Step = Clip(step, 40);
            sample.StatusLine = status ?? "";
            sample.StatusDetail = Clip(statusDetail, 24);
            sample.DoubaoDoneHeader = doubaoDoneHeader;
            sample.Phase = phase;
            sample.Progress = pct;
            sample.StepIndex = stepN;
            sample.StepTotal = stepM;
            sample.Summary = summary;
            sample.SummarySec = summarySec;
            sample.RefInfo = refInfo;
            sample.ThoughtDone = thoughtDone;
            sample.Complete = complete;
            sample.CompleteText = completeText;
            sample.StatusNy = statusNy;
            sample.StepNy = stepNy;
            sample.CompleteNy = completeNy;
            sample.LiveTimerText = liveTimerText;
            sample.LiveTimerSec = liveTimerSec;
            sample.TimerPhase = timerPhase;
            var raw = new StringBuilder();
            if (stopBtn) raw.Append("stop:").Append(stopName).Append(' ');
            if (status.Length > 0) raw.Append("status:").Append(status).Append(' ');
            if (liveTimerText.Length > 0) raw.Append("liveTimer:").Append(liveTimerText).Append(' ');
            if (summary.Length > 0) raw.Append("summary:").Append(summary).Append(' ');
            if (refInfo.Length > 0) raw.Append("ref:").Append(refInfo).Append(' ');
            if (thoughtDone) raw.Append("thoughtDone ");
            if (complete) raw.Append("complete:").Append(completeText).Append(' ');
            if (doubaoDoneHeader) raw.Append("doneHeader ");
            if (statusDetail.Length > 0) raw.Append("detail:").Append(statusDetail).Append(' ');
            if (stepLine.Length > 0) raw.Append("step:").Append(stepLine);
            sample.Raw = raw.ToString().Trim();
            return sample;
        }

        private static string PickTitle(List<WinInfo> wins, string app)
        {
            string fallback = "";
            for (int i = 0; i < wins.Count; i++)
            {
                string t = (wins[i].Title ?? "").Trim();
                if (t.Length == 0) continue;
                string l = t.ToLowerInvariant();
                // 跳过辅助窗口（虚拟光标/输入法）的标题，避免把 “VirtualCursor” 当成会话标题。
                if (l == "virtualcursor" || l == "default ime" || l == "msctfime ui" || l == "windows input experience") continue;
                if (!string.IsNullOrEmpty(app) && t.IndexOf(app, StringComparison.OrdinalIgnoreCase) >= 0) return t;
                if (fallback.Length == 0) fallback = t;
            }
            return fallback;
        }

        private static string CleanTitle(string title, string app)
        {
            string t = (title ?? "").Trim().TrimEnd('…', '.');
            if (t.Length == 0) return "";
            var suffixes = new[]
            {
                " - " + app, " — " + app, " | " + app,
                " - 豆包", " - DeepSeek", " - DeepSeek - 探索未至之境", " - ChatGPT", " - Kimi", " - Claude", " - Gemini",
                " - Google Chrome", " - Microsoft Edge", " - Microsoft​ Edge", " - Mozilla Firefox", " - Brave", " - Opera", " - Vivaldi", " - Arc",
                " - 个人 - Microsoft Edge", " - 工作 - Microsoft Edge"
            };
            bool changed = true;
            int guard = 0;
            while (changed && guard++ < 4)
            {
                changed = false;
                string lower = t.ToLowerInvariant();
                for (int i = 0; i < suffixes.Length; i++)
                {
                    string sf = suffixes[i];
                    if (lower.EndsWith(sf.ToLowerInvariant(), StringComparison.Ordinal))
                    {
                        t = t.Substring(0, t.Length - sf.Length).Trim();
                        changed = true;
                        break;
                    }
                }
            }
            if (t.Length == 0 || string.Equals(t, app, StringComparison.OrdinalIgnoreCase)) return "";
            if (t.Length > 40) t = t.Substring(0, 40);
            return t;
        }

        // ---------- 匹配目标 ----------

        private static bool ProcessMatches(string proc, string key)
        {
            if (proc == key) return true;
            if (key.Length <= 3)
                return proc.StartsWith(key + "-", StringComparison.Ordinal) || proc.StartsWith(key + ".", StringComparison.Ordinal) || proc.StartsWith(key + "_", StringComparison.Ordinal);
            return proc.StartsWith(key, StringComparison.Ordinal);
        }

        // ui194：宿主窗口（浏览器/Electron）只在标题确实像该 AI 产品页时命中，不再用“标题任意位置包含关键词”。
        // 例：“如何评价 ChatGPT - 知乎”“豆包使用教程 - 某博客”不再被当作 AI 窗口；“豆包 - 字节跳动…”“Kimi.ai - …”仍命中。
        private static bool TitleMatchesKey(string title, string key)
        {
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(key)) return false;
            string raw = title.ToLowerInvariant();
            string k = key.ToLowerInvariant();
            string[] reject = { "如何", "怎么", "怎样", "为什么", "为何", "是什么", "什么意思", "教程", "使用", "技巧", "指南", "评价", "测评", "对比", "哪个", "排行", "下载", "破解", "安装", "百科", "知乎", "贴吧", "博客", "新闻", "资讯", "推荐", "登录", "入口", "官网", "csdn", "bilibili", "抖音", "小红书" };
            for (int i = 0; i < reject.Length; i++)
                if (raw.IndexOf(reject[i], StringComparison.Ordinal) >= 0) return false;
            string[] parts = raw.Split(new[] { " - ", " | ", " — ", " – ", " · ", " _ ", "｜" }, StringSplitOptions.RemoveEmptyEntries);
            int max = Math.Min(parts.Length, 3);
            for (int i = 0; i < max; i++)
            {
                string seg = parts[i].Trim();
                if (seg.Length == 0) continue;
                if (seg == k) return true;
                int idx = seg.IndexOf(k, StringComparison.Ordinal);
                if (idx < 0) continue;
                if (idx == 0)
                {
                    int rem = seg.Length - k.Length;
                    if (rem == 0) return true;
                    char next = seg[k.Length];
                    if (next == '.' || next == '·' || next == ':' || next == '：') return true;
                    if (rem <= 3) return true; // 允许 “DeepSeek 启境版”“ChatGPT 4o” 这类紧邻短后缀
                    continue;
                }
                // 允许短品牌前缀（腾讯元宝 / 微软Copilot / GitHub Copilot），长句/问句已由 reject 词过滤。
                if (idx <= 8 && seg.Length - idx <= k.Length + 2) return true;
            }
            return false;
        }

        private static string Resolve(string proc, string title)
        {
            string p = (proc ?? "").ToLowerInvariant();
            string t = (title ?? "").Trim();
            bool browser = Browsers.Contains(p);

            // 进程名匹配（非浏览器优先）：精确或词边界前缀，避免短名（poe/lms/dsh）撞到无关进程。
            if (!browser)
            {
                for (int i = 0; i < Targets.Length; i++)
                {
                    var tg = Targets[i];
                    for (int k = 0; k < tg.Procs.Length; k++)
                        if (ProcessMatches(p, tg.Procs[k])) return tg.App;
                }
            }

            // 浏览器 / Electron / WebView / ApplicationFrameHost：按标题命中产品页面。
            bool host = browser || p.Contains("electron") || p.Contains("webview") || p.Contains("applicationframehost");
            if (host && t.Length > 0)
            {
                for (int i = 0; i < Targets.Length; i++)
                {
                    var tg = Targets[i];
                    for (int k = 0; k < tg.TitleKeys.Length; k++)
                        if (TitleMatchesKey(t, tg.TitleKeys[k])) return tg.App;
                }
            }
            return null;
        }

        private static string FindExePath(string[] procs)
        {
            try
            {
                if (procs == null) return "";
                foreach (var p in Process.GetProcesses())
                {
                    using (p)
                    {
                        string n = "";
                        try { n = (p.ProcessName ?? "").ToLowerInvariant(); } catch { continue; }
                        bool hit = false;
                        for (int i = 0; i < procs.Length; i++)
                            if (n == procs[i] || n.StartsWith(procs[i], StringComparison.Ordinal)) { hit = true; break; }
                        if (!hit) continue;
                        try
                        {
                            string exe = p.MainModule?.FileName;
                            if (!string.IsNullOrEmpty(exe) && System.IO.File.Exists(exe)) return exe;
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return "";
        }

        // ---------- 诊断 ----------

        internal static string StatusText()
        {
            var sb = new StringBuilder();
            long now = Environment.TickCount64;
            lock (Gate)
            {
                sb.Append("ai-watch ").Append(_enabled ? "on" : "off");
                sb.Append(" | owner=").Append(_owner.Length > 0 ? _owner : "-");
                foreach (var tg in Targets)
                {
                    Track tr;
                    Tracks.TryGetValue(tg.App, out tr);
                    if (tr == null) continue;
                    if (tr.StateName == "idle" && !tr.Working) continue;
                    sb.Append(" | ").Append(tg.App).Append("=").Append(tr.StateName);
                    if (tr.Working)
                    {
                        sb.Append("[").Append(tr.LastPhase).Append(" #").Append(tr.PhaseCount)
                          .Append(" ").Append(tr.LastElapsedSec < 0 ? 0 : tr.LastElapsedSec).Append("s]");
                        sb.Append("elapsedSource=").Append(tr.AnchorFromApp ? "app-live" : "local")
                          .Append(" srcSec=").Append(tr.AnchorSec < 0 ? "-" : tr.AnchorSec.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture))
                          .Append(" driftMs=").Append(tr.AnchorFromApp && tr.LastAppSec >= 0
                              ? ((int)Math.Round((CurrentElapsedSec(tr, now) - tr.LastAppSec) * 1000)).ToString()
                              : "-");
                    }
                    if (tr.LastHost.Length > 0) sb.Append(" host=").Append(tr.LastHost);
                    if (tr.LastScope.Length > 0) sb.Append(" scope=").Append(tr.LastScope);
                    if (tr.LastReject.Length > 0) sb.Append(" reject=").Append(tr.LastReject);
                    if (tr.Working && tr.LastStep.Length > 0) sb.Append(" (").Append(tr.LastStep).Append(")");
                    if (tr.Working && tr.LastProgress >= 0) sb.Append(" ").Append(tr.LastProgress).Append("%");
                    if (tr.FinalElapsedSec >= 0) sb.Append(" final=").Append(tr.FinalElapsedSec).Append("s");
                }
            }
            return sb.ToString();
        }

        /// <summary>IPC `ai-watch scan`：立即对当前可见目标窗口做一轮只读探测并返回诊断文本（不上报、不改状态机）。</summary>
        internal static string ScanOnceText()
        {
            var sb = new StringBuilder();
            sb.Append("scan:");
            var winsByApp = new Dictionary<string, List<WinInfo>>(StringComparer.OrdinalIgnoreCase);
            var procs = new Dictionary<int, string>();
            IntPtr fgRootScan = Nat.GetForegroundWindow();
            if (fgRootScan != IntPtr.Zero)
            {
                IntPtr fgAnc = Nat.GetAncestor(fgRootScan, Nat.GA_ROOT);
                if (fgAnc != IntPtr.Zero) fgRootScan = fgAnc;
            }
            uint fgPidScanU; Nat.GetWindowThreadProcessId(fgRootScan, out fgPidScanU);
            int fgPidScan = (int)fgPidScanU;
            EnumWindows((h, l) =>
            {
                try
                {
                    if (!IsWindowVisible(h)) return true;
                    if (MonitorFromWindow(h, 0) == IntPtr.Zero) return true;
                    uint pidU; GetWindowThreadProcessId(h, out pidU);
                    if (pidU == 0) return true;
                    int pid = (int)pidU;
                    string proc;
                    if (!procs.TryGetValue(pid, out proc))
                    {
                        proc = "";
                        try { using (var p = Process.GetProcessById(pid)) proc = (p.ProcessName ?? "").ToLowerInvariant(); }
                        catch { }
                        procs[pid] = proc;
                    }
                    if (proc.Length == 0 || proc == "ldd") return true;
                    var tb = new StringBuilder(512);
                    GetWindowText(h, tb, tb.Capacity);
                    string app = Resolve(proc, tb.ToString());
                    if (string.IsNullOrEmpty(app)) return true;
                    List<WinInfo> list;
                    if (!winsByApp.TryGetValue(app, out list)) { list = new List<WinInfo>(); winsByApp[app] = list; }
                    if (list.Count < 4) list.Add(new WinInfo { Hwnd = h, Pid = pid, Title = tb.ToString(), Proc = proc, Foreground = h == fgRootScan });
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            if (winsByApp.Count == 0) { sb.Append(" 未发现可见 AI 窗口"); return sb.ToString(); }
            foreach (var kv in winsByApp)
            {
                bool skipScan;
                Sample s = ProbeAppSafe(kv.Key, kv.Value, out skipScan);
                sb.Append(" | ").Append(kv.Key).Append("(").Append(kv.Value.Count).Append("窗): ");
                if (skipScan) sb.Append("扫描超时/进行中（本轮跳过，保留原状态）");
                else if (s == null) sb.Append("无可见主窗/扫描失败");
                else if (!s.Working)
                {
                    sb.Append("无思考/执行信号");
                    if (s.Complete) sb.Append(" complete=").Append(s.CompleteText);
                    if (s.Summary.Length > 0) sb.Append(" summary=").Append(s.Summary).Append("(").Append(s.SummarySec).Append("s)");
                    if (s.RefInfo.Length > 0) sb.Append(" ref=").Append(s.RefInfo);
                    if (s.ThoughtDone) sb.Append(" thoughtDone");
                    if (s.HostBlocked) sb.Append(" hostBlocked=").Append(s.Host);
                    if (s.Reject.Length > 0) sb.Append(" reject=").Append(s.Reject);
                    if (s.Host.Length > 0) sb.Append(" host=").Append(s.Host);
                    if (s.ScanScope.Length > 0) sb.Append(" scope=").Append(s.ScanScope);
                    sb.Append(" fp=").Append(s.Fingerprint).Append(" body=").Append(s.FpBody).Append(" chars=").Append(s.FpChars);
                }
                else
                {
                    sb.Append("working phase=").Append(s.Phase).Append(" step=").Append(s.Step).Append(" task=").Append(s.Task)
                      .Append(s.Progress >= 0 ? " " + s.Progress + "%" : "")
                      .Append(" elapsedSource=").Append(s.LiveTimerSec >= 0 ? "app-live" : "local")
                      .Append(" srcSec=").Append(s.LiveTimerSec >= 0 ? s.LiveTimerSec.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : "-")
                      .Append(" timerRaw=").Append(Clip(s.LiveTimerText, 48))
                      .Append(" stopTopmost=").Append(s.StopBtn ? "1" : "0")
                      .Append(" host=").Append(s.Host).Append(" scope=").Append(s.ScanScope)
                      .Append(" fp=").Append(s.Fingerprint)
                      .Append(" body=").Append(s.FpBody).Append(" chars=").Append(s.FpChars)
                      .Append(" raw=").Append(Clip(s.Raw, 140));
                }
            }
            return sb.ToString();
        }

        // ---------- Win32 ----------

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        private delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint dwFlags);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hWnd);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int pvAttr, int cbAttr);
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }
        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT Point);
        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
        private const uint GA_ROOT = 2;
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextLengthW")]
        private static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        private const int PBM_GETPOS = 0x0408;
        private const int PBM_GETRANGE = 0x0401;

        // ---------- 小工具 ----------

        private static string Clip(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            if (max <= 0 || s.Length <= max) return s;
            return s.Substring(0, max) + "…";
        }

        private static void LogThrottled(string msg)
        {
            try
            {
                long now = Environment.TickCount64;
                if (_lastLogAt != 0 && now - _lastLogAt < 15000) return;
                _lastLogAt = now;
                Log.W("AiWatch: " + msg);
            }
            catch { }
        }
    }
}