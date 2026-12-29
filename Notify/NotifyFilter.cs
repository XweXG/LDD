// Notify/NotifyFilter.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Text;

namespace LDD
{
    /// <summary>
    /// 通知来源归一化与防误识别过滤。窗口 OCR 与 Windows 通知中心 Toast 共用同一套
    /// 规则，保证同一条消息在两路都出现时口径一致；所有改错的误报样本都沉淀在这里，
    /// 不散落在两个 Hub 里。
    /// </summary>
    internal static class NotifyFilter
    {
        private static readonly string[] ChatNoiseTokens =
        {
            "按住说话", "语音通话", "视频通话", "发送消息", "聊天记录", "聊天信息",
            "输入框", "表情", "截图", "文件传输", "通讯录", "收藏", "朋友圈", "小程序"
        };

        private static readonly string[] AiNoiseTokens =
        {
            "深度思考", "停止生成", "重新生成", "正在搜索网页", "正在搜索", "复制", "朗读",
            "继续生成", "清空对话", "新建对话", "历史记录"
        };

        private static readonly string[] SystemNoiseFragments =
        {
            "打开通知设置", "管理通知", "通知和操作", "清空所有通知", "请勿打扰", "专注助手",
            "任务视图", "运行中的应用程序", "系统托盘溢出窗口", "DesktopWindowXamlSource",
            "ShellView", "Non Client Input Sink", "命名空间树状", "详细信息窗格", "导航窗格",
            "Microsoft Clipchamp", "Input Capture Window", "Output Painter", "DX Child Window"
        };

        internal static string CleanLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            bool lastSpace = false;
            foreach (char ch0 in s)
            {
                char ch = ch0;
                if (ch == '\r' || ch == '\n' || ch == '\t' || ch == '\u3000' || ch == ' ')
                {
                    if (!lastSpace) sb.Append(' ');
                    lastSpace = true;
                }
                else if (ch >= 0x200B && ch <= 0x200F) continue;
                else if (ch < 0x20) continue;
                else
                {
                    sb.Append(ch);
                    lastSpace = false;
                }
            }
            return sb.ToString().Trim();
        }

        /// <summary>OCR 会把中文逐字拆开：只收紧“汉字 空格 汉字”，保留英文/数字间空格。</summary>
        internal static string Tighten(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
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

        internal static bool IsCjk(char c) => c >= 0x4E00 && c <= 0x9FFF;

        internal static string NormKey(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        internal static uint Fnv(string s)
        {
            uint h = 2166136261u;
            unchecked
            {
                foreach (char c in s ?? "")
                {
                    h ^= c;
                    h *= 16777619u;
                }
            }
            return h;
        }

        internal static string Compact(string s, int max)
        {
            string x = CleanLine(s);
            if (max > 0 && x.Length > max) x = x.Substring(0, max).TrimEnd();
            return x;
        }

        /// <summary>
        /// 把来源 DisplayName/AUMID 映射成界面上的 App 名；返回 null 表示不是我们支持的通知来源。
        /// 只接受明确白名单，不认识的应用宁可不进岛，也不把主窗口 OCR 当消息。
        /// </summary>
        internal static string DesktopAppName(string displayName, string aumid)
        {
            string dn = (displayName ?? "").Trim();
            string id = (aumid ?? "").Trim();
            string s = (dn + "|" + id).ToLowerInvariant();
            if (s.Length <= 1) return null;

            // 企业微信必须先于微信判断，否则会被吞成“微信”。
            if (s.Contains("wxwork") || s.Contains("wecom") || dn.Contains("企业微信")) return "企业微信";
            if (s.Contains("weixin") || s.Contains("wechat") || dn.Contains("微信")) return "微信";

            // QQ 音乐 / 浏览器 / 拼音不是 QQ 消息，先排掉再做 QQ 匹配。
            if (s.Contains("qqmusic") || s.Contains("qq音乐") || s.Contains("qqbrowser") || s.Contains("qq浏览器")
                || s.Contains("qqpinyin") || s.Contains("qq输入法") || s.Contains("qqgame") || s.Contains("qq游戏")) return null;
            if (dn == "QQ" || dn == "TIM" || dn == "腾讯QQ" || s.Contains("tencent.qq")
                || s.Contains("tencent.tim") || s.Contains("qqnt") || s.Contains("qq.exe") || s.Contains("|qq_"))
            {
                if (s.Contains("tim") || dn == "TIM") return "TIM";
                return "QQ";
            }

            if (s.Contains("dingtalk") || dn.Contains("钉钉")) return "钉钉";
            if (s.Contains("feishu") || s.Contains("lark") || dn.Contains("飞书")) return "飞书";
            if (s.Contains("telegram")) return "Telegram";
            if (s.Contains("discord")) return "Discord";
            if (s.Contains("xiaohongshu") || s.Contains("xhs") || dn.Contains("小红书")) return "小红书";
            if (s.Contains("baidunetdisk") || dn.Contains("百度网盘")) return "百度网盘";

            if (s.Contains("doubao") || dn.Contains("豆包")) return "豆包";
            if (s.Contains("deepseek") || dn.Contains("深度求索")) return "DeepSeek";
            if (s.Contains("kimi") || s.Contains("moonshot")) return "Kimi";
            if (s.Contains("chatgpt") || s.Contains("openai")) return "ChatGPT";
            if (s.Contains("claude") || s.Contains("anthropic")) return "Claude";

            if (s.Contains("msedge") || s.Contains("microsoft edge") || dn == "Edge") return "Edge";
            if (s.Contains("chrome") || dn.Contains("谷歌浏览器")) return "Chrome";
            if (s.Contains("firefox")) return "Firefox";

            // 系统通知：细分类别，保留原始标题/正文；找不到细类时统一归“系统”。
            if (s.Contains("windows.defender") || s.Contains("windows.security") || s.Contains("microsoft defender")
                || dn.Contains("windows 安全") || dn.Contains("Windows 安全") || dn.Contains("安全中心")) return "Windows 安全";
            if (s.Contains("windowsupdate") || s.Contains("windows update") || dn.Contains("Windows 更新") || dn.Contains("windows 更新")) return "Windows 更新";
            if (s.Contains("windowsstore") || s.Contains("microsoft store") || dn.Contains("Microsoft Store")) return "Microsoft Store";
            if (s.Contains("windowscommunicationsapps") || dn == "邮件" || dn == "Mail") return "邮件";
            if (s.Contains("screensketch") || dn.Contains("截图工具")) return "截图工具";
            if (s.Contains("immersivecontrolpanel") || s.Contains("windows.settings") || dn == "设置" || dn == "Settings") return "设置";
            if (s.Contains("windows.network") || s.Contains("networkux") || dn == "网络" || dn == "Network") return "网络";
            if (s.Contains("windows.devices") || s.Contains("bluetooth") || dn.Contains("蓝牙") || dn == "Bluetooth") return "蓝牙";
            if (s.Contains("windows.storage") || s.Contains("storage") || dn.Contains("存储") || dn.Contains("安全删除")) return "存储";
            if (s.Contains("gamingapp") || s.Contains("windows.xbox") || s.Contains("xbox") || dn == "Xbox") return "Xbox";
            if (s.Contains("explorer") || s.Contains("shellexperiencehost") || s.Contains("startmenuexperiencehost")
                || s.Contains("applicationframehost") || s.Contains("lockapp") || s.Contains("shell32")
                || s.Contains("windows.ui.shell") || s.Contains("com.squirrel") || s.Contains("systemsettings")) return "系统";
            if (dn.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) || s.Contains("microsoft.windows.")) return "系统";

            return null;
        }

        /// <summary>把通知正文整理成标题+正文：有标题用标题；只有一段多行文本时首行作标题。</summary>
        internal static void SplitMessage(string app, string rawTitle, string rawBody, out string title, out string body)
        {
            string t = CleanLine(rawTitle);
            string b = CleanMultiline(rawBody);
            string appNorm = NormKey(app);

            var lines = new List<string>();
            if (b.Length > 0)
            {
                foreach (string line in b.Split('\n'))
                {
                    string x = Tighten(CleanLine(line));
                    if (x.Length > 0) lines.Add(x);
                }
            }

            // 标题本身只是 App 名/泛称时，不当标题；从正文第一行提炼发送者/分组。
            bool genericTitle = t.Length == 0 || IsGenericTitle(t) || NormKey(t) == appNorm;
            if (!genericTitle)
            {
                title = Compact(t, 40);
                body = Compact(string.Join(" ", lines.ToArray()), 220);
                return;
            }

            if (lines.Count >= 2 && lines[0].Length <= 30)
            {
                title = Compact(lines[0], 40);
                body = Compact(string.Join(" ", lines.GetRange(1, lines.Count - 1).ToArray()), 220);
                return;
            }

            title = app == "系统" ? "系统通知" : "新消息";
            body = Compact(string.Join(" ", lines.ToArray()), 220);
            if (body.Length == 0 && !genericTitle) body = "";
            if (body.Length > 0 && NormKey(body) == NormKey(title)) body = "";
        }

        private static string CleanMultiline(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var lines = s.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var outLines = new List<string>();
            foreach (string raw in lines)
            {
                string x = CleanLine(raw);
                if (x.Length > 0) outLines.Add(x);
            }
            return string.Join("\n", outLines.ToArray());
        }

        private static bool IsGenericTitle(string s)
        {
            string n = NormKey(s);
            return n == "通知" || n == "新通知" || n == "新消息" || n == "消息" || n == "notification"
                || n == "new notification" || n == "windows通知" || n == "系统通知";
        }

        /// <summary>返回 null 代表可以进岛；否则返回简短拒绝原因（用于日志/诊断）。</summary>
        internal static string NoiseReason(string app, string title, string body)
        {
            string t = CleanLine(title);
            string b = CleanLine(body);
            string all = (t + " " + b).Trim();
            string low = all.ToLowerInvariant();
            string appLow = (app ?? "").ToLowerInvariant();

            if (appLow == "ldd" || appLow == "xdd" || low.Contains("暴力模式已接管")) return "LDD自身通知";
            if (all.Length < 2) return "内容过短";
            if (all.Length > 600) return "内容过长";
            if (string.IsNullOrEmpty(NormKey(all))) return "无有效字符";

            // Edge 的“还原页面 / Microsoft Edge 意外关闭”是系统恢复提示，不属于即时消息，
            // 旧日志里被窗口 OCR 每分钟反复抓进岛。原生 Toast 与窗口路径都在这里一刀切掉。
            if ((t.Contains("还原页面") || low.Contains("restore pages") || low.Contains("restore page"))
                && (low.Contains("edge") || low.Contains("意外关闭") || low.Contains("closed unexpectedly")
                    || low.Contains("restore") || appLow.Contains("edge")))
                return "Edge恢复页面噪声";
            if (low.Contains("microsoft edge 意外关闭") || low.Contains("microsoft edge closed unexpectedly"))
                return "Edge崩溃恢复噪声";
            if (t.Contains("还原页面") && (appLow.Contains("edge") || appLow.Contains("chrome") || appLow.Contains("firefox")))
                return "浏览器恢复页面噪声";

            foreach (string x in SystemNoiseFragments)
                if (all.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0) return "系统壳界面噪声";

            if (low.Contains("拖拽预览") || low.Contains("drag") && t == "Drag") return "拖拽预览";
            if (t == "运行中的应用程序" || t == "任务视图" || t == "主机弹出窗口") return "系统壳标题";
            if (t == "新通知" && (b.Length == 0 || b == "你有一条新通知" || b == "查看所有通知")) return "空泛通知";
            if (t == "通知中心" || t == "操作中心") return "通知中心界面";
            if (NormKey(title) == "0" && b.Length == 0) return "无效标题";

            // 长段 UI 文案：聊天主窗口 / AI 主界面被 OCR 出来后，动作按钮词会成片出现。
            int chatHits = 0;
            foreach (string x in ChatNoiseTokens) if (all.Contains(x)) chatHits++;
            if (chatHits >= 3) return "聊天主界面文字";
            int aiHits = 0;
            foreach (string x in AiNoiseTokens) if (all.Contains(x)) aiHits++;
            if (aiHits >= 2) return "AI主界面文字";

            // 只有按钮词/标点的碎片不能当通知。
            int meaningful = 0;
            foreach (char c in all)
                if (IsCjk(c) || char.IsLetterOrDigit(c)) meaningful++;
            if (meaningful < 2) return "无有效文字";

            return null;
        }
    }
}