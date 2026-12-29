// File: Notify/NotifyHub.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LDD
{
    internal static class NotifyHub
    {
        private static IntPtr _hook;
        private static Nat.WinEventDelegate _proc;
        private static System.Threading.Timer _sweep;
        // 窗口 OCR 只负责“自绘消息弹窗”的即时通讯/互联软件。
        // 浏览器、系统壳、AI 桌面端统一走 Windows 通知中心（标准 Toast），
        // 不再用 OCR 扫它们的主窗口——旧日志里 DeepSeek/豆包/Chrome/Edge 的
        // 几百条误报全部来自这里。
        private static readonly HashSet<string> _apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "WeChat", "Weixin", "WeChatAppEx", "WeChatApp", "WXWork", "WeCom",
            "QQ", "QQNT", "TIM", "DingTalk", "Feishu", "Lark",
            "Xiaohongshu", "BaiduNetdisk", "Telegram", "Discord",
            // 手机厂商互联：通知可能是自家绘制小窗；若通知中心监听在线，会优先走结构化 Toast。
            "PCConnect", "OplusPCConnect", "OppoPCConnect", "OppoConnect",
            "ColorOSConnect", "MiSmartShare", "XiaomiPCManager", "MiConnect", "MIUI+",
            "PCManager", "HuaweiPCManager", "MultiScreenCollaboration",
            "vivoPCManager", "vivoEasyShare", "EasyShare", "vivoConnect", "SamsungFlow",
            "SamsungFlowService", "HonorShare", "HonorPCManager"
        };
        // 这些是大型编辑/工作台主窗口，不可能是系统 toast；曾把 CapCut 的整个
        // 时间线 UI 当通知刷到岛上，必须直接拒绝。
        private static readonly HashSet<string> _denyApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CapCut", "JianyingPro", "剪映", "XGWork", "XG Work", "XGFlow", "XG Flow",
            "Premiere", "Adobe Premiere Pro", "AfterFX", "Photoshop", "Illustrator",
            "Resolve", "DaVinci Resolve", "Code", "devenv", "Figma",
            // 资源管理器/系统壳的导航窗格、详细信息窗格会被 OCR 成“系统通知”，
            // 用户看到的就是连续不断的假消息；文件类系统提示不再走窗口 OCR。
            "explorer", "ShellExperienceHost", "ApplicationFrameHost",
            // Xbox FSE 壳层与 Game Bar 不是消息来源，也不是游戏。
            "XboxPcAppCE", "XboxPcAppFT", "XboxGameBarWidgets", "GameBar", "GameBarFTServer"
        };

        private static readonly List<NotifyItem> _history = new List<NotifyItem>();
        private static readonly Dictionary<long, string> _recentNorm = new Dictionary<long, string>();
        private static readonly Dictionary<long, long> _recentTick = new Dictionary<long, long>();
        private static readonly Dictionary<string, long> _recentAll = new Dictionary<string, long>();
        // 跨来源突发去重：同一条消息同时被窗口 OCR 和通知中心 Toast 抓到，3 秒内只放行一次。
        private static readonly Dictionary<string, long> _recentBurst = new Dictionary<string, long>();
        private static readonly Dictionary<string, string> _recentBurstSrc = new Dictionary<string, string>();
        private static readonly HashSet<long> _inflight = new HashSet<long>();
        private static readonly Dictionary<long, long> _lastHandled = new Dictionary<long, long>();
        // 每个窗口最近一次被检查的时间：用来区分“同一弹窗一直挂在屏幕上”与“弹窗消失后又有同文新消息”。
        private static readonly Dictionary<long, long> _lastSeen = new Dictionary<long, long>();
        private static readonly object _gate = new object();
        private static readonly object _statGate = new object();
        private static readonly Dictionary<string, int> _rejectReasons = new Dictionary<string, int>();
        private static int _statSweep, _statLooked, _statCaptured, _statFiltered;

        public static IReadOnlyList<NotifyItem> History => _history;

        public static void Start()
        {
            Mods.Register("notify", "通知监听");
            if (!CFG.C.NotifyOn)
            {
                Mods.Set("notify", MState.Disabled, "已在设置中关闭");
                return;
            }
            try
            {
                _proc = OnWinEvent;
                _hook = Nat.SetWinEventHook(Nat.EVENT_OBJECT_SHOW, Nat.EVENT_OBJECT_NAMECHANGE, IntPtr.Zero, _proc, 0, 0,
                    Nat.WINEVENT_OUTOFCONTEXT | Nat.WINEVENT_SKIPOWNPROCESS);
                if (_hook == IntPtr.Zero)
                {
                    Mods.Set("notify", MState.Disabled, "系统事件钩子安装失败");
                    return;
                }
                Mods.Set("notify", MState.Ready);
                // 兜底轮询：部分自绘弹窗不发 SHOW 事件，或在我们启动前已出现。
                // ui203：轮询从 900ms 收紧到 350ms，短命弹窗/自绘 Toast 的漏抓率显著下降。
                _sweep = new System.Threading.Timer(_ => Sweep(), null, 300, 350);
                Log.I("通知监听已启动（窗口事件钩子 + 轮询兜底 + OCR；浏览器/系统/AI 桌面端走通知中心 Toast）");
            }
            catch (Exception ex)
            {
                Mods.Set("notify", MState.Disabled, ex.Message);
            }
        }

        private static void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (hwnd == IntPtr.Zero || idObject != Nat.OBJID_WINDOW || idChild != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { HandleWindow(hwnd); }
                catch (Exception ex) { Log.W("通知捕获异常：" + ex.Message); }
            });
        }

        private static void Sweep()
        {
            try
            {
                Interlocked.Increment(ref _statSweep);
                uint self = (uint)Process.GetCurrentProcess().Id;
                Nat.EnumWindows((h, l) =>
                {
                    try
                    {
                        if (!LooksLikeToast(h)) return true;
                        Interlocked.Increment(ref _statLooked);
                        Nat.GetWindowThreadProcessId(h, out uint pid);
                        if (pid == 0 || pid == self) return true;
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            try { HandleWindow(h); } catch (Exception ex) { Log.W("轮询捕获异常：" + ex.Message); }
                        });
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception ex) { Log.W("通知轮询异常：" + ex.Message); }
        }

        private static bool LooksLikeToast(IntPtr hwnd)
        {
            if (!Nat.IsWindowVisible(hwnd)) return false;
            if (Nat.IsIconic(hwnd)) return false;
            Nat.GetWindowRect(hwnd, out var rc);
            int w = rc.Width, h = rc.Height;
            // 高 DPI 下自绘 Toast 会被系统放大到 600–900px 宽，旧上限 640 会直接漏掉。
            if (w < 180 || w > 900 || h < 40 || h > 480) return false;
            string cls = GetClass(hwnd).ToLowerInvariant();
            if (cls.Contains("tooltip") || cls.Contains("menu") || cls.Contains("ldd")) return false;
            bool explicitToast = cls.Contains("toast") || cls.Contains("notify") || cls.Contains("balloon");
            bool shape = w >= 200 && w <= 860 && h >= 44 && h <= 440 && w >= h * 1.05;
            if (!shape && !explicitToast) return false;
            return IsToastPosition(hwnd, rc);
        }

        private static bool IsToastPosition(IntPtr hwnd, Nat.RECT rc)
        {
            var wa = Screen.FromHandle(hwnd).WorkingArea;
            // 阈值按工作区尺寸自适应，避免 4K/150%–200% 缩放下右上角 Toast 落在判定线外。
            int edgeX = Math.Max(80, wa.Width / 12);
            int zoneX = Math.Max(640, wa.Width / 4);
            int zoneY = Math.Max(200, wa.Height / 4);
            bool bottomRight = rc.Bottom > wa.Bottom - Math.Max(360, zoneY) && rc.Right > wa.Right - zoneX;
            int cx = (rc.Left + rc.Right) / 2;
            bool topCenter = rc.Top < wa.Top + Math.Max(170, wa.Height / 6)
                && Math.Abs(cx - (wa.Left + wa.Width / 2)) < Math.Max(520, wa.Width / 4);
            // Win11 原生通知默认在右上角，自绘弹窗也常停在这里。
            bool topRight = rc.Top < wa.Top + Math.Max(200, wa.Height / 5) && rc.Right > wa.Right - edgeX;
            return bottomRight || topCenter || topRight;
        }

        private static void HandleWindow(IntPtr hwnd)
        {
            if (!Nat.IsWindowVisible(hwnd) || Nat.IsIconic(hwnd)) return;
            Nat.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return;
            string proc;
            try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { return; }
            // XG Work 自己的壳层/性能浮层不是系统通知，否则会不断盖掉岛上正在播的动画。
            string pl = proc.ToLowerInvariant();
            if (pl.Contains("xgwork") || pl.Contains("xgflow") || pl == "xg flow") return;
            // Windows 手机连接/系统壳统一走通知中心监听，避免同一条消息既被 Toast OCR
            // 抓一次、又被 UserNotificationListener 抓一次。
            if (PhoneNotifyHub.IsReady &&
                (pl.Contains("phoneexperiencehost") || pl.Contains("yourphone") || pl.Contains("phonelink")))
                return;
            if (_denyApps.Contains(proc)) return;
            bool known = _apps.Contains(proc);
            if (!known)
            {
                // 未在白名单里的进程，只接受类名明确是 toast/notify/balloon 的小窗。
                string cl0 = GetClass(hwnd).ToLowerInvariant();
                bool explicit0 = cl0.Contains("toast") || cl0.Contains("notify") || cl0.Contains("balloon");
                if (!explicit0) return;
            }

            string cls = GetClass(hwnd);
            string title0 = GetTitle(hwnd);
            if (IsShellNoise(cls, title0)) return;

            // 主窗口永远不是通知。旧版只看尺寸/角落：把缩到角落的微信、豆包、DeepSeek、
            // Chrome 主窗口整页 OCR 成“通知”，是 12 月日志里最大的误报来源。
            if (IsProcessMainWindow(hwnd, pid)) { RecordReject("主窗口"); return; }

            Nat.GetWindowRect(hwnd, out var rc);
            int w = rc.Width, h = rc.Height;
            if (w < 180 || w > 900 || h < 40 || h > 480) return;
            var screen = Screen.FromHandle(hwnd);
            if (rc.Bottom > screen.Bounds.Bottom + 40 || rc.Top < screen.Bounds.Top - 40) return;

            string cl = cls.ToLowerInvariant();
            bool explicitToast = cl.Contains("toast") || cl.Contains("popup") || cl.Contains("notify")
                || cl.Contains("balloon") || cl.Contains("float");
            bool shape = w >= 200 && w <= 860 && h >= 44 && h <= 440 && w >= h * 1.05;
            if (!shape && !explicitToast) return;
            if (!IsToastPosition(hwnd, rc)) return;

            long hk = hwnd.ToInt64();
            long now0 = Environment.TickCount64;
            long prevSeenAt = 0;
            lock (_gate)
            {
                // 同一窗口 450ms 内只处理一次：挡住 SHOW 事件与 350ms 轮询的并发重入，
                // 同时避免旧版 1.2s 重入窗口把快速更新/短命弹窗直接吞掉。
                if (_lastHandled.TryGetValue(hk, out long lastAt) && now0 - lastAt < 450) return;
                if (!_inflight.Add(hk)) return;
                _lastHandled[hk] = now0;
                _lastSeen.TryGetValue(hk, out prevSeenAt);
                _lastSeen[hk] = now0;
            }
            try
            {
                string body = ExtractText(hwnd, rc, shape);
                if (string.IsNullOrWhiteSpace(body) && string.IsNullOrWhiteSpace(title0)) return;

                string appName = FriendlyName(proc);
                NotifyFilter.SplitMessage(appName, title0, body, out string head, out string text);
                if (string.IsNullOrWhiteSpace(head))
                {
                    RecordReject("无有效标题");
                    return;
                }
                string reason = NotifyFilter.NoiseReason(appName, head, text);
                if (reason != null)
                {
                    RecordReject(reason);
                    return;
                }

                string full = (head + "|" + text).Trim();
                string key = hk + "|" + full.GetHashCode();
                long now = Environment.TickCount64;
                string norm = NotifyFilter.NormKey(full);
                var item = new NotifyItem
                {
                    App = appName,
                    Title = head.Length > 40 ? head.Substring(0, 40) : head,
                    Body = text.Length > 220 ? text.Substring(0, 220) : text,
                    Hwnd = hwnd,
                    Time = DateTime.Now,
                    Key = key
                };
                lock (_gate)
                {
                    // 静默期内连 OCR/Toast 捕获也一并挡掉。
                    if (Environment.TickCount64 < _muteUntil) return;
                    long last = 0;
                    if (_recentTick.TryGetValue(hk, out last))
                    {
                        string prev = _recentNorm[hk] ?? "";
                        // 连续可见（2 秒内一直有检查到）且内容没变：说明是同一个弹窗还挂在屏幕上，无论多久都不重复进岛。
                        bool continuous = prevSeenAt > 0 && now0 - prevSeenAt < 2000;
                        if (continuous && prev == norm) return;
                        // 同一句柄：3 秒内高度相似才视为 OCR 抖动（弹窗消失后同文重弹可正常捕获）。
                        if (now - last < 3000 && Sim(prev, norm) > 0.86) return;
                    }
                    if (norm.Length >= 3 && !PassBurstLocked(appName, norm, now, "ocr")) return;
                    if (norm.Length >= 4)
                    {
                        long allLast;
                        string allKey = appName + "|" + norm;
                        if (_recentAll.TryGetValue(allKey, out allLast) && now - allLast < 6000) return;
                        _recentAll[allKey] = now;
                        if (_recentAll.Count > 96)
                        {
                            foreach (string k3 in new List<string>(_recentAll.Keys))
                                if (now - _recentAll[k3] > 120000) _recentAll.Remove(k3);
                        }
                    }
                    _recentTick[hk] = now;
                    _recentNorm[hk] = norm;
                    if (_recentTick.Count > 64)
                    {
                        foreach (long k2 in new List<long>(_recentTick.Keys))
                            if (now - _recentTick[k2] > 120000) { _recentTick.Remove(k2); _recentNorm.Remove(k2); }
                    }
                    if (_lastHandled.Count > 128)
                    {
                        foreach (long k4 in new List<long>(_lastHandled.Keys))
                            if (now - _lastHandled[k4] > 120000) { _lastHandled.Remove(k4); _lastSeen.Remove(k4); }
                    }
                    _history.Insert(0, item);
                    while (_history.Count > 30) _history.RemoveAt(_history.Count - 1);
                }
                Interlocked.Increment(ref _statCaptured);
                Log.I("捕获通知：" + appName + " / " + item.Title + " / " + item.Body);
                Mods.Raise("notify", item);
            }
            catch (Exception ex) { Log.W("通知处理异常：" + ex.Message); }
            finally { lock (_gate) _inflight.Remove(hk); }
        }

        // 跨来源去重：同一句柄/同一条 Toast 的重复由签名与窗口去重负责；
        // 只有“来源不同但文本相同”的短窗口重叠（OCR 与 Toast 同时抓到同一条）才拦。
        // 旧版不分来源统一 3 秒拦截，会把同一联系人 3 秒内连发的两条相同消息吞掉。
        private static bool PassBurstLocked(string app, string norm, long now, string source)
        {
            if (string.IsNullOrEmpty(norm)) return true;
            string k = (app ?? "") + "|" + norm;
            if (_recentBurst.TryGetValue(k, out long last) && now - last < 1800
                && _recentBurstSrc.TryGetValue(k, out string prevSrc)
                && !string.Equals(prevSrc, source, StringComparison.Ordinal))
            {
                _recentBurst[k] = now;
                _recentBurstSrc[k] = source;
                return false;
            }
            _recentBurst[k] = now;
            _recentBurstSrc[k] = source;
            if (_recentBurst.Count > 160)
            {
                foreach (string x in new List<string>(_recentBurst.Keys))
                    if (now - _recentBurst[x] > 15000) { _recentBurst.Remove(x); _recentBurstSrc.Remove(x); }
            }
            return true;
        }

        /// <summary>判断窗口是否是该进程的主窗口/普通应用窗口，而不是独立 Toast。</summary>
        private static bool IsProcessMainWindow(IntPtr hwnd, uint pid)
        {
            try
            {
                using (var p = Process.GetProcessById((int)pid))
                    if (p.MainWindowHandle == hwnd) return true;
            }
            catch { }
            try
            {
                int st = Nat.GetWindowLong(hwnd, -16);
                bool thick = (st & 0x00040000) != 0; // WS_THICKFRAME
                bool minmax = (st & 0x00030000) == 0x00030000; // 最小化 + 最大化按钮
                if (thick && minmax) return true;
            }
            catch { }
            return false;
        }

        private static void RecordReject(string reason)
        {
            Interlocked.Increment(ref _statFiltered);
            lock (_statGate)
            {
                _rejectReasons.TryGetValue(reason, out int n);
                _rejectReasons[reason] = n + 1;
            }
        }

        public static string CaptureStateText()
        {
            int sweep = Volatile.Read(ref _statSweep);
            int looked = Volatile.Read(ref _statLooked);
            int captured = Volatile.Read(ref _statCaptured);
            int filtered = Volatile.Read(ref _statFiltered);
            string rejects = "-";
            lock (_statGate)
            {
                if (_rejectReasons.Count > 0)
                {
                    var list = new List<KeyValuePair<string, int>>(_rejectReasons);
                    list.Sort((a, b) => b.Value.CompareTo(a.Value));
                    var sb = new StringBuilder();
                    for (int i = 0; i < list.Count && i < 6; i++)
                    {
                        if (i > 0) sb.Append(",");
                        sb.Append(list[i].Key).Append("=").Append(list[i].Value);
                    }
                    rejects = sb.ToString();
                }
            }
            int hist;
            lock (_gate) hist = _history.Count;
            return "notify-capture: sweep=" + sweep + " looked=" + looked + " captured=" + captured
                + " filtered=" + filtered + " | rejects=" + rejects + " | history=" + hist;
        }

        /// <summary>IPC 过滤规则自测：输入 app/aumid/title/body，返回会进岛的规范化结果或拒绝原因。</summary>
        public static string EvaluateFilter(string raw)
        {
            string[] p = (raw ?? "").Split('|');
            string display = p.Length > 0 ? p[0] : "";
            string aumid = p.Length > 1 ? p[1] : "";
            string title0 = p.Length > 2 ? p[2] : "";
            string body0 = p.Length > 3 ? p[3] : "";
            bool bridge = PhoneNotifyHub.IsBridgeName(display, aumid);
            string app = bridge ? PhoneNotifyHub.FriendlyBridge(display, aumid) : NotifyFilter.DesktopAppName(display, aumid);
            if (app == null) return "REJECT|未知或未支持的来源";
            NotifyFilter.SplitMessage(app, title0, body0, out string title, out string body);
            string reason = NotifyFilter.NoiseReason(app, title, body);
            if (reason != null) return "REJECT|" + reason;
            return "OK|app=" + app + "|title=" + title + "|body=" + body;
        }

        private static string Norm(string s)
        {
            var sb = new StringBuilder((s ?? "").Length);
            foreach (char c in s ?? "")
            {
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        // 通知静默期：暴力模式开场卡展开的那两秒，任何外部通知（包括自己弹的
        // 托盘气泡被通知中心捕获回来的那几条）都不许插队，否则开场卡会被
        // “系统·共有 N 条消息”顶掉，看起来莫名其妙。
        private static long _muteUntil;

        internal static void MuteFor(int ms)
        {
            long until = Environment.TickCount64 + Math.Max(0, ms);
            lock (_gate) _muteUntil = until;
        }

        // 外部通知源（手机互联 / 通知中心 Toast / 本机提示）统一从这里进岛：
        // 走与窗口 OCR 相同的历史与去重，避免同一条消息被两条通道各弹一次。
        internal static bool PublishExternal(NotifyItem item, bool dedupe, string source = "phone")
        {
            if (item == null) return false;
            string norm = NotifyFilter.NormKey((item.Title ?? "") + "|" + (item.Body ?? ""));
            long now = Environment.TickCount64;
            lock (_gate)
            {
                if (now < _muteUntil)
                {
                    Log.I("通知静默期，暂不展示：" + item.Title);
                    return false;
                }
                if (norm.Length >= 3 && !PassBurstLocked(item.App ?? "", norm, now, source))
                {
                    Log.I("跨来源重复通知已拦截：" + item.App + " / " + item.Title);
                    return false;
                }
                if (dedupe && norm.Length >= 4)
                {
                    string allKey = (item.App ?? "") + "|" + norm;
                    if (_recentAll.TryGetValue(allKey, out long last) && now - last < 30000) return false;
                    _recentAll[allKey] = now;
                    if (_recentAll.Count > 96)
                    {
                        foreach (string k in new List<string>(_recentAll.Keys))
                            if (now - _recentAll[k] > 120000) _recentAll.Remove(k);
                    }
                }
                _history.Insert(0, item);
                while (_history.Count > 30) _history.RemoveAt(_history.Count - 1);
            }
            string label = source == "toast" ? "接收通知中心 Toast："
                : source == "self" ? "本机提示：" : "接收手机互联通知：";
            Log.I(label + item.App + " / " + item.Title + " / " + item.Body);
            Mods.Raise("notify", item);
            return true;
        }

        private static double Sim(string a, string b)
        {
            if (a == b) return 1;
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0;
            if (a.Length < 4 || b.Length < 4)
                return a.Contains(b) || b.Contains(a) ? 0.9 : 0;
            var grams = new Dictionary<string, int>();
            for (int i = 0; i < a.Length - 1; i++)
            {
                string g = a.Substring(i, 2);
                grams[g] = grams.TryGetValue(g, out int n) ? n + 1 : 1;
            }
            int hit = 0, total = b.Length - 1;
            for (int i = 0; i < b.Length - 1; i++)
            {
                string g = b.Substring(i, 2);
                if (grams.TryGetValue(g, out int n) && n > 0) { hit++; grams[g] = n - 1; }
            }
            return 2.0 * hit / (a.Length - 1 + total);
        }

        private static string InferApp(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            string l = s.ToLowerInvariant();
            if (l.Contains("deepseek") || s.Contains("深度求索")) return "DeepSeek";
            if (l.Contains("chatgpt") || l.Contains("openai")) return "ChatGPT";
            if (l.Contains("doubao") || s.Contains("豆包")) return "豆包";
            if (l.Contains("kimi") || l.Contains("moonshot")) return "Kimi";
            if (l.Contains("claude") || l.Contains("anthropic")) return "Claude";
            if (l.Contains("gemini") || l.Contains("google ai studio")) return "Gemini";
            if (l.Contains("copilot")) return "Copilot";
            if (l.Contains("perplexity")) return "Perplexity";
            if (l.Contains("qwen") || s.Contains("通义")) return "通义千问";
            if (s.Contains("元宝") || l.Contains("yuanbao")) return "腾讯元宝";
            if (s.Contains("混元") || l.Contains("hunyuan")) return "腾讯混元";
            if (s.Contains("文心") || l.Contains("ernie")) return "文心一言";
            if (s.Contains("星火") || l.Contains("sparkdesk")) return "讯飞星火";
            if (s.Contains("智谱") || l.Contains("chatglm")) return "智谱清言";
            if (l.Contains("poe")) return "Poe";
            if (s.Contains("微信") || s.Contains("WeChat")) return "微信";
            if (s.Contains("QQ") || s.Contains("TIM")) return "QQ";
            if (s.Contains("小红书")) return "小红书";
            if (s.Contains("百度网盘")) return "百度网盘";
            if (s.Contains("钉钉") || s.Contains("DingTalk")) return "钉钉";
            if (s.Contains("飞书") || s.Contains("Feishu") || s.Contains("Lark")) return "飞书";
            if (s.Contains("Edge")) return "Edge";
            if (s.Contains("Chrome") || s.Contains("谷歌浏览器")) return "Chrome";
            if (s.Contains("Telegram")) return "Telegram";
            if (s.Contains("Discord")) return "Discord";
            if (s.Contains("闹钟") || s.Contains("时钟") || s.Contains("Alarm")) return "时钟";
            return null;
        }

        private static bool IsShellNoise(string cls, string title)
        {
            string c = cls.ToLowerInvariant();
            string[] bad = { "shell_traywnd", "traynotifywnd", "notifyiconoverflow", "progman", "workerw",
                             "tasklistthumbnail", "multitaskingview", "xamlexplorerhost", "startmenuexperience",
                             "shellhook", "tooltips_class32", "sysshadow", "popuphost", "popupwindow" };
            foreach (var b in bad) if (c.Contains(b)) return true;
            if (title == "运行中的应用程序" || title == "任务视图" || title == "主机弹出窗口") return true;
            return false;
        }

        // 非白名单进程：只认屏幕右下角 toast 区域的弹窗，避免误报菜单/提示
        private static bool IsCornerPopup(IntPtr hwnd)
        {
            try
            {
                var wa = Screen.PrimaryScreen.WorkingArea;
                Nat.GetWindowRect(hwnd, out var rc);
                int w = rc.Width, h = rc.Height;
                if (w < 200 || w > 720 || h < 50 || h > 340) return false;
                bool bottomRight = rc.Bottom > wa.Bottom - 280 && rc.Right > wa.Right - 560;
                int cx = (rc.Left + rc.Right) / 2;
                bool topCenter = rc.Top < 150 && Math.Abs(cx - (wa.Left + wa.Width / 2)) < 480;
                // Windows 11 默认把 Toast 放在右上角，互联软件的自家通知小窗也常停在这里。
                bool topRight = rc.Top < 160 && rc.Right > wa.Right - 360;
                return bottomRight || topCenter || topRight;
            }
            catch { return false; }
        }

        private static string CleanBody(string body, string head, string appName)
        {
            const string lead = "，,。！!：:；;-— \t\r\n·|";
            string s = (body ?? "").Trim().Trim(lead.ToCharArray()).Trim();
            if (head != null && head.Length > 1 && s.StartsWith(head, StringComparison.OrdinalIgnoreCase))
                s = s.Substring(head.Length).Trim(lead.ToCharArray()).Trim();
            if (appName != null && appName.Length > 1 && s.StartsWith(appName, StringComparison.OrdinalIgnoreCase))
                s = s.Substring(appName.Length).Trim(lead.ToCharArray()).Trim();
            return Tighten(s);
        }

        // OCR 会把中文逐字拆开：仅去掉“汉字 空格 汉字”里的空格，保留英文/数字间空格
        private static string Tighten(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == ' ' || c == '\u3000')
                {
                    char prev = i > 0 ? s[i - 1] : '\0';
                    char next = i + 1 < s.Length ? s[i + 1] : '\0';
                    if (IsCjk(prev) && IsCjk(next)) continue;
                }
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        private static bool IsCjk(char c) => c >= 0x4E00 && c <= 0x9FFF;

        private static string FriendlyName(string proc)
        {
            switch (proc.ToLowerInvariant())
            {
                case "wechat": case "weixin": return "微信";
                case "wxwork": case "wecom": return "企业微信";
                case "qq": case "qqnt": return "QQ";
                case "xiaohongshu": return "小红书";
                case "baidunetdisk": return "百度网盘";
                case "chrome": return "Chrome";
                case "msedge": return "Edge";
                case "explorer": case "shellexperiencehost": return "系统";
                case "dingtalk": return "钉钉";
                case "feishu": case "lark": return "飞书";
                case "gameviewer": return "网易UU远程";
                case "phoneexperiencehost": case "yourphone": case "phonelink": return "手机连接";
                case "pcconnect": case "opluspcconnect": case "oppopcconnect": case "oppoconnect":
                case "colorosconnect": return "跨屏互联";
                case "mismartshare": case "xiaomipcmanager": case "miconnect": case "miui+": return "小米妙享";
                case "pcmanager": case "huaweipcmanager": case "multiscreencollaboration": return "华为多屏协同";
                case "vivopcmanager": case "vivoeasyshare": case "easyshare": case "vivoconnect": return "vivo 互联";
                case "samsungflow": case "samsungflowservice": return "Samsung Flow";
                case "honorshare": case "honorpcmanager": return "荣耀互联";
                case "deepseek": case "deepseek desktop": case "deepseek-desktop": case "deepseek-harness": return "DeepSeek";
                case "deepseek 启境版": case "deepseek启境版": return "DeepSeek";
                case "chatgpt": case "openai": return "ChatGPT";
                case "doubao": case "doubao desktop": return "豆包";
                case "kimi": case "moonshot": return "Kimi";
                case "claude": case "anthropic": return "Claude";
                case "gemini": case "google ai studio": return "Gemini";
                case "copilot": return "Copilot";
                case "perplexity": return "Perplexity";
                case "poe": return "Poe";
                case "qwen": case "tongyi": return "通义千问";
                case "yuanbao": return "腾讯元宝";
                case "hunyuan": return "腾讯混元";
                case "wenxin": case "ernie": return "文心一言";
                case "coze": return "扣子";
                case "cursor": return "Cursor";
                case "windsurf": return "Windsurf";
                case "cherrystudio": return "Cherry Studio";
                case "chatbox": return "Chatbox";
                case "lm studio": return "LM Studio";
                case "ollama": return "Ollama";
                case "jan": return "Jan";
                case "msty": return "Msty";
                case "zhipu": case "chatglm": return "智谱清言";
                case "sparkdesk": case "xinghuo": return "讯飞星火";
                case "sider": return "Sider";
                case "monica": return "Monica";
                default: return proc;
            }
        }

        private static string GetClass(IntPtr h)
        {
            var sb = new StringBuilder(256);
            Nat.GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        private static string GetTitle(IntPtr h)
        {
            var sb = new StringBuilder(512);
            Nat.GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        private static string ExtractText(IntPtr hwnd, Nat.RECT rc, bool toastLike)
        {
            var parts = new List<string>();
            string t = GetTitle(hwnd);
            if (!string.IsNullOrWhiteSpace(t)) parts.Add(t.Trim());

            EnumChildText(hwnd, parts, 0);
            string joined = string.Join("\n", parts).Trim();
            // 子窗口/标题已给出可读文本就优先使用，OCR 仅在文本过少时兜底（避免 OCR 抖动产生重复）
            if (joined.Length >= 8) return joined;
            string ocr = OcrWindow(hwnd, rc);
            if (!string.IsNullOrWhiteSpace(ocr))
            {
                if (string.IsNullOrEmpty(joined)) return ocr;
                string a = ocr.Replace(" ", "").Replace("\n", "");
                string b = joined.Replace(" ", "").Replace("\n", "");
                if (a.Contains(b)) return ocr;
                return (joined + "\n" + ocr).Trim();
            }
            return joined;
        }

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWnd, EnumProc lpEnumFunc, IntPtr lParam);
        private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

        private static void EnumChildText(IntPtr parent, List<string> parts, int depth)
        {
            if (depth > 3 || parts.Count > 8) return;
            EnumChildWindows(parent, (h, l) =>
            {
                try
                {
                    var sb = new StringBuilder(512);
                    Nat.GetWindowText(h, sb, sb.Capacity);
                    string s = sb.ToString().Trim();
                    if (s.Length > 0 && !parts.Contains(s)) parts.Add(s);
                    EnumChildText(h, parts, depth + 1);
                }
                catch { }
                return true;
            }, IntPtr.Zero);
        }

        // ---------- OCR ----------
        private static Windows.Media.Ocr.OcrEngine _ocr;
        private static readonly object _ocrLock = new object();

        private static Windows.Media.Ocr.OcrEngine Ocr
        {
            get
            {
                if (_ocr != null) return _ocr;
                try
                {
                    foreach (var lang in new[] { "zh-Hans-CN", "zh-Hans", "en-US" })
                    {
                        var engine = Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(lang));
                        if (engine != null) { _ocr = engine; return _ocr; }
                    }
                    _ocr = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
                }
                catch (Exception ex) { Log.W("OCR 初始化失败：" + ex.Message); }
                return _ocr;
            }
        }

        private static string OcrWindow(IntPtr hwnd, Nat.RECT rc)
        {
            try
            {
                var e = Ocr;
                if (e == null) return "";
                int w = Math.Min(rc.Width, (int)Windows.Media.Ocr.OcrEngine.MaxImageDimension);
                int h = Math.Min(rc.Height, (int)Windows.Media.Ocr.OcrEngine.MaxImageDimension);
                if (w < 40 || h < 20) return "";

                using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                {
                    if (!CaptureWindow(hwnd, bmp))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(rc.Left, rc.Top, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
                    }

                    byte[] png, pngInv = null;
                    Bitmap big = null;
                    try
                    {
                        Bitmap src = bmp;
                        // 小窗（微信/QQ 自绘弹窗）按 3 倍放大，其余按 2 倍，提升首行加粗发送者的 OCR 命中率。
                        int scale = w < 400 ? 3 : (w < 720 ? 2 : 1);
                        if (scale > 1 && h * scale <= (int)Windows.Media.Ocr.OcrEngine.MaxImageDimension
                            && w * scale <= (int)Windows.Media.Ocr.OcrEngine.MaxImageDimension)
                        {
                            big = new Bitmap(w * scale, h * scale, PixelFormat.Format32bppArgb);
                            using (var bg = Graphics.FromImage(big))
                            {
                                bg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                                bg.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                                bg.DrawImage(bmp, 0, 0, w * scale, h * scale);
                            }
                            src = big;
                        }
                        using (var ms = new MemoryStream())
                        {
                            src.Save(ms, ImageFormat.Png);
                            png = ms.ToArray();
                        }
                        // 深色主题弹窗：白字深底在 Windows OCR 下首行容易丢；同时生成反相浅底版本作为兜底。
                        if (src.Width > 4 && src.Height > 4)
                        {
                            try
                            {
                                using (var inv = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb))
                                {
                                    using (var g2 = Graphics.FromImage(inv))
                                    using (var ia = new ImageAttributes())
                                    {
                                        ia.SetColorMatrix(new ColorMatrix(new[]
                                        {
                                            new float[] { -1, 0, 0, 0, 0 },
                                            new float[] { 0, -1, 0, 0, 0 },
                                            new float[] { 0, 0, -1, 0, 0 },
                                            new float[] { 0, 0, 0, 1, 0 },
                                            new float[] { 1, 1, 1, 0, 1 }
                                        }));
                                        g2.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height),
                                            0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
                                    }
                                    using (var ms2 = new MemoryStream())
                                    {
                                        inv.Save(ms2, ImageFormat.Png);
                                        pngInv = ms2.ToArray();
                                    }
                                }
                            }
                            catch { pngInv = null; }
                        }
                    }
                    finally { if (big != null) big.Dispose(); }

                    string txt = OcrPng(e, png);
                    if (pngInv != null && OcrScore(txt) < 30)
                    {
                        string txt2 = OcrPng(e, pngInv);
                        if (OcrScore(txt2) > OcrScore(txt)) txt = txt2;
                    }
                    return txt;
                }
            }
            catch (Exception ex)
            {
                Log.W("OCR 识别失败：" + ex.Message);
                return "";
            }
        }

        private static int OcrScore(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int chars = 0, lines = 1;
            foreach (char c in s)
            {
                if (c == '\n') lines++;
                else if (!char.IsWhiteSpace(c)) chars++;
            }
            // 行数权重更高：多识别出“发送者”一行比多识别几个正文错字更有价值。
            return chars + lines * 12;
        }

        private static string OcrPng(Windows.Media.Ocr.OcrEngine e, byte[] png)
        {
            if (e == null || png == null || png.Length == 0) return "";
            var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            try
            {
                using (var dw = new Windows.Storage.Streams.DataWriter(ras.GetOutputStreamAt(0)))
                {
                    dw.WriteBytes(png);
                    dw.StoreAsync().AsTask().GetAwaiter().GetResult();
                    dw.FlushAsync().AsTask().GetAwaiter().GetResult();
                    dw.DetachStream();
                }
                var decoder = Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras).AsTask().GetAwaiter().GetResult();
                var sb = decoder.GetSoftwareBitmapAsync().AsTask().GetAwaiter().GetResult();
                try
                {
                    Windows.Media.Ocr.OcrResult result;
                    lock (_ocrLock)
                    {
                        result = e.RecognizeAsync(sb).AsTask().GetAwaiter().GetResult();
                    }
                    if (result == null) return "";
                    // 保留行结构：多行 OCR 的首行通常是发送者/会话名，后续行是消息正文。
                    if (result.Lines != null && result.Lines.Count > 0)
                    {
                        var sb2 = new StringBuilder();
                        for (int li = 0; li < result.Lines.Count; li++)
                        {
                            string line = (result.Lines[li]?.Text ?? "").Trim();
                            if (line.Length == 0) continue;
                            if (sb2.Length > 0) sb2.Append('\n');
                            sb2.Append(line);
                        }
                        if (sb2.Length > 0) return sb2.ToString().Trim();
                    }
                    return result.Text.Replace("\r", "\n").Replace("\n ", "\n").Trim();
                }
                finally { (sb as IDisposable)?.Dispose(); }
            }
            catch { return ""; }
            finally { (ras as IDisposable)?.Dispose(); }
        }

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        private static bool CaptureWindow(IntPtr hwnd, Bitmap bmp)
        {
            try
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    bool ok = PrintWindow(hwnd, hdc, 2);
                    g.ReleaseHdc(hdc);
                    if (!ok || IsMostlyBlank(bmp)) return false;
                }
                return true;
            }
            catch { return false; }
        }

        private static bool IsMostlyBlank(Bitmap bmp)
        {
            int sx = Math.Max(1, bmp.Width / 16), sy = Math.Max(1, bmp.Height / 8);
            int dark = 0, n = 0;
            for (int y = 0; y < bmp.Height; y += sy)
                for (int x = 0; x < bmp.Width; x += sx)
                {
                    var c = bmp.GetPixel(x, y);
                    n++;
                    if (c.R < 16 && c.G < 16 && c.B < 16) dark++;
                }
            return n > 0 && dark > n * 0.9;
        }

        public static string OcrProbe(int x, int y, int w, int h)
        {
            var rc = new Nat.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
            return OcrWindow(IntPtr.Zero, rc);
        }

        // ---------- jump ----------
        public static void Jump(NotifyItem item)
        {
            if (item == null) return;
            var f = App.Island;
            if (f != null && f.InvokeRequired)
            {
                try { f.BeginInvoke(new Action(() => Jump(item))); } catch { }
                return;
            }
            DoJump(item);
        }

        private static void DoJump(NotifyItem item)
        {
            try
            {
                if (item.Hwnd != IntPtr.Zero && Nat.IsWindow(item.Hwnd) && Nat.IsWindowVisible(item.Hwnd))
                {
                    Nat.GetWindowRect(item.Hwnd, out var rc);
                    var screen = new Nat.POINT((rc.Left + rc.Right) / 2, (rc.Top + rc.Bottom) / 2);
                    // 岛本身可能正好压在弹窗上（刘海模式），先让开再点，避免点回自己
                    bool was = App.Island != null && App.Island.Visible;
                    try { if (was) App.Island.Hide(); } catch { }
                    Thread.Sleep(90);
                    var save = System.Windows.Forms.Cursor.Position;
                    Nat.SetCursorPos(screen.X, screen.Y);
                    Nat.mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                    Nat.mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(70);
                    Nat.SetCursorPos(save.X, save.Y);
                    try { if (was && App.Island != null) App.Island.Show(); } catch { }
                    Log.I("已点击源弹窗并激活应用：" + item.App);
                }
                ActivateApp(item.App);
            }
            catch (Exception ex) { Log.W("跳转失败：" + ex.Message); }
        }

        private static void ActivateApp(string appName)
        {
            uint self = (uint)Process.GetCurrentProcess().Id;
            IntPtr best = IntPtr.Zero;
            int bestArea = 0;
            Nat.EnumWindows((h, l) =>
            {
                try
                {
                    if (!Nat.IsWindowVisible(h)) return true;
                    Nat.GetWindowThreadProcessId(h, out uint pid);
                    if (pid == 0 || pid == self) return true;
                    string proc = Process.GetProcessById((int)pid).ProcessName;
                    if (!_apps.Contains(proc)) return true;
                    if (FriendlyName(proc) != appName) return true;
                    Nat.GetWindowRect(h, out var r);
                    int area = Math.Max(0, r.Width) * Math.Max(0, r.Height);
                    if (area > bestArea && r.Width > 400)
                    {
                        bestArea = area; best = h;
                    }
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            if (best != IntPtr.Zero)
            {
                Nat.ShowWindow(best, 9);
                Nat.SetForegroundWindow(best);
            }
        }

        public static void Stop()
        {
            try { if (_hook != IntPtr.Zero) Nat.UnhookWinEvent(_hook); } catch { }
            _hook = IntPtr.Zero;
            try { if (_sweep != null) { _sweep.Dispose(); _sweep = null; } } catch { }
        }
    }
}
