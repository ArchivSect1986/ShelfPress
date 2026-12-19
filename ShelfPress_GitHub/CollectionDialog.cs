using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ShelfPress
{
    // Asks for a collection's name and picture. Yes = one collection, No = separate sets.
    class CollectionDialog : Form
    {
        readonly List<string> _art;
        readonly TextBox _name = new TextBox();
        readonly PictureBox _pic = new PictureBox(), _icon = new PictureBox();
        readonly Label _note = Theme.Label("", Theme.Dim);
        Bitmap _own;      // the user's picture, or null for the one made from the games

        public string CollectionName { get { return _name.Text.Trim(); } }

        public CollectionDialog(List<Game> games, string size)
        {
            _art = games.Select(g => Stores.FindWideArt(g.AppId, games.Count <= 4)).Where(f => f != null).Take(10).ToList();
            Text = games.Count + " games ticked";
            ClientSize = new Size(640, 520);
            BackColor = Theme.Back;
            ForeColor = Theme.Ink;
            Font = new Font("Segoe UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18) };
            t.Controls.Add(Theme.Label("Put them together as one collection? Setup then lets you tick which games to install.", Theme.Ink));
            t.Controls.Add(Theme.Label(size, Theme.Dim));
            t.Controls.Add(Theme.Label("Collection name", Theme.Dim));
            _name.Text = CollectionBuilder.SuggestName(games.Select(g => g.Name));
            _name.Width = 600;
            _name.MaxLength = 60;
            _name.BackColor = Theme.Field;
            _name.ForeColor = Theme.Ink;
            _name.BorderStyle = BorderStyle.FixedSingle;
            _name.Margin = new Padding(0, 0, 0, 10);
            t.Controls.Add(_name);

            var pics = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0), WrapContents = false };
            var left = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 0, 14, 0), FlowDirection = FlowDirection.TopDown, WrapContents = false };
            left.Controls.Add(Theme.Label("Picture on Setup", Theme.Dim));
            _pic.Size = new Size(480, 220);
            _pic.SizeMode = PictureBoxSizeMode.Zoom;
            _pic.BackColor = Theme.Panel;
            _pic.Margin = new Padding(0);
            left.Controls.Add(_pic);
            var right = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0), FlowDirection = FlowDirection.TopDown, WrapContents = false };
            right.Controls.Add(Theme.Label("Disc icon", Theme.Dim));
            _icon.Size = new Size(96, 96);
            _icon.SizeMode = PictureBoxSizeMode.Zoom;
            _icon.Margin = new Padding(0);
            right.Controls.Add(_icon);
            pics.Controls.Add(left);
            pics.Controls.Add(right);
            t.Controls.Add(pics);

            var choose = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 14) };
            choose.Controls.Add(Theme.Button("Choose picture...", false, (s, e) => Choose()));
            choose.Controls.Add(Theme.Button("Use the games' artwork", false, (s, e) => { SetOwn(null); }));
            choose.Controls.Add(_note);
            t.Controls.Add(choose);

            var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            Button one = Theme.Button("One collection", true, (s, e) => DialogResult = DialogResult.Yes);
            bar.Controls.Add(one);
            bar.Controls.Add(Theme.Button("Separate sets", false, (s, e) => DialogResult = DialogResult.No));
            bar.Controls.Add(Theme.Button("Cancel", false, (s, e) => DialogResult = DialogResult.Cancel));
            t.Controls.Add(bar);
            Controls.Add(t);
            AcceptButton = one;
            _name.TextChanged += (s, e) => { one.Enabled = CollectionName != ""; if (_own == null) Preview(); };
            Preview();
        }

        void Choose()
        {
            using (var d = new OpenFileDialog { Filter = "Pictures (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp", Title = "Pick a picture for the collection" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                Bitmap b = Banner.Load(d.FileName);
                if (b == null) MessageBox.Show(this, "That picture can't be opened. Save it as JPG or PNG first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                else SetOwn(b);
            }
        }

        void SetOwn(Bitmap b)
        {
            if (_own != null) _own.Dispose();
            _own = b;
            Preview();
        }

        Bitmap MakePicture() { return _own != null ? new Bitmap(_own) : Banner.Make(CollectionName, _art, 1280, 586, true); }
        Bitmap MakeIcon() { return _own != null ? Banner.Square(_own, 256) : Banner.Make("", _art.Take(3).ToList(), 256, 256, false); }

        void Preview()
        {
            Image a = _pic.Image, b = _icon.Image;
            _pic.Image = MakePicture();
            _icon.Image = MakeIcon();
            if (a != null) a.Dispose();
            if (b != null) b.Dispose();
            _note.Text = _own != null ? "Your picture" : _art.Count == 0 ? "No artwork saved for these games yet" : "";
        }

        public byte[] PictureFile() { using (Bitmap b = MakePicture()) return Banner.ToJpeg(b, 1280); }
        public byte[] IconFile() { using (Bitmap b = MakeIcon()) return Banner.ToIcon(b); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _own != null) _own.Dispose();
            base.Dispose(disposing);
        }
    }
}
