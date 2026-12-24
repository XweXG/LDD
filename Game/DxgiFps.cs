// File: Game/DxgiFps.cs
// Namespace: LDD
// 轻量级游戏帧率统计：直接消费 Microsoft-Windows-DXGI 的 Present ETW 事件，
// 按进程统计最近 1 秒窗口内的 Present 次数。替代 PresentMon 子进程轮询。
//
// 背景（ui185）：本机 Windows Dev Build 29728 上 DXGI 提供程序把
// IDXGISwapChain::Present 事件改成了新的事件号（178/179，任务 80
// "IDXGISwapChain_Present"），并且 PresentMon 2.6.0/2.6.1 依赖的旧事件号筛选
// 抓不到帧；PresentMon 同时还会触发 DxgKrnl 海量事件导致 ETW 丢事件（0 行输出）。
// 本类常驻一个实时 ETW 会话只订阅 DXGI 提供程序，按事件名识别 Present 开始事件并计数。
//
// 两个实测要点：
// 1) 一次 Present 调用会同时发出 IDXGISwapChain_Present/Start (id=178) 与
//    Present/Start (id=42) 两条开始事件，不能两条都计，否则帧率翻倍。这里分 A/B
//    两路：A = IDXGISwapChain_Present/Start + PresentMultiplaneOverlay/Start（新路径），
//    B = Present/Start（老系统唯一路径）；A 路有数据就只用 A 路，否则回退 B 路。
// 2) ETW 实时会话按缓冲区成批投递事件（约 1 秒一批），不能用“墙钟流逝时间”做分母，
//    否则读数会在 10~130 之间乱跳。这里改用事件自带时间戳做 1 秒滑动窗口。
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace LDD
{
    internal static class DxgiFps
    {
        private static readonly Guid DxgiProvider = new Guid("ca11c036-0102-4a2d-a6ad-f03cfed5d3c9");
        private const string SessionName = "LDD-DXGI-FPS";

        private sealed class Stat
        {
            public readonly Queue<long> TimesA = new Queue<long>();
            public readonly Queue<long> TimesB = new Queue<long>();
            public int FpsA, FpsB;     // 最近 1 秒滑动窗口帧率
            public long LastRx;        // 最近一次收到 Present 的墙钟时间（TickCount64）
        }

        private static readonly object _lk = new object();
        private static readonly Dictionary<int, Stat> _stats = new Dictionary<int, Stat>();
        private static TraceEventSession _session;
        private static int _running;     // 0=未启动 1=已启动
        private static string _lastErr = "";
        private static long _lastPurge;

        public static bool IsRunning => _running == 1;
        public static string LastError => _lastErr ?? "";

        /// <summary>确保 DXGI ETW 会话已经启动；成功/已在运行返回 true。</summary>
        public static bool EnsureStarted()
        {
            if (_running == 1) return true;
            lock (_lk)
            {
                if (_running == 1) return true;
                try
                {
                    var s = new TraceEventSession(SessionName, TraceEventSessionOptions.Create);
                    s.EnableProvider(DxgiProvider, TraceEventLevel.Verbose, ulong.MaxValue);
                    s.Source.Dynamic.All += OnEvent;
                    _session = s;
                    Task.Run(() =>
                    {
                        try { s.Source.Process(); }
                        catch (Exception ex) { _lastErr = "process:" + ex.Message; Log.W("DXGI 帧率监听退出：" + ex.Message); }
                    });
                    _running = 1;
                    Log.I("DXGI 帧率监听已启动（ETW 实时会话 " + SessionName + "）");
                    return true;
                }
                catch (Exception ex)
                {
                    _lastErr = ex.Message;
                    Log.W("DXGI 帧率监听启动失败：" + ex.Message);
                    try { _session?.Dispose(); } catch { }
                    _session = null;
                    return false;
                }
            }
        }

        private static void OnEvent(TraceEvent data)
        {
            try
            {
                if (data.ProviderGuid != DxgiProvider) return;
                if (!IsPresentStart(data, out bool isA)) return;
                int pid = data.ProcessID;
                if (pid <= 0) return;
                long ts = data.TimeStamp.Ticks / TimeSpan.TicksPerMillisecond;
                long now = Environment.TickCount64;
                lock (_lk)
                {
                    if (!_stats.TryGetValue(pid, out var st))
                    {
                        st = new Stat();
                        _stats[pid] = st;
                    }
                    var q = isA ? st.TimesA : st.TimesB;
                    q.Enqueue(ts);
                    while (q.Count > 0 && q.Peek() < ts - 1000) q.Dequeue();
                    if (q.Count >= 2)
                    {
                        long span = ts - q.Peek();
                        if (span > 0)
                        {
                            int f = (int)Math.Round((q.Count - 1) * 1000.0 / span);
                            if (f < 1) f = 1;
                            if (f > 1000) f = 1000;
                            if (isA) st.FpsA = f; else st.FpsB = f;
                        }
                    }
                    st.LastRx = now;
                    if (now - _lastPurge > 15000) PurgeLocked(now);
                }
            }
            catch { }
        }

        private static bool IsPresentStart(TraceEvent d, out bool isA)
        {
            isA = false;
            string op = d.OpcodeName ?? "";
            if (!op.Equals("Start", StringComparison.OrdinalIgnoreCase)) return false;
            string n = d.EventName ?? "";
            // A 路（按事件名，稳定）：IDXGISwapChain_Present/Start 与全屏多平面覆盖 Present
            if (n == "IDXGISwapChain_Present/Start" || n == "PresentMultiplaneOverlay/Start")
            {
                isA = true;
                return true;
            }
            // B 路（按事件名，老路径）：Present/Start
            if (n == "Present/Start") return true;
            // 事件名缺失时按事件号兜底（Present_Start=42，新构建 IDXGISwapChain_Present=178，MPO=55）
            if (n.Length == 0)
            {
                int id = (int)d.ID;
                if (id == 178 || id == 55) { isA = true; return true; }
                if (id == 42) return true;
            }
            return false;
        }

        private static void PurgeLocked(long now)
        {
            _lastPurge = now;
            if (_stats.Count < 64) return;
            var dead = new List<int>();
            foreach (var kv in _stats) if (now - kv.Value.LastRx > 30000) dead.Add(kv.Key);
            foreach (var k in dead) _stats.Remove(k);
        }

        /// <summary>取指定进程最近 1 秒窗口的 Present 帧率；无数据/未在呈现返回 -1。</summary>
        public static int GetFps(int pid)
        {
            if (_running != 1) return -1;
            long now = Environment.TickCount64;
            lock (_lk)
            {
                if (!_stats.TryGetValue(pid, out var st)) return -1;
                if (now - st.LastRx > 3000) return -1;
                int fps = st.FpsA > 0 ? st.FpsA : st.FpsB;
                if (fps < 1) fps = 1;
                return fps;
            }
        }

        /// <summary>最近 3 秒内是否有该进程的 Present 事件。</summary>
        public static bool SeenRecently(int pid)
        {
            if (_running != 1) return false;
            long now = Environment.TickCount64;
            lock (_lk) return _stats.TryGetValue(pid, out var st) && now - st.LastRx < 3000;
        }

        public static void Stop()
        {
            lock (_lk)
            {
                if (_running == 0 && _session == null) return;
                _running = 0;
                try { _session?.Dispose(); } catch { }
                _session = null;
                _stats.Clear();
            }
        }

        public static string Status()
        {
            string e = _lastErr ?? "";
            return "dxgi-etw=" + (_running == 1 ? "on" : "off") + (e.Length > 0 ? "(" + e + ")" : "") + "|procs=" + _stats.Count;
        }
    }
}