// File: Themes/ThemePalette.cs
// Namespace: LDD
using System.Drawing;

namespace LDD
{
    /// <summary>
    /// 四主题唯一取色/取材质入口。
    /// 枚举数值保持 Black=0 / Mica=1 / Gaussian=2 / XgfLow=3：
    /// 旧的 2（液态玻璃）会自然迁移成高斯模糊，旧配置不需要额外写迁移代码。
    /// </summary>
    internal static class ThemePalette
    {
        /// <summary>设置页展示顺序：高斯模糊 → 微软云母 → 纯黑 → XGF low。</summary>
        internal static readonly IslandTheme[] Order =
        {
            IslandTheme.Gaussian, IslandTheme.Mica, IslandTheme.Black, IslandTheme.XgfLow
        };

        internal static int IndexOf(IslandTheme theme)
        {
            for (int i = 0; i < Order.Length; i++)
                if (Order[i] == theme) return i;
            return 0;
        }

        internal static IslandTheme At(int index)
        {
            if (index < 0 || index >= Order.Length) return IslandTheme.Gaussian;
            return Order[index];
        }

        internal static bool IsAvailable(IslandTheme theme)
        {
            return theme != IslandTheme.XgfLow || ThemeSupport.HasXgFlow;
        }

        internal static bool IsLowCost(IslandTheme theme) => theme == IslandTheme.XgfLow;

        /// <summary>需要采岛背后的桌面：高斯模糊始终需要，Mica 仅在 Win11 上取壁纸色调。</summary>
        internal static bool UsesBackdrop(IslandTheme theme)
        {
            return theme == IslandTheme.Gaussian ||
                   (theme == IslandTheme.Mica && ThemeSupport.IsWindows11);
        }

        internal static bool UsesGaussianBlur(IslandTheme theme) => theme == IslandTheme.Gaussian;

        /// <summary>
        /// 卡面材质层叠加强度。底色只来自桌面“取色”（不搬画面），
        /// 所以要给足比例，岛才真的染上背后的色；shade 仍负责兜住文字对比。
        /// </summary>
        internal static float MaterialOverlay(IslandTheme theme)
        {
            switch (theme)
            {
                case IslandTheme.Gaussian: return 0.92f;
                case IslandTheme.Mica: return 0.48f;
                case IslandTheme.XgfLow: return 0.26f;
                default: return 0f;
            }
        }

        /// <summary>卡片最终叠加的深色不透明度。卡片必须完全不透字，材质层次由 finish 承担。</summary>
        internal static int CardAlpha(IslandTheme theme)
        {
            switch (theme)
            {
                case IslandTheme.Gaussian: return 255;
                case IslandTheme.Mica: return 230;
                case IslandTheme.XgfLow: return 180;
                default: return 255;
            }
        }

        internal static (Color Top, Color Bottom) Shade(IslandTheme theme, int alpha = 255)
        {
            int a = alpha < 0 ? 0 : (alpha > 255 ? 255 : alpha);
            switch (theme)
            {
                case IslandTheme.Black: return (Color.FromArgb(a, 15, 15, 18), Color.FromArgb(a, 4, 4, 7));
                case IslandTheme.Mica: return (Color.FromArgb(a, 54, 60, 72), Color.FromArgb(a, 18, 22, 29));
                case IslandTheme.XgfLow: return (Color.FromArgb(a, 14, 16, 20), Color.FromArgb(a, 5, 6, 8));
                default: return (Color.FromArgb(a, 30, 35, 46), Color.FromArgb(a, 12, 15, 21));
            }
        }

        internal static Color Edge(IslandTheme theme)
        {
            switch (theme)
            {
                case IslandTheme.Black: return Color.FromArgb(34, 238, 242, 248);
                case IslandTheme.Mica: return Color.FromArgb(92, 214, 218, 228);
                case IslandTheme.XgfLow: return Color.FromArgb(54, 132, 146, 156);
                default: return Color.FromArgb(96, 176, 208, 236);
            }
        }

        internal static Color Base(IslandTheme theme)
        {
            switch (theme)
            {
                case IslandTheme.Black: return Color.FromArgb(11, 11, 12);
                case IslandTheme.Mica: return Color.FromArgb(16, 17, 21);
                case IslandTheme.XgfLow: return Color.FromArgb(8, 9, 12);
                default: return Color.FromArgb(9, 12, 18);
            }
        }

        internal static (Color Top, Color Bottom) MaterialShade(IslandTheme theme)
        {
            switch (theme)
            {
                case IslandTheme.Black:
                    return (Color.FromArgb(16, 16, 17), Color.FromArgb(7, 7, 8));
                case IslandTheme.Mica:
                    // 原生 Mica 是壁纸染色 + 轻微磨砂；分层窗口回退保持同样的半透明层次。
                    return (Color.FromArgb(100, 78, 86, 104), Color.FromArgb(146, 34, 39, 50));
                case IslandTheme.XgfLow:
                    // XG Flow 的低开销档：不叠噪点/柔光，只留最薄的一层石墨色。
                    return (Color.FromArgb(112, 20, 24, 30), Color.FromArgb(146, 6, 8, 10));
                default:
                    // 高斯模糊：让下面的真实模糊层透出来，再用冷灰收一下亮度，保证文字可读。
                    return (Color.FromArgb(112, 40, 45, 56), Color.FromArgb(160, 8, 10, 15));
            }
        }

        internal static string Name(IslandTheme theme)
        {
            switch (theme)
            {
                case IslandTheme.Black: return "纯黑";
                case IslandTheme.Mica: return "微软云母";
                case IslandTheme.XgfLow: return "XGF low";
                default: return "高斯模糊";
            }
        }

        internal static string ShortName(IslandTheme theme) => Name(theme);

        internal static string Description(IslandTheme theme)
        {
            switch (theme)
            {
                case IslandTheme.Black: return "不透明纯黑，最低画质波动";
                case IslandTheme.Mica: return ThemeSupport.IsWindows11
                    ? "Win11 云母色 + 桌面染色"
                    : "非 Win11：LDD 自渲染云母";
                case IslandTheme.XgfLow: return ThemeSupport.HasXgFlow
                    ? "XG Flow 低开销兼容档"
                    : "未安装 XG Flow，不可用";
                default: return "桌面取色 + 冷调玻璃底";
            }
        }
    }
}


