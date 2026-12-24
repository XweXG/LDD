// File: Ui/DebugForm.cs
// Namespace: LDD
using System;
using System.Drawing;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace LDD
{
    internal class DebugForm : Form
    {
        private readonly ListBox _logs = new ListBox();
        private readonly ListBox _mods = new ListBox();
        private readonly ListBox _notes = new ListBox();
        private readonly Label _state = new Label();
        private readonly Timer _timer = new Timer { Interval = 1000 };
        private readonly TextBox _cmd = new TextBox();
        private readonly TextBox _out = new TextBox();
        private string _notesStamp = "";

        private class NoteRow
        {
            public NotifyItem Item;
            public override string ToString()
            {
                string body = Item.Body ?? "";
                if (body.Length > 42) body = body.Substring(0, 42) + "…";
                return Item.Time.ToString("HH:mm") + "  " + Item.App + " · " + Item.Title + "  " + body;
            }
        }

        public DebugForm()
        {
            Text = "LDD 调试窗口";
            FormBorderStyle = FormBorderStyle.None;
            Size = new Size(1000, 660);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(22, 22, 24);
            ForeColor = Color.FromArgb(220, 224, 230);
            Font = new Font("Microsoft YaHei UI", 9f);
            DoubleBuffered = true;

            _logs.Dock = DockStyle.Fill;
            _logs.BackColor = Color.FromArgb(16, 16, 18);
            _logs.ForeColor = Color.FromArgb(190, 196, 205);
            _logs.BorderStyle = BorderStyle.None;
            _logs.HorizontalScrollbar = true;

            _mods.Dock = DockStyle.Top;
            _mods.Height = 170;
            _mods.BackColor = Color.FromArgb(16, 16, 18);
            _mods.ForeColor = Color.FromArgb(190, 196, 205);
            _mods.BorderStyle = BorderStyle.None;

            _notes.Dock = DockStyle.Top;
            _notes.Height = 140;
            _notes.BackColor = Color.FromArgb(16, 16, 18);
            _notes.ForeColor = Color.FromArgb(210, 214, 222);
            _notes.BorderStyle = BorderStyle.None;
            _notes.HorizontalScrollbar = true;
            _notes.DoubleClick += (s, e) =>
            {
                var row = _notes.SelectedItem as NoteRow;
                if (row != null) NotifyHub.Jump(row.Item);
            };

            var left = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
            left.Controls.Add(_logs);

            var right = new Panel { Dock = DockStyle.Right, Width = 420, Padding = new Padding(8) };
            _state.Dock = DockStyle.Bottom;
            _state.Height = 88;
            _state.ForeColor = Color.FromArgb(150, 156, 166);
            _cmd.Dock = DockStyle.Bottom;
            _cmd.BackColor = Color.FromArgb(30, 30, 34);
            _cmd.ForeColor = Color.FromArgb(220, 224, 230);
            _cmd.BorderStyle = BorderStyle.FixedSingle;
            _cmd.Text = "get-state";
            _cmd.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) RunCmd(); };
            _out.Dock = DockStyle.Bottom;
            _out.Multiline = true;
            _out.Height = 110;
            _out.BackColor = Color.FromArgb(16, 16, 18);
            _out.ForeColor = Color.FromArgb(190, 196, 205);
            _out.BorderStyle = BorderStyle.None;
            _out.ScrollBars = ScrollBars.Vertical;

            var title = new Label { Text = "模块状态", Dock = DockStyle.Top, Height = 22, ForeColor = Color.FromArgb(238, 242, 248) };
            var noteTitle = new Label { Text = "最近通知（双击跳转）", Dock = DockStyle.Top, Height = 22, ForeColor = Color.FromArgb(238, 242, 248) };
            right.Controls.Add(_out);
            right.Controls.Add(_cmd);
            right.Controls.Add(_state);
            right.Controls.Add(_notes);
            right.Controls.Add(noteTitle);
            right.Controls.Add(_mods);
            right.Controls.Add(title);

            Controls.Add(left);
            Controls.Add(right);

            var head = new Panel { Dock = DockStyle.Top, Height = 36, BackColor = Color.FromArgb(28, 28, 33) };
            var ht = new Label { Text = "LDD 调试窗口", Left = 14, Top = 9, Width = 200, Height = 20, ForeColor = Color.FromArgb(228, 232, 240), Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold) };
            var hx = new Button { Text = "✕", Left = 960, Top = 4, Width = 32, Height = 28, FlatStyle = FlatStyle.Flat, ForeColor = Color.FromArgb(160, 166, 176), BackColor = Color.FromArgb(28, 28, 33) };
            hx.FlatAppearance.BorderSize = 0;
            hx.Click += (s, e) => Close();
            head.Controls.Add(ht);
            head.Controls.Add(hx);
            Point drag = Point.Empty; bool dragging = false;
            head.MouseDown += (s, e) => { dragging = true; drag = e.Location; };
            head.MouseMove += (s, e) => { if (dragging) { Left += e.X - drag.X; Top += e.Y - drag.Y; } };
            head.MouseUp += (s, e) => dragging = false;
            Controls.Add(head);

            foreach (var l in Log.Snapshot()) _logs.Items.Add(l);
            Log.Added += OnLog;
            _timer.Tick += (s, e) => Refresh2();
            _timer.Start();
            Refresh2();
        }

        private void OnLog(string line)
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    _logs.Items.Add(line);
                    while (_logs.Items.Count > 500) _logs.Items.RemoveAt(0);
                    _logs.TopIndex = Math.Max(0, _logs.Items.Count - 1);
                }));
            }
            catch { }
        }

        private void Refresh2()
        {
            _mods.Items.Clear();
            foreach (var m in Mods.All.Values)
                _mods.Items.Add(m.Name + "  ·  " + m.State + (string.IsNullOrEmpty(m.Reason) ? "" : "  ·  " + m.Reason));

            var hs = NotifyHub.History;
            string stamp = hs.Count == 0 ? "" : hs[0].Time.Ticks + "|" + hs[0].Key;
            if (stamp != _notesStamp)
            {
                _notesStamp = stamp;
                _notes.BeginUpdate();
                _notes.Items.Clear();
                for (int i = 0; i < hs.Count; i++) _notes.Items.Add(new NoteRow { Item = hs[i] });
                _notes.EndUpdate();
            }

            var p = PerfHub.Last;
            _state.Text = "管理员：" + (App.IsAdmin ? "是" : "否") + "    模式：" + CFG.C.Mode + "    主题：" + CFG.C.Theme + "\r\n"
                + "CPU " + p.Cpu + "%    GPU " + p.Gpu + "%    RAM " + p.Ram + "%\r\n"
                + "电源计划：" + (string.IsNullOrEmpty(p.Plan) ? "—" : p.Plan) + "\r\n"
                + "TCP 127.0.0.1:" + Pipe.TcpPort + "    管道：" + Pipe.Name;
        }

        private void RunCmd()
        {
            string cmd = _cmd.Text.Trim();
            string resp = Pipe.SendOnce(cmd, 2500);
            _out.Text = resp ?? "命令通道无响应（127.0.0.1:" + Pipe.TcpPort + "）";
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { Nat.DwmAttr(Handle, Nat.DWMWA_USE_IMMERSIVE_DARK_MODE, 1); } catch { }
            try { Nat.SetWindowTheme(Handle, "DarkMode_Explorer", null); } catch { }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            Log.Added -= OnLog;
            base.OnFormClosed(e);
        }
    }
}

