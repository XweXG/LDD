// File: Core/Mods.cs
// Namespace: LDD
using System;
using System.Collections.Generic;

namespace LDD
{
    internal enum MState { Ready, Disabled, Faulted }

    internal class ModInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public MState State { get; set; } = MState.Ready;
        public string Reason { get; set; } = "";
        public bool RequiresAdmin { get; set; }
    }

    internal static class Mods
    {
        private static readonly Dictionary<string, ModInfo> _map = new Dictionary<string, ModInfo>();
        private static readonly object _subGate = new object();
        private static readonly List<Action<string, object>> _subscribers = new List<Action<string, object>>();

        public static event Action<ModInfo> Changed;

        public static void Register(string id, string name, bool requiresAdmin = false)
        {
            _map[id] = new ModInfo { Id = id, Name = name, RequiresAdmin = requiresAdmin };
        }

        public static IReadOnlyDictionary<string, ModInfo> All => _map;

        public static ModInfo Get(string id) => _map.TryGetValue(id, out var m) ? m : null;

        public static bool IsReady(string id) => Get(id)?.State == MState.Ready;

        public static void Set(string id, MState state, string reason = "")
        {
            var m = _map.TryGetValue(id, out var x) ? x : null;
            if (m == null) return;
            if (m.State == state && m.Reason == reason) return;
            m.State = state;
            m.Reason = reason ?? "";
            Log.I("模块 " + id + " -> " + state + (string.IsNullOrEmpty(reason) ? "" : "（" + reason + "）"));
            try { Changed?.Invoke(m); } catch { }
        }

        public static void Fault(string id, Exception ex)
        {
            Log.E("模块 " + id + " 异常：" + ex.Message);
            Set(id, MState.Faulted, ex.Message);
        }

        /// <summary>
        /// 事件总线改成多订阅者。原来 Mods.Bus 只能挂一个委托，岛窗口重建/调试窗
        /// 接管时容易把唯一的接收者覆盖掉；现在订阅返回 IDisposable，可精确退订。
        /// </summary>
        public static IDisposable Subscribe(Action<string, object> handler)
        {
            if (handler == null) return null;
            lock (_subGate) _subscribers.Add(handler);
            return new Subscription(handler);
        }

        public static void Raise(string kind, object payload)
        {
            Action<string, object>[] snapshot;
            lock (_subGate)
            {
                if (_subscribers.Count == 0) return;
                snapshot = new Action<string, object>[_subscribers.Count];
                _subscribers.CopyTo(snapshot);
            }
            foreach (var handler in snapshot)
            {
                try { handler(kind, payload); }
                catch (Exception ex) { Log.E("事件派发异常 " + kind + "：" + ex.Message); }
            }
        }

        public static bool Guard(string id, Action action)
        {
            try { action(); return true; }
            catch (Exception ex) { Fault(id, ex); return false; }
        }

        private sealed class Subscription : IDisposable
        {
            private Action<string, object> _handler;
            internal Subscription(Action<string, object> handler) { _handler = handler; }
            public void Dispose()
            {
                var h = _handler;
                if (h == null) return;
                _handler = null;
                lock (_subGate)
                {
                    for (int i = _subscribers.Count - 1; i >= 0; i--)
                        if (_subscribers[i] == h) _subscribers.RemoveAt(i);
                }
            }
        }
    }
}
