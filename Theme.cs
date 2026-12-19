using System;
using System.Drawing;
using System.Windows.Forms;

namespace ShelfPress
{
    static class Theme
    {
        public static readonly Color Back = Color.FromArgb(13, 22, 38);
        public static readonly Color Panel = Color.FromArgb(20, 33, 56);
        public static readonly Color Field = Color.FromArgb(28, 45, 74);
        public static readonly Color Line = Color.FromArgb(44, 66, 102);
        public static readonly Color Blue = Color.FromArgb(37, 99, 235);
        public static readonly Color Select = Color.FromArgb(34, 62, 112);
        public static readonly Color Ink = Color.FromArgb(232, 239, 250);
        public static readonly Color Dim = Color.FromArgb(155, 175, 206);
        public static readonly Color Good = Color.FromArgb(96, 214, 148);
        public static readonly Color Warn = Color.FromArgb(247, 190, 92);

        public static Button Button(string text, bool primary, EventHandler click)
        {
            var b = new Button
            {
                Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = primary ? Blue : Field,
                Padding = new Padding(8, 3, 8, 3), Margin = new Padding(0, 0, 8, 0), UseVisualStyleBackColor = false
            };
            b.FlatAppearance.BorderColor = primary ? Blue : Line;
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(59, 122, 250) : Line;
            b.Click += click;
            return b;
        }

        public static Label Label(string text, Color c)
        {
            return new Label { Text = text, AutoSize = true, ForeColor = c, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 8, 4) };
        }

        public static void Grid(DataGridView g, Font font)
        {
            g.Dock = DockStyle.Fill;
            g.Margin = new Padding(0);
            g.BackgroundColor = Theme.Panel;
            g.BorderStyle = BorderStyle.None;
            g.GridColor = Theme.Line;
            g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            g.EnableHeadersVisualStyles = false;
            g.RowHeadersVisible = false;
            g.AllowUserToAddRows = false;
            g.AllowUserToDeleteRows = false;
            g.AllowUserToResizeRows = false;
            g.ReadOnly = true;
            g.MultiSelect = false;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            g.RowTemplate.Height = Math.Max(26, font.Height + 10);
            g.DefaultCellStyle = new DataGridViewCellStyle
            {
                Font = font, BackColor = Theme.Panel, ForeColor = Theme.Ink, SelectionBackColor = Theme.Select,
                SelectionForeColor = Color.White, Padding = new Padding(4, 0, 4, 0), Alignment = DataGridViewContentAlignment.MiddleLeft
            };
            g.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                Font = font, BackColor = Theme.Field, ForeColor = Theme.Ink, SelectionBackColor = Theme.Field,
                SelectionForeColor = Theme.Ink, Padding = new Padding(4)
            };
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        }

        public static Form Dialog(string title, int width, int height)
        {
            return new Form
            {
                Text = title, ClientSize = new Size(width, height), BackColor = Back, ForeColor = Ink,
                Font = new Font("Segoe UI", 9F), StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
                ShowInTaskbar = false, AutoScaleDimensions = new SizeF(96F, 96F), AutoScaleMode = AutoScaleMode.Dpi
            };
        }
    }

    class BlueBar : Control
    {
        int _value;
        public int Value { get { return _value; } set { _value = Math.Max(0, Math.Min(100, value)); Invalidate(); } }
        public BlueBar() { DoubleBuffered = true; Height = 10; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Field);
            using (var b = new SolidBrush(Theme.Blue)) e.Graphics.FillRectangle(b, 0, 0, Width * _value / 100, Height);
        }
    }
}
