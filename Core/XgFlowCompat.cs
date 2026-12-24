// File: Core/XgFlowCompat.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LDD
{
    internal sealed class XgFlowLink
    {
        public bool Available;
        public bool Running;
        public bool Excluded;
        public bool EffectsEnabled = true;
        public bool AnimationEnabled = true;
        public bool TaskbarMode;
        public string SkinPreset = "";
        public string Detail = "";
        public int SkinMode;
        public int EdgeLight = -1;
        public int AmbientLight = -1;
        public int L1 = -1, L2 = -1, L3 = -1, L4 = -1;
        public int Alpha = 180;
        public string UiMaterialPath = "";
        public int DurationMs = 260;
        public Color SkinColor = Color.Empty;
        public long Stamp;

        public string ShortState
        {
            get
            {
                if (!Available) return "未检测到 XG Flow";
                if (!Running) return "已安装 · 未运行";
                if (Excluded) return "已连接 · LDD 已从全局动效排除";
                return "已运行 · 排除名单待同步";
            }
        }
    }

    /// <summary>
    /// XG Flow 的双向兼容层：
    /// 1. 读取 effect/skin 配置，把任务栏材质的主色、边缘光、环境光带进 LDD，
    ///    让两套产品在同一个桌面上使用同一套光感；
    /// 2. 把 LDD 写进 effect.excluded，避免全局窗口动效接管分层岛；
    /// 3. 运行时对账：XG Flow 重写配置/重启后，自动补回排除项；
    /// 4. 命中守卫：XG Flow 的全屏 sink/千万级置顶窗盖住岛时，只在指针真的
    ///    位于岛可见区域时重新插入 topmost 队首，不抢焦点、不打断对方动画。
    /// </summary>
    internal static class XgFlowCompat
    {
        private static readonly object Gate = new object();
        private static XgFlowLink _link = new XgFlowLink();
        private static long _lastRead;
        private static long _lastWriteCheck;
        private static int _lastWriteTick;
        private static bool _lastExcluded;
        private static int _ownPid;

        public static string ConfigPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "XGFlow");
                return Path.Combine(dir, "config.ini");
            }
        }

        public static XgFlowLink Link
        {
            get
            {
                Refresh(false);
                lock (Gate) return _link;
            }
        }

        /// <summary>
        /// 只有主题真的切到 XGF low 时，才把 XG Flow 的 UI 共生引擎当成
        /// 共生节点接入；高斯/云母/纯黑主题一律不混色、不叠它的材质。
        /// 这样同一套桌面里不会出现两套材质互相盖、色温互相打架。
        /// </summary>
        public static bool IsNativeActive()
        {
            try
            {
                if (CFG.C.Theme != IslandTheme.XgfLow || !CFG.C.XgFlowCompat)
                    return false;
                var l = Link;
                return l.Available && l.Running;
            }
            catch { return false; }
        }

        /// <summary>
        /// XG Flow 已经生成好的 UI 共生材质纹理（L1–L4 / 边缘光 / 环境光 /
        /// 色温一起烘成的一张 BGRA）。只有 XGF 主题才返回；其它主题返回空，
        /// 让 LDD 走自己的材质，完全不接触 XG Flow 的视觉层。
        /// </summary>
        public static string NativeMaterialPath
        {
            get
            {
                if (!IsNativeActive()) return "";
                var l = Link;
                return l.UiMaterialPath ?? "";
            }
        }

        public static Color LinkedAccent
        {
            get
            {
                var l = Link;
                if (!IsNativeActive()) return Color.Empty;
                if (!l.Available || !l.Running || l.SkinMode <= 0 || l.SkinColor.IsEmpty) return Color.Empty;
                return l.SkinColor;
            }
        }

        public static bool IsExcluded()
        {
            try
            {
                if (!File.Exists(ConfigPath)) return false;
                foreach (string line in File.ReadAllLines(ConfigPath, Encoding.UTF8))
                {
                    if (!line.StartsWith("effect.excluded=", StringComparison.OrdinalIgnoreCase)) continue;
                    return ParseList(line.Substring("effect.excluded=".Length)).Any(x =>
                        string.Equals(x, "ldd", StringComparison.OrdinalIgnoreCase));
                }
                return false;
            }
            catch { return false; }
        }

        public static bool Set(bool enabled)
        {
            try
            {
                if (!File.Exists(ConfigPath)) return false;
                string[] lines = File.ReadAllLines(ConfigPath, Encoding.UTF8);
                bool found = false;
                bool changed = false;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (!lines[i].StartsWith("effect.excluded=", StringComparison.OrdinalIgnoreCase)) continue;
                    found = true;
                    var list = ParseList(lines[i].Substring("effect.excluded=".Length));
                    bool has = list.Any(x => string.Equals(x, "ldd", StringComparison.OrdinalIgnoreCase));
                    if (enabled && !has)
                    {
                        list.Add("ldd");
                        changed = true;
                    }
                    else if (!enabled && has)
                    {
                        list.RemoveAll(x => string.Equals(x, "ldd", StringComparison.OrdinalIgnoreCase));
                        changed = true;
                    }
                    if (changed) lines[i] = "effect.excluded=" + string.Join(",", list);
                    break;
                }

                if (!found && enabled)
                {
                    Array.Resize(ref lines, lines.Length + 1);
                    lines[lines.Length - 1] = "effect.excluded=ldd";
                    changed = true;
                }

                if (changed)
                {
                    string tmp = ConfigPath + ".ldd.tmp";
                    File.WriteAllLines(tmp, lines, new UTF8Encoding(false));
                    if (File.Exists(ConfigPath)) File.Replace(tmp, ConfigPath, null);
                    else File.Move(tmp, ConfigPath);
                    _lastExcluded = enabled;
                    _lastWriteTick = Environment.TickCount;
                    Refresh(true);
                }
                Log.I("XG Flow 兼容模式=" + enabled + "，排除名单=" + (!enabled ? "未写入" : "ldd"));
                return true;
            }
            catch (Exception ex)
            {
                Log.W("XG Flow 兼容配置写入失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 运行时对账：只在设置开关开启时调用。XG Flow 更新配置时可能把
        /// ldd 从排除列表里挤掉，这里以低频补写，避免每次 GuardTick 都碰磁盘。
        /// </summary>
        public static void EnsureExcluded()
        {
            int now = Environment.TickCount;
            if (_lastWriteCheck != 0 && unchecked(now - (int)_lastWriteCheck) < 2500) return;
            _lastWriteCheck = now;
            try
            {
                if (!File.Exists(ConfigPath)) return;
                if (IsExcluded())
                {
                    if (!_lastExcluded) { _lastExcluded = true; Log.I("XG Flow 排除名单已就绪"); }
                    return;
                }
                if (Set(true)) Log.I("XG Flow 排除名单已被外部改写，已自动补回 ldd");
            }
            catch { }
        }

        /// <summary>
        /// 仅在指针落在岛可见区域、且压住岛的是 XG Flow/XG Work 的窗口时返回
        /// true。调用方用 SetWindowPos(HWND_TOPMOST, NOACTIVATE) 把岛抬回队首。
        /// 不做全局最高窗口抢占，不打断 XG Flow 自己的窗口动效。
        /// </summary>
        public static bool ShouldReassertZOrder(IntPtr ownHwnd, Rectangle visualRect, bool menuOpen)
        {
            if (menuOpen || ownHwnd == IntPtr.Zero || visualRect.Width <= 2) return false;
            var link = Link;
            if (!link.Available || !link.Running) return false;
            try
            {
                var cursor = Cursor.Position;
                if (!visualRect.Contains(cursor)) return false;
                IntPtr under = Nat.WindowFromPoint(new Nat.POINT(cursor.X, cursor.Y));
                if (under == IntPtr.Zero || under == ownHwnd) return false;
                uint pid;
                Nat.GetWindowThreadProcessId(under, out pid);
                if ((int)pid == OwnPid()) return false;
                string proc = ProcessName(pid);
                if (proc.Length == 0) return false;
                string lower = proc.ToLowerInvariant();
                return lower.StartsWith("xgflow") || lower.StartsWith("xg flow") ||
                       lower.StartsWith("xgwork") || lower.StartsWith("xg work");
            }
            catch { return false; }
        }

        public static bool IsOwnWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                uint pid;
                Nat.GetWindowThreadProcessId(hwnd, out pid);
                return (int)pid == OwnPid();
            }
            catch { return false; }
        }

        public static string Status()
        {
            var l = Link;
            if (!l.Available) return "未检测到 XG Flow";
            if (!l.Excluded) return "已安装 · 排除名单未写入";
            return "已连接 · effect.excluded=ldd · " + (l.Running ? "运行中" : "未运行");
        }

        public static string DetailStatus()
        {
            var l = Link;
            var sb = new StringBuilder();
            sb.Append(l.Available ? "已安装" : "未检测");
            if (l.Running) sb.Append(" · 运行中"); else if (l.Available) sb.Append(" · 未运行");
            if (l.Excluded) sb.Append(" · 已排除 LDD");
            if (IsNativeActive()) sb.Append(" · XGF 主题原生共生");
            else if (l.Available) sb.Append(" · 当前主题屏蔽 XG 视觉层");
            if (l.SkinMode > 0)
                sb.Append(" · 材质 ").Append(l.SkinPreset.Length > 0 ? l.SkinPreset : ("#" + l.SkinMode));
            if (l.L1 >= 0) sb.Append(" · L1–L4 ").Append(l.L1).Append("/").Append(l.L2)
                .Append("/").Append(l.L3).Append("/").Append(l.L4);
            if (l.EdgeLight >= 0) sb.Append(" · 边缘光 ").Append(l.EdgeLight);
            if (l.AmbientLight >= 0) sb.Append(" · 环境光 ").Append(l.AmbientLight);
            return sb.ToString();
        }

        public static void Refresh(bool force)
        {
            long now = Environment.TickCount64;
            lock (Gate)
            {
                if (!force && _lastRead != 0 && now - _lastRead < 2600) return;
                _lastRead = now;
            }

            var next = new XgFlowLink();
            string path = ConfigPath;
            next.Available = File.Exists(path);
            if (next.Available)
            {
                try
                {
                    var values = ReadIni(path);
                    next.Excluded = IsExcluded();
                    next.EffectsEnabled = GetBool(values, "effect.enabled", true);
                    next.AnimationEnabled = GetBool(values, "effect.minimize", true) ||
                                            GetBool(values, "effect.close", true);
                    next.DurationMs = GetInt(values, "effect.duration", 260);
                    next.SkinMode = GetInt(values, "skin.mode", 0);
                    next.TaskbarMode = next.SkinMode > 0;
                    next.SkinPreset = (values.TryGetValue("skin.preset", out var sp) ? sp : "").Trim();
                    next.EdgeLight = GetInt(values, "ui.edgeLight", -1);
                    next.AmbientLight = GetInt(values, "ui.ambientLight", -1);
                    next.L1 = Clamp(GetInt(values, "ui.l1", 0), 0, 100);
                    next.L2 = Clamp(GetInt(values, "ui.l2", 0), 0, 80);
                    next.L3 = Clamp(GetInt(values, "ui.l3", 0), 0, 100);
                    next.L4 = Clamp(GetInt(values, "ui.l4", 0), 0, 100);
                    next.Alpha = Clamp(GetInt(values, "skin.alpha", 180), 0, 255);
                    int r = Clamp(GetInt(values, "skin.r", 152), 0, 255);
                    int g = Clamp(GetInt(values, "skin.g", 186), 0, 255);
                    int b = Clamp(GetInt(values, "skin.b", 238), 0, 255);
                    next.SkinColor = Color.FromArgb(r, g, b);
                    next.UiMaterialPath = ResolveUiMaterialPath(
                        next.L1, next.L2, next.L3, next.L4,
                        next.EdgeLight < 0 ? 0 : next.EdgeLight,
                        next.AmbientLight < 0 ? 0 : next.AmbientLight,
                        next.Alpha, r, g, b);
                    next.Stamp = new FileInfo(path).LastWriteTimeUtc.Ticks;
                    next.Detail = "config.ini";
                }
                catch (Exception ex)
                {
                    next.Detail = ex.Message;
                }
            }

            try
            {
                next.Running = IsProcessAlive("XGFlow") || IsProcessAlive("XG Flow") ||
                               IsProcessAlive("XGWork") || IsProcessAlive("XG Work");
                if (next.Running && next.Detail.Length == 0) next.Detail = "进程运行中";
            }
            catch { }

            bool changed;
            lock (Gate)
            {
                changed = _link.Stamp != next.Stamp || _link.Running != next.Running ||
                          _link.Excluded != next.Excluded || _link.SkinMode != next.SkinMode ||
                          _link.SkinColor.ToArgb() != next.SkinColor.ToArgb();
                _link = next;
            }
            if (changed && next.Available)
            {
                Log.I("XG Flow 联动刷新：" + DetailStatus());
            }
        }

        public static string RunLinkCommand(string arg)
        {
            // 轻量联动口：get / sync / open / effect on|off。open 只唤醒托盘，
            // 不强行抢前台；effect 只改 XG Flow 配置，不改 LDD 自身状态。
            string a = (arg ?? "").Trim().ToLowerInvariant();
            if (a.Length == 0 || a == "get" || a == "status")
                return JsonStatus();
            if (a == "sync")
            {
                bool ok = Set(CFG.C.XgFlowCompat);
                Refresh(true);
                return ok ? Ok("xgflow sync excluded=" + IsExcluded()) : Err("xgflow config unavailable");
            }
            if (a == "open")
            {
                try
                {
                    var e = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\XGFlow.Activate");
                    e.Set();
                    e.Dispose();
                    return Ok("xgflow activated");
                }
                catch (Exception ex) { return Err("xgflow activate: " + ex.Message); }
            }
            if (a.StartsWith("effect", StringComparison.OrdinalIgnoreCase))
            {
                bool on = a.Contains("on") && !a.Contains("off");
                if (!File.Exists(ConfigPath)) return Err("xgflow config unavailable");
                try
                {
                    string[] lines = File.ReadAllLines(ConfigPath, Encoding.UTF8);
                    bool found = false;
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (!lines[i].StartsWith("effect.enabled=", StringComparison.OrdinalIgnoreCase)) continue;
                        lines[i] = "effect.enabled=" + (on ? "1" : "0");
                        found = true;
                        break;
                    }
                    if (!found) { Array.Resize(ref lines, lines.Length + 1); lines[lines.Length - 1] = "effect.enabled=" + (on ? "1" : "0"); }
                    File.WriteAllLines(ConfigPath, lines, new UTF8Encoding(false));
                    Refresh(true);
                    return Ok("xgflow effect=" + (on ? "on" : "off") + " (restart XG Flow to apply)");
                }
                catch (Exception ex) { return Err("xgflow effect: " + ex.Message); }
            }
            return Err("unknown xgflow action " + a);
        }

        private static string JsonStatus()
        {
            var l = Link;
            return "{\"available\":" + (l.Available ? "true" : "false") +
                   ",\"running\":" + (l.Running ? "true" : "false") +
                   ",\"native\":" + (IsNativeActive() ? "true" : "false") +
                   ",\"excluded\":" + (l.Excluded ? "true" : "false") +
                   ",\"effects\":" + (l.EffectsEnabled ? "true" : "false") +
                   ",\"skinMode\":" + l.SkinMode +
                   ",\"skinPreset\":\"" + Escape(l.SkinPreset) + "\"" +
                   ",\"skinRgb\":\"" + (l.SkinColor.IsEmpty ? "" : (l.SkinColor.R + "," + l.SkinColor.G + "," + l.SkinColor.B)) + "\"" +
                   ",\"edgeLight\":" + l.EdgeLight +
                   ",\"ambientLight\":" + l.AmbientLight +
                   ",\"l1\":" + l.L1 + ",\"l2\":" + l.L2 + ",\"l3\":" + l.L3 + ",\"l4\":" + l.L4 +
                   ",\"material\":\"" + Escape(l.UiMaterialPath) + "\"" +
                   ",\"detail\":\"" + Escape(l.Detail) + "\"}";
        }

        /// <summary>
        /// XG Flow 的 UiMaterial.Key 规则：ui3|l1|l2|l3|l4|edge|ambient|alpha|r|g|b，
        /// SHA1 前 10 位就是 ProgramData 下那张共享纹理的文件名。LDD 不重复
        /// 计算它的 L1–L4 像素，只读同一张已经烘好的纹理，才是真正的共生节点。
        /// </summary>
        private static string ResolveUiMaterialPath(int l1, int l2, int l3, int l4,
            int edge, int ambient, int alpha, int r, int g, int b)
        {
            try
            {
                string key = "ui3|" + l1 + "|" + l2 + "|" + l3 + "|" + l4 + "|" +
                    edge + "|" + ambient + "|" + alpha + "|" + r + "|" + g + "|" + b;
                using (var sha = SHA1.Create())
                {
                    byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
                    var sb = new StringBuilder();
                    foreach (byte v in bytes) sb.Append(v.ToString("x2"));
                    string dir = @"C:\ProgramData\XGFlow\Engine";
                    string path = Path.Combine(dir, "ui_material-" + sb.ToString().Substring(0, 10) + ".png");
                    return File.Exists(path) ? path : "";
                }
            }
            catch { return ""; }
        }

        private static string Escape(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static Dictionary<string, string> ReadIni(string path)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                string t = line.Trim();
                if (t.Length == 0 || t.StartsWith("#") || t.StartsWith(";")) continue;
                int eq = t.IndexOf('=');
                if (eq <= 0) continue;
                map[t.Substring(0, eq).Trim()] = t.Substring(eq + 1).Trim();
            }
            return map;
        }

        private static bool GetBool(Dictionary<string, string> map, string key, bool fallback)
        {
            if (!map.TryGetValue(key, out var v)) return fallback;
            v = v.Trim().ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes" || v == "on";
        }

        private static int GetInt(Dictionary<string, string> map, string key, int fallback)
        {
            if (!map.TryGetValue(key, out var v)) return fallback;
            int.TryParse(v.Trim(), out int n);
            return n;
        }

        private static int Clamp(int v, int min, int max) => v < min ? min : (v > max ? max : v);

        private static bool IsProcessAlive(string name)
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try { if (!p.HasExited) { p.Dispose(); return true; } } catch { }
                }
            }
            catch { }
            return false;
        }

        private static int OwnPid()
        {
            if (_ownPid == 0) _ownPid = Process.GetCurrentProcess().Id;
            return _ownPid;
        }

        private static string ProcessName(uint pid)
        {
            if (pid == 0) return "";
            try
            {
                using (var p = Process.GetProcessById((int)pid))
                    return (p.ProcessName ?? "") + ".exe";
            }
            catch { return ""; }
        }

        private static List<string> ParseList(string value)
        {
            return (value ?? "")
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string Ok(string s) => "ok: " + s;
        private static string Err(string s) => "err: " + s;
    }
}
