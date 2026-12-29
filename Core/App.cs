// File: Core/App.cs
// Namespace: LDD
using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LDD
{
    internal static class App
    {
        internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        internal const string RunName = "LDD_Island";
        internal const string AutoStartTask = "LDD_Island";

        public static IslandForm Island;
        public static bool IsAdmin;

        public static void Init()
        {
            IsAdmin = DetectAdmin();
            Log.I("LDD 启动，管理员=" + IsAdmin);
            // 暴力模式上次可能是崩溃/强杀退出的：先把残留的挂起进程和优先级
            // 还原，再做别的。这一步必须在创建任何模块之前。
            try { BrutalMode.RecoverStale(); } catch (Exception ex) { Log.W("暴力模式残留还原失败：" + ex.Message); }
            RecoverBrutalUi();
            Mods.Register("autostart", "开机自启", false);
            Mods.Register("ipc", "对外调度");
            Mods.Register("gpu", "显卡与游戏优化");
            Mods.Register("tray", "托盘");
            Mods.Register("xbox", "Xbox 模式适配（FSE）");
            try
            {
                bool fse = XboxMode.Refresh(true);
                Mods.Set("xbox", MState.Ready, fse
                    ? "FSE 活跃：系统单窗口合成会隐藏桌面悬浮层，按 Win+F11 退出后可显示"
                    : "未处于 Xbox 模式；FSE 壳层已加入游戏误判排除");
            }
            catch (Exception ex) { Mods.Set("xbox", MState.Disabled, ex.Message); }

            // 独立兼容开关：启动时只同步 XG Flow 排除名单，不重启第三方进程。
            if (CFG.C.XgFlowCompat) XgFlowCompat.Set(true);

            try { DndWatch.Start(); } catch { }
            DndWatch.Refresh();
            Island = new IslandForm();
            Log.I("[boot] Island 构造完成，即将 Show()");
            Island.ForceOffscreen();
            Island.Show();
            Island.FlushFirstFrame();
            Island.RestoreOnscreen();
            Log.I("[boot] Island.Show() 已返回");

            // 托盘/通知/音频/性能/游戏/IPC 这些初始化原来是挂在 Show() 后面的
            // 同步调用，实测要 690ms；这段时间消息泵不跑，OnShown 迟迟不触发，
            // 岛的首帧就起不来（旧版本正是靠这段空窗露出 622×585 的黑块）。
            // 改成 BeginInvoke 排队：先让消息泵把 OnShown 跑完、岛画出来，
            // 再在下一轮消息里做这些模块初始化。
            Island.BeginInvoke((Action)(() =>
            {
                try
                {
                    Tray.Init(Island);
                    Mods.Set("tray", MState.Ready);
                    Log.I("[boot] 托盘已启动");

                    AutoStartEnsure();
                    NotifyHub.Start();
                    DeviceHub.Start();
                    PhoneNotifyHub.Start();
                    AiLaunchHub.Start();
                    ExportWatch.Start();
                    ExtractHub.Start();
                    ClockHub.Start();
                    AiWatch.Start();
                    AudioHub.Start();
                    PerfHub.Start();
                    GameHub.Start();
                    Pipe.Start();
                    Mods.Set("gpu", MState.Ready, NvDrs.Available ? "NVAPI DRS 已连接，可读写驱动全局配置" : NvDrs.Status);
                }
                catch (Exception ex)
                {
                    Log.E("启动模块初始化失败：" + ex.Message);
                }
            }));
        }

        /// <summary>
        /// 暴力模式会把主题强制切黑、岛强制切隐藏。如果上次是崩溃/强杀退出的，
        /// 配置里就会留下“黑主题 + 隐藏”的状态，用户下次开机看到的是一个没有岛
        /// 的桌面。这里在创建窗口前把原主题/模式恢复回来。
        /// </summary>
        private static void RecoverBrutalUi()
        {
            try
            {
                if (!CFG.C.BrutalMode) return;
                CFG.C.BrutalMode = false;
                if (CFG.C.BrutalPrevTheme >= 0 && Enum.IsDefined(typeof(IslandTheme), CFG.C.BrutalPrevTheme))
                    CFG.C.Theme = (IslandTheme)CFG.C.BrutalPrevTheme;
                if (CFG.C.BrutalPrevMode >= 0 && Enum.IsDefined(typeof(IslandMode), CFG.C.BrutalPrevMode))
                    CFG.C.Mode = (IslandMode)CFG.C.BrutalPrevMode;
                CFG.C.BrutalPrevTheme = -1;
                CFG.C.BrutalPrevMode = -1;
                CFG.RequestSave();
                Log.I("暴力模式：检测到上次异常退出，主题/模式已恢复");
            }
            catch (Exception ex) { Log.W("暴力模式界面恢复失败：" + ex.Message); }
        }

        internal static bool DetectAdmin()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        // ---------- autostart ----------
        public static bool AutoStartEnabled()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    if (k?.GetValue(RunName) != null) return true;
            }
            catch { }
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(RunKey))
                    if (k?.GetValue(RunName) != null) return true;
            }
            catch { }
            return AutoStartTaskExists();
        }

        private static bool AutoStartTaskExists()
        {
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                psi.ArgumentList.Add("/Query");
                psi.ArgumentList.Add("/TN");
                psi.ArgumentList.Add(AutoStartTask);
                using (var p = Process.Start(psi))
                {
                    if (p == null) return false;
                    try { p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync(); } catch { }
                    if (!p.WaitForExit(1500)) { try { p.Kill(); } catch { } return false; }
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        private static bool CreateAutoStartTask(string exe)
        {
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                psi.ArgumentList.Add("/Create");
                psi.ArgumentList.Add("/TN"); psi.ArgumentList.Add(AutoStartTask);
                psi.ArgumentList.Add("/TR"); psi.ArgumentList.Add("\"" + exe + "\"");
                psi.ArgumentList.Add("/SC"); psi.ArgumentList.Add("ONLOGON");
                psi.ArgumentList.Add("/RL"); psi.ArgumentList.Add("HIGHEST");
                psi.ArgumentList.Add("/F");
                using (var p = Process.Start(psi))
                {
                    if (p == null) return false;
                    string so = p.StandardOutput.ReadToEnd();
                    string se = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(4000)) { try { p.Kill(); } catch { } return false; }
                    if (p.ExitCode == 0) return true;
                    Log.W("计划任务自启创建失败（rc=" + p.ExitCode + "）：" + (se + so).Trim().Replace("\r", " ").Replace("\n", " "));
                    return false;
                }
            }
            catch (Exception ex)
            {
                Log.W("计划任务自启创建异常：" + ex.Message);
                return false;
            }
        }

        private static void DeleteAutoStartTask()
        {
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                psi.ArgumentList.Add("/Delete");
                psi.ArgumentList.Add("/TN"); psi.ArgumentList.Add(AutoStartTask);
                psi.ArgumentList.Add("/F");
                using (var p = Process.Start(psi))
                {
                    if (p == null) return;
                    try { p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync(); } catch { }
                    if (!p.WaitForExit(2000)) { try { p.Kill(); } catch { } }
                }
            }
            catch { }
        }

        public static void AutoStartEnsure()
        {
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            if (!CFG.C.AutoStart)
            {
                // 关闭自启：HKCU/HKLM Run 与计划任务都清掉，避免旧版残留继续拉起。
                DeleteAutoStartTask();
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                        k?.DeleteValue(RunName, false);
                }
                catch { }
                try
                {
                    using (var k = Registry.LocalMachine.OpenSubKey(RunKey, true))
                        k?.DeleteValue(RunName, false);
                }
                catch { }
                Mods.Set("autostart", MState.Ready);
                return;
            }

            // 管理员运行时优先注册“登录时以最高权限运行”的计划任务：
            // 这样开机自启的 LDD 直接带管理员令牌，DXGI/PresentMon 帧率捕获可用，且不弹 UAC。
            if (IsAdmin && CreateAutoStartTask(exe))
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                        k?.DeleteValue(RunName, false);
                }
                catch { }
                try
                {
                    using (var k = Registry.LocalMachine.OpenSubKey(RunKey, true))
                        k?.DeleteValue(RunName, false);
                }
                catch { }
                Mods.Set("autostart", MState.Ready, "计划任务（管理员，无 UAC）");
                return;
            }

            // 普通权限回退 HKCU：普通用户权限即可生效。
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (k == null) throw new InvalidOperationException("HKCU Run 键不可写");
                    k.SetValue(RunName, "\"" + exe + "\"");
                }
                Mods.Set("autostart", MState.Ready, "HKCU 当前用户");
                return;
            }
            catch (Exception ex)
            {
                Log.W("HKCU 自启写入失败：" + ex.Message);
            }

            // 只有管理员才回退 HKLM；普通用户不把状态标成 Faulted，避免设置页误报。
            if (IsAdmin)
            {
                try
                {
                    using (var k = Registry.LocalMachine.OpenSubKey(RunKey, true))
                    {
                        if (k == null) throw new InvalidOperationException("HKLM Run 键不可写");
                        k.SetValue(RunName, "\"" + exe + "\"");
                    }
                    Mods.Set("autostart", MState.Ready, "HKLM 所有用户");
                    return;
                }
                catch (Exception ex)
                {
                    Mods.Set("autostart", MState.Faulted, ex.Message);
                    Log.E("自启设置失败：" + ex.Message);
                    return;
                }
            }

            Mods.Set("autostart", MState.Disabled, "HKCU 自启写入失败，请检查安全软件");
        }

        // ---------- lifecycle ----------
        public static void Quit()
        {
            Log.I("程序退出，开始回滚");
            // 每个模块单独兜底：任何一个 Stop 抛异常都不能跳过后面的清理。
            // 暴力模式必须最先停：它压着几百个进程的优先级和一堆挂起，
            // 一旦后面某步把主线程卡住，这些进程就再也没机会被还原。
            SafeStop("Brutal", BrutalMode.Stop);
            SafeStop("Perf", PerfHub.Stop);
            SafeStop("Audio", AudioHub.Stop);
            SafeStop("Notify", NotifyHub.Stop);
            SafeStop("PhoneNotify", PhoneNotifyHub.Stop);
            SafeStop("DeviceHub", DeviceHub.Stop);
            SafeStop("Game", GameHub.Stop);
            SafeStop("AiLaunch", AiLaunchHub.Stop);
            SafeStop("ExportWatch", ExportWatch.Stop);
            SafeStop("Extract", ExtractHub.Stop);
            SafeStop("Clock", ClockHub.Stop);
            SafeStop("AiWatch", AiWatch.Stop);
            SafeStop("Pipe", Pipe.Stop);

            try { UI.CloseAll(); } catch (Exception ex) { Log.W("关闭窗口失败：" + ex.Message); }
            try { CFG.Flush(); } catch (Exception ex) { Log.E("配置落盘失败：" + ex.Message); }
            try { Tray.Dispose(); } catch (Exception ex) { Log.W("托盘释放失败：" + ex.Message); }
            try { if (Island != null && !Island.IsDisposed) Island.Dispose(); } catch { }
            Application.Exit();
        }

        private static void SafeStop(string name, Action action)
        {
            try { action(); }
            catch (Exception ex) { Log.W(name + " 停止失败：" + ex.Message); }
        }

        public static void Restart()
        {
            try
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                Process.Start(new ProcessStartInfo(exe, "--restart") { UseShellExecute = true });
            }
            catch (Exception ex) { Log.E("重启失败：" + ex.Message); }
            Quit();
        }

        public static void RelaunchAsAdmin()
        {
            try
            {
                string exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule.FileName;
                int oldPid = Process.GetCurrentProcess().Id;

                // 先放一个普通权限的看门狗，再拉起 UAC。这样即使管理员实例
                // 启动阶段失败，旧实例退出后也会自动补回一个普通实例。
                try
                {
                    Process.Start(new ProcessStartInfo(exe, "--watchdog " + oldPid)
                    {
                        UseShellExecute = true,
                        WorkingDirectory = Path.GetDirectoryName(exe)
                    });
                }
                catch (Exception ex) { Log.W("提权看门狗启动失败：" + ex.Message); }

                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    Arguments = "--restart",
                    WorkingDirectory = Path.GetDirectoryName(exe)
                };
                var p = Process.Start(psi);
                Thread.Sleep(1200);
                bool earlyExit = p == null;
                try { if (p != null) earlyExit = p.HasExited; } catch { }
                if (earlyExit)
                {
                    Log.E("管理员实例未能启动，保留当前实例");
                    MessageBox.Show("管理员实例启动失败，已继续使用当前普通实例。", "LDD",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                Quit();
            }
            catch (Exception ex)
            {
                Log.W("提权重启被取消或失败：" + ex.Message);
                MessageBox.Show("未能获得管理员权限，程序继续以普通权限运行。", "LDD",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }

    internal static class UI
    {
        private static SettingsForm _settings;
        private static DebugForm _debug;
        private static System.Threading.Timer _settingsKeeper;

        public static void OpenSettings()
        {
            if (_settings == null || _settings.IsDisposed)
            {
                _settings = new SettingsForm();
                _settings.Owner = null;
            }
            _settings.Show();
            if (_settings.WindowState == FormWindowState.Minimized) _settings.WindowState = FormWindowState.Normal;
            // 小屏幕/缩放下设置窗默认可能落到屏幕外，右边被裁掉一截；这里以
            // 灵动岛右边缘为锚点，让设置窗右边缘与岛对齐，再夹到工作区。
            try
            {
                var anchor = App.Island != null ? App.Island.Bounds : new Rectangle(0, 0, 1280, 720);
                int x = anchor.Right - _settings.Width;
                int y = anchor.Bottom + 8;
                x = Math.Max(8, x);
                y = Math.Max(8, y);
                var wa = Screen.FromControl(_settings).WorkingArea;
                // Screen 在 150% 缩放下可能返回逻辑尺寸，只用它兜底真正的负坐标；
                // 右边缘优先贴着岛，避免再次出现“设置右边被裁掉”。
                if (x + _settings.Width > wa.Right - 8)
                    x = Math.Max(8, wa.Right - _settings.Width - 8);
                if (y + _settings.Height > wa.Bottom - 8)
                    y = Math.Max(8, wa.Bottom - _settings.Height - 8);
                _settings.Location = new Point(x, y);
            }
            catch { }
            try { Nat.ShowWindow(_settings.Handle, 9); } catch { }
            _settings.Activate();
            _settings.BringToFront();
            try
            {
                // 打开瞬间临时到 TOPMOST，保证在浏览器/游戏全屏窗口前面能被看见；
                // 220ms 后立刻降回普通窗口。这样既不会“永远置顶”，也不会出现
                // 点了设置但被 Bilibili 等前台窗口完全盖住、用户以为没打开。
                Nat.SetWindowPos(_settings.Handle, Nat.HWND_TOPMOST, 0, 0, 0, 0,
                    Nat.SWP_NOMOVE | Nat.SWP_NOSIZE | Nat.SWP_NOACTIVATE);
                _settings.Activate();
                _settings.BringToFront();
                Nat.SetForegroundWindow(_settings.Handle);
                var demote = new System.Windows.Forms.Timer { Interval = 220 };
                demote.Tick += (s, e) =>
                {
                    demote.Stop();
                    try
                    {
                        if (_settings != null && !_settings.IsDisposed)
                            Nat.SetWindowPos(_settings.Handle, Nat.HWND_NOTOPMOST, 0, 0, 0, 0,
                                Nat.SWP_NOMOVE | Nat.SWP_NOSIZE | Nat.SWP_NOACTIVATE);
                    }
                    catch { }
                    demote.Dispose();
                };
                demote.Start();
            }
            catch { }
            try { _settingsKeeper?.Dispose(); } catch { }
            _settingsKeeper = new System.Threading.Timer(_ =>
            {
                var f = _settings;
                try
                {
                    if (f == null || f.IsDisposed || !f.IsHandleCreated || f.UserMinimizing) return;
                    bool iconic = Nat.IsIconic(f.Handle);
                    bool visible = Nat.IsWindowVisible(f.Handle);
                    if (!iconic && visible) return;
                    f.BeginInvoke(new Action(f.RecoverFromMinimize));
                }
                catch { }
            }, null, 350, 350);
        }

        public static void GoSettingsPage(int idx)
        {
            OpenSettings();
            try { _settings?.GoPage(idx); } catch { }
        }

        public static void OpenDebug()
        {
            if (_debug == null || _debug.IsDisposed) _debug = new DebugForm();
            _debug.Show();
            _debug.Activate();
        }

        /// <summary>统一收掉设置/调试窗和设置窗恢复定时器，避免退出后 Timer 还持有窗体。</summary>
        public static void CloseAll()
        {
            try { _settingsKeeper?.Dispose(); } catch { }
            _settingsKeeper = null;
            try { if (_settings != null && !_settings.IsDisposed) _settings.Close(); } catch { }
            try { if (_debug != null && !_debug.IsDisposed) _debug.Close(); } catch { }
            _settings = null;
            _debug = null;
        }
    }
}
