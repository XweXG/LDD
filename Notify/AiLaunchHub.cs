// File: Notify/AiLaunchHub.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;

namespace LDD
{
    /// <summary>
    /// 监听当前前台窗口是不是 AI 软件，不读取聊天内容。
    /// 进入 AI 软件时让岛显示一张常驻的“正在使用”卡，离开前台时再收起；
    /// 不再依赖“切前台后只问候一次 + 10 分钟节流”，避免用户在用 AI 时看不到卡。
    /// </summary>
    internal static class AiLaunchHub
    {
        private static System.Threading.Timer _timer;
        private static readonly HashSet<string> _browsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "360se", "360chrome", "qqbrowser"
        };

        private static IntPtr _activeHwnd = IntPtr.Zero;
        private static string _activeApp = "";

        internal static void Start()
        {
            if (_timer != null) return;
            Mods.Register("ai-launch", "AI 问候");
            Mods.Set("ai-launch", MState.Ready);
            _timer = new System.Threading.Timer(Tick, null, 0, 700);
        }

        internal static void Stop()
        {
            var timer = _timer;
            _timer = null;
            try { timer?.Dispose(); } catch { }
        }

        private static void Tick(object state)
        {
            try
            {
                var hwnd = Nat.GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return;

                // 浏览器 / Electron 的前台窗口有时是子窗口，标题和进程都在顶层。
                var root = Nat.GetAncestor(hwnd, Nat.GA_ROOT);
                if (root != IntPtr.Zero) hwnd = root;

                uint pid;
                Nat.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0) return;
                string proc = "";
                try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { }
                if (string.IsNullOrEmpty(proc))
                {
                    LeaveActive("前台进程不可读");
                    return;
                }

                var title = new StringBuilder(512);
                try { Nat.GetWindowText(hwnd, title, title.Capacity); } catch { }
                string text = title.ToString();

                // 第一次采样不特殊跳过：如果 LDD 启动时用户正好停在 AI 软件里，
                // 也应该马上出现 AI 卡，而不是等到下一次切窗。

                if (string.Equals(proc, "LDD", StringComparison.OrdinalIgnoreCase))
                {
                    LeaveActive("前台切到岛");
                    return;
                }

                string app = Resolve(proc, text);
                if (string.IsNullOrEmpty(app))
                {
                    LeaveActive("前台切到非 AI");
                    return;
                }

                if (hwnd == _activeHwnd && string.Equals(app, _activeApp, StringComparison.OrdinalIgnoreCase))
                    return;

                _activeHwnd = hwnd;
                _activeApp = app;

                Bitmap icon = ExtractIcon(pid);
                Mods.Raise("ai", new AiItem
                {
                    App = app,
                    Icon = icon,
                    State = "idle",
                    Foreground = true
                });
                Log.I("AI 前台使用：" + app + " (" + proc + ")");
            }
            catch (Exception ex) { Log.E("AI 前台监听异常：" + ex.Message); }
        }

        private static void LeaveActive(string reason)
        {
            if (_activeHwnd == IntPtr.Zero) return;
            string app = _activeApp;
            _activeHwnd = IntPtr.Zero;
            _activeApp = "";
            if (string.IsNullOrEmpty(app)) return;
            Mods.Raise("ai", new AiItem { App = app, State = "idle", Leaving = true });
            Log.I("AI 前台离开：" + app + "（" + reason + "）");
        }

        private static Bitmap ExtractIcon(uint pid)
        {
            try
            {
                string exe = null;
                using (var p = Process.GetProcessById((int)pid))
                {
                    try { exe = p.MainModule?.FileName; } catch { }
                }
                if (!string.IsNullOrEmpty(exe) && System.IO.File.Exists(exe))
                {
                    using (var ico = Icon.ExtractAssociatedIcon(exe)) { return ico?.ToBitmap(); }
                }
            }
            catch { }
            return null;
        }

        // ui219：进程名改为“精确相等或边界前缀”，不再用 Contains 撞到无关进程（如 spark/poe/cherry 子串）。
        // 顺序保持：启境版在 DeepSeek 之前。
        private static readonly KeyValuePair<string, string[]>[] _procs = new[]
        {
            P("DeepSeek 启境版", "dsh", "deepseekharness"),
            P("DeepSeek", "deepseek"),
            P("ChatGPT", "chatgpt", "openai"),
            P("豆包", "doubao"),
            P("Kimi", "kimi", "moonshot"),
            P("通义千问", "qwen", "qianwen", "tongyi"),
            P("腾讯元宝", "yuanbao"),
            P("文心一言", "wenxin", "ernie", "yiyan"),
            P("讯飞星火", "xinghuo", "sparkdesk"),
            P("智谱清言", "zhipu", "chatglm", "qingyan"),
            P("扣子", "coze"),
            P("Claude", "claude", "anthropic"),
            P("Gemini", "gemini"),
            P("Grok", "grok"),
            P("Copilot", "copilot"),
            P("Perplexity", "perplexity"),
            P("Mistral", "mistral", "lechat"),
            P("Poe", "poe"),
            P("Monica", "monica"),
            P("Sider", "sider"),
            P("Cursor", "cursor"),
            P("Windsurf", "windsurf"),
            P("Cherry Studio", "cherrystudio", "cherry studio", "cherry"),
            P("Chatbox", "chatbox"),
            P("LM Studio", "lmstudio", "lm studio", "lms"),
            P("Ollama", "ollama")
        };

        // 浏览器/WebView/Electron 只能凭“标题确实像该 AI 产品页”识别。
        private static readonly KeyValuePair<string, string[]>[] _titleKeys = new[]
        {
            P("DeepSeek 启境版", "deepseek 启境", "dsh"),
            P("DeepSeek", "deepseek"),
            P("ChatGPT", "chatgpt", "openai"),
            P("豆包", "豆包", "doubao"),
            P("Kimi", "kimi", "moonshot"),
            P("通义千问", "通义", "千问", "qwen"),
            P("腾讯元宝", "元宝", "yuanbao"),
            P("文心一言", "文心", "yiyan"),
            P("讯飞星火", "星火", "讯飞星火"),
            P("智谱清言", "智谱", "清言", "chatglm"),
            P("扣子", "扣子", "coze"),
            P("Claude", "claude"),
            P("Gemini", "gemini"),
            P("Grok", "grok"),
            P("Copilot", "copilot"),
            P("Perplexity", "perplexity"),
            P("Mistral", "mistral", "le chat"),
            P("Poe", "poe"),
            P("Monica", "monica"),
            P("Sider", "sider"),
            P("Cursor", "cursor"),
            P("Windsurf", "windsurf"),
            P("Cherry Studio", "cherry studio"),
            P("Chatbox", "chatbox"),
            P("LM Studio", "lm studio"),
            P("Ollama", "ollama")
        };

        private static KeyValuePair<string, string[]> P(string app, params string[] keys)
        {
            return new KeyValuePair<string, string[]>(app, keys);
        }

        private static bool ProcIs(string proc, string key)
        {
            if (proc == key) return true;
            if (key.Length <= 3)
                return proc.StartsWith(key + "-", StringComparison.Ordinal) || proc.StartsWith(key + ".", StringComparison.Ordinal) || proc.StartsWith(key + "_", StringComparison.Ordinal);
            return proc.StartsWith(key, StringComparison.Ordinal);
        }

        private static readonly string[] _titleReject = { "如何", "怎么", "怎样", "为什么", "为何", "是什么", "什么意思", "教程", "使用", "技巧", "指南", "评价", "测评", "对比", "哪个", "排行", "下载", "破解", "安装", "百科", "知乎", "贴吧", "博客", "新闻", "资讯", "推荐", "登录", "入口", "官网", "csdn", "bilibili", "抖音", "小红书" };

        private static bool TitleLooksLike(string rawTitle, string key)
        {
            if (string.IsNullOrEmpty(rawTitle) || string.IsNullOrEmpty(key)) return false;
            string raw = rawTitle.ToLowerInvariant();
            string k = key.ToLowerInvariant();
            for (int i = 0; i < _titleReject.Length; i++)
                if (raw.IndexOf(_titleReject[i], StringComparison.Ordinal) >= 0) return false;
            string[] parts = raw.Split(new[] { " - ", " | ", " — ", " – ", " · ", " _ ", "｜" }, StringSplitOptions.RemoveEmptyEntries);
            int max = Math.Min(parts.Length, 3);
            for (int i = 0; i < max; i++)
            {
                string seg = parts[i].Trim();
                if (seg.Length == 0) continue;
                if (seg == k) return true;
                int idx = seg.IndexOf(k, StringComparison.Ordinal);
                if (idx < 0) continue;
                if (idx == 0)
                {
                    int rem = seg.Length - k.Length;
                    if (rem == 0) return true;
                    char next = seg[k.Length];
                    if (next == '.' || next == '·' || next == ':' || next == '：') return true;
                    if (rem <= 3) return true;
                    continue;
                }
                if (idx <= 8 && seg.Length - idx <= k.Length + 2) return true;
            }
            return false;
        }

        private static string Resolve(string proc, string title)
        {
            string p = (proc ?? "").ToLowerInvariant();
            string t = (title ?? "").Trim();
            if (p.Length == 0) return null;

            for (int i = 0; i < _procs.Length; i++)
            {
                string[] keys = _procs[i].Value;
                for (int k = 0; k < keys.Length; k++)
                    if (ProcIs(p, keys[k])) return _procs[i].Key;
            }

            // 浏览器里的 AI 标签页 / WebView、Electron 通用宿主：标题必须真的像该 AI 产品页，
            // “如何评价 ChatGPT - 知乎”这类文章页不再误判成正在使用 AI。
            bool host = _browsers.Contains(p) || p.Contains("webview") || p.Contains("electron") || p.Contains("applicationframehost");
            if (host && t.Length > 0)
            {
                string tl = t.ToLowerInvariant();
                for (int i = 0; i < _titleKeys.Length; i++)
                {
                    string[] keys = _titleKeys[i].Value;
                    for (int k = 0; k < keys.Length; k++)
                        if (TitleLooksLike(tl, keys[k])) return _titleKeys[i].Key;
                }
            }
            return null;
        }

        // ui180：外部插件进度通道（xgwork-ai / ai-work）用的图标加载。
        // 优先用发送方给的 iconPath；没给就按应用名找（XG Work 找 XGWorkShell.exe 的图标）。
        // 返回的位图由岛持有并在替换时释放，这里不缓存。
        internal static Bitmap LoadIcon(string app, string iconPath)
        {
            try
            {
                string path = (iconPath ?? "").Trim().Trim('"');
                if (path.Length > 0)
                {
                    Bitmap b = LoadIconFile(path);
                    if (b != null) return b;
                }
                string norm = NormalizeApp(app);
                if (norm.Equals("XG Work", StringComparison.OrdinalIgnoreCase))
                {
                    string exe = FindXgWorkExe();
                    if (exe.Length > 0) return IconFromFile(exe);
                    foreach (string p in XgWorkIconCandidates())
                    {
                        Bitmap b = LoadIconFile(p);
                        if (b != null) return b;
                    }
                }
                // ui183：导出探测支持的第三方软件，没带 iconPath 时按进程 exe 取图标。
                string[] procs = null;
                if (norm.Equals("CapCut", StringComparison.OrdinalIgnoreCase)) procs = new[] { "CapCut" };
                else if (norm == "剪映") procs = new[] { "JianyingPro", "CapCut" };
                else if (norm == "达芬奇") procs = new[] { "Resolve" };
                else if (norm.Equals("Photoshop", StringComparison.OrdinalIgnoreCase)) procs = new[] { "Photoshop" };
                if (procs != null)
                {
                    string exe = FindExeByProcess(procs);
                    if (exe.Length > 0) return IconFromFile(exe);
                }
            }
            catch { }
            return null;
        }

        private static string[] XgWorkIconCandidates()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return new[]
            {
                Path.Combine(local, "XGWork", "xgwork.ico"),
                Path.Combine(local, "XGWork", "XGWorkShell.exe"),
                Path.Combine(local, "Programs", "XGWork", "xgwork.ico"),
                Path.Combine(local, "Programs", "XGWork", "XGWorkShell.exe")
            };
        }

        private static string FindXgWorkExe()
        {
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    using (p)
                    {
                        string n = "";
                        try { n = p.ProcessName ?? ""; } catch { continue; }
                        string l = n.ToLowerInvariant();
                        if (!(l == "xgworkshell" || l == "xgwork" || l == "xgworkphone" || l.Contains("xgpluginshost"))) continue;
                        try
                        {
                            string exe = p.MainModule?.FileName;
                            if (!string.IsNullOrEmpty(exe) && File.Exists(exe)) return exe;
                        }
                        catch { }
                    }
                }
            }
            catch { }
            foreach (string c in XgWorkIconCandidates())
                if (File.Exists(c)) return c;
            return "";
        }

        private static string FindExeByProcess(string[] names)
        {
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    using (p)
                    {
                        string n = "";
                        try { n = p.ProcessName ?? ""; } catch { continue; }
                        bool hit = false;
                        for (int i = 0; i < names.Length; i++)
                            if (string.Equals(n, names[i], StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
                        if (!hit) continue;
                        try
                        {
                            string exe = p.MainModule?.FileName;
                            if (!string.IsNullOrEmpty(exe) && File.Exists(exe)) return exe;
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return "";
        }

        private static Bitmap IconFromFile(string exeOrIco)
        {
            try
            {
                if (exeOrIco.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                {
                    using (var ico = new Icon(exeOrIco)) return ico.ToBitmap();
                }
                using (var ico = Icon.ExtractAssociatedIcon(exeOrIco)) return ico?.ToBitmap();
            }
            catch { return null; }
        }

        private static Bitmap LoadIconFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                var fi = new FileInfo(path);
                if (fi.Length <= 0 || fi.Length > 16 * 1024 * 1024) return null;
                string ext = (fi.Extension ?? "").ToLowerInvariant();
                if (ext == ".exe" || ext == ".dll") return IconFromFile(path);
                if (ext == ".ico") return IconFromFile(path);
                if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".gif" || ext == ".webp")
                {
                    // 读到内存再拷一份，避免锁定文件；GDI+ 的 Bitmap(stream) 会引用流，必须用临时图脱钩。
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var tmp = new Bitmap(fs))
                        return new Bitmap(tmp);
                }
            }
            catch { }
            return null;
        }

        private static string NormalizeApp(string app)
        {
            if (string.IsNullOrWhiteSpace(app)) return "";
            string a = app.Trim();
            string l = a.ToLowerInvariant();
            if (l == "doubao" || l == "豆包") return "豆包";
            if (l == "deepseek" || l == "deepseek desktop") return "DeepSeek";
            if (l.Contains("启境") || l.Contains("harness") || l == "dsh") return "DeepSeek 启境版";
            if (l == "chatgpt" || l == "openai") return "ChatGPT";
            if (l == "kimi") return "Kimi";
            if (l == "claude") return "Claude";
            if (l == "gemini") return "Gemini";
            if (l == "grok") return "Grok";
            if (l == "mistral" || l == "le chat") return "Mistral";
            if (l == "poe") return "Poe";
            if (l == "monica") return "Monica";
            if (l == "sider") return "Sider";
            if (l == "windsurf") return "Windsurf";
            if (l == "qwen" || l == "通义" || l == "通义千问") return "通义千问";
            if (l == "yuanbao" || l == "元宝") return "腾讯元宝";
            if (l == "wenxin" || l == "文心" || l == "文心一言") return "文心一言";
            if (l == "spark" || l == "星火" || l == "讯飞星火") return "讯飞星火";
            if (l == "zhipu" || l == "智谱" || l == "智谱清言") return "智谱清言";
            if (l == "cherry" || l == "cherry studio") return "Cherry Studio";
            if (l == "xg work" || l == "xgwork" || l == "xg work ai" || l == "xgwork ai" || l == "xg ai" || l == "xgwork ai 插件") return "XG Work";
            // ui183：导出进度适配的第三方软件。
            if (l == "capcut") return "CapCut";
            if (l == "剪映" || l == "剪映专业版" || l == "jianying" || l == "jianyingpro") return "剪映";
            if (l == "达芬奇" || l == "davinci resolve" || l == "davinci" || l == "resolve") return "达芬奇";
            if (l == "photoshop" || l == "adobe photoshop" || l == "ps") return "Photoshop";
            return a;
        }

        /// <summary>供 IPC / DSH 插件主动触发；不依赖前台窗口。</summary>
        internal static void Trigger(string app)
        {
            app = NormalizeApp(app);
            if (string.IsNullOrEmpty(app)) return;
            Bitmap icon = null;
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    using (p)
                    {
                        string n = "";
                        try { n = p.ProcessName; } catch { continue; }
                        string resolved = Resolve(n, "");
                        if (string.IsNullOrEmpty(resolved)) continue;
                        if (!resolved.Equals(app, StringComparison.OrdinalIgnoreCase)) continue;
                        try
                        {
                            string exe = p.MainModule?.FileName;
                            if (string.IsNullOrEmpty(exe)) continue;
                            using (var ico = Icon.ExtractAssociatedIcon(exe)) icon = ico?.ToBitmap();
                        }
                        catch { }
                        break;
                    }
                }
            }
            catch { }
            Mods.Raise("ai", new AiItem { App = app, Icon = icon });
            Log.I("AI 主动问候：" + app);
        }
    }
}
