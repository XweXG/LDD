// File: Media/AudioHub.cs
// Namespace: LDD
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;
using Windows.Storage.Streams;

namespace LDD
{
    internal static class AudioHub
    {
        private static MMDeviceEnumerator _enum;
        private static MMDevice _dev;
        private static bool _running;
        private static int _lastVolume = -1;

        private static WasapiLoopbackCapture _capture;
        private static readonly object _bufLock = new object();
        private static float[] _samples = new float[1024];
        private static int _fill;
        private static long _lastFft;
        private static volatile bool _playing;
        private static Complex[] _fftCx;
        private static float[] _fftFrame;

        // ---- 频谱：28 段 dB 包络 ----
        // 旧的 20 段是线性幅度 * 3，很轻的音乐只剩 1~2px 高，看起来像没反应。
        // 现在按 20log10 转 dB、-58..0dB 映射、再做自适应增益和 attack/release 包络，
        // 轻声也有明显起伏，鼓点能打满。
        internal const int SpectrumBands = 28;
        private static readonly float[] _bandEnv = new float[SpectrumBands];
        private static readonly float[] _bandOut = new float[SpectrumBands];
        private static readonly float[] _bandHold = new float[SpectrumBands];
        private static readonly long[] _bandHoldAt = new long[SpectrumBands];
        private static float _agcMax = 0.35f;
        private static float _lastFrameMax;

        /// <summary>最近一次 FFT 的原始峰值与次数（调试探针用，验证回环频谱是否真的有数据）。</summary>
        internal static float BandsPeak { get; private set; }
        internal static long FftCount;
        internal static int SpectrumRebuilds { get; private set; }
        internal static string SpectrumDevice { get; private set; } = "";
        internal static string DurationSource { get; private set; } = "none";

        private static volatile bool _specWanted;
        private static string _specDevId = "";
        private static long _lastRebuildAt;

        private static string _lastMediaKey = "";
        private static Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager _mgr;
        private static Windows.Media.Control.GlobalSystemMediaTransportControlsSession _session;
        private static long _durationMs;
        private static long _positionMs;
        private static long _timelineStartMs;
        private static long _seekAt;
        private static long _seekTargetMs;
        private static string _coverKey = "";
        private static Color[] _coverColors = new Color[0];

        // 时长兜底：SMTC 报的时长优先，其次同一会话的历史值，再从窗口标题里抓 mm:ss / mm:ss。
        private static readonly ConcurrentDictionary<string, long> _durCache =
            new ConcurrentDictionary<string, long>();
        private static long _titleProbeAt;

        public static Color[] CoverColors => _coverColors;
        public static int CoverVersion { get; private set; }

        public static void Start()
        {
            Mods.Register("volume", "音量联动");
            Mods.Register("media", "媒体与频谱");
            try
            {
                _enum = new MMDeviceEnumerator();
                Bind();
                Mods.Set("volume", MState.Ready);
            }
            catch (Exception ex)
            {
                Mods.Set("volume", MState.Disabled, ex.Message);
                Log.E("音量模块启动失败：" + ex.Message);
            }

            try
            {
                if (CFG.C.SpectrumOn) StartSpectrum();
                Mods.Set("media", MState.Ready);
            }
            catch (Exception ex)
            {
                Mods.Set("media", MState.Faulted, ex.Message);
                Log.E("频谱启动失败：" + ex.Message);
            }

            _running = true;
            new Thread(MediaLoop) { IsBackground = true, Name = "LDD-Media" }.Start();
            new Thread(DeviceWatch) { IsBackground = true, Name = "LDD-Device" }.Start();
        }

        private static void Bind()
        {
            var old = _dev;
            _dev = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (old != null && old != _dev) { try { old.Dispose(); } catch { } }
            if (_dev == null) return;
            _dev.AudioEndpointVolume.OnVolumeNotification += data =>
            {
                try
                {
                    int v = (int)Math.Round(data.MasterVolume * 100);
                    if (data.Muted) v = 0;
                    if (v == _lastVolume) return;
                    _lastVolume = v;
                    Mods.Raise("volume", v);
                }
                catch (Exception ex) { Log.W("音量回调异常：" + ex.Message); }
            };
            _lastVolume = (int)Math.Round(_dev.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
        }

        private static void DeviceWatch()
        {
            while (_running)
            {
                Thread.Sleep(3000);
                try
                {
                    var cur = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    if (cur == null) continue;
                    bool changed = _dev == null || cur.ID != _dev.ID;
                    if (changed) Bind();
                    // 切到虚拟声卡/蓝牙耳机后，原来的回环 capture 还挂在旧端点上，
                    // 频谱会永远是 0。这里必须跟着默认端点重建。
                    if (_specWanted && cur.ID != _specDevId
                        && Environment.TickCount64 - _lastRebuildAt > 300)
                    {
                        RebuildSpectrum("device");
                    }
                    cur.Dispose();
                }
                catch { }
            }
        }

        private static void StartSpectrum()
        {
            _specWanted = true;
            RebuildSpectrum("start");
        }

        private static void OnCaptureData(object s, WaveInEventArgs e)
        {
            try { Feed(e.Buffer, e.BytesRecorded, _capture?.WaveFormat); }
            catch (Exception ex) { Log.W("频谱数据异常：" + ex.Message); }
        }

        private static void RebuildSpectrum(string why)
        {
            _lastRebuildAt = Environment.TickCount64;
            try
            {
                if (_capture != null)
                {
                    try { _capture.DataAvailable -= OnCaptureData; } catch { }
                    try { _capture.StopRecording(); } catch { }
                    try { _capture.Dispose(); } catch { }
                    _capture = null;
                }
            }
            catch { }

            try
            {
                MMDevice dev = null;
                try { dev = _enum?.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); } catch { }
                _specDevId = dev?.ID ?? "";
                SpectrumDevice = (dev?.FriendlyName ?? "默认输出");
                // 指定 MMDevice 构造，保证抓的是当前默认端点而不是进程启动时的那个。
                _capture = dev != null ? new WasapiLoopbackCapture(dev) : new WasapiLoopbackCapture();
                var wf = _capture.WaveFormat;
                _capture.DataAvailable += OnCaptureData;
                _capture.RecordingStopped += (s, e) => { };
                _capture.StartRecording();
                SpectrumRebuilds++;
                Log.I("回环频谱已启动(" + why + ")：" + SpectrumDevice + " / "
                    + wf.SampleRate + "Hz / " + wf.BitsPerSample + "bit / " + wf.Channels + "ch");
            }
            catch (Exception ex)
            {
                Log.W("回环频谱重建失败(" + why + ")：" + ex.Message);
            }
        }

        private static void Feed(byte[] buffer, int bytes, WaveFormat wf)
        {
            // 没有音乐在播放时不做 FFT，也不每 33ms 分配一批 Complex/float 数组。
            // 这既降低常驻 CPU，也避免“没歌还一直占内存”的假象。
            if (!_playing) { lock (_bufLock) _fill = 0; return; }
            if (wf == null) return;
            int ch = Math.Max(1, wf.Channels);
            int step = wf.BitsPerSample / 8;
            if (step <= 0) return;
            int frames = bytes / (step * ch);
            lock (_bufLock)
            {
                for (int i = 0; i < frames; i++)
                {
                    float v;
                    if (wf.BitsPerSample == 32 && wf.Encoding == WaveFormatEncoding.IeeeFloat)
                        v = BitConverter.ToSingle(buffer, i * step * ch);
                    else if (wf.BitsPerSample == 16)
                        v = BitConverter.ToInt16(buffer, i * step * ch) / 32768f;
                    else
                        v = 0;
                    _samples[_fill++] = v;
                    if (_fill >= _samples.Length)
                    {
                        _fill = 0;
                        if (Environment.TickCount64 - _lastFft >= 33)
                        {
                            _lastFft = Environment.TickCount64;
                            Compute();
                        }
                    }
                }
            }
        }

        private static void Compute()
        {
            int n = 1024, m = 10;
            if (_fftCx == null || _fftCx.Length != n)
            {
                _fftCx = new Complex[n];
                _fftFrame = new float[n];
            }
            var cx = _fftCx;
            var frame = _fftFrame;
            Array.Copy(_samples, frame, n);
            for (int i = 0; i < n; i++)
            {
                double w = 0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (n - 1));
                cx[i].X = (float)(frame[i] * w);
                cx[i].Y = 0;
            }
            FastFourierTransform.FFT(true, m, cx);

            int bands = SpectrumBands;
            int sampleRate = 48000;
            try { sampleRate = _capture?.WaveFormat.SampleRate ?? 48000; } catch { }
            double binHz = sampleRate / (double)n;
            const double fLo = 55.0, fHi = 16000.0;
            long now = Environment.TickCount64;

            float frameMax = 0f;
            for (int b = 0; b < bands; b++)
            {
                double f0 = fLo * Math.Pow(fHi / fLo, b / (double)bands);
                double f1 = fLo * Math.Pow(fHi / fLo, (b + 1) / (double)bands);
                int i0 = Math.Max(1, (int)(f0 / binHz));
                int i1 = Math.Min(n / 2 - 1, (int)(f1 / binHz) + 1);
                float mag = 0;
                for (int i = i0; i <= i1; i++)
                {
                    float mm = (float)Math.Sqrt(cx[i].X * cx[i].X + cx[i].Y * cx[i].Y);
                    if (mm > mag) mag = mm;
                }
                // 汉宁窗相干增益 0.5，再按 n 归一，得到近似 0..1 的幅度。
                double amp = mag / (n * 0.25);
                double db = 20.0 * Math.Log10(amp + 1e-7);
                double v = (db + 58.0) / 58.0;
                if (v < 0) v = 0; else if (v > 1) v = 1;

                // 自适应增益：轻音乐把整体抬起来，响度大的时候不削顶失真。
                // 上升快、下降慢，切歌时不会一帧掉到底。
                if (v > _agcMax) _agcMax += (float)((v - _agcMax) * 0.30);
                else _agcMax += (float)((v - _agcMax) * 0.015);
                float gain = 1f / Math.Max(0.34f, _agcMax);
                float target = (float)Math.Min(1.0, v * gain);

                // attack 0.45 / release 0.13：鼓点一帧内立起来，回落约 6 帧，视觉上是“弹”的。
                float cur = _bandEnv[b];
                cur += (target - cur) * (target > cur ? 0.45f : 0.13f);
                _bandEnv[b] = cur;
                _bandOut[b] = cur;

                // 峰值保持 1.2s，之后每帧回落 0.006，给频谱一根“余晖”线。
                if (cur >= _bandHold[b]) { _bandHold[b] = cur; _bandHoldAt[b] = now; }
                else if (now - _bandHoldAt[b] > 1200)
                {
                    _bandHold[b] -= 0.006f;
                    if (_bandHold[b] < cur) _bandHold[b] = cur;
                }
                if (cur > frameMax) frameMax = cur;
            }

            _lastFrameMax = frameMax;
            BandsPeak = frameMax;
            FftCount++;

            // 噪声门：整帧都低于 -56dB 时清零，避免静音时一排小柱子抖动。
            if (frameMax < 0.012f)
            {
                for (int i = 0; i < bands; i++) { _bandOut[i] = 0; _bandEnv[i] = 0; }
            }
            Mods.Raise("spectrum", (float[])_bandOut.Clone());
        }

        private static async void MediaLoop()
        {
            while (_running)
            {
                try
                {
                    if (_mgr == null)
                        _mgr = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                    var session = _mgr?.GetCurrentSession();
                    _session = session;
                    if (session != null)
                    {
                        var props = await session.TryGetMediaPropertiesAsync();
                        string title = props?.Title ?? "";
                        string artist = props?.Artist ?? "";
                        string ck = title + "|" + artist;
                        if (ck != _coverKey && !string.IsNullOrEmpty(title))
                        {
                            _coverKey = ck;
                            try
                            {
                                if (props?.Thumbnail != null)
                                    _coverColors = await LoadCoverColorsAsync(props.Thumbnail);
                                else _coverColors = new Color[0];
                            }
                            catch (Exception ex)
                            {
                                _coverColors = new Color[0];
                                Log.W("封面取色失败：" + ex.Message);
                            }
                            CoverVersion++;
                            Mods.Raise("cover", _coverColors);
                        }
                        var info = session.GetPlaybackInfo();
                        bool playing = info?.PlaybackStatus ==
                                       Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                        _playing = playing;

                        long pos = 0, dur = 0, start = 0;
                        double stale = 0;
                        try
                        {
                            var tl = session.GetTimelineProperties();
                            start = (long)Math.Max(0, tl.StartTime.TotalMilliseconds);
                            pos = (long)Math.Max(0, tl.Position.TotalMilliseconds);
                            dur = (long)Math.Max(0, tl.EndTime.TotalMilliseconds - tl.StartTime.TotalMilliseconds);
                            // 有些播放器 StartTime 不是 0，跳转必须带上这个偏移，
                            // 否则进度条拖到中间时播放器会跳到开头附近。
                            if (dur > 0 && pos < start) pos += start;
                            // SMTC 的 Position 只在 LastUpdatedTime 那一刻成立。
                            // 抖音、Media Player、浏览器这类源十几秒才刷新一次时间轴，
                            // 直接读 Position 显示的是“十几秒前”的旧进度——现象就是
                            // 播放中岛上的时间和声音对不上。播放中必须按“现在 − 上次更新”外推。
                            if (playing)
                            {
                                double since = (DateTimeOffset.Now - tl.LastUpdatedTime).TotalMilliseconds;
                                if (since > 0 && since < 120000) stale = since;
                            }
                        }
                        catch { }
                        pos += (long)stale;
                        _timelineStartMs = start;
                        // UI 用相对媒体起点的位置；SMTC 有些播放器报的是时间轴绝对位置。
                        if (dur > 0 && pos < start) pos += start;
                        long rel = Math.Max(0, pos - start);

                        // ---- 时长四级兜底 ----
                        string appId = "";
                        try { appId = session.SourceAppUserModelId ?? ""; } catch { }
                        string durKey = appId + "|" + title;
                        string src = "smtc";
                        if (dur < 3000 || dur > 86400000)
                        {
                            long cached;
                            if (_durCache.TryGetValue(durKey, out cached) && cached >= 3000)
                            {
                                dur = cached;
                                src = "cache";
                            }
                            else if (Environment.TickCount64 - _titleProbeAt > 3000)
                            {
                                _titleProbeAt = Environment.TickCount64;
                                long fromTitle = ProbeDurationFromWindow(title);
                                if (fromTitle > 0) { dur = fromTitle; src = "title"; }
                                else src = "none";
                            }
                            else src = "none";
                        }
                        if (dur >= 3000 && dur <= 86400000)
                        {
                            if (_durCache.Count > 240) _durCache.Clear();
                            _durCache[durKey] = dur;
                        }
                        DurationSource = src;

                        if (dur > 0) rel = Math.Min(dur, rel);
                        _positionMs = rel;
                        _durationMs = dur;
                        // 刚拖过进度条时，SMTC 可能还在报拖动前的位置。
                        // 1.6 秒内用拖动目标做乐观进度，避免把手“弹回去”。
                        if (_seekTargetMs > 0 && Environment.TickCount64 - _seekAt < 1600)
                        {
                            long sp = _seekTargetMs;
                            if (playing) sp += Math.Max(0, Environment.TickCount64 - _seekAt);
                            if (dur > 0) sp = Math.Max(0, Math.Min(dur, sp));
                            _positionMs = sp;
                            rel = sp;
                        }
                        else
                        {
                            _seekTargetMs = 0;
                        }

                        string key = title + "|" + artist + "|" + playing;
                        if (key != _lastMediaKey || dur > 0)
                        {
                            _lastMediaKey = key;
                            Mods.Raise("media", new MediaItem
                            {
                                Title = title,
                                Artist = artist,
                                Playing = playing,
                                PositionMs = rel,
                                DurationMs = dur
                            });
                        }
                    }
                    else if (_lastMediaKey.Length > 0)
                    {
                        // 播放器完全退出 SMTC 时 GetCurrentSession() 会变 null。
                        // 必须显式发一条“已停止”，否则岛会一直保留上一首的播放面板。
                        _lastMediaKey = "";
                        _playing = false;
                        _coverKey = "";
                        _coverColors = new Color[0];
                        CoverVersion++;
                        DurationSource = "none";
                        Mods.Raise("media", new MediaItem
                        {
                            Title = "",
                            Artist = "",
                            Playing = false,
                            PositionMs = 0,
                            DurationMs = 0
                        });
                    }
                }
                catch (Exception ex)
                {
                    if (ex.HResult != unchecked((int)0x80040154)) Log.W("SMTC 读取失败：" + ex.Message);
                    Mods.Set("media", MState.Disabled, "SMTC 不可用");
                    break;
                }
                await Task.Delay(500);
            }
        }

        // ---- 窗口标题里的时长兜底 ----
        // 有些源（抖音网页版、部分 Electron 播放器）SMTC 里 EndTime 恒为 0，
        // 但标题/tab 上其实写着 "歌名 - 03:12 / 04:05"。这里按当前歌名前 6 个字
        // 去匹配可见窗口标题，取后半段的 mm:ss 作为总时长。
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr h);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr h);

        private static readonly Regex _durRx = new Regex(
            @"(\d{1,2}):(\d{2})\s*[/|·\-]\s*(\d{1,2}):(\d{2})",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static long ProbeDurationFromWindow(string title)
        {
            if (string.IsNullOrEmpty(title) || title.Length < 2) return 0;
            string probe = title.Length > 6 ? title.Substring(0, 6) : title;
            long found = 0;
            try
            {
                EnumWindows((h, l) =>
                {
                    try
                    {
                        if (!IsWindowVisible(h)) return true;
                        int len = GetWindowTextLength(h);
                        if (len < 8 || len > 320) return true;
                        var sb = new StringBuilder(len + 2);
                        GetWindowText(h, sb, sb.Capacity);
                        string wt = sb.ToString();
                        if (wt.IndexOf(probe, StringComparison.OrdinalIgnoreCase) < 0) return true;
                        var m = _durRx.Match(wt);
                        if (!m.Success) return true;
                        long a = int.Parse(m.Groups[1].Value) * 60000L + int.Parse(m.Groups[2].Value) * 1000L;
                        long b = int.Parse(m.Groups[3].Value) * 60000L + int.Parse(m.Groups[4].Value) * 1000L;
                        if (b >= 3000 && b <= 86400000 && b > a) { found = b; return false; }
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return found;
        }

        private static async Task<Color[]> LoadCoverColorsAsync(IRandomAccessStreamReference reference)
        {
            using (var stream = await reference.OpenReadAsync())
            {
                uint size = (uint)stream.Size;
                if (size <= 0 || size > 16 * 1024 * 1024) return new Color[0];
                var bytes = new byte[size];
                using (var reader = new DataReader(stream.GetInputStreamAt(0)))
                {
                    await reader.LoadAsync(size);
                    reader.ReadBytes(bytes);
                }
                using (var ms = new MemoryStream(bytes))
                using (var bmp = new Bitmap(ms))
                    return ExtractColors(bmp);
            }
        }

        private static Color[] ExtractColors(Bitmap src)
        {
            using (var small = new Bitmap(24, 24, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(src, new Rectangle(0, 0, 24, 24));
                }
                var counts = new Dictionary<int, int>();
                for (int y = 0; y < 24; y++)
                {
                    for (int x = 0; x < 24; x++)
                    {
                        var c = small.GetPixel(x, y);
                        int lum = (c.R * 299 + c.G * 587 + c.B * 114) / 1000;
                        if (lum < 32 || lum > 246) continue;
                        int q = ((c.R >> 4) << 8) | ((c.G >> 4) << 4) | (c.B >> 4);
                        counts.TryGetValue(q, out int n);
                        counts[q] = n + 1;
                    }
                }
                var list = new List<KeyValuePair<int, int>>(counts);
                list.Sort((a, b) => b.Value.CompareTo(a.Value));
                var picked = new List<Color>();
                foreach (var kv in list)
                {
                    int q = kv.Key;
                    var c = Color.FromArgb(255, ((q >> 8) & 15) * 17, ((q >> 4) & 15) * 17, (q & 15) * 17);
                    bool far = true;
                    foreach (var p in picked)
                    {
                        if (Math.Abs(p.R - c.R) + Math.Abs(p.G - c.G) + Math.Abs(p.B - c.B) < 120) { far = false; break; }
                    }
                    if (far) picked.Add(c);
                    if (picked.Count >= 3) break;
                }
                if (picked.Count == 0) picked.Add(Color.FromArgb(90, 130, 190));
                return picked.ToArray();
            }
        }

        public static async void TogglePlayPause()
        {
            try
            {
                var s = _session;
                if (s == null) return;
                bool ok = await s.TryTogglePlayPauseAsync();
                Log.I("媒体：切换播放状态 " + (ok ? "ok" : "失败"));
            }
            catch (Exception ex) { Log.W("媒体播放/暂停失败：" + ex.Message); }
        }

        public static async void SkipNext()
        {
            try
            {
                var s = _session;
                if (s == null) return;
                bool ok = await s.TrySkipNextAsync();
                Log.I("媒体：下一首 " + (ok ? "ok" : "失败"));
            }
            catch (Exception ex) { Log.W("媒体下一首失败：" + ex.Message); }
        }

        public static async void SkipPrevious()
        {
            try
            {
                var s = _session;
                if (s == null) return;
                bool ok = await s.TrySkipPreviousAsync();
                Log.I("媒体：上一首 " + (ok ? "ok" : "失败"));
            }
            catch (Exception ex) { Log.W("媒体上一首失败：" + ex.Message); }
        }

        public static async void SeekTo(double pct)
        {
            try
            {
                var s = _session;
                if (s == null || _durationMs <= 0) return;
                pct = Math.Max(0, Math.Min(1, pct));
                long target = (long)(pct * _durationMs);
                _seekTargetMs = target;
                _seekAt = Environment.TickCount64;
                _positionMs = target;
                // TryChangePlaybackPositionAsync 使用时间轴位置，部分播放器有 StartTime 偏移。
                long ticks = (_timelineStartMs + target) * 10000;
                bool ok = await s.TryChangePlaybackPositionAsync(ticks);
                Log.I("媒体：跳转 " + (ok ? "ok" : "失败") + " @" + target + "ms");
            }
            catch (Exception ex) { Log.W("媒体跳转失败：" + ex.Message); }
        }

        public static void Stop()
        {
            _running = false;
            _specWanted = false;
            try { _capture?.StopRecording(); _capture?.Dispose(); } catch { }
            try { _dev?.Dispose(); _enum?.Dispose(); } catch { }
        }
    }
}
