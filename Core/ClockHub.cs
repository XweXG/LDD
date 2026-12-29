// File: Core/ClockHub.cs
// ui215：Windows「时钟」应用的后台镜像与控制中心。
// 读取走时钟包的 ms-alarmsService（通过包内守护助手转发，避免未打包进程被服务拒绝），
// 暂停/继续/重置计时器走 UIA（ModifyTimer 会重置并重启，不能保留暂停进度）。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

namespace LDD
{
    internal static class ClockHub
    {
        private const string PkgFamily = "Microsoft.WindowsAlarms_8wekyb3d8bbwe";
        private const string HelperVersion = "ui215-5";

        private static readonly object _reqGate = new object();
        private static readonly object _snapGate = new object();
        private static Thread _thread;
        private static volatile bool _running;
        private static ClockSnapshot _current = new ClockSnapshot();
        private static string _dir;
        private static string _helper;
        private static long _seq;
        private static long _lastPingWrite;
        private static long _lastLaunchTry;
        private static long _lastLogAt;
        private static bool _degradedLogged;

        public static ClockSnapshot Current
        {
            get { lock (_snapGate) return _current; }
        }

        public static string BridgeDir
        {
            get
            {
                if (_dir != null) return _dir;
                string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                _dir = Path.Combine(root, "LDD", "ClockBridge");
                return _dir;
            }
        }

        public static long NowFileTimeMs
        {
            get { return DateTime.UtcNow.ToFileTimeUtc() / 10000L; }
        }

        public static void Start()
        {
            if (_running) return;
            _running = true;
            Mods.Register("clock", "Windows 时钟（闹钟 / 计时器）");
            try
            {
                Directory.CreateDirectory(BridgeDir);
                foreach (var f in Directory.GetFiles(BridgeDir, "resp_*")) { try { File.Delete(f); } catch { } }
                try { File.Delete(Path.Combine(BridgeDir, "req.json")); } catch { }
                try { File.Delete(Path.Combine(BridgeDir, "req.tmp")); } catch { }
                try { File.Delete(Path.Combine(BridgeDir, "trace.log")); } catch { }
            }
            catch { }
            _thread = new Thread(PollLoop)
            {
                IsBackground = true,
                Name = "ClockHub"
            };
            _thread.Start();
        }

        public static void Stop()
        {
            _running = false;
            try { WritePing("stop"); } catch { }
        }

        // ---------- 公共格式化 ----------

        public static string FormatRemaining(long ms, bool running)
        {
            long sec = running ? (ms + 999) / 1000 : ms / 1000;
            if (sec < 0) sec = 0;
            long h = sec / 3600, m = (sec % 3600) / 60, s = sec % 60;
            return h > 0 ? string.Format("{0}:{1:00}:{2:00}", h, m, s) : string.Format("{0:00}:{1:00}", m, s);
        }

        public static string FormatRemainingWords(long ms, bool running)
        {
            long sec = running ? (ms + 999) / 1000 : ms / 1000;
            if (sec < 0) sec = 0;
            long h = sec / 3600, m = (sec % 3600) / 60, s = sec % 60;
            if (h > 0) return h + " 小时 " + m + " 分钟";
            if (m > 0) return m + " 分钟 " + s + " 秒";
            return s + " 秒";
        }

        public static string AlarmLabel(ClockAlarmItem a, DateTime now)
        {
            if (a == null) return "";
            DateTime cand = now.Date.AddHours(a.Hour).AddMinutes(a.Minute);
            if (cand <= now) cand = cand.AddDays(1);
            string day = cand.Date == now.Date ? "今天" : (cand.Date == now.Date.AddDays(1) ? "明天" : "周" + "日一二三四五六"[(int)cand.DayOfWeek]);
            string name = string.IsNullOrWhiteSpace(a.Name) ? "" : " · " + a.Name.Trim();
            return string.Format("{0:00}:{1:00} {2}{3}", a.Hour, a.Minute, day, name);
        }

        // ---------- 轮询与桥 ----------

        private static void PollLoop()
        {
            bool first = true;
            while (_running)
            {
                try
                {
                    EnsureHelper();
                    EnsureDaemon();
                    KeepAlive();

                    var timersJson = Request("GetAllTimers", null, 1600);
                    var alarmsJson = Request("GetAllAlarms", null, 1600);
                    bool timersOk = timersJson.HasValue;
                    bool alarmsOk = alarmsJson.HasValue;
                    if (timersOk || alarmsOk)
                    {
                        ClockSnapshot snap = Current;
                        var next = new ClockSnapshot { AtMonoMs = Environment.TickCount64 };
                        next.Timers = snap.Timers;
                        next.Alarms = snap.Alarms;
                        next.RingingTimerIds = snap.RingingTimerIds;
                        next.RingingAlarmIds = snap.RingingAlarmIds;
                        if (timersOk) next.Timers = ParseTimers(timersJson.Value);
                        if (alarmsOk) next.Alarms = ParseAlarms(alarmsJson.Value);

                        var ringT = Request("GetAllRingingTimers", null, 1200);
                        var ringA = Request("GetAllRingingAlarms", null, 1200);
                        var rt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var ra = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if (ringT.HasValue)
                        {
                            // 只信任 Windows 时钟服务自己的响铃状态表：计时器到点后即便
                            // GetAllTimers 里还保留着「已完成」的旧 CurrentStartTime，只要不在
                            // 响铃表里就说明已经关闭/自然结束，不能误报成一直在响。
                            foreach (var t in ParseTimers(ringT.Value))
                                if (!t.IsStopped) rt.Add(t.Id);
                        }
                        else rt = new HashSet<string>(snap.RingingTimerIds, StringComparer.OrdinalIgnoreCase);
                        if (ringA.HasValue)
                        {
                            foreach (var a in ParseAlarms(ringA.Value)) ra.Add(a.Id);
                        }
                        else ra = new HashSet<string>(snap.RingingAlarmIds, StringComparer.OrdinalIgnoreCase);
                        next.RingingTimerIds = rt;
                        next.RingingAlarmIds = ra;

                        bool changed = first || SnapshotSig(next) != SnapshotSig(snap);
                        lock (_snapGate) _current = next;
                        if (changed)
                        {
                            first = false;
                            Mods.Set("clock", MState.Ready, timersOk && alarmsOk ? "已连接 Windows 时钟服务" : "部分数据读取失败，保留上次结果");
                            Mods.Raise("clock", next);
                        }
                        _degradedLogged = false;
                    }
                    else
                    {
                        if (!_degradedLogged || Environment.TickCount64 - _lastLogAt > 15000)
                        {
                            _degradedLogged = true;
                            _lastLogAt = Environment.TickCount64;
                            Log.W("ClockHub：暂时读不到 Windows 时钟服务，稍后重试");
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (Environment.TickCount64 - _lastLogAt > 10000)
                    {
                        _lastLogAt = Environment.TickCount64;
                        Log.W("ClockHub 轮询异常：" + ex.Message);
                    }
                }
                Thread.Sleep(750);
            }
        }

        private static string SnapshotSig(ClockSnapshot s)
        {
            var sb = new StringBuilder();
            if (s.Timers != null)
                foreach (var t in s.Timers)
                    sb.Append("T").Append(t.Id).Append('|').Append(t.IsRunning ? 1 : 0).Append(t.IsPaused ? 1 : 0)
                      .Append('|').Append(t.InitialMs).Append('|').Append((long)Math.Round(t.TimeRemainingAtLastPause))
                      .Append('|').Append(t.StartFileTimeMs).Append(';');
            if (s.Alarms != null)
                foreach (var a in s.Alarms)
                    sb.Append("A").Append(a.Id).Append('|').Append(a.IsEnabled ? 1 : 0).Append('|').Append(a.Hour)
                      .Append(':').Append(a.Minute).Append('|').Append(a.Name).Append(';');
            foreach (var id in s.RingingTimerIds ?? new HashSet<string>()) sb.Append("RT").Append(id).Append(';');
            foreach (var id in s.RingingAlarmIds ?? new HashSet<string>()) sb.Append("RA").Append(id).Append(';');
            return sb.ToString();
        }

        private static void EnsureHelper()
        {
            try
            {
                Directory.CreateDirectory(BridgeDir);
                if (_helper != null && File.Exists(_helper) && File.Exists(Path.Combine(BridgeDir, "helper.ver")) &&
                    File.ReadAllText(Path.Combine(BridgeDir, "helper.ver")).Trim() == HelperVersion)
                    return;
                _helper = Path.Combine(BridgeDir, "alarmsvc.exe");
                bool extracted = false;
                try
                {
                    using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("LDD.alarmsvc.exe"))
                    {
                        if (s != null)
                        {
                            string tmp = _helper + ".tmp";
                            using (var fs = File.Create(tmp)) s.CopyTo(fs);
                            try { File.Delete(_helper); } catch { }
                            File.Move(tmp, _helper, true);
                            extracted = true;
                        }
                    }
                }
                catch (Exception ex) { Log.W("ClockHub 释放助手失败：" + ex.Message); }
                if (!extracted)
                {
                    string beside = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath ?? Application.ExecutablePath) ?? "", "alarmsvc.exe");
                    if (File.Exists(beside))
                    {
                        try { File.Copy(beside, _helper, true); extracted = true; } catch { }
                    }
                }
                if (extracted) File.WriteAllText(Path.Combine(BridgeDir, "helper.ver"), HelperVersion);
                else if (_helper != null && !File.Exists(_helper)) _helper = null;
            }
            catch (Exception ex) { Log.W("ClockHub 准备助手异常：" + ex.Message); }
        }

        private static void WritePing(string tag)
        {
            string p = Path.Combine(BridgeDir, "ping.txt");
            string text = tag + ":" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            for (int i = 0; i < 6; i++)
            {
                try { File.WriteAllText(p, text); _lastPingWrite = Environment.TickCount64; return; }
                catch { Thread.Sleep(18); }
            }
        }

        private static bool DaemonReady()
        {
            try
            {
                string ready = Path.Combine(BridgeDir, "ready.txt");
                string hb = Path.Combine(BridgeDir, "heartbeat.txt");
                if (!File.Exists(ready) || !File.Exists(hb)) return false;
                long ts;
                if (!long.TryParse(File.ReadAllText(hb).Trim(), out ts)) return false;
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                return now - ts < 3500;
            }
            catch { return false; }
        }

        private static void EnsureDaemon()
        {
            if (DaemonReady())
            {
                KeepAlive();
                return;
            }
            long now = Environment.TickCount64;
            if (now - _lastLaunchTry < 4500) return;
            _lastLaunchTry = now;
            if (_helper == null || !File.Exists(_helper)) return;
            try
            {
                WritePing("boot");
                try { File.Delete(Path.Combine(BridgeDir, "ready.txt")); } catch { }
                string script = Path.Combine(BridgeDir, "launch.ps1");
                string q = "'" + _helper.Replace("'", "''") + "'";
                string qd = "'--serve \"" + BridgeDir.Replace("'", "''") + "\"'";
                string ps = "$ErrorActionPreference='Stop'\r\n" +
                            "try {\r\n" +
                            "  Invoke-CommandInDesktopPackage -PackageFamilyName '" + PkgFamily + "' -AppId 'App' -Command " + q + " -Args " + qd + " -PreventBreakaway | Out-Null\r\n" +
                            "} catch { $_.Exception.Message | Out-File -Encoding utf8 '" + Path.Combine(BridgeDir, "launch_err.txt").Replace("'", "''") + "' }\r\n";
                File.WriteAllText(script, ps, new UTF8Encoding(false));
                var psi = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                var p = Process.Start(psi);
                try { p?.WaitForExit(2500); } catch { }
                Thread.Sleep(300);
            }
            catch (Exception ex)
            {
                if (Environment.TickCount64 - _lastLogAt > 10000)
                {
                    _lastLogAt = Environment.TickCount64;
                    Log.W("ClockHub 启动后台助手失败：" + ex.Message);
                }
            }
        }

        private static void KeepAlive()
        {
            if (Environment.TickCount64 - _lastPingWrite > 8000)
            {
                try { WritePing("hb"); } catch { }
            }
        }

        private static JsonElement? Request(string command, Dictionary<string, string> args, int timeoutMs)
        {
            lock (_reqGate)
            {
                try
                {
                    Directory.CreateDirectory(BridgeDir);
                    string id = Environment.ProcessId + "_" + Interlocked.Increment(ref _seq);
                    var payload = new Dictionary<string, object> { ["id"] = id, ["command"] = command };
                    if (args != null && args.Count > 0) payload["args"] = args;
                    string reqPath = Path.Combine(BridgeDir, "req.json");
                    string tmp = Path.Combine(BridgeDir, "req.tmp");
                    bool written = false;
                    for (int i = 0; i < 6 && !written; i++)
                    {
                        try
                        {
                            File.WriteAllText(tmp, JsonSerializer.Serialize(payload), new UTF8Encoding(false));
                            File.Move(tmp, reqPath, true);
                            written = true;
                        }
                        catch { Thread.Sleep(18); }
                    }
                    if (!written) return null;
                    string respPath = Path.Combine(BridgeDir, "resp_" + id + ".json");
                    long deadline = Environment.TickCount64 + Math.Max(300, timeoutMs);
                    while (Environment.TickCount64 < deadline)
                    {
                        if (File.Exists(respPath))
                        {
                            string text = "";
                            try { text = File.ReadAllText(respPath); } catch { }
                            try { File.Delete(respPath); } catch { }
                            if (text.Length > 0)
                            {
                                using (var doc = JsonDocument.Parse(text))
                                {
                                    var root = doc.RootElement.Clone();
                                    if (root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True)
                                    {
                                        if (root.TryGetProperty("values", out var vals) && vals.ValueKind == JsonValueKind.Object)
                                        {
                                            foreach (var prop in vals.EnumerateObject())
                                            {
                                                if (prop.Name.EndsWith("Json", StringComparison.OrdinalIgnoreCase) &&
                                                    prop.Value.ValueKind == JsonValueKind.String)
                                                {
                                                    string raw = prop.Value.GetString() ?? "";
                                                    if (raw.Length > 0)
                                                    {
                                                        try
                                                        {
                                                            using (var inner = JsonDocument.Parse(raw))
                                                                return inner.RootElement.Clone();
                                                        }
                                                        catch { }
                                                    }
                                                }
                                            }
                                        }
                                        return null;
                                    }
                                    return null;
                                }
                            }
                        }
                        Thread.Sleep(25);
                    }
                }
                catch (Exception ex)
                {
                    if (Environment.TickCount64 - _lastLogAt > 10000)
                    {
                        _lastLogAt = Environment.TickCount64;
                        Log.W("ClockHub 请求失败 " + command + "：" + ex.Message);
                    }
                }
                return null;
            }
        }

        private static List<ClockTimerItem> ParseTimers(JsonElement root)
        {
            var list = new List<ClockTimerItem>();
            JsonElement arr;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Timers", out var ts)) arr = ts;
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Timer", out var single))
            {
                arr = default;
                AddTimer(list, single);
                return list;
            }
            else if (root.ValueKind == JsonValueKind.Array) arr = root;
            else return list;
            if (arr.ValueKind == JsonValueKind.Array)
                foreach (var el in arr.EnumerateArray()) AddTimer(list, el);
            return list;
        }

        private static void AddTimer(List<ClockTimerItem> list, JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object) return;
            var t = new ClockTimerItem();
            t.Id = Str(e, "ID");
            t.Name = Str(e, "Name");
            t.InitialMs = Long(e, "InitialTime");
            t.CurrentStartTime = Str(e, "CurrentStartTime");
            if (string.IsNullOrEmpty(t.CurrentStartTime)) t.CurrentStartTime = "0";
            t.TimeRemainingAtLastPause = Double(e, "TimeRemainingAtLastPause");
            long start;
            if (long.TryParse(t.CurrentStartTime, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out start))
                t.StartFileTimeMs = start;
            if (t.Id.Length > 0) list.Add(t);
        }

        private static List<ClockAlarmItem> ParseAlarms(JsonElement root)
        {
            var list = new List<ClockAlarmItem>();
            JsonElement arr;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Alarms", out var al)) arr = al;
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Alarm", out var single))
            {
                AddAlarm(list, single);
                return list;
            }
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("ID", out _))
            {
                AddAlarm(list, root);
                return list;
            }
            else if (root.ValueKind == JsonValueKind.Array) arr = root;
            else return list;
            if (arr.ValueKind == JsonValueKind.Array)
                foreach (var el in arr.EnumerateArray()) AddAlarm(list, el);
            return list;
        }

        private static void AddAlarm(List<ClockAlarmItem> list, JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object) return;
            var a = new ClockAlarmItem();
            a.Id = Str(e, "ID");
            a.Name = Str(e, "Name");
            a.Hour = (int)Long(e, "Hour");
            a.Minute = (int)Long(e, "Minute");
            a.IsEnabled = Bool(e, "IsEnabled");
            a.IsRecurring = Bool(e, "IsRecurring");
            a.SnoozeInterval = (int)Long(e, "SnoozeInterval");
            if (a.SnoozeInterval <= 0) a.SnoozeInterval = 10;
            a.DaySet = (int)Long(e, "DaySet");
            if (a.Id.Length > 0) list.Add(a);
        }

        private static string Str(JsonElement e, string name)
        {
            JsonElement v;
            if (e.TryGetProperty(name, out v))
            {
                if (v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
                if (v.ValueKind == JsonValueKind.Number) return v.ToString();
            }
            return "";
        }

        private static long Long(JsonElement e, string name)
        {
            JsonElement v;
            if (e.TryGetProperty(name, out v))
            {
                long n;
                if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out n)) return n;
                double d;
                if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out d)) return (long)Math.Round(d);
                if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out n)) return n;
            }
            return 0;
        }

        private static double Double(JsonElement e, string name)
        {
            JsonElement v;
            if (e.TryGetProperty(name, out v))
            {
                double d;
                if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out d)) return d;
                if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(),
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) return d;
            }
            return 0;
        }

        private static bool Bool(JsonElement e, string name)
        {
            JsonElement v;
            if (e.TryGetProperty(name, out v))
            {
                if (v.ValueKind == JsonValueKind.True) return true;
                if (v.ValueKind == JsonValueKind.False) return false;
                if (v.ValueKind == JsonValueKind.Number) return v.GetInt32() != 0;
                if (v.ValueKind == JsonValueKind.String) return string.Equals(v.GetString(), "true", StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        private static string TimerJson(ClockTimerItem t)
        {
            var o = new Dictionary<string, object>
            {
                ["Version"] = 2,
                ["ID"] = t.Id,
                ["Name"] = t.Name ?? "",
                ["CurrentStartTime"] = string.IsNullOrEmpty(t.CurrentStartTime) ? "0" : t.CurrentStartTime,
                ["InitialTime"] = t.InitialMs,
                ["TimeRemainingAtLastPause"] = t.TimeRemainingAtLastPause
            };
            return JsonSerializer.Serialize(o);
        }

        private static string AlarmJson(ClockAlarmItem a)
        {
            var o = new Dictionary<string, object>
            {
                ["Version"] = 2,
                ["ID"] = a.Id,
                ["Name"] = a.Name ?? "",
                ["Hour"] = a.Hour,
                ["Minute"] = a.Minute,
                ["IsEnabled"] = a.IsEnabled,
                ["IsRecurring"] = a.IsRecurring,
                ["SnoozeInterval"] = a.SnoozeInterval <= 0 ? 10 : a.SnoozeInterval,
                ["DaySet"] = a.DaySet
            };
            return JsonSerializer.Serialize(o);
        }

        private static void WakePoll()
        {
            // 轮询 750ms 内会读到新状态；控制动作直接触发一次快速刷新。
            try { var _ = Request("GetAllTimers", null, 800); } catch { }
        }

        // ---------- 对外控制（均异步，不阻塞 UI 线程） ----------

        public static void ToggleTimer(ClockTimerItem t)
        {
            if (t == null || string.IsNullOrEmpty(t.Id)) return;
            string name = t.Name ?? "";
            long expectMs = t.RemainingMs(NowFileTimeMs);
            bool running = t.IsRunning;
            RunControl("切换计时器", () =>
            {
                bool ok = UiaTimerAction(name, running ? "pause" : "resume", expectMs);
                Log.I("ClockHub 计时器 " + (running ? "暂停" : "继续") + " " + name + " -> " + ok);
            });
        }

        public static void ResetTimer(ClockTimerItem t)
        {
            if (t == null || string.IsNullOrEmpty(t.Id)) return;
            string name = t.Name ?? "";
            long expectMs = t.RemainingMs(NowFileTimeMs);
            RunControl("重置计时器", () =>
            {
                bool ok = UiaTimerAction(name, "reset", expectMs);
                Log.I("ClockHub 计时器重置 " + name + " -> " + ok);
            });
        }

        public static void DismissTimer(ClockTimerItem t)
        {
            if (t == null || string.IsNullOrEmpty(t.Id)) return;
            RunControl("关闭计时器响铃", () =>
            {
                string js = TimerJson(t);
                var r = Request("DismissTimer", new Dictionary<string, string> { ["TimerJson"] = js }, 1500);
                Log.I("ClockHub DismissTimer " + t.Name + " -> " + (r.HasValue ? "ok" : "fail"));
            });
        }

        public static void ToggleAlarm(ClockAlarmItem a)
        {
            if (a == null || string.IsNullOrEmpty(a.Id)) return;
            var copy = new ClockAlarmItem
            {
                Id = a.Id, Name = a.Name, Hour = a.Hour, Minute = a.Minute,
                IsEnabled = !a.IsEnabled, IsRecurring = a.IsRecurring,
                SnoozeInterval = a.SnoozeInterval, DaySet = a.DaySet
            };
            RunControl("切换闹钟", () =>
            {
                var r = Request("ModifyAlarm", new Dictionary<string, string> { ["AlarmJson"] = AlarmJson(copy) }, 1500);
                Log.I("ClockHub ModifyAlarm " + copy.Name + " enabled=" + copy.IsEnabled + " -> " + (r.HasValue ? "ok" : "fail"));
            });
        }

        public static void SnoozeAlarm(ClockAlarmItem a)
        {
            if (a == null || string.IsNullOrEmpty(a.Id)) return;
            RunControl("闹钟稍后提醒", () =>
            {
                var r = Request("SnoozeAlarm", new Dictionary<string, string> { ["AlarmJson"] = AlarmJson(a) }, 1500);
                Log.I("ClockHub SnoozeAlarm " + a.Name + " -> " + (r.HasValue ? "ok" : "fail"));
            });
        }

        public static void DismissAlarm(ClockAlarmItem a)
        {
            if (a == null || string.IsNullOrEmpty(a.Id)) return;
            RunControl("关闭闹钟响铃", () =>
            {
                var r = Request("DismissAlarm", new Dictionary<string, string> { ["AlarmJson"] = AlarmJson(a) }, 1500);
                Log.I("ClockHub DismissAlarm " + a.Name + " -> " + (r.HasValue ? "ok" : "fail"));
            });
        }

        private static void RunControl(string why, Action action)
        {
            try
            {
                var th = new Thread(() =>
                {
                    try { action(); } catch (Exception ex) { Log.W("ClockHub " + why + " 失败：" + ex.Message); }
                    try { Thread.Sleep(350); WakePoll(); } catch { }
                }) { IsBackground = true, Name = "ClockHub.Ctl" };
                th.Start();
            }
            catch (Exception ex) { Log.W("ClockHub 启动控制失败：" + ex.Message); }
        }

        // ---------- UIA：暂停 / 继续 / 重置 ----------

        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        private const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

        private static IntPtr FindClockWindow()
        {
            string[] names = { "ApplicationFrameHost", "Time", "Clock" };
            foreach (var n in names)
            {
                Process[] ps;
                try { ps = Process.GetProcessesByName(n); } catch { continue; }
                foreach (var p in ps)
                {
                    try
                    {
                        if (p.MainWindowHandle != IntPtr.Zero)
                        {
                            string title = p.MainWindowTitle ?? "";
                            if (title == "时钟" || title.Equals("Clock", StringComparison.OrdinalIgnoreCase))
                                return p.MainWindowHandle;
                        }
                    }
                    catch { }
                }
            }
            // 兜底：枚举所有顶层窗口按标题找（AFH 主窗口标题可能滞后一拍）。
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h)) return true;
                int len = GetWindowTextLength(h);
                if (len <= 0 || len > 64) return true;
                var sb = new StringBuilder(len + 2);
                GetWindowText(h, sb, sb.Capacity);
                string t = sb.ToString();
                if (t == "时钟")
                {
                    found = h;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hWnd);

        private static bool UiaTimerAction(string timerName, string action, long expectMs)
        {
            IntPtr hwnd = FindClockWindow();
            bool openedByUs = false;
            if (hwnd == IntPtr.Zero)
            {
                openedByUs = true;
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe",
                        @"shell:AppsFolder\" + PkgFamily + "!App")
                    { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
                }
                catch (Exception ex) { Log.W("ClockHub 打开时钟失败：" + ex.Message); return false; }
                long dl = Environment.TickCount64 + 6500;
                while (Environment.TickCount64 < dl)
                {
                    Thread.Sleep(220);
                    hwnd = FindClockWindow();
                    if (hwnd != IntPtr.Zero) break;
                }
                if (hwnd == IntPtr.Zero) { Log.W("ClockHub 找不到时钟窗口"); return false; }
                // 打开后先藏到屏幕外渲染：UIA 树仍完整，不闪窗抢焦点。
                SetWindowPos(hwnd, IntPtr.Zero, -30000, -30000, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                Thread.Sleep(900);
            }
            else
            {
                if (IsIconic(hwnd))
                {
                    ShowWindow(hwnd, 4); // SW_SHOWNOACTIVATE
                    Thread.Sleep(350);
                }
            }
            bool ok = false;
            try
            {
                ok = UiaTimerCore(hwnd, timerName, action, expectMs);
            }
            catch (Exception ex) { Log.W("ClockHub UIA 操作异常：" + ex.Message); }
            finally
            {
                if (openedByUs)
                {
                    try { PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero); } catch { }
                }
            }
            return ok;
        }

        private static bool UiaTimerCore(IntPtr hwnd, string timerName, string action, long expectMs)
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root == null) return false;
            // 1) 切到「计时器」页
            try
            {
                var tab = root.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "TimerButton"));
                if (tab == null)
                    tab = root.FindFirst(TreeScope.Descendants,
                        new AndCondition(
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                            new PropertyCondition(AutomationElement.NameProperty, "计时器")));
                if (tab != null)
                {
                    object sp;
                    if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out sp))
                    {
                        var sel = (SelectionItemPattern)sp;
                        if (!sel.Current.IsSelected) { sel.Select(); Thread.Sleep(350); }
                    }
                    else
                    {
                        object ip;
                        if (tab.TryGetCurrentPattern(InvokePattern.Pattern, out ip))
                        {
                            ((InvokePattern)ip).Invoke();
                            Thread.Sleep(350);
                        }
                    }
                }
            }
            catch { }
            Thread.Sleep(260);

            long expSec = expectMs / 1000;
            for (int scroll = 0; scroll < 14; scroll++)
            {
                root = AutomationElement.FromHandle(hwnd);
                if (root == null) return false;
                var cards = root.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "TimerViewGrid"));
                AutomationElement best = null;
                double bestScore = double.MaxValue;
                if (cards != null)
                {
                    for (int i = 0; i < cards.Count; i++)
                    {
                        var c = cards[i];
                        string nm = "";
                        try { nm = (c.Current.Name ?? "").Trim(); } catch { continue; }
                        if (nm.Length == 0) continue;
                        bool nameMatch = string.IsNullOrEmpty(timerName) || nm.Contains(timerName);
                        if (!nameMatch && timerName.Length > 0 && nm.Contains("编辑计时器，" + timerName + "，")) nameMatch = true;
                        if (!nameMatch) continue;
                        bool runningCard = nm.Contains("正在运行");
                        bool pausedCard = nm.Contains("已暂停");
                        bool matchState = action == "pause" ? runningCard
                            : (action == "resume" ? pausedCard : (runningCard || pausedCard));
                        if (!matchState) continue;
                        double score = 0;
                        string remText = nm;
                        int ri = nm.IndexOf("，剩余", StringComparison.Ordinal);
                        if (ri > 0)
                        {
                            int cut = nm.LastIndexOf('，', ri - 1);
                            if (cut > 0) remText = nm.Substring(cut + 1, ri - cut - 1);
                        }
                        long cardSec = ParseWordsSec(remText);
                        score = Math.Abs(cardSec - expSec);
                        if (score < bestScore) { bestScore = score; best = c; }
                    }
                }
                if (best != null)
                {
                    try
                    {
                        object sip;
                        if (best.TryGetCurrentPattern(ScrollItemPattern.Pattern, out sip))
                        {
                            ((ScrollItemPattern)sip).ScrollIntoView();
                            Thread.Sleep(260);
                        }
                        // ScrollIntoView 后元素可能被回收，按相同条件重新取一次。
                        root = AutomationElement.FromHandle(hwnd);
                        var fresh = root.FindAll(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.AutomationIdProperty, "TimerViewGrid"));
                        AutomationElement target = null;
                        double bs = double.MaxValue;
                        if (fresh != null)
                        {
                            for (int i = 0; i < fresh.Count; i++)
                            {
                                string nm = "";
                                try { nm = (fresh[i].Current.Name ?? "").Trim(); } catch { continue; }
                                if (nm.Length == 0 || (!string.IsNullOrEmpty(timerName) && !nm.Contains(timerName))) continue;
                                bool runningCard = nm.Contains("正在运行");
                                bool pausedCard = nm.Contains("已暂停");
                                bool matchState = action == "pause" ? runningCard : (action == "resume" ? pausedCard : (runningCard || pausedCard));
                                if (!matchState) continue;
                                string remText = nm;
                                int ri = nm.IndexOf("，剩余", StringComparison.Ordinal);
                                if (ri > 0) { int cut = nm.LastIndexOf('，', ri - 1); if (cut > 0) remText = nm.Substring(cut + 1, ri - cut - 1); }
                                double sc = Math.Abs(ParseWordsSec(remText) - expSec);
                                if (sc < bs) { bs = sc; target = fresh[i]; }
                            }
                        }
                        if (target == null) target = best;
                        string btnId = action == "reset" ? "TimerResetButton" : "TimerPlayPauseButton";
                        var btn = target.FindFirst(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.AutomationIdProperty, btnId));
                        if (btn != null && btn.Current.IsEnabled)
                        {
                            object ip;
                            if (btn.TryGetCurrentPattern(InvokePattern.Pattern, out ip))
                            {
                                ((InvokePattern)ip).Invoke();
                                Thread.Sleep(280);
                                return true;
                            }
                        }
                        Log.W("ClockHub 找不到可用的计时器按钮 " + btnId + "（" + action + "）");
                        return false;
                    }
                    catch (Exception ex) { Log.W("ClockHub 计时器按钮失败：" + ex.Message); return false; }
                }
                // 目标不在当前视口：滚动列表逐步找
                bool scrolled = false;
                try
                {
                    var sv = root.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.AutomationIdProperty, "TimerScrollViewer"));
                    AutomationElement scrollEl = sv;
                    if (scrollEl != null)
                    {
                        object sp;
                        if (!scrollEl.TryGetCurrentPattern(ScrollPattern.Pattern, out sp))
                        {
                            scrollEl = root.FindFirst(TreeScope.Descendants,
                                new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty, true));
                        }
                        if (scrollEl != null && scrollEl.TryGetCurrentPattern(ScrollPattern.Pattern, out sp))
                        {
                            var spat = (ScrollPattern)sp;
                            if (spat.Current.VerticallyScrollable)
                            {
                                spat.SetScrollPercent(ScrollPattern.NoScroll,
                                    Math.Min(100, spat.Current.VerticalScrollPercent + 18));
                                scrolled = true;
                                Thread.Sleep(260);
                            }
                        }
                    }
                }
                catch { }
                if (!scrolled) break;
            }
            Log.W("ClockHub 未在时钟列表中找到计时器 " + timerName + "（" + action + "）");
            return false;
        }

        private static long ParseWordsSec(string s)
        {
            if (string.IsNullOrEmpty(s)) return -1;
            long total = 0;
            int i = 0;
            while (i < s.Length)
            {
                int j = i;
                while (j < s.Length && (char.IsDigit(s[j]) || s[j] == '.')) j++;
                if (j > i)
                {
                    double num;
                    if (double.TryParse(s.Substring(i, j - i), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out num))
                    {
                        int k = j;
                        while (k < s.Length && s[k] == ' ') k++;
                        if (k < s.Length && s[k] == '小') total += (long)Math.Round(num * 3600);
                        else if (k < s.Length && s[k] == '分') total += (long)Math.Round(num * 60);
                        else if (k < s.Length && s[k] == '秒') total += (long)Math.Round(num);
                    }
                    i = j;
                }
                else i++;
            }
            return total;
        }
    }
}