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

        private static string Resolve(string proc, string title)
        {
            string p = (proc ?? "").ToLowerInvariant();
            string t = (title ?? "").ToLowerInvariant();

            if (p.Contains("doubao") || p.Contains("豆包")) return "豆包";
            if (p.Contains("deepseek") || p.Contains("dsh"))
            {
                if (p.Contains("dsh") || p.Contains("harness") || p.Contains("启境")) return "DeepSeek 启境版";
                return "DeepSeek";
            }
            if (p.Contains("chatgpt") || p.Contains("openai")) return "ChatGPT";
            if (p.Contains("kimi") || p.Contains("moonshot")) return "Kimi";
            if (p.Contains("claude") || p.Contains("anthropic")) return "Claude";
            if (p.Contains("gemini")) return "Gemini";
            if (p.Contains("copilot")) return "Copilot";
            if (p.Contains("perplexity")) return "Perplexity";
            if (p.Contains("grok")) return "Grok";
            if (p.Contains("mistral") || p.Contains("lechat") || p.Contains("le chat")) return "Mistral";
            if (p.Contains("poe")) return "Poe";
            if (p.Contains("monica")) return "Monica";
            if (p.Contains("sider")) return "Sider";
            if (p.Contains("windsurf")) return "Windsurf";
            if (p.Contains("qwen") || p.Contains("qianwen") || p.Contains("tongyi")) return "通义千问";
            if (p.Contains("yuanbao")) return "腾讯元宝";
            if (p.Contains("wenxin") || p.Contains("ernie")) return "文心一言";
            if (p.Contains("spark") || p.Contains("xinghuo")) return "讯飞星火";
            if (p.Contains("zhipu") || p.Contains("chatglm")) return "智谱清言";
            if (p.Contains("coze")) return "扣子";
            if (p.Contains("cherry")) return "Cherry Studio";
            if (p.Contains("chatbox")) return "Chatbox";
            if (p.Contains("lmstudio") || p.Contains("lm studio")) return "LM Studio";
            if (p.Contains("ollama")) return "Ollama";
            if (p.Contains("cursor")) return "Cursor";

            // 浏览器里的 AI 标签页：只有标题明确命中才问候，避免每个网页都弹。
            if (_browsers.Contains(p) && !string.IsNullOrEmpty(t))
            {
                string byTitle = ResolveTitle(t);
                if (!string.IsNullOrEmpty(byTitle)) return byTitle;
            }

            // WebView / Electron 壳的进程名往往不是 AI 本身，但标题会带上 AI 名字。
            // 只对这类通用宿主放宽标题识别，避免把普通编辑器的文档标题误判为 AI。
            if ((p.Contains("webview") || p.Contains("electron") || p.Contains("applicationframehost"))
                && !string.IsNullOrEmpty(t))
            {
                string byTitle = ResolveTitle(t);
                if (!string.IsNullOrEmpty(byTitle)) return byTitle;
            }
            return null;
        }

        private static string ResolveTitle(string t)
        {
            if (string.IsNullOrEmpty(t)) return null;
            if (t.Contains("deepseek")) return "DeepSeek";
            if (t.Contains("chatgpt") || t.Contains("openai")) return "ChatGPT";
            if (t.Contains("豆包") || t.Contains("doubao")) return "豆包";
            if (t.Contains("kimi") || t.Contains("moonshot")) return "Kimi";
            if (t.Contains("claude")) return "Claude";
            if (t.Contains("gemini")) return "Gemini";
            if (t.Contains("grok")) return "Grok";
            if (t.Contains("mistral")) return "Mistral";
            if (t.Contains("poe")) return "Poe";
            if (t.Contains("monica")) return "Monica";
            if (t.Contains("通义") || t.Contains("千问")) return "通义千问";
            if (t.Contains("元宝")) return "腾讯元宝";
            if (t.Contains("文心")) return "文心一言";
            if (t.Contains("星火")) return "讯飞星火";
            if (t.Contains("智谱") || t.Contains("清言")) return "智谱清言";
            if (t.Contains("扣子") || t.Contains("coze")) return "扣子";
            if (t.Contains("cherry studio")) return "Cherry Studio";
            if (t.Contains("chatbox")) return "Chatbox";
            if (t.Contains("lm studio")) return "LM Studio";
            if (t.Contains("ollama")) return "Ollama";
            if (t.Contains("cursor")) return "Cursor";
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
