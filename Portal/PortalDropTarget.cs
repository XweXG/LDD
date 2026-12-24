// File: Portal/PortalDropTarget.cs
// 传送门的 OLE 拖放接收端。
// 只靠 DragAcceptFiles 的 WM_DROPFILES，拖动过程中窗口是完全无感的——文件悬在岛上
// 也没有任何反馈，松手前用户不知道这里能不能放。注册 IDropTarget 后就能拿到
// DragEnter / DragOver / DragLeave，岛可以在文件悬停的瞬间“张开”，松手才真正收。
//
// ui174：DragOver 的屏幕坐标 pt 现在会实时回传给岛。岛的边缘要跟着指针“鼓包/滑动”，
// 靠的就是这个坐标；之前 pt 被直接丢掉，所以只能做“整卡亮个边”的静态反馈。
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace LDD
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct PointL
    {
        public int X;
        public int Y;
    }

    [ComVisible(true)]
    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IOleDropTarget
    {
        void DragEnter([MarshalAs(UnmanagedType.Interface)] System.Runtime.InteropServices.ComTypes.IDataObject data,
            uint keyState, PointL pt, ref uint effect);
        void DragOver(uint keyState, PointL pt, ref uint effect);
        void DragLeave();
        void Drop([MarshalAs(UnmanagedType.Interface)] System.Runtime.InteropServices.ComTypes.IDataObject data,
            uint keyState, PointL pt, ref uint effect);
    }

    [ComVisible(true)]
    internal sealed class PortalDropTarget : IOleDropTarget
    {
        private const short CF_HDROP = 15;
        private const uint DROPEFFECT_COPY = 1;
        private const uint DROPEFFECT_NONE = 0;

        private readonly Func<bool> _wantsDrop;              // 传送门开着、且不是自己在拖出
        private readonly Action<string[], PointL> _hover;    // 悬停进入（路径 + 屏幕坐标）
        private readonly Action<PointL> _move;               // 悬停移动（屏幕坐标）
        private readonly Action _leave;                      // 离开
        private readonly Action<string[]> _drop;             // 松手

        internal PortalDropTarget(Func<bool> wantsDrop, Action<string[], PointL> hover,
            Action<PointL> move, Action leave, Action<string[]> drop)
        {
            _wantsDrop = wantsDrop;
            _hover = hover;
            _move = move;
            _leave = leave;
            _drop = drop;
        }

        public void DragEnter(System.Runtime.InteropServices.ComTypes.IDataObject data, uint keyState, PointL pt, ref uint effect)
        {
            effect = DROPEFFECT_NONE;
            Log.I("OLE DragEnter wants=" + _wantsDrop() + " pt=" + pt.X + "," + pt.Y);
            if (!_wantsDrop()) return;
            var paths = ReadPaths(data);
            Log.I("OLE DragEnter paths=" + (paths == null ? "null" : paths.Length.ToString()));
            if (paths == null || paths.Length == 0) return;
            effect = DROPEFFECT_COPY;
            try { _hover(paths, pt); } catch { }
        }

        public void DragOver(uint keyState, PointL pt, ref uint effect)
        {
            effect = _wantsDrop() ? DROPEFFECT_COPY : DROPEFFECT_NONE;
            // 指针坐标必须每帧回传：岛的边缘鼓包是“跟着文件走”的，
            // 只在进入时给一次点，后面就变成一张静止的贴图。
            if (effect == DROPEFFECT_COPY) { try { _move(pt); } catch { } }
        }

        public void DragLeave()
        {
            Log.I("OLE DragLeave");
            try { _leave(); } catch { }
        }

        public void Drop(System.Runtime.InteropServices.ComTypes.IDataObject data, uint keyState, PointL pt, ref uint effect)
        {
            effect = DROPEFFECT_NONE;
            Log.I("OLE Drop wants=" + _wantsDrop() + " pt=" + pt.X + "," + pt.Y);
            if (!_wantsDrop()) { try { _leave(); } catch { } return; }
            var paths = ReadPaths(data);
            Log.I("OLE Drop paths=" + (paths == null ? "null" : paths.Length.ToString()));
            if (paths == null || paths.Length == 0) { try { _leave(); } catch { } return; }
            effect = DROPEFFECT_COPY;
            try { _drop(paths); } catch { }
        }

        /// <summary>从 OLE 数据对象里读出 CF_HDROP 的完整路径列表；读不到返回 null。</summary>
        internal static string[] ReadPaths(System.Runtime.InteropServices.ComTypes.IDataObject data)
        {
            if (data == null) return null;
            var fmt = new FORMATETC
            {
                cfFormat = CF_HDROP,
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = -1,
                tymed = TYMED.TYMED_HGLOBAL
            };
            try { if (data.QueryGetData(ref fmt) != 0) return null; }
            catch { return null; }
            STGMEDIUM med;
            try { data.GetData(ref fmt, out med); }
            catch { return null; }
            try
            {
                IntPtr hDrop = med.unionmember;
                if (hDrop == IntPtr.Zero) return null;
                uint n = Nat.DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
                if (n == 0) return null;
                var list = new string[n];
                int k = 0;
                for (uint i = 0; i < n; i++)
                {
                    var sb = new System.Text.StringBuilder(1024);
                    if (Nat.DragQueryFile(hDrop, i, sb, sb.Capacity) > 0 && sb.Length > 0)
                        list[k++] = sb.ToString();
                }
                if (k == 0) return null;
                if (k < list.Length) Array.Resize(ref list, k);
                return list;
            }
            finally { Nat.ReleaseStgMedium(ref med); }
        }
    }
}
