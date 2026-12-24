// File: Core/UiClock.cs
// Namespace: LDD
using System;
using Timer = System.Windows.Forms.Timer;

namespace LDD
{
    /// <summary>
    /// 单一时钟：替代 Anim/Fx/Hold/Topmost/Guard 多个 Timer。
    /// 只跑一个 WinForms Timer，按当前需要动态调整间隔，避免多个 Timer
    /// 在同一 UI 线程互相抢占、重复 Invalidate，也避免高帧率 Timer 空转。
    /// </summary>
    internal sealed class UiClock : IDisposable
    {
        private readonly Timer _timer = new Timer();
        private bool _started;
        private long _lastTick;
        private int _interval = 100;

        public event Action<long, long> Tick;

        public int Interval => _interval;

        public UiClock()
        {
            _timer.Tick += OnTick;
        }

        public void Start()
        {
            if (_started) return;
            _started = true;
            _lastTick = 0;
            _timer.Interval = Math.Max(10, _interval);
            _timer.Start();
        }

        public void SetInterval(int ms)
        {
            int v = Math.Max(10, Math.Min(500, ms));
            if (_interval == v) return;
            _interval = v;
            if (_started)
            {
                // WinForms Timer 改 Interval 后，下一次触发仍可能沿用旧间隔；
                // 常驻 100ms 切到 15ms 动画时首帧会晚 100ms，看起来就是“动画
                // 起手先卡一下”。Stop/Start 让新间隔立即重新计时。
                try { _timer.Stop(); } catch { }
                _timer.Interval = v;
                try { _timer.Start(); } catch { }
            }
        }

        public void Stop()
        {
            if (!_started) return;
            _started = false;
            try { _timer.Stop(); } catch { }
            _lastTick = 0;
        }

        private void OnTick(object sender, EventArgs e)
        {
            long now = Environment.TickCount64;
            long dt = _lastTick == 0 ? 16 : Math.Max(1, Math.Min(80, now - _lastTick));
            _lastTick = now;
            try { Tick?.Invoke(now, dt); } catch { }
        }

        public void Dispose()
        {
            Stop();
            try { _timer.Dispose(); } catch { }
        }
    }
}
