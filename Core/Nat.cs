// File: Core/Nat.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace LDD
{
    internal static class Nat
    {
        // ---------- structs ----------
        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT { public int Left, Top, Right, Bottom; public int Width => Right - Left; public int Height => Bottom - Top; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MARGINS { public int Left, Right, Top, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct ACCENTPOLICY { public int AccentState; public int AccentFlags; public int GradientColor; public int AnimationId; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct WINCOMPATTRDATA { public int Attribute; public IntPtr Data; public int SizeOfData; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus; public byte BatteryFlag; public byte BatteryLifePercent;
            public byte SystemStatusFlag; public int BatteryLifeTime; public int BatteryFullLifeTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PROCESS_POWER_THROTTLING_STATE { public uint Version; public uint ControlMask; public uint StateMask; }

        // ---------- user32 ----------
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("gdi32.dll")]
        internal static extern bool DeleteObject(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential)]
        internal struct SIZE { public int cx, cy; public SIZE(int w, int h) { cx = w; cy = h; } }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        internal struct BLENDFUNCTION
        {
            public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct UPDATELAYEREDWINDOWINFO
        {
            public uint cbSize;
            public IntPtr hdcDst;
            public IntPtr pptDst;
            public IntPtr psize;
            public IntPtr hdcSrc;
            public IntPtr pptSrc;
            public uint crKey;
            public IntPtr pblend;
            public uint dwFlags;
            public IntPtr prcDirty;
        }

        [DllImport("user32.dll")]
        internal static extern IntPtr GetDesktopWindow();

        [DllImport("user32.dll")]
        internal static extern bool RedrawWindow(IntPtr hwnd, ref RECT rect, IntPtr hrgn, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst,
            ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool UpdateLayeredWindowIndirect(IntPtr hwnd,
            ref UPDATELAYEREDWINDOWINFO pInfo);

        [DllImport("winmm.dll")]
        internal static extern uint timeBeginPeriod(uint period);

        [DllImport("winmm.dll")]
        internal static extern uint timeEndPeriod(uint period);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetDC(IntPtr hwnd);

        [DllImport("user32.dll")]
        internal static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

        [DllImport("gdi32.dll")]
        internal static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        internal static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        internal static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

        [DllImport("user32.dll")]
        internal static extern int SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

        [DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll")]
        internal static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        internal static extern uint GetDpiForWindow(IntPtr hwnd);

        internal static int DpiOf(IntPtr hwnd)
        {
            try
            {
                if (hwnd != IntPtr.Zero)
                {
                    uint d = GetDpiForWindow(hwnd);
                    if (d >= 72 && d <= 480) return (int)d;
                }
            }
            catch { }
            return 96;
        }

        [DllImport("user32.dll")]
        internal static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        internal static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        internal static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        internal static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        internal static extern IntPtr WindowFromPoint(POINT p);

        [DllImport("user32.dll")]
        internal static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        internal static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        internal static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        internal static extern int SetWindowTheme(IntPtr hWnd, string subAppName, string subIdList);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        internal static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

        internal const uint GA_ROOT = 2;

        [DllImport("user32.dll")]
        internal static extern bool ShowScrollBar(IntPtr hWnd, int wBar, bool bShow);

        [DllImport("user32.dll")]
        internal static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        internal static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern bool GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern bool GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        // ---- 文件拖放（传送门） ----
        [DllImport("shell32.dll", SetLastError = true)]
        internal static extern void DragAcceptFiles(IntPtr hWnd, bool fAccept);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern uint DragQueryFile(IntPtr hDrop, uint iFile, StringBuilder lpszFile, int cch);

        [DllImport("shell32.dll")]
        internal static extern void DragFinish(IntPtr hDrop);

        // ---- OLE 拖放（拖动过程中的悬停反馈） ----
        [DllImport("ole32.dll")]
        internal static extern int OleInitialize(IntPtr pvReserved);

        [DllImport("ole32.dll")]
        internal static extern void OleUninitialize();

        [DllImport("ole32.dll")]
        internal static extern int RegisterDragDrop(IntPtr hWnd, IOleDropTarget pDropTarget);

        [DllImport("ole32.dll")]
        internal static extern int RevokeDragDrop(IntPtr hWnd);

        [DllImport("ole32.dll")]
        internal static extern void ReleaseStgMedium(ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium);

        internal const int WM_DROPFILES = 0x0233;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetTopWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        internal const uint GW_HWNDNEXT = 2;

        /// <summary>当前 DWM 进程号；DWM 重启/显示适配器切换后会变，用于画面自愈。</summary>
        internal static uint DwmProcessId()
        {
            try
            {
                IntPtr h = FindWindow("Dwm", null);
                if (h == IntPtr.Zero) return 0;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                return pid;
            }
            catch { return 0; }
        }

        [DllImport("user32.dll")]
        internal static extern IntPtr GetShellWindow();

        internal delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")]
        internal static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        // ---------- win event ----------
        internal delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        [DllImport("user32.dll")]
        internal static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
            WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        internal static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        // ---------- dwm ----------
        [DllImport("dwmapi.dll")]
        internal static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        internal static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

        [DllImport("user32.dll")]
        internal static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WINCOMPATTRDATA data);

        // ---------- power ----------
        [DllImport("powrprof.dll")]
        internal static extern int PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

        // 取当前活动电源方案（返回的 GUID 指针要用 Marshal.FreeHGlobal/LocalFree 释放）。
        [DllImport("powrprof.dll")]
        internal static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

        // 解析 "@dll,-resid,fallback" 形式的本地化间接字符串（电源方案的 FriendlyName 就是这种格式）。
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        internal static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);

        [DllImport("user32.dll")]
        internal static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

        // ---------- process ----------
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool SetPriorityClass(IntPtr hProcess, uint cls);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool SetProcessInformation(IntPtr hProcess, int infoClass, ref PROCESS_POWER_THROTTLING_STATE info, int size);

        // ---------- nvml ----------
        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
        internal static extern int NvmlInit();
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCount_v2")]
        internal static extern int NvmlDeviceGetCount(out uint count);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
        internal static extern int NvmlDeviceGetHandleByIndex(uint index, out IntPtr device);
        [StructLayout(LayoutKind.Sequential)]
        internal struct NVML_UTIL { public uint Gpu; public uint Memory; }
        [DllImport("nvml.dll")]
        internal static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NVML_UTIL util);
        [DllImport("nvml.dll")]
        internal static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temp);
        [DllImport("nvml.dll", CharSet = CharSet.Ansi)]
        internal static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);

        // ---------- constants ----------
        internal static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        internal static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        internal const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010, SWP_NOZORDER = 0x0004;
        internal const int GWL_EXSTYLE = -20;
        internal const int WS_EX_TOOLWINDOW = 0x00000080;
        internal const int WS_EX_APPWINDOW = 0x00040000;
        internal const int WS_EX_TOPMOST = 0x00000008;
        // DragAcceptFiles 会把这一位置上；但 WinForms 某些样式重设会把它抹掉，
        // 所以传送门自己也会在置顶守卫里校验并补回来。
        internal const int WS_EX_ACCEPTFILES = 0x00000010;
        internal const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
        internal const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        internal const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        internal const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        internal const int WCA_ACCENT_POLICY = 19;
        internal const int ACCENT_DISABLED = 0;
        internal const int ACCENT_ENABLE_BLURBEHIND = 3;
        internal const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;
        internal const int MONITOR_DEFAULTTONEAREST = 2;
        internal const uint EVENT_OBJECT_SHOW = 0x8002;
        internal const uint EVENT_OBJECT_CREATE = 0x8000;
        internal const uint EVENT_OBJECT_NAMECHANGE = 0x800C;
        internal const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        internal const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
        internal const int OBJID_WINDOW = 0;

        // ---------- helpers ----------
        internal static MONITORINFO MonitorOfWork(IntPtr hwnd)
        {
            IntPtr hmon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(hmon, ref mi);
            return mi;
        }

        internal static void SetLayered(IntPtr hwnd, bool on)
        {
            const int GWL_EXSTYLE = -20, WS_EX_LAYERED = 0x80000;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            ex = on ? (ex | WS_EX_LAYERED) : (ex & ~WS_EX_LAYERED);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex);
            // SWP_NOREDRAW：切换 layered 样式时不要让旧尺寸/旧内容先画一帧，
            // 随后由 UpdateLayeredWindow 或 Invalidate 统一提交，避免整岛闪黑。
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0008 | 0x0020 | 0x0002 | 0x0001 | 0x0004 | 0x0010);
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        /// <summary>
        /// 把 layered 窗口整体设成统一 alpha（不依赖 per-pixel 表面）。
        /// 窗口还没 Show、DWM 不接受 UpdateLayeredWindow 的那段时间里用它兜底：
        /// alpha=0 让窗口整个透明，绝不会露出 BackColor 的黑矩形；之后第一次
        /// UpdateLayeredWindow 成功就会自动切到逐像素 alpha。
        /// </summary>
        internal static bool SetLayeredAlpha(IntPtr hwnd, byte alpha)
        {
            try { return SetLayeredWindowAttributes(hwnd, 0, alpha, 0x00000002) != 0; }
            catch { return false; }
        }

        internal static void ClearRegion(IntPtr hwnd)
        {
            SetWindowRgn(hwnd, IntPtr.Zero, false);
        }

        internal static bool PushLayeredBitmap(IntPtr hwnd, Bitmap bmp, int x, int y)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBmp = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(memDc, hBmp);
                var dst = new POINT(x, y);
                var size = new SIZE(bmp.Width, bmp.Height);
                var src = new POINT(0, 0);
                var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                return UpdateLayeredWindow(hwnd, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(memDc, old);
                if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        internal static void SetPillRegion(IntPtr hwnd, int w, int h, bool notch, bool redraw = true)
        {
            if (w <= 0 || h <= 0) return;
            using (var g = Graphics.FromHwnd(hwnd))
            using (var path = new System.Drawing.Drawing2D.GraphicsPath())
            {
                if (notch)
                {
                    int r = Math.Min(h - 1, Math.Max(6, (int)(h * 0.42f)));
                    path.AddLine(0, 0, w, 0);
                    path.AddLine(w, 0, w, h - r);
                    path.AddArc(w - r * 2, h - r * 2, r * 2, r * 2, 0, 90);
                    path.AddArc(0, h - r * 2, r * 2, r * 2, 90, 90);
                    path.AddLine(0, h - r, 0, 0);
                }
                else
                {
                    int r = Math.Min(22, h / 2);   // 常驻胶囊为 h/2，展开面板固定 22px 圆角
                    int d = r * 2;
                    path.AddArc(0, 0, d, d, 180, 90);
                    path.AddArc(w - d, 0, d, d, 270, 90);
                    path.AddArc(w - d, h - d, d, d, 0, 90);
                    path.AddArc(0, h - d, d, d, 90, 90);
                }
                path.CloseFigure();
                using (var region = new Region(path))
                {
                    IntPtr hr = region.GetHrgn(g);
                    if (SetWindowRgn(hwnd, hr, redraw) == 0) DeleteObject(hr);
                }
            }
        }

        internal static void ApplyAcrylic(IntPtr hwnd, uint tint, int state)
        {
            var accent = new ACCENTPOLICY
            {
                AccentState = state,
                AccentFlags = 2,
                GradientColor = unchecked((int)tint),
                AnimationId = 0
            };
            int size = Marshal.SizeOf<ACCENTPOLICY>();
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WINCOMPATTRDATA { Attribute = WCA_ACCENT_POLICY, Data = ptr, SizeOfData = size };
                SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }

        internal static void DisableAcrylic(IntPtr hwnd)
        {
            var accent = new ACCENTPOLICY { AccentState = ACCENT_DISABLED };
            int size = Marshal.SizeOf<ACCENTPOLICY>();
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WINCOMPATTRDATA { Attribute = WCA_ACCENT_POLICY, Data = ptr, SizeOfData = size };
                SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }

        internal static int DwmAttr(IntPtr hwnd, int attr, int value)
        {
            try { return DwmSetWindowAttribute(hwnd, attr, ref value, sizeof(int)); }
            catch { return -1; }
        }
    }
}
