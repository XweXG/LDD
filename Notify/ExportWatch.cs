// File: Notify/ExportWatch.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace LDD
{
    /// <summary>
    /// ui183：第三方创作软件「导出 / 渲染」进度自动探测，结果以导出模式的 AiItem 送入灵动岛。
    ///
    /// 三条探测通道：
    ///  1) UIA 通用探测（剪映 / CapCut / Photoshop / 达芬奇回退）：枚举目标进程的可见顶层窗口，
    ///     同时读 Win32 子窗口文本与经典进度条（msctls_progress32）、UI Automation 树里的
    ///     Name/Value 文本与 ProgressBar 控件；要求「导出类关键词」与「百分比证据」同时命中才会上报，
    ///     连续命中 2 次才进入 working，消失超过约 2.4 秒才收尾，避免主界面按钮文字/缩放比例误触发。
    ///  2) 达芬奇专用：Resolve 官方脚本 API（IsRenderingInProgress / GetRenderJobStatus ⊃
    ///     CompletionPercentage）。LDD 拉起一个常驻 Python 子进程轮询并把结果按行 JSON 回传；
    ///     只在该会话里亲眼看到 Rendering 的 job 完成后才上报完成，旧任务不会误报。
    ///  3) 剪映/CapCut 文件标记（实验性）：公开资料表明剪映导出时会在导出目录建隐藏临时目录
    ///     .__jianying_export_temp_folder__；在常用目录顶层发现它即认为正在导出（无百分比，只能显示“导出中”）。
    ///
    /// 探测能力边界（实测）：CapCut 9.9 的 Qt QML 界面不暴露任何 UIA 子元素、alog 为二进制日志、任务栏进度不可读，
    /// 因此如果它既不提供 UIA 百分比、运行时也不生成上述临时目录，就探测不到（见 docs/ui183_导出进度适配.md）。
    /// </summary>
    internal static class ExportWatch
    {
        // ---------- 目标软件定义 ----------
        private sealed class Target
        {
            public string Proc;      // 进程名（不带 .exe）
            public string App;       // 上岛的 App 名（AiLaunchHub.NormalizeApp / LoadIcon 已按这些名字映射图标）
            public string Media;     // 默认媒体类别
            public string Probe;     // "uia" | "resolve" | "marker"
            public volatile bool UiaBusy;
        }

        private sealed class Sample
        {
            public bool Working;
            public bool Done;
            public bool Fail;
            public int Pct = -1;
            public int EtaSec = -1;
            public string Task = "";
            public string Step = "";
            public string Detail = "";
            public string Media = "";
            public bool VanishIsDone; // 消失即视为成功收尾（文件标记类探测）
        }

        private sealed class Track
        {
            public int Miss;
            public int Hits;
            public bool Working;
            public int LastPct = -1;
            public string LastTask = "";
            public string LastStep = "";
            public string LastDetail = "";
            public bool VanishIsDone;
            public long LastEmitAt;
            public long DoneHoldUntil;
            public string StateName = "idle";
            public string StatusNote = "";
        }

        private static readonly Target[] Targets = new[]
        {
            new Target { Proc = "CapCut", App = "CapCut", Media = "视频", Probe = "uia" },
            new Target { Proc = "JianyingPro", App = "剪映", Media = "视频", Probe = "uia" },
            new Target { Proc = "Resolve", App = "达芬奇", Media = "视频", Probe = "resolve" },
            new Target { Proc = "Photoshop", App = "Photoshop", Media = "照片", Probe = "uia" }
        };

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, Track> Tracks = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        private static System.Threading.Timer _timer;
        private static volatile bool _enabled = true;
        private static int _busy;
        private static string _owner = "";
        private static long _lastLogAt;

        // ---------- 生命周期 ----------

        internal static void Start()
        {
            lock (Gate)
            {
                if (_timer != null) return;
                foreach (var tg in Targets)
                    if (!Tracks.ContainsKey(tg.App)) Tracks[tg.App] = new Track();
                Mods.Register("export-watch", "第三方导出探测");
                Mods.Set("export-watch", MState.Ready, "剪映/CapCut·达芬奇·Photoshop");
                _timer = new System.Threading.Timer(Tick, null, 2600, 800);
            }
        }

        internal static void Stop()
        {
            System.Threading.Timer t;
            lock (Gate) { t = _timer; _timer = null; }
            try { t?.Dispose(); } catch { }
            StopResolveBridge();
        }

        internal static bool Enabled
        {
            get { return _enabled; }
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                Log.I("ExportWatch " + (value ? "开启" : "关闭"));
                try { Mods.Set("export-watch", value ? MState.Ready : MState.Disabled, value ? "剪映/CapCut·达芬奇·Photoshop" : "已关闭"); } catch { }
            }
        }

        // ---------- 定时轮询 ----------

        private static void Tick(object state)
        {
            if (Interlocked.Exchange(ref _busy, 1) != 0) return;
            try
            {
                RunTick();
            }
            catch (Exception ex)
            {
                LogThrottled("ExportWatch 轮询异常：" + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        }

        private static void RunTick()
        {
            long now = Environment.TickCount64;
            bool enabled = _enabled;

            // 收集仍在运行的目标进程（不持有 Gate 做探测，避免阻塞 IPC 查询）。
            var running = new Dictionary<string, Process>(StringComparer.OrdinalIgnoreCase);
            foreach (var tg in Targets)
            {
                Process found = null;
                try
                {
                    Process[] ps = Process.GetProcessesByName(tg.Proc);
                    if (ps != null && ps.Length > 0)
                    {
                        found = ps[0];
                        for (int i = 1; i < ps.Length; i++) { try { ps[i].Dispose(); } catch { } }
                    }
                }
                catch { }
                if (found != null) running[tg.App] = found;
            }
            // 达芬奇进程退出：立刻收掉 Python 桥。
            if (!running.ContainsKey("达芬奇")) StopResolveBridge();

            foreach (var tg in Targets)
            {
                Process proc = running.TryGetValue(tg.App, out var p) ? p : null;
                int pid = 0;
                try { if (proc != null) pid = proc.Id; } catch { proc = null; }

                if (!enabled)
                {
                    continue;
                }

                Sample s = null;
                string probeErr = "";
                if (proc != null && pid != 0)
                {
                    try
                    {
                        if (tg.Probe == "resolve") s = ProbeResolve(tg, proc);
                        else if (tg.Probe == "marker") s = ProbeMarker(tg);
                        else s = ProbeUiaSafe(tg, pid);

                        // 达芬奇脚本桥不可用时回退到通用 UIA 探测。
                        if (s == null && tg.Probe == "resolve") s = ProbeUiaSafe(tg, pid);
                    }
                    catch (Exception ex)
                    {
                        probeErr = ex.Message;
                    }
                }
                if (proc != null) { try { proc.Dispose(); } catch { } }

                Apply(tg, s, now, probeErr);
            }
        }

        private static void Apply(Target tg, Sample s, long now, string probeErr)
        {
            List<KeyValuePair<string, object>> raises = null;
            lock (Gate)
            {
                if (!Tracks.TryGetValue(tg.App, out var tr)) { tr = new Track(); Tracks[tg.App] = tr; }
                if (!string.IsNullOrEmpty(probeErr)) tr.StatusNote = probeErr;

                if (now < tr.DoneHoldUntil)
                {
                    // 完成/失败提示停留期间，忽略同一导出窗口残影，避免反复触发。
                    return;
                }

                bool evidence = s != null && (s.Working || s.Done || s.Fail);

                if (s != null && s.Working)
                {
                    tr.Miss = 0;
                    tr.Hits++;
                    if (!tr.Working)
                    {
                        // 另一个导出正在显示：让位，不抢岛。
                        if (_owner.Length > 0 && !string.Equals(_owner, tg.App, StringComparison.OrdinalIgnoreCase))
                        {
                            Track ot;
                            if (Tracks.TryGetValue(_owner, out ot) && ot.Working && now - ot.LastEmitAt < 6000)
                            {
                                tr.Hits = Math.Min(tr.Hits, 1);
                                tr.StateName = "waiting(另一个导出进行中)";
                                return;
                            }
                        }
                        if (tr.Hits < 2) { tr.StateName = "sampling"; return; }

                        tr.Working = true;
                        _owner = tg.App;
                        tr.LastPct = s.Pct >= 0 ? Math.Min(99, s.Pct) : -1;
                        tr.LastTask = s.Task ?? "";
                        tr.LastStep = s.Step ?? "";
                        tr.LastDetail = s.Detail ?? "";
                        tr.VanishIsDone = s.VanishIsDone;
                        int eta0 = s.EtaSec >= 0 ? s.EtaSec : -1;
                        raises = new List<KeyValuePair<string, object>>();
                        raises.Add(new KeyValuePair<string, object>("ai", Build(tg, "working", tr.LastTask, tr.LastStep, tr.LastDetail, tr.LastPct, eta0, s.Media, 8000)));
                        tr.LastEmitAt = now;
                        tr.StateName = "working";
                    }
                    else
                    {
                        int p = s.Pct >= 0 ? Math.Min(99, s.Pct) : -1;
                        if (p >= 0 && tr.LastPct >= 0) p = Math.Max(p, tr.LastPct);
                        else if (p < 0) p = tr.LastPct;
                        string task = string.IsNullOrEmpty(s.Task) ? tr.LastTask : s.Task;
                        string step = s.Step ?? "";
                        string detail = s.Detail ?? "";
                        int eta = s.EtaSec >= 0 ? s.EtaSec : -1;
                        bool changed = p != tr.LastPct || task != tr.LastTask || step != tr.LastStep || detail != tr.LastDetail;
                        bool heartbeat = now - tr.LastEmitAt >= 2500;
                        if (changed || heartbeat)
                        {
                            tr.LastPct = p;
                            tr.LastTask = task;
                            tr.LastStep = step;
                            tr.LastDetail = detail;
                            tr.VanishIsDone = s.VanishIsDone;
                            raises = new List<KeyValuePair<string, object>>();
                            raises.Add(new KeyValuePair<string, object>("ai", Build(tg, "working", task, step, detail, p, eta, s.Media, 8000)));
                            tr.LastEmitAt = now;
                        }
                        tr.StateName = "working";
                    }
                }
                else if (s != null && s.Done)
                {
                    tr.Hits = 0;
                    if (tr.Working)
                    {
                        string detail = string.IsNullOrEmpty(s.Detail) ? tr.LastDetail : s.Detail;
                        string task = string.IsNullOrEmpty(s.Task) ? tr.LastTask : s.Task;
                        raises = new List<KeyValuePair<string, object>>();
                        raises.Add(new KeyValuePair<string, object>("ai", Build(tg, "done", task, "导出完成", detail, 100, 0, s.Media, 0)));
                        tr.Working = false;
                        tr.LastPct = 100;
                        tr.StateName = "done";
                        tr.DoneHoldUntil = now + 2500;
                        if (string.Equals(_owner, tg.App, StringComparison.OrdinalIgnoreCase)) _owner = "";
                    }
                    else if (tr.LastPct < 0 && now - tr.LastEmitAt > 3000)
                    {
                        // 没跟踪到 working 的“完成”大多是主界面常驻字样，不上报。
                        tr.StateName = "idle";
                    }
                }
                else if (s != null && s.Fail)
                {
                    tr.Hits = 0;
                    if (tr.Working)
                    {
                        string reason = string.IsNullOrEmpty(s.Detail) ? "导出失败" : s.Detail;
                        raises = new List<KeyValuePair<string, object>>();
                        raises.Add(new KeyValuePair<string, object>("ai", Build(tg, "error", tr.LastTask, reason, s.Detail, tr.LastPct, -1, s.Media, 0)));
                        tr.Working = false;
                        tr.StateName = "error";
                        tr.DoneHoldUntil = now + 2500;
                        if (string.Equals(_owner, tg.App, StringComparison.OrdinalIgnoreCase)) _owner = "";
                    }
                }
                else
                {
                    tr.Hits = 0;
                    if (tr.Working)
                    {
                        tr.Miss++;
                        if (tr.Miss >= 3)
                        {
                            // 导出窗口/进度消失：达到 99% 或文件标记类探测视为完成，否则如实报“未完成”，不冒充成功。
                            bool ok = tr.LastPct >= 99 || tr.VanishIsDone;
                            raises = new List<KeyValuePair<string, object>>();
                            if (ok)
                            {
                                int finalPct = tr.VanishIsDone ? 100 : 100;
                                raises.Add(new KeyValuePair<string, object>("ai", Build(tg, "done", tr.LastTask, "导出完成", tr.LastDetail, finalPct, 0, "", 0)));
                                tr.StateName = "done";
                                tr.LastPct = 100;
                            }
                            else
                            {
                                raises.Add(new KeyValuePair<string, object>("ai", Build(tg, "error", tr.LastTask, "导出已中断", tr.LastDetail, tr.LastPct, -1, "", 0)));
                                tr.StateName = "error";
                            }
                            tr.Working = false;
                            tr.DoneHoldUntil = now + 2500;
                            if (string.Equals(_owner, tg.App, StringComparison.OrdinalIgnoreCase)) _owner = "";
                        }
                    }
                    else
                    {
                        tr.StateName = evidence ? tr.StateName : "idle";
                    }
                }
            }

            if (raises != null)
            {
                foreach (var kv in raises)
                {
                    try { Mods.Raise(kv.Key, kv.Value); } catch (Exception ex) { Log.W("ExportWatch 派发失败：" + ex.Message); }
                }
            }
        }

        private static AiItem Build(Target tg, string state, string task, string step, string detail, int pct, int etaSec, string mediaOverride, int ttlMs)
        {
            return new AiItem
            {
                App = tg.App,
                Mode = "export",
                Media = Clip(string.IsNullOrEmpty(mediaOverride) ? tg.Media : mediaOverride, 12),
                State = state,
                Task = Clip(task ?? "", 40),
                StepText = Clip(step ?? "", 40),
                Detail = Clip(detail ?? "", 60),
                Progress = pct,
                EtaSec = etaSec,
                TtlMs = ttlMs
            };
        }

        // ---------- 1) UIA / Win32 通用探测 ----------

        private static Sample ProbeUiaSafe(Target tg, int pid)
        {
            if (tg.UiaBusy) return null;
            tg.UiaBusy = true;
            Sample result = null;
            var th = new Thread(() =>
            {
                try { result = ProbeUia(pid); }
                catch { result = null; }
                finally { tg.UiaBusy = false; }
            });
            th.IsBackground = true;
            th.Name = "ExportWatch.UIA";
            th.Start();
            if (th.Join(1500)) return result;
            LogThrottled("UIA 扫描超时（" + tg.App + "），本 Tick 跳过");
            return null;
        }

        private static Sample ProbeUia(int pid)
        {
            var wins = new List<IntPtr>();
            EnumWindows((h, l) =>
            {
                uint wpid;
                GetWindowThreadProcessId(h, out wpid);
                if ((int)wpid == pid && IsWindowVisible(h)) wins.Add(h);
                return true;
            }, IntPtr.Zero);
            if (wins.Count == 0) return null;

            Sample best = null;
            int scanned = 0;
            foreach (var h in wins)
            {
                if (scanned >= 4) break;
                scanned++;

                var texts = new List<string>();
                int barPct = -1;

                // 顶层窗口标题。
                AddWinText(h, texts);
                // Win32 子窗口文本 + 经典进度条（#32770 对话框、WinForms 等）。
                EnumChildWindows(h, (c, l) =>
                {
                    AddWinText(c, texts);
                    try
                    {
                        var cls = new StringBuilder(64);
                        GetClassName(c, cls, cls.Capacity);
                        if (cls.ToString() == "msctls_progress32")
                        {
                            long pos = SendMessage(c, PBM_GETPOS, IntPtr.Zero, IntPtr.Zero).ToInt64();
                            long hi = SendMessage(c, PBM_GETRANGE, (IntPtr)1, IntPtr.Zero).ToInt64();
                            long lo = SendMessage(c, PBM_GETRANGE, IntPtr.Zero, IntPtr.Zero).ToInt64();
                            if (hi > lo)
                            {
                                int p = (int)Math.Round((pos - lo) * 100.0 / (hi - lo));
                                if (p >= 0 && p <= 100 && p > barPct) barPct = p;
                            }
                        }
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);

                // UI Automation 树（Qt / 自绘界面若通过无障碍层暴露文本或 ProgressBar 就能读到）。
                try { ScanUia(h, texts, ref barPct); } catch { }

                Sample s = Analyze(texts, barPct);
                if (s == null) continue;
                if (s.Working) return s; // working 优先级最高，读到就直接返回
                if (best == null) best = s;
                else if (s.Done && !best.Done) best = s;
                else if (s.Fail && !best.Done && !best.Fail) best = s;
            }
            return best;
        }

        private static void AddWinText(IntPtr h, List<string> texts)
        {
            try
            {
                int len = GetWindowTextLength(h);
                if (len <= 0) return;
                var sb = new StringBuilder(Math.Min(len + 2, 512));
                GetWindowText(h, sb, sb.Capacity);
                string s = sb.ToString().Trim();
                if (s.Length == 0) return;
                if (s.Length > 160) s = s.Substring(0, 160);
                if (!texts.Contains(s)) texts.Add(s);
            }
            catch { }
        }

        private static void ScanUia(IntPtr hwnd, List<string> texts, ref int barPct)
        {
            AutomationElement root = AutomationElement.FromHandle(hwnd);
            if (root == null) return;
            AutomationElementCollection all = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            if (all == null) return;
            int n = Math.Min(all.Count, 220);
            for (int i = 0; i < n; i++)
            {
                AutomationElement el = all[i];
                if (el == null) continue;
                try
                {
                    string name = el.Current.Name;
                    if (!string.IsNullOrEmpty(name))
                    {
                        name = name.Trim();
                        if (name.Length > 160) name = name.Substring(0, 160);
                        if (name.Length > 0 && !texts.Contains(name)) texts.Add(name);
                    }
                }
                catch { }
                try
                {
                    object vp;
                    if (el.TryGetCurrentPattern(ValuePattern.Pattern, out vp))
                    {
                        string v = ((ValuePattern)vp).Current.Value;
                        if (!string.IsNullOrEmpty(v))
                        {
                            v = v.Trim();
                            if (v.Length > 120) v = v.Substring(0, 120);
                            if (v.Length > 0 && !texts.Contains(v)) texts.Add(v);
                        }
                    }
                }
                catch { }
                try
                {
                    if (el.Current.ControlType == ControlType.ProgressBar)
                    {
                        object rp;
                        if (el.TryGetCurrentPattern(RangeValuePattern.Pattern, out rp))
                        {
                            var rv = (RangeValuePattern)rp;
                            double val = rv.Current.Value, max = rv.Current.Maximum, min = rv.Current.Minimum;
                            if (max > min)
                            {
                                int p = (int)Math.Round((val - min) * 100.0 / (max - min));
                                if (p >= 0 && p <= 100 && p > barPct) barPct = p;
                            }
                        }
                    }
                }
                catch { }
            }
        }

        private static readonly Regex PctRx = new Regex(@"(\d{1,3})\s*[%％]", RegexOptions.Compiled);
        private static readonly Regex KwRx = new Regex(
            @"(正在导出|导出中|正在渲染|渲染中|正在渲染视频|正在保存|保存中|正在保存副本|正在转码|转码中|正在编码|编码中|正在输出|正在合成|正在写入|正在准备导出|正在压缩|压缩中|导出视频中|导出照片中|导出图片中|" +
            @"\bExporting\b|\bExport in progress\b|Export complete|Export completed|Export finished|Export successful|" +
            @"\bRendering\b|\bRendering in progress\b|Rendering complete|Render complete|Render finished|" +
            @"\bSaving\b|\bSaving a copy\b|\bSave As\b|\bSave in progress\b|\bSaving complete\b|Save complete|\bSaved\b|" +
            @"\bTranscoding\b|\bEncoding\b|\bCompressing\b|\bBurning\b|\bWriting\b|\bPreparing\b|\bProcessing\b)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex DoneRx = new Regex(
            @"(导出完成|导出成功|已导出|渲染完成|渲染成功|保存完成|已保存|转码完成|编码完成|保存成功|" +
            @"\bExport complete\b|\bExport completed\b|\bExport finished\b|\bExport successful\b|\bRendering complete\b|\bRender complete\b|\bRender finished\b|\bSaving complete\b|\bSave complete\b|\bSaved\b|\bFinished\b|\bCompleted\b)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex FailRx = new Regex(
            @"(导出失败|导出出错|渲染失败|保存失败|转码失败|编码失败|导出出错|无法导出|导出未完成|" +
            @"\bExport failed\b|\bExport error\b|\bRender failed\b|\bRender error\b|\bSave failed\b|\bSaving failed\b|\bFailed\b|\bError\b|\bCould not\b|\bUnable to\b)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static Sample Analyze(List<string> texts, int barPct)
        {
            if (texts == null || texts.Count == 0) return null;

            int kwIdx = -1, doneIdx = -1;
            bool kw = false, done = false, fail = false;
            string doneText = "", failText = "";
            for (int i = 0; i < texts.Count; i++)
            {
                string s = texts[i];
                if (s == null) continue;
                if (!kw && KwRx.IsMatch(s)) { kw = true; kwIdx = i; }
                if (!done && DoneRx.IsMatch(s)) { done = true; doneIdx = i; doneText = s; }
                if (!fail && FailRx.IsMatch(s)) { fail = true; failText = s; }
            }
            if (!kw && !done && !fail) return null;

            int anchor = kwIdx >= 0 ? kwIdx : doneIdx;
            int pct = barPct;
            if (pct < 0 && anchor >= 0)
            {
                // 先找关键词/完成字样所在元素及其相邻元素里的百分比（标签/数值往往相邻）。
                for (int o = 0; o <= 2 && pct < 0; o++)
                {
                    int[] idxs = o == 0 ? new[] { anchor } : new[] { anchor + o, anchor - o };
                    foreach (int idx in idxs)
                    {
                        if (idx < 0 || idx >= texts.Count) continue;
                        Match m = PctRx.Match(texts[idx] ?? "");
                        if (m.Success)
                        {
                            int v;
                            if (int.TryParse(m.Groups[1].Value, out v) && v >= 0 && v <= 100) { pct = v; break; }
                        }
                    }
                }
            }
            if (pct < 0 && kw)
            {
                // 全窗口兜底：只在存在“进行中”关键词时才接受任意位置的百分比。
                foreach (string t in texts)
                {
                    if (string.IsNullOrEmpty(t)) continue;
                    foreach (Match m in PctRx.Matches(t))
                    {
                        int v;
                        if (int.TryParse(m.Groups[1].Value, out v) && v >= 0 && v <= 100)
                        {
                            // 取最接近“进行中”的值：多个百分比时优先非 0/非 100 的中间值，其次取最小变化值。
                            if (pct < 0) pct = v;
                            else if (v > 0 && v < 100 && (pct == 0 || pct == 100)) pct = v;
                        }
                    }
                }
            }

            // 关键词本身带“完成/失败”的也归入终态。
            if (kw && kwIdx >= 0)
            {
                string k = texts[kwIdx];
                if (DoneRx.IsMatch(k)) done = true;
                if (FailRx.IsMatch(k)) fail = true;
            }

            // 取窗口里最有信息量的那行“副文案”（文件名/规格/参数行），作为卡片第二行的任务名；
            // 过滤掉按钮、纯百分比、关键词行与完成/失败字样，最多 40 字。
            string sec = PickSecondary(texts, kwIdx, doneIdx);

            // 失败/完成只有在状态机正在跟踪 working 时才会真正上岛（见 Apply），这里放宽但书也安全。
            if (fail) return new Sample { Fail = true, Detail = Clip(failText, 60), Pct = pct, Task = sec };
            // 同窗口里同时有“正在导出 + 未满百分比”和残留的完成字样（例如某软件状态栏常驻 Saved）时，
            // 进行中的证据优先，不能一看完成字样就把还在跑的导出判成完成。
            if (kw && pct >= 0 && pct < 100)
                return new Sample { Working = true, Pct = pct, Task = sec };
            if (done) return new Sample { Done = true, Detail = Clip(CleanDoneDetail(doneText), 60), Pct = 100, Task = sec };
            if (!kw) return null;
            if (pct < 0) return null; // 只有导出关键词、没有百分比证据：不上报（避免把常驻按钮/菜单文字当导出）
            if (pct >= 100) return new Sample { Done = true, Detail = "", Pct = 100, Task = sec };

            return new Sample
            {
                Working = true,
                Pct = pct,
                Task = sec
            };
        }

        private static readonly HashSet<string> NoiseLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "取消", "暂停", "停止", "关闭", "最小化", "导出", "完成", "确定", "确定(O)", "取消(C)", "导出(E)",
            "后台导出", "后台运行", "暂停导出", "停止导出", "取消导出", "退出", "帮助", "设置", "×", "x", "ok",
            "cancel", "pause", "stop", "close", "export", "done", "save", "help", "minimize"
        };

        private static string PickSecondary(List<string> texts, int kwIdx, int doneIdx)
        {
            string best = "";
            for (int i = 0; i < texts.Count; i++)
            {
                string s = (texts[i] ?? "").Trim();
                if (s.Length < 4 || s.Length > 40) continue;
                if (i == kwIdx || i == doneIdx) continue;
                if (NoiseLabels.Contains(s)) continue;
                if (KwRx.IsMatch(s) || DoneRx.IsMatch(s) || FailRx.IsMatch(s)) continue;
                if (PctRx.IsMatch(s)) continue; // “剩余 3 秒 45%” 之类数值行不算文件名
                // 至少要有字母/数字/汉字内容，且不是纯符号。
                if (!Regex.IsMatch(s, @"[\p{L}\p{N}]")) continue;
                if (s.Length > best.Length) best = s;
            }
            return Clip(best, 40);
        }

        private static string CleanDoneDetail(string doneText)
        {
            string d = (doneText ?? "").Trim();
            if (d.Length == 0) return "";
            // 去掉尾部的 “100% / 100 % / 100％”
            d = Regex.Replace(d, @"\s*[\(（]?\s*100\s*[%％]\s*[\)）]?\s*$", "").Trim();
            // 只剩泛化完成词时干脆不用（卡片第三行会自己写“已导出视频 · 100%”）。
            string bare = Regex.Replace(d, @"[\s\.。,，!！:：\-—·]", "");
            if (bare.Length == 0) return "";
            if (DoneRx.IsMatch(d) && bare.Length <= 8) return "";
            return d;
        }

        // ---------- 2) 达芬奇：Resolve 脚本 API 桥 ----------

        private static Process _resolveProc;
        private static string _resolveLine = "";
        private static long _resolveLineAt;
        private static string _resolveErr = "";
        private static bool _resolveBroken;
        private static long _resolveRetryAt;
        private static string _resolveNote = "";

        private static Sample ProbeResolve(Target tg, Process resolveProc)
        {
            long now = Environment.TickCount64;
            EnsureResolveBridge(resolveProc);
            string line;
            long at;
            lock (Gate) { line = _resolveLine; at = _resolveLineAt; }
            if (line.Length == 0 || at == 0) return null;
            if (now - at > 3200) return null; // 桥超过 3 秒没有新输出：视为无证据
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(line))
                {
                    JsonElement r = doc.RootElement;
                    string state = GetStr(r, "state").ToLowerInvariant();
                    if (state == "working")
                    {
                        int pct = (int)GetNum(r, "progress", -1);
                        int eta = (int)GetNum(r, "eta", -1);
                        string job = GetStr(r, "job");
                        string detail = GetStr(r, "detail");
                        return new Sample
                        {
                            Working = true,
                            Pct = pct,
                            EtaSec = eta >= 0 && eta <= 86400 ? eta : -1,
                            Task = Clip(job, 40),
                            Step = "正在渲染",
                            Detail = Clip(detail, 60)
                        };
                    }
                    if (state == "done")
                    {
                        return new Sample
                        {
                            Done = true,
                            Pct = 100,
                            Task = Clip(GetStr(r, "job"), 40),
                            Detail = Clip(GetStr(r, "detail"), 60)
                        };
                    }
                    if (state == "failed" || state == "error")
                    {
                        string d = GetStr(r, "detail");
                        return new Sample { Fail = true, Detail = Clip(d.Length > 0 ? d : "渲染失败", 60) };
                    }
                    return null; // idle
                }
            }
            catch { return null; }
        }

        private static string GetStr(JsonElement r, string name)
        {
            JsonElement v;
            if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.String)
                return v.GetString() ?? "";
            return "";
        }

        private static double GetNum(JsonElement r, string name, double def)
        {
            JsonElement v;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty(name, out v)) return def;
            try
            {
                if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
                if (v.ValueKind == JsonValueKind.String)
                {
                    double d;
                    if (double.TryParse(v.GetString(), out d)) return d;
                }
            }
            catch { }
            return def;
        }

        private static void EnsureResolveBridge(Process resolveProc)
        {
            long now = Environment.TickCount64;
            lock (Gate)
            {
                if (_resolveProc != null)
                {
                    bool alive = false;
                    try { alive = !_resolveProc.HasExited; } catch { alive = false; }
                    if (alive) return;
                    // 退出：记下原因，等下个重试周期再拉起。
                    string err = _resolveErr;
                    try { _resolveProc.Dispose(); } catch { }
                    _resolveProc = null;
                    _resolveBroken = true;
                    _resolveRetryAt = now + 30000;
                    _resolveNote = "python 退出" + (err.Length > 0 ? "：" + Clip(err, 80) : "");
                    LogThrottled("达芬奇脚本桥退出：" + err);
                    return;
                }
                if (_resolveBroken && now < _resolveRetryAt) return;
            }

            string python = FindPython();
            if (python.Length == 0)
            {
                lock (Gate) { _resolveBroken = true; _resolveRetryAt = now + 60000; _resolveNote = "未找到 python.exe"; }
                return;
            }
            string resolveExe = "";
            try { resolveExe = resolveProc.MainModule?.FileName ?? ""; } catch { }
            string exeDir = "";
            try { if (resolveExe.Length > 0) exeDir = Path.GetDirectoryName(resolveExe) ?? ""; } catch { }
            string dll = FindFusionScript(exeDir);
            string apiDir = @"C:\ProgramData\Blackmagic Design\DaVinci Resolve\Support\Developer\Scripting";
            string modDir = Path.Combine(apiDir, "Modules");
            if (dll.Length == 0 || !Directory.Exists(modDir))
            {
                lock (Gate)
                {
                    _resolveBroken = true;
                    _resolveRetryAt = now + 60000;
                    _resolveNote = dll.Length == 0 ? "未找到 fusionscript.dll" : "未找到 Resolve 脚本模块目录";
                }
                return;
            }

            try
            {
                string script = WriteResolveScript();
                var psi = new ProcessStartInfo
                {
                    FileName = python,
                    Arguments = "-u \"" + script + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                psi.EnvironmentVariables["RESOLVE_SCRIPT_API"] = apiDir;
                psi.EnvironmentVariables["RESOLVE_SCRIPT_LIB"] = dll;
                string oldPp = Environment.GetEnvironmentVariable("PYTHONPATH") ?? "";
                psi.EnvironmentVariables["PYTHONPATH"] = oldPp.Length > 0 ? oldPp + ";" + modDir : modDir;
                psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";

                var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
                p.OutputDataReceived += (s, e) =>
                {
                    if (e.Data == null) return;
                    string d = e.Data.Trim();
                    if (d.Length == 0) return;
                    if (d.Length > 800) d = d.Substring(0, 800);
                    lock (Gate) { _resolveLine = d; _resolveLineAt = Environment.TickCount64; }
                };
                p.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data == null) return;
                    string d = e.Data.Trim();
                    if (d.Length == 0) return;
                    if (d.Length > 200) d = d.Substring(0, 200);
                    lock (Gate) { _resolveErr = d; }
                };
                if (!p.Start())
                {
                    lock (Gate) { _resolveBroken = true; _resolveRetryAt = now + 60000; _resolveNote = "python 启动失败"; }
                    return;
                }
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                lock (Gate)
                {
                    _resolveProc = p;
                    _resolveBroken = false;
                    _resolveLine = "";
                    _resolveLineAt = 0;
                    _resolveErr = "";
                    _resolveNote = "running";
                }
                Log.I("达芬奇脚本桥已启动：" + python + " / " + dll);
            }
            catch (Exception ex)
            {
                lock (Gate) { _resolveBroken = true; _resolveRetryAt = now + 60000; _resolveNote = "启动异常：" + ex.Message; }
                LogThrottled("达芬奇脚本桥启动失败：" + ex.Message);
            }
        }

        private static void StopResolveBridge()
        {
            Process p = null;
            lock (Gate)
            {
                p = _resolveProc;
                _resolveProc = null;
                _resolveLine = "";
                _resolveLineAt = 0;
                _resolveNote = "";
                _resolveBroken = false;
            }
            if (p == null) return;
            try { if (!p.HasExited) p.Kill(true); } catch { }
            try { p.Dispose(); } catch { }
        }

        private static string FindPython()
        {
            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string pyRoot = Path.Combine(local, "Programs", "Python");
                if (Directory.Exists(pyRoot))
                {
                    var dirs = Directory.GetDirectories(pyRoot);
                    Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                    Array.Reverse(dirs);
                    foreach (var d in dirs)
                    {
                        string p = Path.Combine(d, "python.exe");
                        if (File.Exists(p)) return p;
                    }
                }
            }
            catch { }
            try
            {
                string path = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (var raw in path.Split(';'))
                {
                    string dir = raw.Trim().Trim('"');
                    if (dir.Length == 0) continue;
                    if (dir.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0) continue; // 商店占位别名不可用
                    string p = Path.Combine(dir, "python.exe");
                    if (File.Exists(p)) return p;
                }
            }
            catch { }
            return "";
        }

        private static string FindFusionScript(string exeDir)
        {
            var cands = new List<string>();
            try { if (!string.IsNullOrEmpty(exeDir)) cands.Add(Path.Combine(exeDir, "fusionscript.dll")); } catch { }
            try
            {
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                cands.Add(Path.Combine(pf, @"Blackmagic Design\DaVinci Resolve\fusionscript.dll"));
                cands.Add(Path.Combine(pfx86, @"Blackmagic Design\DaVinci Resolve\fusionscript.dll"));
            }
            catch { }
            foreach (var c in cands)
            {
                try { if (File.Exists(c)) return c; } catch { }
            }
            return "";
        }

        private static readonly object ScriptWriteGate = new object();

        private static string WriteResolveScript()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LDD");
            string path = Path.Combine(dir, "resolve_render_probe.py");
            lock (ScriptWriteGate)
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    string old = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
                    if (old != ResolveScript) File.WriteAllText(path, ResolveScript, new UTF8Encoding(false));
                }
                catch { }
            }
            return path;
        }

        // 常驻轮询脚本：stdout 每行一个 JSON。只有本会话亲眼看到 Rendering 的 job 才会报 done/failed。
        private const string ResolveScript = """
import os, sys, json, time

def emit(obj):
    try:
        sys.stdout.write(json.dumps(obj, ensure_ascii=False) + "\n")
        sys.stdout.flush()
    except Exception:
        pass

def s(v):
    try:
        return "" if v is None else str(v)
    except Exception:
        return ""

def num(v, default=-1):
    try:
        return int(float(v))
    except Exception:
        return default

def main():
    try:
        import DaVinciResolveScript as dvr
    except Exception as e:
        emit({"state": "error", "detail": "import failed: " + s(e)[:150]})
        return 2
    resolve = None
    for _ in range(4):
        try:
            resolve = dvr.scriptapp("Resolve")
        except Exception:
            resolve = None
        if resolve is not None:
            break
        time.sleep(0.8)
    if resolve is None:
        emit({"state": "error", "detail": "scriptapp('Resolve') returned None"})
        return 3
    seen = set()
    while True:
        try:
            pm = resolve.GetProjectManager()
            proj = pm.GetCurrentProject() if pm is not None else None
            if proj is None:
                emit({"state": "idle"})
                time.sleep(0.6)
                continue
            jobs = []
            try:
                jobs = proj.GetRenderJobList() or []
            except Exception:
                jobs = []
            found = None
            for j in list(jobs)[-8:]:
                jid = s(j.get("JobId") or j.get("JobID"))
                if not jid:
                    continue
                try:
                    st = proj.GetRenderJobStatus(jid) or {}
                except Exception:
                    st = {}
                js = s(st.get("JobStatus") or "").lower()
                if js == "rendering":
                    seen.add(jid)
                    found = (j, st, "working")
                    break
                if jid not in seen:
                    continue
                if js in ("complete", "completed"):
                    seen.discard(jid)
                    found = (j, st, "done")
                    break
                if js in ("failed", "cancelled", "canceled"):
                    seen.discard(jid)
                    found = (j, st, "failed")
                    break
            if found is None:
                emit({"state": "idle"})
            else:
                j, st, kind = found
                pct = num(st.get("CompletionPercentage", st.get("CompletionPercent", -1)))
                eta = num(st.get("EstimatedTimeRemaining", -1))
                out = s(j.get("OutputFilename") or j.get("JobName") or j.get("TargetDir") or "")
                jobname = os.path.basename(out.replace("\\", "/")) if out else s(j.get("JobName") or "")
                w = s(j.get("FormatWidth") or "")
                h = s(j.get("FormatHeight") or "")
                detail = (w + "x" + h) if (w and h) else ""
                if kind == "failed":
                    detail = s(st.get("JobStatus") or "Failed")
                emit({"state": kind, "progress": pct, "eta": eta, "job": jobname, "detail": detail})
        except Exception as e:
            emit({"state": "error", "detail": s(e)[:150]})
        time.sleep(0.6)
    return 0

if __name__ == "__main__":
    try:
        rc = main()
    except KeyboardInterrupt:
        rc = 0
    sys.exit(rc or 0)
""";

        // ---------- 3) 剪映 / CapCut 隐藏导出临时目录标记（实验性） ----------

        private static Sample ProbeMarker(Target tg)
        {
            // 依据公开资料：剪映导出时会在导出目录创建隐藏临时目录 .__jianying_export_temp_folder__。
            // 导出目录由用户选择，这里只扫几个最常见的落盘位置的“顶层”，成本极低。
            string[] roots;
            try
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                roots = new[]
                {
                    Path.Combine(home, "Videos"),
                    Path.Combine(home, "Desktop"),
                    Path.Combine(home, "Documents"),
                    Path.Combine(home, "Downloads"),
                    Path.Combine(local, "CapCut", "Videos")
                };
            }
            catch { return null; }

            foreach (string root in roots)
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string d in Directory.EnumerateDirectories(root))
                    {
                        string name = Path.GetFileName(d) ?? "";
                        if (name.IndexOf("export_temp", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        long bytes = 0;
                        try
                        {
                            foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
                            {
                                try { bytes += new FileInfo(f).Length; } catch { }
                            }
                        }
                        catch { }
                        return new Sample
                        {
                            Working = true,
                            Pct = -1,
                            Task = "剪映导出",
                            Step = "正在导出",
                            Detail = bytes > 0 ? ("临时文件 " + FmtSize(bytes)) : "临时导出目录已建立",
                            VanishIsDone = true
                        };
                    }
                }
                catch { }
            }
            return null;
        }

        private static string FmtSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1048576.0).ToString("0.0") + " MB";
            return (bytes / 1073741824.0).ToString("0.00") + " GB";
        }

        // ---------- 诊断：状态 & 立即扫描 ----------

        internal static string StatusText()
        {
            var sb = new StringBuilder();
            lock (Gate)
            {
                sb.Append("export-watch ").Append(_enabled ? "on" : "off");
                sb.Append(" | owner=").Append(_owner.Length > 0 ? _owner : "-");
                foreach (var tg in Targets)
                {
                    Track tr;
                    Tracks.TryGetValue(tg.App, out tr);
                    sb.Append(" | ").Append(tg.App).Append("=");
                    if (tr == null) { sb.Append("n/a"); continue; }
                    sb.Append(tr.StateName);
                    if (tr.Working && tr.LastPct >= 0) sb.Append(" ").Append(tr.LastPct).Append("%");
                    if (tr.Working && !string.IsNullOrEmpty(tr.LastTask)) sb.Append(" (").Append(tr.LastTask).Append(")");
                    if (!string.IsNullOrEmpty(tr.StatusNote) && tr.StateName != "working") sb.Append(" [").Append(Clip(tr.StatusNote, 50)).Append("]");
                }
                sb.Append(" | resolve=").Append(ResolveBridgeSummaryLocked());
            }
            return sb.ToString();
        }

        private static string ResolveBridgeSummaryLocked()
        {
            if (_resolveProc != null)
            {
                try { if (!_resolveProc.HasExited) return "python running" + (_resolveNote.Length > 0 && _resolveNote != "running" ? "(" + _resolveNote + ")" : ""); }
                catch { }
            }
            if (_resolveBroken || _resolveNote.Length > 0) return "down(" + Clip(_resolveNote, 60) + ")";
            return "standby";
        }

        /// <summary>IPC `export-watch scan`：立即对正在运行的目标进程做一轮只读探测，返回诊断文本（不上报、不改状态机）。</summary>
        internal static string ScanOnceText()
        {
            var sb = new StringBuilder();
            sb.Append("scan: ");
            foreach (var tg in Targets)
            {
                Process proc = null;
                try
                {
                    Process[] ps = Process.GetProcessesByName(tg.Proc);
                    if (ps != null && ps.Length > 0)
                    {
                        proc = ps[0];
                        for (int i = 1; i < ps.Length; i++) { try { ps[i].Dispose(); } catch { } }
                    }
                }
                catch { }
                if (proc == null) { sb.Append(" | ").Append(tg.App).Append(": not running"); continue; }
                int pid = 0;
                try { pid = proc.Id; } catch { }
                string info;
                try
                {
                    Sample s;
                    if (tg.Probe == "resolve")
                    {
                        // 脚本桥可能刚拉起：等最多 2.5 秒拿到首行输出。
                        EnsureResolveBridge(proc);
                        long deadline = Environment.TickCount64 + 2500;
                        s = null;
                        while (Environment.TickCount64 < deadline)
                        {
                            s = ProbeResolve(tg, proc);
                            if (s != null) break;
                            string note;
                            lock (Gate) note = _resolveNote;
                            if (note.Length > 0 && note != "running") break;
                            Thread.Sleep(150);
                        }
                        if (s == null) s = ProbeUiaSafe(tg, pid);
                    }
                    else
                    {
                        s = ProbeUiaSafe(tg, pid);
                        if (s == null) { s = ProbeMarker(tg); }
                    }
                    info = DescribeSample(s);
                }
                catch (Exception ex) { info = "probe error: " + ex.Message; }
                try { proc.Dispose(); } catch { }
                string extra = "";
                if (tg.Probe == "resolve")
                {
                    lock (Gate) { extra = " bridge=" + ResolveBridgeSummaryLocked() + (_resolveLine.Length > 0 ? " last=" + Clip(_resolveLine, 90) : "") + (_resolveErr.Length > 0 ? " err=" + Clip(_resolveErr, 80) : ""); }
                }
                sb.Append(" | ").Append(tg.App).Append("(pid ").Append(pid).Append("): ").Append(info).Append(extra);
            }
            return sb.ToString();
        }

        private static string DescribeSample(Sample s)
        {
            if (s == null) return "无导出信号";
            if (s.Working) return "working " + (s.Pct >= 0 ? s.Pct + "%" : "进度未知") + (s.Task.Length > 0 ? " task=" + s.Task : "") + (s.Detail.Length > 0 ? " detail=" + s.Detail : "");
            if (s.Done) return "done " + s.Detail;
            if (s.Fail) return "fail " + s.Detail;
            return "无导出信号";
        }

        // ---------- Win32 ----------

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        private delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        private const int PBM_GETPOS = 0x0408;
        private const int PBM_GETRANGE = 0x0401;

        // ---------- 小工具 ----------

        private static string Clip(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            if (max <= 0 || s.Length <= max) return s;
            return s.Substring(0, max) + "…";
        }

        private static void LogThrottled(string msg)
        {
            try
            {
                long now = Environment.TickCount64;
                if (_lastLogAt != 0 && now - _lastLogAt < 15000) return;
                _lastLogAt = now;
                Log.W("ExportWatch: " + msg);
            }
            catch { }
        }
    }
}