using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LDD
{
    /// <summary>
    /// 暴力模式：游戏在跑的时候，把“除游戏以外”的后台一律压下去。
    ///
    /// 压制分两级，都是可逆的：
    ///   1) 全部非游戏进程 → 优先级降到 IDLE（不再跟游戏抢 CPU / IO）；
    ///   2) 其中“没有窗口的纯后台” → NtSuspendProcess 挂起，退出模式时统一恢复。
    ///
    /// 有三类进程永远不碰：系统关键进程（csrss/winlogon/services/lsass/dwm/explorer…）、
    /// 安全软件（Defender / 安全中心 / 第三方杀毒）、以及当前前台窗口、输入法和 LDD 自己。
    /// 原因很直接：压制安全软件会让整台机器失去防护，强杀系统宿主会导致蓝屏或不可恢复的
    /// 假死 —— 那不是“加速”，是把电脑弄坏。用户要求的“连安全中心、Windows 更新一起压”
    /// 这一条不做，其余“非游戏一律压制”照做。
    /// </summary>
    internal static class BrutalMode
    {
        public static bool Active { get; private set; }
        public static int LastPressed { get; private set; }
        public static int LastGameCount { get; private set; }
        public static string LastSummary { get; private set; } = "";

        private const int ScanIntervalMs = 30000;

        private static readonly HashSet<int> _held = new HashSet<int>();
        // 我们真正动过的进程：pid -> 原始 PriorityClass。退出/关闭模式时必须
        // 按原值还原，不能一律设 Normal（有的进程本来就是 BelowNormal）。
        private static readonly Dictionary<int, int> _origPriority = new Dictionary<int, int>();
        private static readonly object _lk = new object();
        private static System.Threading.Timer _timer;
        private static bool _animOff;

        /// <summary>
        /// 挂起/降优先级的状态落盘点。进程一旦被挂起，如果 LDD 被强杀或崩溃，
        /// 这些进程不会自己醒过来 —— 必须靠这个文件在下次启动时还原。
        /// 格式：每行 pid|原始优先级|是否被挂起(1/0)。
        /// </summary>
        private static string StatePath
        {
            get { return Path.Combine(CFG.Dir, "brutal_state.txt"); }
        }

        // ---- 进程分类 ----------------------------------------------------

        // 系统关键进程：碰一下就可能蓝屏/掉桌面，永不压制。
        private static readonly HashSet<string> Critical = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "system", "system idle process", "registry", "memory compression",
            "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso",
            "svchost", "fontdrvhost", "dwm", "explorer", "sihost", "ctfmon",
            "taskhostw", "audiodg", "spoolsv", "wudfhost", "dllhost", "runtimebroker",
            "searchhost", "startmenuexperiencehost", "shellexperiencehost",
            "textinputhost", "applicationframehost", "securityhealthservice",
            "securityhealthsystray", "msmpeng", "nissrv", "mpdefendercoreservice",
            "wmiprvse", "winlogon", "logonui", "userinit", "conhost", "dwm",
            "nvidia", "nvcontainer", "nvdisplay.container", "amdow", "radeonsoftware",
        };

        // 安全软件特征：压制它们等于关掉防护，一律跳过。
        private static readonly string[] SecurityHints =
        {
            "msmpeng", "nissrv", "securityhealth", "defender", "huorong", "hrsword",
            // 火绒的实际进程名不含 "huorong"：HipsDaemon（核心驱动守护）、
            // HipsTray（托盘/防护界面）、wsctrlsvc（窗口控制服务）。少一个
            // 就等于把主动防御按住了。
            "hipsdaemon", "hiptray", "hipsmain", "hipsui", "wsctrl",
            "360", "qihoo", "kaspersky", "avp", "avast", "avg", "bitdefender",
            "eset", "nod32", "mcafee", "norton", "symantec", "trend", "sophos",
            "malwarebytes", "drweb", "rising", "kingsoft", "火绒", "安全",
        };

        // 游戏与启动器：不但不压，还提优先级。
        private static readonly string[] GameHints =
        {
            "steam", "steamwebhelper", "epicgameslauncher", "epicwebhelper",
            "origin", "eaapp", "eadesktop", "battle.net", "blizzard",
            "galaxyclient", "gog", "ubisoftconnect", "uplay", "riotclientservices",
            "wegame", "tgp", "hoyoplay", "launcher", "mihoyo", "miHoYo",
            "genshinimpact", "yuanshen", "starrail", "zenlesszonezero", "bh3",
            "cs2", "csgo", "valorant", "dota2", "leagueclient", "league of legends",
            "gta5", "rdr2", "cyberpunk2077", "eldenring", "blackmyth", "wukong",
            "b1-win64-shipping", "shipping", "unityplayer", "ue4", "ue5",
            "unrealeditor", "godot", "game", "play", "steamchina",
        };

        // 渲染引擎 DLL：进程加载了这些基本就是游戏引擎应用。
        // 注意别放 d3d11/d3d12/dxgi/vulkan-1/xinput —— 那是所有 GPU 加速应用
        // （资源管理器、浏览器、输入法宿主）都会加载的通用运行时，放进来
        // 等于把半个系统都判成游戏，暴力模式就形同虚设。
        private static readonly string[] RenderHints =
        {
            "unityplayer.dll", "ue4game", "ue5game", "unrealengine",
            "cryengine", "frostbite", "creationengine", "reengine",
            "mono-2.0-bdwgc.dll", "gameoverlayrenderer64", "b1-win64-shipping",
        };

        // ---- 生命周期 ----------------------------------------------------

        public static void Start()
        {
            if (Active) return;
            // 上一次可能是崩溃/强杀退出：先把残留的挂起和优先级还原，
            // 免得新会话一开始整个系统就处于“几百个进程被挂起”的状态。
            RecoverStale();
            lock (_lk)
            {
                Active = true;
                _held.Clear();
                _origPriority.Clear();
            }
            SetSystemAnimation(false);
            // 首轮扫描放后台。EnumProcesses + 逐个读模块在几百个进程的机器上
            // 可能跑十几秒，绝不能在打开开关的这一刻同步卡住 UI。
            System.Threading.Tasks.Task.Run(() =>
            {
                try { Scan(); }
                catch (Exception ex) { Log.W("暴力模式首轮扫描失败：" + ex.Message); }
            });
            _timer?.Dispose();
            _timer = new System.Threading.Timer(_ => { try { Scan(); } catch (Exception ex) { Log.W("暴力模式扫描失败：" + ex.Message); } },
                null, ScanIntervalMs, ScanIntervalMs);
            Log.I("暴力模式：已开启");
        }

        public static void Stop()
        {
            if (!Active) return;
            lock (_lk) Active = false;
            _timer?.Dispose();
            _timer = null;
            RestoreAll();
            SetSystemAnimation(true);
            Log.I("暴力模式：已关闭");
        }

        /// <summary>手动触发一次（IPC / 设置里点“立即压制”用）。</summary>
        public static string Scan()
        {
            if (!Active) return "暴力模式未开启";

            int games = 0, pressed = 0, skipped = 0, suspended = 0;
            var self = Process.GetCurrentProcess();
            var selfTree = CollectTree(self.Id);
            var fg = Nat.GetForegroundWindow();
            uint fgPid = 0;
            try { Nat.GetWindowThreadProcessId(fg, out fgPid); } catch { }

            Process[] all;
            try { all = Process.GetProcesses(); }
            catch (Exception ex) { Log.W("枚举进程失败：" + ex.Message); return "枚举失败"; }

            foreach (var p in all)
            {
                // 每 32 个进程确认一次模式还在：用户关掉开关后，
                // 这一轮剩余部分要立刻停手，不能继续压。
                if (++_scanTick >= 32) { _scanTick = 0; if (!Active) { Log.I("暴力模式扫描中止：已关闭"); return "已关闭"; } }
                int pid = p.Id;
                string name = "";
                try { name = p.ProcessName ?? ""; } catch { continue; }
                if (pid == 0 || pid == 4) continue;
                if (selfTree.Contains(pid)) continue;
                if (fgPid != 0 && (uint)pid == fgPid) { skipped++; continue; }

                // 先判保护，再判游戏。顺序不能反：explorer / TextInputHost 这类
                // 系统外壳也加载 D3D 模块，先判游戏会被当成游戏“提优先级”，
                // 保护名单就形同虚设。
                if (Protected(name)) { skipped++; continue; }

                bool game = LooksLikeGame(p, name);
                if (game)
                {
                    games++;
                    // 先把之前压制过的放回来，再提优先级；顺序反过来会被
                    // Release 还原成 Normal，等于没提。
                    Release(pid, p);
                    try
                    {
                        if (p.PriorityClass != ProcessPriorityClass.High) p.PriorityClass = ProcessPriorityClass.High;
                    }
                    catch { }
                    continue;
                }

                // 已经挂起过的进程必须直接跳过。NtSuspendProcess 是“挂起计数”
                // 语义：每调一次计数 +1，一次 NtResumeProcess 只减 1。重复挂起
                // 会让同一个进程累计几层，退出模式后仍然醒不过来。
                bool alreadyHeld;
                lock (_lk) alreadyHeld = _held.Contains(pid);
                if (alreadyHeld) { skipped++; continue; }

                int origPri;
                try { origPri = (int)p.PriorityClass; }
                catch { continue; }   // 读不到优先级说明是受保护/受限进程，别碰

                // 第一次动这个进程时记下原始优先级，退出时按原值还原。
                lock (_lk) { if (!_origPriority.ContainsKey(pid)) _origPriority[pid] = origPri; }

                try
                {
                    if (origPri != (int)ProcessPriorityClass.Idle)
                        p.PriorityClass = ProcessPriorityClass.Idle;
                    pressed++;
                }
                catch { continue; }

                // 纯后台（没有可见主窗口）才挂起：挂着带窗口的程序，用户会以为系统卡死。
                try
                {
                    if (p.MainWindowHandle == IntPtr.Zero && sus_ok && Suspend(pid))
                    {
                        lock (_lk) _held.Add(pid);
                        suspended++;
                    }
                }
                catch { }
            }

            SaveState();

            lock (_lk)
            {
                LastPressed = pressed;
                LastGameCount = games;
                LastSummary = "压制 " + pressed + " · 挂起 " + suspended + " · 游戏 " + games + " · 跳过 " + skipped;
            }
            Log.I("暴力模式扫描：" + LastSummary);
            return LastSummary;
        }

        private static bool sus_ok = true;
        private static int _scanTick;

        /// <summary>
        /// 单进程演练：只对指定 pid 走一遍「压 Idle → 挂起 → 恢复 → 还原优先级」。
        /// 用来在不碰任何系统进程的前提下，验证挂起/恢复这套机制真的能用。
        /// 暴力模式运行期间拒绝执行（避免和全局扫描互相干扰）。
        /// </summary>
        public static string TestOne(int pid)
        {
            if (Active) return "拒绝：暴力模式正在运行";
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    string name = p.ProcessName;
                    long cpu0 = 0, cpu1 = 0;
                    try { cpu0 = p.TotalProcessorTime.Ticks; } catch { }
                    int orig = (int)ProcessPriorityClass.Normal;
                    try { orig = (int)p.PriorityClass; } catch { }

                    bool idle = false;
                    try { p.PriorityClass = ProcessPriorityClass.Idle; idle = p.PriorityClass == ProcessPriorityClass.Idle; } catch { }
                    bool sus = Suspend(pid);
                    Thread.Sleep(140);
                    try { cpu1 = Process.GetProcessById(pid).TotalProcessorTime.Ticks; } catch { }
                    Resume(pid);
                    Thread.Sleep(90);
                    bool back = false;
                    try { p.PriorityClass = (ProcessPriorityClass)orig; back = p.PriorityClass == (ProcessPriorityClass)orig; } catch { }
                    bool alive = true;
                    try { alive = !p.HasExited; } catch { }
                    return "pid=" + pid + " name=" + name + " idle=" + idle + " suspend=" + sus
                         + " cpuDeltaMs=" + ((cpu1 - cpu0) / 10000) + " restored=" + back + " alive=" + alive;
                }
            }
            catch (Exception ex) { return "失败：" + ex.Message; }
        }

        /// <summary>
        /// 只读预演：完整走一遍分类逻辑，但绝不改任何进程的优先级、也不挂起。
        /// 用来在真正开启暴力模式之前核对名单 —— 尤其是确认安全软件、系统
        /// 关键进程确实被放过，以及游戏/启动器确实被识别成游戏。
        /// </summary>
        public static string Peek()
        {
            int games = 0, pressed = 0, skipped = 0;
            var gameBuf = new StringBuilder();
            var pressBuf = new StringBuilder();
            var skipBuf = new StringBuilder();
            Process[] all;
            try { all = Process.GetProcesses(); }
            catch (Exception ex) { return "枚举失败：" + ex.Message; }

            var self = Process.GetCurrentProcess();
            var selfTree = CollectTree(self.Id);
            var fg = Nat.GetForegroundWindow();
            uint fgPid = 0;
            try { Nat.GetWindowThreadProcessId(fg, out fgPid); } catch { }

            foreach (var p in all)
            {
                int pid = p.Id;
                string name = "";
                try { name = p.ProcessName ?? ""; } catch { continue; }
                if (pid == 0 || pid == 4) continue;
                if (selfTree.Contains(pid)) continue;
                if (fgPid != 0 && (uint)pid == fgPid) { skipped++; continue; }

                if (Protected(name))
                {
                    skipped++;
                    if (skipBuf.Length < 1200) skipBuf.Append("    · 放过 ").Append(name).Append('\n');
                    continue;
                }
                if (LooksLikeGame(p, name))
                {
                    games++;
                    if (gameBuf.Length < 1200) gameBuf.Append("    · 游戏 ").Append(name).Append('\n');
                    continue;
                }
                pressed++;
                if (pressBuf.Length < 400) pressBuf.Append("    · 压制 ").Append(name).Append('\n');
            }

            return "预演（未改动任何进程）  压制=" + pressed + " 游戏=" + games + " 放过=" + skipped
                + "\n[识别为游戏]\n" + gameBuf
                + "[压制，前若干]\n" + pressBuf
                + "[放过·受保护，前若干]\n" + skipBuf;
        }

        /// <summary>
        /// 完整还原：先 Resume 所有挂起的进程，再按记录的原始值恢复优先级，
        /// 最后删掉落盘状态。挂起优先恢复，否则设置优先级会卡在挂起的进程上。
        /// </summary>
        private static void RestoreAll()
        {
            var heldList = new List<int>();
            var orig = new Dictionary<int, int>();
            lock (_lk)
            {
                heldList.AddRange(_held);
                orig = new Dictionary<int, int>(_origPriority);
                _held.Clear();
                _origPriority.Clear();
            }

            foreach (var pid in heldList)
            {
                try { Resume(pid); } catch { }
            }

            foreach (var kv in orig)
            {
                try
                {
                    using (var p = Process.GetProcessById(kv.Key))
                    {
                        try { p.PriorityClass = (ProcessPriorityClass)kv.Value; } catch { }
                    }
                }
                catch { }   // 进程已经退出，无所谓
            }

            try { File.Delete(StatePath); } catch { }
            Log.I("暴力模式：已还原 " + heldList.Count + " 个挂起进程 / " + orig.Count + " 个优先级");
        }

        /// <summary>把当前动过的进程状态落盘，供崩溃/强杀后下次启动还原。</summary>
        private static void SaveState()
        {
            try
            {
                var sb = new StringBuilder();
                lock (_lk)
                {
                    foreach (var kv in _origPriority)
                        sb.Append(kv.Key).Append('|').Append(kv.Value).Append('|')
                          .Append(_held.Contains(kv.Key) ? '1' : '0').Append('\n');
                }
                if (sb.Length == 0)
                {
                    try { File.Delete(StatePath); } catch { }
                    return;
                }
                File.WriteAllText(StatePath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>
        /// 启动时还原上次残留。LDD 崩溃、被任务管理器强杀、或被暴力模式自己
        /// 压住的进程都不会自己恢复，必须靠这里兜底。
        /// </summary>
        public static void RecoverStale()
        {
            // 性能拉满的残留独立落盘（boost_state.json），和进程状态文件互不影响，
            // 这里必须先各自还原一遍：某个文件不存在不代表另一份不存在。
            try { Boost.RecoverStale(); }
            catch (Exception ex) { Log.W("性能残留还原失败：" + ex.Message); }
            try
            {
                if (!File.Exists(StatePath)) return;
                int count = 0;
                foreach (var line in File.ReadAllLines(StatePath, Encoding.UTF8))
                {
                    var parts = line.Split('|');
                    if (parts.Length < 2) continue;
                    int pid, pri;
                    if (!int.TryParse(parts[0], out pid)) continue;
                    if (!int.TryParse(parts[1], out pri)) pri = (int)ProcessPriorityClass.Normal;
                    bool sus = parts.Length > 2 && parts[2].Trim() == "1";
                    try
                    {
                        using (var p = Process.GetProcessById(pid))
                        {
                            if (sus) { try { Resume(pid); } catch { } }
                            try { p.PriorityClass = (ProcessPriorityClass)pri; } catch { }
                            count++;
                        }
                    }
                    catch { }   // 进程已经不存在
                }
                try { File.Delete(StatePath); } catch { }
                // 状态文件存在 = 上次暴力模式确实开过 = 我们关过系统动画。
                // 不在这里恢复，用户会一直觉得系统“点了没反应”。
                SetSystemAnimation(true);
                Log.I("暴力模式：已还原上次残留 " + count + " 个进程");
            }
            catch (Exception ex) { Log.W("暴力模式残留还原失败：" + ex.Message); }
        }

        private static void Release(int pid, Process p)
        {
            bool held;
            bool hadOrig;
            int orig = (int)ProcessPriorityClass.Normal;
            lock (_lk)
            {
                held = _held.Remove(pid);
                hadOrig = _origPriority.TryGetValue(pid, out orig);
                _origPriority.Remove(pid);
            }
            if (held) { try { Resume(pid); } catch { } }
            // 只有确实被我们改过优先级的才还原。否则会把刚刚给游戏提的
            // High 又打回 Normal，等于白提。
            if (hadOrig) { try { p.PriorityClass = (ProcessPriorityClass)orig; } catch { } }
        }

        // ---- 判定 --------------------------------------------------------

        private static bool Protected(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            if (Critical.Contains(name)) return true;
            string low = name.ToLowerInvariant();
            foreach (var h in SecurityHints)
                if (low.Contains(h)) return true;
            return false;
        }

        private static bool LooksLikeGame(Process p, string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string low = name.ToLowerInvariant();
            foreach (var h in GameHints)
            {
                if (low.Contains(h))
                {
                    // “launcher”这种词太泛：只在路径/窗口标题也像游戏时才认
                    if (h == "launcher" || h == "play" || h == "game")
                    {
                        string path = "";
                        try { path = p.MainModule?.FileName ?? ""; } catch { }
                        if (path.IndexOf("game", StringComparison.OrdinalIgnoreCase) < 0 &&
                            path.IndexOf("steam", StringComparison.OrdinalIgnoreCase) < 0 &&
                            path.IndexOf("mihoyo", StringComparison.OrdinalIgnoreCase) < 0 &&
                            path.IndexOf("hoyoverse", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                    }
                    return true;
                }
            }

            // 渲染引擎特征：加载了 D3D/Vulkan/Unity/UE 的模块。
            // 只对有主窗口的进程做模块枚举：无窗口的后台进程逐个读 Modules
            // 在几百进程的机器上要十几秒，而且它们本来就会被压制。
            try
            {
                if (p.MainWindowHandle != IntPtr.Zero)
                {
                    foreach (ProcessModule m in p.Modules)
                    {
                        string mn = (m.ModuleName ?? "").ToLowerInvariant();
                        foreach (var h in RenderHints)
                            if (mn.Contains(h)) return true;
                    }
                }
            }
            catch { }   // 权限不足/受保护进程 → 按“不是游戏”处理（会被压制，符合预期）

            // 独占全屏的前台窗口
            try
            {
                IntPtr hwnd = p.MainWindowHandle;
                if (hwnd != IntPtr.Zero)
                {
                    uint fgPid = 0;
                    Nat.GetWindowThreadProcessId(Nat.GetForegroundWindow(), out fgPid);
                    if (fgPid != 0 && fgPid == (uint)p.Id) return true;
                }
            }
            catch { }

            return false;
        }

        private static HashSet<int> CollectTree(int rootPid)
        {
            var set = new HashSet<int> { rootPid };
            var parentOf = new Dictionary<int, int>();
            try
            {
                IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
                if (snap != IntPtr.Zero && snap != new IntPtr(-1))
                {
                    try
                    {
                        var pe = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32)) };
                        if (Process32First(snap, ref pe))
                        {
                            do { parentOf[(int)pe.th32ProcessID] = (int)pe.th32ParentProcessID; }
                            while (Process32Next(snap, ref pe));
                        }
                    }
                    finally { CloseHandle(snap); }
                }
            }
            catch { }
            // 一次快照建 pid→ppid，再迭代收子孙。原来每个进程调一次
            // GetParent 且永远返回 0，等于进程树保护完全不存在。
            bool added = true;
            while (added)
            {
                added = false;
                foreach (var kv in parentOf)
                    if (set.Contains(kv.Value) && !set.Contains(kv.Key)) { set.Add(kv.Key); added = true; }
            }
            return set;
        }

        // ---- 系统动画 ----------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct ANIMATIONINFO { public int cbSize; public int iMinAnimate; }

        private const uint SPI_SETANIMATION = 0x0049;
        private const uint SPI_SETUIEFFECTS = 0x103F;
        private const uint SPIF_UPDATEINIFILE = 0x01;
        private const uint SPIF_SENDCHANGE = 0x02;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref ANIMATIONINFO pvParam, uint fWinIni);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

        private static void SetSystemAnimation(bool on)
        {
            try
            {
                var ai = new ANIMATIONINFO { cbSize = Marshal.SizeOf(typeof(ANIMATIONINFO)), iMinAnimate = on ? 1 : 0 };
                SystemParametersInfo(SPI_SETANIMATION, 0, ref ai, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
                SystemParametersInfo(SPI_SETUIEFFECTS, 0, on ? (IntPtr)1 : IntPtr.Zero, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
                _animOff = !on;
                Log.I("暴力模式：系统动画 " + (on ? "已恢复" : "已关闭"));
            }
            catch (Exception ex) { Log.W("关闭系统动画失败：" + ex.Message); }
        }

        // ---- 挂起 / 恢复 -------------------------------------------------

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll")]
        private static extern bool SetPriorityClass(IntPtr h, uint cls);

        [DllImport("ntdll.dll")]
        private static extern int NtSuspendProcess(IntPtr h);

        [DllImport("ntdll.dll")]
        private static extern int NtResumeProcess(IntPtr h);

        [DllImport("kernel32.dll")]
        private static extern bool QueryFullProcessImageName(IntPtr h, int flags, System.Text.StringBuilder sb, ref int len);

        private const uint PROCESS_SUSPEND_RESUME = 0x0800;
        private const uint PROCESS_QUERY_LIMITED = 0x1000;

        private static bool Suspend(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                int rc = NtSuspendProcess(h);
                if (rc != 0) { sus_ok = false; return false; }
                return true;
            }
            finally { CloseHandle(h); }
        }

        private static void Resume(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
            if (h == IntPtr.Zero) return;
            try { NtResumeProcess(h); }
            finally { CloseHandle(h); }
        }

        private const uint TH32CS_SNAPPROCESS = 0x00000002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct PROCESSENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        private static extern bool Process32First(IntPtr snap, ref PROCESSENTRY32 entry);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        private static extern bool Process32Next(IntPtr snap, ref PROCESSENTRY32 entry);

        private static int GetParent(int pid)
        {
            // 单进程查询用不到（CollectTree 走一次快照）。保留这个入口只为
            // 万一以后要查单个进程的父进程，别再返回 0 假装成功。
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return 0;
            try
            {
                var pe = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32)) };
                if (Process32First(snap, ref pe))
                {
                    do
                    {
                        if ((int)pe.th32ProcessID == pid) return (int)pe.th32ParentProcessID;
                    }
                    while (Process32Next(snap, ref pe));
                }
            }
            finally { CloseHandle(snap); }
            return 0;
        }
    }
}



