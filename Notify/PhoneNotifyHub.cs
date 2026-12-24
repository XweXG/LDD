// File: Notify/PhoneNotifyHub.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace LDD
{
    // 读取 Windows 通知中心里的“手机互联”通知。
    // Windows 手机连接（YourPhone/PhoneExperienceHost）和部分厂商跨屏互联会把
    // 手机通知做成标准 Toast；窗口 OCR 只能抓到“正在屏幕上显示”的那一条，
    // 这里直接从 UserNotificationListener 取，手机不在前台/Toast 已被收走也不会漏。
    internal static class PhoneNotifyHub
    {
        private static UserNotificationListener _listener;
        private static System.Threading.Timer _poll;
        private static System.Threading.Timer _procPoll;
        private static bool _running;
        private static long _lastPoll;
        private static readonly HashSet<uint> _seen = new HashSet<uint>();
        private static readonly object _gate = new object();
        private static readonly HashSet<int> _phonePids = new HashSet<int>();
        private static readonly Dictionary<int, string> _procTitles = new Dictionary<int, string>();
        private static readonly Dictionary<string, long> _procNoticeAt = new Dictionary<string, long>();
        private static string _lastBridge = "";
        // ui189：手机连接状态机。只认「可见桥接窗口里的已连接/未连接文本」或真实手机通知，
        // 后台进程出现不再当成手机已接入（PhoneExperienceHost 是 UWP 后台宿主，没配对也会常驻/重启）。
        private static readonly Dictionary<string, bool> _bridgeConn = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, long> _bridgeLastScan = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private static int _lastTotal = -1;
        private static int _lastPhoneCount;
        private static long _lastPhoneNotifyTick;
        private static string _lastPhoneNotifySummary = "";

        private delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
        private static extern int NativeGetWindowText(IntPtr hWnd, StringBuilder sb, int nMaxCount);

        private static readonly Dictionary<string, string> PhoneProcesses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "PhoneExperienceHost", "Windows" },
            { "YourPhone", "Windows" },
            { "PhoneLink", "Windows" },
            { "PCConnect", "OPPO" },
            { "OplusPCConnect", "OPPO" },
            { "OppoPCConnect", "OPPO" },
            { "OppoConnect", "OPPO" },
            { "OppoConnectService", "OPPO" },
            { "OplusDeviceCenter", "OPPO" },
            { "OplusService", "OPPO" },
            { "ColorOSConnect", "OPPO" },
            { "OPPO PC Connect", "OPPO" },
            { "OPPO PC Manager", "OPPO" },
            { "MiSmartShare", "小米" },
            { "XiaomiPCManager", "小米" },
            { "XiaomiShare", "小米" },
            { "MiShare", "小米" },
            { "MiConnect", "小米" },
            { "MiPCManager", "小米" },
            { "MIUI+", "小米" },
            { "HuaweiPCManager", "华为" },
            { "HwPCManager", "华为" },
            { "HwMultiScreen", "华为" },
            { "HuaweiShare", "华为" },
            { "PCManagerService", "华为" },
            { "MultiScreenCollaboration", "华为" },
            { "vivoPCManager", "vivo" },
            { "vivoPCService", "vivo" },
            { "vivoScreen", "vivo" },
            { "vivoEasyShare", "vivo" },
            { "EasyShare", "vivo" },
            { "vivoConnect", "vivo" },
            { "SamsungFlow", "三星" },
            { "SamsungFlowService", "三星" },
            { "FlowService", "三星" },
            { "HonorShare", "荣耀" },
            { "HonorShareService", "荣耀" },
            { "HonorPCManager", "荣耀" },
            { "HonorConnect", "荣耀" }
        };

        public static void Start()
        {
            Mods.Register("phonelink", "手机互联通知");
            if (!CFG.C.NotifyOn)
            {
                Mods.Set("phonelink", MState.Disabled, "通知总开关已关闭");
                return;
            }

            try
            {
                var listener = UserNotificationListener.Current;
                var access = listener.RequestAccessAsync().AsTask().GetAwaiter().GetResult();
                if (access != UserNotificationListenerAccessStatus.Allowed)
                {
                    Mods.Set("phonelink", MState.Disabled, "系统未授权读取通知：" + access);
                    Log.W("手机互联通知未授权：" + access);
                    return;
                }

                _listener = listener;
                var existing = listener.GetNotificationsAsync(NotificationKinds.Toast)
                    .AsTask().GetAwaiter().GetResult();
                int phoneCount = 0;
                foreach (var n in existing)
                {
                    lock (_gate) _seen.Add(n.Id);
                    if (IsBridgeNotification(n)) phoneCount++;
                }

                _running = true;
                _poll = new System.Threading.Timer(_ => Poll(), null, 350, 500);
                MarkPhoneProcesses();
                _procPoll = new System.Threading.Timer(_ => PollProcesses(), null, 1500, 2000);
                Mods.Set("phonelink", MState.Ready);
                Log.I("手机互联通知已启动：已有 " + phoneCount + "/" + (existing?.Count ?? 0) + " 条手机通知");
            }
            catch (Exception ex)
            {
                Mods.Set("phonelink", MState.Disabled, "读取通知中心失败：" + ex.Message);
                Log.W("手机互联通知启动失败：" + ex.Message);
            }
        }

        public static void Stop()
        {
            _running = false;
            try { _poll?.Dispose(); } catch { }
            _poll = null;
            try { _procPoll?.Dispose(); } catch { }
            _procPoll = null;
            _listener = null;
        }

        internal static bool IsReady => _running;

        // 供 IPC 验证：把当前通知中心里最新一条手机互联通知重新推到岛上。
        public static bool ReplayLatest()
        {
            try
            {
                var l = _listener ?? UserNotificationListener.Current;
                var list = l.GetNotificationsAsync(NotificationKinds.Toast).AsTask().GetAwaiter().GetResult();
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (!IsBridgeNotification(list[i])) continue;
                    var item = Build(list[i]);
                    if (item != null)
                    {
                        NotifyHub.PublishExternal(item, false);
                        return true;
                    }
                }
            }
            catch (Exception ex) { Log.W("回放手机通知失败：" + ex.Message); }
            return false;
        }

        private static void Poll()
        {
            if (!_running) return;
            long now = Environment.TickCount64;
            if (now - _lastPoll < 250) return;
            _lastPoll = now;
            try
            {
                var l = _listener;
                if (l == null) return;
                var list = l.GetNotificationsAsync(NotificationKinds.Toast).AsTask().GetAwaiter().GetResult();
                if (list == null) return;
                int phoneNow = 0;
                for (int i = 0; i < list.Count; i++)
                    if (list[i] != null && IsBridgeNotification(list[i])) phoneNow++;
                _lastTotal = list.Count;
                _lastPhoneCount = phoneNow;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var n = list[i];
                    if (n == null) continue;
                    bool unseen;
                    lock (_gate) unseen = _seen.Add(n.Id);
                    if (!unseen) continue;
                    if (!IsBridgeNotification(n)) continue;
                    var item = Build(n);
                    if (item == null) continue;
                    _lastPhoneNotifyTick = Environment.TickCount64;
                    _lastPhoneNotifySummary = (item.Title ?? "") + ((item.Body ?? "").Length > 0 ? " / " + item.Body : "");
                    if (_lastPhoneNotifySummary.Length > 80) _lastPhoneNotifySummary = _lastPhoneNotifySummary.Substring(0, 80);
                    // 通知 ID 本身已保证只处理一次；不再按文本 30 秒去重，避免同一联系人连发两条相同内容被吞。
                    NotifyHub.PublishExternal(item, false);
                }
                lock (_gate)
                {
                    if (_seen.Count > 512)
                    {
                        // 通知中心只会保留最近几十条，ID 集合不需要无限增长。
                        var keep = new HashSet<uint>();
                        foreach (var n in list) if (n != null) keep.Add(n.Id);
                        _seen.IntersectWith(keep);
                    }
                }
            }
            catch (Exception ex)
            {
                // 轮询失败不关掉模块，下一次继续；权限被系统临时收回时也不会刷屏。
                if (Environment.TickCount64 - _lastPoll > 5000)
                    Log.W("手机互联通知轮询失败：" + ex.Message);
            }
        }

        private static void MarkPhoneProcesses()
        {
            try
            {
                lock (_gate)
                {
                    _phonePids.Clear();
                    _procTitles.Clear();
                    foreach (var p in Process.GetProcesses())
                    {
                        try
                        {
                            if (PhoneProcesses.ContainsKey(p.ProcessName))
                            {
                                _phonePids.Add(p.Id);
                                _procTitles[p.Id] = p.MainWindowTitle ?? "";
                            }
                        }
                        catch { }
                        finally { try { p.Dispose(); } catch { } }
                    }
                }
            }
            catch { }
        }

        private static void PollProcesses()
        {
            if (!_running) return;
            try
            {
                var alive = new HashSet<int>();
                var aliveKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        string name = p.ProcessName;
                        string brand;
                        if (!PhoneProcesses.TryGetValue(name, out brand)) continue;
                        alive.Add(p.Id);
                        bool isNew;
                        lock (_gate) isNew = _phonePids.Add(p.Id);
                        if (isNew)
                        {
                            lock (_gate) _procTitles[p.Id] = "";
                            Log.I("手机互联桥接进程在线：" + name + " / " + brand + "（后台宿主，不直接当作已连接）");
                        }
                        string key = brand + "|" + name.ToLowerInvariant() + "|" + p.Id;
                        aliveKeys.Add(key);
                        long now = Environment.TickCount64;
                        long lastScan;
                        lock (_gate) _bridgeLastScan.TryGetValue(key, out lastScan);
                        if (now - lastScan < 1500) continue;
                        lock (_gate) _bridgeLastScan[key] = now;

                        bool connected, determined;
                        string ev;
                        ProbeBridgeWindow(p.Id, out connected, out determined, out ev);
                        if (!determined) continue;
                        string app = brand == "Windows" ? "手机连接" : brand + " 互联";
                        // ui196：桥接窗口多信号统一上报到 DeviceHub（连接防抖 1s、全部信号消失 6s 才断开），
                        // 旧的 PhoneConnect 通知卡不再单独发，避免与设备连接中心重复弹卡；手机消息通知通道保持不变。
                        DeviceHub.ReportPhoneBridge(key, brand, connected, ev, app);
                        bool had, old;
                        lock (_gate)
                        {
                            had = _bridgeConn.TryGetValue(key, out old);
                            _bridgeConn[key] = connected;
                        }
                        if (connected && (!had || !old))
                            Log.I("手机互联状态：已连接（" + name + " · " + ev + "，已上报 DeviceHub）");
                        else if (!connected && had && old)
                            Log.I("手机互联状态：已断开（" + name + " · " + ev + "，已上报 DeviceHub）");
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
                lock (_gate)
                {
                    // 进程退出后移除 PID，下一次重新启动可以再次探测。
                    _phonePids.IntersectWith(alive);
                    if (_procTitles.Count > alive.Count)
                    {
                        var dead = new List<int>();
                        foreach (int id in _procTitles.Keys)
                            if (!alive.Contains(id)) dead.Add(id);
                        foreach (int id in dead) _procTitles.Remove(id);
                    }
                    if (_bridgeLastScan.Count > aliveKeys.Count)
                    {
                        var stale = new List<string>();
                        foreach (string k in _bridgeLastScan.Keys)
                            if (!aliveKeys.Contains(k)) stale.Add(k);
                        foreach (string k in stale) { _bridgeLastScan.Remove(k); _bridgeConn.Remove(k); }
                    }
                }
            }
            catch { }
        }

        // 只在桥接软件有可见窗口时读取连接状态文本（只读 UIA，最多 80 个节点，700ms 超时）。
        // 后台宿主 PhoneExperienceHost 没有窗口 → 状态未知 → 不发任何卡片。
        private static void ProbeBridgeWindow(int pid, out bool connected, out bool determined, out string evidence)
        {
            connected = false; determined = false; evidence = "";
            bool pos = false, neg = false;
            string posLine = "", negLine = "";
            try
            {
                Nat.EnumWindows((h, l) =>
                {
                    try
                    {
                        Nat.GetWindowThreadProcessId(h, out uint wpid);
                        if (wpid != (uint)pid) return true;
                        if (!Nat.IsWindowVisible(h)) return true;
                        Nat.GetWindowRect(h, out var rc);
                        if (rc.Width < 120 || rc.Height < 80) return true;
                        foreach (string raw in CollectBridgeLines(h))
                        {
                            string s = (raw ?? "").Trim();
                            if (s.Length < 2 || s.Length > 48) continue;
                            if (IsDisconnectedText(s)) { if (!neg) { neg = true; negLine = s; } }
                            else if (IsConnectionNotice(s)) { if (!pos) { pos = true; posLine = s; } }
                        }
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            if (pos) { connected = true; determined = true; evidence = posLine; }
            else if (neg) { connected = false; determined = true; evidence = negLine; }
        }

        private static bool IsDisconnectedText(string text)
        {
            string s = (text ?? "").ToLowerInvariant();
            return s.Contains("未连接") || s.Contains("已断开") || s.Contains("断开连接") || s.Contains("连接断开")
                || s.Contains("连接中") || s.Contains("正在连接") || s.Contains("连接失败") || s.Contains("无法连接")
                || s.Contains("重连") || s.Contains("not connected") || s.Contains("disconnected")
                || s.Contains("connecting") || s.Contains("reconnecting") || s.Contains("offline")
                || s.Contains("connection failed") || s.Contains("unable to connect");
        }

        private static List<string> CollectBridgeLines(IntPtr hwnd)
        {
            var lines = new List<string>();
            try
            {
                EnumChildWindows(hwnd, (c, l) =>
                {
                    try
                    {
                        var sb = new StringBuilder(128);
                        NativeGetWindowText(c, sb, sb.Capacity);
                        string s = sb.ToString().Trim();
                        if (s.Length >= 2) lines.Add(s);
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            try
            {
                var task = System.Threading.Tasks.Task.Run(() =>
                {
                    var u = new List<string>();
                    try
                    {
                        var root = AutomationElement.FromHandle(hwnd);
                        if (root == null) return u;
                        var cond = new OrCondition(
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                        var found = root.FindAll(TreeScope.Subtree, cond);
                        int n = Math.Min(found.Count, 80);
                        for (int i = 0; i < n; i++)
                        {
                            try
                            {
                                string name = found[i].Current.Name;
                                if (!string.IsNullOrWhiteSpace(name)) u.Add(name);
                            }
                            catch { }
                        }
                    }
                    catch { }
                    return u;
                });
                if (task.Wait(700)) lines.AddRange(task.Result);
            }
            catch { }
            return lines;
        }

        private static NotifyItem Build(UserNotification n)
        {
            try
            {
                var app = n.AppInfo;
                string appName = app?.DisplayInfo?.DisplayName ?? "";
                string aumid = app?.AppUserModelId ?? "";
                if (!IsBridgeName(appName, aumid)) return null;

                string title = "", body = "";
                try
                {
                    var visual = n.Notification?.Visual;
                    var bindings = new List<NotificationBinding>();
                    try
                    {
                        var tb = visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
                        if (tb != null) bindings.Add(tb);
                    }
                    catch { }
                    if (bindings.Count == 0)
                    {
                        try
                        {
                            var all = visual?.Bindings;
                            if (all != null) bindings.AddRange(all);
                        }
                        catch { }
                    }
                    var parts = new List<string>();
                    foreach (var binding in bindings)
                    {
                        try
                        {
                            var texts = binding?.GetTextElements();
                            if (texts == null) continue;
                            for (int i = 0; i < texts.Count; i++)
                            {
                                string s = texts[i]?.Text;
                                if (!string.IsNullOrWhiteSpace(s)) parts.Add(s.Trim());
                            }
                        }
                        catch { }
                        if (parts.Count > 0) break;
                    }
                    if (parts.Count > 0) title = parts[0];
                    if (parts.Count > 1) body = string.Join(" ", parts.GetRange(1, parts.Count - 1));
                }
                catch { }

                _lastBridge = appName;
                string displayApp = FriendlyBridge(appName, aumid);
                if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(body)) return null;
                if (title.Length > 48) title = title.Substring(0, 48);
                if (body.Length > 220) body = body.Substring(0, 220);

                bool connect = IsConnectionNotice(title + " " + body);
                if (connect)
                {
                    Log.I("手机互联连接通知：" + displayApp + " / " + title);
                    if (string.IsNullOrWhiteSpace(title)) title = "手机已连接";
                }
                return new NotifyItem
                {
                    App = displayApp,
                    Title = title,
                    Body = body,
                    Hwnd = IntPtr.Zero,
                    Time = n.CreationTime.LocalDateTime,
                    Key = "phonelink:" + n.Id,
                    Phone = true,
                    PhoneConnect = connect,
                    Brand = BrandName(appName, aumid, displayApp)
                };
            }
            catch (Exception ex)
            {
                Log.W("解析手机互联通知失败：" + ex.Message);
                return null;
            }
        }

        private static bool IsBridgeNotification(UserNotification n)
        {
            try
            {
                var app = n?.AppInfo;
                return IsBridgeName(app?.DisplayInfo?.DisplayName ?? "", app?.AppUserModelId ?? "");
            }
            catch { return false; }
        }

        // ui189 诊断：phone-state 看监听状态 / 通知中心计数 / 桥接进程连接态；phone-scan 现查通知与可见窗口。
        public static string StateText()
        {
            try
            {
                var sb = new StringBuilder("phone: ");
                sb.Append(_running ? "on" : "off");
                sb.Append(" | listener=").Append(_listener != null ? "ready" : "none");
                sb.Append(" | notif total=").Append(_lastTotal < 0 ? "?" : _lastTotal.ToString());
                sb.Append(" phone=").Append(_lastPhoneCount);
                var procs = new List<string>();
                try
                {
                    foreach (var p in Process.GetProcesses())
                    {
                        try
                        {
                            string brand;
                            if (!PhoneProcesses.TryGetValue(p.ProcessName, out brand)) continue;
                            string key = brand + "|" + p.ProcessName.ToLowerInvariant() + "|" + p.Id;
                            bool c = false, known;
                            lock (_gate) known = _bridgeConn.TryGetValue(key, out c);
                            procs.Add(p.ProcessName + "(" + p.Id + ")=" + (known ? (c ? "connected" : "disconnected") : "unknown"));
                        }
                        catch { }
                        finally { try { p.Dispose(); } catch { } }
                    }
                }
                catch { }
                sb.Append(" | bridges=").Append(procs.Count == 0 ? "-" : string.Join(",", procs.ToArray()));
                sb.Append(" | lastPhone=").Append(string.IsNullOrEmpty(_lastPhoneNotifySummary) ? "-" : _lastPhoneNotifySummary);
                return sb.ToString();
            }
            catch (Exception ex) { return "phone: err " + ex.Message; }
        }

        public static string ScanText()
        {
            try
            {
                var l = _listener ?? UserNotificationListener.Current;
                var list = l.GetNotificationsAsync(NotificationKinds.Toast).AsTask().GetAwaiter().GetResult();
                int total = list?.Count ?? 0;
                var items = new List<string>();
                for (int i = total - 1; i >= 0; i--)
                {
                    var n = list[i];
                    if (n == null || !IsBridgeNotification(n)) continue;
                    if (items.Count >= 3) break;
                    var it = Build(n);
                    if (it == null) continue;
                    string line = (it.App ?? "") + ": " + (it.Title ?? "") + ((it.Body ?? "").Length > 0 ? " / " + it.Body : "");
                    if (line.Length > 80) line = line.Substring(0, 80);
                    items.Add(line.Replace("\r", " ").Replace("\n", " "));
                }
                var wins = new List<string>();
                try
                {
                    foreach (var p in Process.GetProcesses())
                    {
                        try
                        {
                            if (!PhoneProcesses.ContainsKey(p.ProcessName)) continue;
                            bool connected, determined;
                            string ev;
                            ProbeBridgeWindow(p.Id, out connected, out determined, out ev);
                            wins.Add(p.ProcessName + "(" + p.Id + ")=" + (determined ? (connected ? "connected(" + ev + ")" : "disconnected(" + ev + ")") : "no-window-or-unknown"));
                        }
                        catch { }
                        finally { try { p.Dispose(); } catch { } }
                    }
                }
                catch { }
                return "phone-scan: total=" + total + " phone=" + items.Count
                    + " | bridgeNotifs=" + (items.Count == 0 ? "-" : string.Join(" ; ", items.ToArray()))
                    + " | windows=" + (wins.Count == 0 ? "-" : string.Join(",", wins.ToArray()));
            }
            catch (Exception ex) { return "phone-scan: err " + ex.Message; }
        }

        internal static bool IsBridgeName(string appName, string aumid)
        {
            string s = ((appName ?? "") + "|" + (aumid ?? "")).ToLowerInvariant();
            if (s.Contains("yourphone") || s.Contains("your phone") || s.Contains("手机连接") || s.Contains("phone link") || s.Contains("phonelink")) return true;
            if (s.Contains("phoneexperiencehost") || s.Contains("crossdevice") || s.Contains("跨设备") || s.Contains("连接至 windows")) return true;
            if (s.Contains("跨屏") || s.Contains("多屏协同") || s.Contains("妙享") || s.Contains("miui+") || s.Contains("小米电脑助手") || s.Contains("华为电脑管家") || s.Contains("华为分享")) return true;
            if (s.Contains("easyshare") || s.Contains("easy share") || s.Contains("samsung flow") || s.Contains("sflow")) return true;
            if ((s.Contains("oppo") || s.Contains("oplus") || s.Contains("coloros") || s.Contains("oneplus") || s.Contains("realme")) && (s.Contains("connect") || s.Contains("link") || s.Contains("cross") || s.Contains("互联") || s.Contains("跨屏"))) return true;
            if (s.Contains("vivo") && (s.Contains("connect") || s.Contains("share") || s.Contains("pc") || s.Contains("互联") || s.Contains("互传"))) return true;
            if (s.Contains("huawei") && (s.Contains("pcmanager") || s.Contains("multi") || s.Contains("share") || s.Contains("电脑管家") || s.Contains("多屏"))) return true;
            if (s.Contains("honor") && (s.Contains("share") || s.Contains("connect") || s.Contains("pc"))) return true;
            if (s.Contains("xiaomi") && (s.Contains("share") || s.Contains("connect") || s.Contains("pc"))) return true;
            if (s.Contains("连接至windows") || s.Contains("link to windows")) return true;
            return false;
        }

        internal static bool IsBridgeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string s = text.ToLowerInvariant();
            return s.Contains("手机连接") || s.Contains("phone link") || s.Contains("your phone");
        }

        internal static string FriendlyBridge(string appName, string aumid)
        {
            string s = ((appName ?? "") + "|" + (aumid ?? "")).ToLowerInvariant();
            if (s.Contains("oppo") || s.Contains("oplus") || s.Contains("coloros") || s.Contains("oneplus") || s.Contains("realme")) return "OPPO 互联";
            if (s.Contains("phoneexperiencehost") || s.Contains("yourphone") || s.Contains("手机连接") || s.Contains("phone link") || s.Contains("phonelink") || s.Contains("crossdevice")) return "手机连接";
            if (s.Contains("huawei") || s.Contains("多屏协同") || s.Contains("华为电脑管家")) return "华为多屏协同";
            if (s.Contains("honor") || s.Contains("荣耀")) return "荣耀互联";
            if (s.Contains("miui") || s.Contains("xiaomi") || s.Contains("小米") || s.Contains("妙享")) return "小米妙享";
            if (s.Contains("vivo")) return "vivo 互联";
            if (s.Contains("samsung") || s.Contains("三星")) return "Samsung Flow";
            if (s.Contains("yourphone") || s.Contains("手机连接") || s.Contains("phone link") || s.Contains("phonelink") || s.Contains("crossdevice") || s.Contains("cross device")) return "手机连接";
            if (s.Contains("跨屏")) return "跨屏互联";
            if (!string.IsNullOrWhiteSpace(appName)) return appName;
            return "手机互联";
        }

        private static string BrandName(string appName, string aumid, string display)
        {
            string s = ((appName ?? "") + "|" + (aumid ?? "") + "|" + (display ?? "")).ToLowerInvariant();
            if (s.Contains("oppo") || s.Contains("oplus") || s.Contains("coloros") || s.Contains("oneplus") || s.Contains("realme")) return "OPPO";
            if (s.Contains("huawei") || s.Contains("多屏协同") || s.Contains("华为电脑管家")) return "华为";
            if (s.Contains("honor") || s.Contains("荣耀")) return "荣耀";
            if (s.Contains("miui") || s.Contains("xiaomi") || s.Contains("小米") || s.Contains("妙享")) return "小米";
            if (s.Contains("vivo")) return "vivo";
            if (s.Contains("samsung") || s.Contains("三星")) return "三星";
            if (s.Contains("yourphone") || s.Contains("手机连接") || s.Contains("phone link") || s.Contains("phonelink") || s.Contains("crossdevice") || s.Contains("cross device")) return "Windows";
            return display ?? "手机";
        }

        // 只认明确的“已连接/连接成功/配对成功”，并排除断开、超时、失败。
        // 手机厂商 toast 的文案差异很大，宁可漏报也不要把“连接失败”弹成握手卡。
        internal static bool IsConnectionNotice(string text)
        {
            string s = (text ?? "").ToLowerInvariant();
            if (s.Contains("断开") || s.Contains("已断开") || s.Contains("disconnect") || s.Contains("offline")
                || s.Contains("失败") || s.Contains("超时") || s.Contains("无法连接")
                || s.Contains("未连接") || s.Contains("连接中") || s.Contains("正在连接") || s.Contains("重连")
                || s.Contains("not connected") || s.Contains("connecting") || s.Contains("reconnecting")) return false;
            return s.Contains("已连接") || s.Contains("连接成功") || s.Contains("连接上") || s.Contains("连接正常") || s.Contains("连接稳定")
                || s.Contains("配对成功") || s.Contains("已配对") || s.Contains("连接就绪") || s.Contains("connected")
                || s.Contains("connection established") || s.Contains("link established")
                || s.Contains("ready to connect") || s.Contains("phone linked") || s.Contains("paired");
        }
    }
}
