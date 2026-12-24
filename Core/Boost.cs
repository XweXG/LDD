using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LDD
{
    /// <summary>
    /// 暴力模式的性能拉满：CPU 电源方案切卓越性能 + 最小处理器状态 100% +
    /// 核心停泊 100% + 空闲禁用，GPU 走 nvidia-smi 把功率上限拉满并开持久模式。
    ///
    /// 两条铁律：
    ///   1) 改之前先把原值落盘（boost_state.json），进程被强杀/蓝屏后下次启动能还原；
    ///   2) 任何一项失败都只记日志，绝不让暴力模式本身启动失败。
    ///
    /// 锁 GPU 核心时钟（-lgc）只在管理员下做，退出时 -rgc 还原；
    /// 不做 HwSchMode（硬件加速 GPU 调度要重启才生效，不适合开关即用）。
    /// </summary>
    internal static class Boost
    {
        private const string UltimateGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
        private const string HighGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
        private const string PowerCfg = @"C:\Windows\System32\powercfg.exe";
        private const string NvSmi = @"C:\Windows\System32\nvidia-smi.exe";

        private static readonly string StatePath =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LDD", "boost_state.json");

        private sealed class State
        {
            public string Plan { get; set; } = "";
            public int MinAC { get; set; } = -1;
            public int MinDC { get; set; } = -1;
            public int MaxAC { get; set; } = -1;
            public int MaxDC { get; set; } = -1;
            public int CpmAC { get; set; } = -1;
            public int CpmDC { get; set; } = -1;
            public int IdleAC { get; set; } = -1;
            public int IdleDC { get; set; } = -1;
            public double NvPower { get; set; } = -1;
            public string NvPersist { get; set; } = "";
            public bool NvLocked { get; set; }
        }

        private static State _cur;

        /// <summary>打开暴力模式时调用。同步执行约 1 秒，调用方应放后台线程。</summary>
        public static void Apply()
        {
            // 上次可能是崩溃退出：先把残留还原，再重新采集，避免把“已拉满值”当原值。
            RecoverStale();

            var st = new State { Plan = PerfHub.ActivePlanGuid() };
            st.MinAC = ReadValue("PROCTHROTTLEMIN", true);
            st.MinDC = ReadValue("PROCTHROTTLEMIN", false);
            st.MaxAC = ReadValue("PROCTHROTTLEMAX", true);
            st.MaxDC = ReadValue("PROCTHROTTLEMAX", false);
            st.CpmAC = ReadValue("CPMINCORES", true);
            st.CpmDC = ReadValue("CPMINCORES", false);
            st.IdleAC = ReadValue("IDLEDISABLE", true);
            st.IdleDC = ReadValue("IDLEDISABLE", false);
            double nvPower = -1;
            string nvPersist = "";
            ReadNv(out nvPower, out nvPersist);
            st.NvPower = nvPower;
            st.NvPersist = nvPersist;

            _cur = st;
            SaveState(st);   // 先落盘再动手

            try
            {
                string plan = HasPlan(UltimateGuid) ? UltimateGuid : (HasPlan(HighGuid) ? HighGuid : "");
                if (plan.Length > 0 && !string.Equals(plan, st.Plan, StringComparison.OrdinalIgnoreCase))
                    PerfHub.SetPlan(plan);

                Power("setacvalueindex", "PROCTHROTTLEMIN", 100);
                Power("setdcvalueindex", "PROCTHROTTLEMIN", 100);
                Power("setacvalueindex", "PROCTHROTTLEMAX", 100);
                Power("setdcvalueindex", "PROCTHROTTLEMAX", 100);
                Power("setacvalueindex", "CPMINCORES", 100);
                Power("setdcvalueindex", "CPMINCORES", 100);
                Power("setacvalueindex", "IDLEDISABLE", 1);
                Power("setdcvalueindex", "IDLEDISABLE", 1);
                Run(PowerCfg, "/setactive SCHEME_CURRENT");
                Log.I("暴力模式：CPU 电源已拉满（计划=" + (plan.Length > 0 ? plan : st.Plan) + "）");
            }
            catch (Exception ex) { Log.W("CPU 拉满失败：" + ex.Message); }

            try
            {
                if (!IsAdmin())
                {
                    // nvidia-smi -pl 要管理员。非管理员时不是“没做”，是系统不让做：
                    // 明确记一行，用户看日志就知道该用管理员身份启动。
                    Log.I("暴力模式：非管理员运行，显卡功率上限保持不变（管理员运行可拉满）");
                }
                else
                {
                    double max = ReadNvMax();
                    if (max > 0) Run(NvSmi, "-pl " + max.ToString("0.##", CultureInfo.InvariantCulture));
                    Run(NvSmi, "-pm 1");
                    // 锁核心时钟到硬件上限：暴力模式是用户主动开的短时状态，退出时 -rgc 还原。
                    double maxClock = ReadNvMaxClock();
                    if (maxClock > 0)
                    {
                        Run(NvSmi, "-lgc " + maxClock.ToString("0", CultureInfo.InvariantCulture));
                        st.NvLocked = true;
                        SaveState(st);
                    }
                    Log.I("暴力模式：GPU 已拉满（功率上限=" + (max > 0 ? max.ToString("0.#") + "W" : "未读取") + "，核心时钟=" + (maxClock > 0 ? maxClock.ToString("0") + "MHz" : "未锁定") + "，持久模式开）");
                }
            }
            catch (Exception ex) { Log.W("GPU 拉满失败：" + ex.Message); }
        }

        /// <summary>关闭暴力模式时调用。同步还原，约 1 秒。</summary>
        public static void Restore()
        {
            var st = _cur ?? LoadState();
            _cur = null;
            if (st == null) return;

            try
            {
                if (st.MinAC >= 0) Power("setacvalueindex", "PROCTHROTTLEMIN", st.MinAC);
                if (st.MinDC >= 0) Power("setdcvalueindex", "PROCTHROTTLEMIN", st.MinDC);
                if (st.MaxAC >= 0) Power("setacvalueindex", "PROCTHROTTLEMAX", st.MaxAC);
                if (st.MaxDC >= 0) Power("setdcvalueindex", "PROCTHROTTLEMAX", st.MaxDC);
                if (st.CpmAC >= 0) Power("setacvalueindex", "CPMINCORES", st.CpmAC);
                if (st.CpmDC >= 0) Power("setdcvalueindex", "CPMINCORES", st.CpmDC);
                if (st.IdleAC >= 0) Power("setacvalueindex", "IDLEDISABLE", st.IdleAC);
                if (st.IdleDC >= 0) Power("setdcvalueindex", "IDLEDISABLE", st.IdleDC);
                Run(PowerCfg, "/setactive SCHEME_CURRENT");
                if (!string.IsNullOrEmpty(st.Plan)) PerfHub.SetPlan(st.Plan);
                Log.I("暴力模式：CPU 电源已还原（计划=" + st.Plan + "）");
            }
            catch (Exception ex) { Log.W("CPU 还原失败：" + ex.Message); }

            try
            {
                if (st.NvLocked) Run(NvSmi, "-rgc");
                if (st.NvPower > 0) Run(NvSmi, "-pl " + st.NvPower.ToString("0.##", CultureInfo.InvariantCulture));
                if (!string.IsNullOrEmpty(st.NvPersist))
                    Run(NvSmi, st.NvPersist.Equals("Enabled", StringComparison.OrdinalIgnoreCase) ? "-pm 1" : "-pm 0");
                Log.I("暴力模式：GPU 已还原（功率上限=" + st.NvPower.ToString("0.#") + "W）");
            }
            catch (Exception ex) { Log.W("GPU 还原失败：" + ex.Message); }

            try { if (File.Exists(StatePath)) File.Delete(StatePath); } catch { }
        }

        /// <summary>启动探针：上次异常退出留下的 boost_state.json 存在就还原。</summary>
        public static void RecoverStale()
        {
            var st = LoadState();
            if (st == null) return;
            _cur = st;
            Log.I("发现残留的性能拉满状态，开始还原");
            Restore();
        }

        // ---- powercfg ----------------------------------------------------

        private static int ReadValue(string alias, bool ac)
        {
            try
            {
                string o = Run(PowerCfg, "/q SCHEME_CURRENT SUB_PROCESSOR " + alias, true);
                if (string.IsNullOrEmpty(o)) return -1;
                // 不依赖界面语言：这段输出里最后两个 0x 值固定是「当前交流 / 当前直流」。
                // 按“当前交流电源设置索引”这种字样匹配，在非中文/乱码管道下会直接失效。
                var ms = Regex.Matches(o, @"0x([0-9A-Fa-f]+)");
                if (ms.Count < 2) return -1;
                var m = ms[ac ? ms.Count - 2 : ms.Count - 1];
                return (int)Convert.ToInt64(m.Groups[1].Value, 16);
            }
            catch { return -1; }
        }

        private static void Power(string verb, string alias, int value)
        {
            Run(PowerCfg, "/" + verb + " SCHEME_CURRENT SUB_PROCESSOR " + alias + " " + value);
        }

        private static bool HasPlan(string guid)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes"))
                {
                    if (k == null) return false;
                    return k.OpenSubKey(guid) != null;
                }
            }
            catch { return false; }
        }

        // ---- nvidia-smi --------------------------------------------------

        private static void ReadNv(out double power, out string persist)
        {
            power = -1; persist = "";
            try
            {
                string o = Run(NvSmi, "--query-gpu=power.limit,persistence_mode --format=csv,noheader,nounits", true);
                if (string.IsNullOrEmpty(o)) return;
                var parts = o.Trim().Split(',');
                if (parts.Length >= 1)
                    double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out power);
                if (parts.Length >= 2)
                {
                    persist = parts[1].Trim();
                    // WDDM 模式下 nvidia-smi 可能返回 [N/A]：不支持持久模式，别记成值。
                    if (persist.IndexOf("N/A", StringComparison.OrdinalIgnoreCase) >= 0) persist = "";
                }
            }
            catch { }
        }

        private static double ReadNvMax()
        {
            try
            {
                string o = Run(NvSmi, "--query-gpu=power.max_limit --format=csv,noheader,nounits", true);
                if (string.IsNullOrEmpty(o)) return -1;
                double.TryParse(o.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v);
                return v;
            }
            catch { return -1; }
        }

        private static double ReadNvMaxClock()
        {
            try
            {
                string o = Run(NvSmi, "--query-gpu=clocks.max.graphics --format=csv,noheader,nounits", true);
                if (string.IsNullOrEmpty(o)) return -1;
                double.TryParse(o.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v);
                return v;
            }
            catch { return -1; }
        }

        // ---- 进程 ---------------------------------------------------------

        private static bool IsAdmin()
        {
            try
            {
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                    return new System.Security.Principal.WindowsPrincipal(id)
                        .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private static string Run(string exe, string args, bool capture = false)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = capture,
                    RedirectStandardError = capture,
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return "";
                    if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return ""; }
                    return capture ? p.StandardOutput.ReadToEnd() : "";
                }
            }
            catch (Exception ex)
            {
                if (capture) Log.W("执行 " + Path.GetFileName(exe) + " 失败：" + ex.Message);
                return "";
            }
        }

        // ---- 落盘 ---------------------------------------------------------

        private static void SaveState(State st)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StatePath));
                File.WriteAllText(StatePath + ".tmp", JsonSerializer.Serialize(st,
                    new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
                if (File.Exists(StatePath)) File.Replace(StatePath + ".tmp", StatePath, null);
                else File.Move(StatePath + ".tmp", StatePath);
            }
            catch (Exception ex) { Log.W("性能拉满状态写入失败：" + ex.Message); }
        }

        private static State LoadState()
        {
            try
            {
                if (!File.Exists(StatePath)) return null;
                return JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath));
            }
            catch { return null; }
        }
    }
}
