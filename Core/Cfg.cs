// File: Core/Cfg.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using Timer = System.Threading.Timer;

namespace LDD
{
    internal enum IslandMode { Floating, Hidden, Notch }
    // 数值顺序不能改：0/1 沿用旧配置，2 由旧的 Glass 迁移到高斯模糊，3 新增。
    internal enum IslandTheme { Black, Mica, Gaussian, XgfLow }

    internal class Cfg
    {
        // ui199：位置锁定。灵动岛/常驻胶囊永远贴屏幕顶边居中，不再接受拖动，
        // 也清除 ui198 及以前拖动遗留的偏移（实测被拖成 OffsetX=291 导致整岛偏到右侧）。
        public int Version { get; set; } = 7;
        public IslandMode Mode { get; set; } = IslandMode.Floating;
        public IslandTheme Theme { get; set; } = IslandTheme.Gaussian;

        // ui204：常驻胶囊默认/下限再次收敛。150% 缩放下旧的 200×36 会变成
        // 300×~46 物理像素，视觉上偏大；新装与旧默认迁移统一到 128×24
        // （150% 下 192×36），滑杆最低可到 80×20（150% 下 120×30）。
        public const int MinWidth = 80;
        public const int MinHeight = 20;
        public int Width { get; set; } = 128;
        public int Height { get; set; } = 24;
        public int OffsetX { get; set; } = 0;
        public int OffsetY { get; set; } = 0;
        public int NotchHeight { get; set; } = 32;

        public bool Topmost { get; set; } = true;
        public bool CaptureProtect { get; set; } = true;
        public bool XgFlowCompat { get; set; } = true;
        public bool AutoStart { get; set; } = false;
        public bool HideOnFullscreen { get; set; } = false;

        public int AnimMs { get; set; } = 180;
        public int Bounce { get; set; } = 100;
        public int ExpandHoldMs { get; set; } = 5000;
        public int NotchHoldMs { get; set; } = 4000;
        public int NotchExpandScale { get; set; } = 150;

        public bool SpectrumOn { get; set; } = true;
        public bool MusicAutoExpand { get; set; } = true;
        public bool VolumeWidget { get; set; } = true;
        public bool PerfWidget { get; set; } = true;
        public bool NotifyOn { get; set; } = true;
        public bool GameWidget { get; set; } = true;
        // ui205：Apple 灵动岛式「紧凑胶囊」与“不自动展开”策略。
        // CompactOnly：总开关，所有持续任务只在常驻胶囊左右两端展示图标，不自动展开。
        // CompactFollowDnd：跟随 Windows 专注/勿扰，系统进入免打扰时自动按仅胶囊处理。
        // CompactXxxMode（分类自定义）：0=跟随总开关；1=始终仅胶囊；2=始终自动展开（忽略总开关/免打扰）。
        public bool CompactOnly { get; set; } = false;
        public bool CompactFollowDnd { get; set; } = true;
        public int CompactNotifyMode { get; set; } = 0;
        public int CompactDeviceMode { get; set; } = 0;
        public int CompactMediaMode { get; set; } = 0;
        public int CompactAiMode { get; set; } = 0;
        // 解压默认仅胶囊：后台解压不抢屏，点胶囊可看完整进度卡；可在设置里改为自动展开。
        public int CompactExtractMode { get; set; } = 1;
        public bool ExtractCaptureOn { get; set; } = true;
        // ui196：全设备连接中心。总开关与各设备类别默认全部开启（用户明确要求“通知是全部开起来的”）。
        public bool DeviceNotifyOn { get; set; } = true;
        public bool DeviceNotifyAudio { get; set; } = true;
        public bool DeviceNotifyPhone { get; set; } = true;
        public bool DeviceNotifyGamepad { get; set; } = true;
        public bool DeviceNotifyPrinter { get; set; } = true;
        public bool DeviceNotifyNetworkPrinter { get; set; } = true;
        public bool DeviceNotifyInput { get; set; } = true;
        public bool DeviceNotifyWearable { get; set; } = true;
        public bool DeviceNotifyOther { get; set; } = true;
        public bool DeviceSuppressFullscreen { get; set; } = true;
        public bool DeviceBatteryNotify { get; set; } = true;
        public int DeviceHoldMs { get; set; } = 4000;
        // 传送门：把文件拖到岛上暂存，之后可从卡片里再拖出去复制。
        public bool PortalEnabled { get; set; } = true;

        public List<string> GameProcesses { get; set; } = new List<string>();
        public bool GameBoost { get; set; } = true;
        // 开局自动清理必须是显式选择，默认关闭。旧版默认 true 会让“打开游戏/
        // 已经开着的游戏被 LDD 扫到”时无条件弹清理卡，和用户是否开启设置无关。
        public bool CleanOnGame { get; set; } = false;
        public bool BackgroundThrottle { get; set; } = false;
        // 暴力模式：游戏在跑时把除游戏以外的后台全部压下去。开关持久化，
        // 但进程压制本身只在游戏期间生效，退出模式会全部恢复。
        public bool BrutalMode { get; set; } = false;
        // 开启暴力模式前的主题/模式。暴力模式会把主题切黑、岛切隐藏，
        // 必须把原值落盘：万一 LDD 崩了或被杀，下次启动要能自己恢复，
        // 否则用户会看到一个隐藏的、没有岛的桌面，还以为程序坏了。
        public int BrutalPrevTheme { get; set; } = -1;
        public int BrutalPrevMode { get; set; } = -1;
        public bool BatteryUi { get; set; } = true;
        public string PowerPlanGuid { get; set; } = "";
        public bool PowerTurbo { get; set; } = false;

        public Dictionary<string, int> NvSettings { get; set; } = new Dictionary<string, int>();
        public int LogLevel { get; set; } = 2;
        public string PresentMonPath { get; set; } = "";

        /// <summary>
        /// 配置边界收敛：外部改坏/旧版本遗留的越界值在加载时修正一次，
        /// 避免 UI 直接拿到宽度 0、动画 0ms、非法枚举而进入异常分支。
        /// </summary>
        internal void Normalize()
        {
            // v2：旧的“开局自动清理”默认值从 true 迁移为 false。用户仍可在
            // 设置页重新勾选；这样旧配置不会在升级后继续无条件清理内存。
            if (Version < 2) { CleanOnGame = false; Version = 2; }
            // v3：旧配置里的 240×44 是旧下限/旧默认，几乎不是用户主动选的，
            // 直接迁到新的 200×36；其它值（用户自己拖过的）保持不动。
            if (Version < 3)
            {
                if (Width == 240) Width = 200;
                if (Height == 44) Height = 36;
                Version = 3;
            }
            // v4：常驻贴顶口径统一成「屏幕物理顶边 + OffsetY」。
            // 旧配置里有两个值会把常驻顶下去：一是旧默认 10，二是 ui134 版本
            // 一度把常驻整体下压到 35 留下的 35。这两个几乎都不是用户手选的，
            // 迁回 8；用户自己拖过的其它值（12/16/24…）一律不动。
            if (Version < 4)
            {
                if (OffsetY == 10 || OffsetY == 35) OffsetY = 8;
                Version = 4;
            }
            // v5：位置锁定迁移。旧版默认允许 Ctrl 拖动 / 常驻态直接拖动，结果把
            // OffsetX/OffsetY 写进了配置（本机实测 OffsetX=291、OffsetY=0，岛整体偏右）。
            // 从 v5 起位置只有一个真源：屏幕顶边 + 水平居中；旧偏移一律归零。
            if (Version < 5)
            {
                OffsetX = 0;
                OffsetY = 8;
                Version = 5;
            }
            // v6（ui200）：用户反馈 ui199 仍偏低，且原始配置本来就是 OffsetY=0。
            // 常驻胶囊改为真正贴屏幕物理顶边居中（OffsetX=0、OffsetY=0），不再留 8px 间隙。
            if (Version < 6)
            {
                OffsetX = 0;
                OffsetY = 0;
                Version = 6;
            }
            // v7（ui204）：常驻胶囊默认尺寸与下限下调。旧默认 200×36 在 150%
            // 缩放下偏大，直接迁到新默认 128×24；旧下限 160×30 迁到 96×22，
            // 其它用户自己调过的值不动（下方 Clamp 仍允许继续往下拖到 80×20）。
            if (Version < 7)
            {
                if (Width == 200 && Height == 36) { Width = 128; Height = 24; }
                else if (Width == 160 && Height == 30) { Width = 96; Height = 22; }
                Version = 7;
            }
            OffsetX = 0;
            OffsetY = 0;
            if (Version < 1) Version = 1;
            if (Version < 5) Version = 5;
            if (Version < 6) Version = 6;
            if (Version < 7) Version = 7;
            if (!Enum.IsDefined(typeof(IslandMode), Mode)) Mode = IslandMode.Floating;
            if (!Enum.IsDefined(typeof(IslandTheme), Theme)) Theme = IslandTheme.Gaussian;
            // 主题 2 原为“液态玻璃”，枚举值保留给高斯模糊，老配置无需迁移。
            // XGF low 依赖本机 XG Flow；软件被卸载后配置自动退回高斯模糊。
            if (Theme == IslandTheme.XgfLow && !ThemeSupport.HasXgFlow) Theme = IslandTheme.Gaussian;

            // 边界必须和设置页滑杆的可调范围一致：滑杆能拖到的值，保存后
            // 再加载不能被悄悄夹回去，否则用户看到的就是“改了没生效”。
            Width = Clamp(Width, MinWidth, 600);
            Height = Clamp(Height, MinHeight, 220);
            NotchHeight = Clamp(NotchHeight, 24, 140);
            // 位置锁定（ui199/ui200）：OffsetX/OffsetY 不是可调项，始终顶边居中 0/0。
            OffsetX = 0;
            OffsetY = 0;
            AnimMs = Clamp(AnimMs, 60, 800);
            Bounce = Clamp(Bounce, 0, 200);
            ExpandHoldMs = Clamp(ExpandHoldMs, 600, 60000);
            NotchHoldMs = Clamp(NotchHoldMs, 600, 60000);
            NotchExpandScale = Clamp(NotchExpandScale, 80, 320);
            DeviceHoldMs = Clamp(DeviceHoldMs, 1500, 15000);
            LogLevel = Clamp(LogLevel, 0, 2);

            if (GameProcesses == null) GameProcesses = new List<string>();
            for (int i = GameProcesses.Count - 1; i >= 0; i--)
                if (string.IsNullOrWhiteSpace(GameProcesses[i])) GameProcesses.RemoveAt(i);
            if (GameProcesses.Count > 64) GameProcesses.RemoveRange(64, GameProcesses.Count - 64);
            if (NvSettings == null) NvSettings = new Dictionary<string, int>();
            if (PresentMonPath == null) PresentMonPath = "";
            if (PowerPlanGuid == null) PowerPlanGuid = "";
        }

        private static int Clamp(int v, int min, int max)
        {
            return v < min ? min : (v > max ? max : v);
        }
    }

    internal static class CFG
    {
        private static Cfg _c;
        private static readonly object _lock = new object();

        public static string Dir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LDD");
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                return d;
            }
        }

        public static string PathFile => Path.Combine(Dir, "LDD.config.json");

        public static Cfg C
        {
            get
            {
                lock (_lock)
                {
                    if (_c == null) _c = Load();
                    return _c;
                }
            }
        }

        public static Cfg Load()
        {
            Cfg c = null;
            string source = PathFile;
            try
            {
                if (File.Exists(PathFile)) c = ReadOne(PathFile);
            }
            catch (Exception ex)
            {
                Log.W("配置读取失败：" + ex.Message);
                try { File.Copy(PathFile, PathFile + ".bad", true); } catch { }
            }

            // 主文件缺失时先试 .tmp：那是上一次“已写完、还没替换成功”的最新内容，
            // 再退到 .bak。少了这一步，进程在保存瞬间被结束就会看起来像设置被清空。
            if (c == null)
            {
                string tmp = PathFile + ".tmp";
                try
                {
                    if (File.Exists(tmp))
                    {
                        c = ReadOne(tmp);
                        if (c != null) source = tmp;
                    }
                }
                catch (Exception ex) { Log.W("配置临时文件读取失败：" + ex.Message); }
            }

            // 主文件损坏时尝试上一次保存留下的 .bak，避免直接回默认把用户设置抹掉。
            if (c == null)
            {
                string bak = PathFile + ".bak";
                try
                {
                    if (File.Exists(bak))
                    {
                        c = ReadOne(bak);
                        if (c != null) source = bak;
                    }
                }
                catch (Exception ex) { Log.W("配置备份读取失败：" + ex.Message); }
            }

            if (c == null) c = new Cfg();
            int rawVersion = c.Version;
            c.Normalize();
            // 版本迁移后立刻落盘：否则用户没动任何设置就退出，旧文件里的
            // 240×44 会在下次启动继续被迁移一次，看起来像“设置被改回去了”。
            if (c.Version != rawVersion) { try { WriteFile(c); } catch (Exception ex) { Log.W("配置迁移写回失败：" + ex.Message); } }
            if (source != PathFile) Log.W("配置主文件不可用，已从备份恢复：" + source);
            return c;
        }

        private static Cfg ReadOne(string file)
        {
            string json = File.ReadAllText(file);
            var c = JsonSerializer.Deserialize<Cfg>(json, Options);
            if (c == null) throw new InvalidDataException("配置内容为空");
            return c;
        }

        public static void Save()
        {
            lock (_lock)
            {
                try
                {
                    var c = _c ?? new Cfg();
                    c.Normalize();
                    WriteFile(c);
                }
                catch (Exception ex) { Log.E("配置保存失败：" + ex.Message); }
            }
        }

        private static void WriteFile(Cfg c)
        {
            string json = JsonSerializer.Serialize(c, Options);
            string tmp = PathFile + ".tmp";
            string bak = PathFile + ".bak";
            File.WriteAllText(tmp, json);
            try
            {
                if (File.Exists(PathFile)) File.Replace(tmp, PathFile, bak);
                else File.Move(tmp, PathFile);
            }
            catch (Exception ex)
            {
                // File.Replace 在杀软/索引器占着目标文件时可能只完成一半，
                // 留下“主文件没了、只剩 .tmp”的状态。这里兜底直接覆盖，
                // 保证任何时刻磁盘上都有一份完整配置。
                Log.W("配置替换失败，改用覆盖写入：" + ex.Message);
                File.Copy(tmp, PathFile, true);
                try { File.Delete(tmp); } catch { }
            }
        }

        private static readonly Timer _saveDelay = new Timer(_ => Save(), null, Timeout.Infinite, Timeout.Infinite);

        /// <summary>
        /// UI 滑杆/复选框等连续修改使用防抖保存：350ms 内的多次改动合并成一次磁盘写，
        /// 避免拖动滑杆时在 UI 线程反复同步写 JSON。
        /// </summary>
        public static void RequestSave()
        {
            try { _saveDelay.Change(350, Timeout.Infinite); }
            catch { Save(); }
        }

        /// <summary>退出/重启前强制落盘，取消防抖延迟。</summary>
        public static void Flush()
        {
            try { _saveDelay.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
            Save();
        }

        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static void SaveSnapshot(string name, string json)
        {
            try { File.WriteAllText(Path.Combine(Dir, name), json); } catch { }
        }

        public static string ReadSnapshot(string name)
        {
            try { return File.Exists(Path.Combine(Dir, name)) ? File.ReadAllText(Path.Combine(Dir, name)) : null; }
            catch { return null; }
        }

        public static void DropSnapshot(string name)
        {
            try { File.Delete(Path.Combine(Dir, name)); } catch { }
        }
    }
}


