// File: Perf/NvProfile.cs
// Namespace: LDD
// 设置页“显卡优化”23 项 ↔ 真实驱动/系统设置的映射层。
//   · 15 项通过 NVAPI DRS 写入 NVIDIA 驱动全局配置（SetSetting / DeleteProfileSetting → SaveSettings）
//   · 1 项（硬件加速 GPU 计划）走 HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\HwSchMode（需管理员、重启生效）
//   · 7 项驱动没有开放 DRS 接口（低延迟模式 / Reflex / 多 GPU 绑定 / 显示输出项），只保留本地预设并明确标注
// 所有 DRS setting ID 与枚举值取自 NVIDIA NvApiDriverSettings.h（见 D:\LDD\docs\nvapi\ref）。
using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Win32;

namespace LDD
{
    internal static class NvProfile
    {
        internal const int Count = 23;
        private const int IdxPower = 0, IdxVsync = 1, IdxLowLatency = 2, IdxFps = 3, IdxDlssFg = 4, IdxReflex = 5, IdxHags = 6, IdxGSync = 7,
            IdxTriple = 8, IdxAniso = 9, IdxAaMode = 10, IdxAaLevel = 11, IdxTexQuality = 12, IdxNegLod = 13, IdxThreaded = 14,
            IdxShaderSize = 15, IdxPrerender = 16, IdxVrPrerender = 17, IdxGlGpu = 18, IdxCudaGpu = 19, IdxScaling = 20, IdxColorOut = 21, IdxDynRange = 22;

        // ---- DRS setting IDs（NVIDIA NvApiDriverSettings.h）----
        private const uint PREFERRED_PSTATE = 0x1057EB71;
        private const uint VSYNCMODE = 0x00A879CF;
        private const uint FRL_FPS = 0x10835002;              // Frame Rate Limiter V3
        private const uint NGX_DLSS_FG_OVERRIDE = 0x10E41E03; // DLSS Frame Generation override
        private const uint VRR_MODE = 0x1194F158;             // G-SYNC 全局开关
        private const uint OGL_TRIPLE_BUFFER = 0x20FDD1F9;    // 三重缓冲（OpenGL）
        private const uint ANISO_MODE_SELECTOR = 0x10D2BB16;
        private const uint ANISO_MODE_LEVEL = 0x101E61A9;
        private const uint AA_MODE_SELECTOR = 0x107EFC5B;
        private const uint AA_MODE_METHOD = 0x10D773D2;
        private const uint QUALITY_ENHANCEMENTS = 0x00CE2691;
        private const uint PS_TEXFILTER_NO_NEG_LODBIAS = 0x0019BB68;
        private const uint OGL_THREAD_CONTROL = 0x20C1221E;
        private const uint PS_SHADERDISKCACHE_MAX_SIZE = 0x00AC8497;
        private const uint PRERENDERLIMIT = 0x007BA09E;
        private const uint VRPRERENDERLIMIT = 0x10111133;

        // ---- 枚举取值（NvApiDriverSettings.h）----
        private const uint PSTATE_ADAPTIVE = 0, PSTATE_PREFER_MAX = 1, PSTATE_OPTIMAL_POWER = 5;
        private const uint VSYNC_PASSIVE = 0x60925292, VSYNC_FORCEOFF = 0x08416747, VSYNC_FORCEON = 0x47814940;
        private const uint QUALITY_HIGH = 0xFFFFFFF6, QUALITY_NORMAL = 0, QUALITY_PERF = 0x0A, QUALITY_HIGH_PERF = 0x14;
        private const uint AA_NONE = 0x0, AA_SEL_APP = 0x0, AA_SEL_OVERRIDE = 0x1;
        private const uint AA_SSAA_2X_H = 0x1, AA_SSAA_4X = 0x5, AA_MSAA_2X = 0x0E, AA_MSAA_4X = 0x10, AA_MSAA_8X = 0x25;

        private const string GfxKeyPath = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";

        internal static bool IsPresetOnly(int idx)
        {
            return idx == IdxLowLatency || idx == IdxReflex || idx == IdxGlGpu || idx == IdxCudaGpu || idx == IdxScaling || idx == IdxColorOut || idx == IdxDynRange;
        }

        internal static bool IsHags(int idx) { return idx == IdxHags; }

        internal static bool IsDrs(int idx)
        {
            return idx >= 0 && idx < Count && !IsPresetOnly(idx) && !IsHags(idx);
        }

        // ------------------------------------------------------------------
        //  写：把界面选项写进驱动（返回 "" = 成功；否则是给人看的失败原因）
        // ------------------------------------------------------------------
        internal static string Apply(int idx, int opt, int aaModeOpt, int aaLevelOpt)
        {
            try
            {
                switch (idx)
                {
                    case IdxPower:
                        if (opt >= 2) return ResetWith(PREFERRED_PSTATE); // “最优功率”= 驱动默认
                        return WriteDword(PREFERRED_PSTATE, opt == 1 ? PSTATE_PREFER_MAX : PSTATE_ADAPTIVE);
                    // 选到与驱动默认等价的档位时用 DeleteProfileSetting 删掉覆盖，不在全局配置里留垃圾项
                    case IdxVsync: return opt <= 0 ? ResetWith(VSYNCMODE) : WriteDword(VSYNCMODE, opt == 1 ? VSYNC_FORCEON : VSYNC_FORCEOFF);
                    case IdxFps:
                        {
                            if (opt <= 0) return ResetWith(FRL_FPS);
                            uint[] fps = { 0, 60, 120, 144, 165, 240 };
                            return WriteDword(FRL_FPS, fps[Math.Max(0, Math.Min(fps.Length - 1, opt))]);
                        }
                    case IdxDlssFg: return opt >= 1 ? WriteDword(NGX_DLSS_FG_OVERRIDE, 1u) : ResetWith(NGX_DLSS_FG_OVERRIDE);
                    case IdxGSync: return WriteDword(VRR_MODE, (uint)Math.Max(0, Math.Min(2, opt)));
                    case IdxTriple: return opt >= 1 ? WriteDword(OGL_TRIPLE_BUFFER, 1u) : ResetWith(OGL_TRIPLE_BUFFER);
                    case IdxAniso:
                        {
                            if (opt <= 0)
                            {
                                string e = ResetWith(ANISO_MODE_SELECTOR);
                                if (e.Length == 0) e = ResetWith(ANISO_MODE_LEVEL);
                                return e;
                            }
                            uint[] levels = { 0, 2, 4, 8, 16 };
                            string e1 = WriteDword(ANISO_MODE_SELECTOR, 1); // ANISO_MODE_SELECTOR_USER
                            return e1.Length > 0 ? e1 : WriteDword(ANISO_MODE_LEVEL, levels[Math.Max(0, Math.Min(levels.Length - 1, opt))]);
                        }
                    case IdxAaMode:
                    case IdxAaLevel:
                        return ApplyAa(aaModeOpt, aaLevelOpt);
                    case IdxTexQuality:
                        {
                            if (opt == 1) return ResetWith(QUALITY_ENHANCEMENTS); // “质量”= 驱动默认
                            uint[] q = { QUALITY_HIGH, QUALITY_NORMAL, QUALITY_PERF, QUALITY_HIGH_PERF };
                            return WriteDword(QUALITY_ENHANCEMENTS, q[Math.Max(0, Math.Min(q.Length - 1, opt))]);
                        }
                    case IdxNegLod: return opt >= 1 ? WriteDword(PS_TEXFILTER_NO_NEG_LODBIAS, 1u) : ResetWith(PS_TEXFILTER_NO_NEG_LODBIAS);
                    case IdxThreaded:
                        if (opt <= 0) return ResetWith(OGL_THREAD_CONTROL); // 自动 = 不覆盖
                        return WriteDword(OGL_THREAD_CONTROL, opt == 1 ? 1u : 2u); // ENABLE / DISABLE
                    case IdxShaderSize:
                        if (opt <= 0) return ResetWith(PS_SHADERDISKCACHE_MAX_SIZE); // 默认 = 驱动自决
                        return WriteDword(PS_SHADERDISKCACHE_MAX_SIZE, opt == 1 ? 0xFFFFFFFFu : opt == 2 ? 0x400u : 0x2800u);
                    case IdxPrerender: return opt <= 0 ? ResetWith(PRERENDERLIMIT) : WriteDword(PRERENDERLIMIT, (uint)Math.Min(4, opt));
                    case IdxVrPrerender: return WriteDword(VRPRERENDERLIMIT, (uint)Math.Max(0, Math.Min(4, opt)));
                    default: return "";
                }
            }
            catch (Exception ex)
            {
                Log.W("显卡设置写入异常（项 " + idx + "）：" + ex.Message);
                return "写入异常：" + ex.Message;
            }
        }

        /// <summary>抗锯齿：模式 + 级别 两个下拉共同决定 AA_MODE_SELECTOR / AA_MODE_METHOD。</summary>
        internal static string ApplyAa(int modeOpt, int levelOpt)
        {
            try
            {
                if (modeOpt <= 0) // 应用控制：驱动不覆盖
                {
                    string e = ResetWith(AA_MODE_SELECTOR);
                    if (e.Length == 0) e = ResetWith(AA_MODE_METHOD);
                    return e;
                }
                string err = WriteDword(AA_MODE_SELECTOR, AA_SEL_OVERRIDE);
                if (err.Length > 0) return err;
                uint method;
                if (modeOpt == 1) method = AA_NONE; // 关
                else if (modeOpt == 3) method = levelOpt == 1 ? AA_SSAA_2X_H : AA_SSAA_4X; // 超级采样（驱动只有 2x/4x 超采，8x 按 4x 写）
                else method = levelOpt == 1 ? AA_MSAA_2X : levelOpt == 3 ? AA_MSAA_8X : AA_MSAA_4X; // 多重采样（应用控制缺省 4x）
                return WriteDword(AA_MODE_METHOD, method);
            }
            catch (Exception ex)
            {
                Log.W("抗锯齿写入异常：" + ex.Message);
                return "写入异常：" + ex.Message;
            }
        }

        /// <summary>硬件加速 GPU 计划（HwSchMode：2=开 1=关；需管理员，重启后生效）。</summary>
        internal static string ApplyHags(int opt, out bool needReboot)
        {
            needReboot = false;
            if (!App.IsAdmin) return "「硬件加速 GPU 计划」是系统级设置，需要管理员权限；请用管理员身份重启 LDD 后再改。";
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(GfxKeyPath, true))
                {
                    if (k == null) return "无法打开 GraphicsDrivers 注册表键。";
                    k.SetValue("HwSchMode", opt >= 1 ? 2 : 1, RegistryValueKind.DWord);
                    needReboot = true;
                    return "";
                }
            }
            catch (Exception ex) { return "写入 HwSchMode 失败：" + ex.Message; }
        }

        // ------------------------------------------------------------------
        //  读：从驱动读回当前生效值（返回 false = 无明确值，界面沿用本地预设）
        // ------------------------------------------------------------------
        internal static bool TryReadHags(out int opt)
        {
            opt = 0;
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(GfxKeyPath, false))
                {
                    object o = k?.GetValue("HwSchMode");
                    if (o is int i) { opt = i == 2 ? 1 : 0; return true; }
                    opt = 0; // 值不存在 = 系统默认（关闭）
                    return true;
                }
            }
            catch { return false; }
        }

        internal static bool TryRead(int idx, out int opt)
        {
            opt = -1;
            if (!NvDrs.Available) return false;
            switch (idx)
            {
                case IdxPower:
                    if (NvDrs.TryGet(PREFERRED_PSTATE, out uint v0, out _) != 0) return false;
                    opt = v0 == PSTATE_ADAPTIVE ? 0 : v0 == PSTATE_PREFER_MAX ? 1 : v0 == PSTATE_OPTIMAL_POWER ? 2 : -1;
                    return opt >= 0;
                case IdxVsync:
                    if (NvDrs.TryGet(VSYNCMODE, out uint v1, out _) != 0) return false;
                    opt = v1 == VSYNC_PASSIVE ? 0 : v1 == VSYNC_FORCEON ? 1 : v1 == VSYNC_FORCEOFF ? 2 : -1;
                    return opt >= 0;
                case IdxFps:
                    if (NvDrs.TryGet(FRL_FPS, out uint v3, out _) != 0) return false;
                    opt = v3 == 0 ? 0 : v3 == 60 ? 1 : v3 == 120 ? 2 : v3 == 144 ? 3 : v3 == 165 ? 4 : v3 == 240 ? 5 : -1;
                    return opt >= 0;
                case IdxDlssFg:
                    if (NvDrs.TryGet(NGX_DLSS_FG_OVERRIDE, out uint v4, out _) != 0) return false;
                    opt = v4 == 0 ? 0 : v4 == 1 ? 1 : -1;
                    return opt >= 0;
                case IdxGSync:
                    if (NvDrs.TryGet(VRR_MODE, out uint v7, out _) != 0) return false;
                    opt = v7 <= 2 ? (int)v7 : -1;
                    return opt >= 0;
                case IdxTriple:
                    if (NvDrs.TryGet(OGL_TRIPLE_BUFFER, out uint v8, out _) != 0) return false;
                    opt = v8 == 0 ? 0 : v8 == 1 ? 1 : -1;
                    return opt >= 0;
                case IdxAniso:
                    {
                        if (NvDrs.TryGet(ANISO_MODE_SELECTOR, out uint sel, out bool selSet) != 0) return false;
                        if (!selSet || (sel & 0xF) == 0) { opt = 0; return true; }
                        if (NvDrs.TryGet(ANISO_MODE_LEVEL, out uint lv, out _) != 0) return false;
                        opt = lv == 2 ? 1 : lv == 4 ? 2 : lv == 8 ? 3 : lv == 16 ? 4 : -1;
                        return opt >= 0;
                    }
                case IdxAaMode:
                    {
                        if (NvDrs.TryGet(AA_MODE_SELECTOR, out uint sel, out bool selSet) != 0) return false;
                        if (!selSet || (sel & 3) == 0) { opt = 0; return true; }
                        if (NvDrs.TryGet(AA_MODE_METHOD, out uint m, out bool mSet) != 0) return false;
                        if (!mSet || m == 0) { opt = 1; return true; } // 覆盖但方法=NONE → 关
                        opt = IsSuperSample(m) ? 3 : 2;
                        return true;
                    }
                case IdxAaLevel:
                    {
                        if (NvDrs.TryGet(AA_MODE_SELECTOR, out uint sel, out bool selSet) != 0) return false;
                        if (!selSet || (sel & 3) == 0) { opt = 0; return true; }
                        if (NvDrs.TryGet(AA_MODE_METHOD, out uint m, out bool mSet) != 0) return false;
                        if (!mSet || m == 0) return false; // “关”没有级别，沿用预设
                        if (IsSuperSample(m)) opt = (m == AA_SSAA_2X_H || m == 0x2) ? 1 : 2;
                        else opt = (m == AA_MSAA_2X || m == 0x0F || m == 0x20 || m == 0x23) ? 1 : (m == AA_MSAA_8X) ? 3 : 2;
                        return true;
                    }
                case IdxTexQuality:
                    if (NvDrs.TryGet(QUALITY_ENHANCEMENTS, out uint v12, out _) != 0) return false;
                    opt = v12 == QUALITY_HIGH ? 0 : v12 == QUALITY_NORMAL ? 1 : v12 == QUALITY_PERF ? 2 : v12 == QUALITY_HIGH_PERF ? 3 : -1;
                    return opt >= 0;
                case IdxNegLod:
                    if (NvDrs.TryGet(PS_TEXFILTER_NO_NEG_LODBIAS, out uint v13, out _) != 0) return false;
                    opt = v13 == 0 ? 0 : v13 == 1 ? 1 : -1;
                    return opt >= 0;
                case IdxThreaded:
                    if (NvDrs.TryGet(OGL_THREAD_CONTROL, out uint v14, out bool ov14) != 0) return false;
                    opt = !ov14 ? 0 : v14 == 1 ? 1 : v14 == 2 ? 2 : -1;
                    return opt >= 0;
                case IdxShaderSize:
                    if (NvDrs.TryGet(PS_SHADERDISKCACHE_MAX_SIZE, out uint v15, out bool ov15) != 0) return false;
                    if (!ov15) { opt = 0; return true; } // 驱动默认（16GB）
                    opt = v15 == 0xFFFFFFFFu ? 1 : v15 == 0x400u ? 2 : v15 == 0x2800u ? 3 : 0;
                    return true;
                case IdxPrerender:
                    if (NvDrs.TryGet(PRERENDERLIMIT, out uint v16, out _) != 0) return false;
                    opt = v16 <= 4 ? (int)v16 : -1;
                    return opt >= 0;
                case IdxVrPrerender:
                    if (NvDrs.TryGet(VRPRERENDERLIMIT, out uint v17, out _) != 0) return false;
                    opt = v17 <= 4 ? (int)v17 : -1;
                    return opt >= 0;
                default: return false;
            }
        }

        private static bool IsSuperSample(uint m)
        {
            return (m >= 0x1 && m <= 0x0D) || m == 0x21 || m == 0x24;
        }

        /// <summary>读回 23 项：能读驱动/系统的优先用实际值，读不到沿用配置里的预设。</summary>
        internal static int[] ReadAll(Dictionary<string, int> cfg)
        {
            var res = new int[Count];
            for (int i = 0; i < Count; i++)
            {
                int fallback = cfg != null && cfg.TryGetValue("nv" + i, out int v) ? v : 0;
                int got = -1;
                if (IsHags(i))
                {
                    if (TryReadHags(out int h)) got = h;
                }
                else if (IsDrs(i))
                {
                    if (TryRead(i, out int d)) got = d;
                }
                res[i] = got >= 0 ? got : fallback;
                // 读到的驱动实际值同步回预设：保证界面上显示什么，“全部应用”就写什么，不会用旧预设覆盖用户在驱动里改过的项。
                if (got >= 0 && cfg != null) cfg["nv" + i] = got;
            }
            return res;
        }

        /// <summary>把配置里的 23 项预设全部应用到驱动/系统。返回汇总文字（逐行）。</summary>
        internal static string ApplyAll(Dictionary<string, int> cfg, string[] names, out int drvOk, out int failed, out int presetOnly, out int needAdmin)
        {
            drvOk = 0; failed = 0; presetOnly = 0; needAdmin = 0;
            var okLines = new List<string>();
            var failLines = new List<string>();
            var adminLines = new List<string>();
            int Opt(int i) { return cfg != null && cfg.TryGetValue("nv" + i, out int v) ? v : 0; }
            string Name(int i) { return names != null && i < names.Length ? names[i] : ("项 " + i); }

            for (int i = 0; i < Count; i++)
            {
                int opt = Opt(i);
                if (IsPresetOnly(i)) { presetOnly++; continue; }
                if (IsHags(i))
                {
                    if (!App.IsAdmin) { needAdmin++; adminLines.Add("· " + Name(i)); continue; }
                    string he = ApplyHags(opt, out bool reboot);
                    if (he.Length == 0) { drvOk++; okLines.Add("· " + Name(i) + " = " + (opt >= 1 ? "开" : "关") + "（重启后生效）"); Log.I("显卡系统项写入：硬件加速 GPU 计划 = " + (opt >= 1 ? "开" : "关") + "（重启后生效）"); }
                    else { failed++; failLines.Add("· " + Name(i) + "：" + he); Log.W("显卡系统项写入失败：硬件加速 GPU 计划 → " + he); }
                    continue;
                }
                if (i == IdxAaLevel) continue; // 与“抗锯齿模式”成对写入
                string e = Apply(i, opt, Opt(IdxAaMode), Opt(IdxAaLevel));
                if (e.Length == 0)
                {
                    drvOk++;
                    okLines.Add("· " + Name(i) + " = " + OptionLabel(i, opt));
                    Log.I("显卡设置写入驱动：" + Name(i) + " = " + OptionLabel(i, opt));
                }
                else { failed++; failLines.Add("· " + Name(i) + "：" + e); Log.W("显卡设置写入驱动失败：" + Name(i) + " → " + e); }
            }

            var sb = new StringBuilder();
            sb.AppendLine("写入驱动成功 " + drvOk + " 项，失败 " + failed + " 项，仅预设 " + presetOnly + " 项" + (needAdmin > 0 ? "，需管理员 " + needAdmin + " 项" : "") + "。");
            if (failLines.Count > 0) { sb.AppendLine(); sb.AppendLine("失败："); foreach (var f in failLines) sb.AppendLine(f); }
            if (needAdmin > 0) { sb.AppendLine(); sb.AppendLine("以下系统项需要管理员权限（当前为普通用户）："); foreach (var a in adminLines) sb.AppendLine(a); }
            return sb.ToString();
        }

        /// <summary>删除本页写入驱动全局配置的全部覆盖（恢复驱动默认）。</summary>
        internal static string ResetAll(out int ok, out int failed)
        {
            ok = 0; failed = 0;
            var failLines = new List<string>();
            uint[] ids =
            {
                PREFERRED_PSTATE, VSYNCMODE, FRL_FPS, NGX_DLSS_FG_OVERRIDE, VRR_MODE, OGL_TRIPLE_BUFFER,
                ANISO_MODE_SELECTOR, ANISO_MODE_LEVEL, AA_MODE_SELECTOR, AA_MODE_METHOD, QUALITY_ENHANCEMENTS,
                PS_TEXFILTER_NO_NEG_LODBIAS, OGL_THREAD_CONTROL, PS_SHADERDISKCACHE_MAX_SIZE, PRERENDERLIMIT, VRPRERENDERLIMIT
            };
            foreach (uint id in ids)
            {
                int st = NvDrs.Reset(id);
                if (st == 0) ok++;
                else if (st == -160) ok++; // 本来就没有覆盖：等价于已是默认
                else { failed++; failLines.Add("· 0x" + id.ToString("X8") + "：" + NvDrs.Describe(st)); }
            }
            Log.I("显卡驱动默认恢复：成功 " + ok + " 项，失败 " + failed + " 项");
            var sb = new StringBuilder();
            sb.AppendLine("已清除 " + ok + " 项驱动覆盖（恢复驱动默认），失败 " + failed + " 项。");
            foreach (var f in failLines) sb.AppendLine(f);
            return sb.ToString();
        }

        private static string[] Labels(int idx, int opt)
        {
            // 仅用于汇总文字里的选项名，和设置页 NvItems 的文案保持一致
            switch (idx)
            {
                case IdxPower: return new[] { "自适应", "最高性能优先", "最优功率" };
                case IdxVsync: return new[] { "由应用决定", "强制开", "强制关" };
                case IdxFps: return new[] { "关", "60", "120", "144", "165", "240" };
                case IdxDlssFg: return new[] { "关", "开" };
                case IdxGSync: return new[] { "关", "全屏", "窗口与全屏" };
                case IdxTriple: return new[] { "关", "开" };
                case IdxAniso: return new[] { "应用控制", "2x", "4x", "8x", "16x" };
                case IdxAaMode: return new[] { "应用控制", "关", "多重采样", "超级采样" };
                case IdxAaLevel: return new[] { "应用控制", "2x", "4x", "8x" };
                case IdxTexQuality: return new[] { "高质量", "质量", "性能", "高性能" };
                case IdxNegLod: return new[] { "允许", "锁定" };
                case IdxThreaded: return new[] { "自动", "开", "关" };
                case IdxShaderSize: return new[] { "默认", "无限制", "1GB", "10GB" };
                case IdxPrerender: return new[] { "应用控制", "1", "2", "3", "4" };
                case IdxVrPrerender: return new[] { "应用控制", "1", "2", "3", "4" };
                default: return new[] { opt.ToString() };
            }
        }

        internal static string OptionLabel(int idx, int opt)
        {
            var l = Labels(idx, opt);
            return l[Math.Max(0, Math.Min(l.Length - 1, opt))];
        }

        // ------------------------------------------------------------------
        private static string WriteDword(uint id, uint value)
        {
            int st = NvDrs.Set(id, value);
            if (st == 0) return "";
            Log.W("NVAPI 写入失败 0x" + id.ToString("X8") + " = 0x" + value.ToString("X8") + "：" + NvDrs.Describe(st));
            return "NVAPI 写入失败：" + NvDrs.Describe(st);
        }

        private static string ResetWith(uint id)
        {
            int st = NvDrs.Reset(id);
            if (st == 0 || st == -160) return "";
            Log.W("NVAPI 还原默认失败 0x" + id.ToString("X8") + "：" + NvDrs.Describe(st));
            return "NVAPI 还原默认失败：" + NvDrs.Describe(st);
        }
    }
}