// File: Perf/MemClean.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LDD
{
    internal class CleanStat
    {
        public long Mb;
        public int Count;
        public bool Done;
        public string Note = "";
    }

    internal static class MemClean
    {
        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);

        [DllImport("psapi.dll")]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_SET_QUOTA = 0x0100;

        private static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Idle", "Registry", "Memory Compression", "csrss", "wininit", "services",
            "lsass", "smss", "winlogon", "dwm", "fontdrvhost", "audiodg", "explorer", "LDD",
            "TrustedInstaller", "MsMpEng", "SecurityHealthService", "WUDFHost"
        };

        public static CleanStat Run()
        {
            var stat = new CleanStat { Done = true };
            var self = Process.GetCurrentProcess().Id;
            uint fg = 0;
            try
            {
                var fh = Nat.GetForegroundWindow();
                Nat.GetWindowThreadProcessId(fh, out fg);
            }
            catch { }

            int scanned = 0;
            var list = Process.GetProcesses();
            foreach (var p in list)
            {
                try
                {
                    if (p.Id <= 4 || p.Id == self || (uint)p.Id == fg) continue;
                    if (Skip.Contains(p.ProcessName)) continue;
                    long before = p.WorkingSet64;
                    if (before < 80L * 1024 * 1024) continue;
                    if (scanned >= 40) break;
                    scanned++;

                    IntPtr h = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_SET_QUOTA, false, p.Id);
                    if (h == IntPtr.Zero) continue;
                    bool ok = false;
                    try { ok = EmptyWorkingSet(h); }
                    finally { CloseHandle(h); }
                    if (!ok) continue;

                    p.Refresh();
                    long after = p.WorkingSet64;
                    long freed = before - after;
                    if (freed > 0)
                    {
                        stat.Mb += freed / (1024 * 1024);
                        stat.Count++;
                    }
                }
                catch { }
            }
            stat.Note = "扫描 " + scanned + " 个占用较大的进程";
            Log.I("内存清理：释放 " + stat.Mb + " MB / " + stat.Count + " 个进程（" + stat.Note + "）");
            return stat;
        }
    }
}
