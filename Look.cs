using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace ShelfPress
{
    // How Setup looks: a big background picture, the game's logo on it, and music if one was chosen.
    public static class SetupLook
    {
        public const long MaxMusic = 30000000;

        // Steam's own library art: the wide background and the logo that goes on it.
        public static string SteamFile(string appId, string kind, string ext)
        {
            string steam = Steam.InstallPath();
            if (steam == null) return null;
            string cache = Path.Combine(steam, "appcache", "librarycache");
            string flat = Path.Combine(cache, appId + "_" + kind + ext);
            if (File.Exists(flat)) return flat;
            try
            {
                string dir = Path.Combine(cache, appId);
                if (!Directory.Exists(dir)) return null;
                string found = Directory.GetFiles(dir, "*" + kind + "*" + ext, SearchOption.AllDirectories)
                    .Where(x => x.IndexOf("blur", StringComparison.OrdinalIgnoreCase) < 0).OrderBy(x => Path.GetFileName(x).Length).FirstOrDefault();
                // newer Steam saves some of them without the "library_" part, such as logo.png
                if (found == null && kind.StartsWith("library_"))
                    found = Directory.GetFiles(dir, kind.Substring(8) + ext, SearchOption.AllDirectories).FirstOrDefault();
                return found;
            }
            catch (Exception) { return null; }
        }

        // Fills in the background, logo and music for one game's set.
        public static void Fill(BuildOptions o, Game g, Settings s)
        {
            string own = s.SetupPicture;
            string hero = ArtCache.Get(g.AppId, "hero"), logo = ArtCache.Get(g.AppId, "logo");
            if (!string.IsNullOrEmpty(own) && File.Exists(own)) o.Hero = Jpeg(own);
            else if (hero != null) { o.Hero = Jpeg(hero); o.Logo = Png(logo); }
            else if (Stores.IsEpic(g.AppId)) o.Hero = Jpeg(Epic.Art(g.AppId, true));
            else if (Stores.IsGog(g.AppId)) o.Hero = Jpeg(Gog.Art(g.AppId, true));
            else
            {
                o.Hero = Jpeg(SteamFile(g.AppId, "library_hero", ".jpg"));
                if (o.Hero != null) o.Logo = Png(logo ?? SteamFile(g.AppId, "library_logo", ".png"));
            }
            FillMusic(o, s);
        }

        public static void FillMusic(BuildOptions o, Settings s)
        {
            string m = s.SetupMusic;
            if (string.IsNullOrEmpty(m) || !File.Exists(m) || new FileInfo(m).Length > MaxMusic) return;
            o.Music = File.ReadAllBytes(m);
            o.MusicExt = Path.GetExtension(m).ToLowerInvariant() == ".wav" ? ".wav" : ".mp3";
        }

        static byte[] Jpeg(string file)
        {
            if (file == null) return null;
            using (Bitmap b = Banner.Load(file)) return b == null ? null : Banner.ToJpeg(b, 1600);
        }

        static byte[] Png(string file)
        {
            if (file == null) return null;
            using (Bitmap b = Banner.Load(file))
            {
                if (b == null) return null;
                int w = Math.Min(800, b.Width), h = Math.Max(1, b.Height * w / b.Width);
                using (var r = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                using (var ms = new MemoryStream())
                {
                    using (Graphics g = Graphics.FromImage(r)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(b, 0, 0, w, h); }
                    r.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }

        public static string MusicFile(string data)
        {
            foreach (string ext in new[] { ".mp3", ".wav" })
            {
                string f = Path.Combine(data, "music" + ext);
                if (File.Exists(f)) return f;
            }
            return null;
        }
    }

    // Plays one file over and over with the player built into Windows. Quietly does nothing where that can't work.
    public class Music : IDisposable
    {
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        static extern int mciSendString(string command, StringBuilder ret, int size, IntPtr callback);

        readonly string _alias = "sp" + Guid.NewGuid().ToString("N").Substring(0, 8);
        bool _open;
        public bool Muted { get; private set; }

        static bool Send(string cmd)
        {
            try { return mciSendString(cmd, null, 0, IntPtr.Zero) == 0; }
            catch (Exception) { return false; }
        }

        public bool Play(string file, int volume = 450)
        {
            Stop();
            if (file == null || !File.Exists(file)) return false;
            _open = Send("open \"" + file + "\" type mpegvideo alias " + _alias);
            if (!_open) return false;
            Send("setaudio " + _alias + " volume to " + volume);
            if (Muted) Send("setaudio " + _alias + " off");
            return Send("play " + _alias + " repeat");
        }

        public void Mute(bool on)
        {
            Muted = on;
            if (_open) Send("setaudio " + _alias + (on ? " off" : " on"));
        }

        public void Stop()
        {
            if (_open) Send("close " + _alias);
            _open = false;
        }

        public void Dispose() { Stop(); }
    }

    // The top of Setup: the background picture filling the width, fading into the window, with the logo in the corner.
    class HeroPanel : Control
    {
        readonly Image _hero, _logo;

        public HeroPanel(Image hero, Image logo)
        {
            _hero = hero; _logo = logo;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Back);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            // cover the whole area, keeping the top of the picture where the art usually is
            float scale = Math.Max((float)Width / _hero.Width, (float)Height / _hero.Height);
            float w = _hero.Width * scale, h = _hero.Height * scale;
            g.DrawImage(_hero, (Width - w) / 2, Math.Min(0, (Height - h) * 0.35f), w, h);
            var fade = new Rectangle(0, Height / 3, Width, Height - Height / 3 + 1);
            using (var b = new LinearGradientBrush(Rectangle.Inflate(fade, 0, 2), Color.FromArgb(0, Theme.Back), Theme.Back, LinearGradientMode.Vertical)) g.FillRectangle(b, fade);
            if (_logo != null)
            {
                float ls = Math.Min(Width * 0.5f / _logo.Width, Height * 0.45f / _logo.Height);
                float lw = _logo.Width * ls, lh = _logo.Height * ls;
                g.DrawImage(_logo, 24, Height - lh - 18, lw, lh);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _hero.Dispose(); if (_logo != null) _logo.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // Chosen once in ShelfPress and used for every set made after that.
    class SetupLookDialog : Form
    {
        readonly TextBox _pic = new TextBox(), _music = new TextBox();
        readonly Music _player = new Music();

        public string Picture { get { return _pic.Text.Trim(); } }
        public string MusicPath { get { return _music.Text.Trim(); } }

        public SetupLookDialog(string picture, string music)
        {
            Text = "Setup look";
            ClientSize = new Size(560, 300);
            BackColor = Theme.Back; ForeColor = Theme.Ink;
            Font = new Font("Segoe UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F); AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent; FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18) };
            t.Controls.Add(Theme.Label("Used for every set you make from now on.", Theme.Ink));
            Row(t, "Background picture (empty = the game's own artwork)", _pic, picture, () => Pick(_pic, "Pictures (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png", false));
            Row(t, "Music in Setup (MP3 or WAV, empty = none)", _music, music, () => Pick(_music, "Music (*.mp3;*.wav)|*.mp3;*.wav", true));
            var play = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 0, 0, 14) };
            play.Controls.Add(Theme.Button("Play", false, (s, e) => { if (!_player.Play(MusicPath)) Note("That music can't be played here."); }));
            play.Controls.Add(Theme.Button("Stop", false, (s, e) => _player.Stop()));
            t.Controls.Add(play);
            var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            Button ok = Theme.Button("OK", true, (s, e) => { if (Valid()) DialogResult = DialogResult.OK; });
            bar.Controls.Add(ok);
            bar.Controls.Add(Theme.Button("Cancel", false, (s, e) => DialogResult = DialogResult.Cancel));
            t.Controls.Add(bar);
            Controls.Add(t);
            AcceptButton = ok;
            FormClosed += (s, e) => _player.Dispose();
        }

        void Row(TableLayoutPanel t, string label, TextBox box, string value, Action browse)
        {
            t.Controls.Add(Theme.Label(label, Theme.Dim));
            var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 10) };
            box.Text = value ?? ""; box.Width = 340;
            box.BackColor = Theme.Field; box.ForeColor = Theme.Ink; box.BorderStyle = BorderStyle.FixedSingle; box.Margin = new Padding(0, 4, 8, 0);
            r.Controls.Add(box);
            r.Controls.Add(Theme.Button("Browse...", false, (s, e) => browse()));
            r.Controls.Add(Theme.Button("Clear", false, (s, e) => box.Text = ""));
            t.Controls.Add(r);
        }

        void Pick(TextBox box, string filter, bool music)
        {
            using (var d = new OpenFileDialog { Filter = filter })
                if (d.ShowDialog(this) == DialogResult.OK) { box.Text = d.FileName; if (music) _player.Stop(); }
        }

        bool Valid()
        {
            if (Picture != "" && Banner.Load(Picture) == null) { Note("That picture can't be opened."); return false; }
            if (MusicPath != "" && !File.Exists(MusicPath)) { Note("That music file isn't there."); return false; }
            if (MusicPath != "" && new FileInfo(MusicPath).Length > SetupLook.MaxMusic) { Note("Pick a music file under 30 MB, so it doesn't take much room on Disc 1."); return false; }
            return true;
        }

        void Note(string s) { MessageBox.Show(this, s, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
    }
}
