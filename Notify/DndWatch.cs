// File: Notify/DndWatch.cs
// Namespace: LDD
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Timer = System.Threading.Timer;

namespace LDD
{
    /// <summary>
    /// ui205：Windows「专注 / 勿扰」状态探测（只读，不改系统设置）。
    ///
    /// 两条通道：
    ///  1) Windows.UI.Shell.FocusSessionManager.IsFocusActive（Win11 专注会话）；
    ///  2) SHQueryUserNotificationState：QUNS_QUIET_TIME(6) / QUNS_PRESENTATION_MODE(4)，
    ///     覆盖专注助手/免打扰/演示模式。
    /// 任一为真即视为系统免打扰生效。WinRT 类型用反射访问，避免不同 SDK 版本投影差异
    /// 影响编译；调用失败只降级为“该通道不可用”，不影响手动“仅胶囊”开关。
    /// </summary>
    internal static class DndWatch
    {
        public static event Action<bool> Changed;

        private static volatile bool _active;
        private static volatile string _source = "off";
        private static Timer _timer;
        private static int _busy;
        private static long _lastLogAt;
        private static string _focusNote = "not-probed";

        public static bool IsActive => _active;
        public static string Source => _source;

        public static void Start()
        {
            lock (typeof(DndWatch))
            {
                if (_timer != null) return;
                _timer = new Timer(Tick, null, 600, 1200);
            }
        }

        public static void Stop()
        {
            Timer t;
            lock (typeof(DndWatch)) { t = _timer; _timer = null; }
            try { t?.Dispose(); } catch { }
        }

        private static void Tick(object _)
        {
            if (Interlocked.Exchange(ref _busy, 1) != 0) return;
            try { Refresh(); }
            catch { }
            finally { Interlocked.Exchange(ref _busy, 0); }
        }

        /// <summary>立即重读一次（IPC `dnd-state` 与设置页打开时调用）。</summary>
        internal static void Refresh()
        {
            bool focus = ReadFocusActive();
            bool quiet = ReadShellQuiet();
            bool cloud = ReadCloudDnd();
            bool active = focus || quiet || cloud;
            string src = cloud ? "cloudstore" : (quiet ? "quiet" : (focus ? "focus" : "off"));
            bool changed = active != _active || src != _source;
            _active = active;
            _source = src;
            if (!changed) return;
            Log.I("DndWatch: system DND " + (active ? "ON (" + src + ")" : "off"));
            try { Changed?.Invoke(active); } catch (Exception ex) { Log.W("DndWatch 事件异常：" + ex.Message); }
        }

        private static bool ReadFocusActive()
        {
            try
            {
                Type t = null;
                try { t = Type.GetType("Windows.UI.Shell.FocusSessionManager, Microsoft.Windows.SDK.NET", false); } catch { }
                if (t == null)
                {
                    var asms = AppDomain.CurrentDomain.GetAssemblies();
                    for (int i = 0; i < asms.Length && t == null; i++)
                    {
                        try
                        {
                            if (asms[i].GetName().Name.IndexOf("SDK.NET", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            t = asms[i].GetType("Windows.UI.Shell.FocusSessionManager", false);
                        }
                        catch { }
                    }
                }
                if (t == null) { _focusNote = "type-missing"; return false; }
                var p = t.GetProperty("IsFocusActive", BindingFlags.Public | BindingFlags.Static);
                if (p == null) { _focusNote = "prop-missing"; return false; }
                object v = p.GetValue(null, null);
                _focusNote = "ok";
                return v is bool && (bool)v;
            }
            catch (Exception ex)
            {
                _focusNote = ex.GetBaseException().Message;
                return false;
            }
        }

        private static bool ReadShellQuiet()
        {
            try
            {
                int st;
                int hr = SHQueryUserNotificationState(out st);
                if (hr != 0) return false;
                // 4 = QUNS_PRESENTATION_MODE（演示/勿扰），6 = QUNS_QUIET_TIME（免打扰时段）。
                return st == 4 || st == 6;
            }
            catch { return false; }
        }

        /// <summary>
        /// Win11 手动“勿扰”切换会写入 CloudStore（当前激活的 QuietHoursProfile = PriorityOnly / AlarmsOnly）。
        /// 这里只读 HKCU 的 CloudStore 当前值，扫描 donotdisturb 相关键的二进制 Data 中是否出现
        /// UTF-16 的 "PriorityOnly"/"AlarmsOnly"；不写注册表、不重启服务、不改通知状态。
        /// 读到即视为免打扰开启；读不到就交由 shell 静默状态和 LDD 自有开关兜底。
        /// </summary>
        private static bool ReadCloudDnd()
        {
            try
            {
                const string root = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current";
                using (var key = Registry.CurrentUser.OpenSubKey(root, false))
                {
                    if (key == null) return false;
                    string[] subs = key.GetSubKeyNames();
                    for (int i = 0; i < subs.Length; i++)
                    {
                        string n = subs[i] ?? "";
                        if (n.IndexOf("donotdisturb", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        using (var sub = key.OpenSubKey(n, false))
                        {
                            if (sub != null && CloudKeySaysDnd(sub, 0)) return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool CloudKeySaysDnd(RegistryKey k, int depth)
        {
            if (k == null || depth > 4) return false;
            try
            {
                foreach (string vn in k.GetValueNames())
                {
                    if (k.GetValueKind(vn) != RegistryValueKind.Binary) continue;
                    var data = k.GetValue(vn) as byte[];
                    if (data == null || data.Length < 8) continue;
                    if (ContainsUtf16(data, "PriorityOnly") || ContainsUtf16(data, "AlarmsOnly")) return true;
                }
                foreach (string sn in k.GetSubKeyNames())
                {
                    using (var c = k.OpenSubKey(sn, false))
                        if (CloudKeySaysDnd(c, depth + 1)) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool ContainsUtf16(byte[] data, string ascii)
        {
            if (data == null || string.IsNullOrEmpty(ascii)) return false;
            int need = ascii.Length * 2;
            for (int i = 0; i + need <= data.Length; i++)
            {
                bool ok = true;
                for (int j = 0; j < ascii.Length; j++)
                {
                    if (data[i + j * 2] != (byte)ascii[j] || data[i + j * 2 + 1] != 0) { ok = false; break; }
                }
                if (ok) return true;
            }
            return false;
        }

        internal static string StatusText()
        {
            Refresh();
            return "systemDnd=" + (_active ? "on" : "off") + " | source=" + _source +
                   " | focusSession=" + _focusNote + " | cloudDnd=" + (ReadCloudDnd() ? "on" : "off") +
                   " | lddCompactOnly=" + (CFG.C.CompactOnly ? "on" : "off") +
                   " | followDnd=" + (CFG.C.CompactFollowDnd ? "on" : "off");
        }

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int pquns);
    }
}