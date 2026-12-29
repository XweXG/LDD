// File: Media/AudioHub.cs
// Namespace: LDD
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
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
        // ui211：1024 点 FFT 在 48k 下 bin 宽 46.9Hz，55~300Hz 的低频十几段全部
        // 挤在 1~2 个 bin 里，柱子要么一模一样、要么只剩孤零零几根。改成 4096 点
        // 滑动窗（hop 1024，约 24fps），bin 宽 11.7Hz，28 段才有真正独立的频段。
        private const int FftN = 4096;
        private const int FftHop = 1024;
        private static readonly float[] _samples = new float[FftN];
        private static int _fill;
        private static int _hopCount;
        private static long _lastFft;
        private static System.Threading.Timer _specWatchdog;
        private static int _specWatchdogBusy;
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
        // ui211：每段自己的慢速平均 dB（约 4 秒时间常数）——用“本段比它平时高/低多少”
        // 归一，而不是全频段共用一条 AGC。否则低音一响前几段全顶到 1.0 变成一条平台，
        // 高频段永远只剩 0.05 的小点；3 根迷你柱也会退化成“一高一矮一点”。
        private static readonly float[] _bandMeanDb = new float[SpectrumBands];
        private static readonly float[] _bandDevDb = new float[SpectrumBands];
        private static readonly float[] _bandDb = new float[SpectrumBands];
        private static readonly float[] _bandTgt = new float[SpectrumBands];
        private static bool _bandMeanInit;
        private static int _bandMeanFrames;
        private static int _silenceTicks;
        private static float _lastFrameMax;

        /// <summary>最近一次 FFT 的原始峰值与次数（调试探针用，验证回环频谱是否真的有数据）。</summary>
        internal static float BandsPeak { get; private set; }
        internal static long FftCount;
        internal static long FeedCalls;
        internal static float RawPeak;
        internal static string FeedFormat = "";
        internal static int SpectrumRebuilds { get; private set; }
        internal static string SpectrumDevice { get; private set; } = "";
        internal static string DurationSource { get; private set; } = "none";

        private static volatile bool _specWanted;
        private static string _specDevId = "";
        private static string _lastDefaultDevId = "";
        private static string _specCandidateId = "";
        private static int _specCandidateHits;
        private static long _lastRebuildAt;
        private static long _lastSpecPoll;

        private static string _lastMediaKey = "";
        private static Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager _mgr;
        private static Windows.Media.Control.GlobalSystemMediaTransportControlsSession _session;
        private static long _durationMs;
        private static long _positionMs;
        private static long _timelineStartMs;
        private static long _seekAt;
        private static long _seekTargetMs;

        // ui213：SMTC 时间轴可能整组为 0（网易云音乐桌面版官方接口只报歌名/歌手/状态，
        // StartTime/Position/EndTime/MaxSeekTime 全是 0）。旧逻辑直接把 0 当进度再按
        // “距上次刷新”无限外推，结果 LDD 自己从 0 编一个越来越大的假时间，右侧永远显示“流”。
        // 现在区分“真实 SMTC 时间轴”与“播放器完全不上报”：
        //   - 时间轴有效：照旧用 SMTC Position（必要时按 LastUpdatedTime 外推）；
        //   - 时间轴无效：进度只按本曲真实播放时长累计（暂停停表、换歌归零），
        //     总时长从网易云公开曲库按歌名+歌手匹配补全；匹配不到就保持未知，不再假计时。
        private static bool _timelineValid;
        private static bool _canSeek;
        private static string _estKey = "";
        private static long _estPosMs;
        private static long _estAtMs;
        private static readonly ConcurrentDictionary<string, long> _neteaseDur =
            new ConcurrentDictionary<string, long>();
        private static volatile string _neteaseAskKey = "";
        private static long _neteaseAskAt;
        private static readonly HttpClient _durHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        // 非时间轴源的进度快照：LDD 自己重启/崩溃恢复时，同一首歌接着上次进度走，不从 0 重来。
        private static long _estSavedAt;
        private static string _estTitle = "";
        private static string _estArtist = "";
        private static string _estApp = "";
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
                // 音量跟随默认端点变化（3 秒一次足够）；频谱端点用更快的轮询，
                // 见 TickSpectrumRouting。
                for (int i = 0; i < 3 && _running; i++)
                {
                    Thread.Sleep(300);
                    TickSpectrumRouting();
                }
                try
                {
                    var cur = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    if (cur == null) continue;
                    bool changed = _dev == null || cur.ID != _dev.ID;
                    if (changed) Bind();
                    cur.Dispose();
                }
                catch { }
            }
        }

        private static MMDevice FindRenderDevice(string id)
        {
            if (string.IsNullOrEmpty(id) || _enum == null) return null;
            try
            {
                var all = _enum.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                for (int i = 0; i < all.Count; i++)
                {
                    var d = all[i];
                    if (string.Equals(d.ID, id, StringComparison.OrdinalIgnoreCase)) return d;
                    d.Dispose();
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// ui207：频谱不一定走默认输出。用户把播放器指到另一个端点（如 Voicemeeter /
        /// 蓝牙耳机 / 显示器 HDMI）时，默认端点回环只有静音。每 ~900ms 看一次各输出端点
        /// 的实时电平：默认端点有声就跟默认；默认没声而别的端点有声，就把回环切过去。
        /// 切换前要求连续两次命中同一个端点，避免瞬时杂音来回抖动。
        /// </summary>
        private static void TickSpectrumRouting()
        {
            if (!_specWanted || _enum == null) return;
            long now = Environment.TickCount64;
            if (now - _lastSpecPoll < 850) return;
            _lastSpecPoll = now;
            string defId = "";
            try
            {
                var def = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (def != null) { defId = def.ID ?? ""; def.Dispose(); }
            }
            catch { }
            bool defaultChanged = defId.Length > 0 && defId != _lastDefaultDevId;
            if (defId.Length > 0) _lastDefaultDevId = defId;

            string sigId = null;
            float sigPeak = 0.01f;
            float defPeak = 0f;
            try
            {
                var d0 = FindRenderDevice(defId);
                if (d0 != null)
                {
                    try { defPeak = d0.AudioMeterInformation.MasterPeakValue; } catch { defPeak = 0f; }
                    d0.Dispose();
                }
            }
            catch { }
            if (defPeak >= 0.01f)
            {
                sigId = defId;
                sigPeak = defPeak;
            }
            else
            {
                // 默认端点没声：看其它输出端点谁在真正出声（按实时电平挑最响的）。
                try
                {
                    var all = _enum.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                    for (int i = 0; i < all.Count; i++)
                    {
                        var d = all[i];
                        try
                        {
                            if (defId.Length > 0 && string.Equals(d.ID, defId, StringComparison.OrdinalIgnoreCase)) continue;
                            float pk = 0f;
                            try { pk = d.AudioMeterInformation.MasterPeakValue; } catch { }
                            if (pk > sigPeak) { sigPeak = pk; sigId = d.ID; }
                        }
                        finally { d.Dispose(); }
                    }
                }
                catch { }
            }

            string target;
            bool immediate = false;
            if (sigId != null)
            {
                target = sigId;
            }
            else
            {
                // 所有端点都安静：原来的回环端点还活着就别乱切，免得停歌后反复重建。
                bool alive = false;
                try { var cur = FindRenderDevice(_specDevId); alive = cur != null; if (cur != null) cur.Dispose(); } catch { }
                if (alive && !defaultChanged)
                {
                    _specCandidateId = "";
                    _specCandidateHits = 0;
                    return;
                }
                target = defId;
                immediate = defaultChanged || !alive;
            }
            if (string.IsNullOrEmpty(target)) return;
            if (target == _specDevId)
            {
                _specCandidateId = "";
                _specCandidateHits = 0;
                return;
            }
            if (immediate && now - _lastRebuildAt > 300)
            {
                _specCandidateId = "";
                _specCandidateHits = 0;
                RebuildSpectrum(target == defId ? "default" : "signal", target);
                return;
            }
            if (target != _specCandidateId)
            {
                _specCandidateId = target;
                _specCandidateHits = 1;
            }
            else _specCandidateHits++;
            if (_specCandidateHits >= 2 && now - _lastRebuildAt > 300)
            {
                _specCandidateId = "";
                _specCandidateHits = 0;
                RebuildSpectrum(target == defId ? "default" : "signal", target);
            }
        }

        private static void StartSpectrum()
        {
            _specWanted = true;
            EnsureWatchdog();
            RebuildSpectrum("start");
        }

        // ui211：WASAPI 回环在系统静音/暂停时不再送音频包（或送 0 帧空包），
        // 没有新样本就不会再触发 FFT，画面会冻在最后一帧的柱子上（停播后还残留一排灯）。
        // 频率看门狗每 80ms 检查一次，超过 140ms 没算过频谱就把所有段收回 0 并通知界面。
        private static void EnsureWatchdog()
        {
            if (_specWatchdog != null) return;
            _specWatchdog = new System.Threading.Timer(_ =>
            {
                if (Interlocked.Exchange(ref _specWatchdogBusy, 1) != 0) return;
                try
                {
                    if (!_specWanted) return;
                    if (Environment.TickCount64 - _lastFft < 140) return;
                    bool changed = false;
                    float[] snap = null;
                    lock (_bufLock)
                    {
                        _silenceTicks++;
                        for (int b = 0; b < _bandEnv.Length; b++)
                        {
                            float cur = _bandEnv[b] * 0.72f;
                            if (cur < 0.010f) cur = 0f;
                            if (cur != _bandEnv[b]) changed = true;
                            _bandEnv[b] = cur;
                            _bandOut[b] = cur;
                            _bandHold[b] = cur;
                        }
                        // 安静超过约 2 秒：下一首歌重新统计各频段平均电平，避免沿用上一首的均值。
                        if (_silenceTicks > 25 && (_bandMeanInit || _bandMeanFrames != 0))
                        {
                            _bandMeanInit = false;
                            _bandMeanFrames = 0;
                            for (int b = 0; b < _bandDevDb.Length; b++) _bandDevDb[b] = 3.0f;
                        }
                        if (BandsPeak > 0.0005f || _lastFrameMax > 0.0005f || RawPeak > 0.001f) changed = true;
                        _lastFrameMax = 0f;
                        BandsPeak = 0f;
                        RawPeak = 0f;
                        if (changed) snap = (float[])_bandOut.Clone();
                    }
                    if (snap != null) Mods.Raise("spectrum", snap);
                }
                catch { }
                finally { Interlocked.Exchange(ref _specWatchdogBusy, 0); }
            }, null, 100, 80);
        }

        private static void OnCaptureData(object s, WaveInEventArgs e)
        {
            try { Feed(e.Buffer, e.BytesRecorded, _capture?.WaveFormat); }
            catch (Exception ex) { Log.W("频谱数据异常：" + ex.Message); }
        }

        private static void RebuildSpectrum(string why, string devId = null)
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
                try { if (!string.IsNullOrEmpty(devId)) dev = FindRenderDevice(devId); } catch { }
                if (dev == null)
                {
                    try { dev = _enum?.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); } catch { }
                }
                _specDevId = dev?.ID ?? "";
                SpectrumDevice = (dev?.FriendlyName ?? "默认输出");
                // 指定 MMDevice 构造，保证抓的就是选中端点的回环，而不是进程启动时那个。
                _capture = dev != null ? new WasapiLoopbackCapture(dev) : new WasapiLoopbackCapture();
                // 换端点后旧包络继续留着会在新歌第一帧跳一下，直接清零。
                lock (_bufLock) { _fill = 0; _hopCount = 0; Array.Clear(_samples, 0, _samples.Length); }
                Array.Clear(_bandEnv, 0, _bandEnv.Length);
                Array.Clear(_bandOut, 0, _bandOut.Length);
                Array.Clear(_bandMeanDb, 0, _bandMeanDb.Length);
                for (int b = 0; b < _bandDevDb.Length; b++) _bandDevDb[b] = 3.0f;
                _bandMeanInit = false;
                _bandMeanFrames = 0;
                _silenceTicks = 0;
                _lastFft = Environment.TickCount64;
                var wf = _capture.WaveFormat;
                FeedFormat = wf.GetType().Name + "/" + wf.Encoding + "/" + wf.BitsPerSample + "bit/" + wf.Channels + "ch/" + wf.SampleRate;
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
            // ui207：不再用 SMTC 的播放状态当频谱门闩。以前必须 `_playing` 为真才做 FFT，
            // 播放器没暴露 SMTC、状态报暂停/卡住时回环频谱就永远停在 0，紧凑胶囊只能
            // 画合成呼吸波（看起来根本不跟声音跳）。回环本身在播/停都会持续送数据，
            // 1024 点 FFT 约 30Hz，开销极小；静音由下面的噪声门归零。
            if (wf == null) return;
            int ch = Math.Max(1, wf.Channels);
            int step = wf.BitsPerSample / 8;
            if (step <= 0) return;
            // ui207 根因：WASAPI 共享模式回环给出的 32bit 浮点混音通常是
            // WAVE_FORMAT_EXTENSIBLE，Encoding 不是 IeeeFloat；旧判断只认 IeeeFloat，
            // 于是每个采样都落进 else v=0，FFT 一直在算却永远静音，界面只能画假呼吸波。
            bool isFloat32 = wf.BitsPerSample == 32 &&
                (wf.Encoding == WaveFormatEncoding.IeeeFloat ||
                 (wf.Encoding == WaveFormatEncoding.Extensible && wf is WaveFormatExtensible ext &&
                  ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71")));
            int frames = bytes / (step * ch);
            float rawMax = 0f;
            FeedCalls++;
            lock (_bufLock)
            {
                for (int i = 0; i < frames; i++)
                {
                    float v;
                    if (isFloat32)
                        v = BitConverter.ToSingle(buffer, i * step * ch);
                    else if (wf.BitsPerSample == 16)
                        v = BitConverter.ToInt16(buffer, i * step * ch) / 32768f;
                    else if (wf.BitsPerSample == 24)
                    {
                        int o = i * step * ch;
                        int s24 = buffer[o] | (buffer[o + 1] << 8) | ((sbyte)buffer[o + 2] << 16);
                        v = s24 / 8388608f;
                    }
                    else if (wf.BitsPerSample == 32)
                        v = BitConverter.ToInt32(buffer, i * step * ch) / 2147483648f;
                    else
                        v = 0;
                    float av = Math.Abs(v);
                    if (av > rawMax) rawMax = av;
                    _samples[_fill++] = v;
                    if (_fill >= FftN)
                    {
                        // ui211：4096 点滑窗，每补满 1024 个新样本滑动一次并重算 FFT（约 24fps）。
                        long nowT = Environment.TickCount64;
                        if (nowT - _lastFft >= 30)
                        {
                            _lastFft = nowT;
                            Compute();
                        }
                        Array.Copy(_samples, FftHop, _samples, 0, FftN - FftHop);
                        _fill = FftN - FftHop;
                    }
                }
                if (rawMax > RawPeak) RawPeak = rawMax;
                else RawPeak = RawPeak * 0.90f + rawMax * 0.10f;
            }
        }

        private static void Compute()
        {
            // ui211：4096 点 Hann 窗 FFT（m=12），bin 宽 11.7Hz@48k。
            // 旧版 1024 点 bin 宽 46.9Hz，低频十几段共用同一两个 bin，频段之间没有区分度；
            // 再叠一条全频段共用 AGC，低音顶到 1.0 形成平台、高频归零，所以画面里
            // 要么一片一样高、要么只剩孤零零几根柱子。
            int n = FftN, m = 12;
            if (_fftCx == null || _fftCx.Length != n)
            {
                _fftCx = new Complex[n];
                _fftFrame = new float[n];
            }
            var cx = _fftCx;
            var frame = _fftFrame;
            Array.Copy(_samples, frame, n);
            double energy = 0;
            for (int i = 0; i < n; i++)
            {
                double w = 0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (n - 1));
                cx[i].X = (float)(frame[i] * w);
                cx[i].Y = 0;
                energy += frame[i] * frame[i];
            }
            float frameRms = (float)Math.Sqrt(energy / n);
            FastFourierTransform.FFT(true, m, cx);

            int bands = SpectrumBands;
            int sampleRate = 48000;
            try { sampleRate = _capture?.WaveFormat.SampleRate ?? 48000; } catch { }
            double binHz = sampleRate / (double)n;
            const double fLo = 55.0, fHi = 16000.0;
            long now = Environment.TickCount64;
            // 静音门：时域 RMS 低于约 -64dB 视为真的没声音，快速把柱子收回 0；
            // 不再用“整帧最大柱 <0.012”这种会把弱伴奏/高频一起砍掉的判断。
            bool silent = frameRms < 0.0006f;
            float frameMax = 0f;

            if (!silent)
            {
                _silenceTicks = 0;
                _bandMeanFrames++;
                // 刚起播的前约 3.5 秒用较快的均值收敛（0.06），之后降到 0.008（约 4 秒时间常数）。
                // 否则开头几秒所有段都会因为均值还停在第一帧而一起顶到 0.9 形成平台。
                float meanAlpha = _bandMeanFrames < 85 ? 0.06f : 0.008f;
                // 1) 每段取段内所有 bin 的平均功率→RMS→dB。宽的高频段不再被单个尖峰带偏，
                //    4096 点下低频段也各有独立 bin，不会再出现前几段完全一样。
                for (int b = 0; b < bands; b++)
                {
                    double f0 = fLo * Math.Pow(fHi / fLo, b / (double)bands);
                    double f1 = fLo * Math.Pow(fHi / fLo, (b + 1) / (double)bands);
                    int i0 = Math.Max(1, (int)Math.Floor(f0 / binHz));
                    int i1 = Math.Min(n / 2 - 1, (int)Math.Ceiling(f1 / binHz));
                    if (i1 < i0) i1 = i0;
                    double p = 0; float mx = 0f; int cnt = 0;
                    for (int i = i0; i <= i1; i++)
                    {
                        float x = cx[i].X, y = cx[i].Y;
                        p += x * x + y * y;
                        float mm = (float)Math.Sqrt(x * x + y * y);
                        if (mm > mx) mx = mm;
                        cnt++;
                    }
                    float rms = (float)Math.Sqrt(p / Math.Max(1, cnt));
                    // 高频宽频段里平均功率会把镲片/齿音这类瞬态摊平，所以 RMS 和峰值混合；
                    // NAudio FFT 已按 1/N 归一，Hann 相干增益约 0.5、单边谱 ×2：×4 近似时域幅度。
                    float db = (float)(20.0 * Math.Log10((0.25f * rms + 0.75f * mx) * 4.0 + 1e-7));
                    _bandDb[b] = db;

                    // ui211 关键：每段各自维护慢速平均 dB（约 4 秒时间常数），用“本段比平时
                    // 高/低多少 dB”归一；不再让全频段共用一条 AGC。这样低音不会长期顶死 1.0，
                    // 高频也不会永远贴底，28 段各自都在自己的动态区间里起伏。
                    if (!_bandMeanInit) _bandMeanDb[b] = db;
                    else _bandMeanDb[b] += (db - _bandMeanDb[b]) * meanAlpha;

                    // 逐段自适应动态范围：统计该段平时的起伏幅度 dev，映射区间取 2.6×dev
                    // （限制 3.5~16dB）。高频底噪/伴唱本身只有 1~2dB 波动，用固定 ±14dB 会
                    // 几乎不动；按本段起伏放大后，鼓点/镲片/人声每条都能明显跳起来。
                    float delta = db - _bandMeanDb[b];
                    _bandDevDb[b] += ((float)Math.Abs(delta) - _bandDevDb[b]) * 0.03f;
                    float range = 2.6f * _bandDevDb[b];
                    if (range < 3.5f) range = 3.5f; else if (range > 16f) range = 16f;
                    float z = delta / range;
                    if (z < -1f) z = -1f; else if (z > 1f) z = 1f;
                    _bandTgt[b] = 0.48f + 0.46f * z;
                }
                _bandMeanInit = true;

                // 2) 相邻段轻微三抽头平滑（0.20 / 0.60 / 0.20）：单个窄带尖峰被摊到邻段，
                //    频谱是连续的波形，不会竖着一根孤柱旁边全是空。
                for (int b = 0; b < bands; b++)
                {
                    float l = _bandTgt[Math.Max(0, b - 1)];
                    float r = _bandTgt[Math.Min(bands - 1, b + 1)];
                    float target = _bandTgt[b] * 0.60f + (l + r) * 0.20f;
                    if (target < 0.05f) target = 0.05f; else if (target > 1f) target = 1f;

                    // attack 0.45 / release 0.13：鼓点一帧内立起来，回落约 6 帧，有“弹”的感觉。
                    float cur = _bandEnv[b];
                    cur += (target - cur) * (target > cur ? 0.45f : 0.13f);
                    _bandEnv[b] = cur;
                    _bandOut[b] = cur;

                    if (cur >= _bandHold[b]) { _bandHold[b] = cur; _bandHoldAt[b] = now; }
                    else if (now - _bandHoldAt[b] > 1200)
                    {
                        _bandHold[b] -= 0.006f;
                        if (_bandHold[b] < cur) _bandHold[b] = cur;
                    }
                    if (cur > frameMax) frameMax = cur;
                }
            }
            else
            {
                _silenceTicks++;
                if (_silenceTicks > 45 && (_bandMeanInit || _bandMeanFrames != 0))
                {
                    _bandMeanInit = false;
                    _bandMeanFrames = 0;
                    for (int b = 0; b < _bandDevDb.Length; b++) _bandDevDb[b] = 3.0f;
                }
                // 静音：快速收回而不是留下一排固定假柱子；慢速均值冻结，等声音回来能立刻接上。
                for (int b = 0; b < bands; b++)
                {
                    float cur = _bandEnv[b] * 0.70f;
                    if (cur < 0.010f) cur = 0f;
                    _bandEnv[b] = cur;
                    _bandOut[b] = cur;
                    _bandHold[b] = cur;
                }
                frameMax = 0f;
            }

            _lastFrameMax = frameMax;
            BandsPeak = frameMax;
            FftCount++;
            Mods.Raise("spectrum", (float[])_bandOut.Clone());
        }

        // ---- ui213：网易云音乐总时长补全（SMTC 不上报时间轴时） ----
        private static string NormSongText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                char c = char.ToLowerInvariant(ch);
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static string SongArtists(JsonElement song)
        {
            try
            {
                foreach (string key in new[] { "artists", "ar" })
                {
                    if (song.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        var names = new List<string>();
                        foreach (var a in arr.EnumerateArray())
                        {
                            if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty("name", out var nm) &&
                                nm.ValueKind == JsonValueKind.String)
                                names.Add(nm.GetString() ?? "");
                        }
                        if (names.Count > 0) return string.Join(" ", names);
                    }
                }
            }
            catch { }
            return "";
        }

        private static long SongDurationMs(JsonElement song, out string songName)
        {
            songName = "";
            try
            {
                if (song.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String)
                    songName = nm.GetString() ?? "";
                foreach (string key in new[] { "duration", "dt" })
                {
                    if (song.TryGetProperty(key, out var d) && d.ValueKind == JsonValueKind.Number)
                    {
                        long v = d.GetInt64();
                        if (v >= 3000 && v <= 86400000) return v;
                    }
                }
            }
            catch { }
            return 0;
        }

        private static int ScoreSongMatch(string title, string artist, string songName, string songArtists)
        {
            string nt = NormSongText(title), nn = NormSongText(songName);
            if (nt.Length == 0 || nn.Length == 0) return -1;
            int score;
            if (nn == nt) score = 100;
            else if (nn.StartsWith(nt) || nt.StartsWith(nn)) score = 60;
            else return -1;
            string qa = NormSongText(artist), na = NormSongText(songArtists);
            if (qa.Length > 0 && na.Length > 0)
            {
                if (na.Contains(qa) || qa.Contains(na)) score += 30;
                else
                {
                    int hits = 0, total = 0;
                    foreach (string part in artist.Split(new[] { '/', '&', ',', '，', '、', ';', '；' },
                                 StringSplitOptions.RemoveEmptyEntries))
                    {
                        string p = NormSongText(part);
                        if (p.Length == 0) continue;
                        total++;
                        if (na.Contains(p)) hits++;
                    }
                    if (total > 0) score += 25 * hits / total;
                }
            }
            return score;
        }

        private static async Task<long> QueryNeteaseDurationAsync(string title, string artist)
        {
            try
            {
                string q = ((title ?? "") + " " + (artist ?? "")).Trim();
                if (q.Length == 0) return 0;
                string url = "https://music.163.com/api/search/get/web?csrf_token=&s=" +
                             Uri.EscapeDataString(q) + "&type=1&offset=0&total=true&limit=10";
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent",
                        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120 Safari/537.36");
                    req.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
                    using (var resp = await _durHttp.SendAsync(req).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return 0;
                        string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        using (var doc = JsonDocument.Parse(text))
                        {
                            if (!doc.RootElement.TryGetProperty("result", out var result) ||
                                !result.TryGetProperty("songs", out var songs) ||
                                songs.ValueKind != JsonValueKind.Array) return 0;
                            int bestScore = -1;
                            long bestDur = 0;
                            foreach (var song in songs.EnumerateArray())
                            {
                                if (song.ValueKind != JsonValueKind.Object) continue;
                                long dur = SongDurationMs(song, out string sname);
                                if (dur <= 0) continue;
                                int sc = ScoreSongMatch(title, artist, sname, SongArtists(song));
                                if (sc > bestScore) { bestScore = sc; bestDur = dur; }
                            }
                            return bestScore >= 60 ? bestDur : 0;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.W("网易云时长查询失败：" + ex.Message);
                return 0;
            }
        }

        private static string EstStateFile => Path.Combine(CFG.Dir, "media_state.txt");

        private static string OneLine(string s) => (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

        private static void SaveEstimate()
        {
            try
            {
                long nowUtc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                string body = _estApp + "\n" + _estTitle + "\n" + _estArtist + "\n" +
                              _estPosMs + "\n" + nowUtc + "\n" + (_playing ? "1" : "0") + "\n";
                string tmp = EstStateFile + ".tmp";
                File.WriteAllText(tmp, body, new UTF8Encoding(false));
                if (File.Exists(EstStateFile)) File.Replace(tmp, EstStateFile, null);
                else File.Move(tmp, EstStateFile);
            }
            catch { }
        }

        private static bool TryLoadEstimate(string appId, string title, string artist, out long posMs, out bool wasPlaying)
        {
            posMs = 0; wasPlaying = false;
            try
            {
                if (!File.Exists(EstStateFile)) return false;
                string[] l = File.ReadAllLines(EstStateFile, Encoding.UTF8);
                if (l.Length < 6) return false;
                if (l[0] != OneLine(appId) || l[1] != OneLine(title) || l[2] != OneLine(artist)) return false;
                if (!long.TryParse(l[3], out long pos) || !long.TryParse(l[4], out long savedUtc)) return false;
                long elapsed = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - savedUtc);
                if (elapsed > 30 * 60 * 1000) return false;
                wasPlaying = l[5].Trim() == "1";
                posMs = Math.Max(0, pos + (wasPlaying ? elapsed : 0));
                return true;
            }
            catch { return false; }
        }

        private static void KickNeteaseDuration(string durKey, string title, string artist)
        {
            if (_neteaseDur.ContainsKey(durKey)) return;
            long now = Environment.TickCount64;
            if (_neteaseAskKey == durKey && now - _neteaseAskAt < 15000) return;
            _neteaseAskKey = durKey;
            _neteaseAskAt = now;
            Task.Run(async () =>
            {
                long d = await QueryNeteaseDurationAsync(title, artist).ConfigureAwait(false);
                if (d >= 3000 && d <= 86400000)
                {
                    if (_neteaseDur.Count > 240) _neteaseDur.Clear();
                    _neteaseDur[durKey] = d;
                    Log.I("媒体：网易云时长补全 " + title + " / " + artist + " = " + d + "ms");
                }
                else Log.I("媒体：网易云时长未匹配 " + title + " / " + artist);
            });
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

                        long pos = 0, dur = 0, start = 0, maxSeek = 0;
                        double stale = 0;
                        bool timelineValid = false;
                        try
                        {
                            var tl = session.GetTimelineProperties();
                            start = (long)Math.Max(0, tl.StartTime.TotalMilliseconds);
                            pos = (long)Math.Max(0, tl.Position.TotalMilliseconds);
                            long endRel = (long)Math.Max(0, tl.EndTime.TotalMilliseconds - tl.StartTime.TotalMilliseconds);
                            maxSeek = (long)Math.Max(0, tl.MaxSeekTime.TotalMilliseconds);
                            // ui213：只有当播放器真的给出可信 EndTime 时才把 SMTC 当时间轴。
                            // 网易云音乐桌面版把 StartTime/Position/EndTime/MaxSeekTime 全部报 0，
                            // LastUpdatedTime 还是 1601-01-01；旧逻辑会拿 0 当进度并无限累加，
                            // 编出一个越来越大的假当前时间，右侧总时长则永远是“流”。
                            timelineValid = endRel >= 3000 && endRel <= 86400000;
                            if (timelineValid)
                            {
                                dur = endRel;
                                // 有些播放器 StartTime 不是 0，跳转必须带上这个偏移，
                                // 否则进度条拖到中间时播放器会跳到开头附近。
                                if (pos < start) pos += start;
                                // SMTC 的 Position 只在 LastUpdatedTime 那一刻成立。
                                // 抖音、Media Player、浏览器这类源十几秒才刷新一次时间轴，
                                // 直接读 Position 显示的是“十几秒前”的旧进度，播放中必须外推。
                                if (playing)
                                {
                                    double since = (DateTimeOffset.Now - tl.LastUpdatedTime).TotalMilliseconds;
                                    if (since > 0 && since < 120000) stale = since;
                                }
                            }
                            else { pos = 0; dur = 0; }
                        }
                        catch { timelineValid = false; pos = 0; dur = 0; }
                        _timelineValid = timelineValid;
                        _canSeek = timelineValid && maxSeek > 0;
                        _timelineStartMs = start;

                        // ---- 时长兜底：SMTC → 历史缓存 → 网易云曲库 → 窗口标题 ----
                        string appId = "";
                        try { appId = session.SourceAppUserModelId ?? ""; } catch { }
                        string durKey = appId + "|" + title;
                        string trackKey = durKey + "|" + artist;
                        string src = timelineValid ? "smtc" : "none";
                        if (!timelineValid)
                        {
                            long cached;
                            if (_durCache.TryGetValue(durKey, out cached) && cached >= 3000)
                            {
                                dur = cached;
                                src = "cache";
                            }
                            else if (_neteaseDur.TryGetValue(durKey, out cached) && cached >= 3000)
                            {
                                dur = cached;
                                src = "netease";
                            }
                            else
                            {
                                long tickNow = Environment.TickCount64;
                                if (tickNow - _titleProbeAt > 3000)
                                {
                                    _titleProbeAt = tickNow;
                                    long fromTitle = ProbeDurationFromWindow(title);
                                    if (fromTitle > 0) { dur = fromTitle; src = "title"; }
                                }
                                // 网易云官方 SMTC 只报曲目信息，不报时长/进度；
                                // 用公开曲库按“歌名 + 歌手”匹配总时长，异步查询不阻塞轮询。
                                if (dur <= 0 && appId.IndexOf("cloudmusic", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    KickNeteaseDuration(durKey, title, artist);
                                    src = "none";
                                }
                            }
                        }
                        if (timelineValid && dur >= 3000 && dur <= 86400000)
                        {
                            if (_durCache.Count > 240) _durCache.Clear();
                            _durCache[durKey] = dur;
                        }

                        // ui213：非时间轴源（网易云）进度 = 本曲真实播放时长累计：
                        // 换歌归零、播放中按真实经过时间累加、暂停停表。
                        long tick = Environment.TickCount64;
                        if (!timelineValid)
                        {
                            if (trackKey != _estKey)
                            {
                                _estKey = trackKey;
                                _estApp = OneLine(appId);
                                _estTitle = OneLine(title);
                                _estArtist = OneLine(artist);
                                _estPosMs = 0;
                                _estAtMs = tick;
                                _estSavedAt = 0;
                                if (TryLoadEstimate(appId, title, artist, out long savedPos, out bool savedPlaying) &&
                                    (savedPos > 0 || !playing))
                                {
                                    _estPosMs = savedPos;
                                    _estAtMs = tick;
                                    Log.I("媒体：恢复上次播放进度 " + title + " @" + savedPos + "ms" +
                                          (savedPlaying ? "（期间继续播放）" : "（上次暂停）"));
                                }
                            }
                            else if (playing)
                            {
                                _estPosMs += Math.Max(0, tick - _estAtMs);
                                _estAtMs = tick;
                                // 单曲循环 / 重新播放：同一首歌播放累计已到总时长仍在播 → 视为从头开始。
                                if (dur > 0 && _estPosMs >= dur) { _estPosMs = 0; _estAtMs = tick; }
                            }
                            else _estAtMs = tick;
                            if (tick - _estSavedAt >= 2000)
                            {
                                _estSavedAt = tick;
                                SaveEstimate();
                            }
                        }
                        else
                        {
                            _estKey = "";
                            _estPosMs = 0;
                            _estAtMs = tick;
                            _estApp = "";
                            _estTitle = "";
                            _estArtist = "";
                        }
                        DurationSource = src;

                        long rel;
                        if (timelineValid)
                        {
                            pos += (long)stale;
                            // UI 用相对媒体起点的位置；SMTC 有些播放器报的是时间轴绝对位置。
                            rel = Math.Max(0, pos - start);
                        }
                        else rel = _estPosMs;
                        if (dur > 0) rel = Math.Max(0, Math.Min(dur, rel));
                        _positionMs = rel;
                        _durationMs = dur;
                        // 刚拖过进度条时，SMTC 可能还在报拖动前的位置。
                        // 仅播放器真的支持跳转（CanSeek）才用拖动目标做 1.6 秒乐观进度。
                        if (_canSeek && _seekTargetMs > 0 && tick - _seekAt < 1600)
                        {
                            long sp = _seekTargetMs;
                            if (playing) sp += Math.Max(0, tick - _seekAt);
                            if (dur > 0) sp = Math.Max(0, Math.Min(dur, sp));
                            _positionMs = sp;
                            rel = sp;
                        }
                        else if (!_canSeek || tick - _seekAt >= 1600)
                        {
                            _seekTargetMs = 0;
                        }

                        string key = title + "|" + artist + "|" + playing;
                        _lastMediaKey = key;
                        // ui213：每次轮询都推送——无时间轴的源靠 UI 侧 _mediaAt 连续走表，
                        // 时长补全/暂停状态变化也必须在下一轮立即生效。
                        Mods.Raise("media", new MediaItem
                        {
                            Title = title,
                            Artist = artist,
                            Playing = playing,
                            PositionMs = rel,
                            DurationMs = dur,
                            CanSeek = _canSeek
                        });
                    }
                    else if (_lastMediaKey.Length > 0)
                    {
                        // 播放器完全退出 SMTC 时 GetCurrentSession() 会变 null。
                        // 必须显式发一条“已停止”，否则岛会一直保留上一首的播放面板。
                        _lastMediaKey = "";
                        _playing = false;
                        _timelineValid = false;
                        _canSeek = false;
                        _estKey = "";
                        _estPosMs = 0;
                        _seekTargetMs = 0;
                        _estApp = "";
                        _estTitle = "";
                        _estArtist = "";
                        try { if (File.Exists(EstStateFile)) File.Delete(EstStateFile); } catch { }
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
                if (s == null || !_canSeek || _durationMs <= 0) return;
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
