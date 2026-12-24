// File: Notify/DeviceHub.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace LDD
{
    /// <summary>
    /// ui196：全设备连接中心。
    /// 数据源：PnP 当前存在设备（USB/HID/Bluetooth/USBPRINT/WPD，经 CfgMgr32 + 注册表元数据缓存）、
    /// 网络打印机（winspool）、手机互联桥接窗口探针（PhoneNotifyHub 主动上报多信号）、BLE 电量（GATT 0x180F/0x2A19，3s 超时静默）。
    /// 状态机：启动 1.5s 静默建基线；多源按稳定键（ContainerId 优先）合并；连接防抖 250ms、断开防抖 1.8s（手机全部信号消失 6s）；
    /// 同一批 >3 台聚合为一张卡；单线程轮询消费；每个来源独立 try/catch 熔断，不拖垮主程序。
    /// 通知默认全部类别开启（Cfg.DeviceNotify* = true），具体开关与全屏抑制可在设置页「设备连接」调整。
    /// </summary>
    internal static class DeviceHub
    {
        // ui199：轮询 900→450ms。U 盘等热插拔从插入到弹卡的延迟由 1.5~1.8s 压到 ~0.7~1.0s。
        private const int PollMs = 450;
        private const int BaselineDelayMs = 1500;
        private const long ConnectDebounceMs = 250;
        private const long DisconnectDebounceMs = 1800;
        private const long PhoneDisconnectMs = 6000;
        private const long PhoneBridgeFreshMs = 12000;

        private sealed class LiveDev
        {
            public string Key = "";
            public string Name = "";
            public string Category = "other";
            public string Glyph = "generic";
            public string Transport = "";
            public string Detail = "";
            public string Action = "";
            public bool Connected = true;
            public int Battery = -1;
            // ui199：虚拟注入设备：Immediate=不等连接防抖（注入即弹），Low=低电态。
            public bool Virtual;
            public bool Immediate;
            public bool Low;
            public string AddressHex = "";
            public string RawId = "";
        }

        private sealed class KnownDev
        {
            public LiveDev Info;
            public long FirstSeenMono;
            public long LastSeenMono;
            public bool Connected;
            public bool ConnectAnnounced;
            public int LastBattery = -1;
            public long LastLowMono;
            public bool VirtualLowSent;
        }

        // ui199：虚拟注入设备表。外部桥/脚本通过 device-inject 注入，不碰真实 Known；
        // 每次枚举把在线虚拟设备合并进 LiveDev 列表，和真实设备走同一条状态机/卡片/通知通道。
        private sealed class VirtualRec
        {
            public LiveDev Info;
            public long ExpireMono;      // 0=常驻直到 disconnect / clear
            public bool Low;
            public long LastInjectMono;
        }
        private static readonly Dictionary<string, VirtualRec> VirtualDevs = new Dictionary<string, VirtualRec>(StringComparer.OrdinalIgnoreCase);

        private sealed class PhoneSig
        {
            public string Key = "", Brand = "", Evidence = "", App = "";
            public bool Connected;
            public long LastMono, LastPosMono, PosSince;
        }

        private sealed class Meta
        {
            public string Name = "", Desc = "", ClassName = "", ContainerId = "", Enumerator = "";
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, KnownDev> Known = new Dictionary<string, KnownDev>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Meta> MetaCache = new Dictionary<string, Meta>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> Batteries = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, long> BatteryQueuedAt = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, PhoneSig> PhoneSignals = new Dictionary<string, PhoneSig>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<DeviceItem> Recent = new List<DeviceItem>();
        private static Thread _thread;
        private static volatile bool _running;
        private static ManualResetEventSlim _wake;
        private static bool _baselineDone;
        private static long _startedMono;
        private static string _lastError = "";
        private static int _lastLiveCount;
        private static string _lastScanSummary = "尚未扫描";
        private static int _seq;

        public static bool Running => _running;

        // ---------- 生命周期 ----------
        public static void Start()
        {
            Mods.Register("devices", "设备连接中心");
            if (_running) return;
            _running = true;
            _baselineDone = false;
            _startedMono = Environment.TickCount64;
            _lastError = "";
            lock (Gate) { Known.Clear(); PhoneSignals.Clear(); VirtualDevs.Clear(); Recent.Clear(); _lastLiveCount = 0; }
            _wake = new ManualResetEventSlim(false);
            _thread = new Thread(Loop) { IsBackground = true, Name = "DeviceHub" };
            _thread.Start();
            Mods.Set("devices", MState.Ready, CFG.C.DeviceNotifyOn ? "监听中（启动基线静默）" : "设备通知总开关已关闭");
            Log.I("DeviceHub 已启动：PnP+网络打印机+手机多信号+BLE电量；默认通知类别全开");
        }

        public static void Stop()
        {
            if (!_running) return;
            _running = false;
            try { _wake?.Set(); } catch { }
            try { if (_thread != null && _thread.IsAlive && Thread.CurrentThread != _thread) _thread.Join(800); } catch { }
            _thread = null;
            try { _wake?.Dispose(); } catch { }
            _wake = null;
            Log.I("DeviceHub 已停止");
        }

        private static void Loop()
        {
            try { Thread.Sleep(BaselineDelayMs); } catch { }
            while (_running)
            {
                try
                {
                    PollOnce();
                    Mods.Set("devices", MState.Ready,
                        CFG.C.DeviceNotifyOn ? ("监听中 · 在线 " + _lastLiveCount + " 台" + (_lastError.Length > 0 ? " · " + _lastError : "")) : "设备通知总开关已关闭");
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    Mods.Fault("devices", ex);
                }
                try { _wake?.Wait(PollMs); _wake?.Reset(); } catch { Thread.Sleep(PollMs); }
            }
        }

        // PhoneNotifyHub 多信号上报：每次窗口探针确定的连接态都刷新 LastMono（心跳）。
        // 连接需强信号持续 ≥1s；所有信号消失/连续未连接 ≥6s 才断开。
        public static void ReportPhoneBridge(string key, string brand, bool connected, string evidence, string app)
        {
            if (string.IsNullOrEmpty(key)) key = "bridge";
            long now = Environment.TickCount64;
            lock (Gate)
            {
                PhoneSig s;
                if (!PhoneSignals.TryGetValue(key, out s)) { s = new PhoneSig { Key = key }; PhoneSignals[key] = s; }
                s.Brand = brand ?? "";
                s.Evidence = evidence ?? "";
                s.App = app ?? "";
                bool flipped = s.Connected != connected;
                s.Connected = connected;
                s.LastMono = now;
                if (connected)
                {
                    if (flipped || s.PosSince == 0 || now - s.LastPosMono > 5000) s.PosSince = now;
                    s.LastPosMono = now;
                }
            }
            try { _wake?.Set(); } catch { }
        }

        // ---------- 轮询与状态机 ----------
        private static void PollOnce()
        {
            long now = Environment.TickCount64;
            PurgeExpiredVirtual(now);
            List<LiveDev> live;
            try { live = EnumerateAll(); }
            catch (Exception ex)
            {
                _lastError = "枚举失败: " + ex.Message;
                live = new List<LiveDev>();
            }
            _lastLiveCount = live.Count;

            // 合并手机多信号（PnP WPD/BT + 桥接窗口）
            MergePhone(live, now);

            var liveMap = new Dictionary<string, LiveDev>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < live.Count; i++) liveMap[live[i].Key] = live[i];

            var toEmit = new List<KeyValuePair<string, DeviceItem>>();
            bool baseline = !_baselineDone;

            lock (Gate)
            {
                // 1) 现存/新接入
                foreach (var kv in liveMap)
                {
                    string key = kv.Key;
                    var d = kv.Value;
                    KnownDev k;
                    if (!Known.TryGetValue(key, out k))
                    {
                        // ui199：虚拟注入设备 Immediate=首轮即发连接卡，不等 450ms 后的第二轮。
                        k = new KnownDev { Info = d, FirstSeenMono = d.Immediate ? now - ConnectDebounceMs - 1 : now, LastSeenMono = now, Connected = false };
                        Known[key] = k;
                        if (baseline)
                        {
                            // 启动基线：静默记为在线，不发“已连接”卡
                            k.Connected = true;
                            k.ConnectAnnounced = true;
                        }
                        else if (d.Immediate || now - k.FirstSeenMono >= ConnectDebounceMs)
                        {
                            k.Connected = true;
                            k.ConnectAnnounced = true;
                            toEmit.Add(new KeyValuePair<string, DeviceItem>(key, BuildEvent(d, true, "connect", -1)));
                        }
                        continue;
                    }
                    k.Info = d;
                    k.LastSeenMono = now;
                    if (!k.Connected)
                    {
                        if (d.Immediate || now - k.FirstSeenMono >= ConnectDebounceMs)
                        {
                            k.Connected = true;
                            k.ConnectAnnounced = true;
                            toEmit.Add(new KeyValuePair<string, DeviceItem>(key, BuildEvent(d, true, "connect", -1)));
                        }
                    }
                    else if (d.Virtual)
                    {
                        // ui199：虚拟注入低电——按注入的 Low 标志边沿触发一次，不依赖“电量从高到低”的真实读数历史。
                        if (d.Low && !k.VirtualLowSent)
                        {
                            k.VirtualLowSent = true;
                            k.LastBattery = d.Battery;
                            toEmit.Add(new KeyValuePair<string, DeviceItem>(key, BuildEvent(d, true, "lowbattery", d.Battery)));
                        }
                        else if (!d.Low)
                        {
                            k.VirtualLowSent = false;
                            if (d.Battery >= 0) k.LastBattery = d.Battery;
                        }
                    }
                    else
                    {
                        // 电量：有真实读数才更新，低电量只在跨阈值时提醒
                        if (d.Battery >= 0 && k.LastBattery != d.Battery)
                        {
                            int old = k.LastBattery;
                            k.LastBattery = d.Battery;
                            if (old >= 0 && d.Battery < old - 1)
                            {
                                bool low = d.Battery <= 20 && old > 20;
                                if (low && CFG.C.DeviceBatteryNotify && now - k.LastLowMono > 60000)
                                {
                                    k.LastLowMono = now;
                                    toEmit.Add(new KeyValuePair<string, DeviceItem>(key, BuildEvent(d, true, "lowbattery", d.Battery)));
                                }
                            }
                        }
                    }
                }

                // 2) 消失/断开（手机宽限 6s）
                var gone = new List<string>();
                long pollGap = Math.Max(PollMs + 400, 1100);
                foreach (var kv in Known)
                {
                    var k = kv.Value;
                    if (liveMap.ContainsKey(kv.Key)) continue;
                    long grace = k.Info != null && string.Equals(k.Info.Category, "phone", StringComparison.OrdinalIgnoreCase)
                        ? PhoneDisconnectMs : DisconnectDebounceMs;
                    if (now - k.LastSeenMono < grace) continue;
                    gone.Add(kv.Key);
                }
                foreach (string key in gone)
                {
                    KnownDev k;
                    if (!Known.TryGetValue(key, out k)) continue;
                    Known.Remove(key);
                    if (!baseline && k.Connected && k.ConnectAnnounced && k.Info != null)
                    {
                        toEmit.Add(new KeyValuePair<string, DeviceItem>(key, BuildEvent(k.Info, false, "disconnect", -1)));
                    }
                }
                _baselineDone = true;
            }

            if (toEmit.Count > 0) EmitBatch(toEmit, baseline);
        }

        private static void MergePhone(List<LiveDev> live, long now)
        {
            bool bridgeConn = false;
            string brand = "", evidence = "", app = "";
            lock (Gate)
            {
                var stale = new List<string>();
                foreach (var kv in PhoneSignals)
                {
                    var s = kv.Value;
                    if (now - s.LastMono > PhoneBridgeFreshMs) { stale.Add(kv.Key); continue; }
                    if (s.Connected && now - s.PosSince >= 1000)
                    {
                        bridgeConn = true;
                        brand = s.Brand; evidence = s.Evidence; app = s.App;
                    }
                    else if (!s.Connected && s.LastPosMono > 0 && now - s.LastPosMono < PhoneDisconnectMs)
                    {
                        // 连续“未连接”窗口但未满 6s：仍保持连接状态（防抖）
                        bridgeConn = true;
                        brand = s.Brand; evidence = s.Evidence; app = s.App;
                    }
                }
                foreach (string k in stale) PhoneSignals.Remove(k);
            }

            LiveDev phone = null;
            for (int i = 0; i < live.Count; i++)
                if (string.Equals(live[i].Category, "phone", StringComparison.OrdinalIgnoreCase)) { phone = live[i]; break; }
            if (phone != null)
            {
                // 统一手机键，避免 USB/蓝牙/桥接各弹一张
                phone.Key = "phone:main";
                if (bridgeConn && brand.Length > 0 && (phone.Name.Length == 0 || phone.Name == "手机"))
                    phone.Name = brand + " 手机";
                if (evidence.Length > 0) phone.Detail = evidence;
                return;
            }
            if (bridgeConn)
            {
                string nm = (brand.Length > 0 ? brand + " 手机" : (app.Length > 0 ? app.Replace("互联", "").Replace("连接", "") + " 手机" : "手机"));
                live.Add(new LiveDev
                {
                    Key = "phone:main",
                    Name = nm,
                    Category = "phone",
                    Glyph = "phone",
                    Transport = "跨屏互联",
                    Detail = evidence.Length > 0 ? evidence : "互联通道已建立",
                    Action = "ms-settings:mobile-devices",
                    Connected = true
                });
            }
        }

        private static DeviceItem BuildEvent(LiveDev d, bool connected, string kind, int battery)
        {
            int bat = battery >= 0 ? battery : d.Battery;
            var it = new DeviceItem
            {
                Id = d.Key,
                Name = d.Name,
                Category = d.Category,
                Glyph = d.Glyph,
                Transport = d.Transport,
                Detail = d.Detail,
                Action = d.Action,
                Connected = connected,
                EventKind = kind,
                Battery = bat,
                LowBattery = kind == "lowbattery" || (connected && bat >= 0 && bat <= 20),
                Virtual = d.Virtual,
                Seq = Interlocked.Increment(ref _seq)
            };
            return it;
        }

        private static void EmitBatch(List<KeyValuePair<string, DeviceItem>> evs, bool baseline)
        {
            if (evs.Count == 0) return;
            // 连接事件 >3 台：聚合成一张卡；断开同理。
            var connects = new List<DeviceItem>();
            var others = new List<DeviceItem>();
            foreach (var kv in evs)
            {
                if (kv.Value.EventKind == "connect") connects.Add(kv.Value);
                else others.Add(kv.Value);
            }
            var emit = new List<DeviceItem>();
            if (connects.Count > 3)
            {
                var agg = new DeviceItem
                {
                    Id = "batch:" + Interlocked.Increment(ref _seq),
                    Aggregate = true,
                    Count = connects.Count,
                    Connected = true,
                    EventKind = "connect",
                    Category = "other",
                    Glyph = "hub",
                    Name = connects.Count + " 台设备已连接",
                    Transport = "多设备",
                    Action = "ms-settings:devices",
                    Seq = Interlocked.Increment(ref _seq)
                };
                var seenNames = new HashSet<string>();
                foreach (var c in connects)
                {
                    if (agg.Glyphs.Count < 4) agg.Glyphs.Add(c.Glyph);
                    if (seenNames.Add(c.Name) && agg.Names.Count < 4) agg.Names.Add(c.Name);
                }
                agg.Detail = string.Join(" · ", agg.Names.ToArray());
                emit.Add(agg);
            }
            else emit.AddRange(connects);
            emit.AddRange(others);

            long now = Environment.TickCount64;
            foreach (var e in emit)
            {
                if (baseline) continue;
                if (!ShouldNotify(e)) { Log.I("DeviceHub 类别关闭，跳过通知：" + e.Category + " / " + e.Name); continue; }
                if (CFG.C.DeviceSuppressFullscreen && IsFullscreenForeground())
                {
                    Log.I("DeviceHub 全屏抑制：" + e.Name);
                    continue;
                }
                lock (Gate)
                {
                    Recent.Insert(0, e);
                    if (Recent.Count > 20) Recent.RemoveRange(20, Recent.Count - 20);
                }
                Log.I("DeviceHub " + e.EventKind + "：" + e.Name + " [" + e.Category + "/" + e.Glyph + "]" + (e.Battery >= 0 ? " 电量 " + e.Battery + "%" : "") + (e.Aggregate ? " ×" + e.Count : ""));
                try { Mods.Raise("device", e); } catch (Exception ex) { Log.W("DeviceHub 派发失败：" + ex.Message); }
            }
        }

        private static bool ShouldNotify(DeviceItem e)
        {
            if (!CFG.C.DeviceNotifyOn) return false;
            if (e.EventKind == "lowbattery") return CFG.C.DeviceBatteryNotify;
            switch ((e.Category ?? "other").ToLowerInvariant())
            {
                case "audio": return CFG.C.DeviceNotifyAudio;
                case "phone": return CFG.C.DeviceNotifyPhone;
                case "gamepad": return CFG.C.DeviceNotifyGamepad;
                case "printer": return CFG.C.DeviceNotifyPrinter;
                case "networkprinter": return CFG.C.DeviceNotifyNetworkPrinter;
                case "input": return CFG.C.DeviceNotifyInput;
                case "wearable": return CFG.C.DeviceNotifyWearable;
                case "storage": return CFG.C.DeviceNotifyOther;
                default: return CFG.C.DeviceNotifyOther;
            }
        }

        private static bool IsFullscreenForeground()
        {
            try
            {
                IntPtr fg = Nat.GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;
                uint pid;
                Nat.GetWindowThreadProcessId(fg, out pid);
                if (pid == (uint)Process.GetCurrentProcess().Id) return false;
                Native.RECT wr;
                if (!Native.GetWindowRect(fg, out wr)) return false;
                int w = wr.Right - wr.Left, h = wr.Bottom - wr.Top;
                var scr = System.Windows.Forms.Screen.FromHandle(fg);
                if (scr == null) return false;
                var b = scr.Bounds;
                return w >= b.Width - 4 && h >= b.Height - 4 && wr.Left <= b.Left + 2 && wr.Top <= b.Top + 2;
            }
            catch { return false; }
        }

        // ---------- 枚举聚合 ----------
        private static List<LiveDev> EnumerateAll()
        {
            var map = new Dictionary<string, LiveDev>(StringComparer.OrdinalIgnoreCase);
            try { EnumeratePnp(map); } catch (Exception ex) { _lastError = "PnP: " + ex.Message; }
            try { EnumerateNetworkPrinters(map); } catch (Exception ex) { _lastError = "Printer: " + ex.Message; }
            var list = new List<LiveDev>(map.Values);
            // ui199：把在线虚拟注入设备并入本轮在线列表（独立 virt: 键，不与真实 PnP 冲突）。
            lock (Gate)
            {
                foreach (var rec in VirtualDevs.Values)
                    if (rec != null && rec.Info != null) list.Add(rec.Info);
            }
            // 刷新 BLE 电量缓存
            foreach (var d in list)
            {
                int bat;
                lock (Gate) if (Batteries.TryGetValue(d.Key, out bat)) d.Battery = bat;
            }
            return list;
        }

        private static void MergeLive(Dictionary<string, LiveDev> map, LiveDev d)
        {
            LiveDev old;
            if (!map.TryGetValue(d.Key, out old)) { map[d.Key] = d; return; }
            int np = CatRank(d.Category), op = CatRank(old.Category);
            if (np > op)
            {
                if (old.Battery >= 0 && d.Battery < 0) d.Battery = old.Battery;
                if (string.IsNullOrEmpty(d.Name) || d.Name == "USB 设备") d.Name = old.Name;
                map[d.Key] = d;
            }
            else
            {
                if (old.Battery < 0 && d.Battery >= 0) old.Battery = d.Battery;
                if (d.Name.Length > old.Name.Length && (string.IsNullOrEmpty(old.Name) || old.Name == "USB 设备")) old.Name = d.Name;
                // ui199：同一 U 盘会以「USB Mass Storage Device」和「Kingston DataTraveler … USB Device」
                // 两个节点出现（ContainerId 都是全 F/全 0 不可用）。按实例序列号合并后，优先保留品牌型号名。
                if (string.Equals(d.Category, "storage", StringComparison.OrdinalIgnoreCase)
                    && IsGenericStorageName(old.Name) && !IsGenericStorageName(d.Name))
                {
                    old.Name = d.Name;
                    old.Glyph = d.Glyph;
                    old.Detail = d.Detail;
                    old.Action = d.Action;
                }
            }
        }

        private static bool IsGenericStorageName(string n)
        {
            if (string.IsNullOrWhiteSpace(n)) return true;
            string s = n.ToLowerInvariant();
            return s == "usb 设备" || s == "未知 usb 设备" || s == "usb mass storage device"
                || s == "usb 大容量存储设备" || s == "大容量存储设备" || s == "mass storage device"
                || s.IndexOf("mass storage", StringComparison.Ordinal) >= 0
                || s.IndexOf("大容量存储", StringComparison.Ordinal) >= 0;
        }

        // U 盘/移动硬盘的 USB 与 USBSTOR 两个实例 ID 共享同一串序列号（仅 USBSTOR 末尾多 &0）。
        private static string StorageSerial(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            int sl = id.LastIndexOf('\\');
            string tail = sl >= 0 ? id.Substring(sl + 1) : id;
            int amp = tail.IndexOf('&');
            if (amp >= 8) tail = tail.Substring(0, amp);
            tail = tail.Trim().ToLowerInvariant();
            if (tail.Length < 8) return "";
            bool allZero = true, allF = true;
            foreach (char ch in tail)
            {
                if (ch != '0') allZero = false;
                if (ch != 'f') allF = false;
            }
            if (allZero || allF) return "";
            return tail;
        }

        private static int CatRank(string cat)
        {
            switch ((cat ?? "").ToLowerInvariant())
            {
                case "gamepad": return 9;
                case "printer": case "networkprinter": return 8;
                case "phone": return 7;
                case "audio": return 6;
                case "wearable": return 5;
                case "storage": return 4;
                case "input": return 3;
                case "other": return 2;
                default: return 1;
            }
        }

        // ---------- PnP 来源 ----------
        private static void EnumeratePnp(Dictionary<string, LiveDev> map)
        {
            List<string> ids = PresentDeviceIds();
            for (int i = 0; i < ids.Count; i++)
            {
                string id = ids[i];
                if (string.IsNullOrEmpty(id)) continue;
                string up = id.ToUpperInvariant();
                // 只处理外设总线，跳过 CPU/PCI/显示/固件/软件设备，避免内部设备噪声
                bool relevantPrefix = up.StartsWith("USB\\") || up.StartsWith("USBSTOR\\") || up.StartsWith("USBPRINT\\")
                    || up.StartsWith("WPD\\") || up.StartsWith("BTHENUM\\") || up.StartsWith("BTHLE\\")
                    || up.StartsWith("BTH\\") || up.StartsWith("HID\\") || up.StartsWith("HIDCLASS\\");
                if (!relevantPrefix) continue;
                Meta m = GetMeta(id);
                if (m == null) continue;
                string lowId = id.ToLowerInvariant();
                string lowName = (m.Name + " " + m.Desc).ToLowerInvariant();
                string cls = (m.ClassName ?? "").ToLowerInvariant();
                // 过滤集线器/控制器/枚举器/无线电等内部件
                if (lowId.Contains("root_hub") || lowId.Contains("hub") && cls.Contains("usb")) continue;
                if (lowName.Contains("root hub") || lowName.Contains("generic usb hub") || lowName.Contains("usb 集线器")
                    || lowName.Contains("composite device") || lowName.Contains("usb 复合设备") || lowName.Contains("bluetooth enumerator")
                    || lowName.Contains("蓝牙枚举器") || lowName.Contains("bluetooth radio") || lowName.Contains("蓝牙无线电")
                    || lowName.Contains("host controller") || lowName.Contains("主机控制器") || lowName.Contains("usb 输入设备")
                    || lowName.Contains("usb input device") || lowName.Contains("microsoft usb") || lowName.Contains("realtek usb")
                    || lowName.Contains("system controller") || lowName.Contains("系统控制器")
                    || lowName.Contains("consumer control") || lowName.Contains("vendor-defined")
                    || lowName.Contains("winusb") || lowName.Contains("system consumer") || lowName.Contains("hid-compliant system"))
                    continue;

                LiveDev d = Classify(id, m, lowId, lowName, cls);
                if (d == null || string.IsNullOrEmpty(d.Name)) continue;
                // 稳定键：ContainerId 优先（跳过 Windows 系统默认全零/全 F 容器，
                // 否则多个无独立容器的外设会共用同一个键被误合并），其次实例 ID
                string key = UsableContainer(m.ContainerId) ? "pnp:" + m.ContainerId.Trim().ToLowerInvariant()
                    : ("pnp:" + NormalizeKey(id));
                // ui199：存储类按序列号统一键，USBSTOR 与 USB 两个节点合并成一台 U 盘，避免插上连弹两张卡/拔掉连弹两次。
                if (string.Equals(d.Category, "storage", StringComparison.OrdinalIgnoreCase))
                {
                    string serial = StorageSerial(id);
                    if (serial.Length > 0) key = "pnp:stor:" + serial;
                }
                d.Key = key;
                // 2.4G / 无线接收器：补全传输方式标注（硬件仍走 USB HID，但 UI 如实显示 2.4G）
                string lowAll = (lowName + " " + lowId).ToLowerInvariant();
                if (d.Transport == "USB" && d.Category != "storage" && d.Category != "printer"
                    && HasAny(lowAll, "2.4g", "2.4 g", "无线接收器", "无线适配器", "wireless receiver", "usb receiver", "nano receiver", "dongle"))
                    d.Transport = "2.4G";

                // 蓝牙地址 → 排队读取 BLE 电量
                string hex = ExtractBtAddress(id);
                if (hex.Length == 12)
                {
                    d.AddressHex = hex;
                    QueueBattery(key, hex);
                }
                MergeLive(map, d);
            }
        }

        private static List<string> PresentDeviceIds()
        {
            var list = new List<string>();
            try
            {
                int len = 0;
                int cr = CM_Get_Device_ID_List_SizeW(out len, null, CM_GETIDLIST_FILTER_PRESENT);
                if (cr == 0 && len > 1)
                {
                    // CM_Get_Device_ID_List 返回多字符串（REG_MULTI_SZ 风格）。不能用 StringBuilder 接：
                    // .NET 封送遇到第一个 NUL 就截断，只会拿到第一个设备 ID（实测 present=0 的根因）。
                    IntPtr buf = Marshal.AllocHGlobal(len * 2 + 4);
                    try
                    {
                        cr = CM_Get_Device_ID_ListW(null, buf, len, CM_GETIDLIST_FILTER_PRESENT);
                        if (cr == 0)
                        {
                            int off = 0;
                            while (off < len)
                            {
                                IntPtr p = IntPtr.Add(buf, off * 2);
                                string s = Marshal.PtrToStringUni(p);
                                if (string.IsNullOrEmpty(s)) break;
                                list.Add(s);
                                off += s.Length + 1;
                            }
                            return list;
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            catch { }
            // 回退：注册表枚举 Enum 下各总线（没有 CfgMgr32 时仍能工作，但不保证 present）
            try
            {
                using (var env = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum"))
                {
                    if (env == null) return list;
                    foreach (string bus in env.GetSubKeyNames())
                    {
                        string bu = bus.ToUpperInvariant();
                        if (!(bu.StartsWith("USB") || bu == "WPD" || bu.StartsWith("BTH") || bu == "HID")) continue;
                        using (var bk = env.OpenSubKey(bus))
                        {
                            if (bk == null) continue;
                            foreach (string inst in bk.GetSubKeyNames())
                            {
                                // 仅在设备实例存在 DeviceDesc 时视为存在（保守回退）
                                using (var ik = bk.OpenSubKey(inst))
                                    if (ik != null) list.Add(bus + "\\" + inst);
                            }
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        private static Meta GetMeta(string id)
        {
            lock (Gate)
            {
                Meta cached;
                if (MetaCache.TryGetValue(id, out cached)) return cached;
            }
            Meta m = null;
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + id))
                {
                    if (k == null) return null;
                    string fn = (k.GetValue("FriendlyName") as string ?? "").Trim();
                    string dd = CleanDesc(k.GetValue("DeviceDesc") as string);
                    string cls = (k.GetValue("Class") as string ?? "").Trim();
                    string cid = (k.GetValue("ContainerId") as string ?? "").Trim();
                    m = new Meta
                    {
                        Name = fn.Length > 0 ? fn : dd,
                        Desc = dd,
                        ClassName = cls,
                        ContainerId = cid,
                        Enumerator = id.Split('\\')[0]
                    };
                }
            }
            catch { }
            if (m != null)
            {
                lock (Gate)
                {
                    if (MetaCache.Count > 4000) MetaCache.Clear();
                    MetaCache[id] = m;
                }
            }
            return m;
        }

        private static string CleanDesc(string raw)
        {
            string s = (raw ?? "").Trim();
            if (s.Length == 0) return "";
            int semi = s.LastIndexOf(';');
            if (semi >= 0 && semi + 1 < s.Length) s = s.Substring(semi + 1);
            // 去掉 INF 资源前缀残留
            if (s.StartsWith("@", StringComparison.Ordinal) && s.IndexOf('%') >= 0)
            {
                int p = s.LastIndexOf('%');
                if (p >= 0 && p + 1 < s.Length) s = s.Substring(p + 1);
            }
            s = s.Replace("(Standard system devices)", "").Trim();
            return s;
        }

        private static LiveDev Classify(string id, Meta m, string lowId, string lowName, string cls)
        {
            string rawName = (m.Name ?? "").Trim();
            string name = CleanDeviceName(rawName, m.Desc);
            if (string.IsNullOrEmpty(name)) name = "USB 设备";
            string transport = lowId.StartsWith("bthenum") || lowId.StartsWith("bthle") || lowId.StartsWith("bth\\") ? "蓝牙"
                : (lowId.StartsWith("usbprint") ? "USB" : (lowId.StartsWith("usbstor") ? "USB" : "USB"));
            bool bt = transport == "蓝牙";

            // 1) 音频：蓝牙音频服务 GUID / 音频关键词 / USB 声卡
            bool btAudioSvc = lowId.Contains("0000110b") || lowId.Contains("00001108") || lowId.Contains("0000111e")
                || lowId.Contains("0000110a") || lowId.Contains("0000110c") || lowId.Contains("0000110d") || lowId.Contains("0000110e");
            bool audioName = HasAny(lowName, "耳机", "耳麦", "耳塞", "音箱", "音响", "扬声器", "回音壁", "headphone", "headset", "earbud", "earbuds", "buds", "speaker", "soundbar", "airpods", "freebuds", "beats", "jbl", "bose", "sennheiser", "sony wh", "sony wf", "razer", "steelseries", "降噪")
                || (!bt && cls == "audio" ) || (!bt && lowName.Contains("usb audio")) || (!bt && lowName.Contains("usb 音频"));
            if (btAudioSvc || audioName)
            {
                string glyph = "headphone";
                if (HasAny(lowName, "buds", "airpods", "耳塞", "freebuds", "wf-", "tws")) glyph = "tws";
                else if (HasAny(lowName, "音箱", "音响", "speaker", "soundbar", "回音壁", "homepod")) glyph = "speaker";
                else if (HasAny(lowName, "头戴", "headphone", "降噪耳机")) glyph = "headphone";
                else if (btAudioSvc && lowId.Contains("0000110b") && !HasAny(lowName, "headset", "headphone", "耳机")) glyph = "speaker";
                return new LiveDev { Name = name, Category = "audio", Glyph = glyph, Transport = transport, Action = "ms-settings:bluetooth", RawId = id };
            }

            // 2) 打印机（USB 接口/打印机类）
            if (lowId.StartsWith("usbprint") || cls == "printer" || HasAny(lowName, "printer", "打印机", "laserjet", "deskjet", "officejet", "epson", "canon", "brother", "hprt", "奔图", "pantum", "m110", "thermal printer"))
            {
                string tr = lowId.StartsWith("usbprint") ? "USB" : transport;
                return new LiveDev { Name = name, Category = "printer", Glyph = "printer", Transport = tr, Detail = "打印设备", Action = "ms-settings:printers", RawId = id };
            }

            // 3) 手机（WPD / MTP / 品牌手机名）
            if (cls == "wpd" || cls == "portable devices" || lowId.StartsWith("wpd\\")
                || HasAny(lowName, "android", "iphone", "手机", "mate 30", "mate30", "huawei", "xiaomi", "redmi", "oppo", "vivo", "honor", "galaxy", "pixel", "oneplus", "meizu", "realme", "iqoo", "phone (", "mobile device", "mtp"))
            {
                if (!HasAny(lowName, "camera", "相机", "webcam", "摄像头", "scanner", "扫描"))
                    return new LiveDev { Name = name, Category = "phone", Glyph = "phone", Transport = transport, Detail = "移动设备", Action = "ms-settings:mobile-devices", RawId = id };
            }

            // 4) 手柄
            if (HasAny(lowName, "xbox", "xinput", "controller", "gamepad", "手柄", "dualsense", "dualshock", "joy-con", "joycon", "pro controller", "8bitdo", "flydigi", "飞智", "北通", "betop", "switch"))
            {
                if (!HasAny(lowName, "host controller", "主机控制器", "usb controller", "usb 控制器", "game controller driver"))
                    return new LiveDev { Name = name, Category = "gamepad", Glyph = "gamepad", Transport = transport, Detail = "游戏手柄", Action = "ms-settings:gaming-gamebar", RawId = id };
            }

            // 5) 穿戴
            if (HasAny(lowName, "智能手表", "手环", "smartwatch", "watch ", " watch", "apple watch", "galaxy watch", "mi band", "band ", "fitbit", "garmin", "amazfit", "wearable", "wear os", "huawei band"))
                return new LiveDev { Name = name, Category = "wearable", Glyph = "watch", Transport = transport, Detail = "可穿戴设备", Action = "ms-settings:bluetooth", RawId = id };

            // 6) 输入设备（键盘/鼠标）
            if (cls == "keyboard" || cls == "mouse" || HasAny(lowName, "keyboard", "键盘", "mouse", "鼠标"))
            {
                bool mouse = cls == "mouse" || lowName.Contains("mouse") || lowName.Contains("鼠标");
                string inAct = bt ? "ms-settings:bluetooth" : (mouse ? "ms-settings:mousetouchpad" : "ms-settings:typing");
                return new LiveDev { Name = name, Category = "input", Glyph = mouse ? "mouse" : "keyboard", Transport = transport, Detail = mouse ? "鼠标" : "键盘", Action = inAct, RawId = id };
            }

            // 7) 存储（U 盘/移动硬盘/读卡器）
            if (lowId.StartsWith("usbstor") || HasAny(lowName, "usb 大容量存储", "usb mass storage", "usb drive", "flash drive", "u盘", "闪存盘", "移动硬盘", "external drive", "card reader", "读卡器", "portable ssd"))
                return new LiveDev { Name = name, Category = "storage", Glyph = "storage", Transport = "USB", Detail = "外部存储", Action = "ms-settings:devices", RawId = id };

            // 8) 其它外设：仅保留有可读名称的 USB 外设，避免把无名主板件当外设
            if (lowId.StartsWith("usb\\"))
            {
                if (cls == "usb" && (string.IsNullOrEmpty(rawName) || lowName.Contains("usbhub"))) return null;
                if (lowName.Contains("webcam") || lowName.Contains("camera") || lowName.Contains("摄像头"))
                    return new LiveDev { Name = name, Category = "other", Glyph = "camera", Transport = "USB", Detail = "外设", Action = "ms-settings:devices", RawId = id };
                // 有独立 ContainerId 且名称非通用占位，才作为其它 USB 外设
                if (!string.IsNullOrEmpty(m.ContainerId) && name != "USB 设备" && name != "未知 USB 设备" && !lowName.Contains("generic"))
                    return new LiveDev { Name = name, Category = "other", Glyph = "usb", Transport = "USB", Detail = "外设", Action = "ms-settings:devices", RawId = id };
            }
            // 蓝牙非音频/键盘/手机/手环类：HID 控制器/触摸板等归输入，其它弱信号忽略
            if (bt && HasAny(lowName, "键盘", "keyboard", "鼠标", "mouse", "触控板", "trackpad"))
                return new LiveDev { Name = name, Category = "input", Glyph = lowName.Contains("mouse") || lowName.Contains("鼠标") ? "mouse" : "keyboard", Transport = "蓝牙", Detail = "输入设备", Action = "ms-settings:bluetooth", RawId = id };
            return null;
        }

        private static string CleanDeviceName(string fn, string desc)
        {
            string s = (fn ?? "").Trim();
            if (s.Length == 0) s = (desc ?? "").Trim();
            // 蓝牙 HFP/A2DP 端点去掉常见后缀，保留主名称
            string[] suffixes = { " (Hands-Free AG Audio)", " (Stereo)", " Hands-Free AG Audio", " Stereo", " (RFCOMM)", " (AVRCP)" };
            foreach (string suf in suffixes)
            {
                int p = s.IndexOf(suf, StringComparison.OrdinalIgnoreCase);
                if (p > 0) s = s.Substring(0, p).Trim();
            }
            return s.Length > 40 ? s.Substring(0, 40) : s;
        }

        private static bool HasAny(string s, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
                if (s.IndexOf(keys[i], StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        private static string NormalizeKey(string id)
        {
            string s = (id ?? "").Trim().ToLowerInvariant();
            if (s.Length > 80) s = s.Substring(0, 80);
            return s;
        }

        private static bool UsableContainer(string cid)
        {
            if (string.IsNullOrEmpty(cid)) return false;
            string c = cid.Trim().ToLowerInvariant();
            if (c.Length < 36) return false;
            if (c.StartsWith("{00000000-0000-0000-")) return false;
            return true;
        }

        private static string ExtractBtAddress(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            string up = id.ToUpperInvariant();
            if (!(up.StartsWith("BTHENUM\\") || up.StartsWith("BTHLE\\") || up.StartsWith("BTH\\"))) return "";
            // BTHLE\DEV_XXXXXXXXXXXX；BTHENUM\...&0&XXXXXXXXXXXX_C...
            int dev = up.IndexOf("DEV_", StringComparison.Ordinal);
            if (dev >= 0 && dev + 16 <= up.Length)
            {
                string h = up.Substring(dev + 4, 12);
                if (IsHex(h)) return h;
            }
            int amp = up.LastIndexOf('&');
            if (amp >= 0)
            {
                string tail = up.Substring(amp + 1);
                int cut = tail.IndexOf('_');
                if (cut >= 12) tail = tail.Substring(0, cut);
                else if (cut >= 0) tail = tail.Substring(0, cut);
                if (tail.Length >= 12)
                {
                    string h = tail.Substring(0, 12);
                    if (IsHex(h)) return h;
                }
            }
            return "";
        }

        private static bool IsHex(string s)
        {
            if (s.Length != 12) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F'))) return false;
            }
            return true;
        }

        // ---------- BLE 电量（0x180F/0x2A19，3s 超时；失败静默保持无电量，不伪造） ----------
        private static void QueueBattery(string key, string hex)
        {
            long now = Environment.TickCount64;
            lock (Gate)
            {
                long last;
                if (Batteries.ContainsKey(key)) return;
                if (BatteryQueuedAt.TryGetValue(key, out last) && now - last < 45000) return;
                if (BatteryQueuedAt.Count > 64) BatteryQueuedAt.Clear();
                BatteryQueuedAt[key] = now;
            }
            ulong addr;
            try { addr = Convert.ToUInt64(hex, 16); } catch { return; }
            Task.Run(async () =>
            {
                int bat = -1;
                try
                {
                    var op = BluetoothLEDevice.FromBluetoothAddressAsync(addr);
                    var dev = await op.AsTask().WaitAsync(TimeSpan.FromMilliseconds(2800)).ConfigureAwait(false);
                    if (dev != null)
                    {
                        try
                        {
                            var svc = await dev.GetGattServicesForUuidAsync(new Guid("0000180f-0000-1000-8000-00805f9b34fb"), BluetoothCacheMode.Uncached)
                                .AsTask().WaitAsync(TimeSpan.FromMilliseconds(2800)).ConfigureAwait(false);
                            if (svc != null && svc.Status == GattCommunicationStatus.Success && svc.Services != null)
                            {
                                foreach (var s in svc.Services)
                                {
                                    var ch = await s.GetCharacteristicsForUuidAsync(new Guid("00002a19-0000-1000-8000-00805f9b34fb"), BluetoothCacheMode.Uncached)
                                        .AsTask().WaitAsync(TimeSpan.FromMilliseconds(2800)).ConfigureAwait(false);
                                    if (ch != null && ch.Status == GattCommunicationStatus.Success && ch.Characteristics != null)
                                    {
                                        foreach (var c in ch.Characteristics)
                                        {
                                            var rv = await c.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask().WaitAsync(TimeSpan.FromMilliseconds(2800)).ConfigureAwait(false);
                                            if (rv != null && rv.Status == GattCommunicationStatus.Success && rv.Value != null)
                                            {
                                                using (var dr = DataReader.FromBuffer(rv.Value))
                                                {
                                                    byte b = dr.ReadByte();
                                                    if (b <= 100) bat = b;
                                                }
                                            }
                                            if (bat >= 0) break;
                                        }
                                    }
                                    if (bat >= 0) break;
                                }
                            }
                        }
                        finally { try { dev.Dispose(); } catch { } }
                    }
                }
                catch { bat = -1; }
                lock (Gate)
                {
                    BatteryQueuedAt[key] = Environment.TickCount64;
                    if (bat >= 0 && bat <= 100) Batteries[key] = bat;
                }
                if (bat >= 0) { try { _wake?.Set(); } catch { } }
            });
        }

        // ---------- 网络打印机（winspool） ----------
        private static void EnumerateNetworkPrinters(Dictionary<string, LiveDev> map)
        {
            List<string> names = EnumPrintersLevel4(PRINTER_ENUM_LOCAL | PRINTER_ENUM_CONNECTIONS);
            for (int i = 0; i < names.Count; i++)
            {
                string name = names[i];
                if (string.IsNullOrWhiteSpace(name)) continue;
                string port = "", server = "";
                uint status = 0;
                if (!GetPrinterInfo(name, out port, out server, out status)) continue;
                string lowPort = (port ?? "").ToLowerInvariant();
                bool network = name.StartsWith("\\\\") || lowPort.Contains("ip_") || lowPort.Contains("wsd") || lowPort.Contains("http") || lowPort.Contains("\\\\") || lowPort.Contains("9100");
                if (!network) continue; // 本地队列由 PnP USBPRINT 覆盖，避免重复
                bool offline = (status & 0x80) != 0 || (status & 0x1000) != 0 || (status & 0x4000000) != 0; // OFFLINE/NOT_AVAILABLE/SERVER_UNKNOWN
                string clean = name.Replace("\\\\", "").Trim();
                if (clean.Length > 40) clean = clean.Substring(0, 40);
                string key = "netprint:" + name.ToLowerInvariant();
                var d = new LiveDev
                {
                    Key = key,
                    Name = clean,
                    Category = "networkprinter",
                    Glyph = "network",
                    Transport = "网络",
                    Detail = offline ? "脱机" : "网络打印机",
                    Action = "ms-settings:printers",
                    Connected = !offline
                };
                if (!offline) MergeLive(map, d);
            }
        }

        private static List<string> EnumPrintersLevel4(int flags)
        {
            var result = new List<string>();
            int needed = 0, count = 0;
            EnumPrintersW(flags, null, 4, IntPtr.Zero, 0, out needed, out count);
            if (needed <= 0) return result;
            IntPtr buf = Marshal.AllocHGlobal(needed);
            try
            {
                if (!EnumPrintersW(flags, null, 4, buf, needed, out needed, out count)) return result;
                int sz = Marshal.SizeOf(typeof(PRINTER_INFO_4));
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = new IntPtr(buf.ToInt64() + i * sz);
                    var pi = (PRINTER_INFO_4)Marshal.PtrToStructure(item, typeof(PRINTER_INFO_4));
                    if (pi.pPrinterName != IntPtr.Zero)
                    {
                        string nm = Marshal.PtrToStringUni(pi.pPrinterName);
                        if (!string.IsNullOrWhiteSpace(nm)) result.Add(nm);
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return result;
        }

        private static bool GetPrinterInfo(string name, out string port, out string server, out uint status)
        {
            port = ""; server = ""; status = 0;
            IntPtr h = IntPtr.Zero;
            try
            {
                if (!OpenPrinterW(name, out h, IntPtr.Zero) || h == IntPtr.Zero) return false;
                int needed = 0;
                GetPrinterW(h, 2, IntPtr.Zero, 0, out needed);
                if (needed <= 0) return false;
                IntPtr buf = Marshal.AllocHGlobal(needed);
                try
                {
                    if (!GetPrinterW(h, 2, buf, needed, out needed)) return false;
                    var pi = (PRINTER_INFO_2)Marshal.PtrToStructure(buf, typeof(PRINTER_INFO_2));
                    if (pi.pPortName != IntPtr.Zero) port = Marshal.PtrToStringUni(pi.pPortName) ?? "";
                    if (pi.pServerName != IntPtr.Zero) server = Marshal.PtrToStringUni(pi.pServerName) ?? "";
                    status = pi.Status;
                    return true;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch { return false; }
            finally { if (h != IntPtr.Zero) try { ClosePrinter(h); } catch { } }
        }

        // ---------- IPC / 诊断 / 注入测试 ----------
        public static string StateJson()
        {
            int count, vcount;
            List<DeviceItem> recent;
            List<DeviceItem> online = new List<DeviceItem>();
            var virtuals = new List<object>();
            lock (Gate)
            {
                count = Known.Count;
                vcount = VirtualDevs.Count;
                foreach (var kv in VirtualDevs)
                {
                    var rec = kv.Value;
                    if (rec == null || rec.Info == null) continue;
                    var info = rec.Info;
                    virtuals.Add(new { key = kv.Key, name = info.Name, glyph = info.Glyph, category = info.Category, low = rec.Low, battery = info.Battery, ttlRemainMs = rec.ExpireMono > 0 ? Math.Max(0, rec.ExpireMono - Environment.TickCount64) : 0 });
                }
                recent = new List<DeviceItem>(Recent);
                foreach (var kv in Known)
                {
                    var k = kv.Value;
                    if (k.Connected && k.Info != null)
                        online.Add(new DeviceItem { Id = kv.Key, Name = k.Info.Name, Category = k.Info.Category, Glyph = k.Info.Glyph, Transport = k.Info.Transport, Detail = k.Info.Detail, Action = k.Info.Action, Connected = true, Virtual = k.Info.Virtual, Battery = k.LastBattery >= 0 ? k.LastBattery : k.Info.Battery });
                }
            }
            var o = new
            {
                running = _running,
                baselineDone = _baselineDone,
                notifyOn = CFG.C.DeviceNotifyOn,
                notify = new
                {
                    audio = CFG.C.DeviceNotifyAudio, phone = CFG.C.DeviceNotifyPhone, gamepad = CFG.C.DeviceNotifyGamepad,
                    printer = CFG.C.DeviceNotifyPrinter, networkPrinter = CFG.C.DeviceNotifyNetworkPrinter,
                    input = CFG.C.DeviceNotifyInput, wearable = CFG.C.DeviceNotifyWearable, other = CFG.C.DeviceNotifyOther
                },
                suppressFullscreen = CFG.C.DeviceSuppressFullscreen,
                batteryNotify = CFG.C.DeviceBatteryNotify,
                holdMs = CFG.C.DeviceHoldMs,
                count,
                virtualCount = vcount,
                virtuals,
                liveCount = _lastLiveCount,
                summary = _lastScanSummary,
                lastError = _lastError,
                online,
                recent
            };
            return JsonSerializer.Serialize(o, new JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                IncludeFields = true
            });
        }

        public static string StatusText()
        {
            int known, online;
            lock (Gate)
            {
                known = Known.Count;
                online = 0;
                foreach (var kv in Known) if (kv.Value.Connected && kv.Value.Info != null) online++;
            }
            int on = 0;
            if (CFG.C.DeviceNotifyAudio) on++;
            if (CFG.C.DeviceNotifyPhone) on++;
            if (CFG.C.DeviceNotifyGamepad) on++;
            if (CFG.C.DeviceNotifyPrinter) on++;
            if (CFG.C.DeviceNotifyNetworkPrinter) on++;
            if (CFG.C.DeviceNotifyInput) on++;
            if (CFG.C.DeviceNotifyWearable) on++;
            if (CFG.C.DeviceNotifyOther) on++;
            if (CFG.C.DeviceBatteryNotify) on++;
            int vcount = 0;
            lock (Gate) vcount = VirtualDevs.Count;
            string s = (_running ? "监听中" : "未运行") + " · 在线 " + online + " 台 · "
                + (_baselineDone ? "开机基线已建立" : "基线建立中")
                + " · 通知类别 " + on + "/9 开启"
                + (vcount > 0 ? " · 虚拟注入 " + vcount + " 台" : "")
                + (CFG.C.DeviceNotifyOn ? "" : " · 主开关已关闭")
                + (CFG.C.DeviceSuppressFullscreen ? " · 全屏抑制开" : "");
            if (_lastError.Length > 0) s += " · 最近异常=" + _lastError;
            return s;
        }

        public static string ScanNow()
        {
            try
            {
                long sw = Environment.TickCount64;
                PollOnce();
                int live = _lastLiveCount;
                int known;
                lock (Gate) known = Known.Count;
                _lastScanSummary = "inventory=" + live + " tracked=" + known + " (" + (Environment.TickCount64 - sw) + "ms)";
                return _lastScanSummary;
            }
            catch (Exception ex) { return "scan error: " + ex.Message; }
        }

        private sealed class VirtualInjectReq
        {
            public string Id { get; set; }
            public string Glyph { get; set; }
            public string Action { get; set; }
            public string Name { get; set; }
            public string Detail { get; set; }
            public string Transport { get; set; }
            public string Category { get; set; }
            public int? Battery { get; set; }
            public int? TtlMs { get; set; }
        }

        private static void PurgeExpiredVirtual(long now)
        {
            lock (Gate)
            {
                List<string> dead = null;
                foreach (var kv in VirtualDevs)
                {
                    if (kv.Value.ExpireMono > 0 && now >= kv.Value.ExpireMono)
                    {
                        if (dead == null) dead = new List<string>();
                        dead.Add(kv.Key);
                    }
                }
                if (dead != null) foreach (string k in dead) VirtualDevs.Remove(k);
            }
        }

        private static string CanonicalGlyph(string g)
        {
            switch ((g ?? "").Trim().ToLowerInvariant())
            {
                case "earbuds": case "airpods": return "tws";
                case "headset": return "headphone";
                case "smartwatch": return "watch";
                case "ssd": case "drive": case "disk": return "storage";
                case "floppy": return "usb";
                case "dock": return "hub";
                case "networkprinter": return "network";
                case "bluetooth": case "unknown": case "": return "generic";
                default: return (g ?? "").Trim().ToLowerInvariant();
            }
        }

        private static void VirtualMeta(string glyph, out string cat, out string uri)
        {
            switch (glyph)
            {
                case "tws": case "headphone": case "speaker": cat = "audio"; uri = "ms-settings:bluetooth"; return;
                case "phone": cat = "phone"; uri = "ms-settings:mobile-devices"; return;
                case "gamepad": cat = "gamepad"; uri = "ms-settings:gaming-gamebar"; return;
                case "printer": cat = "printer"; uri = "ms-settings:printers"; return;
                case "network": cat = "networkprinter"; uri = "ms-settings:printers"; return;
                case "keyboard": cat = "input"; uri = "ms-settings:typing"; return;
                case "mouse": cat = "input"; uri = "ms-settings:mousetouchpad"; return;
                case "watch": cat = "wearable"; uri = "ms-settings:bluetooth"; return;
                case "storage": cat = "storage"; uri = "ms-settings:devices"; return;
                default: cat = "other"; uri = "ms-settings:devices"; return;
            }
        }

        private static string VirtualDetail(string cat, string glyph)
        {
            switch (cat)
            {
                case "audio": return glyph == "speaker" ? "蓝牙音箱" : "音频设备";
                case "phone": return "移动设备";
                case "gamepad": return "游戏手柄";
                case "printer": case "networkprinter": return "打印设备";
                case "input": return glyph == "mouse" ? "鼠标" : "键盘";
                case "wearable": return "可穿戴设备";
                case "storage": return "外部存储";
                default: return glyph == "camera" ? "摄像头" : "外设";
            }
        }

        /// <summary>
        /// ui199：虚拟注入。供其它设备（无 PnP/BLE 信号或由外部桥接软件托管的设备）统一接入。
        /// 格式一（JSON）：device-inject {"id":"airpods","glyph":"tws","action":"connect","name":"AirPods Pro","battery":82,"ttlMs":30000}
        ///   字段：id 可选（默认=glyph）；glyph 必填/默认 generic；action=connect|disconnect|low（默认 connect）；
        ///         name/detail/transport/category 可选；battery=-1..100 可选；ttlMs=0 常驻，>0 心跳超时自动断开。
        /// 格式二（行式）：device-inject &lt;glyph&gt; &lt;connect|disconnect|low&gt; [名称...]
        /// 虚拟设备不写真实 Known，以 virt: 键走同一套状态机/卡片/通知；卡面如实显示“虚拟注入”。
        /// </summary>
        public static string InjectVirtual(string raw)
        {
            raw = (raw ?? "").Trim();
            if (raw.Length == 0) return "device-inject: empty payload";
            VirtualInjectReq r = null;
            if (raw.StartsWith("{"))
            {
                try
                {
                    r = JsonSerializer.Deserialize<VirtualInjectReq>(raw, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                }
                catch (Exception ex) { return "device-inject json error: " + ex.Message; }
            }
            else
            {
                string[] parts = raw.Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
                r = new VirtualInjectReq { Glyph = parts.Length > 0 ? parts[0] : "generic" };
                int idx = 1;
                if (parts.Length > 1 && IsVirtualAction(parts[1])) { r.Action = parts[1]; idx = 2; }
                if (parts.Length > idx) r.Name = parts[idx];
            }
            if (r == null) return "device-inject: null payload";
            bool glyphGiven = !string.IsNullOrWhiteSpace(r.Glyph);
            string glyph = CanonicalGlyph(r.Glyph);
            string rawAction = (r.Action ?? "connect").Trim().ToLowerInvariant();
            bool wantLow = rawAction == "low" || rawAction == "lowbattery" || rawAction == "battery-low";
            bool disconnect = rawAction == "disconnect" || rawAction == "remove" || rawAction == "unplug";
            string action = disconnect ? "disconnect" : "connect";
            string gcat, guri;
            VirtualMeta(glyph, out gcat, out guri);
            string cat = string.IsNullOrWhiteSpace(r.Category) ? gcat : r.Category.Trim().ToLowerInvariant();
            string uri = guri;
            string explicitId = (r.Id ?? "").Trim();
            if (explicitId.StartsWith("virt:", StringComparison.OrdinalIgnoreCase)) explicitId = explicitId.Substring(5);
            long now = Environment.TickCount64;

            if (action == "disconnect")
            {
                int removed = 0;
                string removedName = "", foundGlyph = glyph;
                lock (Gate)
                {
                    if (explicitId.Length > 0)
                    {
                        string k = "virt:" + explicitId.ToLowerInvariant();
                        VirtualRec vrec;
                        if (VirtualDevs.TryGetValue(k, out vrec))
                        {
                            removedName = vrec.Info != null ? vrec.Info.Name : "";
                            if (vrec.Info != null && !string.IsNullOrEmpty(vrec.Info.Glyph)) foundGlyph = vrec.Info.Glyph;
                            VirtualDevs.Remove(k); removed = 1;
                        }
                    }
                    else
                    {
                        // 未给 id：按 glyph 匹配（同 glyph 多个时移除最近注入的一个）。
                        string bestKey = null; long bestAt = -1;
                        foreach (var kv in VirtualDevs)
                        {
                            if (kv.Value.Info != null && string.Equals(kv.Value.Info.Glyph, glyph, StringComparison.OrdinalIgnoreCase) && kv.Value.LastInjectMono >= bestAt)
                            { bestKey = kv.Key; bestAt = kv.Value.LastInjectMono; removedName = kv.Value.Info.Name; foundGlyph = kv.Value.Info.Glyph; }
                        }
                        if (bestKey != null) { VirtualDevs.Remove(bestKey); removed = 1; }
                    }
                }
                try { _wake?.Set(); } catch { }
                Log.I("DeviceHub virtual disconnect：" + foundGlyph + " " + removedName + " removed=" + removed);
                return "device-inject disconnect " + foundGlyph + " removed=" + removed + (removedName.Length > 0 ? " " + removedName : "");
            }

            string idRaw = explicitId.Length > 0 ? explicitId : glyph;
            string key = "virt:" + idRaw.ToLowerInvariant();
            int bat = r.Battery.HasValue ? Math.Max(-1, Math.Min(100, r.Battery.Value)) : -1;
            if (wantLow && bat < 0) bat = 15;
            int ttl = r.TtlMs.HasValue ? Math.Max(0, Math.Min(86400000, r.TtlMs.Value)) : 0;
            string nameOut = "";
            string fGlyph = glyph, fCat = cat, fUri = uri;
            int fBat = bat;
            lock (Gate)
            {
                VirtualRec rec;
                bool existed = VirtualDevs.TryGetValue(key, out rec);
                if (rec == null) rec = new VirtualRec { Info = new LiveDev { Key = key, Glyph = glyph, Virtual = true, Immediate = true, Connected = true } };
                var info = rec.Info;
                // ui199：只发 id+action=low / disconnect 的更新时，不能把原来的 glyph/类别冲成 generic/other。
                if (existed && !glyphGiven && !string.IsNullOrEmpty(info.Glyph))
                {
                    fGlyph = info.Glyph;
                    string gcat2, guri2;
                    VirtualMeta(fGlyph, out gcat2, out guri2);
                    fCat = string.IsNullOrWhiteSpace(r.Category) ? gcat2 : r.Category.Trim().ToLowerInvariant();
                    fUri = guri2;
                }
                info.Key = key;
                info.Glyph = fGlyph;
                info.Category = fCat;
                info.Action = fUri;
                info.Virtual = true;
                info.Immediate = true;
                info.Connected = true;
                info.Low = wantLow;
                if (!string.IsNullOrWhiteSpace(r.Name)) info.Name = r.Name.Trim();
                else if (string.IsNullOrEmpty(info.Name)) info.Name = TestName(fGlyph);
                if (!string.IsNullOrWhiteSpace(r.Detail)) info.Detail = r.Detail.Trim();
                else if (string.IsNullOrEmpty(info.Detail)) info.Detail = VirtualDetail(fCat, fGlyph);
                if (!string.IsNullOrWhiteSpace(r.Transport)) info.Transport = r.Transport.Trim();
                else if (string.IsNullOrEmpty(info.Transport)) info.Transport = "虚拟注入";
                // 电量：connect 显式给了就更新；未给则保留旧值（新设备为 -1）；low 必须落到 <=20 的低电值。
                if (wantLow)
                {
                    fBat = r.Battery.HasValue ? Math.Max(0, Math.Min(20, bat)) : 15;
                    info.Battery = fBat;
                }
                else if (r.Battery.HasValue) { fBat = bat; info.Battery = bat; }
                else if (!existed) { fBat = -1; info.Battery = -1; }
                else fBat = info.Battery;
                rec.Low = wantLow;
                rec.LastInjectMono = now;
                if (r.TtlMs.HasValue) rec.ExpireMono = ttl > 0 ? now + ttl : 0;
                else if (!existed) rec.ExpireMono = 0;
                if (!existed) VirtualDevs[key] = rec;
                nameOut = info.Name;
            }
            try { _wake?.Set(); } catch { }
            Log.I("DeviceHub virtual " + (wantLow ? "low" : "connect") + "：" + fGlyph + " / " + nameOut + " [" + fCat + "] battery=" + fBat + " ttl=" + ttl);
            return "device-inject " + (wantLow ? "low" : "connect") + " " + fGlyph + " " + nameOut + " key=" + key + (ttl > 0 ? " ttl=" + ttl + "ms" : "");
        }

        private static bool IsVirtualAction(string s)
        {
            string a = (s ?? "").Trim().ToLowerInvariant();
            return a == "connect" || a == "disconnect" || a == "low" || a == "lowbattery" || a == "update" || a == "remove" || a == "unplug" || a == "battery-low";
        }

        public static string ClearVirtual()
        {
            int n;
            lock (Gate) { n = VirtualDevs.Count; VirtualDevs.Clear(); }
            try { _wake?.Set(); } catch { }
            Log.I("DeviceHub virtual clear：" + n);
            return "device-virtual-clear " + n;
        }

        public static string VirtualStateJson()
        {
            int n = 0;
            var rows = new List<object>();
            long now = Environment.TickCount64;
            lock (Gate)
            {
                n = VirtualDevs.Count;
                foreach (var kv in VirtualDevs)
                {
                    var rec = kv.Value;
                    if (rec == null || rec.Info == null) continue;
                    rows.Add(new
                    {
                        key = kv.Key,
                        name = rec.Info.Name,
                        glyph = rec.Info.Glyph,
                        category = rec.Info.Category,
                        transport = rec.Info.Transport,
                        detail = rec.Info.Detail,
                        low = rec.Low,
                        battery = rec.Info.Battery,
                        ttlRemainMs = rec.ExpireMono > 0 ? Math.Max(0, rec.ExpireMono - now) : 0
                    });
                }
            }
            var o = new { count = n, devices = rows };
            return JsonSerializer.Serialize(o, new JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
        }

        public static string InventorySummary()
        {
            var live = EnumerateAll();
            var sb = new StringBuilder();
            sb.Append("present=" + live.Count);
            for (int i = 0; i < live.Count && i < 12; i++)
                sb.Append(" | ").Append(live[i].Category).Append("/").Append(live[i].Glyph).Append(":").Append(live[i].Name);
            _lastScanSummary = sb.ToString();
            return _lastScanSummary;
        }

        // 仅用于验收/演示：走正式 "device" 事件通道与同一套卡片 UI，但绝不写入真实设备 Known 状态。
        public static string EmitTest(string glyph, string action, string name = null, string detail = null)
        {
            string g = (glyph ?? "generic").Trim().ToLowerInvariant();
            string mode = string.IsNullOrWhiteSpace(action) ? "connect" : action.Trim().ToLowerInvariant();
            if (mode != "disconnect" && mode != "low" && mode != "connect") mode = "connect";
            string cat = "other";
            string uri = "";
            string nm = name, dt = detail;
            switch (g)
            {
                case "tws": case "headphone": case "speaker": cat = "audio"; uri = "ms-settings:bluetooth"; break;
                case "phone": cat = "phone"; uri = "ms-settings:mobile-devices"; break;
                case "gamepad": cat = "gamepad"; uri = "ms-settings:gaming-gamebar"; break;
                case "printer": cat = "printer"; uri = "ms-settings:printers"; break;
                case "network": cat = "networkprinter"; uri = "ms-settings:printers"; break;
                case "keyboard": case "mouse": cat = "input"; uri = g == "mouse" ? "ms-settings:mousetouchpad" : "ms-settings:typing"; break;
                case "watch": cat = "wearable"; uri = "ms-settings:bluetooth"; break;
                case "storage": cat = "storage"; uri = "ms-settings:devices"; break;
                case "hub": cat = "other"; uri = "ms-settings:devices"; break;
                default: g = string.IsNullOrEmpty(g) ? "usb" : g; cat = "other"; uri = "ms-settings:devices"; break;
            }
            bool agg = g == "hub" && mode != "disconnect";
            string aggDetail = agg ? "无线耳机 · 手机 · 游戏手柄" : dt;
            var it = new DeviceItem
            {
                Id = "test:" + g + ":" + Interlocked.Increment(ref _seq),
                Name = string.IsNullOrEmpty(nm) ? TestName(g) : nm,
                Detail = string.IsNullOrEmpty(aggDetail) ? "测试事件（非真实设备）" : aggDetail,
                Category = cat,
                Glyph = g,
                Transport = "测试",
                Action = uri,
                Connected = mode != "disconnect",
                EventKind = mode == "disconnect" ? "disconnect" : (mode == "low" ? "lowbattery" : "connect"),
                Battery = mode == "low" ? 15 : -1,
                LowBattery = mode == "low",
                Test = true,
                Seq = Interlocked.Increment(ref _seq)
            };
            if (agg)
            {
                it.Aggregate = true;
                it.Count = 3;
                it.Name = "3 台设备已连接";
                it.Glyphs = new List<string> { "tws", "phone", "gamepad" };
                it.Names = new List<string> { "无线耳机", "手机", "游戏手柄" };
            }
            if (it.EventKind == "disconnect") { it.Name = string.IsNullOrEmpty(nm) ? TestName(g) : nm; }
            try { Mods.Raise("device", it); } catch (Exception ex) { return "test raise error: " + ex.Message; }
            return "device-test " + it.EventKind + " " + g + " " + it.Name;
        }

        /// <summary>诊断：一次批入 4 个测试连接，走 EmitBatch 真实聚合路径（&gt;3 台聚合为一张卡）。</summary>
        public static string EmitTestBatch()
        {
            var glyphs = new[] { "tws", "phone", "gamepad", "keyboard" };
            var names = new[] { "无线耳机", "手机", "游戏手柄", "键盘" };
            var cats = new[] { "audio", "phone", "gamepad", "input" };
            var evs = new List<KeyValuePair<string, DeviceItem>>();
            for (int i = 0; i < glyphs.Length; i++)
            {
                var it = new DeviceItem
                {
                    Id = "testbatch:" + glyphs[i] + ":" + Interlocked.Increment(ref _seq),
                    Name = names[i], Detail = "测试事件（非真实设备）", Category = cats[i], Glyph = glyphs[i],
                    Transport = "测试", Action = "ms-settings:devices", Connected = true, EventKind = "connect",
                    Battery = -1, Test = true, Seq = Interlocked.Increment(ref _seq)
                };
                evs.Add(new KeyValuePair<string, DeviceItem>("testbatch:" + i, it));
            }
            EmitBatch(evs, false);
            return "device-test-batch 4 -> aggregate";
        }

        private static string TestName(string g)
        {
            switch (g)
            {
                case "tws": return "无线耳机";
                case "headphone": return "头戴式耳机";
                case "speaker": return "蓝牙音箱";
                case "phone": return "手机";
                case "gamepad": return "游戏手柄";
                case "printer": return "打印机";
                case "network": return "网络打印机";
                case "keyboard": return "键盘";
                case "mouse": return "鼠标";
                case "watch": return "智能手表";
                case "camera": return "摄像头";
                case "storage": return "USB 存储设备";
                case "hub": return "多设备";
                case "usb": return "USB 设备";
                case "generic": return "蓝牙设备";
                default: return "USB 设备";
            }
        }

        // ---------- Win32 ----------
        private const int CM_GETIDLIST_FILTER_PRESENT = 0x100;
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_List_SizeW")]
        private static extern int CM_Get_Device_ID_List_SizeW(out int pulLen, string pszFilter, int ulFlags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_ListW")]
        private static extern int CM_Get_Device_ID_ListW(string pszFilter, IntPtr Buffer, int BufferLen, int ulFlags);

        private const int PRINTER_ENUM_LOCAL = 0x2;
        private const int PRINTER_ENUM_CONNECTIONS = 0x4;
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PRINTER_INFO_4
        {
            public IntPtr pPrinterName;
            public IntPtr pServerName;
            public int Attributes;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PRINTER_INFO_2
        {
            public IntPtr pServerName;
            public IntPtr pPrinterName;
            public IntPtr pShareName;
            public IntPtr pPortName;
            public IntPtr pDriverName;
            public IntPtr pComment;
            public IntPtr pLocation;
            public IntPtr pDevMode;
            public IntPtr pSepFile;
            public IntPtr pPrintProcessor;
            public IntPtr pDatatype;
            public IntPtr pParameters;
            public IntPtr pSecurityDescriptor;
            public uint Attributes;
            public uint Priority;
            public uint DefaultPriority;
            public uint StartTime;
            public uint UntilTime;
            public uint Status;
            public uint cJobs;
            public uint AveragePPM;
        }
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, EntryPoint = "EnumPrintersW", SetLastError = true)]
        private static extern bool EnumPrintersW(int Flags, string Name, int Level, IntPtr pPrinterEnum, int cbBuf, out int pcbNeeded, out int pcReturned);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, EntryPoint = "OpenPrinterW", SetLastError = true)]
        private static extern bool OpenPrinterW(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, EntryPoint = "GetPrinterW", SetLastError = true)]
        private static extern bool GetPrinterW(IntPtr hPrinter, int Level, IntPtr pPrinter, int cbBuf, out int pcbNeeded);
        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool ClosePrinter(IntPtr hPrinter);

        private static class Native
        {
            [StructLayout(LayoutKind.Sequential)]
            public struct RECT { public int Left, Top, Right, Bottom; }
            [DllImport("user32.dll")]
            public static extern IntPtr GetForegroundWindow();
            [DllImport("user32.dll")]
            public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
            [DllImport("user32.dll")]
            public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        }
    }
}