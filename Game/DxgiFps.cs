// Game/DxgiFps.cs
// Namespace: LDD
// 轻量级游戏帧率统计：常驻一个实时 ETW 会话订阅 Microsoft-Windows-DXGI 与
// Microsoft-Windows-D3D9，按进程 + SwapChain 统计最近 1 秒 Present 次数。
//
// ui214 修正：
// 1) DXGI 订阅改用事件关键词 0x8000000000000002（Present 事件族），实测可滤掉
//    DXGI 全量 Verbose 里每帧伴随的 178/138/144 等重复/噪声事件（此前同一帧会
//    同时进入 178 与 42 两条路，再靠时间戳去重，高帧率下容易重复计数或丢事件）。
// 2) 每个 SwapChain 的 Present(42)、MultiplaneOverlay(55)、Present(178) 分成独立
//    队列，只选“最近仍在刷新且有最多样本”的那一条计算，绝不把多条事件源相加。
// 3) 过滤 DXGI_PRESENT_TEST（Flags bit0），它只做测试不呈现画面。
// 4) 帧率窗口按查询时刻重算，剔除 2.5 秒无新帧的过期状态，避免掉帧/切场景后
//    残留旧值；仍不覆盖 Vulkan/OpenGL 原生呈现。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace LDD
{
    internal static class DxgiFps
    {
        private static readonly Guid DxgiProvider = new Guid("ca11c036-0102-4a2d-a6ad-f03cfed5d3c9");
        private static readonly Guid D3d9Provider = new Guid("783aca0a-790e-4d7f-8451-aa850511c6b9");
        private const string SessionName = "LDD-DXGI-FPS";
        private const long OneSecondTicks = TimeSpan.TicksPerSecond;
        private const long OneMsTicks = TimeSpan.TicksPerMillisecond;
        private const long DupeTicks = 8000; // 0.8ms：同一事件源内的重复上报去重
        private const long FreshMs = 2500;   // 超过 2.5 秒没有新 Present 就视为过期，不沿用旧读数
        private const int SessionBufferMB = 128;
        // Present 事件族关键词（bit1）：只保留 Present 相关事件，剔除 178/138/144 等噪声。
        private const ulong PresentKeyword = 0x8000000000000002UL;
        private const int SrcPresent = 0;   // DXGI Present/Start (42)
        private const int SrcOverlay = 1;   // PresentMultiplaneOverlay/Start (55)
        private const int SrcApi = 2;       // IDXGISwapChain_Present/Start (178)
        private const int SrcCount = 3;

        private sealed class SwapStat
        {
            public readonly Queue<long>[] Q = { new Queue<long>(), new Queue<long>(), new Queue<long>() };
            public readonly int[] Fps = new int[SrcCount];
            public readonly long[] LastTicks = new long[SrcCount];
            public readonly long[] LastRx = new long[SrcCount];
            public ulong Key;
        }

        private sealed class ProcStat
        {
            public readonly Dictionary<ulong, SwapStat> Swaps = new Dictionary<ulong, SwapStat>();
            public readonly Queue<long> Times9 = new Queue<long>();
            public int Fps9;
            public long LastTicks9, LastRx9;
            public long LastRx;
        }

        private static readonly object _lk = new object();
        private static readonly Dictionary<int, ProcStat> _stats = new Dictionary<int, ProcStat>();
        private static TraceEventSession _session;
        private static int _running; // 0=未启动 1=已启动
        private static string _lastErr = "";
        private static long _lastPurge;
        private static long _lastStartFailAt;
        private static int _starts, _restarts, _eventsDxgi, _eventsD3d9, _dupes, _skippedTests, _lastLost;

        public static bool IsRunning => Volatile.Read(ref _running) == 1;
        public static string LastError => _lastErr ?? "";

        /// <summary>确保帧率 ETW 会话已经启动；成功/已在运行返回 true。</summary>
        public static bool EnsureStarted()
        {
            if (Volatile.Read(ref _running) == 1) return true;
            lock (_lk)
            {
                if (_running == 1) return true;
                long now = Environment.TickCount64;
                if (_lastStartFailAt > 0 && now - _lastStartFailAt < 2000) return false;
                try
                {
                    StopStaleSession();
                    var s = new TraceEventSession(SessionName, TraceEventSessionOptions.Create);
                    try { s.BufferSizeMB = SessionBufferMB; } catch { }
                    s.EnableProvider(DxgiProvider, TraceEventLevel.Verbose, PresentKeyword);
                    bool d3d9Ok = true;
                    try { s.EnableProvider(D3d9Provider, TraceEventLevel.Verbose, ulong.MaxValue); }
                    catch (Exception ex) { d3d9Ok = false; Log.W("D3D9 帧率事件订阅不可用：" + ex.Message); }
                    s.Source.Dynamic.All += OnEvent;
                    _session = s;
                    _starts++;
                    _lastStartFailAt = 0;
                    _lastErr = "";
                    Interlocked.Exchange(ref _running, 1);
                    Task.Run(() => RunSession(s));
                    Log.I("帧率监听已启动（ETW 实时会话 " + SessionName + "：DXGI 关键词过滤" + (d3d9Ok ? " + D3D9" : "") + "）");
                    return true;
                }
                catch (Exception ex)
                {
                    _lastErr = "start:" + ex.Message;
                    _lastStartFailAt = now;
                    Log.W("帧率监听启动失败：" + ex.Message);
                    try { _session?.Dispose(); } catch { }
                    _session = null;
                    Interlocked.Exchange(ref _running, 0);
                    return false;
                }
            }
        }

        private static void RunSession(TraceEventSession s)
        {
            string why = "";
            try { s.Source.Process(); }
            catch (Exception ex) { why = ex.Message; }
            bool unexpected = false;
            lock (_lk)
            {
                if (_session == s)
                {
                    unexpected = true;
                    if (why.Length > 0) _lastErr = "process:" + why;
                    else _lastErr = "process-exited";
                }
                try { s.Dispose(); } catch { }
                if (_session == s) _session = null;
                if (unexpected)
                {
                    Interlocked.Exchange(ref _running, 0);
                    _restarts++;
                    _lastStartFailAt = Environment.TickCount64;
                }
            }
            if (unexpected)
                Log.W("帧率监听意外退出，将自动重启：" + _lastErr);
        }

        private static void StopStaleSession()
        {
            bool found = false;
            try
            {
                var names = TraceEventSession.GetActiveSessionNames();
                if (names != null)
                    foreach (string n in names)
                        if (string.Equals(n, SessionName, StringComparison.OrdinalIgnoreCase)) { found = true; break; }
                if (found)
                {
                    var old = TraceEventSession.GetActiveSession(SessionName);
                    try { old?.Stop(); } finally { try { old?.Dispose(); } catch { } }
                    Log.I("已清理残留的帧率 ETW 会话：" + SessionName);
                }
                return;
            }
            catch (Exception ex) { Log.W("清理残留 ETW 会话失败：" + ex.Message); }
            if (!found) return;
            try
            {
                var psi = new ProcessStartInfo("logman.exe", "stop \"" + SessionName + "\" -ets")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    if (p != null) { try { p.WaitForExit(1800); } catch { try { p.Kill(); } catch { } } }
                }
            }
            catch { }
        }

        private static void OnEvent(TraceEvent data)
        {
            try
            {
                if (data == null) return;
                int pid = data.ProcessID;
                if (pid <= 0) return;
                long now = Environment.TickCount64;

                if (data.ProviderGuid == D3d9Provider)
                {
                    if (!IsD3d9PresentStart(data)) return;
                    long t9 = data.TimeStamp.Ticks;
                    Interlocked.Increment(ref _eventsD3d9);
                    lock (_lk)
                    {
                        if (!_stats.TryGetValue(pid, out var p9)) { p9 = new ProcStat(); _stats[pid] = p9; }
                        if (p9.LastTicks9 > 0 && t9 - p9.LastTicks9 < DupeTicks) return;
                        if (t9 < p9.LastTicks9) t9 = p9.LastTicks9;
                        p9.LastTicks9 = t9;
                        p9.Times9.Enqueue(t9);
                        while (p9.Times9.Count > 0 && p9.Times9.Peek() < t9 - OneSecondTicks) p9.Times9.Dequeue();
                        int f = CalcFps(p9.Times9, t9);
                        if (f > 0) p9.Fps9 = f;
                        p9.LastRx = now;
                        p9.LastRx9 = now;
                        if (now - _lastPurge > 15000) PurgeLocked(now);
                    }
                    return;
                }

                if (data.ProviderGuid != DxgiProvider) return;
                if (!IsPresentStart(data, out int src)) return;
                if (IsTestPresent(data))
                {
                    _skippedTests++;
                    return;
                }
                long ts = data.TimeStamp.Ticks;
                ulong swapKey = ReadSwapchainKey(data);
                Interlocked.Increment(ref _eventsDxgi);
                lock (_lk)
                {
                    if (!_stats.TryGetValue(pid, out var st)) { st = new ProcStat(); _stats[pid] = st; }
                    if (!st.Swaps.TryGetValue(swapKey, out var sw))
                    {
                        sw = new SwapStat { Key = swapKey };
                        st.Swaps[swapKey] = sw;
                    }
                    long last = sw.LastTicks[src];
                    if (last > 0 && ts - last < DupeTicks)
                    {
                        _dupes++;
                        return;
                    }
                    if (ts < last) ts = last;
                    sw.LastTicks[src] = ts;
                    sw.LastRx[src] = now;
                    var q = sw.Q[src];
                    q.Enqueue(ts);
                    while (q.Count > 0 && q.Peek() < ts - OneSecondTicks) q.Dequeue();
                    int f = CalcFps(q, ts);
                    if (f > 0) sw.Fps[src] = f;
                    st.LastRx = now;
                    if (now - _lastPurge > 15000) PurgeLocked(now);
                }
            }
            catch { }
        }

        private static int CalcFps(Queue<long> q, long endTicks)
        {
            if (q == null || q.Count < 2) return 0;
            long first = q.Peek();
            long span = endTicks - first;
            if (span < OneMsTicks * 20) return 0; // 少于 20ms 样本不足，等下一帧
            double fps = (q.Count - 1) * (double)OneSecondTicks / span;
            int f = (int)Math.Round(fps);
            if (f < 1) f = 1;
            if (f > 1000) f = 1000;
            return f;
        }

        /// <summary>读取 ETW 载荷里的 SwapChain 指针；老版本字段缺失时回退 key=0。</summary>
        private static ulong ReadSwapchainKey(TraceEvent d)
        {
            try
            {
                string[] names = { "pThis", "pSwapChain", "SwapChain", "this" };
                foreach (string n in names)
                {
                    try
                    {
                        object v = d.PayloadByName(n);
                        ulong k = ToUlong(v);
                        if (k != 0) return k;
                    }
                    catch { }
                }
                try
                {
                    if (d.PayloadNames != null && d.PayloadNames.Length > 0)
                    {
                        object v = d.PayloadValue(0);
                        ulong k = ToUlong(v);
                        if (k != 0) return k;
                    }
                }
                catch { }
            }
            catch { }
            return 0;
        }

        private static ulong ToUlong(object v)
        {
            if (v == null) return 0;
            if (v is IntPtr ip) return unchecked((ulong)ip.ToInt64());
            if (v is UIntPtr up) return up.ToUInt64();
            try { return Convert.ToUInt64(v); } catch { }
            try { return unchecked((ulong)Convert.ToInt64(v)); } catch { }
            return 0;
        }

        /// <summary>是否只做 Present 测试（DXGI_PRESENT_TEST=1），不产生实际呈现。</summary>
        private static bool IsTestPresent(TraceEvent d)
        {
            try
            {
                object v = d.PayloadByName("Flags");
                uint flags = 0;
                if (v is Enum) flags = Convert.ToUInt32(v);
                else if (v != null) flags = Convert.ToUInt32(v);
                return (flags & 1u) != 0;
            }
            catch { return false; }
        }

        private static bool IsPresentStart(TraceEvent d, out int src)
        {
            src = SrcPresent;
            int id = (int)d.ID;
            // 以事件 ID 为主：DXGI manifest 里 42=Present/Start、55=PresentMultiplaneOverlay/Start、
            // 178=IDXGISwapChain_Present/Start；Stop/其它事件 ID 不同，不会误计。
            if (id == 42) { src = SrcPresent; return true; }
            if (id == 55) { src = SrcOverlay; return true; }
            if (id == 178) { src = SrcApi; return true; }
            // 新版本 Windows 若改了 ID，再以事件名兜底（必须是 /Start 结尾，避免把 Stop 也当帧）。
            string n = d.EventName ?? "";
            if (!n.EndsWith("/Start", StringComparison.OrdinalIgnoreCase)
                && !(d.OpcodeName ?? "").Equals("Start", StringComparison.OrdinalIgnoreCase)) return false;
            if (n.IndexOf("Present", StringComparison.OrdinalIgnoreCase) < 0) return false;
            if (n.IndexOf("MultiplaneOverlay", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                src = SrcOverlay;
                return true;
            }
            if (n.EndsWith("IDXGISwapChain_Present/Start", StringComparison.OrdinalIgnoreCase)
                || n.EndsWith("IDXGISwapChain3_Present/Start", StringComparison.OrdinalIgnoreCase))
            {
                src = SrcApi;
                return true;
            }
            if (n.EndsWith("Present/Start", StringComparison.OrdinalIgnoreCase)) { src = SrcPresent; return true; }
            return false;
        }

        private static bool IsD3d9PresentStart(TraceEvent d)
        {
            int id = (int)d.ID;
            string op = d.OpcodeName ?? "";
            // D3D9 Present/Start 的事件 ID 为 1；OpcodeName 缺失时也不能漏。
            if (id == 1 && (op.Length == 0 || op.Equals("Start", StringComparison.OrdinalIgnoreCase))) return true;
            string n = d.EventName ?? "";
            if (n.IndexOf("Present", StringComparison.OrdinalIgnoreCase) >= 0
                && (op.Equals("Start", StringComparison.OrdinalIgnoreCase)
                    || n.EndsWith("/Start", StringComparison.OrdinalIgnoreCase)))
                return true;
            return false;
        }

        private static void PurgeLocked(long now)
        {
            _lastPurge = now;
            if (_stats.Count < 64) return;
            var dead = new List<int>();
            foreach (var kv in _stats) if (now - kv.Value.LastRx > 30000) dead.Add(kv.Key);
            foreach (int k in dead) _stats.Remove(k);
        }

        /// <summary>取指定进程最近 1 秒窗口的 Present 帧率；多 SwapChain 取最活跃一条，无数据返回 -1。</summary>
        public static int GetFps(int pid)
        {
            if (Volatile.Read(ref _running) != 1) return -1;
            long now = Environment.TickCount64;
            lock (_lk)
            {
                if (!_stats.TryGetValue(pid, out var st)) return -1;
                if (now - st.LastRx > FreshMs) return -1;
                int best = 0;
                if (st.Swaps.Count > 0)
                {
                    foreach (var sw in st.Swaps.Values)
                    {
                        // 每个事件源独立队列：只在仍然新鲜的事件源里选样本最多的一条，
                        // 避免同一帧被 Present/Overlay/API 多路重复计数，也避免旧源盖住新源。
                        int pick = -1, pickCount = -1;
                        long pickRx = long.MinValue;
                        for (int s = 0; s < SrcCount; s++)
                        {
                            long rx = sw.LastRx[s];
                            if (rx <= 0 || now - rx > FreshMs) continue;
                            int c = sw.Q[s].Count;
                            if (c > pickCount || (c == pickCount && rx > pickRx))
                            {
                                pick = s; pickCount = c; pickRx = rx;
                            }
                        }
                        if (pick < 0) continue;
                        var q = sw.Q[pick];
                        long lastTs = sw.LastTicks[pick];
                        if (lastTs <= 0) continue;
                        // 窗口右边界取最后一帧的 ETW 时间戳：实时 ETW 会话按约 1 秒批量投递，
                        // 用查询时的墙钟会把“这一批还没到”的空档算进分母（60fps 瞬掉成个位数）。
                        // 是否过期由上面的 FreshMs（2.5 秒无新帧）判断。
                        while (q.Count > 0 && q.Peek() < lastTs - OneSecondTicks) q.Dequeue();
                        int f = CalcFps(q, lastTs);
                        if (f <= 0) f = sw.Fps[pick];
                        if (f > best) best = f;
                    }
                }
                if (st.LastRx9 > 0 && now - st.LastRx9 <= FreshMs)
                {
                    var q9 = st.Times9;
                    long last9 = st.LastTicks9;
                    while (q9.Count > 0 && q9.Peek() < last9 - OneSecondTicks) q9.Dequeue();
                    int f9 = CalcFps(q9, last9);
                    if (f9 <= 0) f9 = st.Fps9;
                    if (f9 > best) best = f9;
                }
                return best > 0 ? best : -1;
            }
        }

        public static bool SeenRecently(int pid)
        {
            if (Volatile.Read(ref _running) != 1) return false;
            long now = Environment.TickCount64;
            lock (_lk) return _stats.TryGetValue(pid, out var st) && now - st.LastRx < FreshMs;
        }

        public static void Stop()
        {
            TraceEventSession s;
            lock (_lk)
            {
                if (_running == 0 && _session == null) return;
                Interlocked.Exchange(ref _running, 0);
                s = _session;
                _session = null;
                _stats.Clear();
            }
            try { s?.Dispose(); } catch { }
        }

        public static string Status()
        {
            string e = _lastErr ?? "";
            int procs, swaps, lost = _lastLost;
            lock (_lk)
            {
                procs = _stats.Count;
                swaps = 0;
                foreach (var st in _stats.Values) swaps += st.Swaps.Count;
                try { if (_session != null) { lost = _session.EventsLost; _lastLost = lost; } } catch { }
            }
            return "dxgi-etw=" + (IsRunning ? "on" : "off")
                + (e.Length > 0 ? "(" + e + ")" : "")
                + "|procs=" + procs + "|swaps=" + swaps
                + "|events=" + _eventsDxgi + "+" + _eventsD3d9 + "d3d9"
                + "|dupes=" + _dupes + "|skipTest=" + _skippedTests + "|lost=" + lost
                + "|starts=" + _starts + "/restarts=" + _restarts;
        }
    }
}