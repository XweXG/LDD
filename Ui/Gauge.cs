// File: Ui/Gauge.cs
// Namespace: LDD
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace LDD
{
    /// <summary>
    /// 设置页的数值控件：可拖动轨道、点轨道跳转、滚轮微调、±按钮连按，
    /// 双击右侧数值可以直接键入精确值。旧版只响应 ± 按钮，点轨道和拖动
    /// 都没有任何反应，用户会以为“这个设置不生效”。
    /// </summary>
    internal class Gauge : Control
    {
        public int Min = 0, Max = 100, Step = 1, Value;
        public string Unit = "";
        // 设置窗在 150%/200% 下会把这个控件整体放大；内部刻度、数值框和 +/−
        // 按钮也必须按同一比例布置，否则控件变宽了但按钮仍挤在旧像素位置。
        internal float UiScale = 1f;
        public event EventHandler ValueChanged;

        private int S(int logical)
        {
            return Math.Max(1, (int)Math.Round(logical * (UiScale <= 0.01f ? 1f : UiScale)));
        }

        private bool _minusDown, _plusDown;
        private bool _dragging;
        private TextBox _edit;
        private readonly Timer _repeat = new Timer { Interval = 60 };

        public Gauge()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            Height = 34;
            Cursor = Cursors.Hand;
            _repeat.Tick += (s, e) => { if (_minusDown) Nudge(-Step); else if (_plusDown) Nudge(Step); };
        }

        public void SetValue(int v, bool fire = false)
        {
            v = Snap(v);
            if (v == Value) return;
            Value = v;
            Invalidate();
            if (fire) ValueChanged?.Invoke(this, EventArgs.Empty);
        }

        private int Snap(int v)
        {
            if (Max <= Min) return Min;
            if (v < Min) v = Min;
            if (v > Max) v = Max;
            int step = Math.Max(1, Step);
            // 以 Min 为基准对齐步进，避免拖动后出现 203、207 这种脏值。
            v = Min + (int)Math.Round((v - Min) / (double)step) * step;
            if (v < Min) v = Min;
            if (v > Max) v = Max;
            return v;
        }

        private void Nudge(int d)
        {
            SetValue(Value + d, true);
        }

        private Rectangle TrackRect => new Rectangle(0, S(11), Math.Max(S(24), Width - S(186)), S(10));
        private Rectangle ValueRect => new Rectangle(Width - S(176), S(5), S(72), S(24));
        private Rectangle MinusRect => new Rectangle(Width - S(94), S(6), S(26), S(22));
        private Rectangle PlusRect => new Rectangle(Width - S(42), S(6), S(26), S(22));

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            bool en = Enabled;
            var track = new Rectangle(0, S(12), TrackRect.Width, S(8));
            using (var b = new SolidBrush(en ? Color.FromArgb(56, 58, 64) : Color.FromArgb(40, 40, 44)))
            {
                using (var p = Rounded(track, S(4))) g.FillPath(b, p);
            }
            double pct = (Value - Min) / (double)Math.Max(1, Max - Min);
            int w = Math.Max(S(6), (int)(track.Width * pct));
            using (var b = new SolidBrush(en ? Color.FromArgb(238, 242, 248) : Color.FromArgb(92, 96, 104)))
            {
                using (var p = Rounded(new Rectangle(track.X, track.Y, w, track.Height), S(4))) g.FillPath(b, p);
            }
            // 拖动手柄：没有它，用户不知道轨道可以拖。
            if (en)
            {
                int kx = track.X + Math.Max(0, Math.Min(track.Width - S(12), w - S(6)));
                using (var b = new SolidBrush(Color.FromArgb(248, 250, 253)))
                using (var p = Rounded(new Rectangle(kx, track.Y - S(4), S(12), S(16)), S(6)))
                    g.FillPath(b, p);
            }
            using (var b = new SolidBrush(en ? Color.FromArgb(230, 234, 240) : Color.FromArgb(120, 124, 132)))
            {
                using (var f = new Font("Microsoft YaHei UI", Math.Max(8f, 11.3f * UiScale), FontStyle.Regular, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    g.DrawString(Value + Unit, f, b, ValueRect, sf);
            }
            Btn(g, MinusRect, "−", _minusDown, en);
            Btn(g, PlusRect, "+", _plusDown, en);
        }

        private void Btn(Graphics g, Rectangle r, string t, bool down, bool en)
        {
            using (var b = new SolidBrush(!en ? Color.FromArgb(36, 36, 40) : (down ? Color.FromArgb(74, 76, 84) : Color.FromArgb(48, 50, 56))))
            using (var p = Rounded(r, S(6))) g.FillPath(b, p);
            using (var b = new SolidBrush(en ? Color.FromArgb(225, 230, 238) : Color.FromArgb(110, 114, 122)))
            using (var f = new Font("Segoe UI", Math.Max(8f, 14f * UiScale), FontStyle.Bold, GraphicsUnit.Pixel))
                g.DrawString(t, f, b, new Rectangle(r.X, r.Y - S(1), r.Width, r.Height),
                    new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
        }

        private static GraphicsPath Rounded(Rectangle r, int rad)
        {
            var p = new GraphicsPath();
            int d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 2) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            return p;
        }

        private void ValueFromX(int x)
        {
            var track = TrackRect;
            double pct = Math.Max(0.0, Math.Min(1.0, (x - track.X) / (double)Math.Max(1, track.Width)));
            SetValue((int)Math.Round(Min + pct * (Max - Min)), true);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (!Enabled) return;
            Focus();
            if (MinusRect.Contains(e.Location)) { _minusDown = true; Nudge(-Step); _repeat.Start(); }
            else if (PlusRect.Contains(e.Location)) { _plusDown = true; Nudge(Step); _repeat.Start(); }
            else if (ValueRect.Contains(e.Location))
            {
                if (e.Clicks >= 2) BeginEdit();
            }
            else if (e.X <= TrackRect.Right + S(2))
            {
                // 只有轨道范围内才拖动；轨道与数值框之间的空白不响应，
                // 否则点一下空白就会跳到最大值。
                _dragging = true;
                Capture = true;
                ValueFromX(e.X);
            }
            Invalidate();
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging && (e.Button & MouseButtons.Left) != 0) ValueFromX(e.X);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _minusDown = _plusDown = false;
            _repeat.Stop();
            if (_dragging) { _dragging = false; Capture = false; }
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!Enabled) { base.OnMouseWheel(e); return; }
            // Shift 加速 10 步，方便长区间（比如 60 秒停留）快速定位。
            int mult = (ModifierKeys & Keys.Shift) != 0 ? 10 : 1;
            Nudge(e.Delta > 0 ? Step * mult : -Step * mult);
            base.OnMouseWheel(e);
        }

        private void BeginEdit()
        {
            if (_edit != null) return;
            _edit = new TextBox
            {
                Bounds = new Rectangle(ValueRect.X - S(4), ValueRect.Y, ValueRect.Width + S(4), ValueRect.Height),
                Text = Value.ToString(),
                TextAlign = HorizontalAlignment.Right,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Microsoft YaHei UI", Math.Max(8f, 11.3f * UiScale), FontStyle.Regular, GraphicsUnit.Pixel),
                BackColor = Color.FromArgb(46, 48, 56),
                ForeColor = Color.FromArgb(236, 240, 246)
            };
            _edit.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitEdit(); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; CancelEdit(); }
            };
            _edit.LostFocus += (s, e) => CommitEdit();
            Controls.Add(_edit);
            _edit.Focus();
            _edit.SelectAll();
        }

        private void CommitEdit()
        {
            if (_edit == null) return;
            string t = _edit.Text.Trim();
            if (int.TryParse(t, out int v)) SetValue(v, true);
            CancelEdit();
        }

        private void CancelEdit()
        {
            var box = _edit;
            _edit = null;
            if (box != null)
            {
                Controls.Remove(box);
                box.Dispose();
            }
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            _minusDown = _plusDown = false;
            _dragging = false;
            _repeat.Stop();
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (!_dragging) Cursor = Cursors.Hand;
            base.OnMouseLeave(e);
        }
    }
}
