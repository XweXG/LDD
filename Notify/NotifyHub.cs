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
        private static readonly HashSet<string> _apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "WeChat", "Weixin", "WeChatAppEx", "WeChatApp", "WXWork", "WeCom",
            "QQ", "QQNT", "TIM", "DingTalk", "Feishu", "Lark",
            "Xiaohongshu", "BaiduNetdisk", "chrome", "msedge", "firefox",
            "Telegram", "Discord", "explorer", "ShellExperienceHost", "ApplicationFrameHost",
            // 手机厂商互联 / Windows 手机连接：通知可能是自家小窗，也可能走系统 Toast
            "PhoneExperienceHost", "YourPhone", "PhoneLink", "PCConnect", "OplusPCConnect",
            "OppoPCConnect", "OppoConnect", "ColorOSConnect", "MiSmartShare", "XiaomiPCManager",
            "MiConnect", "MIUI+", "PCManager", "HuaweiPCManager", "MultiScreenCollaboration",
            "vivoPCManager", "vivoEasyShare", "EasyShare", "vivoConnect", "SamsungFlow",
            "SamsungFlowService", "HonorShare", "HonorPCManager",
            // 主流 AI 桌面端：只在出现 toast/悬浮气泡时收，不把主聊天窗口当通知
            "DeepSeek", "DeepSeek Desktop", "deepseek-desktop", "deepseek-harness",
            "DeepSeek 启境版", "DeepSeek启境版",
            "ChatGPT", "OpenAI", "Doubao", "Doubao Desktop", "Kimi", "Moonshot",
            "Claude", "Anthropic", "Gemini", "Google AI Studio", "Copilot",
            "Perplexity", "Poe", "Qwen", "Tongyi", "Yuanbao", "Hunyuan", "Wenxin",
            "Ernie", "Coze", "Cursor", "Windsurf", "CherryStudio", "Chatbox",
            "LM Studio", "Ollama", "Jan", "Msty", "Zhipu", "ChatGLM", "SparkDesk",
            "Xinghuo", "Sider", "Monica"
        };
        // 这些是大型编辑/工作台主窗口，不可能是系统 toast；曾把 CapCut 的整个
        // 时间线 UI 当通知刷到岛上，必须直接拒绝。
        private static readonly HashSet<string> _denyApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CapCut", "JianyingPro", "剪映", "XGWork", "XG Work", "XGFlow", "XG Flow",
            "Premiere", "Adobe Premiere Pro", "AfterFX", "Photoshop", "Illustrator",
            "Resolve", "DaVinci Resolve", "Code", "devenv", "Figma",
            // 资源管理器/系统壳的导航窗格、详细信息窗格会被 OCR 成“系统通知”，
            // 用户看到的就是连续不断的假消息；文件类系统提示不再进岛。
            "explorer"
        };

        private static readonly HashSet<string> _aiApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DeepSeek", "DeepSeek Desktop", "deepseek-desktop", "deepseek-harness",
            "DeepSeek 启境版", "DeepSeek启境版",
            "ChatGPT", "OpenAI", "Doubao", "Doubao Desktop", "Kimi", "Moonshot",
            "Claude", "Anthropic", "Gemini", "Google AI Studio", "Copilot",
            "Perplexity", "Poe", "Qwen", "Tongyi", "Yuanbao", "Hunyuan", "Wenxin",
            "Ernie", "Coze", "Cursor", "Windsurf", "CherryStudio", "Chatbox",
            "LM Studio", "Ollama", "Jan", "Msty", "Zhipu", "ChatGLM", "SparkDesk",
            "Xinghuo", "Sider", "Monica"
        };

        private static readonly List<NotifyItem> _history = new List<NotifyItem>();
        private static readonly Dictionary<long, string> _recentNorm = new Dictionary<long, string>();
        private static readonly Dictionary<long, long> _recentTick = new Dictionary<long, long>();
        private static readonly Dictionary<string, long> _recentAll = new Dictionary<string, long>();
        private static readonly object _gate = new object();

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
                // 兜底轮询：部分自绘弹窗不发 SHOW 事件，或在我们启动前已出现
                _sweep = new System.Threading.Timer(_ => Sweep(), null, 700, 900);
                Log.I("通知监听已启动（事件钩子 + 轮询兜底 + OCR）");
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
                uint self = (uint)Process.GetCurrentProcess().Id;
                Nat.EnumWindows((h, l) =>
                {
                    try
                    {
                        if (!LooksLikeToast(h)) return true;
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
            Nat.GetWindowRect(hwnd, out var rc);
            int w = rc.Width, h = rc.Height;
            if (w < 200 || w > 760 || h < 44 || h > 400) return false;
            string cls = GetClass(hwnd).ToLowerInvariant();
            if (cls.Contains("tooltip") || cls.Contains("menu") || cls.Contains("ldd")) return false;
            bool shape = (w >= 240 && w <= 700 && h >= 56 && h <= 340);
            if (!shape && !(cls.Contains("toast") || cls.Contains("popup") || cls.Contains("notify") || cls.Contains("float"))) return false;
            var wa = Screen.PrimaryScreen.WorkingArea;
            bool bottomRight = rc.Bottom > wa.Bottom - 300 && rc.Right > wa.Right - 600;
            int cx = (rc.Left + rc.Right) / 2;
            bool topCenter = rc.Top < 140 && Math.Abs(cx - (wa.Left + wa.Width / 2)) < 480;
            // Win11 的系统通知默认在右上角，不能再只认“顶部居中”。
            bool topRight = rc.Top < 160 && rc.Right > wa.Right - 40;
            return bottomRight || topCenter || topRight;
        }

        private static void HandleWindow(IntPtr hwnd)
        {
            if (!Nat.IsWindowVisible(hwnd)) return;
            Nat.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return;
            string proc;
            try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { return; }
            // XG Work 自己的壳层/性能浮层不是系统通知，否则会不断盖掉岛上正在播的动画。
            string pl = proc.ToLowerInvariant();
            if (pl.Contains("xgwork") || pl.Contains("xgflow") || pl == "xg flow") return;
            // Windows 手机连接统一走通知中心监听，避免同一条手机消息既被 Toast OCR
            // 抓一次、又被 UserNotificationListener 抓一次。
            if (PhoneNotifyHub.IsReady &&
                (pl.Contains("phoneexperiencehost") || pl.Contains("yourphone") || pl.Contains("phonelink")))
                return;
            if (_denyApps.Contains(proc)) return;
            bool known = _apps.Contains(proc);
            bool ai = _aiApps.Contains(proc);
            if (!known && !IsCornerPopup(hwnd)) return;

            string cls = GetClass(hwnd);
            string title = GetTitle(hwnd);
            if (IsShellNoise(cls, title)) return;
            if (!known)
            {
                // 未在白名单里的进程，只接受类名明确是 toast/popup/notify 的窗口；
                // 不能再把任意“屏幕顶部居中的小窗口”当通知，CapCut 这类编辑器
                // 的浮动面板就是这样被误收进来的。
                string cl = cls.ToLowerInvariant();
                bool explicitToast = cl.Contains("toast") || cl.Contains("notify") || cl.Contains("balloon");
                if (!explicitToast) return;
            }
            Nat.GetWindowRect(hwnd, out var rc);
            int w = rc.Width, h = rc.Height;
            if (w < 160 || w > 1000 || h < 40 || h > 620) return;
            if (rc.Bottom > Screen.PrimaryScreen.Bounds.Bottom + 40) return;

            // 只接受疑似弹窗：标题/类名带提示，或尺寸符合 toast 比例
            bool toastLike = cls.ToLowerInvariant().Contains("toast") || cls.ToLowerInvariant().Contains("popup")
                || cls.ToLowerInvariant().Contains("notify") || cls.ToLowerInvariant().Contains("float")
                || (w >= 240 && w <= 640 && h >= 60 && h <= 260);
            // 普通应用的主窗口不是通知：只有 class/尺寸像 toast，或停在屏幕角落的小气泡才收。
            // 系统通知宿主本身例外，否则 Windows 原生通知会被一起挡掉。
            if (!toastLike && !IsCornerPopup(hwnd))
            {
                string pp = (proc ?? "").ToLowerInvariant();
                bool host = pp.Contains("shellexperiencehost") || pp.Contains("applicationframehost")
                    || pp.Contains("systemsettings") || pp == "explorer";
                // 资源管理器主窗口、系统设置主窗口仍然不是通知；只有真正的 toast 才放行。
                if (!host || !toastLike) return;
            }

            string body = ExtractText(hwnd, rc, toastLike);
            if (string.IsNullOrWhiteSpace(body) && string.IsNullOrWhiteSpace(title)) return;
            if (body.Length < 2 && title.Length < 2) return;
            string bx = body.Trim();
            if (bx == "运行中的应用程序" || bx == "任务视图" || bx == "系统") return;

            string key = hwnd.ToInt64() + "|" + (title + body).GetHashCode();
            long now = Environment.TickCount64;

            string appName = FriendlyName(proc);
            // 系统通知宿主本身不知道来源；浏览器/桌面端的 AI 通知则尽量从标题正文还原，
            // 这样 DeepSeek、ChatGPT、豆包、Kimi 等会显示成对应 AI，而不是统称 Chrome。
            // 只有系统通知宿主和浏览器不知道来源，才从标题/正文猜 AI。
            // 普通桌面程序（例如 XG Work 的 AI 配置页）即使正文出现 OpenAI/ChatGPT
            // 也不能被误判成 AI 通知，否则会把主窗口内容整段弹到岛上。
            if (appName == "系统" || appName == "Chrome" || appName == "Edge")
                appName = InferApp(title + " " + body) ?? appName;
            string head = string.IsNullOrWhiteSpace(title) ? appName : title.Trim();
            string text = CleanBody(body, head, appName);
            if (string.IsNullOrWhiteSpace(text) && appName != "系统") text = head;
            if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(title)) return;
            // 拖拽预览、托盘溢出窗口、XAML 嗅探器不是通知，别让它们反复弹岛。
            string raw = title + "|" + body;
            if (raw.Contains("系统托盘溢出窗口") || raw.Contains("DesktopWindowXamlSource")) return;
            // 资源管理器/系统壳的控件名、文件操作菜单、剪辑器时间线文字被 OCR 后
            // 很像“消息”，但都是纯 UI 噪声，直接丢弃。
            string[] junk = { "ShellView", "Non Client Input Sink", "命名空间树状", "详细信息窗格",
                              "导航窗格", "参与创作的艺术家", "重命名共享删除", "复制我的手机",
                              "Microsoft Clipchamp", "Input Capture Window", "Output Painter",
                              "DX Child Window" };
            foreach (var j in junk) if (raw.Contains(j)) return;
            if (head == "Drag" || text == "Drag" || text == "+ 复制" || text == "复制") return;

            var item = new NotifyItem
            {
                App = appName,
                Title = head.Length > 40 ? head.Substring(0, 40) : head,
                Body = text.Length > 220 ? text.Substring(0, 220) : text,
                Hwnd = hwnd,
                Time = DateTime.Now,
                Key = key
            };
            string norm = Norm(title + "|" + body);
            lock (_gate)
            {
                // 静默期内连 OCR/Toast 捕获也一并挡掉：暴力模式开场卡那两秒
                // 只允许它自己占着岛，任何插队都会让开场卡变成“系统通知”。
                if (Environment.TickCount64 < _muteUntil) return;
                long k = hwnd.ToInt64();
                long last = 0;
                if (_recentTick.TryGetValue(k, out last))
                {
                    string prev = _recentNorm[k] ?? "";
                    // 同一句柄：内容几乎一样（OCR 抖动/轮询重复）就忽略；内容明显不同视为新消息放行
                    if (now - last < 10000 && Sim(prev, norm) > 0.82) return;
                    if (now - last < 60000 && prev == norm) return;
                }
                _recentTick[k] = now;
                _recentNorm[k] = norm;
                // 跨句柄去重：UU 远程等每分钟新建一个相同 toast 窗口，按内容拦掉。
                if (norm.Length >= 4)
                {
                    long allLast;
                    // 同一 App 的同一句内容 30 秒内只放行一次，不再用 5 分钟全局拦截：
                    // 之前“新消息/查看”这类短句会被误判成旧提示，用户连收几条都看不到。
                    string allKey = appName + "|" + norm;
                    if (_recentAll.TryGetValue(allKey, out allLast) && now - allLast < 30000) return;
                    _recentAll[allKey] = now;
                    if (_recentAll.Count > 96)
                    {
                        foreach (var key3 in new List<string>(_recentAll.Keys))
                            if (now - _recentAll[key3] > 120000) _recentAll.Remove(key3);
                    }
                }
                if (_recentTick.Count > 64)
                {
                    foreach (var key2 in new List<long>(_recentTick.Keys))
                        if (now - _recentTick[key2] > 120000) { _recentTick.Remove(key2); _recentNorm.Remove(key2); }
                }
                _history.Insert(0, item);
                while (_history.Count > 30) _history.RemoveAt(_history.Count - 1);
            }
            Log.I("捕获通知：" + appName + " / " + item.Title + " / " + item.Body);
            Mods.Raise("notify", item);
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

        // 外部通知源（手机互联 / 通知中心）统一从这里进岛：
        // 走与窗口 OCR 相同的历史与去重，避免同一条手机消息被 Toast 窗口再弹一次。
        internal static bool PublishExternal(NotifyItem item, bool dedupe)
        {
            if (item == null) return false;
            lock (_gate)
            {
                if (Environment.TickCount64 < _muteUntil)
                {
                    Log.I("通知静默期，暂不展示：" + item.Title);
                    return false;
                }
            }
            string norm = Norm((item.Title ?? "") + "|" + (item.Body ?? ""));
            long now = Environment.TickCount64;
            lock (_gate)
            {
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
            Log.I("接收手机互联通知：" + item.App + " / " + item.Title + " / " + item.Body);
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
            if (!string.IsNullOrWhiteSpace(t)) parts.Add(t);

            EnumChildText(hwnd, parts, 0);
            string joined = string.Join(" ", parts).Trim();
            // 子窗口/标题已给出可读文本就优先使用，OCR 仅在文本过少时兜底（避免 OCR 抖动产生重复）
            if (joined.Length >= 8) return joined;
            string ocr = OcrWindow(hwnd, rc);
            if (!string.IsNullOrWhiteSpace(ocr))
            {
                if (string.IsNullOrEmpty(joined)) return ocr;
                string a = ocr.Replace(" ", "");
                string b = joined.Replace(" ", "");
                if (a.Contains(b)) return ocr;
                return (joined + " " + ocr).Trim();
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

                    byte[] png;
                    Bitmap big = null;
                    try
                    {
                        Bitmap src = bmp;
                        if (w < 720 && h * 2 <= (int)Windows.Media.Ocr.OcrEngine.MaxImageDimension)
                        {
                            big = new Bitmap(w * 2, h * 2, PixelFormat.Format32bppArgb);
                            using (var bg = Graphics.FromImage(big))
                            {
                                bg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                                bg.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                                bg.DrawImage(bmp, 0, 0, w * 2, h * 2);
                            }
                            src = big;
                        }
                        using (var ms = new MemoryStream())
                        {
                            src.Save(ms, ImageFormat.Png);
                            png = ms.ToArray();
                        }
                    }
                    finally { if (big != null) big.Dispose(); }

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
                            return result == null ? "" : result.Text.Replace("\r", " ").Replace("\n", " ").Trim();
                        }
                        finally { (sb as IDisposable)?.Dispose(); }
                    }
                    finally { (ras as IDisposable)?.Dispose(); }
                }
            }
            catch (Exception ex)
            {
                Log.W("OCR 识别失败：" + ex.Message);
                return "";
            }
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
