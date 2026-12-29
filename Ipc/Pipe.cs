// File: Ipc/Pipe.cs
// Namespace: LDD
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace LDD
{
    internal static class Pipe
    {
        public const string Name = "LDD.Island.v1";
        public const int TcpPort = 50988;
        private static volatile bool _run;
        private static Thread _thread;
        private static Thread _tcp;

        public static void Start()
        {
            try
            {
                _run = true;
                _thread = new Thread(Loop) { IsBackground = true, Name = "LDD-Pipe" };
                _thread.Start();
                _tcp = new Thread(TcpLoop) { IsBackground = true, Name = "LDD-Tcp" };
                _tcp.Start();
            }
            catch (Exception ex)
            {
                Mods.Set("ipc", MState.Faulted, ex.Message);
            }
        }

        // 本地回环 TCP 通道：命名管道在部分系统上首包阻塞，TCP 作为主通道更可靠
        private static void TcpLoop()
        {
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, TcpPort);
                listener.Start();
                while (_run)
                {
                    try
                    {
                        var cli = listener.AcceptTcpClient();
                        ThreadPool.QueueUserWorkItem(_ => TcpServe(cli));
                    }
                    catch (Exception ex)
                    {
                        if (_run) Log.W("TCP 监听异常：" + ex.Message);
                        Thread.Sleep(300);
                    }
                }
                listener.Stop();
            }
            catch (Exception ex)
            {
                Log.W("TCP 通道不可用：" + ex.Message);
            }
        }

        private static void TcpServe(TcpClient cli)
        {
            try
            {
                cli.NoDelay = true;
                using (cli)
                using (var ns = cli.GetStream())
                using (var reader = new StreamReader(ns, Encoding.UTF8))
                using (var writer = new StreamWriter(ns, Encoding.UTF8) { AutoFlush = true })
                {
                    ns.ReadTimeout = 5000;
                    string line = reader.ReadLine();
                    string resp = Handle((line ?? "").Trim());
                    writer.WriteLine(resp);
                    writer.Flush();
                }
            }
            catch (Exception ex)
            {
                Log.W("TCP 会话异常：" + ex.Message);
            }
        }

        private static void Loop()
        {
            Mods.Set("ipc", MState.Ready, @"tcp 127.0.0.1:" + TcpPort + @" / pipe \\.\pipe\" + Name);
            while (_run)
            {
                try
                {
                    using (var server = new NamedPipeServerStream(Name, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                    {
                        server.WaitForConnection();
                        Log.I("管道：客户端已连接");
                        using (var reader = new StreamReader(server, Encoding.UTF8))
                        using (var writer = new StreamWriter(server, Encoding.UTF8) { AutoFlush = true })
                        {
                            var task = reader.ReadLineAsync();
                            if (!task.Wait(2000))
                            {
                                Log.W("管道：首包超时，关闭本次连接");
                                continue;
                            }
                            string line = task.Result;
                            Log.I("管道：收到命令 " + (line ?? "(null)"));
                            string resp = Handle((line ?? "").Trim());
                            Log.I("管道：返回 " + resp);
                            writer.WriteLine(resp);
                            writer.Flush();
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (_run) Log.W("管道异常：" + ex.Message);
                    Thread.Sleep(300);
                }
            }
        }

        private static string Handle(string cmd)
        {
            try
            {
                var c = CFG.C;
                if (cmd == "get-ui")
                    return Ok(App.Island?.DebugUi() ?? "no-island");
                if (cmd == "reset-stats")
                {
                    App.Island?.ResetRenderStats();
                    return Ok("stats reset");
                }
                if (cmd.StartsWith("click-at ", StringComparison.OrdinalIgnoreCase))
                {
                    string[] cp = cmd.Substring(9).Trim().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                    int cx, cy;
                    if (cp.Length >= 2 && int.TryParse(cp[0], out cx) && int.TryParse(cp[1], out cy))
                    {
                        App.Island?.BeginInvoke(new Action(() => App.Island.DebugClick(cx, cy)));
                        return Ok("click-at " + cx + "," + cy);
                    }
                    return Err("click-at <x> <y>");
                }
                if (cmd == "collapse")
                {
                    // 自动化回归口：直接走用户点击面板后的同一条 Collapse 路径，
                    // 避免用鼠标消息在 layered 窗口上做不可靠的注入。
                    App.Island?.BeginInvoke(new Action(() => App.Island.UserCollapse()));
                    return Ok("collapse");
                }
                if (cmd.StartsWith("xgwork-ai", StringComparison.OrdinalIgnoreCase))
                {
                    // ui180：给 XG Work 的 AI 插件预留的专用进度通道。
                    // 协议：xgwork-ai <JSON>；应用名固定为 "XG Work"；xgwork-ai ping 只探活。
                    // 字段：state=working|done|error|idle、task、stepText、progress、stepIndex、stepTotal、
                    //       tasks[{name,step,progress,done}]、ttlMs、silent、iconPath。与 ai-work 共用同一张浮窗（Kind.Ai）。
                    string v = cmd.Substring("xgwork-ai".Length).Trim();
                    if (v.Length == 0) return Err("xgwork-ai payload empty");
                    if (string.Equals(v, "ping", StringComparison.OrdinalIgnoreCase))
                        return Ok("xgwork-ai ready v1 (port " + TcpPort + ", app XG Work)");
                    return HandleAiProgress(v, "XG Work", "xgwork-ai");
                }
                if (cmd.StartsWith("ai-work", StringComparison.OrdinalIgnoreCase))
                {
                    string v = cmd.Substring(7).Trim();
                    if (string.IsNullOrEmpty(v)) return Err("ai-work payload empty");
                    return HandleAiProgress(v, null, "ai-work");
                }
                if (cmd.StartsWith("xgwork-export", StringComparison.OrdinalIgnoreCase))
                {
                    // ui183：给 XG Work 的导出进度专用通道（导出视频 / 导出照片 / 导出音频）。
                    // 协议与 xgwork-ai 相同，额外支持 mode=export、media=视频|照片|音频、detail、etaSec。
                    string v = cmd.Substring("xgwork-export".Length).Trim();
                    if (v.Length == 0) return Err("xgwork-export payload empty");
                    if (string.Equals(v, "ping", StringComparison.OrdinalIgnoreCase))
                        return Ok("xgwork-export ready v1 (port " + TcpPort + ", app XG Work)");
                    return HandleAiProgress(v, "XG Work", "xgwork-export", "export");
                }
                if (cmd.StartsWith("export-work", StringComparison.OrdinalIgnoreCase))
                {
                    string v = cmd.Substring("export-work".Length).Trim();
                    if (string.IsNullOrEmpty(v)) return Err("export-work payload empty");
                    return HandleAiProgress(v, null, "export-work", "export");
                }
                if (cmd.Equals("export-state", StringComparison.OrdinalIgnoreCase))
                {
                    var island = App.Island;
                    if (island == null) return Ok("no island");
                    if (island.IsHandleCreated && island.InvokeRequired)
                        return (string)island.Invoke(new Func<string>(() => island.AiStateJson()));
                    return island.AiStateJson();
                }
                if (cmd.StartsWith("ai-watch", StringComparison.OrdinalIgnoreCase))
                {
                    // ui188：其它 AI 软件思考/执行步骤自动探测（DeepSeek、ChatGPT、豆包及全部主流 AI 软件）
                    //   ai-watch         → 状态与正在跟踪的 AI
                    //   ai-watch scan    → 立即扫描一轮并返回发现（不上报）
                    //   ai-watch on|off  → 开关
                    string v = cmd.Substring("ai-watch".Length).Trim().ToLowerInvariant();
                    if (v == "off") { AiWatch.Enabled = false; return Ok("ai-watch off"); }
                    if (v == "on") { AiWatch.Enabled = true; return Ok("ai-watch on"); }
                    if (v == "scan") return Ok(AiWatch.ScanOnceText());
                    return Ok(AiWatch.StatusText());
                }
                // ui196：全设备连接中心诊断/验收口
                if (cmd.Equals("device-state", StringComparison.OrdinalIgnoreCase))
                    return DeviceHub.StateJson();
                if (cmd.StartsWith("device-inventory", StringComparison.OrdinalIgnoreCase))
                    return Ok(DeviceHub.InventorySummary());
                if (cmd.StartsWith("device-scan", StringComparison.OrdinalIgnoreCase))
                    return Ok(DeviceHub.ScanNow());
                // ui199：虚拟注入设备通道（外部桥/脚本驱动；不依赖真实 PnP 信号）。
                //   device-inject {"id":"airpods","glyph":"tws","action":"connect","name":"AirPods Pro","battery":82}
                //   device-inject <glyph> <connect|disconnect|low> [名称...]
                //   device-virtual           → 当前虚拟注入表
                //   device-virtual-clear     → 清空全部虚拟设备（逐个产生 disconnect 事件）
                if (cmd.StartsWith("device-inject", StringComparison.OrdinalIgnoreCase))
                {
                    string v = cmd.Substring("device-inject".Length).Trim();
                    if (v.Length == 0) return Err("device-inject <json> | <glyph> <connect|disconnect|low> [name]");
                    return Ok(DeviceHub.InjectVirtual(v));
                }
                if (cmd.Equals("device-virtual", StringComparison.OrdinalIgnoreCase))
                    return DeviceHub.VirtualStateJson();
                if (cmd.Equals("device-virtual-clear", StringComparison.OrdinalIgnoreCase))
                    return Ok(DeviceHub.ClearVirtual());
                if (cmd.StartsWith("device-test-batch", StringComparison.OrdinalIgnoreCase))
                {
                    return Ok(DeviceHub.EmitTestBatch());
                }
                if (cmd.StartsWith("device-test", StringComparison.OrdinalIgnoreCase))
                {
                    // device-test <glyph> [connect|disconnect|low] [名称...]
                    string v = cmd.Substring("device-test".Length).Trim();
                    if (v.Length == 0) return Err("device-test <glyph> [connect|disconnect|low] [name]");
                    string[] parts = v.Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
                    string glyph = parts.Length > 0 ? parts[0] : "usb";
                    string action = "connect";
                    string name = null;
                    int idx = 1;
                    if (parts.Length > 1 && (parts[1].Equals("connect", StringComparison.OrdinalIgnoreCase) || parts[1].Equals("disconnect", StringComparison.OrdinalIgnoreCase) || parts[1].Equals("low", StringComparison.OrdinalIgnoreCase)))
                    {
                        action = parts[1].ToLowerInvariant(); idx = 2;
                    }
                    if (parts.Length > idx) name = parts[idx];
                    return Ok(DeviceHub.EmitTest(glyph, action, name, null));
                }
                if (cmd.Equals("device-ui", StringComparison.OrdinalIgnoreCase))
                {
                    var island = App.Island;
                    if (island == null) return Ok("no island");
                    if (island.IsHandleCreated && island.InvokeRequired)
                        return (string)island.Invoke(new Func<string>(() => island.DeviceStateJson()));
                    return island.DeviceStateJson();
                }
                if (cmd.Equals("device-hide", StringComparison.OrdinalIgnoreCase))
                {
                    App.Island?.BeginInvoke(new Action(() => App.Island.HideDeviceCard()));
                    return Ok("device-hide");
                }
                if (cmd.StartsWith("phone-state", StringComparison.OrdinalIgnoreCase))
                    return Ok(PhoneNotifyHub.StateText());
                if (cmd.StartsWith("phone-scan", StringComparison.OrdinalIgnoreCase))
                    return Ok(PhoneNotifyHub.ScanText());
                if (cmd.Equals("notify-state", StringComparison.OrdinalIgnoreCase))
                    return Ok(NotifyHub.CaptureStateText() + " | " + PhoneNotifyHub.StateText());
                if (cmd.StartsWith("notify-filter", StringComparison.OrdinalIgnoreCase))
                    return Ok(NotifyHub.EvaluateFilter(cmd.Substring("notify-filter".Length).Trim()));
                if (cmd.Equals("xbox-state", StringComparison.OrdinalIgnoreCase))
                    return Ok(XboxMode.StatusText());
                if (cmd.Equals("xbox-exit", StringComparison.OrdinalIgnoreCase))
                    return Ok(XboxMode.RequestExit());
                if (cmd.Equals("fps-state", StringComparison.OrdinalIgnoreCase))
                    return Ok(GameHub.FpsDiagText());
                if (cmd.StartsWith("export-watch", StringComparison.OrdinalIgnoreCase))
                {
                    // ui183：外部导出探测（剪映/CapCut、达芬奇、Photoshop）的诊断口：
                    // export-watch           → 探测模块状态（是否启用、正在跟踪什么）
                    // export-watch scan      → 立即扫描一次并返回发现
                    // export-watch on|off    → 开关探测模块
                    string v = cmd.Substring("export-watch".Length).Trim().ToLowerInvariant();
                    if (v == "off") { ExportWatch.Enabled = false; return Ok("export-watch off"); }
                    if (v == "on") { ExportWatch.Enabled = true; return Ok("export-watch on"); }
                    if (v == "scan") return Ok(ExportWatch.ScanOnceText());
                    return Ok(ExportWatch.StatusText());
                }
                if (cmd.Equals("ai-state", StringComparison.OrdinalIgnoreCase))
                {
                    // 调试/联调：返回岛当前持有的 AI 进度卡状态（JSON）。
                    var island = App.Island;
                    if (island == null) return Ok("no island");
                    if (island.IsHandleCreated && island.InvokeRequired)
                        return (string)island.Invoke(new Func<string>(() => island.AiStateJson()));
                    return island.AiStateJson();
                }
                // ---------- ui205：紧凑胶囊 / 免打扰 / 解压进度诊断 ----------
                if (cmd.Equals("compact-state", StringComparison.OrdinalIgnoreCase))
                {
                    var island = App.Island;
                    if (island == null) return Ok("no island");
                    if (island.IsHandleCreated && island.InvokeRequired)
                        return (string)island.Invoke(new Func<string>(() => island.CompactDebug()));
                    return island.CompactDebug();
                }
                if (cmd.Equals("dnd-state", StringComparison.OrdinalIgnoreCase))
                    return Ok(DndWatch.StatusText());
                if (cmd.StartsWith("compact-set", StringComparison.OrdinalIgnoreCase))
                {
                    var cp = cmd.Substring("compact-set".Length).Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (cp.Length < 2) return Err("compact-set only|dnd|notify|ai|media|device|extract|extract-capture <value>");
                    string key = cp[0].ToLowerInvariant();
                    int iv = 0; bool okv = int.TryParse(cp[1], out iv);
                    switch (key)
                    {
                        case "only": c.CompactOnly = iv != 0; break;
                        case "dnd": c.CompactFollowDnd = iv != 0; break;
                        case "notify": c.CompactNotifyMode = Math.Max(0, Math.Min(2, iv)); break;
                        case "ai": c.CompactAiMode = Math.Max(0, Math.Min(2, iv)); break;
                        case "media": c.CompactMediaMode = Math.Max(0, Math.Min(2, iv)); break;
                        case "device": c.CompactDeviceMode = Math.Max(0, Math.Min(2, iv)); break;
                        case "extract": c.CompactExtractMode = Math.Max(0, Math.Min(2, iv)); break;
                        case "extract-capture": c.ExtractCaptureOn = iv != 0; break;
                        default: return Err("unknown compact-set key " + key);
                    }
                    if (!okv && key != "only" && key != "dnd" && key != "extract-capture") return Err("compact-set value must be int");
                    CFG.RequestSave();
                    App.Island?.BeginInvoke(new Action(() => App.Island.OnCompactEnvironmentChanged("IPC compact-set " + key + "=" + cp[1])));
                    return Ok("compact-set " + key + "=" + cp[1]);
                }
                if (cmd.Equals("extract-state", StringComparison.OrdinalIgnoreCase))
                    return Ok(ExtractHub.StatusText());
                if (cmd.Equals("extract-scan", StringComparison.OrdinalIgnoreCase))
                    return Ok(ExtractHub.ScanOnceText());
                if (cmd.StartsWith("extract-test", StringComparison.OrdinalIgnoreCase))
                {
                    // 只用于 UI 渲染验证：注入一条明确标注为“模拟解压”的进度事件，不参与自动捕获。
                    string v = cmd.Substring("extract-test".Length).Trim();
                    var parts = v.Split(new[] { '|' }, StringSplitOptions.None);
                    string mode = parts.Length > 0 ? parts[0].Trim().ToLowerInvariant() : "";
                    string archive = parts.Length > 1 && parts[1].Trim().Length > 0 ? parts[1].Trim() : "demo.zip";
                    int pct = 50;
                    if (parts.Length > 2) int.TryParse(parts[2].Trim(), out pct);
                    bool done = mode == "done";
                    bool stop = mode == "stop";
                    var ex = new ExtractItem
                    {
                        Key = "sim|" + archive,
                        App = "模拟解压",
                        ExePath = "",
                        Pid = 0,
                        Archive = archive,
                        Detail = done ? "全部文件已解压完成" : (stop ? "窗口已关闭" : "正在解压 test.bin"),
                        Percent = done ? 100 : (pct < 0 ? -1 : Math.Max(0, Math.Min(100, pct))),
                        Working = !done && !stop,
                        Done = done,
                        EndNote = done ? "解压完成" : (stop ? "解压已停止" : "")
                    };
                    Mods.Raise("extract", ex);
                    return Ok("extract-test " + (mode.Length == 0 ? "working" : mode) + " " + ex.Percent + "% " + archive);
                }
                if (cmd.StartsWith("ai-open", StringComparison.OrdinalIgnoreCase))
                {
                    string v = cmd.Substring(7).Trim();
                    if (string.IsNullOrEmpty(v)) v = "DeepSeek";
                    AiLaunchHub.Trigger(v);
                    return Ok("ai=" + v);
                }
                if (cmd.StartsWith("set-mode", StringComparison.OrdinalIgnoreCase))
                {
                    string v = cmd.Substring(8).Trim().ToLowerInvariant();
                    if (v == "floating") c.Mode = IslandMode.Floating;
                    else if (v == "hidden") c.Mode = IslandMode.Hidden;
                    else if (v == "notch") c.Mode = IslandMode.Notch;
                    CFG.RequestSave();
                    App.Island?.BeginInvoke(new Action(() => App.Island.ApplyMode(false)));
                    return Ok("mode=" + c.Mode);
                }
                if (cmd.StartsWith("brutal", StringComparison.OrdinalIgnoreCase))
                {
                    string v = cmd.Substring(6).Trim().ToLowerInvariant();
                    if (v == "on" || v == "1")
                    {
                        App.Island?.BeginInvoke(new Action(() => App.Island.EnterBrutalMode(true)));
                        return Ok("brutal=starting");
                    }
                    if (v == "off" || v == "0")
                    {
                        App.Island?.BeginInvoke(new Action(() => App.Island.ExitBrutalMode()));
                        return Ok("brutal=stopping");
                    }
                    if (v == "scan")
                        return Ok("brutal=" + BrutalMode.Scan() + " active=" + BrutalMode.Active);
                    if (v.StartsWith("test"))
                    {
                        int pid = 0;
                        int.TryParse(v.Substring(4).Trim(), out pid);
                        if (pid <= 0) return Err("brutal test <pid>");
                        return Ok("brutal-test " + BrutalMode.TestOne(pid));
                    }
                    if (v == "peek")
                        return Ok("brutal=" + BrutalMode.Peek());
                    if (v == "uionly")
                    {
                        // 只演练界面：黑主题 + 隐藏 + 开场卡 + 顶端召出，不动进程
                        App.Island?.BeginInvoke(new Action(() => App.Island.EnterBrutalMode(true, false)));
                        return Ok("brutal=ui-only（未压制任何进程）");
                    }
                    return Ok("brutal active=" + BrutalMode.Active + " last=" + BrutalMode.LastSummary);
                }
                if (cmd.StartsWith("theme", StringComparison.OrdinalIgnoreCase))
                {
                    string v = cmd.Substring(5).Trim().ToLowerInvariant();
                    if (v == "black") c.Theme = IslandTheme.Black;
                    else if (v == "mica" || v == "cloud") c.Theme = IslandTheme.Mica;
                    else if (v == "gaussian" || v == "blur" || v == "glass") c.Theme = IslandTheme.Gaussian;
                    else if (v == "xgf" || v == "xgf-low" || v == "xgf low" || v == "low")
                    {
                        if (!ThemeSupport.HasXgFlow) return Err("XGF low unavailable: XG Flow not found");
                        c.Theme = IslandTheme.XgfLow;
                    }
                    else return Err("unknown theme " + v);
                    CFG.RequestSave();
                    App.Island?.BeginInvoke(new Action(() => App.Island.ApplyTheme()));
                    return Ok("theme=" + c.Theme);
                }
                if (cmd.Equals("portal-clear", StringComparison.OrdinalIgnoreCase))
                {
                    PortalHub.Clear();
                    App.Island?.BeginInvoke(new Action(() => App.Island.UserCollapse()));
                    return Ok("portal cleared");
                }
                if (cmd.StartsWith("spec-demo", StringComparison.OrdinalIgnoreCase))
                {
                    // 诊断用：灌 28 段合成频谱，验证柱宽/渐变/呼吸/峰值线，
                    // 不依赖本机是否有回环音频（默认端点接 HDMI 时没有音频流）。
                    var sd = cmd.Substring("spec-demo".Length).Trim();
                    float amp = 0.72f;
                    if (sd.Length > 0) float.TryParse(sd, out amp);
                    var arr = new float[AudioHub.SpectrumBands];
                    for (int i = 0; i < arr.Length; i++)
                    {
                        double env = 1.0 - i / (double)arr.Length * 0.55;
                        double wave = 0.55 + 0.45 * Math.Sin(i * 0.72 + Environment.TickCount64 / 220.0);
                        arr[i] = (float)Math.Max(0.04, Math.Min(1.0, amp * env * wave));
                    }
                    Mods.Raise("spectrum", arr);
                    return Ok("spectrum demo " + arr.Length + " amp=" + amp.ToString("0.00"));
                }
                if (cmd.StartsWith("portal-hover", StringComparison.OrdinalIgnoreCase))
                {
                    // 调试用：模拟文件悬在岛上（x y [count]），验证鼓包/投放槽/预览列。
                    var hp = cmd.Substring("portal-hover".Length).Trim()
                        .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    int px = 960, py = 20, cnt = 1;
                    if (hp.Length >= 2) { int.TryParse(hp[0], out px); int.TryParse(hp[1], out py); }
                    if (hp.Length >= 3) int.TryParse(hp[2], out cnt);
                    var hi = App.Island;
                    if (hi == null) return Err("no island");
                    hi.Invoke(new Action(() => hi.PortalHoverDemo(px, py, cnt)));
                    return Ok("portal hover " + px + "," + py + " n=" + cnt);
                }
                if (cmd.Equals("portal-drop", StringComparison.OrdinalIgnoreCase))
                {
                    App.Island?.Invoke(new Action(() => App.Island.PortalDropDemo()));
                    return Ok("portal drop");
                }
                if (cmd.Equals("portal-leave", StringComparison.OrdinalIgnoreCase))
                {
                    App.Island?.Invoke(new Action(() => App.Island.PortalHoverEnd()));
                    return Ok("portal leave");
                }
                if (cmd.StartsWith("soft-press", StringComparison.OrdinalIgnoreCase))
                {
                    // 诊断：按下后把指针移到 +dx,+dy，走真实的接管判定，
                    // 验证“按住即跟手”（4px 死区、起点不重置）。
                    var sp = cmd.Substring("soft-press".Length).Trim()
                        .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    int sdx = 0, sdy = 0;
                    bool rel = false;
                    if (sp.Length >= 2) { int.TryParse(sp[0], out sdx); int.TryParse(sp[1], out sdy); }
                    if (sp.Length >= 3) rel = sp[2].Equals("release", StringComparison.OrdinalIgnoreCase);
                    App.Island?.Invoke(new Action(() => App.Island.SoftPressDemo(sdx, sdy, rel)));
                    return Ok("soft press " + sdx + "," + sdy + (rel ? " release" : ""));
                }
                if (cmd.StartsWith("soft-drag", StringComparison.OrdinalIgnoreCase))
                {
                    // 诊断：走真实的“按住并拖到 +dx,+dy”链路，验证位移/
                    // Offset 单位换算；第二个参数 release 时立刻松手。
                    var sp = cmd.Substring("soft-drag".Length).Trim()
                        .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    int sdx = 0, sdy = 0;
                    bool rel = false;
                    if (sp.Length >= 2) { int.TryParse(sp[0], out sdx); int.TryParse(sp[1], out sdy); }
                    if (sp.Length >= 3) rel = sp[2].Equals("release", StringComparison.OrdinalIgnoreCase);
                    App.Island?.Invoke(new Action(() =>
                    {
                        App.Island.SoftDragDemo(sdx, sdy);
                        if (rel) App.Island.SoftDragDemoRelease();
                    }));
                    return Ok("soft drag " + sdx + "," + sdy + (rel ? " release" : ""));
                }
                if (cmd.StartsWith("soft-demo", StringComparison.OrdinalIgnoreCase))
                {
                    // 诊断用：灌一个拉伸量进去，拍“被捏住”的那一帧。
                    var sp = cmd.Substring("soft-demo".Length).Trim()
                        .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    int sdx = 0, sdy = 0;
                    if (sp.Length >= 2) { int.TryParse(sp[0], out sdx); int.TryParse(sp[1], out sdy); }
                    App.Island?.Invoke(new Action(() => App.Island.SoftDemo(sdx, sdy)));
                    return Ok("soft demo " + sdx + "," + sdy);
                }
                if (cmd.StartsWith("portal-add", StringComparison.OrdinalIgnoreCase))
                {
                    string v = cmd.Substring("portal-add".Length).Trim().Trim('"');
                    if (v.Length == 0) return Err("portal-add path empty");
                    var island = App.Island;
                    if (island == null) return Err("no island");
                    try
                    {
                        // 同步投递：BeginInvoke 在分层窗口的自绘消息循环里偶尔会排队不执行，
                        // 导致 IPC 收入“返回 ok 但列表没变”，这里改成 Invoke 保证落地。
                        island.Invoke(new Action(() => island.PortalAddNow(new[] { v })));
                    }
                    catch (Exception ex) { Log.W("portal-add 投递失败：" + ex.Message); return Err("portal-add " + ex.Message); }
                    return Ok("portal add " + Path.GetFileName(v));
                }
                if (cmd.StartsWith("trigger", StringComparison.OrdinalIgnoreCase))
                {
                    string v = cmd.Substring(7).Trim().ToLowerInvariant();
                    switch (v)
                    {
                        case "volume": Mods.Raise("volume", 42); break;
                        case "notify": Mods.Raise("notify", new NotifyItem { App = "IPC", Title = "外部触发", Body = "来自命名管道的一次演示通知", Hwnd = IntPtr.Zero }); break;
                        case "game":
                            Mods.Raise("game", new GameItem { Name = "演示游戏", Fps = 144, FpsReady = true });
                            // ui192：调试触发直接展开游戏卡，供刘海/浮岛排版回归抓图；不影响 FPS 刷新不弹卡的线上逻辑。
                            App.Island?.BeginInvoke(new Action(() => App.Island.Show(IslandForm.Kind.Game, 6000)));
                            break;
                        case "perf":
                            App.Island?.BeginInvoke(new Action(() => App.Island.Show(IslandForm.Kind.Perf, 6000)));
                            break;
                        case "media": Mods.Raise("media", new MediaItem { Title = "演示曲目", Artist = "IPC", Playing = true }); break;
                        case "media-paused": Mods.Raise("media", new MediaItem { Title = "演示曲目", Artist = "IPC", Playing = false }); break;
                        case "phone":
                            if (!PhoneNotifyHub.ReplayLatest()) return Err("no phone notification");
                            break;
                        case "phone-connect":
                            Mods.Raise("notify", new NotifyItem
                            {
                                App = "OPPO 互联",
                                Brand = "OPPO",
                                Phone = true,
                                PhoneConnect = true,
                                Title = "手机已连接",
                                Body = "跨屏协同已就绪，通知与文件可以继续同步。",
                                Key = "ipc:phone-connect",
                                Time = DateTime.Now
                            });
                            break;
                        case "phone-message":
                            Mods.Raise("notify", new NotifyItem
                            {
                                App = "vivo 互联",
                                Brand = "vivo",
                                Phone = true,
                                Title = "手机消息",
                                Body = "来自手机的测试通知，已同步到灵动岛。",
                                Key = "ipc:phone-message",
                                Time = DateTime.Now
                            });
                            break;
                        case "media-stop": Mods.Raise("media", new MediaItem { Title = "", Artist = "", Playing = false }); break;
                        case "launch": Mods.Raise("launch", new GameItem { Name = "演示游戏" }); break;
                        case "clean": RunCleanDemo(); break;
                        case "portal":
                        {
                            // 生成一个演示文件再走真实的“收入暂存”路径。
                            string demo = Path.Combine(Path.GetTempPath(), "LDD 传送门演示.txt");
                            if (!File.Exists(demo))
                                File.WriteAllText(demo,
                                    "这是 LDD 传送门的演示文件。\r\n拖到岛上暂存，再从卡片里拖出去就会复制到目标位置。\r\n");
                            var island = App.Island;
                            if (island == null) return Err("no island");
                            island.BeginInvoke(new Action(() => island.PortalAddNow(new[] { demo })));
                            break;
                        }
                        default: return Err("unknown trigger " + v);
                    }
                    return Ok("triggered " + v);
                }
                if (cmd.StartsWith("ocr-probe", StringComparison.OrdinalIgnoreCase))
                {
                    var txt = NotifyHub.OcrProbe(40, 40, 720, 220);
                    Log.I("OCR 探针结果：" + txt);
                    return Ok("ocr=" + txt.Replace("\"", "'"));
                }
                if (cmd.StartsWith("dump-bg", StringComparison.OrdinalIgnoreCase))
                {
                    string path = cmd.Substring("dump-bg".Length).Trim();
                    if (path.Length == 0) path = @"D:\LDD\build\backdrop_dump.png";
                    var island = App.Island;
                    if (island == null) return Ok("no island");
                    if (island.IsHandleCreated && island.InvokeRequired)
                        return Ok((string)island.Invoke(new Func<string>(() => island.DumpBackdrop(path))));
                    return Ok(island.DumpBackdrop(path));
                }
                if (cmd.StartsWith("dump-mat", StringComparison.OrdinalIgnoreCase))
                {
                    string path = cmd.Substring("dump-mat".Length).Trim();
                    if (path.Length == 0) path = @"D:\LDD\build\material_dump.png";
                    var island = App.Island;
                    if (island == null) return Ok("no island");
                    if (island.IsHandleCreated && island.InvokeRequired)
                        return Ok((string)island.Invoke(new Func<string>(() => island.DumpMaterial(path))));
                    return Ok(island.DumpMaterial(path));
                }
                if (cmd.Equals("refresh-bg", StringComparison.OrdinalIgnoreCase))
                {
                    var island = App.Island;
                    if (island == null) return Ok("no island");
                    if (island.IsHandleCreated && island.InvokeRequired)
                        return Ok((string)island.Invoke(new Func<string>(() => island.RefreshBackdropNow())));
                    return Ok(island.RefreshBackdropNow());
                }
                if (cmd.StartsWith("dump", StringComparison.OrdinalIgnoreCase))
                {
                    string path = cmd.Substring(4).Trim();
                    if (path.Length == 0) path = @"D:\LDD\build\surface_dump.png";
                    var island = App.Island;
                    if (island == null) return Ok("no island");
                    if (island.IsHandleCreated && island.InvokeRequired)
                    {
                        string sync = (string)island.Invoke(new Func<string>(() => island.DumpSurface(path)));
                        return Ok(sync);
                    }
                    return Ok(island.DumpSurface(path));
                }
                if (cmd.StartsWith("xgflow", StringComparison.OrdinalIgnoreCase))
                {
                    return XgFlowCompat.RunLinkCommand(cmd.Substring(6).Trim());
                }
                if (cmd.StartsWith("tap-seq", StringComparison.OrdinalIgnoreCase))
                {
                    // 诊断：按固定间隔模拟 n 次真实点击（走 FinishLeftRelease），回归快速连点打断。
                    var ta = cmd.Substring(7).Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    int tn = ta.Length > 0 ? int.Parse(ta[0]) : 4;
                    int tiv = ta.Length > 1 ? int.Parse(ta[1]) : 80;
                    var island = App.Island;
                    if (island == null) return Ok("no island");
                    if (island.IsHandleCreated && island.InvokeRequired)
                        return Ok((string)island.Invoke(new Func<string>(() => island.StartTapSeq(tn, tiv))));
                    return Ok(island.StartTapSeq(tn, tiv));
                }
                if (cmd.Equals("tap", StringComparison.OrdinalIgnoreCase))
                {
                    // 诊断：一次真实点击（松开路径）。
                    var island = App.Island;
                    if (island == null) return Ok("no island");
                    if (island.IsHandleCreated && island.InvokeRequired)
                        return Ok((string)island.Invoke(new Func<string>(() => { island.TapDemo(); return "tap"; })));
                    island.TapDemo();
                    return Ok("tap");
                }
                if (cmd.StartsWith("burst ", StringComparison.OrdinalIgnoreCase))
                {
                    var a = cmd.Substring(6).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    var island = App.Island;
                    if (island == null) return Ok("no island");
                    string dir = a.Length > 0 ? a[0] : @"F:\LDD\shots\burst";
                    int cnt = a.Length > 1 ? int.Parse(a[1]) : 60;
                    int iv = a.Length > 2 ? int.Parse(a[2]) : 30;
                    if (island.IsHandleCreated && island.InvokeRequired)
                        return Ok((string)island.Invoke(new Func<string>(() => island.StartBurst(dir, cnt, iv))));
                    return Ok(island.StartBurst(dir, cnt, iv));
                }
                if (cmd.Equals("media-card", StringComparison.OrdinalIgnoreCase))
                {
                    // 调试探针：把当前媒体会话直接摊成主卡（不依赖自动展开的 5 秒寿命）
                    App.Island?.BeginInvoke(new Action(() => App.Island.Show(IslandForm.Kind.Media, 120000)));
                    return Ok("media card opened");
                }
                if (cmd.Equals("media-info", StringComparison.OrdinalIgnoreCase))
                {
                    var island = App.Island;
                    if (island == null) return Ok("no island");
                    return Ok(island.IsHandleCreated && island.InvokeRequired
                        ? (string)island.Invoke(new Func<string>(() => island.MediaDebug()))
                        : island.MediaDebug());
                }
                if (cmd.Equals("get-state", StringComparison.OrdinalIgnoreCase))
                {
                    var st = new
                    {
                        mode = c.Mode.ToString(),
                        theme = c.Theme.ToString(),
                        themeName = ThemePalette.Name(c.Theme),
                        windowsBuild = ThemeSupport.WindowsBuild,
                        windows11 = ThemeSupport.IsWindows11,
                        nativeMica = ThemeSupport.NativeMicaCapable,
                        xgfAvailable = ThemeSupport.HasXgFlow,
                        xgfDetail = ThemeSupport.XgFlowDetail,
                        xgfLink = XgFlowCompat.DetailStatus(),
                        xgfNative = XgFlowCompat.IsNativeActive(),
                        xgfMaterial = XgFlowCompat.NativeMaterialPath,
                        xgfRunning = XgFlowCompat.Link.Running,
                        xgfExcluded = XgFlowCompat.Link.Excluded,
                        xgfSkin = XgFlowCompat.Link.SkinPreset,
                        xgfRgb = XgFlowCompat.Link.SkinColor.IsEmpty ? "" :
                            (XgFlowCompat.Link.SkinColor.R + "," + XgFlowCompat.Link.SkinColor.G + "," + XgFlowCompat.Link.SkinColor.B),
                        width = c.Width,
                        height = c.Height,
                        offsetX = c.OffsetX,
                        offsetY = c.OffsetY,
                        notchHeight = c.NotchHeight,
                        admin = App.IsAdmin,
                        modules = Mods.All,
                        perf = PerfHub.Last,
                        pipe = Name
                    };
                    return JsonSerializer.Serialize(st);
                }
                if (cmd.Equals("settings", StringComparison.OrdinalIgnoreCase))
                {
                    App.Island?.BeginInvoke(new Action(UI.OpenSettings));
                    return Ok("settings opened");
                }
                if (cmd.StartsWith("settings-page", StringComparison.OrdinalIgnoreCase))
                {
                    string v = cmd.Substring("settings-page".Length).Trim();
                    if (!int.TryParse(v, out int pg)) return Err("settings-page <index>");
                    App.Island?.BeginInvoke(new Action(() => UI.GoSettingsPage(pg)));
                    return Ok("settings-page " + pg);
                }
                if (cmd.Equals("debug", StringComparison.OrdinalIgnoreCase))
                {
                    App.Island?.BeginInvoke(new Action(UI.OpenDebug));
                    return Ok("debug opened");
                }
                if (cmd.Equals("hide", StringComparison.OrdinalIgnoreCase))
                {
                    App.Island?.BeginInvoke(new Action(() => App.Island.HideIsland()));
                    return Ok("hidden");
                }
                if (cmd.Equals("show", StringComparison.OrdinalIgnoreCase))
                {
                    App.Island?.BeginInvoke(new Action(() => App.Island.Reveal()));
                    return Ok("shown");
                }
                if (cmd.Equals("restart", StringComparison.OrdinalIgnoreCase))
                {
                    App.Island?.BeginInvoke(new Action(() => App.Restart()));
                    return Ok("restarting");
                }
                if (cmd.Equals("relaunch-admin", StringComparison.OrdinalIgnoreCase))
                {
                    System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { App.RelaunchAsAdmin(); } catch { } });
                    return Ok("relaunching admin");
                }
                if (cmd.Equals("clean", StringComparison.OrdinalIgnoreCase))
                {
                    RunCleanDemo();
                    return Ok("clean demo started");
                }
                if (cmd.StartsWith("fps", StringComparison.OrdinalIgnoreCase))
                {
                    uint pid = 0;
                    var fg = Nat.GetForegroundWindow();
                    Nat.GetWindowThreadProcessId(fg, out pid);
                    string extra = cmd.Substring(3).Trim();
                    if (extra.Length > 0 && int.TryParse(extra, out int p2)) pid = (uint)p2;
                    int fps = GameHub.ProbeFps((int)pid);
                    return Ok("pid=" + pid + " fps=" + fps + " " + GameHub.PmStatus());
                }
                if (cmd.Equals("history", StringComparison.OrdinalIgnoreCase))
                {
                    var h = NotifyHub.History;
                    var sb = new StringBuilder("[");
                    for (int i = 0; i < h.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append(JsonSerializer.Serialize(new { time = h[i].Time.ToString("HH:mm:ss"), app = h[i].App, title = h[i].Title, body = h[i].Body }));
                    }
                    sb.Append(']');
                    return sb.ToString();
                }
                if (cmd.Equals("jump", StringComparison.OrdinalIgnoreCase))
                {
                    if (NotifyHub.History.Count == 0) return Err("history empty");
                    NotifyHub.Jump(NotifyHub.History[0]);
                    return Ok("jumped " + NotifyHub.History[0].App);
                }
                if (cmd.Equals("quit", StringComparison.OrdinalIgnoreCase))
                {
                    App.Island?.BeginInvoke(new Action(App.Quit));
                    return Ok("bye");
                }
                return Err("unknown command");
            }
            catch (Exception ex)
            {
                Log.W("IPC 命令失败（" + cmd + "）：" + ex);
                return Err(ex.Message);
            }
        }

        // ai-work / xgwork-ai / xgwork-export / export-work 共用入口：解析 AiItem JSON，归一化状态并派发给岛。
        private static string HandleAiProgress(string v, string forcedApp, string label, string forcedMode = null)
        {
            try
            {
                var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, IncludeFields = true };
                var ai = JsonSerializer.Deserialize<AiItem>(v, opts);
                if (ai == null) return Err(label + " payload invalid");
                if (!string.IsNullOrWhiteSpace(forcedApp)) ai.App = forcedApp;
                if (string.IsNullOrWhiteSpace(ai.App)) ai.App = "AI";
                if (!string.IsNullOrWhiteSpace(forcedMode)) ai.Mode = forcedMode;
                ai.Mode = (ai.Mode ?? "").Trim().ToLowerInvariant();
                if (ai.Mode != "export" && ai.Mode != "live") ai.Mode = "";
                ai.Media = (ai.Media ?? "").Trim();
                if (ai.Media.Length > 12) ai.Media = ai.Media.Substring(0, 12);
                ai.Detail = (ai.Detail ?? "").Trim();
                if (ai.Detail.Length > 120) ai.Detail = ai.Detail.Substring(0, 120);
                if (ai.EtaSec < -1) ai.EtaSec = -1;
                if (ai.EtaSec > 86400) ai.EtaSec = 86400;
                ai.State = NormalizeAiState(ai.State);
                if (ai.Tasks == null) ai.Tasks = new System.Collections.Generic.List<AiTaskItem>();
                if (ai.TtlMs < 0) ai.TtlMs = 0;
                if (ai.TtlMs > 120000) ai.TtlMs = 120000;
                if (ai.Progress < -1) ai.Progress = -1;
                if (ai.Progress > 100) ai.Progress = 100;
                Mods.Raise("ai", ai);
                return Ok(label + " " + ai.State + " " + ai.App);
            }
            catch (Exception ex)
            {
                return Err(label + " json " + ex.Message);
            }
        }

        private static string NormalizeAiState(string state)
        {
            string s = (state ?? "").Trim().ToLowerInvariant();
            if (s == "working" || s == "busy" || s == "running") return "working";
            if (s == "done" || s == "complete" || s == "completed" || s == "finish" || s == "finished") return "done";
            if (s == "error" || s == "failed" || s == "fail" || s == "cancel" || s == "cancelled" || s == "canceled" || s == "stopped") return "error";
            return "idle";
        }

        private static void RunCleanDemo()
        {
            Mods.Raise("launch", new GameItem { Name = "演示游戏" });
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    System.Threading.Thread.Sleep(1100);
                    Mods.Raise("clean-start", new CleanStat { Note = "正在扫描后台进程", Done = false });
                    var st = MemClean.Run();
                    Mods.Raise("clean-done", st);
                }
                catch (Exception ex) { Log.W("演示清理失败：" + ex.Message); }
            });
        }

        private static string Ok(string msg) => "{\"ok\":true,\"msg\":\"" + msg.Replace("\"", "'") + "\"}";
        private static string Err(string msg) => "{\"ok\":false,\"error\":\"" + msg.Replace("\"", "'") + "\"}";

        public static void Stop() { _run = false; }

        // 供本进程其它模块/第二实例使用：一次性发送命令并尽力读取返回
        public static string SendOnce(string cmd, int timeoutMs = 1500)
        {
            try
            {
                using (var c = new System.Net.Sockets.TcpClient())
                {
                    var ar = c.BeginConnect("127.0.0.1", TcpPort, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return null;
                    c.EndConnect(ar);
                    using (var ns = c.GetStream())
                    using (var w = new StreamWriter(ns, Encoding.UTF8) { AutoFlush = true })
                    using (var r = new StreamReader(ns, Encoding.UTF8))
                    {
                        w.WriteLine(cmd);
                        ns.ReadTimeout = timeoutMs;
                        return r.ReadLine();
                    }
                }
            }
            catch { return null; }
        }
    }
}
