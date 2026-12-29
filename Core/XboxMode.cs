// Core/XboxMode.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LDD
{
    /// <summary>
    /// Windows 11 新版 Xbox 模式（Xbox Full Screen Experience / FSE）识别与适配。
    /// 官方 API：api-ms-win-gaming-experience-l1-1-0!IsGamingFullScreenExperienceActive。
    /// FSE 的关键限制是系统一次只合成一个应用窗口，第三方桌面悬浮层会被系统隐藏；
    /// 因此 LDD 在 FSE 活跃时必须停止无意义的置顶争抢/取色，并避免把 Xbox 壳层当游戏，
    /// 同时提供 Win+F11 快速退出入口。
    /// </summary>
    internal static class XboxMode
    {
        private delegate bool BoolFn();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int pv, int cb);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private const byte VK_LWIN = 0x5B;
        private const byte VK_F11 = 0x7A;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        private static readonly object _gate = new object();
        private static BoolFn _api;
        private static bool _apiProbed;
        private static bool _apiOk;
        private static bool _cached;
        private static long _cachedAt;
        private static bool _loggedFirst;
        private static long _lastFallbackScan;
        private static bool _fallback;
        private static bool _apiRaw;
        private static bool _mismatchLogged;

        private static bool IsCloaked(IntPtr h)
        {
            try
            {
                int c = 0;
                int hr = DwmGetWindowAttribute(h, 14, out c, 4); // DWMWA_CLOAKED
                return hr == 0 && c != 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// 官方 API 只说明「系统配置了 FSE/Xbox 壳层」，在桌面模式下它仍可能返回 True，
        /// 而此时 XboxPcAppCE 窗口已被 DWM cloaked 隐藏（实测 cloaked=2）。
        /// 只有真的存在「可见、未最小化、未被 cloaked、铺满屏幕」的 Xbox 壳层才算 FSE 活跃，
        /// 否则会把全屏游戏启发式永久关掉，导致游戏漏识别/帧率卡不出现。
        /// </summary>
        private static bool IsFseVisuallyActive()
        {
            bool found = false;
            try
            {
                Nat.EnumWindows((h, l) =>
                {
                    try
                    {
                        if (!IsWindowVisible(h) || IsIconic(h) || IsCloaked(h)) return true;
                        var sb = new StringBuilder(128);
                        Nat.GetClassName(h, sb, sb.Capacity);
                        string cls = sb.ToString();
                        bool shell = cls.IndexOf("XboxAppDashboardWindow", StringComparison.OrdinalIgnoreCase) >= 0 || IsShellHwnd(h);
                        if (!shell) return true;
                        RECT r;
                        if (!GetWindowRect(h, out r)) return true;
                        var b = Screen.FromHandle(h).Bounds;
                        int w = r.Right - r.Left, hh = r.Bottom - r.Top;
                        if (w >= b.Width * 0.9 && hh >= b.Height * 0.9)
                        {
                            found = true;
                            return false;
                        }
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return found;
        }

        private static readonly string[] ShellProcPrefixes =
        {
            "xboxpcapp", "xboxgamebar", "gamebar", "gamingservices", "xboxservice",
            "xboxapp", "gamingapp", "xbgaming", "xboxgamingoverlay"
        };

        internal static bool IsShellProcess(string proc)
        {
            if (string.IsNullOrEmpty(proc)) return false;
            string p = proc.ToLowerInvariant();
            foreach (string pre in ShellProcPrefixes)
                if (p.StartsWith(pre, StringComparison.Ordinal)) return true;
            return false;
        }

        internal static bool IsShellHwnd(IntPtr hwnd)
        {
            try
            {
                Nat.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0) return false;
                using (var p = Process.GetProcessById((int)pid))
                    return IsShellProcess(p.ProcessName);
            }
            catch { return false; }
        }

        private static void EnsureApi()
        {
            if (_apiProbed) return;
            _apiProbed = true;
            try
            {
                foreach (string dll in new[] { "api-ms-win-gaming-experience-l1-1-0.dll", "kernelbase.dll" })
                {
                    IntPtr m = LoadLibraryW(dll);
                    if (m == IntPtr.Zero) continue;
                    IntPtr fp = GetProcAddress(m, "IsGamingFullScreenExperienceActive");
                    if (fp == IntPtr.Zero) continue;
                    _api = (BoolFn)Marshal.GetDelegateForFunctionPointer(fp, typeof(BoolFn));
                    _apiOk = true;
                    break;
                }
            }
            catch { _api = null; _apiOk = false; }
        }

        internal static bool ApiAvailable
        {
            get { EnsureApi(); return _apiOk; }
        }

        internal static bool IsActive
        {
            get { return Refresh(false); }
        }

        internal static bool Refresh(bool force)
        {
            long now = Environment.TickCount64;
            bool first;
            lock (_gate)
            {
                if (!force && now - _cachedAt < 800) return _cached;
                first = !_loggedFirst;
            }
            bool active = false;
            bool apiOk;
            _apiRaw = false;
            try
            {
                EnsureApi();
                apiOk = _apiOk;
                if (_api != null)
                {
                    bool raw = _api();
                    _apiRaw = raw;
                    active = raw && IsFseVisuallyActive();
                    if (raw && !active && !_mismatchLogged)
                    {
                        _mismatchLogged = true;
                        Log.I("Xbox 模式检测：官方 API=True，但 Xbox 壳层已隐藏/被 cloaked，按桌面模式处理（不再停用游戏识别）");
                    }
                }
                else active = FallbackProbe(now);
            }
            catch { active = FallbackProbe(now); apiOk = false; }
            bool changed = false;
            bool activeBefore;
            lock (_gate)
            {
                activeBefore = _cached;
                if (first || active != _cached) changed = !first && active != _cached;
                _cached = active;
                _cachedAt = now;
                _loggedFirst = true;
            }
            if (!apiOk && first)
                Log.W("Xbox 模式官方 API 不可用，使用窗口启发式探测");
            if (first)
                Log.I("Xbox 模式检测：" + (active ? "FSE 活跃" : "未进入 Xbox 模式")
                    + "（API=" + (apiOk ? "ok" : "fallback") + (_apiRaw ? ", raw=True" : "") + "）");
            else if (changed)
                Log.I("Xbox 模式状态变化：" + (active
                    ? "进入 FSE（单窗口合成，第三方桌面悬浮层会被系统隐藏；退出请按 Win+F11）"
                    : "退出 FSE（恢复桌面悬浮、置顶守卫与取色）"));
            return active;
        }

        private static bool FallbackProbe(long now)
        {
            if (now - _lastFallbackScan < 1500) return _fallback;
            _lastFallbackScan = now;
            bool found = false;
            try
            {
                // Xbox 首页全屏可见：XboxPcAppCE / XboxAppDashboardWindow。
                Nat.EnumWindows((h, l) =>
                {
                    try
                    {
                        if (!IsWindowVisible(h) || IsIconic(h) || IsCloaked(h)) return true;
                        var sb = new StringBuilder(128);
                        Nat.GetClassName(h, sb, sb.Capacity);
                        if (sb.ToString().IndexOf("XboxAppDashboardWindow", StringComparison.OrdinalIgnoreCase) < 0) return true;
                        Nat.GetWindowRect(h, out var rc);
                        var b = System.Windows.Forms.Screen.FromHandle(h).Bounds;
                        if (rc.Width >= b.Width - 40 && rc.Height >= b.Height - 40) { found = true; return false; }
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
                if (!found)
                {
                    // 兜底：注册表 GamingConfiguration 有当前会话 + XboxPcAppCE 进程在线且前台是全屏窗口。
                    string sid = null;
                    try
                    {
                        using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\GamingConfiguration"))
                            sid = k?.GetValue("CurrentSessionId") as string;
                    }
                    catch { }
                    if (!string.IsNullOrEmpty(sid))
                    {
                        IntPtr fg = Nat.GetForegroundWindow();
                        if (fg != IntPtr.Zero && IsShellHwnd(fg))
                        {
                            Nat.GetWindowRect(fg, out var rc);
                            var b = System.Windows.Forms.Screen.FromHandle(fg).Bounds;
                            if (rc.Width >= b.Width - 40 && rc.Height >= b.Height - 40) found = true;
                        }
                    }
                }
            }
            catch { }
            _fallback = found;
            return found;
        }

        /// <summary>模拟 Win+F11 退出/切换 Xbox 模式（仅用户点击托盘/设置或 IPC 显式调用）。</summary>
        internal static string RequestExit()
        {
            bool active = Refresh(true);
            if (!active)
                return "xbox-exit: 当前不在 Xbox 模式，无需退出";
            try
            {
                keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
                Thread.Sleep(40);
                keybd_event(VK_F11, 0, 0, UIntPtr.Zero);
                Thread.Sleep(60);
                keybd_event(VK_F11, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                Thread.Sleep(40);
                keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                Log.I("已发送 Win+F11：请求退出 Xbox 模式（系统可能弹出“正在切换到 Windows 桌面”，需点“继续”）");
                return "xbox-exit: sent Win+F11（若系统弹出“正在切换到 Windows 桌面”，请点“继续”）";
            }
            catch (Exception ex)
            {
                Log.W("退出 Xbox 模式失败：" + ex.Message);
                return "xbox-exit: err " + ex.Message;
            }
        }

        internal static string ActiveSummary()
        {
            bool active = Refresh(true);
            return (active ? "FSE 活跃：系统一次只显示一个应用窗口，悬浮层会被隐藏，按 Win+F11 退出即可显示"
                          : "未进入 Xbox 模式：悬浮层正常显示")
                + " · 检测=" + (_apiOk ? "官方 API" : "窗口启发式");
        }

        internal static string StatusText()
        {
            bool active = Refresh(true);
            var shells = new List<string>();
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (!IsShellProcess(p.ProcessName)) continue;
                        if (p.MainWindowHandle != IntPtr.Zero || p.ProcessName.IndexOf("XboxPcApp", StringComparison.OrdinalIgnoreCase) >= 0)
                            shells.Add(p.ProcessName + "(" + p.Id + ")");
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch { }
            return "xbox: active=" + active
                + " | api=" + (_apiOk ? "IsGamingFullScreenExperienceActive" : "fallback")
                + " | rawApi=" + (_apiRaw ? "True" : "False")
                + " | visibleShell=" + (shells.Count == 0 ? "-" : string.Join(",", shells.ToArray()))
                + " | singleWindow=" + (active ? "on(third-party overlay hidden by Windows)" : "off")
                + " | exit=Win+F11（系统弹出“正在切换到 Windows 桌面”时点“继续”）";
        }
    }
}