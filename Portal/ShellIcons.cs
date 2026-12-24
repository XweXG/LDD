// File: Portal/ShellIcons.cs
// 传送门行内/投放预览用的真实文件图标。
// 之前行首只有一个 "DIR/扩展名" 文字 chip，看起来像日志行而不是“收进来的文件”。
// 这里用系统 ImageList 的 48px 图标（SHIL_EXTRALARGE），按“完整路径 → 扩展名”两级缓存，
// 150% DPI 下缩到 24/32 逻辑像素仍然清晰。
using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;

namespace LDD
{
    internal static class ShellIcons
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
        private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
            ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("shell32.dll", SetLastError = false)]
        private static extern int SHGetImageList(int iImageList, ref Guid riid, out IntPtr ppv);

        [DllImport("comctl32.dll", SetLastError = false)]
        private static extern IntPtr ImageList_GetIcon(IntPtr himl, int i, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private const uint SHGFI_ICON = 0x100;
        private const uint SHGFI_USEFILEATTRIBUTES = 0x10;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        private const int SHIL_EXTRALARGE = 2;

        private static readonly Guid IID_IImageList =
            new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");

        // 精确路径缓存（.exe/.lnk 的专属图标）与扩展名缓存（同类型文件共用一个图标）。
        private static readonly ConcurrentDictionary<string, Bitmap> _byPath =
            new ConcurrentDictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, Bitmap> _byType =
            new ConcurrentDictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        private const int MaxPathCache = 160;
        private const int MaxTypeCache = 96;

        /// <summary>取一个 48px 的真实文件图标；失败时返回 null（调用方回退到文字 chip）。</summary>
        internal static Bitmap Get(string path, bool folder)
        {
            if (string.IsNullOrEmpty(path)) return null;
            Bitmap hit;
            if (_byPath.TryGetValue(path, out hit)) return hit;

            string ext = folder ? "DIR" : (Path.GetExtension(path) ?? "").ToLowerInvariant();
            string typeKey = folder ? "DIR" : ("*" + ext);
            if (_byType.TryGetValue(typeKey, out hit))
            {
                Remember(_byPath, path, hit, MaxPathCache);
                return hit;
            }

            Bitmap fresh = LoadIcon(path, folder, out bool exact);
            if (fresh == null) return null;
            if (exact) Remember(_byPath, path, fresh, MaxPathCache);
            Remember(_byType, typeKey, fresh, MaxTypeCache);
            return fresh;
        }

        private static void Remember(ConcurrentDictionary<string, Bitmap> map, string key, Bitmap bmp, int cap)
        {
            if (map.Count >= cap)
            {
                // 只清字典不 Dispose：路径缓存与类型缓存共享同一批 Bitmap，
                // 正在绘制的对象一旦被释放会抛 InvalidArgument。
                foreach (var kv in map) map.TryRemove(kv.Key, out _);
            }
            try { map[key] = bmp; } catch { }
        }

        private static Bitmap LoadIcon(string path, bool folder, out bool exact)
        {
            exact = false;
            IntPtr hIcon = IntPtr.Zero;
            try
            {
                var info = new SHFILEINFO();
                uint attr = folder ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
                // 第一次按真实路径取（能拿到 exe/lnk 的专属图标）；路径不存在时
                // 退回“按属性取”，至少能出该扩展名的类型图标。
                SHGetFileInfo(path, attr, ref info, (uint)Marshal.SizeOf(typeof(SHFILEINFO)), SHGFI_ICON);
                if (info.hIcon != IntPtr.Zero)
                {
                    hIcon = info.hIcon;
                    exact = true;
                }
                else
                {
                    info = new SHFILEINFO();
                    SHGetFileInfo(path, attr, ref info, (uint)Marshal.SizeOf(typeof(SHFILEINFO)),
                        SHGFI_ICON | SHGFI_USEFILEATTRIBUTES);
                    if (info.hIcon == IntPtr.Zero) return null;
                    hIcon = info.hIcon;
                }

                // 直接使用 SHGetFileInfo 返回的 HICON（32px）。曾经尝试再用
                // SHGetImageList(SHIL_EXTRALARGE) 按 iIcon 换 48px 大图，但 exe 的
                // 索引在两个列表里并不对齐，换出来是“蓝色窗口”通用图标——图标
                // 正确性优先于那一点锐度。32px 在 150% DPI 下画 20 逻辑像素足够。
                using (var ico = Icon.FromHandle(hIcon))
                {
                    var src = ico.ToBitmap();
                    var dst = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(dst))
                    {
                        g.Clear(Color.Transparent);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.DrawImage(src, new Rectangle(0, 0, 32, 32));
                    }
                    return dst;
                }
            }
            catch { return null; }
            finally
            {
                if (hIcon != IntPtr.Zero) DestroyIcon(hIcon);
            }
        }
    }
}
