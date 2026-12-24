// File: Island/MotionSystem.cs
// Namespace: LDD
using System;

namespace LDD
{
    /// <summary>
    /// 统一运动令牌。所有新增/重做的动效都从这里取时长与曲线，不再各自
    /// 使用 0.22/0.38 之类的魔法数；同一帧里不同元素共享同一条时基，
    /// 才能做到“壳到了、内容也到了”的无缝衔接。
    /// </summary>
    internal static class MotionToken
    {
        public const double Instant = 90;
        public const double Quick = 150;
        public const double Standard = 220;
        public const double Emphasis = 300;
        public const double Settle = 380;

        // 过渡类动效不使用回弹；只有常驻胶囊的点击/唤回允许 2% 左右的过冲。
        public const double ContentLag = 32;

        public static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);
        public static float Clamp01(float v) => v < 0 ? 0f : (v > 1 ? 1f : v);

        public static double EaseOutCubic(double t)
        {
            t = Clamp01(t);
            double u = 1 - t;
            return 1 - u * u * u;
        }

        public static double EaseInOutCubic(double t)
        {
            t = Clamp01(t);
            return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        }

        public static double EaseOutQuint(double t)
        {
            t = Clamp01(t);
            return 1 - Math.Pow(1 - t, 5);
        }

        public static double EaseOutBack(double t, double amount = 1.08)
        {
            t = Clamp01(t);
            double c = amount;
            double u = t - 1;
            return 1 + (c + 1) * u * u * u + c * u * u;
        }

        /// <summary>无过冲的临界阻尼近似，用于窗口尺寸/壳高，避免 DWM 边缘抖动。</summary>
        public static double SettleCurve(double t)
        {
            t = Clamp01(t);
            return 1 - Math.Pow(1 - t, 4);
        }

        /// <summary>帧时间归一化：掉帧时按真实时间推进，但单帧最多推进 48ms。</summary>
        public static double Step(long now, long last, double durationMs)
        {
            if (last <= 0 || now <= last) return 0;
            return Math.Min(48, now - last) / Math.Max(1.0, durationMs);
        }
    }

    /// <summary>
    /// 指数趋近的数值动画。只做“数字/进度条/电平”这类连续量，
    /// 不参与窗口几何；因此不会把布局拖成两套坐标。
    /// </summary>
    internal sealed class SmoothValue
    {
        public double Value { get; private set; }
        public double Target { get; private set; }
        public double Velocity { get; private set; }
        private bool _has;
        private long _lastMs;

        public SmoothValue(double initial = 0)
        {
            Value = initial;
            Target = initial;
            _has = true;
        }

        public bool Moving
        {
            get
            {
                double d = Target - Value;
                return Math.Abs(d) > 0.02 || Math.Abs(Velocity) > 0.02;
            }
        }

        public void Jump(double v)
        {
            Value = v;
            Target = v;
            Velocity = 0;
            _lastMs = 0;
        }

        /// <summary>设定目标；首次赋值不跳变，保证打开面板时数字从淡入起点长上去。</summary>
        public void Set(double target, bool snapIfIdle = false)
        {
            if (!_has) { Value = target; _has = true; }
            else if (snapIfIdle && Math.Abs(Target - target) < 0.01) { }
            Target = target;
        }

        public bool Snap(double target)
        {
            if (Math.Abs(Target - target) < 0.005) return false;
            Target = target;
            return true;
        }

        /// <param name="tau">响应时间常数，约等于 63% 行程所需毫秒。</param>
        public bool Step(double dtMs, double tau = 72)
        {
            if (dtMs <= 0) return Moving;
            double dt = Math.Min(48, dtMs);
            double k = 1 - Math.Exp(-dt / Math.Max(8, tau));
            double d = Target - Value;
            Value += d * k;
            Velocity = d * k / Math.Max(1, dt);
            // 静止时把亚像素尾巴收干净，避免永远差 0.1 而无法停表。
            if (Math.Abs(Target - Value) < 0.06 && Math.Abs(Velocity) < 0.004)
            {
                Value = Target;
                Velocity = 0;
                return false;
            }
            return true;
        }

        public int Int => (int)Math.Round(Value);
        public float Float => (float)Value;
    }
}
