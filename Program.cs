// File: Program.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace LDD
{
    internal static class Program
    {
        private static Mutex _mutex;

        [STAThread]
        private static void Main(string[] args)
        {
            int watchdogPid = 0;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Equals("--watchdog", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    int.TryParse(args[i + 1], out watchdogPid);
            }
            if (watchdogPid > 0)
            {
                RunWatchdog(watchdogPid);
                return;
            }

            bool takeover = false;
            foreach (var a in args)
                if (a.Equals("--restart", StringComparison.OrdinalIgnoreCase) || a.Equals("--takeover", StringComparison.OrdinalIgnoreCase))
                    takeover = true;

            // 旧实例重启时，新实例可能先于旧实例退出就启动。若直接判断“已有实例”
            // 就退出，会出现“点了提权重启，旧窗口没了，新窗口也没起来”。
            // --restart 专门等待旧实例释放 Global 互斥体，再接管。
            int waitMs = takeover ? 20000 : 0;
            long start = Environment.TickCount64;
            bool created = false;
            while (true)
            {
                try
                {
                    _mutex = new Mutex(true, "Global\\LDD_Island_Mutex", out created);
                }
                catch (Exception ex)
                {
                    created = false;
                    _mutex = null;
                    Log.W("互斥体创建失败，稍后重试：" + ex.Message);
                }
                if (created) break;
                try { _mutex?.Dispose(); } catch { }
                _mutex = null;
                if (!takeover || Environment.TickCount64 - start >= waitMs) break;
                Thread.Sleep(100);
            }
            if (!created)
            {
                // 第二实例不弹窗、不驻留：唤醒已运行的实例并安静退出
                Pipe.SendOnce("show");
                return;
            }

            // 普通权限启动且开启了游戏卡片：主动请求一次管理员权限。
            // 帧率采集（DXGI ETW / PresentMon）必须管理员令牌；如果取消 UAC 就继续普通权限运行。
            bool noElevate = false;
            foreach (var a in args) if (a.Equals("--no-elevate", StringComparison.OrdinalIgnoreCase)) noElevate = true;
            if (!noElevate && CFG.C.GameWidget && !App.DetectAdmin())
            {
                Log.I("启动权限：普通权限且游戏卡片开启，尝试以管理员身份重启以启用帧率采集");
                if (TryAutoElevate())
                {
                    try { _mutex.ReleaseMutex(); _mutex.Dispose(); } catch { }
                    return;
                }
                Log.W("自动提权未完成（取消 UAC 或启动失败），继续以普通权限启动");
            }

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Application.ThreadException += (s, e) => Log.E("UI 线程异常：" + e.Exception.Message);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.E("未处理异常：" + (e.ExceptionObject as Exception)?.Message);

            try
            {
                App.Init();
                foreach (var a in args)
                {
                    if (a.Equals("--settings", StringComparison.OrdinalIgnoreCase)) UI.OpenSettings();
                    if (a.Equals("--debug", StringComparison.OrdinalIgnoreCase)) UI.OpenDebug();
                }
                Application.Run();
            }
            catch (Exception ex)
            {
                Log.E("启动失败：" + ex);
                MessageBox.Show("LDD 启动失败：" + ex.Message, "LDD", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                try { _mutex.ReleaseMutex(); } catch { }
            }
        }

        private static bool TryAutoElevate()
        {
            try
            {
                string exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule.FileName;
                var psi = new ProcessStartInfo(exe, "--restart")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = Path.GetDirectoryName(exe)
                };
                var p = Process.Start(psi);
                if (p == null) return false;
                long t0 = Environment.TickCount64;
                while (Environment.TickCount64 - t0 < 2500)
                {
                    Thread.Sleep(100);
                    try { if (p.HasExited) return false; } catch { return true; }
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.I("自动提权被取消或失败：" + ex.Message);
                return false;
            }
        }

        // 提权重启的看门狗：旧实例退出后持续观察管理员实例，而不是 3 秒看
        // 一眼进程名就下结论。管理员进程可能起来几秒后才因初始化失败退出；
        // 只要 20 秒内没有稳定存活的实例，就补启一个普通实例兜底。
        private static void RunWatchdog(int oldPid)
        {
            bool oldExited;
            try
            {
                var old = Process.GetProcessById(oldPid);
                oldExited = old.WaitForExit(60000);
            }
            catch { oldExited = true; }
            if (!oldExited) return;

            string exe = Environment.ProcessPath ?? Application.ExecutablePath;
            if (!File.Exists(exe)) return;
            int self = Process.GetCurrentProcess().Id;
            long start = Environment.TickCount64;
            int pipeStable = 0;
            int noneTicks = 0;
            int stalledTicks = 0;
            var alivePids = new List<int>();

            while (Environment.TickCount64 - start < 70000)
            {
                bool otherAlive = false;
                alivePids.Clear();
                try
                {
                    foreach (var p in Process.GetProcessesByName("LDD"))
                    {
                        if (p.Id == self || p.Id == oldPid) continue;
                        try
                        {
                            if (!p.HasExited) { otherAlive = true; alivePids.Add(p.Id); }
                        }
                        catch { }
                    }
                }
                catch { }

                // get-ui 能返回说明新实例的 App/Island/IPC 都已经真正跑起来，
                // 不是只有一个卡在启动阶段的空进程。
                bool pipeOk = false;
                if (otherAlive)
                {
                    try { pipeOk = Pipe.SendOnce("get-ui", 500) != null; } catch { }
                }

                if (otherAlive && pipeOk)
                {
                    pipeStable++;
                    noneTicks = 0;
                    stalledTicks = 0;
                    if (pipeStable >= 20)
                    {
                        Log.I("提权重启看门狗：管理员实例已稳定运行");
                        return;
                    }
                }
                else
                {
                    pipeStable = 0;
                    if (!otherAlive) noneTicks++;
                    else noneTicks = 0;
                    stalledTicks = (otherAlive && !pipeOk) ? stalledTicks + 1 : 0;
                }

                // 进程还活着但 25 秒都不肯开 IPC：典型是管理员实例卡在初始化，
                // 同时占着单实例互斥体。结束这些僵死实例，再补一个普通实例。
                if (stalledTicks >= 25)
                {
                    foreach (int pid in alivePids)
                    {
                        try
                        {
                            var p = Process.GetProcessById(pid);
                            p.Kill();
                            p.WaitForExit(3000);
                        }
                        catch { }
                    }
                    Thread.Sleep(800);
                    try
                    {
                        Process.Start(new ProcessStartInfo(exe)
                        {
                            UseShellExecute = true,
                            Arguments = "--no-elevate",
                            WorkingDirectory = Path.GetDirectoryName(exe)
                        });
                        Log.W("提权重启看门狗：管理员实例无响应，已清理并补启普通实例");
                    }
                    catch (Exception ex) { Log.E("看门狗清理后补启失败：" + ex.Message); }
                    return;
                }

                // 旧实例退出后 6 秒仍没有任何 LDD 进程，立即补普通实例。
                if (noneTicks >= 6)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(exe)
                        {
                            UseShellExecute = true,
                            Arguments = "--no-elevate",
                            WorkingDirectory = Path.GetDirectoryName(exe)
                        });
                        Log.W("提权重启看门狗：未发现存活实例，已补启普通实例");
                    }
                    catch (Exception ex)
                    {
                        Log.E("提权重启看门狗补启失败：" + ex.Message);
                    }
                    return;
                }
                Thread.Sleep(1000);
            }

            // 70 秒还没有稳定实例，最后再补一次普通实例。
            try
            {
                Process.Start(new ProcessStartInfo(exe)
                {
                    UseShellExecute = true,
                    Arguments = "--no-elevate",
                    WorkingDirectory = Path.GetDirectoryName(exe)
                });
                Log.W("提权重启看门狗：超时兜底，已补启普通实例");
            }
            catch (Exception ex)
            {
                Log.E("提权重启看门狗超时兜底失败：" + ex.Message);
            }
        }
    }
}
