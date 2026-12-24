// File: Island/IslandMotion.cs
// 动画曲线的单一事实来源：旧帧淡出、新正文淡入的时间窗口只在这里定义，
// 渲染层不再各写一套 0.16/0.30/0.48，避免以后改参数时两处不同步。
using System;

namespace LDD
{
    internal static class IslandMotion
    {
        // 切卡/展开：旧整岛先随壳退，新正文在低透明度时接上。
        internal const double OldFadeEnd = 0.24;
        internal const double TextFadeInStart = 0.04;
        internal const double TextFadeInEnd = 0.26;

        internal static double SmoothStep(double edge0, double edge1, double x)
        {
            double t = Math.Max(0, Math.Min(1, (x - edge0) / Math.Max(0.0001, edge1 - edge0)));
            return t * t * (3 - 2 * t);
        }

        internal static double OldAlpha(double grow)
        {
            return 1.0 - SmoothStep(0.0, OldFadeEnd, grow);
        }

        internal static double TextAlpha(double grow)
        {
            return SmoothStep(TextFadeInStart, TextFadeInEnd, grow);
        }
    }
}

