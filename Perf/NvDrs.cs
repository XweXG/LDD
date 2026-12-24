// File: Perf/NvDrs.cs
// Namespace: LDD
// NVAPI DRS（Driver Settings）最小封装：
//   动态加载驱动自带的 nvapi64.dll → nvapi_QueryInterface → 会话 / 加载 / 基配置（全局配置）
//   → GetSetting / SetSetting / DeleteProfileSetting → SaveSettings。
// 只调用 NVIDIA 驱动自带的导出函数，不依赖第三方 SDK、可执行文件或注册表模拟。
using System;
using System.Runtime.InteropServices;

namespace LDD
{
    internal static class NvDrs
    {
        // ---- NVAPI 函数 ID（官方 DRS API；新旧两套 ABI 并存，优先旧版）----
        private const uint ID_Initialize = 0x0150E828;
        private const uint ID_CreateSession = 0x0694D52E;
        private const uint ID_DestroySession = 0xDAD9CFF8;
        private const uint ID_LoadSettings = 0x375DBD6B;
        private const uint ID_SaveSettings = 0xFCBC7E14;
        private const uint ID_GetBaseProfile = 0xDA8466A0;
        private const uint ID_SetOld = 0x577DD202;
        private const uint ID_SetNew = 0x8A2CF5F5;
        private const uint ID_GetOld = 0x73BF8338;
        private const uint ID_GetNew = 0xEA99498D;
        private const uint ID_DelOld = 0xE4A26362;
        private const uint ID_DelNew = 0xD20D29DF;

        private const uint NVDRS_DWORD_TYPE = 0;
        private const uint NVDRS_DEFAULT_PROFILE_LOCATION = 3;

        // 与 NVIDIA nvapi.h 的 NVDRS_SETTING_V1 布局一致：字符串 2048 个 wchar，两个联合体各 4100 字节。
        [StructLayout(LayoutKind.Sequential, Pack = 8, CharSet = CharSet.Unicode)]
        private struct NVDRS_SETTING_UNION
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4100)]
            public byte[] rawData;

            public uint U32
            {
                get { return (rawData == null || rawData.Length < 4) ? 0u : BitConverter.ToUInt32(rawData, 0); }
                set
                {
                    if (rawData == null || rawData.Length != 4100) rawData = new byte[4100];
                    Buffer.BlockCopy(BitConverter.GetBytes(value), 0, rawData, 0, 4);
                }
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8, CharSet = CharSet.Unicode)]
        private struct NVDRS_SETTING
        {
            public uint version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)]
            public string settingName;
            public uint settingId;
            public uint settingType;
            public uint settingLocation;
            public uint isCurrentPredefined;
            public uint isPredefinedValid;
            public NVDRS_SETTING_UNION predefinedValue;
            public NVDRS_SETTING_UNION currentValue;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr QueryInterfaceDelegate(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int InitializeDelegate();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int CreateSessionDelegate(out IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DestroySessionDelegate(IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int LoadSettingsDelegate(IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SaveSettingsDelegate(IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetBaseProfileDelegate(IntPtr h, out IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetSettingOldDelegate(IntPtr h, IntPtr p, ref NVDRS_SETTING s);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetSettingNewDelegate(IntPtr h, IntPtr p, ref NVDRS_SETTING s, uint x, uint y);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetSettingOldDelegate(IntPtr h, IntPtr p, uint id, ref NVDRS_SETTING s);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetSettingNewDelegate(IntPtr h, IntPtr p, uint id, ref NVDRS_SETTING s, ref uint x);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DeleteSettingDelegate(IntPtr h, IntPtr p, uint id);

        private static readonly object _lock = new object();
        private static bool _initTried;
        private static bool _ok;
        private static string _status = "NVAPI 未初始化";
        private static IntPtr _lib;
        private static IntPtr _pCreate, _pDestroy, _pLoad, _pSave, _pBase;
        private static IntPtr _pSetOld, _pSetNew, _pGetOld, _pGetNew, _pDelOld, _pDelNew;

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr h, string name);

        internal static bool Available { get { EnsureInit(); return _ok; } }
        internal static string Status { get { EnsureInit(); return _status; } }

        private static void EnsureInit()
        {
            if (_initTried) return;
            lock (_lock)
            {
                if (_initTried) return;
                _initTried = true;
                try
                {
                    _lib = LoadLibrary("nvapi64.dll");
                    if (_lib == IntPtr.Zero) { _status = "未找到 nvapi64.dll（未安装 NVIDIA 驱动）"; return; }
                    IntPtr q = GetProcAddress(_lib, "nvapi_QueryInterface");
                    if (q == IntPtr.Zero) { _status = "nvapi64.dll 缺少 nvapi_QueryInterface"; return; }
                    var qi = Marshal.GetDelegateForFunctionPointer<QueryInterfaceDelegate>(q);
                    IntPtr pInit = qi(ID_Initialize);
                    if (pInit == IntPtr.Zero) { _status = "NVAPI 初始化入口不可用"; return; }
                    int st = Marshal.GetDelegateForFunctionPointer<InitializeDelegate>(pInit)();
                    if (st != 0) { _status = "NvAPI_Initialize 失败（status " + st + "）"; return; }

                    _pCreate = qi(ID_CreateSession);
                    _pDestroy = qi(ID_DestroySession);
                    _pLoad = qi(ID_LoadSettings);
                    _pSave = qi(ID_SaveSettings);
                    _pBase = qi(ID_GetBaseProfile);
                    _pSetOld = qi(ID_SetOld); _pSetNew = qi(ID_SetNew);
                    _pGetOld = qi(ID_GetOld); _pGetNew = qi(ID_GetNew);
                    _pDelOld = qi(ID_DelOld); _pDelNew = qi(ID_DelNew);

                    if (_pCreate == IntPtr.Zero || _pDestroy == IntPtr.Zero || _pLoad == IntPtr.Zero || _pSave == IntPtr.Zero || _pBase == IntPtr.Zero
                        || (_pGetOld == IntPtr.Zero && _pGetNew == IntPtr.Zero)
                        || (_pSetOld == IntPtr.Zero && _pSetNew == IntPtr.Zero))
                    {
                        _status = "NVAPI DRS 接口不可用（驱动版本过旧）";
                        return;
                    }
                    _ok = true;
                    _status = "NVAPI DRS 已连接";
                }
                catch (Exception ex) { _status = "NVAPI 初始化异常：" + ex.Message; }
            }
        }

        private static NVDRS_SETTING NewSetting(uint settingId)
        {
            var s = new NVDRS_SETTING();
            s.version = (uint)(Marshal.SizeOf(typeof(NVDRS_SETTING)) | (1 << 16));
            s.settingName = "";
            s.settingId = settingId;
            s.settingType = NVDRS_DWORD_TYPE;
            s.predefinedValue.rawData = new byte[4100];
            s.currentValue.rawData = new byte[4100];
            return s;
        }

        private static int CreateSession(out IntPtr h)
        {
            h = IntPtr.Zero;
            return Marshal.GetDelegateForFunctionPointer<CreateSessionDelegate>(_pCreate)(out h);
        }

        private static int GetSetting(IntPtr h, IntPtr prof, uint settingId, ref NVDRS_SETTING s)
        {
            if (_pGetOld != IntPtr.Zero)
                return Marshal.GetDelegateForFunctionPointer<GetSettingOldDelegate>(_pGetOld)(h, prof, settingId, ref s);
            uint extra = 0;
            return Marshal.GetDelegateForFunctionPointer<GetSettingNewDelegate>(_pGetNew)(h, prof, settingId, ref s, ref extra);
        }

        private static int SetSetting(IntPtr h, IntPtr prof, ref NVDRS_SETTING s)
        {
            if (_pSetOld != IntPtr.Zero)
                return Marshal.GetDelegateForFunctionPointer<SetSettingOldDelegate>(_pSetOld)(h, prof, ref s);
            return Marshal.GetDelegateForFunctionPointer<SetSettingNewDelegate>(_pSetNew)(h, prof, ref s, 0, 0);
        }

        private static int DeleteSetting(IntPtr h, IntPtr prof, uint settingId)
        {
            if (_pDelOld != IntPtr.Zero)
                return Marshal.GetDelegateForFunctionPointer<DeleteSettingDelegate>(_pDelOld)(h, prof, settingId);
            return Marshal.GetDelegateForFunctionPointer<DeleteSettingDelegate>(_pDelNew)(h, prof, settingId);
        }

        /// <summary>
        /// 读取全局配置（基配置）中某个 DWORD 设置的当前生效值。
        /// 返回 0 = 成功；其他 = NVAPI 状态码（-160 = 该设置在驱动中不存在）。
        /// overridden=false 表示驱动当前用的是默认值（没有显式覆盖）。
        /// </summary>
        internal static int TryGet(uint settingId, out uint value, out bool overridden)
        {
            value = 0; overridden = false;
            if (!Available) return int.MinValue;
            lock (_lock)
            {
                IntPtr h = IntPtr.Zero;
                try
                {
                    if (CreateSession(out h) != 0 || h == IntPtr.Zero) return int.MinValue;
                    int st = Marshal.GetDelegateForFunctionPointer<LoadSettingsDelegate>(_pLoad)(h);
                    if (st != 0) return st;
                    st = Marshal.GetDelegateForFunctionPointer<GetBaseProfileDelegate>(_pBase)(h, out IntPtr prof);
                    if (st != 0) return st;
                    var s = NewSetting(settingId);
                    st = GetSetting(h, prof, settingId, ref s);
                    if (st != 0) return st;
                    value = s.currentValue.U32;
                    overridden = s.settingLocation != NVDRS_DEFAULT_PROFILE_LOCATION;
                    return 0;
                }
                catch { return int.MinValue; }
                finally { if (h != IntPtr.Zero) { try { Marshal.GetDelegateForFunctionPointer<DestroySessionDelegate>(_pDestroy)(h); } catch { } } }
            }
        }

        /// <summary>把 DWORD 值写入全局配置并落盘。返回 0 = 成功，其他 = NVAPI 状态码。</summary>
        internal static int Set(uint settingId, uint value)
        {
            if (!Available) return int.MinValue;
            lock (_lock)
            {
                IntPtr h = IntPtr.Zero;
                try
                {
                    if (CreateSession(out h) != 0 || h == IntPtr.Zero) return int.MinValue;
                    int st = Marshal.GetDelegateForFunctionPointer<LoadSettingsDelegate>(_pLoad)(h);
                    if (st != 0) return st;
                    st = Marshal.GetDelegateForFunctionPointer<GetBaseProfileDelegate>(_pBase)(h, out IntPtr prof);
                    if (st != 0) return st;
                    var s = NewSetting(settingId);
                    s.currentValue.U32 = value;
                    st = SetSetting(h, prof, ref s);
                    if (st != 0) return st;
                    return Marshal.GetDelegateForFunctionPointer<SaveSettingsDelegate>(_pSave)(h);
                }
                catch { return int.MinValue; }
                finally { if (h != IntPtr.Zero) { try { Marshal.GetDelegateForFunctionPointer<DestroySessionDelegate>(_pDestroy)(h); } catch { } } }
            }
        }

        /// <summary>删除全局配置里对该设置的覆盖（恢复驱动默认），并落盘。</summary>
        internal static int Reset(uint settingId)
        {
            if (!Available) return int.MinValue;
            lock (_lock)
            {
                IntPtr h = IntPtr.Zero;
                try
                {
                    if (CreateSession(out h) != 0 || h == IntPtr.Zero) return int.MinValue;
                    int st = Marshal.GetDelegateForFunctionPointer<LoadSettingsDelegate>(_pLoad)(h);
                    if (st != 0) return st;
                    st = Marshal.GetDelegateForFunctionPointer<GetBaseProfileDelegate>(_pBase)(h, out IntPtr prof);
                    if (st != 0) return st;
                    st = DeleteSetting(h, prof, settingId);
                    if (st != 0) return st;
                    return Marshal.GetDelegateForFunctionPointer<SaveSettingsDelegate>(_pSave)(h);
                }
                catch { return int.MinValue; }
                finally { if (h != IntPtr.Zero) { try { Marshal.GetDelegateForFunctionPointer<DestroySessionDelegate>(_pDestroy)(h); } catch { } } }
            }
        }

        internal static string Describe(int st)
        {
            switch (st)
            {
                case 0: return "成功";
                case -1: return "NVAPI_ERROR（通用错误）";
                case -3: return "当前驱动未实现该接口";
                case -5: return "参数无效";
                case -104: return "当前驱动/显卡不支持该设置";
                case -137: return "权限不足";
                case -160: return "该设置在驱动中不存在";
                case -161: return "设置数据过大";
                case -163: return "找不到配置档案";
                case -175: return "拒绝访问";
                case int.MinValue: return "NVAPI 不可用或会话创建失败";
                default: return "NVAPI 状态码 " + st;
            }
        }
    }
}