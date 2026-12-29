// File: Ui/SettingsForm.cs
// Namespace: LDD
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace LDD
{
    internal class SettingsForm : Form
    {
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int n);

        private sealed class BufferedPanel : Panel
        {
            public BufferedPanel()
            {
                DoubleBuffered = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }
        }

        private static readonly string[] Pages =
        {
            "常规", "音乐", "小组件", "设备连接", "插件", "游戏监控", "动画参数",
            "性能调度", "显卡优化", "高级调试", "关于", "紧凑胶囊"
        };

        private readonly Panel _nav = new BufferedPanel();
        // 每次发版改这里：用户在多台机器上排查时，先确认跑的是哪个包。
        internal const string BuildTag = "LDD ui221";
        private readonly Panel _host = new BufferedPanel();
        private readonly Label _title = new Label();
        private readonly Button _min = new Button();
        private readonly Button _max = new Button();
        private readonly Button _close = new Button();
        private Rectangle _normalBounds;
        private bool _maxed;
        private readonly Dictionary<int, Panel> _pages = new Dictionary<int, Panel>();
        private readonly Timer _navAnim = new Timer { Interval = 16 };
        private readonly Timer _styleGuard = new Timer { Interval = 500 };
        private readonly Timer _keepAlive = new Timer { Interval = 700 };
        private ComboBox _themeCombo;
        private Panel _themePreview;
        private readonly List<Button> _themeButtons = new List<Button>();
        private bool _userMinimizing;
        private int _sel;
        private int _hover = -1;
        private double _navPos;
        private double _navTarget;
        private int _navTop = 60;
        private int _navRowH = 44;
        private Point _drag;
        private bool _dragging;
        // 设置窗也走和岛体相同的 96-DPI 逻辑坐标体系：所有长度先按逻辑值
        // 设计，再统一乘 _uiScale；字体用像素单位，避免 pt 字体在 150%/200%
        // 下被 GDI+ 二次放大而把固定 20px 的行高挤穿。
        private float _uiScale = 1f;
        private bool _initialBoundsDone;

        private static readonly Color Bg = Color.FromArgb(22, 22, 26);
        private static readonly Color PanelC = Color.FromArgb(28, 28, 33);
        private static readonly Color TextC = Color.FromArgb(228, 232, 240);
        private static readonly Color SubC = Color.FromArgb(148, 154, 164);
        private static readonly Color Accent = Color.FromArgb(238, 242, 248);

        public SettingsForm()
        {
            Text = "LDD 设置";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = false;
            ShowInTaskbar = true;
            // 不让 WinForms 在容器层再自动缩放一次；下面所有几何/字体由
            // SettingsForm 自己按 _uiScale 统一算，避免“控件被系统放大一次、
            // 字体又被 GDI+ 放大一次”的叠乘。
            AutoScaleMode = AutoScaleMode.None;
            _uiScale = UiScaleNow();
            ApplyScaledBounds(true);
            BackColor = Bg;
            ForeColor = TextC;
            Font = UIFont(12f);
            DoubleBuffered = true;

            _title.Text = "LDD 设置";
            _title.SetBounds(S(66), S(14), S(200), S(26));
            _title.Font = UIFont(15f, FontStyle.Bold);
            _title.ForeColor = TextC;

            StyleCaption(_min, "—");
            StyleCaption(_max, "▢");
            StyleCaption(_close, "✕");
            _min.Click += (s, e) => { _userMinimizing = true; WindowState = FormWindowState.Minimized; };
            _max.Click += (s, e) => ToggleMax();
            _close.Click += (s, e) => Close();

            _nav.SetBounds(S(16), S(56), S(150), S(540));
            _nav.BackColor = Color.FromArgb(24, 24, 29);
            _nav.Paint += NavPaint;
            _nav.MouseMove += (s, e) => { int h = Hit(e.Y); if (h != _hover) { _hover = h; _nav.Invalidate(); } };
            _nav.MouseLeave += (s, e) => { _hover = -1; _nav.Invalidate(); };
            _nav.MouseDown += (s, e) =>
            {
                int h = Hit(e.Y);
                if (h >= 0 && h != _sel)
                {
                    _sel = h;
                    _navTarget = h;
                    _navAnim.Start();
                    ShowPage();
                    _nav.Invalidate();
                }
            };

            _host.SetBounds(S(182), S(56), S(722), S(540));
            _host.BackColor = Bg;
            _host.AutoScroll = false;

            Controls.Add(_nav);
            Controls.Add(_host);
            Controls.Add(_title);
            Controls.Add(_min);
            Controls.Add(_max);
            Controls.Add(_close);
            LayoutChrome();

            MouseDown += (s, e) =>
            {
                if (e.Y < S(48))
                {
                    _dragging = true;
                    _drag = new Point(Cursor.Position.X - Left, Cursor.Position.Y - Top);
                }
            };
            MouseMove += (s, e) =>
            {
                if (_dragging)
                {
                    Left = Cursor.Position.X - _drag.X;
                    Top = Cursor.Position.Y - _drag.Y;
                }
            };
            MouseUp += (s, e) => _dragging = false;

            _navAnim.Tick += (s, e) =>
            {
                _navPos += (_navTarget - _navPos) * 0.22;
                if (Math.Abs(_navTarget - _navPos) < 0.02)
                {
                    _navPos = _navTarget;
                    _navAnim.Stop();
                }
                _nav.Invalidate();
            };

            _keepAlive.Tick += (s, e) =>
            {
                if (_userMinimizing || !IsHandleCreated) return;
                bool mini; try { mini = Nat.IsIconic(Handle); } catch { return; }
                SyncThemeUi();
                if (!mini) return;
                // 外部壳层用原生 ShowWindow 最小化时，WinForms 的 WindowState 仍是 Normal，
                // 必须直接看 IsIconic 并用 SW_RESTORE 拉回。
                try { Nat.ShowWindow(Handle, 9); } catch { }
                if (WindowState == FormWindowState.Minimized)
                    WindowState = FormWindowState.Normal;
            };

            // 页面延迟到 OnShown：此时 DeviceDpi 才是窗口所在显示器的真实 DPI，
            // 可以按最终 _uiScale 建控件。构造阶段先只把窗体/导航框搭好。
            LayoutChrome();
        }

        private float UiScaleNow()
        {
            string probe = null;
            try { probe = Environment.GetEnvironmentVariable("LDD_UI_SCALE"); } catch { }
            float s;
            string forced = (probe ?? "").Trim();
            if (float.TryParse(forced, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out s) && s > 0.01f)
                return Math.Max(0.75f, Math.Min(4f, s));
            try { s = DeviceDpi / 96f; } catch { s = 1f; }
            if (s <= 0.01f) s = 1f;
            return Math.Max(0.75f, Math.Min(4f, s));
        }

        private int S(int logical)
        {
            return Math.Max(1, (int)Math.Round(logical * _uiScale));
        }

        private int SF(float logical)
        {
            return Math.Max(1, (int)Math.Round(logical * _uiScale));
        }

        // 字体必须用 Pixel。用 pt 时 Font 会按 Graphics.DpiY 再转一次像素，
        // 在 150% 下 9pt 实际占 18px，而旧行高只有 20px，升降部就会重叠。
        private Font UIFont(float logicalPx, FontStyle style = FontStyle.Regular)
        {
            return new Font("Microsoft YaHei UI", Math.Max(8f, logicalPx * _uiScale),
                style, GraphicsUnit.Pixel);
        }

        private void RefreshUiScale()
        {
            float s = UiScaleNow();
            if (Math.Abs(s - _uiScale) <= 0.005f) return;
            _uiScale = s;
            _initialBoundsDone = false;
        }

        private void ApplyScaledBounds(bool center)
        {
            if (Width < 10 || Height < 10) { }
            var wa = Screen.FromControl(this).WorkingArea;
            int w = Math.Min(S(920), Math.Max(360, wa.Width - S(24)));
            int h = Math.Min(S(620), Math.Max(300, wa.Height - S(48)));
            MinimumSize = new Size(Math.Min(S(520), w), Math.Min(S(360), h));
            if (w == Width && h == Height && _initialBoundsDone) return;
            int left = center
                ? wa.Left + (wa.Width - w) / 2
                : Left + (Width - w) / 2;
            int top = center
                ? wa.Top + (wa.Height - h) / 2
                : Top + (Height - h) / 2;
            Bounds = new Rectangle(left, top, w, h);
            _initialBoundsDone = true;
            ApplyWindowRegion();
        }

        private void ApplyWindowRegion()
        {
            if (!IsHandleCreated) return;
            try
            {
                using (var g = Graphics.FromHwnd(Handle))
                using (var path = RoundRect(new Rectangle(0, 0, ClientSize.Width, ClientSize.Height), S(14)))
                {
                    var rgn = new Region(path);
                    Nat.SetWindowRgn(Handle, rgn.GetHrgn(g), true);
                }
            }
            catch { }
        }

        private void StyleCaption(Button b, string text)
        {
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(48, 49, 58);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(62, 64, 76);
            b.BackColor = Bg;
            b.ForeColor = Color.FromArgb(210, 216, 228);
            b.Font = UIFont(14f, FontStyle.Bold);
            b.TabStop = false;
            b.Cursor = Cursors.Hand;
        }

        private int PageWidth()
        {
            // 用窗体宽度推导，而不是 Page.ClientSize：AutoScroll 内容会把
            // ClientSize 反向撑大，造成同一页里控件宽度不一致、右列被裁掉。
            // 620 是 1280×720 / 高缩放下的安全内容宽度，再宽的屏也不再拉长，
            // 避免数值列和 +/- 跑到页面可见区之外。
            int w = Width > 0 ? Width - S(214) : S(620);
            return Math.Max(S(300), Math.Min(S(620), w));
        }

        private void LayoutChrome()
        {
            if (Width < 100) return;
            int right = Width - S(12);
            _close.SetBounds(right - S(34), S(10), S(34), S(30));
            _max.SetBounds(right - S(72), S(10), S(34), S(30));
            _min.SetBounds(right - S(110), S(10), S(34), S(30));
            _title.SetBounds(S(24), S(14), Math.Max(S(160), Width - S(220)), S(26));
            _nav.SetBounds(S(16), S(56), S(150), Math.Max(S(120), Height - S(72)));
            _host.SetBounds(S(182), S(56), Math.Max(S(240), Width - S(198)), Math.Max(S(120), Height - S(72)));
            UpdateNavMetrics();
        }

        // 自绘导航必须和控件实际 DPI 缩放保持一致，否则 125%/150% 下
        // 绘制行距和点击命中行距会错位，点上面一项会选中下面一项。
        private void UpdateNavMetrics()
        {
            double s = _uiScale > 0.01f ? _uiScale : 1.0;
            int navH = Math.Max(S(120), _nav.Height);
            _navTop = (int)Math.Round(50 * s);
            // 以导航控件自身的绘制高度为准收行距：页面增加到 11 项后，固定 44px
            // 会把末尾（高级/关于）顶出窗口可见区；这里按项数等分并二次夹取，
            // 保证任意 DPI 下最后一项也完整可见、可点中。
            int avail = Math.Max(S(110), navH - _navTop - S(6));
            int maxRow = (int)Math.Round(44 * s);
            int fit = Math.Max(S(20), avail / Math.Max(1, Pages.Length));
            _navRowH = Math.Min(maxRow, fit);
            if (_navTop + _navRowH * Pages.Length > navH - S(2))
                _navRowH = Math.Max(1, (navH - _navTop - S(2)) / Math.Max(1, Pages.Length));
        }

        private void ToggleMax()
        {
            if (_maxed)
            {
                Bounds = _normalBounds;
                _maxed = false;
                _max.Text = "▢";
            }
            else
            {
                _normalBounds = Bounds;
                var wa = Screen.FromControl(this).WorkingArea;
                Bounds = new Rectangle(wa.Left + S(8), wa.Top + S(8), wa.Width - S(16), wa.Height - S(16));
                _maxed = true;
                _max.Text = "❐";
            }
            LayoutChrome();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyWindowRegion();
            LayoutChrome();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // 必须在窗口创建时就带 WS_EX_TOOLWINDOW：XG Flow 的全局注入扫描
                // 只看创建后的扩展样式，晚一步设置就已经被它选进注入名单了。
                if (CFG.C.XgFlowCompat) cp.ExStyle |= 0x00000080;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { if (Nat.SetWindowTheme(_host.Handle, "DarkMode_Explorer", null) != 0) { } } catch { }
            ApplyWindowRegion();
            UpdateNavMetrics();
            _styleGuard.Tick += (s, ev) =>
            {
                if (!CFG.C.XgFlowCompat) return;   // 兼容开关关闭：允许 XG Flow 接管设置窗
                // XG Flow 会给所有大窗口挂 DWM 背板/图层，设置窗被它糊上一层后
                // 文字会发虚、页面像“糊成一坨”。这里持续复位系统背板与分层样式。
                try
                {
                    Nat.DisableAcrylic(Handle);
                    Nat.DwmAttr(Handle, Nat.DWMWA_SYSTEMBACKDROP_TYPE, 1);
                    int ex = Nat.GetWindowLong(Handle, Nat.GWL_EXSTYLE);
                    int want = ex | 0x00000080; // WS_EX_TOOLWINDOW：让 XG Flow 的全局注入扫描跳过本进程
                    if ((want & 0x00080000) != 0) want &= ~0x00080000;
                    want &= ~Nat.WS_EX_TOPMOST;
                    if (want != ex) Nat.SetWindowLong(Handle, Nat.GWL_EXSTYLE, want);
                    if ((ex & Nat.WS_EX_TOPMOST) != 0)
                        Nat.SetWindowPos(Handle, Nat.HWND_NOTOPMOST, 0, 0, 0, 0,
                            0x0001 | 0x0002 | 0x0010);
                }
                catch { }
            };
            _styleGuard.Start();
            _keepAlive.Start();
        }

        internal bool UserMinimizing { get { return _userMinimizing; } }

        internal void RecoverFromMinimize()
        {
            if (!IsHandleCreated || _userMinimizing) return;
            try
            {
                if (!Nat.IsWindowVisible(Handle)) Nat.ShowWindow(Handle, 5);
                else Nat.ShowWindow(Handle, 9);
            }
            catch { }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        }

        private void ApplyCompatWindowStyle()
        {
            if (!IsHandleCreated) return;
            try
            {
                int ex = Nat.GetWindowLong(Handle, Nat.GWL_EXSTYLE);
                int want = CFG.C.XgFlowCompat ? (ex | 0x00000080) : (ex & ~0x00000080);
                if (CFG.C.XgFlowCompat) want &= ~0x00080000;
                if (want != ex)
                    Nat.SetWindowLong(Handle, Nat.GWL_EXSTYLE, want);
            }
            catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;

            // 构造时窗口还没有 HWND，DeviceDpi 可能仍按 96 返回。这里按真实
            // 显示器 DPI 重新取比例并把窗口/页面整体重建一次。
            float before = _uiScale;
            RefreshUiScale();
            if (Math.Abs(before - _uiScale) > 0.005f) ApplyScaledBounds(true);
            ApplyCompatWindowStyle();
            LayoutChrome();
            // 这个窗口是单例复用的：开关/下拉的初始值在第一次构建页面时就定死了。
            // 岛那边退出暴力模式、或从托盘改了任何配置后，这里不重建就会一直
            // 显示旧状态——用户看到的就是“设置里暴力模式还是开着的”。
            // 每次打开全部重建一遍，代价是几十个控件，远小于“状态不一致”的代价。
            if (_pages.Count > 0)
            {
                foreach (var p in _pages.Values) { try { p.Dispose(); } catch { } }
                _pages.Clear();
                _host.Controls.Clear();
            }
            ShowPage();
            _nav.Invalidate();
            _keepAlive.Start();
        }

        protected override void WndProc(ref Message m)
        {
            // 0x007E = WM_DISPLAYCHANGE。显示器换分辨率时 DPI 可能不变，
            // 不能只靠 OnDpiChanged；否则设置窗还按旧屏尺寸，右侧和底部被裁。
            if (m.Msg == 0x007E)
            {
                BeginInvoke(new Action(() =>
                {
                    if (!IsHandleCreated) return;
                    RefreshUiScale();
                    _initialBoundsDone = false;
                    ApplyScaledBounds(false);
                    LayoutChrome();
                    RebuildPage();
                    _nav.Invalidate();
                }));
            }
            base.WndProc(ref m);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            // 跨显示器/WM_DPICHANGED：不能只让 WinForms 改窗口大小，页面里
            // 的固定行高、字体和列宽必须一起按新比例重建。
            BeginInvoke(new Action(() =>
            {
                if (!IsHandleCreated) return;
                float before = _uiScale;
                RefreshUiScale();
                if (Math.Abs(before - _uiScale) <= 0.005f) return;
                ApplyScaledBounds(true);
                LayoutChrome();
                RebuildPage();
                _nav.Invalidate();
            }));
        }

        private static GraphicsPath RoundRect(Rectangle r, int rad)
        {
            var p = new GraphicsPath();
            int d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            return p;
        }

        private int Hit(int y)
        {
            for (int i = 0; i < Pages.Length; i++)
            {
                int top = _navTop + i * _navRowH;
                if (y >= top - 2 && y < top + _navRowH) return i;
            }
            return -1;
        }

        private void NavPaint(object s, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var b = new SolidBrush(TextC))
            using (var f = UIFont(14f, FontStyle.Bold))
                g.DrawString("LDD", f, b, new Point(S(18), S(14)));
            using (var b = new SolidBrush(SubC))
            using (var f = UIFont(11f))
                g.DrawString("灵动岛控制台", f, b, new Point(S(18), S(38)));

            for (int i = 0; i < Pages.Length; i++)
            {
                var row = new Rectangle(S(8), _navTop + i * _navRowH, _nav.Width - S(16), _navRowH - S(6));
                if (i == _sel)
                {
                    // 选中底板滑到当前项，页面切换不再瞬间闪跳
                    int y = _navTop + (int)Math.Round(_navPos * _navRowH);
                    using (var b = new SolidBrush(Color.FromArgb(42, 44, 50)))
                        FillRound(g, b, new Rectangle(S(8), y, _nav.Width - S(16), _navRowH - S(6)), S(8));
                }
                else if (i == _hover)
                    using (var b = new SolidBrush(Color.FromArgb(32, 32, 38))) FillRound(g, b, row, S(8));

                var c = i == _sel ? Accent : (i == _hover ? TextC : SubC);
                using (var b = new SolidBrush(c))
                using (var f = UIFont(12f))
                using (var sf = new StringFormat
                {
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter,
                    FormatFlags = StringFormatFlags.NoWrap
                })
                    g.DrawString(Pages[i], f, b,
                        new RectangleF(row.X + S(12), row.Y, row.Width - S(16), row.Height), sf);
            }
        }

        private static void FillRound(Graphics g, Brush b, Rectangle r, int rad)
        {
            using (var p = RoundRect(r, rad)) g.FillPath(b, p);
        }

        // ---------- page scaffold ----------
        private int _y;
        private Panel _page;

        private Panel NewPage(string title, string desc)
        {
            _page = new BufferedPanel { Dock = DockStyle.Fill, BackColor = Bg, AutoScroll = true, Visible = false };
            _page.HandleCreated += (s, e) => { try { Nat.ShowScrollBar(_page.Handle, 1, false); } catch { } };
            _page.ControlAdded += (s, e) => { try { Nat.ShowScrollBar(_page.Handle, 1, false); } catch { } };
            _host.Controls.Add(_page);
            _page.SuspendLayout();
            _y = S(10);
            int pageW = PageWidth();
            var t = new Label { AutoSize = false,  Text = title, Left = S(8), Top = _y, Width = pageW, Height = S(30), ForeColor = TextC, Font = UIFont(17.3f, FontStyle.Bold), AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            _page.Controls.Add(t);
            _y += S(36);
            if (!string.IsNullOrEmpty(desc))
            {
                var d = new Label { AutoSize = false,  Text = desc, Left = S(8), Top = _y, Width = pageW, Height = S(36), ForeColor = SubC, Font = UIFont(11.3f), AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                _page.Controls.Add(d);
                _y += S(42);
            }
            return _page;
        }

        private void LabelRow(string label, string hint = null)
        {
            int pageW = PageWidth();
            var l = new Label { AutoSize = false,  Text = label, Left = S(8), Top = _y + S(4), Width = pageW, Height = S(24), ForeColor = Accent, Font = UIFont(12f, FontStyle.Bold), AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            _page.Controls.Add(l);
            _y += S(26);
            if (hint != null)
            {
                var h = new Label { AutoSize = false,  Text = hint, Left = S(8), Top = _y, Width = pageW, Height = S(32), ForeColor = SubC, Font = UIFont(11f), AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                _page.Controls.Add(h);
                _y += S(34);
            }
        }

        private void RowText(string label, string value)
        {
            int pageW = PageWidth();
            var l = new Label { AutoSize = false,  Text = label, Left = S(8), Top = _y + S(4), Width = S(150), Height = S(24), ForeColor = SubC, Font = UIFont(12f) };
            var v = new Label { AutoSize = false,  Text = value, Left = S(170), Top = _y + S(4), Width = Math.Max(S(180), pageW - S(170)), Height = S(24), ForeColor = TextC, Font = UIFont(12f), AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            _page.Controls.Add(l); _page.Controls.Add(v);
            _y += S(30);
        }

        private void RowGauge(string label, int min, int max, int step, string unit, Func<int> get, Action<int> set, bool enabled = true, bool peek = false)
        {
            int pageW = PageWidth();
            var l = new Label { AutoSize = false,  Text = label, Left = S(8), Top = _y + S(6), Width = S(150), Height = S(24), ForeColor = SubC, Font = UIFont(12f) };
            var g = new Gauge { Left = S(170), Top = _y, Width = Math.Max(S(220), pageW - S(180)), Height = S(34), UiScale = _uiScale, Anchor = AnchorStyles.Top | AnchorStyles.Left, Min = min, Max = max, Step = step, Unit = unit };
            g.SetValue(get());
            g.Enabled = enabled;
            g.ValueChanged += (s, e) => { set(g.Value); CFG.RequestSave(); App.Island?.ApplyMode(true); if (peek) App.Island?.PreviewPeek(1200); };
            _page.Controls.Add(l); _page.Controls.Add(g);
            _y += S(40);
        }

        private void RowToggle(string label, bool value, Action<bool> set, bool enabled = true, string hint = null)
        {
            int pageW = PageWidth();
            var c = new MiniCheck { Left = S(170), Top = _y + S(3), Width = S(22), Height = S(22), UiScale = _uiScale, Checked = value, Enabled = enabled };
            var l = new Label { AutoSize = false,  Text = label, Left = S(8), Top = _y + S(4), Width = S(155), Height = S(24), ForeColor = enabled ? SubC : Color.FromArgb(96, 100, 108), Font = UIFont(12f) };
            var h = hint == null ? null : new Label { AutoSize = false,  Text = hint, Left = S(200), Top = _y + S(4), Width = Math.Max(S(100), pageW - S(208)), Height = S(24), ForeColor = SubC, Font = UIFont(11f), AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            c.CheckedChanged += (s, e) => { set(c.Checked); CFG.RequestSave(); };
            _page.Controls.Add(l); _page.Controls.Add(c);
            if (h != null) _page.Controls.Add(h);
            _y += S(34);
        }

        private ComboBox RowCombo(string label, string[] items, int index, Action<int> set, bool enabled = true, string hint = null,
            Func<int, bool> itemEnabled = null)
        {
            int pageW = PageWidth();
            int comboW = Math.Max(S(180), Math.Min(S(300), pageW - S(180)));
            var l = new Label { AutoSize = false,  Text = label, Left = S(8), Top = _y + S(4), Width = S(150), Height = S(24), ForeColor = enabled ? SubC : Color.FromArgb(96, 100, 108), Font = UIFont(12f) };
            var c = new ComboBox { Left = S(170), Top = _y, Width = comboW, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(38, 38, 44), ForeColor = TextC, Enabled = enabled, Font = UIFont(12f) };
            foreach (var i in items) c.Items.Add(i);
            if (index >= 0 && index < c.Items.Count) c.SelectedIndex = index;
            int applied = c.SelectedIndex;
            bool reverting = false;

            if (itemEnabled != null)
            {
                c.DrawMode = DrawMode.OwnerDrawFixed;
                c.ItemHeight = S(22);
                c.DrawItem += (s, e) =>
                {
                    if (e.Index < 0) return;
                    bool on = itemEnabled(e.Index);
                    using (var bg = new SolidBrush((e.State & DrawItemState.Selected) != 0
                        ? Color.FromArgb(58, 62, 72) : Color.FromArgb(38, 38, 44)))
                        e.Graphics.FillRectangle(bg, e.Bounds);
                    using (var fg = new SolidBrush(on ? TextC : Color.FromArgb(105, 109, 118)))
                        e.Graphics.DrawString(c.Items[e.Index].ToString(), e.Font ?? this.Font, fg, e.Bounds.Left + S(6), e.Bounds.Top + S(3));
                };
            }

            void ApplyCombo()
            {
                if (reverting) return;
                int idx = c.SelectedIndex;
                if (idx < 0 || idx == applied) return;
                if (itemEnabled != null && !itemEnabled(idx))
                {
                    // 灰置项不能真正被选中：鼠标点到它时回到上一次有效主题，
                    // 避免配置进入一个运行时不支持的枚举。
                    reverting = true;
                    try { c.SelectedIndex = applied; }
                    finally { reverting = false; }
                    return;
                }
                applied = idx;
                set(idx);
                CFG.RequestSave();
            }
            c.SelectedIndexChanged += (s, e) => ApplyCombo();
            // 部分自绘/被壳层注入的环境里 ComboBox 的 SelectedIndexChanged 偶尔不派发，
            // 因此再挂 SelectionChangeCommitted 与 DropDownClosed 两个兜底。
            c.SelectionChangeCommitted += (s, e) => ApplyCombo();
            c.DropDownClosed += (s, e) => ApplyCombo();
            c.MouseUp += (s, e) => ApplyCombo();
            _page.Controls.Add(l); _page.Controls.Add(c);
            if (hint != null)
            {
                int avail = pageW - S(180) - comboW - S(8);
                if (avail >= S(90))
                {
                    var h = new Label { AutoSize = false,  Text = hint, Left = S(180) + comboW, Top = _y + S(4), Width = avail, Height = S(24), ForeColor = Color.FromArgb(130, 136, 146), Font = UIFont(11f), AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                    _page.Controls.Add(h);
                }
                else
                {
                    // 窄窗时把提示移到下一行，避免和下拉框抢同一段横向空间。
                    var h = new Label { AutoSize = false,  Text = hint, Left = S(170), Top = _y + S(26), Width = comboW, Height = S(24), ForeColor = Color.FromArgb(130, 136, 146), Font = UIFont(11f), AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                    _page.Controls.Add(h);
                    _y += S(24);
                }
            }
            _y += S(40);
            return c;
        }

        private Button RowButton(string text, Action act, int width = 160)
        {
            return Button(text, act, width);
        }

        private Button Button(string text, Action act, int width = 160)
        {
            var b = new Button
            {
                Text = text, Left = S(170), Top = _y, Width = S(width), Height = S(32),
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(48, 50, 56), ForeColor = TextC,
                Font = UIFont(12f),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(92, 96, 106);
            b.Click += (s, e) => act();
            _page.Controls.Add(b);
            _y += S(42);
            return b;
        }

        private void Gap(int px = 10) => _y += S(px);

        // ---------- pages ----------
        private void DrawThemePreview(Graphics g, Rectangle r)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            var theme = CFG.C.Theme;
            var rr = new Rectangle(0, 0, r.Width - 1, r.Height - 1);

            // 预览不再用突兀的椭圆色块：用 28×9 的桌面缩略色场双三次放大，
            // 再叠主题暗层，能直接看出“高斯”和“云母”的材质差别。
            if (theme == IslandTheme.Gaussian ||
                (theme == IslandTheme.Mica && ThemeSupport.IsWindows11))
            {
                using (var small = new Bitmap(28, 9, PixelFormat.Format32bppArgb))
                {
                    for (int y = 0; y < 9; y++)
                    {
                        for (int x = 0; x < 28; x++)
                        {
                            int t = x * 100 / 27;
                            int u = y * 100 / 8;
                            int cr, cg, cb;
                            if (theme == IslandTheme.Gaussian)
                            {
                                if (t < 50) { cr = 52 + t; cg = 82 + t * 2 / 5; cb = 106 + t / 5; }
                                else { cr = 102 + (t - 50) * 3 / 2; cg = 102 + (t - 50) * 11 / 10; cb = 94 + (t - 50) * 4 / 5; }
                                cr += u / 8; cg += u / 12; cb += u / 10;
                            }
                            else
                            {
                                if (t < 50) { cr = 72 + t; cg = 86 + t; cb = 106 + t * 4 / 5; }
                                else { cr = 122 + (t - 50) * 6 / 5; cg = 136 + (t - 50) * 4 / 5; cb = 146 + (t - 50) * 2 / 5; }
                                cr += u / 10; cg += u / 10; cb += u / 8;
                            }
                            small.SetPixel(x, y, Color.FromArgb(
                                Math.Max(0, Math.Min(255, cr)),
                                Math.Max(0, Math.Min(255, cg)),
                                Math.Max(0, Math.Min(255, cb))));
                        }
                    }
                    using (var path = RoundRect(rr, S(14)))
                    {
                        g.SetClip(path);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(small, rr);
                        g.ResetClip();
                    }
                }
            }

            int shadeAlpha = theme == IslandTheme.Gaussian ? 96 :
                (theme == IslandTheme.Mica ? 92 : (theme == IslandTheme.XgfLow ? 235 : 255));
            var shade = ThemePalette.Shade(theme, shadeAlpha);
            using (var path = RoundRect(rr, S(14)))
            using (var b = new LinearGradientBrush(rr, shade.Top, shade.Bottom, LinearGradientMode.Vertical))
                g.FillPath(b, path);

            if (theme == IslandTheme.Mica)
            {
                using (var b = new LinearGradientBrush(new Rectangle(0, 0, r.Width, S(18)),
                    Color.FromArgb(34, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical))
                    g.FillRectangle(b, S(8), 0, r.Width - S(16), S(18));
            }
            else if (theme == IslandTheme.XgfLow)
            {
                using (var b = new LinearGradientBrush(new Rectangle(0, 0, r.Width, S(16)),
                    Color.FromArgb(35, 130, 146, 156), Color.FromArgb(0, 130, 146, 156), LinearGradientMode.Vertical))
                    g.FillRectangle(b, S(8), 0, r.Width - S(16), S(16));
            }
            using (var pen = new Pen(Color.FromArgb(45, 255, 255, 255), Math.Max(1f, S(1))))
            using (var path = RoundRect(rr, S(14)))
                g.DrawPath(pen, path);
            string name = ThemePalette.Name(theme);
            string desc = ThemePalette.Description(theme);
            using (var b = new SolidBrush(Color.FromArgb(235, 240, 246)))
            using (var f = UIFont(12f, FontStyle.Bold))
                g.DrawString(name, f, b, new PointF(S(18), S(8)));
            using (var b = new SolidBrush(Color.FromArgb(188, 198, 210)))
            using (var f = UIFont(10f))
                g.DrawString(desc, f, b, new RectangleF(S(18), S(36), Math.Max(S(80), r.Width - S(36)), S(18)),
                    new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
        }

        private void SyncThemeUi()
        {
            if (_themeCombo == null || _themePreview == null || !_themePreview.IsHandleCreated) return;
            int idx = ThemePalette.IndexOf(CFG.C.Theme);
            if (!_themeCombo.DroppedDown && _themeCombo.SelectedIndex != idx)
                _themeCombo.SelectedIndex = idx;
            for (int i = 0; i < _themeButtons.Count; i++)
            {
                var b = _themeButtons[i];
                var th = ThemePalette.At(i);
                bool on = ThemePalette.IsAvailable(th);
                bool active = CFG.C.Theme == th;
                b.BackColor = !on ? Color.FromArgb(30, 31, 35) :
                    (active ? Color.FromArgb(36, 92, 146) : Color.FromArgb(48, 50, 56));
                b.FlatAppearance.BorderColor = !on ? Color.FromArgb(54, 57, 63) :
                    (active ? Color.FromArgb(92, 168, 232) : Color.FromArgb(92, 96, 106));
            }
            _themePreview.Invalidate();
        }

        /// <summary>诊断/验收用：直接跳到指定设置页（0 起），与左侧导航点击等价。</summary>
        internal void GoPage(int idx)
        {
            if (idx < 0 || idx >= Pages.Length) return;
            _sel = idx;
            _navTarget = idx;
            _navPos = idx;
            ShowPage();
            _nav.Invalidate();
        }

        private void ShowPage()
        {
            if (_pages.TryGetValue(_sel, out var cached))
            {
                foreach (var p in _pages.Values) p.Visible = false;
                _page = cached;
                _page.Visible = true;
                _page.AutoScrollPosition = new Point(0, 0);
                _page.BringToFront();
                return;
            }

            _host.SuspendLayout();
            try
            {
                // 只保留当前页，避免旧页面的控件和新页面叠在一起。
                // 之前缓存十个 Dock=Fill 页面，切换后旧页控件仍会透出来，
                // 看起来就是“糊成一坨”、标签和别人的输入框重叠。
                foreach (var old in _pages.Values)
                {
                    _host.Controls.Remove(old);
                    old.Dispose();
                }
                _pages.Clear();

                switch (_sel)
                {
                    case 0: PageGeneral(); break;
                    case 1: PageMusic(); break;
                    case 2: PageWidgets(); break;
                    case 3: PageDevices(); break;
                    case 4: PagePlugins(); break;
                    case 5: PageGame(); break;
                    case 6: PageAnim(); break;
                    case 7: PagePower(); break;
                    case 8: PageNvidia(); break;
                    case 9: PageAdvanced(); break;
                    case 10: PageAbout(); break;
                    case 11: PageCompact(); break;
                    default: PageAbout(); break;
                }
                if (_page != null)
                {
                    _pages[_sel] = _page;
                    foreach (var p in _pages.Values) p.Visible = p == _page;
                    _page.ResumeLayout(true);
                    _page.Visible = true;
                    _page.AutoScrollPosition = new Point(0, 0);
                }
            }
            finally { _host.ResumeLayout(true); }
        }

        private void RebuildPage()
        {
            if (_pages.TryGetValue(_sel, out var old))
            {
                _pages.Remove(_sel);
                _host.Controls.Remove(old);
                old.Dispose();
            }
            ShowPage();
        }

        private void PageGeneral()
        {
            NewPage("常规", "三种形态、四套主题、置顶与防捕获。滑杆可直接拖动、点轨道跳转、双击右侧数字输入精确值，滚轮微调（Shift 加速）。");
            LabelRow("形态与主题");
            RowCombo("形态", new[] { "常驻胶囊", "顶部隐藏", "刘海模拟" }, (int)CFG.C.Mode, i =>
            {
                CFG.C.Mode = (IslandMode)i;
                App.Island?.ApplyMode(false);
                if (i == 2 && CFG.C.NotchHeight < 20) CFG.C.NotchHeight = 32;
            }, true, CFG.C.Mode == IslandMode.Notch ? "刘海：常驻 3.45:1 胶囊，展开与常驻胶囊模式 1:1 同款卡片" : null);
            Panel themePreview = null;
            ComboBox themeCombo = null;
            void ApplyThemeIndex(int i)
            {
                var theme = ThemePalette.At(i);
                if (!ThemePalette.IsAvailable(theme)) return;
                CFG.C.Theme = theme;
                App.Island?.ApplyTheme();
                CFG.RequestSave();
                themePreview?.Invalidate();
            }
            string[] themeItems = { "高斯模糊", "微软云母", "纯黑", "XGF low" };
            themeCombo = RowCombo("主题", themeItems, ThemePalette.IndexOf(CFG.C.Theme), ApplyThemeIndex, true,
                ThemeSupport.HasXgFlow ? "XGF low 已启用" : "XGF low 未安装，已灰置",
                idx => ThemePalette.IsAvailable(ThemePalette.At(idx)));
            _themeCombo = themeCombo;
            int pageW = PageWidth();
            themePreview = new Panel { Left = S(170), Top = _y, Width = Math.Max(S(240), Math.Min(S(400), pageW - S(170))), Height = S(70), BackColor = Color.FromArgb(18, 19, 23), Anchor = AnchorStyles.Top | AnchorStyles.Left };
            _themePreview = themePreview;
            themePreview.Paint += (s, e) => DrawThemePreview(e.Graphics, new Rectangle(0, 0, themePreview.Width, themePreview.Height));
            _page.Controls.Add(themePreview);
            _y += S(80);
            // 下拉框之外再给四个直接点击的主题键，避免某些壳层注入后
            // ComboBox 的原生下拉不派发消息，用户点主题没有任何反应。
            // XGF low 未安装时按钮灰置且不可点。
            _themeButtons.Clear();
            int btnW = Math.Max(S(54), Math.Min(S(94), (pageW - S(188)) / 4));
            for (int ti = 0; ti < ThemePalette.Order.Length; ti++)
            {
                int idx = ti;
                var theme = ThemePalette.At(ti);
                bool on = ThemePalette.IsAvailable(theme);
                bool active = CFG.C.Theme == theme;
                var b = new Button
                {
                    Text = ThemePalette.ShortName(theme), Left = S(170) + ti * (btnW + S(6)), Top = _y, Width = btnW, Height = S(30),
                    FlatStyle = FlatStyle.Flat, Font = UIFont(11.5f),
                    BackColor = !on ? Color.FromArgb(30, 31, 35) :
                        (active ? Color.FromArgb(36, 92, 146) : Color.FromArgb(48, 50, 56)),
                    ForeColor = on ? TextC : Color.FromArgb(110, 114, 122),
                    Enabled = on,
                    Cursor = on ? Cursors.Hand : Cursors.Default
                };
                b.FlatAppearance.BorderColor = !on ? Color.FromArgb(54, 57, 63) :
                    (active ? Color.FromArgb(92, 168, 232) : Color.FromArgb(92, 96, 106));
                b.Click += (s, e) =>
                {
                    ApplyThemeIndex(idx);
                    if (themeCombo != null && themeCombo.SelectedIndex != idx) themeCombo.SelectedIndex = idx;
                    themePreview.Invalidate();
                    SyncThemeUi();
                };
                _page.Controls.Add(b);
                _themeButtons.Add(b);
            }
            _y += S(36);
            if (!ThemeSupport.HasXgFlow)
            {
                var note = new Label
                {
                    Text = "XGF low 需要本机安装 XG Flow；当前未检测到，主题已灰置不可选。",
                    Left = S(170), Top = _y, Width = Math.Max(S(240), pageW - S(170)), Height = S(24),
                    ForeColor = Color.FromArgb(170, 150, 112),
                    Font = UIFont(11f),
                    AutoEllipsis = true
                };
                _page.Controls.Add(note);
                _y += S(26);
            }
            Gap(2);
            LabelRow("几何参数（位置锁定：屏幕顶边居中，不可拖动；常驻最小 80×20）");
            bool notch = CFG.C.Mode == IslandMode.Notch;
            RowGauge("常驻宽度", Cfg.MinWidth, 600, 2, " px", () => CFG.C.Width, v => CFG.C.Width = v, !notch, true);
            RowGauge("常驻高度", Cfg.MinHeight, 160, 1, " px", () => CFG.C.Height, v => CFG.C.Height = v, !notch, true);
            RowGauge("X 偏移（已锁定 0）", -960, 960, 1, " px", () => 0, v => { }, false, true);
            RowGauge("Y 偏移（已锁定 0）", -200, 400, 1, " px", () => 0, v => { }, false, true);
            RowGauge("刘海高度", 24, 140, 2, " px", () => CFG.C.NotchHeight, v => CFG.C.NotchHeight = v, notch, true);

            Gap();
            LabelRow("行为");
            RowToggle("全局置顶", CFG.C.Topmost, v => { CFG.C.Topmost = v; if (App.Island != null) App.Island.TopMost = v; }, true, "150ms 节流改 Z 序");
            RowToggle("防录屏捕获", CFG.C.CaptureProtect, v => { CFG.C.CaptureProtect = v; App.Island?.ApplyCapture(); }, true, "WDA_EXCLUDEFROMCAPTURE");
            RowToggle("开机自启", CFG.C.AutoStart, v => { CFG.C.AutoStart = v; App.AutoStartEnsure(); }, true, "管理员运行时用计划任务（无 UAC，帧率可用）");
            if (!App.IsAdmin)
            {
                var note = new Label { AutoSize = false,  Text = "当前为普通权限：电源计划、显卡驱动设置（NVAPI DRS）普通权限即可写入；仅『硬件加速 GPU 计划』等系统项需要管理员。", Left = S(8), Top = _y, Width = PageWidth(), Height = S(24), ForeColor = Color.FromArgb(230, 160, 120), Font = UIFont(11.3f), AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                _page.Controls.Add(note); _y += S(28);
                RowButton("以管理员身份重启", () => App.RelaunchAsAdmin());
            }
        }

        private void PageMusic()
        {
            NewPage("音乐", "媒体信息来自系统 SMTC；频谱来自 WASAPI 回环。");
            LabelRow("播放行为");
            RowToggle("频谱显示", CFG.C.SpectrumOn, v => { CFG.C.SpectrumOn = v; }, true, "20 段对数频带，静音自动归零");
            RowToggle("允许播放时自动展开", CFG.C.MusicAutoExpand, v => { CFG.C.MusicAutoExpand = v; }, true, "播放开始时自动展示一次；手动收起后不再反复弹出");
            Gap();
            RowText("当前媒体", (_mediaInfo()));
            RowText("采集状态", Mods.Get("media")?.State + " " + (Mods.Get("media")?.Reason ?? ""));
            RowText("静音归零", "峰值低于 2% 时 20 段全部归零");
        }

        private string _mediaInfo()
        {
            return "SMTC 会话（点击灵动岛查看）";
        }

        private void PageWidgets()
        {
            NewPage("小组件", "决定哪些系统事件会把灵动岛唤出。");
            RowToggle("通知弹窗", CFG.C.NotifyOn, v => { CFG.C.NotifyOn = v; Mods.Set("notify", v ? MState.Ready : MState.Disabled, v ? "" : "已关闭"); }, true, "通知中心 Toast（微信 / QQ / 系统）+ 自绘弹窗 OCR + 手机互联；已过滤 Edge 恢复页面、主窗口与界面文字误报");
            RowToggle("音量条", CFG.C.VolumeWidget, v => CFG.C.VolumeWidget = v, true, "系统音量事件驱动");
            RowToggle("游戏帧率", CFG.C.GameWidget, v => CFG.C.GameWidget = v, true, "需已选游戏进程");
            RowToggle("性能面板", CFG.C.PerfWidget, v => CFG.C.PerfWidget = v, true, "双击灵动岛唤出");
            RowToggle("传送门（文件 / 文件夹拖入暂存）", CFG.C.PortalEnabled, v =>
            {
                CFG.C.PortalEnabled = v;
                App.Island?.ApplyPortalDrop();
            }, true, "把文件拖到岛上暂存，之后从卡片里拖出去即复制；点行可在资源管理器定位");
            long portalBytes = PortalHub.TotalBytes;
            string portalSize = portalBytes < 1024 ? (portalBytes + " B")
                : (portalBytes < 1024 * 1024 ? Math.Max(1, portalBytes / 1024) + " KB"
                : (portalBytes / 1024.0 / 1024.0).ToString("F1") + " MB");
            RowText("传送门暂存", PortalHub.Count == 0 ? "空" :
                (PortalHub.Count + " 个文件 · " + portalSize));
            RowButton("清空传送门暂存", () =>
            {
                PortalHub.Clear();
                App.Island?.BeginInvoke(new Action(() => App.Island.Collapse()));
                BeginInvoke(new Action(RebuildPage));
            }, 180);
            Gap();
            RowGauge("展开停留", 600, 60000, 100, " ms", () => CFG.C.ExpandHoldMs, v => CFG.C.ExpandHoldMs = v, true);
            RowGauge("刘海停留（仅刘海模式）", 600, 60000, 100, " ms", () => CFG.C.NotchHoldMs, v => CFG.C.NotchHoldMs = v, CFG.C.Mode == IslandMode.Notch);
        }

        private void PageDevices()
        {
            NewPage("设备连接", "全设备连接中心（DeviceHub）：蓝牙 / 有线 USB / 2.4G 接收器 / 网络设备统一接入。通知类别默认全部开启，可按需逐项关闭。");
            RowText("运行状态", DeviceHub.StatusText());
            RowButton("立即扫描一次", () => { DeviceHub.ScanNow(); CFG.RequestSave(); BeginInvoke(new Action(RebuildPage)); }, 160);
            Gap(2);
            LabelRow("通知类别（默认全部开启）", "对应事件到达时显示设备专属矢量图标卡；类别关闭只抑制通知，不影响其它类别。");
            RowToggle("设备通知总开关", CFG.C.DeviceNotifyOn, v =>
            {
                CFG.C.DeviceNotifyOn = v;
                Mods.Set("devices", v ? MState.Ready : MState.Disabled, v ? "监听中" : "设备通知总开关已关闭");
            }, true, "DeviceHub 主开关");
            RowToggle("音频设备（耳机 / 音箱）", CFG.C.DeviceNotifyAudio, v => CFG.C.DeviceNotifyAudio = v, true, "TWS / 头戴 / 音箱");
            RowToggle("手机连接", CFG.C.DeviceNotifyPhone, v => CFG.C.DeviceNotifyPhone = v, true, "USB 调试 / 跨屏互联桥接窗口多信号");
            RowToggle("游戏手柄", CFG.C.DeviceNotifyGamepad, v => CFG.C.DeviceNotifyGamepad = v, true, "Xbox / DualSense / HID 手柄");
            RowToggle("打印机（USB / 本地）", CFG.C.DeviceNotifyPrinter, v => CFG.C.DeviceNotifyPrinter = v, true, "USBPRINT / Printer 类");
            RowToggle("网络打印机", CFG.C.DeviceNotifyNetworkPrinter, v => CFG.C.DeviceNotifyNetworkPrinter = v, true, "winspool 共享队列 / IP 端口");
            RowToggle("键盘 / 鼠标", CFG.C.DeviceNotifyInput, v => CFG.C.DeviceNotifyInput = v, true, "USB / 蓝牙 / 2.4G");
            RowToggle("穿戴设备", CFG.C.DeviceNotifyWearable, v => CFG.C.DeviceNotifyWearable = v, true, "智能手表 / 手环");
            RowToggle("存储与其它外设", CFG.C.DeviceNotifyOther, v => CFG.C.DeviceNotifyOther = v, true, "U 盘 / 移动硬盘 / 摄像头等");
            Gap(2);
            LabelRow("提醒行为");
            RowToggle("低电量提醒", CFG.C.DeviceBatteryNotify, v => CFG.C.DeviceBatteryNotify = v, true, "仅在读取到真实 BLE 电量且降到 20% 及以下时提醒一次");
            RowToggle("全屏应用时抑制", CFG.C.DeviceSuppressFullscreen, v => CFG.C.DeviceSuppressFullscreen = v, true, "前台全屏窗口覆盖整个屏幕时只记日志不弹卡");
            int[] holdVals = { 2000, 3000, 4000, 6000, 8000 };
            string[] holdLabels = { "2 秒", "3 秒", "4 秒（默认）", "6 秒", "8 秒" };
            int holdIdx = 2;
            for (int i = 0; i < holdVals.Length; i++) if (holdVals[i] == CFG.C.DeviceHoldMs) holdIdx = i;
            RowCombo("设备卡停留", holdLabels, holdIdx, idx => { CFG.C.DeviceHoldMs = holdVals[Math.Max(0, Math.Min(holdVals.Length - 1, idx))]; }, true, "到点自动收回，不影响其它正在进行的卡");
            Gap(4);
            LabelRow("图形自检（注入通道，不伪造真实设备）", "走正式 device 事件通道与同一套卡片/图标/动效，仅用于检查 UI 与回归；不会写入真实设备状态，也不会冒充真机连接。");
            Action<string, string> test = (glyph, action) =>
            {
                DeviceHub.EmitTest(glyph, action);
            };
            Action<string, string, string, string, string, string> row = (t1, g1, a1, t2, g2, a2) =>
            {
                int saveY = _y;
                var b1 = new Button
                {
                    Text = t1, Left = S(170), Top = saveY, Width = S(166), Height = S(30),
                    FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(46, 50, 58), ForeColor = TextC, Font = UIFont(11.5f), Cursor = Cursors.Hand
                };
                b1.FlatAppearance.BorderColor = Color.FromArgb(84, 92, 106);
                b1.Click += (s, e) => test(g1, a1);
                var b2 = new Button
                {
                    Text = t2, Left = S(346), Top = saveY, Width = S(166), Height = S(30),
                    FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(46, 50, 58), ForeColor = TextC, Font = UIFont(11.5f), Cursor = Cursors.Hand
                };
                b2.FlatAppearance.BorderColor = Color.FromArgb(84, 92, 106);
                b2.Click += (s, e) => test(g2, a2);
                _page.Controls.Add(b1); _page.Controls.Add(b2);
                _y = saveY + S(38);
            };
            row("测试：无线耳机", "tws", "connect", "测试：头戴耳机", "headphone", "connect");
            row("测试：蓝牙音箱", "speaker", "connect", "测试：手机连接", "phone", "connect");
            row("测试：游戏手柄", "gamepad", "connect", "测试：打印机", "printer", "connect");
            row("测试：网络打印机", "network", "connect", "测试：键盘", "keyboard", "connect");
            row("测试：鼠标", "mouse", "connect", "测试：智能手表", "watch", "connect");
            row("测试：USB 存储", "storage", "connect", "测试：摄像头", "camera", "connect");
            row("测试：三设备聚合", "hub", "connect", "测试：低电量 15%", "tws", "low");
            row("测试：设备断开", "tws", "disconnect", "测试：USB 通用", "usb", "connect");
            Gap(4);
            RowButton("返回顶部并刷新", () => RebuildPage(), 160);
        }

        private void PagePlugins()
        {
            NewPage("插件", "模块独立熔断：任一模块故障只置灰自身，不影响主程序。");
            LabelRow("外部壳层兼容");
            RowToggle("XG Flow 兼容模式", CFG.C.XgFlowCompat, v =>
            {
                CFG.C.XgFlowCompat = v;
                XgFlowCompat.Set(v);
                ApplyCompatWindowStyle();
                if (v) App.Island?.EnsureTopmost(true);
            }, true, "只在主题切到 XGF low 时原生接入 XG Flow 的 UI 共生引擎；其它主题只保留 effect.excluded=ldd 硬隔离，不混色、不叠材质");
            RowText("XG Flow 配置", XgFlowCompat.Status());
            RowText("运行联动", XgFlowCompat.DetailStatus());
            Gap(2);
            LabelRow("Xbox 模式（Windows 11 FSE）", "新版 Xbox 模式一次只合成一个应用窗口，第三方桌面悬浮层会被系统隐藏；LDD 自动停止无意义的置顶争抢，并把 Xbox 壳层排除出游戏误判。");
            RowText("Xbox 状态", XboxMode.ActiveSummary());
            RowButton("退出 Xbox 模式并显示 LDD（Win+F11）", () =>
            {
                string r = XboxMode.RequestExit();
                Log.I("设置页：" + r);
                RebuildPage();
            }, 180);
            var xgLink = XgFlowCompat.Link;
            string materialText = xgLink.SkinMode > 0
                ? "任务栏材质 " + (xgLink.SkinPreset.Length > 0 ? xgLink.SkinPreset : ("#" + xgLink.SkinMode)) +
                  " · RGB " + xgLink.SkinColor.R + "," + xgLink.SkinColor.G + "," + xgLink.SkinColor.B
                : "未启用任务栏材质，LDD 使用自身冷白强调色";
            RowText("材质联动", materialText);
            RowText("共生引擎", XgFlowCompat.NativeMaterialPath.Length > 0
                ? "XGF 主题已接入共享 L1–L4 材质纹理 · 边缘光 " + xgLink.EdgeLight + " · 环境光 " + xgLink.AmbientLight
                : "当前主题不接入 XG 材质；只有 XGF low 才作为共生节点共享材质/色温/光效");
            RowText("兼容方式", "非 XGF 主题只屏蔽 XG Flow 的全局注入；XGF 主题才共享 UI 共生材质纹理与动效时钟，不再走 16% 混色。");
            RowButton("重新应用并刷新联动", () =>
            {
                XgFlowCompat.Set(CFG.C.XgFlowCompat);
                XgFlowCompat.Refresh(true);
                App.Island?.EnsureTopmost(true);
                RebuildPage();
            }, 180);
            RowButton("唤醒 XG Flow", () => { XgFlowCompat.RunLinkCommand("open"); }, 180);
            Gap();
            LabelRow("模块状态");
            foreach (var m in Mods.All.Values)
            {
                var color = m.State == MState.Ready ? Color.FromArgb(238, 242, 248)
                          : m.State == MState.Disabled ? Color.FromArgb(142, 148, 158)
                          : Color.FromArgb(238, 242, 248);
                var l = new Label
                {
                    Text = m.Name + "   [" + m.State + "]   " + (m.Reason ?? ""),
                    Left = S(8), Top = _y, Width = PageWidth(), Height = S(24), ForeColor = color, Font = UIFont(12f), AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                };
                _page.Controls.Add(l); _y += S(28);
            }
            Gap();
            RowButton("刷新模块状态", () => RebuildPage(), 140);
        }

        private void PageGame()
        {
            NewPage("游戏监控", "自动识别带游戏平台/引擎特征的全屏游戏窗口；也可在下方额外勾选进程名（适合窗口化游戏或未被自动识别的游戏）。前台或全屏运行都算游戏会话。");
            RowButton("重新枚举窗口", () => { GameHub.Refresh(); RebuildPage(); }, 140);
            Gap(4);

            var list = new Panel { Left = S(8), Top = _y, Width = PageWidth(), Height = S(250), AutoScroll = true, BackColor = Color.FromArgb(24, 24, 29), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            int rowW = Math.Max(S(220), PageWidth() - S(90));
            int yy = S(6);
            var seen = new HashSet<string>();
            foreach (var w in GameHub.Windows)
            {
                if (w.Process.Length == 0 || !seen.Add(w.Process)) continue;
                var cb = new CheckBox
                {
                    Left = S(10), Top = yy + S(6), Width = S(18), Height = S(18),
                    Checked = CFG.C.GameProcesses.Contains(w.Process),
                    FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(24, 24, 29)
                };
                var icon = new PictureBox { Left = S(36), Top = yy + S(1), Width = S(28), Height = S(28), SizeMode = PictureBoxSizeMode.Zoom, Image = w.Icon, BackColor = Color.Transparent };
                var txt = new Label
                {
                    Text = w.Process + "   " + (w.Title.Length > 40 ? w.Title.Substring(0, 40) : w.Title),
                    Left = S(72), Top = yy + S(6), Width = rowW, Height = S(24), ForeColor = TextC, Font = UIFont(11.3f), AutoEllipsis = true
                };
                cb.CheckedChanged += (s, e) =>
                {
                    if (cb.Checked)
                    {
                        if (!CFG.C.GameProcesses.Contains(w.Process)) CFG.C.GameProcesses.Add(w.Process);
                    }
                    else CFG.C.GameProcesses.Remove(w.Process);
                    CFG.RequestSave();
                };
                list.Controls.Add(cb); list.Controls.Add(icon); list.Controls.Add(txt);
                yy += S(34);
                if (yy > S(260)) break;
            }
            _page.Controls.Add(list);
            _y += S(260);

            LabelRow("开局动作");
            RowToggle("启动游戏时自动清理内存", CFG.C.CleanOnGame, v => CFG.C.CleanOnGame = v, true,
                "小火箭升空 → 风扇旋转清理；全屏游戏自动识别，仅整理占用 >80MB 的后台进程工作集");

            LabelRow("帧率采集器（PresentMon 2.6.0，ETW，不注入）");
            RowText("路径", string.IsNullOrEmpty(CFG.C.PresentMonPath) ? "内置版本（首次使用释放到 %LOCALAPPDATA%\\LDD\\tools）" : CFG.C.PresentMonPath);
            RowText("状态", GameHub.Windows.Count + " 个候选窗口；" + (App.IsAdmin ? "管理员权限可采集帧率" : "需以管理员身份运行才能采集帧率"));
            RowButton("选择 PresentMon.exe", () =>
            {
                using (var d = new OpenFileDialog { Filter = "PresentMon|PresentMon.exe|可执行|*.exe" })
                {
                    if (d.ShowDialog() == DialogResult.OK) { CFG.C.PresentMonPath = d.FileName; CFG.RequestSave(); RebuildPage(); }
                }
            }, 200);
        }

        private void PageAnim()
        {
            NewPage("动画参数", "悬停微放大、按下微缩、松手按高度展开并带过冲回弹；刘海模式常驻为胶囊，展开与常驻模式 1:1 复用同尺寸圆角卡片。");
            RowGauge("动画时长", 60, 800, 5, " ms", () => CFG.C.AnimMs, v => CFG.C.AnimMs = v, true);
            RowGauge("回弹强度", 0, 200, 5, " %", () => CFG.C.Bounce, v => CFG.C.Bounce = v, true);
            RowText("刘海展开", "已与常驻胶囊模式 1:1 统一：同宽、同高、同 22px 圆角、同排版，不再单独缩放");
            LabelRow("说明", "回弹只缩放展开过冲：0% 不过冲，100% 默认，200% 双倍。");
            Gap();
            RowText("实际材质", MaterialName());
        }

        private string MaterialName()
        {
            switch (CFG.C.Theme)
            {
                case IslandTheme.Black: return "纯黑（不透明）";
                case IslandTheme.Mica:
                    return ThemeSupport.IsWindows11
                        ? "微软云母（Win11 DWM 原生能力 + 壁纸染色）"
                        : "微软云母（非 Win11 自渲染回退）";
                case IslandTheme.XgfLow:
                    return ThemeSupport.HasXgFlow ? "XGF low（XG Flow 低开销兼容）" : "XGF low（未安装 XG Flow，不可用）";
                default: return "高斯模糊（桌面采样 + 双层盒式模糊）";
            }
        }

        private void PagePower()
        {
            NewPage("整机性能调度", "改系统参数前先落盘快照，退出/异常/下次启动三处都能回滚。");
            var plans = PerfHub.Plans;
            var names = plans.Select(p => p.Name).ToArray();
            // 修复：注册表 ActivePowerScheme 是大写 GUID、子键名是小写，之前大小写敏感比较永远匹配不上，
            // 下拉框永远显示第 0 项（平衡），选“平衡”又被 idx==applied 直接吞掉 → 用户感觉“电源计划没法用”。
            string activeGuid = PerfHub.ActivePlanGuid();
            int activeIdx = -1;
            for (int k = 0; k < plans.Count; k++)
                if (string.Equals(plans[k].Guid, activeGuid, StringComparison.OrdinalIgnoreCase)) { activeIdx = k; break; }
            string activeName = activeIdx >= 0 ? plans[activeIdx].Name : (activeGuid.Length > 0 ? activeGuid : "未知");
            RowText("当前生效", activeName);
            var combo = RowCombo("电源计划", names, Math.Max(0, activeIdx), i =>
            {
                bool ok = PerfHub.SetPlan(plans[i].Guid);
                if (ok)
                {
                    CFG.C.PowerPlanGuid = plans[i].Guid;
                    Log.I("设置页切换电源计划：" + plans[i].Name + " (" + plans[i].Guid + ")");
                }
                else
                {
                    MessageBox.Show(this, "切换电源计划失败：" + plans[i].Name + "\n系统拒绝了电源方案切换（详见 LDD.log）。", "LDD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                BeginInvoke(new Action(RebuildPage));
            }, true, "选中即生效（含卓越性能，若系统存在）");
            RowButton("应用并写入快照", () =>
            {
                if (combo.SelectedIndex >= 0)
                {
                    var pick = plans[combo.SelectedIndex];
                    bool ok = PerfHub.SetPlan(pick.Guid);
                    if (ok) CFG.C.PowerPlanGuid = pick.Guid;
                    else MessageBox.Show(this, "切换电源计划失败，详见 LDD.log。", "LDD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                CFG.RequestSave();
                BeginInvoke(new Action(RebuildPage));
            }, 180);
            RowToggle("游戏进程优先级提升", CFG.C.GameBoost, v => CFG.C.GameBoost = v, true, "HIGH，禁用 RealTime");
            RowToggle("后台进程节流", CFG.C.BackgroundThrottle, v => CFG.C.BackgroundThrottle = v, false, "需逐进程授权，本版未开放");
            RowToggle("暴力模式（压制全部非游戏后台）", CFG.C.BrutalMode,
                v => { if (v) App.Island?.EnterBrutalMode(true); else App.Island?.ExitBrutalMode(); },
                true, "每 30 秒清一次 · CPU 电源与显卡功率拉满 · 岛转黑色并隐藏 · 系统关键进程与安全软件不压制");
            RowToggle("显示电池信息", CFG.C.BatteryUi, v => { CFG.C.BatteryUi = v; App.Island?.ApplyMode(true); }, true, "性能卡多一行电池；台式机自动隐藏");
            Gap();
            var p = PerfHub.Last;
            RowText("CPU", p.Cpu + " %");
            RowText("GPU", p.Gpu < 0 ? "不可用（无 NVML）" : (p.Gpu + " %  " + (p.Temp > 0 ? p.Temp + "℃" : "")));
            RowText("内存", p.Ram + " %");
            RowText("电池", p.Battery < 0 ? "台式机 / 无电池" : (p.Battery + "%  " + (p.Ac ? "交流" : "电池")));
            RowText("管理员", App.IsAdmin ? "是" : "否（电源计划与显卡驱动设置仍可写入）");
            if (!App.IsAdmin) RowButton("以管理员身份重启", () => App.RelaunchAsAdmin());
            Gap();
            RowButton("刷新读数", () => RebuildPage(), 120);
        }

        private static readonly (string name, string[] opts)[] NvItems =
        {
            ("电源管理模式", new[] { "自适应", "最高性能优先", "最优功率" }),
            ("垂直同步", new[] { "由应用决定", "强制开", "强制关" }),
            ("低延迟模式", new[] { "关", "开", "超高" }),
            ("帧率限制", new[] { "关", "60", "120", "144", "165", "240" }),
            ("DLSS 帧生成", new[] { "关", "开" }),
            ("Reflex 低延迟", new[] { "关", "开", "增强" }),
            ("硬件加速 GPU 计划", new[] { "关", "开" }),
            ("G-SYNC", new[] { "关", "全屏", "窗口与全屏" }),
            ("三重缓冲", new[] { "关", "开" }),
            ("各向异性过滤", new[] { "应用控制", "2x", "4x", "8x", "16x" }),
            ("抗锯齿模式", new[] { "应用控制", "关", "多重采样", "超级采样" }),
            ("抗锯齿级别", new[] { "应用控制", "2x", "4x", "8x" }),
            ("纹理过滤质量", new[] { "高质量", "质量", "性能", "高性能" }),
            ("负 LOD 偏移", new[] { "允许", "锁定" }),
            ("线程优化", new[] { "自动", "开", "关" }),
            ("着色器缓存大小", new[] { "默认", "无限制", "1GB", "10GB" }),
            ("最大预渲染帧数", new[] { "应用控制", "1", "2", "3", "4" }),
            ("VR 预渲染帧", new[] { "应用控制", "1", "2", "3", "4" }),
            ("OpenGL 渲染 GPU", new[] { "自动", "独立显卡" }),
            ("CUDA GPU", new[] { "全部", "独立显卡" }),
            ("显示器缩放模式", new[] { "纵横比", "全屏", "无缩放" }),
            ("色彩输出", new[] { "RGB", "YCbCr422", "YCbCr444" }),
            ("动态范围", new[] { "SDR", "HDR10" })
        };

        private static string NvHint(int idx)
        {
            if (NvProfile.IsHags(idx)) return App.IsAdmin ? "系统项 · 重启生效" : "系统项 · 需管理员";
            if (!NvProfile.IsPresetOnly(idx)) return null;
            switch (idx)
            {
                case 2: return "仅预设 · 无 DRS 接口";
                case 5: return "仅预设 · 游戏内控制";
                case 18: case 19: return "仅预设 · 需多显卡";
                default: return "仅预设 · 属显示输出项";
            }
        }

        private static int NvCfg(int idx)
        {
            return CFG.C.NvSettings != null && CFG.C.NvSettings.TryGetValue("nv" + idx, out int v) ? v : 0;
        }

        private void ApplyNvOption(int idx, int sel)
        {
            if (CFG.C.NvSettings == null) CFG.C.NvSettings = new Dictionary<string, int>();
            CFG.C.NvSettings["nv" + idx] = sel;
            CFG.RequestSave();
            string label = NvItems[idx].name + " = " + NvItems[idx].opts[Math.Max(0, Math.Min(NvItems[idx].opts.Length - 1, sel))];
            if (NvProfile.IsPresetOnly(idx)) { Log.I("显卡设置（仅保存预设）：" + label); return; }
            if (NvProfile.IsHags(idx))
            {
                string herr = NvProfile.ApplyHags(sel, out bool reboot);
                if (herr.Length > 0)
                {
                    Log.W("显卡设置写入失败（硬件加速 GPU 计划）：" + herr);
                    MessageBox.Show(this, herr, "LDD · 显卡优化", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    BeginInvoke(new Action(RebuildPage));
                }
                else Log.I("显卡系统项写入：" + label + (reboot ? "（重启后生效）" : ""));
                return;
            }
            string e = NvProfile.Apply(idx, sel, NvCfg(10), NvCfg(11));
            if (e.Length > 0)
            {
                Log.W("显卡设置写入驱动失败：" + label + " → " + e);
                MessageBox.Show(this, NvItems[idx].name + " 写入驱动失败：\n" + e, "LDD · 显卡优化", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                BeginInvoke(new Action(RebuildPage));
            }
            else Log.I("显卡设置写入驱动：" + label);
        }

        private void PageNvidia()
        {
            NewPage("显卡与游戏优化", "直接读写 NVIDIA 驱动全局配置（NVAPI DRS，普通权限即可写入）；标『仅预设』的项驱动未开放接口，只保存在本机预设。");
            string gpu = GpuName();
            if (gpu.Length == 0)
            {
                RowText("检测结果", "未检测到 NVIDIA 显卡或 NVML 不可用，本页功能隐藏。");
                return;
            }
            RowText("显卡", gpu);
            RowText("驱动接口", NvDrs.Status + (NvDrs.Available ? " · 普通权限可写" : " · 仅保存预设"));
            RowText("权限", App.IsAdmin ? "管理员（HAGS 等系统项也可写）" : "普通用户（驱动设置可写；HAGS 需管理员）");
            int[] live = NvProfile.ReadAll(CFG.C.NvSettings);
            if (NvDrs.Available) CFG.RequestSave();
            for (int i = 0; i < NvItems.Length; i++)
            {
                var item = NvItems[i];
                int cur = live != null && i < live.Length ? live[i] : 0;
                if (cur < 0 || cur >= item.opts.Length) cur = 0;
                int cap = i;
                RowCombo(item.name, item.opts, cur, sel => ApplyNvOption(cap, sel), true, NvHint(cap));
            }
            Gap();
            RowButton("全部应用（写入驱动）", () =>
            {
                string sum = NvProfile.ApplyAll(CFG.C.NvSettings, NvItems.Select(x => x.name).ToArray(), out int drvOk, out int failed, out int presetOnly, out int needAdmin);
                CFG.RequestSave();
                MessageBox.Show(this, sum, "LDD · 显卡优化", MessageBoxButtons.OK, failed > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                BeginInvoke(new Action(RebuildPage));
            }, 200);
            RowButton("读回驱动当前值", () => RebuildPage(), 160);
            RowButton("恢复驱动默认（清除本页写入）", () =>
            {
                if (MessageBox.Show(this, "将删除本页写入 NVIDIA 驱动全局配置的全部覆盖项，恢复为驱动默认值。继续？", "LDD · 显卡优化", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                string sum = NvProfile.ResetAll(out _, out _);
                MessageBox.Show(this, sum, "LDD · 显卡优化", MessageBoxButtons.OK, MessageBoxIcon.Information);
                BeginInvoke(new Action(RebuildPage));
            }, 260);
            if (!App.IsAdmin) RowButton("以管理员身份重启（用于 HAGS 等系统项）", () => App.RelaunchAsAdmin(), 300);
        }

        private static string GpuName()
        {
            try
            {
                if (Nat.NvmlInit() != 0) return "";
                if (Nat.NvmlDeviceGetCount(out uint n) != 0 || n == 0) return "";
                if (Nat.NvmlDeviceGetHandleByIndex(0, out IntPtr d) != 0) return "";
                var sb = new StringBuilder(96);
                Nat.nvmlDeviceGetName(d, sb, 96);
                return sb.ToString();
            }
            catch { return ""; }
        }

        private void PageAdvanced()
        {
            NewPage("高级调试", "调试窗口默认不实例化，只有从菜单打开时才创建可视化树。");
            RowButton("打开调试窗口", () => UI.OpenDebug(), 180);
            RowButton("复制 IPC 管道名", () =>
            {
                Clipboard.SetText(@"\\.\pipe\" + Pipe.Name);
                MessageBox.Show(this, "已复制：" + Pipe.Name);
            }, 180);
            Gap();
            RowText("管道名", @"\\.\pipe\" + Pipe.Name);
            RowText("可用命令", "get-state / set-mode floating|hidden|notch / theme gaussian|mica|black|xgf-low / trigger notify|volume|media|game|perf / quit");
            RowText("配置目录", CFG.Dir);
            RowText("日志文件", System.IO.Path.Combine(CFG.Dir, "LDD.log"));
            RowText("模块数", Mods.All.Count.ToString());
            Gap();
            RowButton("重置全部配置", () =>
            {
                if (MessageBox.Show(this, "将恢复默认参数并重启程序，确定？", "LDD", MessageBoxButtons.YesNo) == DialogResult.Yes)
                {
                    try { System.IO.File.Delete(CFG.PathFile); } catch { }
                    App.Restart();
                }
            }, 180);
        }

        private void PageCompact()
        {
            try { DndWatch.Refresh(); } catch { }
            NewPage("紧凑胶囊", "不展开消息/设备/音乐/AI/解压时，常驻胶囊只横向拉长、高度不变，两端展示运行中的任务图标或进度。点击对应图标可随时展开查看。");
            LabelRow("总开关与免打扰");
            RowToggle("仅胶囊显示（总开关）", CFG.C.CompactOnly, v =>
            {
                CFG.C.CompactOnly = v;
                App.Island?.OnCompactEnvironmentChanged("设置：仅胶囊总开关");
            }, true, "开：所有持续任务不自动展开，只留常驻胶囊两端图标");
            RowToggle("跟随 Windows 专注 / 免打扰", CFG.C.CompactFollowDnd, v =>
            {
                CFG.C.CompactFollowDnd = v;
                App.Island?.OnCompactEnvironmentChanged("设置：跟随免打扰");
            }, true, "系统进入专注/免打扰时自动按“仅胶囊”处理");
            RowText("当前 Windows 状态", DndWatch.IsActive ? ("免打扰生效中（" + DndWatch.Source + "）") : "未处于免打扰");
            Gap();
            LabelRow("分类自定义", "每项三档：跟随总开关 → 按上面的总开关/免打扰决定；始终仅胶囊 / 始终自动展开 为固定策略（“始终自动展开”会忽略总开关与免打扰）。");
            string[] modes = { "跟随总开关", "始终仅胶囊", "始终自动展开" };
            RowCombo("消息通知", modes, Math.Clamp(CFG.C.CompactNotifyMode, 0, 2),
                v => { CFG.C.CompactNotifyMode = v; App.Island?.OnCompactEnvironmentChanged("设置：消息策略"); },
                true, "仅胶囊时右上角铃铛+未读数，不展开通知正文");
            RowCombo("AI 任务", modes, Math.Clamp(CFG.C.CompactAiMode, 0, 2),
                v => { CFG.C.CompactAiMode = v; App.Island?.OnCompactEnvironmentChanged("设置：AI策略"); },
                true, "仅胶囊时左端 AI 图标+进度%");
            RowCombo("音乐播放", modes, Math.Clamp(CFG.C.CompactMediaMode, 0, 2),
                v => { CFG.C.CompactMediaMode = v; App.Island?.OnCompactEnvironmentChanged("设置：音乐策略"); },
                true, "仅胶囊时用均衡器/音符替代展开媒体卡");
            RowCombo("设备连接（耳机等）", modes, Math.Clamp(CFG.C.CompactDeviceMode, 0, 2),
                v => { CFG.C.CompactDeviceMode = v; App.Island?.OnCompactEnvironmentChanged("设置：设备策略"); },
                true, "仅胶囊时显示已连接设备图标+电量");
            RowCombo("解压进度", modes, Math.Clamp(CFG.C.CompactExtractMode, 0,2),
                v => { CFG.C.CompactExtractMode = v; App.Island?.OnCompactEnvironmentChanged("设置：解压策略"); },
                true, "默认“始终仅胶囊”，不抢屏；点压缩包图标看进度条卡");
            Gap();
            LabelRow("解压进度捕获", "自动识别常见解压软件的进行中窗口并读取进度百分比（优先真实进度条/UIA，读不到时显示滑动不确定进度，不伪造数字）。");
            RowToggle("自动捕获应用解压进度", CFG.C.ExtractCaptureOn, v =>
            {
                CFG.C.ExtractCaptureOn = v;
                App.Island?.OnCompactEnvironmentChanged("设置：解压捕获开关");
            }, true, "支持 WinRAR / 7-Zip / Bandizip / 360压缩 / 资源管理器等");
            RowText("捕获状态", ExtractHub.StatusText());
            RowText("手动收回", "展开中的进行中任务（AI/音乐/设备/解压）点一下收回后，会记住“只留紧凑胶囊”，直到任务结束或再次点图标展开。");
            RowText("生效方式", "本页开关立即生效并自动保存，无需重启。");
        }

        private void PageAbout()
        {
            NewPage("关于", "LDD 灵动岛 · 单文件 exe，无运行时依赖。");
            RowText("版本", BuildTag + " (WinForms)");
            RowText("形态", CFG.C.Mode.ToString());
            RowText("材质", MaterialName());
            RowText("权限", App.IsAdmin ? "管理员" : "普通用户");
            RowText("进程", Process.GetCurrentProcess().Id.ToString());
            RowText("几何自检", App.Island?.GeometryDiag() ?? "-");
            RowText("配置", CFG.PathFile);
            Gap();
            RowText("说明", "材质优先级最高：CPU/内存超标也不降材质，只做非视觉优化。");
            RowText("通知", "事件钩子 + 轮询兜底 + OCR 取文；手机连接/跨屏互联走通知中心，手机消息也能进岛；点击岛先让位再物理点击源弹窗，随后激活应用。");
            RowText("帧率", "内置 PresentMon 2.6.0（ETW），需管理员权限；无权限时显示“需管理员运行”。");
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try { _styleGuard.Stop(); _styleGuard.Dispose(); } catch { }
            try { _keepAlive.Stop(); _keepAlive.Dispose(); } catch { }
            base.OnFormClosed(e);
        }
    }
}














