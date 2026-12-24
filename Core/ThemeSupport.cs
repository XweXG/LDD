// File: Core/ThemeSupport.cs
// Namespace: LDD
using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace LDD
{
    /// <summary>
    /// 主题的运行时可用性探测。只做三件事：
    /// 1. 当前系统是不是 Windows 11（Mica 原生路径门槛）；
    /// 2. 系统是否允许透明/云母效果（远程桌面、省电模式直接降级）；
    /// 3. 本机是否装了 XG Flow（XGF low 的启用条件，未装时设置页灰置）。
    /// 所有探测都做了短缓存，设置页反复重建不会每次都扫注册表。
    /// </summary>
    internal static class ThemeSupport
    {
        private static readonly object Gate = new object();
        private static long _xgCheckedAt;
        private static bool _xgCached;
        private static string _xgDetail = "";
        private static int _winBuild;

        internal static int WindowsBuild
        {
            get
            {
                int b = Volatile.Read(ref _winBuild);
                if (b > 0) return b;
                b = Environment.OSVersion.Version.Build;
                Volatile.Write(ref _winBuild, b);
                return b;
            }
        }

        internal static bool IsWindows11 => WindowsBuild >= 22000;

        /// <summary>Windows 11 22H2 起 DWM 才正式支持 SYSTEMBACKDROP_TYPE；更老的 Win11 走自渲染。</summary>
        internal static bool IsNativeBackdropBuild => WindowsBuild >= 22621;

        internal static bool TransparencyEffects
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(
                        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    {
                        object v = k?.GetValue("EnableTransparency");
                        if (v is int i) return i != 0;
                    }
                }
                catch { }
                return true;
            }
        }

        /// <summary>
        /// 原生 Mica 只适合普通合成窗口；当前岛体是 UpdateLayeredWindow 的逐像素 alpha 窗口，
        /// DWM 的系统背景不会绘制到分层表面上，因此这里探测的是“系统能力”，渲染端还要
        /// 保留自己的材质回退，不能把 DWM 返回 0 当成已经出图。
        /// </summary>
        internal static bool NativeMicaCapable =>
            IsWindows11 && IsNativeBackdropBuild && !SystemInformation.TerminalServerSession && TransparencyEffects;

        internal static bool NativeAcrylicCapable => IsWindows11 && !SystemInformation.TerminalServerSession;

        internal static bool HasXgFlow
        {
            get
            {
                lock (Gate)
                {
                    long now = Environment.TickCount64;
                    if (_xgCheckedAt != 0 && now - _xgCheckedAt < 5000)
                        return _xgCached;

                    _xgCheckedAt = now;
                    _xgCached = ProbeXgFlow(out _xgDetail);
                    return _xgCached;
                }
            }
        }

        internal static string XgFlowDetail
        {
            get
            {
                if (!HasXgFlow) return "";
                lock (Gate) return _xgDetail;
            }
        }

        internal static void InvalidateXgFlow()
        {
            lock (Gate)
            {
                _xgCheckedAt = 0;
                _xgCached = false;
                _xgDetail = "";
            }
        }

        private static bool ProbeXgFlow(out string detail)
        {
            detail = "";
            try
            {
                foreach (string name in new[] { "XGFlow", "XG Flow" })
                {
                    try
                    {
                        Process[] ps = Process.GetProcessesByName(name);
                        if (ps.Length > 0)
                        {
                            detail = "XG Flow 正在运行";
                            foreach (var p in ps) { try { p.Dispose(); } catch { } }
                            return true;
                        }
                    }
                    catch { }
                }
            }
            catch { }

            // 便携版/绿色版不会登记卸载项，配置目录是最可靠的“已安装”痕迹。
            try
            {
                string local = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "XGFlow");
                string cfg = Path.Combine(local, "config.ini");
                if (File.Exists(cfg))
                {
                    detail = "检测到 XG Flow 配置";
                    return true;
                }
            }
            catch { }

            try
            {
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                foreach (string dir in new[]
                {
                    Path.Combine(pf, "XG Flow"),
                    Path.Combine(pf, "XGFlow"),
                    Path.Combine(pf86, "XG Flow"),
                    Path.Combine(lad, "Programs", "XG Flow"),
                    Path.Combine(lad, "Programs", "XGFlow"),
                    Path.Combine(pd, "XGFlow"),
                })
                {
                    if (File.Exists(Path.Combine(dir, "XGFlow.exe")) ||
                        File.Exists(Path.Combine(dir, "XG Flow.exe")))
                    {
                        detail = "检测到 XG Flow 安装目录";
                        return true;
                    }
                }
            }
            catch { }

            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            {
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using (var root = RegistryKey.OpenBaseKey(hive, view))
                        {
                            using (var appPaths = root.OpenSubKey(
                                @"Software\Microsoft\Windows\CurrentVersion\App Paths\XGFlow.exe"))
                            {
                                object p = appPaths?.GetValue(null);
                                if (p is string s && !string.IsNullOrWhiteSpace(s) && File.Exists(s.Trim('"')))
                                {
                                    detail = "检测到 XG Flow 注册信息";
                                    return true;
                                }
                            }

                            using (var uninstall = root.OpenSubKey(
                                @"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                            {
                                if (uninstall != null)
                                {
                                    foreach (string sub in uninstall.GetSubKeyNames())
                                    {
                                        using (var k = uninstall.OpenSubKey(sub))
                                        {
                                            string dn = k?.GetValue("DisplayName") as string;
                                            if (dn == null) continue;
                                            if (dn.IndexOf("XG Flow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                dn.IndexOf("XGFlow", StringComparison.OrdinalIgnoreCase) >= 0)
                                            {
                                                detail = "检测到 XG Flow 卸载登记：" + dn;
                                                return true;
                                            }
                                        }
                                    }
                                }
                            }

                            using (var soft = root.OpenSubKey(@"Software\XGFlow"))
                            {
                                if (soft != null)
                                {
                                    detail = "检测到 XG Flow 注册表项";
                                    return true;
                                }
                            }
                        }
                    }
                    catch { }
                }
            }

            return false;
        }
    }
}

