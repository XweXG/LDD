// File: Notify/ExtractHub.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using Timer = System.Threading.Timer;

namespace LDD
{
    /// <summary>
    /// ui205：应用解压 / 提取压缩包进度自动捕获。
    ///
    /// 证据链（只读，不发键鼠、不抢焦点）：
    ///  1) 顶层可见窗口属于已知解压软件（WinRAR / 7-Zip / Bandizip / NanaZip / PeaZip /
    ///     360压缩 / 好压 / WinZip / 资源管理器内置 zip 提取），或窗口标题直接命中“正在解压/正在提取/Extracting”；
    ///  2) 窗口标题/正文命中“进行中”关键词（资源管理器必须标题命中，防止普通文件夹窗口误报）；
    ///  3) 进度百分比依次取：Win32 经典进度条（PBM_GETPOS/GETRANGE）→ UIA ProgressBar → 窗口/UIA 文本里的 “45%”。
    ///     读不到百分比也照常上报（Percent=-1），由岛显示不确定进度动画，不伪造数值。
    ///
    /// 窗口消失连续 2 次（约 1 秒）视为结束：上一次进度 ≥99% 才标“解压完成”，
    /// 否则标“解压已停止”，不把用户取消/换包冒充成功。
    /// 同一窗口内解压到另一个压缩包（Archive 变化）按新任务重新开始。
    /// </summary>
    internal static class ExtractHub
    {
        private static readonly Dictionary<string, string> AppMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "winrar", "WinRAR" }, { "7zg", "7-Zip" }, { "7zfm", "7-Zip" },
            { "bandizip", "Bandizip" }, { "bz", "Bandizip" },
            { "nanazip", "NanaZip" }, { "nanazipg", "NanaZip" },
            { "peazip", "PeaZip" }, { "peazip-portable", "PeaZip" },
            { "360zip", "360压缩" }, { "360zipmini", "360压缩" },
            { "haozip", "好压" }, { "2345haozip", "好压" },
            { "winzip", "WinZip" }, { "winzip64", "WinZip" }, { "winzip32", "WinZip" },
            { "explorer", "文件资源管理器" }
        };

        private static readonly Regex WorkRx = new Regex(
            @"(正在解压|正在提取|正在解压缩|正在解压到|正在解压至|正在释放文件|正在解包文件|解压中|提取中|正在展开|正在释放|正在解包|正在解压文件|正在提取文件|" +
            @"\bExtracting\b|\bUnpacking\b|\bDecompressing\b|Extraction in progress|Extracting files|Unzipping|" +
            @"압축\s*해제|압축\s*풀기|展開中|解凍中|Entpacken|Décompression)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex PctRx = new Regex(@"(\d{1,3})\s*[%％]", RegexOptions.Compiled);
        private static readonly Regex ArchiveExtRx = new Regex(
            @"\.(zip|7z|rar|tar|gz|tgz|bz2|xz|iso|cab|wim|zst|lz4|lzma|001)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly HashSet<string> NoiseLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "取消", "暂停", "继续", "停止", "关闭", "后台", "后台运行", "确定", "是", "否", "帮助", "设置", "完成", "全部",
            "cancel", "pause", "resume", "stop", "close", "background", "ok", "yes", "no", "help", "settings", "done", "all"
        };

        private sealed class Sample
        {
            public string App = "";
            public string ExePath = "";
            public int Pid;
            public string Archive = "";
            public string Detail = "";
            public int Pct = -1;
            public string PctSource = "";
            public string Title = "";
        }

        private sealed class ProcMeta { public string Proc = ""; public string Exe = ""; public long At; }
        private static readonly object ProcCacheGate = new object();
        private static readonly Dictionary<int, ProcMeta> ProcCache = new Dictionary<int, ProcMeta>();

        private static readonly object Gate = new object();
        private static Timer _timer;
        private static int _busy;
        private static long _lastLogAt;
        private static ExtractItem _active;
        private static Process _proc;
        private static int _lastPct = -1;
        private static int _miss;
        private static long _lastEmitAt;
        private static string _note = "standby";
        private static string _lastScan = "not scanned";

        internal static void Start()
        {
            lock (Gate)
            {
                if (_timer != null) return;
                Mods.Register("extract-watch", "解压进度捕获");
                Mods.Set("extract-watch", CFG.C.ExtractCaptureOn ? MState.Ready : MState.Disabled,
                    CFG.C.ExtractCaptureOn ? "WinRAR/7-Zip/Bandizip/360压缩/资源管理器" : "解压捕获已关闭");
                _timer = new Timer(Tick, null, 350, 220);
            }
        }

        internal static void Stop()
        {
            Timer t;
            lock (Gate) { t = _timer; _timer = null; }
            try { t?.Dispose(); } catch { }
        }

        private static void Tick(object _)
        {
            if (Interlocked.Exchange(ref _busy, 1) != 0) return;
            try { RunTick(); }
            catch (Exception ex) { LogThrottled("ExtractHub 轮询异常：" + ex.Message); }
            finally { Interlocked.Exchange(ref _busy, 0); }
        }

        private static void RunTick()
        {
            long now = Environment.TickCount64;
            if (!CFG.C.ExtractCaptureOn)
            {
                _note = "disabled";
                if (_active != null) EndActive(false);
                return;
            }

            Sample s = FindExtraction(out string scanNote);
            _lastScan = scanNote;
            if (s != null)
            {
                _miss = 0;
                string key = KeyOf(s);
                bool sameWindow = _active != null &&
                                  _active.Pid == s.Pid &&
                                  string.Equals(_active.App, s.App, StringComparison.OrdinalIgnoreCase);
                bool placeholder = _active != null &&
                                   (_active.Archive == "压缩包" || s.Archive == "压缩包" ||
                                    string.IsNullOrEmpty(s.Archive) || string.IsNullOrEmpty(_active.Archive));
                if (_active == null || !sameWindow || (!placeholder && !string.Equals(_active.Key, key, StringComparison.OrdinalIgnoreCase)))
                {
                    if (_active != null)
                    {
                        // 同一窗口换了一个压缩包：旧任务先按实际进度收尾，再起新任务。
                        // 7zG 启动前几百毫秒标题只有 “Extracting”，压缩包名未知，此时按同一窗口占位不换任务。
                        EndActive(_lastPct >= 99, false);
                    }
                    var it = Build(s, key);
                    _active = it;
                    TrackProcess(it.Pid);
                    _lastPct = it.Percent;
                    _lastEmitAt = now;
                    _note = "working " + it.App + " " + (it.Percent >= 0 ? it.Percent + "%" : "进度未知") +
                            (it.Archive.Length > 0 ? " (" + it.Archive + ")" : "");
                    Emit(it);
                    Log.I("解压捕获开始：" + _note + " pid=" + it.Pid);
                }
                else
                {
                    int p = s.Pct >= 0 ? Math.Min(100, s.Pct) : -1;
                    if (p >= 0 && _lastPct >= 0) p = Math.Max(p, _lastPct); // 同一任务内不回退
                    if (p < 0) p = _lastPct;
                    bool changed = p != _lastPct || s.Archive != _active.Archive || s.Detail != _active.Detail;
                    bool heartbeat = now - _lastEmitAt >= 1600;
                    if (changed || heartbeat)
                    {
                        _lastPct = p;
                        _active.Percent = p;
                        _active.Archive = s.Archive;
                        _active.Key = key;
                        _active.Detail = s.Detail;
                        _active.Working = true;
                        _lastEmitAt = now;
                        _note = "working " + _active.App + " " + (p >= 0 ? p + "%" : "进度未知") +
                                (_active.Archive.Length > 0 ? " (" + _active.Archive + ")" : "");
                        Emit(_active);
                    }
                }
            }
            else if (_active != null)
            {
                _miss++;
                if (_miss >= 2)
                {
                    EndActive(_lastPct >= 99, true);
                }
            }
            else
            {
                _note = "standby";
            }
        }

        private static string KeyOf(Sample s)
        {
            return (s.App ?? "") + "|" + s.Pid + "|" + (s.Archive ?? "");
        }

        private static ExtractItem Build(Sample s, string key)
        {
            return new ExtractItem
            {
                Key = key,
                App = s.App,
                ExePath = s.ExePath,
                Pid = s.Pid,
                Archive = s.Archive,
                Detail = s.Detail,
                Percent = s.Pct >= 0 ? Math.Min(100, s.Pct) : -1,
                Working = true,
                BornMonoMs = Environment.TickCount64
            };
        }

        private static void TrackProcess(int pid)
        {
            try
            {
                _proc?.Dispose();
                _proc = Process.GetProcessById(pid);
                try { var h = _proc.Handle; } catch { } // 提前拿句柄，进程退出后才能读到 ExitCode
            }
            catch { _proc = null; }
        }

        private static void EndActive(bool done, bool emit = true)
        {
            var old = _active;
            if (old == null) return;
            // 7zG 这类“解压进度窗口就是独立进程”的工具，经常在标题还停在 89%/9x% 时就直接消失；
            // 用户取消（退出码 255）和成功（退出码 0/1）靠进程退出码区分，避免把完成误报成“已停止”。
            bool exitedOk = false;
            try
            {
                if (_proc != null && _proc.Id == old.Pid)
                {
                    if (!_proc.HasExited) _proc.WaitForExit(200);
                    if (_proc.HasExited)
                    {
                        int code = _proc.ExitCode;
                        exitedOk = code == 0 || code == 1;
                    }
                }
            }
            catch { }
            try { _proc?.Dispose(); } catch { }
            _proc = null;
            if (exitedOk) done = true;
            old.Working = false;
            old.Done = done;
            old.EndNote = done ? "解压完成" : "解压已停止";
            if (old.Percent < 0 && done) old.Percent = 100;
            else if (done) old.Percent = 100;
            _active = null;
            _lastPct = -1;
            _miss = 0;
            _note = "ended " + old.App + " " + old.EndNote;
            Log.I("解压捕获结束：" + old.App + " " + old.EndNote + " " + (old.Percent >= 0 ? old.Percent + "%" : "进度未知"));
            if (emit) Emit(old);
        }

        private static void Emit(ExtractItem item)
        {
            try { Mods.Raise("extract", item); }
            catch (Exception ex) { Log.W("ExtractHub 派发失败：" + ex.Message); }
        }

        // ---------- 窗口探测 ----------

        private static Sample FindExtraction(out string scanNote)
        {
            scanNote = "";
            var samples = new List<Sample>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long deadline = Environment.TickCount64 + 900;

            EnumWindows((h, l) =>
            {
                if (Environment.TickCount64 > deadline) return false;
                if (!IsWindowVisible(h)) return true;
                uint wpid;
                GetWindowThreadProcessId(h, out wpid);
                int pid = (int)wpid;
                if (pid <= 0) return true;

                string procName = "";
                string exePath = "";
                try
                {
                    ProcMeta pm = null;
                    long tnow = Environment.TickCount64;
                    lock (ProcCacheGate)
                    {
                        if (ProcCache.TryGetValue(pid, out pm) && pm != null && tnow - pm.At < 2000) { }
                        else pm = null;
                    }
                    if (pm == null)
                    {
                        using (var p = Process.GetProcessById(pid))
                        {
                            pm = new ProcMeta { Proc = (p.ProcessName ?? "").ToLowerInvariant(), At = tnow };
                            try { pm.Exe = p.MainModule?.FileName ?? ""; } catch { }
                        }
                        lock (ProcCacheGate)
                        {
                            if (ProcCache.Count > 256) ProcCache.Clear();
                            ProcCache[pid] = pm;
                        }
                    }
                    procName = pm.Proc;
                    exePath = pm.Exe;
                    if (!AppMap.TryGetValue(procName, out _)) return true;
                }
                catch { return true; }

                string title = WinText(h);
                string cls = WinClass(h);
                bool explorer = procName.Equals("explorer", StringComparison.OrdinalIgnoreCase);
                // 资源管理器有大量普通窗口，先用标题严格筛掉，避免每个资源管理器窗口都跑 UIA。
                if (explorer && !WorkRx.IsMatch(title)) return true;

                var texts = new List<string>();
                if (title.Length > 0) texts.Add(title);
                int barPct = -1;
                try
                {
                    EnumChildWindows(h, (c, l2) =>
                    {
                        string ct = WinText(c);
                        if (ct.Length > 0) AddText(texts, ct);
                        try
                        {
                            string ccls = WinClass(c);
                            if (ccls == "msctls_progress32")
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
                }
                catch { }

                bool quickTitleHit = WorkRx.IsMatch(title);
                int titlePct = ParseTitlePct(title, quickTitleHit);
                // ui206：UIA 扫描最多阻塞 650ms，只在真的需要它时才跑：
                //  - 标题已经带 “NN%”（7zG 等）→ 直接用标题百分比，0 UIA；
                //  - 经典 Win32 进度条已经读到 >0% → 直接用进度条，0 UIA；
                //  - 标题只是孤零零的 “Extracting/正在解压”（7zG 启动瞬间，正文只有按钮/表头）→ 跳过；
                //  - 其余标题命中但既没百分比也没进度条（WinRAR/Bandizip/资源管理器等）→ 才跑 UIA 找文本/百分比。
                string tt = (title ?? "").Trim();
                bool bare7zTitle = tt.Equals("Extracting", StringComparison.OrdinalIgnoreCase) ||
                                   tt.Equals("正在解压", StringComparison.OrdinalIgnoreCase) ||
                                   tt.Equals("解压中", StringComparison.OrdinalIgnoreCase);
                bool needUia = quickTitleHit && titlePct < 0 && barPct <= 0 && !bare7zTitle;
                if (needUia)
                {
                    try { ScanUiaSafe(h, texts, ref barPct, 650); } catch { }
                }

                Sample s = Analyze(procName, pid, exePath, title, cls, texts, barPct);
                if (s == null) return true;
                string key = s.App + "|" + s.Pid + "|" + s.Archive;
                if (!seen.Contains(key)) { seen.Add(key); samples.Add(s); }
                return samples.Count < 3;
            }, IntPtr.Zero);

            if (samples.Count == 0) { scanNote = "none"; return null; }
            Sample best = samples[0];
            // 优先有进度百分比、标题直接命中的样本。
            for (int i = 1; i < samples.Count; i++)
            {
                var s = samples[i];
                if ((s.Pct >= 0 && best.Pct < 0) ||
                    (s.Pct >= 0 && best.Pct >= 0 && WorkRx.IsMatch(s.Title) && !WorkRx.IsMatch(best.Title)))
                    best = s;
            }
            scanNote = "found " + best.App + " " + (best.Pct >= 0 ? best.Pct + "%" : "pct?") +
                       " src=" + (string.IsNullOrEmpty(best.PctSource) ? "?" : best.PctSource) +
                       " title=[" + Clip(best.Title, 60) + "] archive=[" + best.Archive + "]";
            return best;
        }

        private static Sample Analyze(string procName, int pid, string exePath, string title, string cls,
            List<string> texts, int barPct)
        {
            string app = AppMap.TryGetValue(procName, out string mapped) ? mapped : procName;
            bool explorer = procName.Equals("explorer", StringComparison.OrdinalIgnoreCase);
            bool titleHit = WorkRx.IsMatch(title ?? "");
            bool anyHit = false;
            for (int i = 0; i < texts.Count && !anyHit; i++)
                if (texts[i] != null && WorkRx.IsMatch(texts[i])) anyHit = true;
            if (explorer)
            {
                // 资源管理器只认标题（“正在提取文件…”/“Extracting…”），不认普通文件夹里的菜单文字。
                if (!titleHit) return null;
            }
            else
            {
                if (!titleHit && !anyHit) return null;
                // 只有菜单/按钮文本命中、看不到进度证据的（比如主界面“解压到…”）不算解压。
                bool hasPct = barPct >= 0;
                if (!hasPct)
                {
                    for (int i = 0; i < texts.Count && !hasPct; i++)
                        if (texts[i] != null && PctRx.IsMatch(texts[i])) hasPct = true;
                }
                bool dialogClass = cls == "#32770" || cls.IndexOf("Dialog", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!titleHit && !hasPct && !dialogClass) return null;
            }

            // 7zG 这类把进度写进标题（“48% Extracting F:\...\pack.7z”）：标题百分比最新最准，优先采用；
            // 经典进度条常是自绘/异步刷新，刚打开时会停在 0%，只在标题没有百分比时兜底。
            int titlePct = ParseTitlePct(title, titleHit);
            int pct = -1;
            string pctSource = "";
            if (titlePct >= 0) { pct = titlePct; pctSource = "title"; }
            else if (barPct > 0) { pct = barPct; pctSource = "bar"; }
            else { pct = -1; pctSource = barPct == 0 ? "bar0" : ""; } // bar=0 先当未知，等正文百分比或后续刷新
            bool textPctFound = false;
            if (pct < 0)
            {
                // 百分比只在“进行中”证据成立后从全窗口文本里找；优先标题后面/正文里最像当前的数值。
                for (int pass = 0; pass < 2 && pct < 0; pass++)
                {
                    for (int i = 0; i < texts.Count && pct < 0; i++)
                    {
                        string t = texts[i];
                        if (string.IsNullOrEmpty(t)) continue;
                        if (pass == 0 && !WorkRx.IsMatch(t) && i != 0) continue;
                        foreach (Match m in PctRx.Matches(t))
                        {
                            int v;
                            if (int.TryParse(m.Groups[1].Value, out v) && v >= 0 && v <= 100)
                            {
                                pct = v; pctSource = "text"; textPctFound = true; break;
                            }
                        }
                    }
                }
                if (pct < 0)
                {
                    foreach (string t in texts)
                    {
                        if (string.IsNullOrEmpty(t)) continue;
                        foreach (Match m in PctRx.Matches(t))
                        {
                            int v;
                            if (int.TryParse(m.Groups[1].Value, out v) && v >= 0 && v <= 100)
                            {
                                if (pct < 0 || (v > 0 && v < 100 && (pct == 0 || pct == 100)))
                                {
                                    pct = v; pctSource = "text"; textPctFound = true;
                                }
                            }
                        }
                    }
                }
            }
            // 7zG 刚启动的瞬间标题只有 “Extracting”、进度条控件还没刷新（读到 0），
            // 此时不要显示假 0%：按“进度未知”转圈，等标题/进度条给出第一个真实数值。
            if (pct == 0 && titlePct < 0 && !textPctFound) { pct = -1; pctSource = "unknown"; }
            if (pct > 100) pct = 100;
            if (pct < 0 && string.IsNullOrEmpty(pctSource)) pctSource = "unknown";

            string archive = CleanArchive(title, app);
            if (archive.Length == 0)
            {
                for (int i = 0; i < texts.Count && archive.Length == 0; i++)
                {
                    string t = (texts[i] ?? "").Trim();
                    if (t.Length == 0 || t.Length > 80) continue;
                    if (t[0] == '&') continue; // Win32 菜单/按钮助记符（&Background / &Pause）
                    string norm = t.Replace("&", "").Trim();
                    if (ArchiveExtRx.IsMatch(t) && !NoiseLabels.Contains(norm) && !WorkRx.IsMatch(t))
                        archive = Clip(CleanArchive(t, app), 40);
                }
            }
            if (archive.Length == 0 && !titleHit)
            {
                // 标题已明确写了“正在解压/Extracting”但没带包名（7zG 启动初期）：不从对话框
                // 列表表头/按钮里抓任意词（避免误抓 “Errors”“&Background”），保持占位“压缩包”。
                for (int i = 0; i < texts.Count && archive.Length == 0; i++)
                {
                    string t = (texts[i] ?? "").Trim();
                    if (t.Length < 2 || t.Length > 48) continue;
                    if (t[0] == '&') continue;
                    string norm = t.Replace("&", "").Trim();
                    if (WorkRx.IsMatch(t) || NoiseLabels.Contains(norm) || PctRx.IsMatch(t)) continue;
                    if (Regex.IsMatch(norm, @"(?i)^(elapsed|remaining|time|speed|files|total|已用|剩余|时间|速度|文件|总计)")) continue;
                    if (t == app || AppMap.ContainsValue(t)) continue;
                    if (!Regex.IsMatch(t, @"[\p{L}\p{N}]")) continue;
                    if (i == 0) continue; // 标题已处理过
                    archive = Clip(CleanArchive(t, app), 40);
                }
            }
            if (archive.Length == 0) archive = "压缩包";

            string detail = "";
            for (int i = 1; i < texts.Count && detail.Length == 0; i++)
            {
                string t = (texts[i] ?? "").Trim();
                if (t.Length < 3 || t.Length > 60) continue;
                if (t[0] == '&') continue;
                string norm = t.Replace("&", "").Trim();
                if (t == archive || WorkRx.IsMatch(t) || NoiseLabels.Contains(norm) || PctRx.IsMatch(t)) continue;
                if (Regex.IsMatch(norm, @"(?i)^(elapsed|remaining|time|speed|files|total|已用|剩余|时间|速度|文件|总计)")) continue;
                if (!Regex.IsMatch(t, @"[\p{L}\p{N}]")) continue;
                if (ArchiveExtRx.IsMatch(t)) continue;
                detail = Clip(t, 40);
            }
            if (detail.Length == 0) detail = "正在解压";

            return new Sample
            {
                App = app,
                ExePath = exePath,
                Pid = pid,
                Archive = archive,
                Detail = detail,
                Pct = pct,
                PctSource = pctSource,
                Title = title ?? ""
            };
        }

        private static int ParseTitlePct(string title, bool titleHit)
        {
            if (string.IsNullOrEmpty(title) || !titleHit) return -1;
            foreach (Match m in PctRx.Matches(title))
            {
                int v;
                if (int.TryParse(m.Groups[1].Value, out v) && v >= 0 && v <= 100) return v;
            }
            return -1;
        }

        private static string CleanArchive(string title, string app)
        {
            string s = (title ?? "").Trim();
            if (s.Length == 0) return "";
            s = PctRx.Replace(s, " ");
            s = WorkRx.Replace(s, " ");
            s = Regex.Replace(s, @"(?i)\b(7-zip|winrar|bandizip|nanazip|peazip|winzip|360zip|360压缩)\b", " ");
            // 去掉“正在解压”后面的冒号/横线/省略号与括号装饰。
            s = Regex.Replace(s, @"^[\s:：\-—–·•…\.]+|[\s:：\-—–·•…]+$", "");
            s = s.Trim('"', '“', '”').Trim();
            s = Regex.Replace(s, @"\s{2,}", " ").Trim();
            // 标题里常带完整路径：卡片/胶囊只显示压缩包文件名，完整路径不占版面。
            if (s.IndexOf('\\') >= 0 || s.IndexOf('/') >= 0)
            {
                try
                {
                    string leaf = Path.GetFileName(s.Trim().Trim('"'));
                    if (!string.IsNullOrEmpty(leaf)) s = leaf;
                }
                catch { }
            }
            if (s.Length > 0 && (s.Equals(app, StringComparison.OrdinalIgnoreCase) ||
                                 s.Equals("文件资源管理器", StringComparison.OrdinalIgnoreCase) ||
                                 s.Equals("压缩文件", StringComparison.OrdinalIgnoreCase) ||
                                 s.Equals("压缩(zipped)文件夹", StringComparison.OrdinalIgnoreCase)))
                return "";
            if (s.Length > 40) s = s.Substring(0, 40);
            return s;
        }

        private static void AddText(List<string> texts, string s)
        {
            if (string.IsNullOrEmpty(s)) return;
            s = s.Trim();
            if (s.Length == 0) return;
            if (s.Length > 160) s = s.Substring(0, 160);
            if (!texts.Contains(s)) texts.Add(s);
        }

        // ---------- UIA ----------

        private static void ScanUiaSafe(IntPtr hwnd, List<string> texts, ref int barPct, int timeoutMs)
        {
            int pct = barPct;
            var extra = new List<string>();
            var th = new Thread(() =>
            {
                try { ScanUia(hwnd, extra, ref pct); }
                catch { }
            });
            th.IsBackground = true;
            th.Name = "ExtractHub.UIA";
            th.Start();
            if (!th.Join(timeoutMs)) return;
            barPct = pct;
            for (int i = 0; i < extra.Count; i++) AddText(texts, extra[i]);
        }

        private static void ScanUia(IntPtr hwnd, List<string> texts, ref int barPct)
        {
            AutomationElement root = AutomationElement.FromHandle(hwnd);
            if (root == null) return;
            AutomationElementCollection all = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            if (all == null) return;
            int n = Math.Min(all.Count, 180);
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

        // ---------- 诊断 / IPC ----------

        internal static string StatusText()
        {
            lock (Gate)
            {
                var sb = new StringBuilder();
                sb.Append("extract-watch ").Append(_timer != null ? "on" : "off");
                sb.Append(" | capture=").Append(CFG.C.ExtractCaptureOn ? "on" : "off");
                sb.Append(" | mode=").Append(ModeLabel(CFG.C.CompactExtractMode));
                sb.Append(" | active=");
                if (_active != null)
                    sb.Append(_active.App).Append(' ').Append(_active.Percent >= 0 ? _active.Percent + "%" : "进度未知")
                      .Append(" archive=").Append(_active.Archive.Length > 0 ? _active.Archive : "-")
                      .Append(" pid=").Append(_active.Pid);
                else sb.Append("-");
                sb.Append(" | note=").Append(_note);
                sb.Append(" | lastScan=").Append(_lastScan);
                return sb.ToString();
            }
        }

        internal static string ScanOnceText()
        {
            try
            {
                Sample s = FindExtraction(out string note);
                if (s == null) return "extract-scan: none (" + note + ")";
                return "extract-scan: " + s.App + " | pct=" + (s.Pct >= 0 ? s.Pct + "%" : "unknown") +
                       " | title=" + s.Title + " | archive=" + s.Archive + " | detail=" + s.Detail +
                       " | pid=" + s.Pid + " | exe=" + s.ExePath;
            }
            catch (Exception ex) { return "extract-scan error: " + ex.Message; }
        }

        private static string ModeLabel(int mode)
        {
            if (mode == 1) return "compact-only";
            if (mode == 2) return "auto-expand";
            return "follow";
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

        private static string WinText(IntPtr h)
        {
            try
            {
                int len = GetWindowTextLength(h);
                if (len <= 0) return "";
                var sb = new StringBuilder(Math.Min(len + 2, 512));
                GetWindowText(h, sb, sb.Capacity);
                return sb.ToString().Trim();
            }
            catch { return ""; }
        }

        private static string WinClass(IntPtr h)
        {
            try
            {
                var sb = new StringBuilder(96);
                GetClassName(h, sb, sb.Capacity);
                return sb.ToString();
            }
            catch { return ""; }
        }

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
                Log.W("ExtractHub: " + msg);
            }
            catch { }
        }
    }
}