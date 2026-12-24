// File: Island/IslandModels.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Drawing;

namespace LDD
{
    // UI 与后台线程之间传递的数据模型从 IslandForm 中拆出。
    // 这些类型被 IPC、Notify/Game/Perf 模块共享，集中放在这里便于约束边界。
    internal class NotifyItem
    {
        public string App = "";
        public string Title = "";
        public string Body = "";
        public IntPtr Hwnd;
        public DateTime Time = DateTime.Now;
        public string Key = "";
        // 手机互联消息用手机专属到达动画；PhoneConnect 表示“手机刚连上”的握手卡。
        public bool Phone;
        public bool PhoneConnect;
        public string Brand = "";
    }

    // ui196：设备连接中心事件模型（Mods 事件 "device"）。
    internal class DeviceItem
    {
        public string Id = "";
        public string Name = "";
        public string Detail = "";
        // audio / phone / gamepad / printer / networkprinter / input / wearable / storage / other
        public string Category = "other";
        // 自绘图标键：tws / headphone / speaker / phone / gamepad / printer / network / keyboard / mouse / watch / storage / camera / usb / hub / generic
        public string Glyph = "generic";
        public string Transport = "";
        public string Action = "";
        public bool Connected = true;
        public string EventKind = "connect"; // connect / disconnect / lowbattery
        public int Battery = -1;
        public bool LowBattery;
        public bool Aggregate;
        public int Count = 1;
        public List<string> Glyphs = new List<string>();
        public List<string> Names = new List<string>();
        public bool Test;
        // ui199：虚拟注入设备（外部桥/脚本通过 device-inject 注入；卡面如实标注“虚拟注入”）。
        public bool Virtual;
        public int Seq;
        public long BornMonoMs;
    }

    internal class MediaItem
    {
        public string Title = "";
        public string Artist = "";
        public bool Playing;
        public long PositionMs;
        public long DurationMs;
        public bool CanControl = true;
    }

    internal class PerfItem
    {
        public int Cpu = -1, Gpu = -1, Ram = -1, Battery = -1, Temp = -1;
        public bool Ac = true;
        public string Plan = "";
    }

    internal class GameItem
    {
        public string Name = "";
        public int Fps = -1;
        public bool FpsReady;
    }

    internal class AiTaskItem
    {
        public string Name = "";
        public string Step = "";
        public int Progress = -1;
        public bool Done;
    }

    internal class AiItem
    {
        public string App = "";
        public Bitmap Icon;
        // ui180：外部插件（如 XG Work 的 AI 插件）可带的图标路径（.exe/.ico/.png/.jpg/.bmp）。
        // 为空时 LDD 按应用名自行解析（XG Work 会找 XGWorkShell.exe / xgwork.ico）。
        public string IconPath = "";
        // working / done / error / idle。
        // error（别名 failed）是 ui180 起的“未完成/已停止”终态：显示未完成徽标与原因，不再冒充“已完成”。
        public string State = "idle";
        public string Task = "";
        public string StepText = "";
        public int Progress = -1;
        public int StepIndex;
        public int StepTotal;
        // ui190：AiWatch 探测到的当前阶段（think/search/read/analyze/generate/execute/work），
        // 让卡面标题与实际阶段一致（正在思考 / 正在搜索 / 正在分析 / 正在生成…）。其它来源留空即按旧文案。
        public string Phase = "";
        public List<AiTaskItem> Tasks = new List<AiTaskItem>();
        // AI 软件是当前前台窗口时，卡片常驻到离开前台为止；Leaving 是从前台离开的通知。
        public bool Foreground;
        public bool Leaving;
        // ui180 预留插件字段：working 心跳超时（毫秒，0=不超时）。发送方周期性上报并在 ttlMs 内
        // 至少来一次，否则 LDD 自动收起工作卡，避免发送方崩溃后岛一直转圈。
        public int TtlMs;
        // ui180 预留插件字段：静默握手，只记录“已连接”不弹卡（插件启动时确认通道）。
        public bool Silent;
        // ui183：导出进度模式。Mode="export" 时同一张浮窗按「导出视频/导出照片」的措辞与排版绘制；
        // Media 是导出内容类别（视频/照片/音频/工程），Detail 是补充说明（格式/输出名/阶段），
        // EtaSec 是预计剩余秒数（-1 表示未知）。为兼容旧协议，全部是可选字段。
        public string Mode = "";
        public string Media = "";
        public string Detail = "";
        public int EtaSec = -1;
        // ui195：AI 计时（由 AiWatch 锚定，岛体每帧按单调时钟现算秒数，不依赖轮询刷新）。
        // ElapsedLive=true 时：当前秒数 = floor(ElapsedAnchorSec + (now - ElapsedAnchorMonoMs)/1000)。
        // ElapsedFromApp=true 表示锚点来自客户端自己显示的进行中计时；false 为本地单调兜底。
        public double ElapsedAnchorSec = -1;
        public long ElapsedAnchorMonoMs;
        public bool ElapsedLive;
        public bool ElapsedFromApp;
        public bool ElapsedEnglish;
        public int FinalElapsedSec = -1;

        public bool IsExport
        {
            get { return string.Equals(Mode, "export", StringComparison.OrdinalIgnoreCase); }
        }
        // ui188：AiWatch 自动探测其它 AI 软件（DeepSeek / ChatGPT / 豆包等）的思考·执行状态。
        public bool IsLive
        {
            get { return string.Equals(Mode, "live", StringComparison.OrdinalIgnoreCase); }
        }
        public bool Working { get { return string.Equals(State, "working", StringComparison.OrdinalIgnoreCase); } }
        public bool Done { get { return string.Equals(State, "done", StringComparison.OrdinalIgnoreCase); } }
        public bool Failed
        {
            get
            {
                return string.Equals(State, "error", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(State, "failed", StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
