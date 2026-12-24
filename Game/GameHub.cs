// File: Game/GameHub.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LDD
{
    internal class GameWin
    {
        public IntPtr Hwnd;
        public int Pid;
        public string Process = "";
        public string Exe = "";
        public string Title = "";
        public Bitmap Icon;
    }

    internal static class GameHub
    {
        private static readonly List<GameWin> _wins = new List<GameWin>();
        private static readonly Dictionary<string, Bitmap> _icons = new Dictionary<string, Bitmap>();
        private static volatile bool _running;
        private static uint _selfPid = (uint)Process.GetCurrentProcess().Id;
        private static string _lastGame = "";
        private static int _lastFps = -1;
        // 首次扫描只做基线：LDD 启动时已经开着的游戏不是“新开局”，不能弹
        // 启动卡，更不能触发清理；新进程还要稳定 1.2s 才宣告，避免全屏
        // 软件/切换瞬间被误判成游戏。
        private static bool _primed;
        private static bool _announcedGame;
        private static long _gameSeenAt;
        private static int _gameMiss = 0;
        private static long _lastFullScan = 0;
        private static readonly object _fpsLock = new object();
        private static readonly HashSet<string> _shells = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "dwm", "csrss", "winlogon", "explorer", "taskmgr", "applicationframehost",
            "shellexperiencehost", "startmenuexperiencehost", "searchhost", "textinputhost",
            "widgetservice", "widgets", "runtimebroker", "lockapp", "logonui",
            "xgworkshell", "xgflow", "xgsystemengine", "ldd"
        };

        public static IReadOnlyList<GameWin> Windows => _wins;

        public static void Start()
        {
            Mods.Register("game", "游戏识别");
            try
            {
                Refresh();
                Mods.Set("game", MState.Ready);
            }
            catch (Exception ex)
            {
                Mods.Set("game", MState.Faulted, ex.Message);
                return;
            }
            _running = true;
            new Thread(Loop) { IsBackground = true, Name = "LDD-Game" }.Start();
            ThreadPool.QueueUserWorkItem(_ => CleanLegacyPmSession());
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int L, T, R, B; }

        public static void Refresh()
        {
            var found = new List<GameWin>();
            Nat.EnumWindows((h, l) =>
            {
                try
                {
                    if (!Nat.IsWindowVisible(h)) return true;
                    Nat.GetWindowThreadProcessId(h, out uint pid);
                    if (pid == 0 || pid == _selfPid) return true;
                    var sb = new StringBuilder(512);
                    Nat.GetWindowText(h, sb, 512);
                    string title = sb.ToString().Trim();
                    if (title.Length < 2) return true;
                    if (GetWindowRect(h, out var rc) == false) return true;
                    if (rc.R - rc.L < 300 || rc.B - rc.T < 200) return true;
                    if (rc.B - rc.T > 8000) return true;
                    string cls = "";
                    var cb = new StringBuilder(256); Nat.GetClassName(h, cb, 256); cls = cb.ToString();
                    if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd") return true;

                    Process p;
                    try { p = Process.GetProcessById((int)pid); } catch { return true; }
                    string name = p.ProcessName;
                    if (name.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return true;
                    if (name.Equals("LDD", StringComparison.OrdinalIgnoreCase)) return true;
                    // 系统壳/桌面合成器/本项目的壳层不是游戏；否则 dwm 重启、
                    // 任务管理器或 XG SYSTEM ENGINE 会误占游戏卡。
                    if (_shells.Contains(name)) return true;
                    string exe = "";
                    try { exe = p.MainModule?.FileName ?? ""; } catch { }
                    if (exe.Length > 0 && exe.EndsWith("LDD.exe", StringComparison.OrdinalIgnoreCase)) return true;

                    found.Add(new GameWin
                    {
                        Hwnd = h, Pid = (int)pid, Process = name, Exe = exe, Title = title,
                        Icon = GetIcon(name, exe)
                    });
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            found.Sort((a, b) => a.Process.CompareTo(b.Process));
            _wins.Clear();
            _wins.AddRange(found);
            Log.I("窗口枚举：" + _wins.Count + " 个可选进程");
        }

        private static Bitmap GetIcon(string proc, string exe)
        {
            if (_icons.TryGetValue(proc, out var b) && b != null) return b;
            Bitmap rounded = null;
            try
            {
                Icon ico = null;
                if (exe.Length > 0 && File.Exists(exe)) ico = Icon.ExtractAssociatedIcon(exe);
                if (ico != null)
                {
                    int size = 32;
                    using (var src = new Bitmap(size, size, PixelFormat.Format32bppArgb))
                    using (var g = Graphics.FromImage(src))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawIcon(ico, new Rectangle(0, 0, size, size));
                        rounded = RoundCorners(src, 10);
                    }
                    ico.Dispose();
                }
            }
            catch { }
            _icons[proc] = rounded;
            return rounded;
        }

        private static Bitmap RoundCorners(Bitmap src, int radius)
        {
            var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = new GraphicsPath())
                {
                    int d = radius * 2;
                    path.AddArc(0, 0, d, d, 180, 90);
                    path.AddArc(src.Width - d, 0, d, d, 270, 90);
                    path.AddArc(src.Width - d, src.Height - d, d, d, 0, 90);
                    path.AddArc(0, src.Height - d, d, d, 90, 90);
                    g.SetClip(path);
                    g.DrawImage(src, 0, 0, src.Width, src.Height);
                    g.ResetClip();
                }
            }
            return bmp;
        }

        private static readonly string[] _neverGame =
        {
            "explorer", "ldd", "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "iexplore",
            "code", "devenv", "notepad", "winword", "excel", "powerpnt", "wps", "acrobat",
            "pwsh", "powershell", "windowsterminal", "cmd", "conhost",
            "photoshop", "illustrator", "premiere", "aftereffects", "resolve", "vlc", "potplayer", "mpv",
            "spotify", "discord", "teams", "zoom", "slack", "telegram", "wechat", "weixin", "qq", "tim",
            "textinputhost", "doubao", "nvidia overlay", "nvidia share", "nvcontainer", "gamebar",
            "gamebarftserver", "xboxgamebar", "shellExperienceHost".ToLowerInvariant(), "searchhost",
            "startmenuexperiencehost", "lockapp", "taskmgr", "systemsettings", "applicationframehost",
            // XG Work / XG Flow 壳层会铺满整屏，不能被当成游戏去显示帧率/开局清理。
            "xgwork", "xgworkshell", "xgflow", "xg system engine", "xgsystemengine", "xg work", "xgw",
            "explorer"
        };

        private static bool IsFullscreenGameWindow(IntPtr h, string proc)
        {
            try
            {
                string lp0 = (proc ?? "").ToLowerInvariant();
                // XG Work 的壳层有 XGWorkShell、XGWorkShell.exe.350prev2 等多个副本名，
                // 不能只做精确匹配，否则整屏壳层会被误判为游戏并触发“开局清理”。
                if (lp0.StartsWith("xgwork") || lp0.StartsWith("xgflow") ||
                    lp0.StartsWith("xgsystemengine") || lp0.StartsWith("xg system engine") ||
                    lp0.StartsWith("xgworkshell"))
                    return false;
                foreach (var n in _neverGame)
                    if (proc.Equals(n, StringComparison.OrdinalIgnoreCase)) return false;
                if (!Nat.IsWindowVisible(h)) return false;
                var mi = Nat.MonitorOfWork(h);
                var mr = mi.rcMonitor;
                if (mr.Right - mr.Left <= 0 || mr.Bottom - mr.Top <= 0) return false;
                if (GetWindowRect(h, out var r) == false) return false;
                int w = r.R - r.L, hh = r.B - r.T;
                if (w < (mr.Right - mr.Left) * 0.92 || hh < (mr.Bottom - mr.Top) * 0.85) return false;
                if (r.L > mr.Left + 24 || r.T > mr.Top + 24 || r.R < mr.Right - 24 || r.B < mr.Bottom - 24) return false;
                int style = Nat.GetWindowLong(h, -16);
                if ((style & 0x40000000) != 0) return false;           // WS_CHILD
                int ex = Nat.GetWindowLong(h, Nat.GWL_EXSTYLE);
                if ((ex & Nat.WS_EX_TOOLWINDOW) != 0) return false;      // 工具窗不是游戏
                return true;
            }
            catch { return false; }
        }

        private static IntPtr FindFullscreenGame(out string proc)
        {
            IntPtr found = IntPtr.Zero;
            string foundProc = "";
            Nat.EnumWindows((h, l) =>
            {
                try
                {
                    if (!Nat.IsWindowVisible(h)) return true;
                    Nat.GetWindowThreadProcessId(h, out uint pid);
                    if (pid == 0 || pid == _selfPid) return true;
                    string name = "";
                    try { name = Process.GetProcessById((int)pid).ProcessName; } catch { return true; }
                    if (!IsFullscreenGameWindow(h, name)) return true;
                    found = h; foundProc = name;
                    return false;
                }
                catch { return true; }
            }, IntPtr.Zero);
            proc = foundProc;
            return found;
        }

        private static void Loop()
        {
            while (_running)
            {
                try
                {
                    var fg = GetForegroundWindow();
                    Nat.GetWindowThreadProcessId(fg, out uint pid);
                    string proc = "";
                    try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { }
                    bool isGame = CFG.C.GameWidget &&
                        (CFG.C.GameProcesses.Contains(proc) || IsFullscreenGameWindow(fg, proc));
                    if (!isGame && CFG.C.GameWidget && Environment.TickCount64 - _lastFullScan >= 2000)
                    {
                        _lastFullScan = Environment.TickCount64;
                        // 游戏窗口可能暂时不在前台（切到桌面/任务栏），只要整屏游戏窗口还在，就继续算游戏会话
                        var gh = FindFullscreenGame(out string gp);
                        if (gh != IntPtr.Zero)
                        {
                            fg = gh; proc = gp; isGame = true;
                            Nat.GetWindowThreadProcessId(fg, out pid);
                        }
                    }
                    if (isGame)
                    {
                        _gameMiss = 0;
                        string name = proc;
                        foreach (var w in _wins) if (w.Process == proc && w.Title.Length > 3) { name = w.Title; break; }
                        // 非管理员 ETW/PresentMon 都无权限，直接跳过，避免每秒刷日志/起进程
                        // ui185：主路径改为自建 DXGI ETW 实时会话直接数 Present 事件（不再每秒起 PresentMon 子进程）；
                        // 只有 ETW 会话起不来时才回退到旧的 PresentMon 子进程采集。
                        int fps = -1;
                        if (App.IsAdmin)
                        {
                            if (DxgiFps.EnsureStarted()) fps = DxgiFps.GetFps((int)pid);
                            else fps = QueryFps((int)pid);
                        }
                        lock (_fpsLock) { _lastFps = fps; }
                        Mods.Raise("game", new GameItem { Name = name, Fps = fps, FpsReady = fps >= 0 });
                        if (_lastGame != proc)
                        {
                            _lastGame = proc;
                            _announcedGame = false;
                            _gameSeenAt = Environment.TickCount64;
                        }
                        bool firstBaseline = !_primed;
                        // LDD 启动时就存在的游戏会话直接标记“已宣告”，整个
                        // 会话都不再补发 launch/clean；否则第一次基线跳过后，
                        // 下一轮仍会把它当成新游戏补一次，启动清理又回来了。
                        if (firstBaseline) _announcedGame = true;
                        if (!firstBaseline && !_announcedGame &&
                            Environment.TickCount64 - _gameSeenAt >= 1200)
                        {
                            _announcedGame = true;
                            Mods.Raise("launch", new GameItem { Name = name });
                            // 自动清理必须是用户显式开启；没开时连 clean-start 都不发，
                            // 岛体只走 1.6s 的启动卡，随后正常收回/隐藏。
                            if (CFG.C.CleanOnGame)
                            {
                                ThreadPool.QueueUserWorkItem(_ =>
                                {
                                    try
                                    {
                                        Thread.Sleep(1100);   // 先让小火箭飞一会儿，再开始清理
                                        Mods.Raise("clean-start", new CleanStat { Note = "正在扫描后台进程", Done = false });
                                        var st = MemClean.Run();
                                        Mods.Raise("clean-done", st);
                                    }
                                    catch (Exception ex) { Log.W("开局清理内存失败：" + ex.Message); }
                                });
                            }
                            else
                            {
                                Log.I("开局自动清理已关闭，跳过：" + proc);
                            }
                            if (CFG.C.GameBoost) PerfHub.BoostGames();
                        }
                    }
                    else if (!string.IsNullOrEmpty(_lastGame))
                    {
                        _gameMiss++;
                        // 连续 3 秒都没找到游戏窗口才结束会话，避免切桌面/任务栏导致反复触发清理
                        if (_gameMiss >= 3)
                        {
                            _lastGame = "";
                            _announcedGame = false;
                            _gameMiss = 0;
                            Mods.Raise("game-end", null);
                            PerfHub.UnboostGames();
                        }
                    }
                    _primed = true;
                }
                catch (Exception ex) { Log.W("游戏循环异常：" + ex.Message); }
                Thread.Sleep(1000);
            }
        }

        // ---------- FPS ----------
        private static string _pmCache;
        private static string PresentMonPath()
        {
            if (!string.IsNullOrEmpty(CFG.C.PresentMonPath) && File.Exists(CFG.C.PresentMonPath)) return CFG.C.PresentMonPath;
            if (_pmCache != null && File.Exists(_pmCache)) return _pmCache;
            var local = Path.Combine(AppContext.BaseDirectory, "tools", "PresentMon.exe");
            if (File.Exists(local)) return _pmCache = local;
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LDD", "tools");
                var exe = Path.Combine(dir, "PresentMon.exe");
                if (File.Exists(exe) && new FileInfo(exe).Length > 500000) return _pmCache = exe;
                Directory.CreateDirectory(dir);
                using (var s = typeof(GameHub).Assembly.GetManifestResourceStream("LDD.PresentMon.exe"))
                {
                    if (s == null) return null;
                    using (var f = File.Create(exe)) s.CopyTo(f);
                }
                Log.I("PresentMon 已释放：" + exe);
                return _pmCache = exe;
            }
            catch (Exception ex) { Log.W("PresentMon 释放失败：" + ex.Message); return null; }
        }

        // ---------- FPS ----------
        // ui184：修复“游戏开着但采不到帧率”。
        // 根因：PresentMon 2.6 默认 ETW 会话名固定叫 "PresentMon"，上一次采集被强杀/异常退出后
        // 会话残留，之后每次启动都报 "a trace session named \"PresentMon\" is already running"，
        // 全部返回 -1；另外旧实现 ReadToEnd 同步阻塞在游戏循环线程上，PresentMon 若卡住会把
        // 整个游戏检测循环一起拖死（没有超时兜底）。
        // 方案：改用 LDD 专用会话名 LDDPM 并带 --stop_existing_session 自动接管残留会话；
        // 强制 --v1_metrics 用 1.x 稳定列（msBetweenPresents）；异步读输出 + 硬超时强杀。
        private static string _lastPmErr = "";
        private static long _lastPmLogAt;
        private static long _lastPmDbgAt;
        private const string PmSession = "LDDPM";

        private static void PmLog(string msg)
        {
            long now = Environment.TickCount64;
            if (now - _lastPmLogAt < 20000) return;
            _lastPmLogAt = now;
            Log.W(msg);
        }

        private static int QueryFps(int pid)
        {
            string exe = PresentMonPath();
            if (exe == null) { _lastPmErr = "no-presentmon"; return -1; }
            try
            {
                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                    Arguments = "--process_id " + pid + " --output_stdout --no_console_stats --v1_metrics --timed 1 --terminate_after_timed --session_name " + PmSession + " --stop_existing_session"
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) { _lastPmErr = "start-null"; return -1; }
                    var soTask = p.StandardOutput.ReadToEndAsync();
                    var seTask = p.StandardError.ReadToEndAsync();
                    bool exited = p.WaitForExit(4500);
                    if (!exited)
                    {
                        try { p.Kill(true); } catch { try { p.Kill(); } catch { } }
                        _lastPmErr = "timeout";
                        PmLog("PresentMon 超时未退出，已强制结束本次采集（pid " + pid + "）");
                        return -1;
                    }
                    string so = soTask.Wait(400) ? soTask.Result : "";
                    string se = seTask.Wait(400) ? seTask.Result : "";
                    int rc = 0; try { rc = p.ExitCode; } catch { }
                    if (rc != 0 && !string.IsNullOrEmpty(se))
                    {
                        string e1 = se.Split('\n')[0].Trim();
                        _lastPmErr = e1;
                        PmLog("PresentMon: " + e1);
                    }
                    int fps = ParseAvg(so);
                    if (fps < 0)
                    {
                        if (!(rc != 0 && !string.IsNullOrEmpty(se))) _lastPmErr = so.Length == 0 ? "no-output" : "no-frames";
                        long now = Environment.TickCount64;
                        if (now - _lastPmDbgAt > 15000)
                        {
                            _lastPmDbgAt = now;
                            string head = "";
                            try { int nl = so.IndexOf('\n'); head = nl >= 0 ? so.Substring(0, Math.Min(nl, 260)) : so.Substring(0, Math.Min(so.Length, 260)); } catch { }
                            Log.I("PresentMon 未取到帧间隔：pid=" + pid + " rc=" + rc + " bytes=" + so.Length + " head=" + head.Replace("\r", "").Trim());
                        }
                    }
                    return fps;
                }
            }
            catch (Exception ex)
            {
                _lastPmErr = ex.Message;
                PmLog("PresentMon 调用失败：" + ex.Message);
                return -1;
            }
        }

        private static int ParseAvg(string csv)
        {
            try
            {
                if (string.IsNullOrEmpty(csv)) return -1;
                string[] lines = csv.Split('\n');
                if (lines.Length < 2) return -1;
                string[] cols = lines[0].Trim().TrimStart('\uFEFF').Split(',');
                int idx = Array.FindIndex(cols, c => c.Trim().Equals("msBetweenPresents", StringComparison.OrdinalIgnoreCase));
                if (idx < 0) idx = Array.FindIndex(cols, c => c.Trim().IndexOf("msBetweenPresents", StringComparison.OrdinalIgnoreCase) >= 0);
                if (idx < 0) idx = Array.FindIndex(cols, c => c.Trim().Equals("msBetweenDisplayChange", StringComparison.OrdinalIgnoreCase));
                if (idx < 0) return -1;
                double sum = 0; int n = 0;
                for (int i = 1; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0) continue;
                    string[] parts = line.Split(',');
                    if (parts.Length <= idx) continue;
                    if (double.TryParse(parts[idx], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ms) && ms > 0.1 && ms < 1000) { sum += ms; n++; }
                }
                if (n < 3) return -1; // 1 秒窗口至少 3 帧才算有效（<3fps 视为没在渲染）
                double avg = sum / n;
                if (avg <= 0.05) return -1;
                int fps = (int)Math.Round(1000.0 / avg);
                if (fps < 1) fps = 1;
                if (fps > 1000) fps = 1000;
                return fps;
            }
            catch { return -1; }
        }

        // 旧版本把 ETW 会话名写死成 "PresentMon"，升级后残留的旧会话与旧版 LDD/PresentMon 进程
        // 仍在占名；启动时清一次旧会话（只清 "PresentMon" 这个名字，不影响 LDD 自己的 LDDPM）。
        private static void CleanLegacyPmSession()
        {
            try
            {
                if (!App.IsAdmin) return;
                string exe = PresentMonPath();
                if (exe == null) return;
                try
                {
                    foreach (var old in Process.GetProcessesByName("PresentMon"))
                    {
                        // 只清理残留超过 10 秒的 PresentMon（正常一次采集 1~2 秒；还在跑的正在采集不打扰）
                        try { if ((DateTime.Now - old.StartTime).TotalSeconds > 10) old.Kill(); } catch { }
                    }
                }
                catch { }
                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    Arguments = "--session_name PresentMon --terminate_existing_session"
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return;
                    try { p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync(); p.WaitForExit(2500); } catch { }
                    if (!p.HasExited) { try { p.Kill(); } catch { } }
                }
            }
            catch { }
        }

        public static void Stop() { _running = false; try { DxgiFps.Stop(); } catch { } }

        public static string PmStatus()
        {
            string p = PresentMonPath();
            string e = _lastPmErr ?? "";
            return DxgiFps.Status() + "|" + (p ?? "未找到") + "|admin=" + App.IsAdmin + (e.Length > 0 ? "|last=" + e : "");
        }

        public static int ProbeFps(int pid)
        {
            if (App.IsAdmin && DxgiFps.EnsureStarted())
            {
                // 会话刚启动时第一帧数据要几百毫秒才到，最多等 1.5 秒
                for (int i = 0; i < 15; i++)
                {
                    int f = DxgiFps.GetFps(pid);
                    if (f >= 0) return f;
                    Thread.Sleep(100);
                }
                return DxgiFps.GetFps(pid);
            }
            return QueryFps(pid);
        }
    }
}


