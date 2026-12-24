// File: Perf/PerfHub.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;

namespace LDD
{
    internal static class PerfHub
    {
        internal class Plan { public string Guid; public string Name; }

        private static readonly List<Plan> _plans = new List<Plan>();
        private static readonly Dictionary<int, (string name, uint cls)> _orig = new Dictionary<int, (string, uint)>();
        private static bool _running;
        private static IntPtr _nvGpu = IntPtr.Zero;
        private static bool _nvReady;
        private static PerfItem _last = new PerfItem();
        private static ulong _prevIdle, _prevKernel, _prevUser;

        private static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "381b4222-f694-41f0-9685-ff5bb260df2e", "平衡" },
            { "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "高性能" },
            { "a1841308-3541-4fab-bc81-f71556f20b4a", "节能" },
            { "e9a42b02-d5df-448d-aa00-03f14749eb61", "卓越性能" }
        };

        // 注册表里的隐藏“叠加方案”（电源模式滑块使用），不出现在 powercfg /list 里，普通用户选了也没意义。
        private static readonly HashSet<string> HiddenOverlay = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "3af9b8d9-7c97-431d-ad78-34a8bfea439f", // High Performance Overlay
            "961cc777-2547-4f9d-8174-7d86181b8a7a", // Better Battery-life Overlay
            "ded574b5-45a0-4f42-8737-46345c09c238"  // Max Performance Overlay
        };

        // 固定展示顺序：平衡 → 高性能 → 节能 → 卓越性能 → 其余按名称
        private static readonly string[] KnownOrder =
        {
            "381b4222-f694-41f0-9685-ff5bb260df2e",
            "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
            "a1841308-3541-4fab-bc81-f71556f20b4a",
            "e9a42b02-d5df-448d-aa00-03f14749eb61"
        };

        /// <summary>把 GUID 统一成小写 "d" 格式（注册表值是大写、子键名是小写，之前大小写敏感比较导致永远匹配不上）。</summary>
        internal static string NormalizeGuid(string guid)
        {
            if (string.IsNullOrWhiteSpace(guid)) return "";
            return Guid.TryParse(guid.Trim(), out var g) ? g.ToString("D") : guid.Trim().ToLowerInvariant();
        }

        public static IReadOnlyList<Plan> Plans => _plans;
        public static PerfItem Last => _last;

        public static void Start()
        {
            Mods.Register("power", "整机性能调度", true);
            try
            {
                LoadPlans();
                _nvReady = InitNvml();
                Mods.Set("power", MState.Ready);
            }
            catch (Exception ex)
            {
                Mods.Set("power", MState.Faulted, ex.Message);
                Log.E("性能模块启动失败：" + ex.Message);
            }
            RollbackLeftover();
            _running = true;
            new Thread(Loop) { IsBackground = true, Name = "LDD-Perf" }.Start();
        }

        private static string FriendlyNameOf(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            raw = raw.Trim();
            if (raw[0] != '@') return raw;
            try
            {
                var sb = new StringBuilder(512);
                if (Nat.SHLoadIndirectString(raw, sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0) return sb.ToString();
            }
            catch { }
            // 解析失败时退回 "@...dll,-15,Balanced" 这种回退段里的英文名
            int comma = raw.LastIndexOf(',');
            return comma >= 0 && comma + 1 < raw.Length ? raw.Substring(comma + 1).Trim() : raw;
        }

        private static void LoadPlans()
        {
            _plans.Clear();
            try
            {
                using (var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes"))
                {
                    if (root != null)
                    {
                        foreach (var key in root.GetSubKeyNames())
                        {
                            if (!Guid.TryParse(key, out var g)) continue;
                            string id = g.ToString("D"); // 子键名统一转小写规范格式
                            if (HiddenOverlay.Contains(id)) continue;
                            string name = null;
                            try
                            {
                                using (var sub = root.OpenSubKey(key))
                                    if (sub != null) name = FriendlyNameOf(sub.GetValue("FriendlyName") as string);
                            }
                            catch { }
                            // 系统自带四档用固定中文名，其余（自建方案）用注册表里的本地化名称
                            if (Known.TryGetValue(id, out var knownName)) name = knownName;
                            if (string.IsNullOrWhiteSpace(name)) name = id;
                            _plans.Add(new Plan { Guid = id, Name = name });
                        }
                    }
                }
            }
            catch (Exception ex) { Log.W("读取电源计划失败：" + ex.Message); }
            if (_plans.Count == 0)
                foreach (var kv in Known) _plans.Add(new Plan { Guid = NormalizeGuid(kv.Key), Name = kv.Value });
            int Order(Plan p)
            {
                for (int i = 0; i < KnownOrder.Length; i++)
                    if (string.Equals(KnownOrder[i], p.Guid, StringComparison.OrdinalIgnoreCase)) return i;
                return KnownOrder.Length;
            }
            _plans.Sort((a, b) =>
            {
                int c = Order(a).CompareTo(Order(b));
                return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
            });
        }

        public static string ActivePlanGuid()
        {
            // 优先走 PowrProf：PowerSetActiveScheme 之后立刻反映最新值，且返回的是规范 GUID。
            try
            {
                if (Nat.PowerGetActiveScheme(IntPtr.Zero, out IntPtr p) == 0 && p != IntPtr.Zero)
                {
                    try { return Marshal.PtrToStructure<Guid>(p).ToString("D"); }
                    finally { Marshal.FreeHGlobal(p); }
                }
            }
            catch { }
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes"))
                {
                    string n = NormalizeGuid(k?.GetValue("ActivePowerScheme") as string);
                    if (n.Length > 0) return n;
                }
            }
            catch { }
            return "";
        }

        public static bool SetPlan(string guid)
        {
            try
            {
                if (!Guid.TryParse(guid, out var g)) { Log.W("切换电源计划失败：GUID 无效 " + guid); return false; }
                if (HiddenOverlay.Contains(g.ToString("D"))) { Log.W("拒绝切换到隐藏叠加方案 " + g.ToString("D")); return false; }
                int hr = Nat.PowerSetActiveScheme(IntPtr.Zero, ref g);
                Log.I("切换电源计划 " + g.ToString("D") + " hr=" + hr);
                if (hr != 0) return false;
                string id = g.ToString("D");
                foreach (var p in _plans)
                    if (string.Equals(p.Guid, id, StringComparison.OrdinalIgnoreCase)) { _last.Plan = p.Name; break; }
                return true;
            }
            catch (Exception ex) { Log.E("切换电源计划失败：" + ex.Message); return false; }
        }

        private static bool InitNvml()
        {
            try
            {
                if (Nat.NvmlInit() != 0) return false;
                if (Nat.NvmlDeviceGetCount(out uint n) != 0 || n == 0) return false;
                if (Nat.NvmlDeviceGetHandleByIndex(0, out _nvGpu) != 0) return false;
                return true;
            }
            catch { return false; }
        }

        private static void Loop()
        {
            while (_running)
            {
                try
                {
                    _last.Cpu = Cpu();
                    _last.Ram = Ram();
                    _last.Gpu = Gpu(out int temp);
                    _last.Temp = temp;
                    var sp = Battery();
                    _last.Battery = sp.Item1;
                    _last.Ac = sp.Item2;
                    string ag = ActivePlanGuid();
                    foreach (var p in _plans) if (string.Equals(p.Guid, ag, StringComparison.OrdinalIgnoreCase)) _last.Plan = p.Name;
                    Mods.Raise("perf", _last);
                }
                catch (Exception ex) { Log.W("性能采样失败：" + ex.Message); }
                Thread.Sleep(1000);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMSTAT { public uint Length; public uint MemoryLoad; public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual; }
        [DllImport("kernel32.dll")]
        private static extern void GlobalMemoryStatusEx(ref MEMSTAT s);
        [DllImport("kernel32.dll")]
        private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

        private static int Ram()
        {
            var m = new MEMSTAT { Length = (uint)Marshal.SizeOf<MEMSTAT>() };
            GlobalMemoryStatusEx(ref m);
            return (int)m.MemoryLoad;
        }

        private static int Cpu()
        {
            if (!GetSystemTimes(out ulong idle, out ulong kernel, out ulong user)) return -1;
            if (_prevKernel == 0) { _prevIdle = idle; _prevKernel = kernel; _prevUser = user; return -1; }
            ulong di = idle - _prevIdle, dk = kernel - _prevKernel, du = user - _prevUser;
            _prevIdle = idle; _prevKernel = kernel; _prevUser = user;
            ulong total = dk + du;
            if (total == 0) return 0;
            return (int)Math.Round((total - di) * 100.0 / total);
        }

        private static int Gpu(out int temp)
        {
            temp = -1;
            if (!_nvReady) return -1;
            try
            {
                if (Nat.nvmlDeviceGetUtilizationRates(_nvGpu, out var u) != 0) return -1;
                if (Nat.nvmlDeviceGetTemperature(_nvGpu, 0, out uint t) == 0) temp = (int)t;
                return (int)u.Gpu;
            }
            catch { return -1; }
        }

        private static (int, bool) Battery()
        {
            try
            {
                if (!Nat.GetSystemPowerStatus(out var s)) return (-1, true);
                if ((s.BatteryFlag & 128) != 0) return (-1, true);
                if (s.BatteryLifePercent == 255) return (-1, true);
                return ((int)s.BatteryLifePercent, s.ACLineStatus == 1);
            }
            catch { return (-1, true); }
        }

        // ---------- 进程调度 ----------
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetPriorityClass(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int GetProcessId(IntPtr h);

        public static void BoostGames()
        {
            if (!CFG.C.GameBoost) return;
            foreach (var name in CFG.C.GameProcesses)
            {
                foreach (var p in SafeProcesses(name))
                {
                    try
                    {
                        IntPtr h = Nat.OpenProcess(0x0200 | 0x1000, false, p.Id);
                        if (h == IntPtr.Zero) continue;
                        try
                        {
                            if (!_orig.ContainsKey(p.Id))
                                _orig[p.Id] = (p.ProcessName, GetPriorityClass(h));
                            Nat.SetPriorityClass(h, 0x00000080);
                            var t = new Nat.PROCESS_POWER_THROTTLING_STATE
                            { Version = 1, ControlMask = 0x1, StateMask = 0x0 };
                            Nat.SetProcessInformation(h, 4, ref t, Marshal.SizeOf(t));
                        }
                        finally { Nat.CloseHandle(h); }
                    }
                    catch (Exception ex) { Log.W("提升进程优先级失败 " + p.ProcessName + "：" + ex.Message); }
                }
            }
            SaveSnapshot();
        }

        private static IEnumerable<Process> SafeProcesses(string name)
        {
            Process[] arr;
            try { arr = Process.GetProcessesByName(name); } catch { yield break; }
            foreach (var p in arr) yield return p;
        }

        public static void UnboostGames()
        {
            foreach (var kv in _orig)
            {
                try
                {
                    IntPtr h = Nat.OpenProcess(0x0200 | 0x1000, false, kv.Key);
                    if (h == IntPtr.Zero) continue;
                    try { Nat.SetPriorityClass(h, kv.Value.cls); }
                    finally { Nat.CloseHandle(h); }
                }
                catch { }
            }
            _orig.Clear();
            SaveSnapshot();
        }

        private class Snap { public string Scheme { get; set; } public List<ProcSnap> Procs { get; set; } = new List<ProcSnap>(); }
        private class ProcSnap { public int Pid { get; set; } public string Name { get; set; } public uint Cls { get; set; } }

        private static void SaveSnapshot()
        {
            try
            {
                var s = new Snap { Scheme = ActivePlanGuid() };
                foreach (var kv in _orig) s.Procs.Add(new ProcSnap { Pid = kv.Key, Name = kv.Value.name, Cls = kv.Value.cls });
                CFG.SaveSnapshot("perf_snapshot.json", JsonSerializer.Serialize(s));
            }
            catch { }
        }

        public static void RestoreAll()
        {
            try
            {
                UnboostGames();
                string ag = ActivePlanGuid();
                if (!string.IsNullOrEmpty(CFG.C.PowerPlanGuid))
                    SetPlan(CFG.C.PowerPlanGuid);
                else if (!string.IsNullOrEmpty(ag))
                    SetPlan(ag);
                Log.I("性能参数已回滚");
            }
            catch (Exception ex) { Log.E("回滚失败：" + ex.Message); }
        }

        private static void RollbackLeftover()
        {
            string json = CFG.ReadSnapshot("perf_snapshot.json");
            if (string.IsNullOrEmpty(json)) return;
            try
            {
                var s = JsonSerializer.Deserialize<Snap>(json);
                if (s == null) return;
                foreach (var p in s.Procs)
                {
                    try
                    {
                        var pr = Process.GetProcessById(p.Pid);
                        if (pr.ProcessName != p.Name) continue;
                        IntPtr h = Nat.OpenProcess(0x0200, false, p.Pid);
                        if (h == IntPtr.Zero) continue;
                        Nat.SetPriorityClass(h, p.Cls);
                        Nat.CloseHandle(h);
                    }
                    catch { }
                }
                if (!string.IsNullOrEmpty(s.Scheme) && !string.Equals(NormalizeGuid(s.Scheme), ActivePlanGuid(), StringComparison.OrdinalIgnoreCase)) SetPlan(s.Scheme);
                CFG.DropSnapshot("perf_snapshot.json");
                Log.I("检测到上次残留的性能改动，已还原");
            }
            catch (Exception ex) { Log.W("残留回滚失败：" + ex.Message); }
        }

        public static void Stop()
        {
            _running = false;
            RestoreAll();
        }
    }
}
