// File: Ui/MiniCheck.cs
// Namespace: LDD
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LDD
{
    /// <summary>极简白色勾选框，替代系统自带的老式 CheckBox。</summary>
    internal class MiniCheck : Control
    {
        private bool _checked;
        internal float UiScale = 1f;
        public event EventHandler CheckedChanged;

        private int S(int logical)
        {
            return Math.Max(1, (int)Math.Round(logical * (UiScale <= 0.01f ? 1f : UiScale)));
        }

        public MiniCheck()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Width = 22; Height = 22;
            Cursor = Cursors.Hand;
        }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                CheckedChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        protected override void OnClick(EventArgs e)
        {
            if (!Enabled) return;
            Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int d = Math.Min(Width, Height) - S(4);
            var box = new Rectangle((Width - d) / 2, (Height - d) / 2, d, d);
            using (var p = Round(box, S(6)))
            using (var fill = new SolidBrush(_checked && Enabled
                ? Color.FromArgb(64, 238, 242, 248)
                : Color.FromArgb(22, 32, 36, 44)))
            using (var pen = new Pen(Enabled ? Color.FromArgb(110, 238, 242, 248)
                                             : Color.FromArgb(70, 120, 124, 132), Math.Max(1f, S(1))))
            {
                g.FillPath(fill, p);
                g.DrawPath(pen, p);
            }
            if (!_checked) return;
            using (var pen = new Pen(Enabled ? Color.FromArgb(238, 242, 248)
                                             : Color.FromArgb(110, 120, 124, 132), Math.Max(1f, S(2))))
            {
                var a = new PointF(box.X + d * 0.22f, box.Y + d * 0.52f);
                var b = new PointF(box.X + d * 0.43f, box.Y + d * 0.72f);
                var c = new PointF(box.X + d * 0.78f, box.Y + d * 0.30f);
                g.DrawLines(pen, new[] { a, b, c });
            }
        }

        private static GraphicsPath Round(Rectangle r, int rad)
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
    }
}

