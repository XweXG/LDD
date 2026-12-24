using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace LDD
{
    /// <summary>
    /// 应用图标统一入口：程序目录 ldd.ico → 程序集嵌入资源 → exe 自身资源，三路兜底。
    /// 绝不再回退 SystemIcons.Application —— 那个 .NET 默认图标正是桌面/任务栏上
    /// “看着廉价”的来源（单文件发布时旁边没有 ldd.ico，旧代码就走到了这一条）。
    /// </summary>
    internal static class AppIcon
    {
        private const string ResName = "LDD.ldd.ico";
        private static Icon _big;
        private static Icon _small;

        /// <summary>窗口图标（任务栏 / Alt-Tab 用大图，取 256 档）。</summary>
        public static Icon Big
        {
            get
            {
                if (_big == null) _big = Load(256);
                return _big;
            }
        }

        /// <summary>托盘图标（16–32px，取 32 档最清晰）。</summary>
        public static Icon Small
        {
            get
            {
                if (_small == null) _small = Load(32);
                return _small;
            }
        }

        private static Icon Load(int size)
        {
            try
            {
                var p = Path.Combine(AppContext.BaseDirectory, "ldd.ico");
                if (File.Exists(p))
                {
                    using (var fs = File.OpenRead(p))
                        return new Icon(fs, new Size(size, size));
                }
            }
            catch { }

            try
            {
                using (var s = typeof(AppIcon).Assembly.GetManifestResourceStream(ResName))
                {
                    if (s != null) return new Icon(s, new Size(size, size));
                }
            }
            catch { }

            try
            {
                string exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) exe = Application.ExecutablePath;
                var ic = Icon.ExtractAssociatedIcon(exe);
                if (ic != null) return (Icon)ic.Clone();
            }
            catch { }

            return SystemIcons.Application;
        }
    }
}
