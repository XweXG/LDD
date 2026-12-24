// File: Ui/Tray.cs
// Namespace: LDD
using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace LDD
{
    internal static class Tray
    {
        private static NotifyIcon _ni;
        private static ContextMenuStrip _menu;

        public static void Init(IslandForm island)
        {
            try
            {
                Icon icon = AppIcon.Small;

                _menu = new ContextMenuStrip();
                _menu.Items.Add("设置", null, (s, e) => UI.OpenSettings());
                _menu.Items.Add("打开调试窗口", null, (s, e) => UI.OpenDebug());
                _menu.Items.Add(new ToolStripSeparator());
                // 暴力模式唯一的“万能出口”：岛被藏起来时如果顶端召出那条路
                // 出意外（被别的置顶窗口挡住、点击没命中），从这里一定能关。
                ToolStripItem brutalItem = _menu.Items.Add("退出暴力模式", null, (s, e) => island.ExitBrutalMode());
                brutalItem.Visible = false;
                ToolStripItem brutalGo = _menu.Items.Add("开启暴力模式", null, (s, e) => island.EnterBrutalMode(true));
                brutalGo.Visible = true;
                _menu.Items.Add(new ToolStripSeparator());
                // 兜底入口：卡片上的「清空」万一被别的窗口挡住/点不准，从这里也能清。
                ToolStripItem clearItem = _menu.Items.Add("清空暂存（0 项）", null, (s, e) => island.ClearPortalNow());
                _menu.Opening += (s, e) =>
                {
                    try { clearItem.Text = "清空暂存（" + PortalHub.Count + " 项）"; } catch { }
                    try
                    {
                        bool on = CFG.C.BrutalMode;
                        brutalItem.Visible = on;
                        brutalGo.Visible = !on;
                    }
                    catch { }
                };
                _menu.Items.Add(new ToolStripSeparator());
                _menu.Items.Add("隐藏", null, (s, e) => { island.Hide(); Mods.Set("tray", MState.Ready, "已隐藏"); });
                _menu.Items.Add("显示", null, (s, e) => { island.Reveal(); });
                _menu.Items.Add("重启", null, (s, e) => App.Restart());
                _menu.Items.Add(new ToolStripSeparator());
                _menu.Items.Add("退出", null, (s, e) => App.Quit());

                _ni = new NotifyIcon
                {
                    Icon = icon,
                    Text = "LDD 灵动岛",
                    Visible = true,
                    ContextMenuStrip = _menu
                };
                _ni.DoubleClick += (s, e) => UI.OpenSettings();
                Log.I("托盘已启动");
            }
            catch (Exception ex)
            {
                Log.E("托盘初始化失败：" + ex.Message);
            }
        }

        /// <summary>托盘气泡：暴力模式这类“开了就改全局”的开关，必须给一次明确提示。</summary>
        public static void Balloon(string title, string body, ToolTipIcon icon = ToolTipIcon.Info)
        {
            try
            {
                if (_ni == null) return;
                _ni.BalloonTipTitle = title ?? "LDD";
                _ni.BalloonTipText = body ?? "";
                _ni.BalloonTipIcon = icon;
                _ni.ShowBalloonTip(6000);
            }
            catch { }
        }

        public static void Dispose()
        {
            try
            {
                if (_ni != null) { _ni.Visible = false; _ni.Dispose(); }
                if (_menu != null) _menu.Dispose();
            }
            catch { }
        }
    }
}
