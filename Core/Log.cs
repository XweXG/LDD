// File: Core/Log.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LDD
{
    internal static class Log
    {
        private static readonly object _lock = new object();
        private static readonly LinkedList<string> _ring = new LinkedList<string>();
        private static StreamWriter _writer;
        private static DateTime _day = DateTime.MinValue;

        public static event Action<string> Added;

        public static IReadOnlyList<string> Snapshot()
        {
            lock (_lock) return new List<string>(_ring);
        }

        public static void I(string msg) => Write("I", msg);
        public static void W(string msg) => Write("W", msg);
        public static void E(string msg) => Write("E", msg);

        private static void Write(string level, string msg)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff") + " [" + level + "] " + msg;
            lock (_lock)
            {
                _ring.AddLast(line);
                while (_ring.Count > 2000) _ring.RemoveFirst();
                try
                {
                    if (_writer == null || _day != DateTime.Today)
                    {
                        _writer?.Dispose();
                        _day = DateTime.Today;
                        _writer = new StreamWriter(Path.Combine(CFG.Dir, "LDD.log"), true, Encoding.UTF8);
                        _writer.AutoFlush = true;
                    }
                    _writer.WriteLine(DateTime.Now.ToString("yyyy-MM-dd ") + line);
                }
                catch { }
            }
            try { Added?.Invoke(line); } catch { }
        }
    }
}
