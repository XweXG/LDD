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
        private static bool _lastFse;
        private static int _lastFpsPid;
        private static long _lastFpsAt;
        private static readonly object _fpsLock = new object();
        private static readonly HashSet<string> _shells = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "dwm", "csrss", "winlogon", "explorer", "taskmgr", "applicationframehost",
            "shellexperiencehost", "startmenuexperiencehost", "searchhost", "textinputhost",
            "widgetservice", "widgets", "runtimebroker", "lockapp", "logonui",
            "xgworkshell", "xgflow", "xgsystemengine", "ldd",
            // Xbox FSE / Game Bar 壳层整屏显示，但不是游戏。
            "xboxpcappce", "xboxpcappft", "xboxgamebarwidgets", "gamebar", "gamebarftserver",
            "gamingservices", "gamingservicesnet", "xboxservice"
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
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int pv, int cb);
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int L, T, R, B; }

        /// <summary>DWM cloaked 窗口虽 IsWindowVisible=true，但实际被隐藏（UWP/后台幽灵窗）。</summary>
        private static bool IsWindowCloaked(IntPtr h)
        {
            try
            {
                int c = 0;
                int hr = DwmGetWindowAttribute(h, 14, out c, 4); // DWMWA_CLOAKED
                return hr == 0 && c != 0;
            }
            catch { return false; }
        }

        public static void Refresh()
        {
            var found = new List<GameWin>();
            Nat.EnumWindows((h, l) =>
            {
                try
                {
                    if (!Nat.IsWindowVisible(h) || IsIconic(h) || IsWindowCloaked(h)) return true;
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
                    if (XboxMode.IsShellProcess(name)) return true;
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

        // ui214：游戏识别改为“白名单特征判定”，不再“整屏窗口=游戏”。
        // 办公/教学/会议/远程/浏览器等整屏（或希沃视频展台这类无边框全屏窗口）
        // 必须有明确游戏平台路径、游戏引擎模块/窗口类、或用户手动勾选的进程名
        // 才算游戏，避免把正常软件误判成游戏并触发开局清理/帧率卡。
        private static readonly HashSet<string> _neverGame = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "ldd", "chrome", "msedge", "msedgewebview2", "firefox", "opera", "brave", "vivaldi", "iexplore",
            "code", "devenv", "notepad", "winword", "excel", "powerpnt", "msaccess", "mspub", "onenote", "outlook", "olk",
            "wps", "wpp", "et", "wpspdf", "wpscloudsvr", "wpscenter", "ksolaunch", "wpsupdate", "wpsnotify",
            "acrobat", "acrord32", "foxitreader", "foxitpdfreader", "sumatrapdf", "pdfxcview",
            "pwsh", "powershell", "windowsterminal", "cmd", "conhost",
            "photoshop", "illustrator", "premiere", "aftereffects", "resolve", "vlc", "potplayer", "mpv", "obs64", "obs32",
            "spotify", "discord", "teams", "zoom", "slack", "telegram", "wechat", "weixin", "qq", "tim",
            "textinputhost", "doubao", "nvidia overlay", "nvidia share", "nvcontainer", "nvsphelper64", "nvapp", "gamebar",
            "gamebarftserver", "xboxgamebar", "xboxpcappce", "xboxpcappft", "xboxgamebarwidgets",
            "gamingservices", "gamingservicesnet", "xboxservice", "xboxapp", "gamingapp",
            "shellexperiencehost", "searchhost", "startmenuexperiencehost", "lockapp", "taskmgr",
            "systemsettings", "applicationframehost",
            // 教学/会议/远程/办公套件
            "easicamera", "easinote", "easinote5", "easiupdate", "easicameraGuardian".ToLowerInvariant(),
            "sweclauncher", "wemeetapp", "wemeet", "tencentmeeting", "feishu", "lark", "dingtalk", "classin",
            "xuexitong", "chaoxing", "zhihuishu", "todesk", "sunloginclient", "sunlogin", "anydesk", "teamviewer",
            "rustdesk", "gameviewer", "gameviewer_remote", "soffice", "soffice.bin", "swriter", "simpress", "scalc",
            // XG Work / XG Flow 壳层会铺满整屏，不能被当成游戏去显示帧率/开局清理。
            "xgwork", "xgworkshell", "xgflow", "xg system engine", "xgsystemengine", "xg work", "xgw"
        };

        private static readonly string[] _neverGamePrefixes =
        {
            "xgwork", "xgflow", "xgsystemengine", "xg system engine",
            "easi", "seewo", "swec", "swen", "cvte", "hitevision",
            "wps", "kwps", "kwpp", "kingsoft",
            "wemeet", "tencentmeeting", "feishu", "lark", "dingtalk", "classin",
            "todesk", "sunlogin", "teamviewer", "gameviewer",
            "obs64", "obs32", "streamlabs", "foxit", "soffice",
            "officeclicktorun", "msoia", "onenote", "outlook"
        };

        private static readonly string[] _nonGameHints =
        {
            "seewo", "希沃", "cvte", "视睿", "hitevision", "鸿合", "视频展台", "easicamera", "easinote",
            "希沃白板", "希沃品课", "seewo visualizer", "seewo service",
            "microsoft office", "powerpoint", "winword", "excel.exe", "wps office", "kingsoft", "金山办公",
            "libreoffice", "openoffice", "adobe acrobat", "acrobat reader", "foxit", "sumatrapdf",
            "classin", "tencent meeting", "voov meeting", "wemeet", "飞书", "feishu", "lark", "钉钉", "dingtalk",
            "todesk", "向日葵", "sunlogin", "anydesk", "teamviewer", "rustdesk", "网易uu远程", "gameviewer"
        };

        private static readonly string[] _gameClassHints =
        {
            "UnityWndClass", "UnrealWindow", "SDL_app", "GLFW", "Valve001", "CryENGINE", "RiotWindowClass"
        };

        private static readonly string[] _gameDirHints =
        {
            "\\steamapps\\common\\", "\\steamapps\\workshop\\", "\\epic games\\", "\\wegameapps\\",
            "\\xboxgames\\", "\\gog games\\", "\\gog galaxy\\games\\", "\\rockstar games\\",
            "\\riot games\\", "\\battle.net\\", "\\battlenet\\", "\\ea games\\", "\\origin games\\",
            "\\ubisoft game launcher\\games\\", "\\mihoyo launcher\\games\\", "\\hoyoplay\\games\\",
            "\\bilibili game\\", "\\douyin games\\"
        };

        private sealed class ProcMeta
        {
            public string Exe = "", Company = "", Product = "", Desc = "";
            public bool ModulesRead;
            public string EngineModule = "";
            public long AtMs;
        }

        private static readonly Dictionary<string, ProcMeta> _metaCache = new Dictionary<string, ProcMeta>(StringComparer.OrdinalIgnoreCase);
        private static readonly object _metaLock = new object();
        private static string _lastDetectProc = "";
        private static string _lastDetectReason = "";

        private static bool IsConfiguredGameProcess(string proc)
        {
            if (string.IsNullOrEmpty(proc)) return false;
            try
            {
                foreach (var raw in CFG.C.GameProcesses)
                {
                    string want = (raw ?? "").Trim();
                    if (want.Length == 0) continue;
                    if (want.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        want = want.Substring(0, want.Length - 4);
                    if (want.Equals(proc, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool IsNonGameProcessName(string lp0)
        {
            if (_neverGame.Contains(lp0)) return true;
            foreach (var p in _neverGamePrefixes)
                if (lp0.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static ProcMeta GetProcMeta(int pid, string proc)
        {
            string key = pid + "|" + proc;
            long now = Environment.TickCount64;
            lock (_metaLock)
            {
                if (_metaCache.TryGetValue(key, out var c) && now - c.AtMs < 60000) return c;
            }
            var m = new ProcMeta { AtMs = now };
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    try { m.Exe = p.MainModule?.FileName ?? ""; } catch { }
                }
            }
            catch { }
            if (m.Exe.Length > 0)
            {
                try
                {
                    var vi = FileVersionInfo.GetVersionInfo(m.Exe);
                    m.Company = vi.CompanyName ?? "";
                    m.Product = vi.ProductName ?? "";
                    m.Desc = vi.FileDescription ?? "";
                }
                catch { }
            }
            lock (_metaLock)
            {
                if (_metaCache.Count > 512) _metaCache.Clear();
                _metaCache[key] = m;
            }
            return m;
        }

        private static bool IsGameModuleName(string ln)
        {
            if (ln == "unityplayer.dll" || ln == "gameassembly.dll") return true;
            if (ln.StartsWith("ue4-") || ln.StartsWith("ue5-")) return true;
            if (ln == "steam_api.dll" || ln == "steam_api64.dll") return true;
            if (ln == "gameoverlayrenderer.dll" || ln == "gameoverlayrenderer64.dll") return true;
            if (ln == "tier0.dll" || ln == "vstdlib.dll") return true;
            if (ln.IndexOf("easyanticheat", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (ln.IndexOf("beclient", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (ln.IndexOf("anticheatexpert", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (ln.IndexOf("gameguard", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>返回游戏特征说明；没有明确游戏特征时返回空串（默认按非游戏处理）。</summary>
        private static string GetGameEvidence(ProcMeta m, int pid, string cls, string exe)
        {
            foreach (var gc in _gameClassHints)
                if (cls.IndexOf(gc, StringComparison.OrdinalIgnoreCase) >= 0) return "class:" + gc;
            string lp = (exe ?? "").Replace('/', '\\').ToLowerInvariant();
            foreach (var d in _gameDirHints)
                if (lp.Contains(d)) return "path:" + d;
            if (lp.EndsWith("-win64-shipping.exe") || lp.EndsWith("-win32-shipping.exe"))
                return "path:shipping-exe";
            if (m.EngineModule.Length == 0 && !m.ModulesRead)
            {
                m.ModulesRead = true;
                try
                {
                    using (var p = Process.GetProcessById(pid))
                    {
                        foreach (ProcessModule mod in p.Modules)
                        {
                            string ln = (mod.ModuleName ?? "").ToLowerInvariant();
                            if (IsGameModuleName(ln)) { m.EngineModule = ln; break; }
                        }
                    }
                }
                catch { }
            }
            return m.EngineModule.Length > 0 ? "module:" + m.EngineModule : "";
        }

        private static bool IsFullscreenGameWindow(IntPtr h, string proc, out string reason)
        {
            reason = "";
            try
            {
                string lp0 = (proc ?? "").ToLowerInvariant();
                if (lp0.Length == 0) { reason = "no-proc"; return false; }
                if (XboxMode.IsShellProcess(proc)) { reason = "xbox-shell"; return false; }
                if (IsNonGameProcessName(lp0)) { reason = "nongame-name"; return false; }
                if (!Nat.IsWindowVisible(h)) { reason = "hidden"; return false; }
                if (IsIconic(h)) { reason = "minimized"; return false; }
                if (IsWindowCloaked(h)) { reason = "cloaked"; return false; }
                var mi = Nat.MonitorOfWork(h);
                var mr = mi.rcMonitor;
                if (mr.Right - mr.Left <= 0 || mr.Bottom - mr.Top <= 0) { reason = "no-monitor"; return false; }
                if (GetWindowRect(h, out var r) == false) { reason = "no-rect"; return false; }
                int w = r.R - r.L, hh = r.B - r.T;
                if (w < (mr.Right - mr.Left) * 0.92 || hh < (mr.Bottom - mr.Top) * 0.85) { reason = "not-fullscreen"; return false; }
                if (r.L > mr.Left + 24 || r.T > mr.Top + 24 || r.R < mr.Right - 24 || r.B < mr.Bottom - 24) { reason = "not-fullscreen"; return false; }
                int style = Nat.GetWindowLong(h, -16);
                if ((style & 0x40000000) != 0) { reason = "child-window"; return false; }           // WS_CHILD
                int ex = Nat.GetWindowLong(h, Nat.GWL_EXSTYLE);
                if ((ex & Nat.WS_EX_TOOLWINDOW) != 0) { reason = "toolwindow"; return false; }      // 工具窗不是游戏

                Nat.GetWindowThreadProcessId(h, out uint wpid);
                string title = "";
                try
                {
                    var sb = new StringBuilder(512);
                    Nat.GetWindowText(h, sb, 512);
                    title = sb.ToString();
                }
                catch { }
                string cls = "";
                try
                {
                    var cb = new StringBuilder(256);
                    Nat.GetClassName(h, cb, 256);
                    cls = cb.ToString();
                }
                catch { }

                var meta = GetProcMeta((int)wpid, proc);
                string all = (meta.Exe + " " + meta.Company + " " + meta.Product + " " + meta.Desc + " " + title).ToLowerInvariant();
                foreach (var hint in _nonGameHints)
                    if (all.Contains(hint)) { reason = "nongame-hint:" + hint; return false; }

                string ev = GetGameEvidence(meta, (int)wpid, cls, meta.Exe);
                if (ev.Length == 0) { reason = "no-game-evidence:" + cls; return false; }
                reason = "game:" + ev;
                return true;
            }
            catch { reason = "err"; return false; }
        }

        private static IntPtr FindFullscreenGame(out string proc)
        {
            IntPtr found = IntPtr.Zero;
            string foundProc = "";
            Nat.EnumWindows((h, l) =>
            {
                try
                {
                    if (!Nat.IsWindowVisible(h) || IsIconic(h) || IsWindowCloaked(h)) return true;
                    Nat.GetWindowThreadProcessId(h, out uint pid);
                    if (pid == 0 || pid == _selfPid) return true;
                    string name = "";
                    try { name = Process.GetProcessById((int)pid).ProcessName; } catch { return true; }
                    if (XboxMode.IsShellProcess(name)) return true;
                    if (!IsFullscreenGameWindow(h, name, out _)) return true;
                    found = h; foundProc = name;
                    return false;
                }
                catch { return true; }
            }, IntPtr.Zero);
            proc = foundProc;
            return found;
        }

        /// <summary>FSE 模式下只认用户明确勾选过的游戏进程（进程级识别，不依赖前台全屏窗口）。</summary>
        private static bool FindConfiguredGame(out string proc, out int pid, out IntPtr hwnd)
        {
            proc = ""; pid = 0; hwnd = IntPtr.Zero;
            try
            {
                string[] wanted = new string[CFG.C.GameProcesses.Count];
                CFG.C.GameProcesses.CopyTo(wanted);
                foreach (string raw in wanted)
                {
                    string want = (raw ?? "").Trim();
                    if (want.Length == 0) continue;
                    if (want.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        want = want.Substring(0, want.Length - 4);
                    Process[] ps = null;
                    try { ps = Process.GetProcessesByName(want); } catch { continue; }
                    Process best = null;
                    try
                    {
                        foreach (var p in ps)
                        {
                            try
                            {
                                if (p.Id == (int)_selfPid) continue;
                                if (best == null) best = p;
                                else if (p.MainWindowHandle != IntPtr.Zero && best.MainWindowHandle == IntPtr.Zero) best = p;
                            }
                            catch { }
                        }
                        if (best != null)
                        {
                            proc = best.ProcessName;
                            pid = best.Id;
                            try { hwnd = best.MainWindowHandle; } catch { }
                            return true;
                        }
                    }
                    finally
                    {
                        if (ps != null)
                            foreach (var p in ps)
                                if (p != null && p != best) { try { p.Dispose(); } catch { } }
                        try { best?.Dispose(); } catch { }
                    }
                }
            }
            catch { }
            return false;
        }

        private static void Loop()
        {
            while (_running)
            {
                try
                {
                    bool fse = XboxMode.IsActive;
                    if (fse != _lastFse)
                    {
                        _lastFse = fse;
                        Mods.Set("game", MState.Ready, fse
                            ? "Xbox 模式（FSE）：已选游戏进程 + 强特征整屏识别（已排除 Xbox 壳层）"
                            : "");
                        Log.I("游戏识别：Xbox FSE " + (fse ? "活跃：仍保留已选进程与强特征全屏识别（已排除 Xbox 壳层）" : "未激活，使用已选进程 + 全屏游戏特征识别"));
                    }
                    var fg = GetForegroundWindow();
                    Nat.GetWindowThreadProcessId(fg, out uint pid);
                    string proc = "";
                    try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { }
                    bool configured = IsConfiguredGameProcess(proc);
                    string fgReason = "";
                    // 即使系统报告 FSE，也保留强特征整屏识别：只认 Unity/UE/SDL/GLFW
                    // 窗口类、游戏目录、游戏引擎模块等明确特征，并排除 Xbox 壳层/办公教学软件，
                    // 不会再把普通整屏应用当游戏。FSE 的壳层窗口本身已被 IsShellProcess 排除。
                    bool fgGame = CFG.C.GameWidget && proc.Length > 0
                        && IsFullscreenGameWindow(fg, proc, out fgReason);
                    bool isGame = CFG.C.GameWidget && (configured || fgGame);
                    string detProc = proc, detReason = configured ? "configured" : fgReason;
                    long scanNow = Environment.TickCount64;
                    bool activeSession = _lastGame.Length > 0;
                    if (!isGame && CFG.C.GameWidget && (activeSession || scanNow - _lastFullScan >= 2000))
                    {
                        _lastFullScan = scanNow;
                        // 优先识别用户勾选的游戏进程：窗口化/无边框/FSE 托管/切到桌面都算在游戏会话内。
                        if (FindConfiguredGame(out string gp, out int gpid, out IntPtr gh))
                        {
                            fg = gh; proc = gp; pid = (uint)gpid; isGame = true;
                            detProc = gp; detReason = "configured";
                        }
                        else
                        {
                            // 游戏窗口可能暂时不在前台（切到桌面/任务栏），只要整屏游戏窗口还在，就继续算游戏会话
                            var gh2 = FindFullscreenGame(out string gp2);
                            if (gh2 != IntPtr.Zero)
                            {
                                fg = gh2; proc = gp2; isGame = true;
                                Nat.GetWindowThreadProcessId(fg, out pid);
                                detProc = gp2; detReason = "fullscreen-scan";
                            }
                        }
                    }
                    if (CFG.C.GameWidget && detProc.Length > 0 && detReason.Length > 0
                        && (detProc != _lastDetectProc || detReason != _lastDetectReason))
                    {
                        _lastDetectProc = detProc;
                        _lastDetectReason = detReason;
                        Log.I("游戏识别：" + detProc + " → " + (isGame ? "游戏" : "非游戏") + "（" + detReason + "）");
                    }
                    if (isGame)
                    {
                        _gameMiss = 0;
                        string name = proc;
                        foreach (var w in _wins) if (w.Process == proc && w.Title.Length > 3) { name = w.Title; break; }
                        // 非管理员 ETW/PresentMon 都无权限，直接给出 -1，不启动子进程空转。
                        // 管理员：DXGI+D3D9 ETW 常驻会话（按 SwapChain 去重/分桶），失败才回退 PresentMon。
                        int fps = -1;
                        if (App.IsAdmin)
                        {
                            bool dxgiStarted = DxgiFps.EnsureStarted();
                            if (dxgiStarted)
                            {
                                fps = DxgiFps.GetFps((int)pid);
                                // 刚启动/刚切回游戏时第一批 ETW 事件可能晚于本次采样：
                                // 短等 160ms 再取一次，提高首帧与切场景后的帧率命中率。
                                if (fps < 0)
                                {
                                    Thread.Sleep(160);
                                    fps = DxgiFps.GetFps((int)pid);
                                }
                                // ETW 仍在持续收帧但当前窗口样本不足（例如短暂掉到 1fps/加载中）
                                // 时沿用 1.5 秒内的上一有效值，避免帧率卡在 -1 闪烁。
                                if (fps < 0 && DxgiFps.SeenRecently((int)pid))
                                {
                                    lock (_fpsLock)
                                    {
                                        if (_lastFpsPid == (int)pid && _lastFps >= 0
                                            && Environment.TickCount64 - _lastFpsAt < 1500)
                                            fps = _lastFps;
                                    }
                                }
                                // DXGI ETW 会话在跑但没有该进程的 Present 样本（Vulkan/反作弊拦截/非 DXGI 呈现路径）：
                                // 每 2.5 秒回退一次 PresentMon，避免一直卡在“待就绪”。
                                if (fps < 0)
                                {
                                    long nowPm = Environment.TickCount64;
                                    if (_lastPmFallbackPid != (int)pid || nowPm - _lastPmFallbackAt >= 2500)
                                    {
                                        _lastPmFallbackPid = (int)pid;
                                        _lastPmFallbackAt = nowPm;
                                        int pm = QueryFps((int)pid);
                                        if (pm >= 0) { fps = pm; _lastPmErr = ""; }
                                    }
                                }
                            }
                            else fps = QueryFps((int)pid);
                        }
                        lock (_fpsLock)
                        {
                            _lastFps = fps;
                            _lastFpsPid = (int)pid;
                            _lastFpsAt = Environment.TickCount64;
                            if (!App.IsAdmin) _lastPmErr = "need-admin";
                        }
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
        private static long _lastPmFallbackAt;
        private static int _lastPmFallbackPid;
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
            return DxgiFps.Status() + "|" + (p ?? "未找到") + "|admin=" + App.IsAdmin
                + (!App.IsAdmin ? "|need-admin" : "") + (e.Length > 0 ? "|last=" + e : "")
                + "|fse=" + XboxMode.IsActive;
        }

        public static string FpsDiagText()
        {
            int fps, pid; long at;
            lock (_fpsLock) { fps = _lastFps; pid = _lastFpsPid; at = _lastFpsAt; }
            return "fps: admin=" + App.IsAdmin
                + " | fse=" + XboxMode.IsActive
                + " | lastPid=" + pid + " lastFps=" + fps
                + " | ageMs=" + (at > 0 ? (Environment.TickCount64 - at).ToString() : "-")
                + " | " + DxgiFps.Status()
                + " | presentMon=" + (PresentMonPath() ?? "missing")
                + " | detect=" + (_lastDetectProc.Length == 0 ? "-" : _lastDetectProc + ":" + _lastDetectReason)
                + " | lastErr=" + (string.IsNullOrEmpty(_lastPmErr) ? "-" : _lastPmErr);
        }

        public static int ProbeFps(int pid)
        {
            if (!App.IsAdmin)
            {
                _lastPmErr = "need-admin";
                return -1;
            }
            if (DxgiFps.EnsureStarted())
            {
                // 会话刚启动时第一帧数据要几百毫秒才到，最多等 1.5 秒
                for (int i = 0; i < 15; i++)
                {
                    int f = DxgiFps.GetFps(pid);
                    if (f >= 0) return f;
                    Thread.Sleep(100);
                }
                int last = DxgiFps.GetFps(pid);
                if (last >= 0) return last;
                // DXGI ETW 没采到该进程时回退 PresentMon（与常驻采样路径一致）
                int pm = QueryFps(pid);
                if (pm >= 0) _lastPmErr = "";
                return pm;
            }
            return QueryFps(pid);
        }
    }
}


