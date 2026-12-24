using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Engine = ArchivSector_OD.Burning.BurnEngine;

namespace ShelfPress
{
    // One line about the disc in a drive: is it blank, and is it a write-once disc or one that can be erased and used again.
    public static class DiscStatus
    {
        static readonly string[] Rewritable = { "CD-RW", "DVD-RW", "DVD+RW", "DVD+RW DL", "DVD-RAM", "BD-RE" };
        static readonly string[] Pressed = { "CD-ROM", "DVD-ROM", "BD-ROM" };

        public static bool IsRewritable(string kind) { return Rewritable.Contains(kind ?? "", StringComparer.OrdinalIgnoreCase); }

        public class Line { public string Text = ""; public Color Color = Theme.Dim; public bool Erasable; }

        public static Line Describe(DiscState s)
        {
            if (s == null || !s.Present) return new Line { Text = "No disc in the drive." };
            string kind = string.IsNullOrEmpty(s.Kind) ? "disc" : s.Kind;
            if (Pressed.Contains(kind, StringComparer.OrdinalIgnoreCase))
                return new Line { Text = "A " + kind + ": a pressed disc, not one that can be burned." };
            if (kind == "unknown disc")
                return new Line { Text = "The drive can't tell what kind of disc this is." };
            bool rw = IsRewritable(kind);
            if (s.Blank)
                return new Line
                {
                    Text = "Blank " + kind + (s.Free > 0 ? ", " + ShelfPress.Text.Size(s.Free) + " free" : "") + ". Ready to burn. " +
                           (rw ? "Rewritable: it can be erased and used again." : "Write-once: it can only be burned one time."),
                    Color = Theme.Good
                };
            if (rw)
                return new Line { Text = "This " + kind + " has something on it. It's rewritable: erase it and it can be burned again.", Color = Theme.Warn, Erasable = true };
            return new Line { Text = "This " + kind + " has already been burned. It's write-once, so it can't be erased or burned again: put in a blank one.", Color = Theme.Warn };
        }
    }

    // The erase question and the erase itself, shared by the Erase disc window and the burn window.
    // The erasing is ArchivSector-OD's engine: CD-RW through Windows, DVD-RW with the drive's BLANK command, DVD+RW and BD-RE by
    // writing zeros over the parts that say "files are here" (quick) or over everything (full).
    public static class EraseUi
    {
        public static string Letter(BurnDrive d) { return d == null || string.IsNullOrEmpty(d.Root) ? null : d.Root.TrimEnd('\\', ':'); }

        // Quick (false), full (true), or null for no.
        public static bool? Ask(IWin32Window owner, string title, Engine.EraseInfo info, string forWhich)
        {
            string kind = string.IsNullOrEmpty(info.MediaType) ? "disc" : info.MediaType;
            string full = info.Direct ? (kind == "BD-RE" ? "about 45 minutes" : "about 15 minutes") : info.DvdRw ? "about 15 minutes" : "about 10 minutes";
            string text = (forWhich == null ? "Erase the " + kind + "?" : "The " + kind + " has something on it. Erase it and use it for " + forWhich + "?") +
                          "\n\nEverything on it is lost.\n\nQuick erase takes a minute or less and is all a disc needs before burning. " +
                          "Full erase writes over the whole disc (" + full + "): use it for a disc that gives trouble, or one you're giving away." +
                          (info.Direct ? "" : "\n\nA " + kind + " erase can't be stopped once it starts.");
            using (Form f = Theme.Dialog(title, 500, 250))
            {
                var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18) };
                var l = Theme.Label(text, Theme.Ink);
                l.MaximumSize = new Size(460, 0);
                t.Controls.Add(l);
                var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 14, 0, 0) };
                Button quick = Theme.Button("Quick erase", true, (s, e) => f.DialogResult = DialogResult.Yes);
                bar.Controls.Add(quick);
                bar.Controls.Add(Theme.Button("Full erase", false, (s, e) => f.DialogResult = DialogResult.No));
                bar.Controls.Add(Theme.Button(forWhich == null ? "Cancel" : "Don't erase", false, (s, e) => f.DialogResult = DialogResult.Cancel));
                t.Controls.Add(bar);
                f.Controls.Add(t);
                f.AcceptButton = quick;
                f.StartPosition = FormStartPosition.CenterParent;
                DialogResult r = f.ShowDialog(owner);
                return r == DialogResult.Yes ? false : r == DialogResult.No ? (bool?)true : null;
            }
        }

        // Runs the erase; state and bar are called on the window's thread.
        public static async Task<Engine.EraseResult> Run(string letter, Engine.EraseInfo info, bool full, CancellationToken token, Action<string> state, Action<int> bar)
        {
            string kind = string.IsNullOrEmpty(info.MediaType) ? "disc" : info.MediaType;
            string what = (full ? "Full" : "Quick") + " erase of the " + kind;
            bar(0);
            state(what + "...");
            var progress = new Progress<Engine.EraseProgress>(p =>
            {
                string time = p.Remaining > TimeSpan.Zero ? ", about " + Minutes(p.Remaining) + " left" : ", " + Minutes(p.Elapsed) + " so far";
                state(what + (p.Percent >= 0 ? " " + (int)p.Percent + "%" : "") + time + "...");
                if (p.Percent >= 0) bar((int)Math.Min(100, p.Percent));
            });
            var r = await Engine.EraseAsync(letter, full, progress, Log, token);
            bar(r.Ok ? 100 : 0);
            state((r.Ok ? "Erased in " + Minutes(r.Time) + ". " : "") + r.Message);
            return r;
        }

        public static string Minutes(TimeSpan t)
        {
            double m = Math.Round(t.TotalMinutes);
            return t.TotalMinutes >= 1 ? (int)m + (m == 1 ? " minute" : " minutes") : Math.Max(1, (int)t.TotalSeconds) + " seconds";
        }

        static void Log(string s)
        {
            try
            {
                string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShelfPress", "ShelfPress.log");
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine);
            }
            catch (Exception) { }
        }
    }

    // Keeps a label up to date with what's in a drive, every few seconds while nothing else is using it.
    public class DiscWatcher : IDisposable
    {
        readonly IBurner _burner;
        readonly Func<BurnDrive> _drive;
        readonly Func<bool> _paused;
        readonly Action<DiscStatus.Line> _show;
        readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 3000 };
        bool _asking;

        public DiscWatcher(IBurner burner, Func<BurnDrive> drive, Func<bool> paused, Action<DiscStatus.Line> show)
        {
            _burner = burner; _drive = drive; _paused = paused; _show = show;
            _timer.Tick += async (s, e) => await Look();
            _timer.Start();
        }

        public async Task Look()
        {
            if (_asking || _paused()) return;
            BurnDrive d = _drive();
            if (d == null) return;
            string letter = EraseUi.Letter(d);
            if (letter != null && Engine.IsBusy(letter)) return;
            _asking = true;
            try
            {
                DiscState s = await Task.Run(() => { try { return _burner.Disc(d); } catch (Exception) { return null; } });
                if (!_paused() && ReferenceEquals(d, _drive())) _show(DiscStatus.Describe(s));
            }
            finally { _asking = false; }
        }

        public void Dispose() { _timer.Stop(); _timer.Dispose(); }
    }

    // Erase disc, from the main window or the burn window: pick a drive, see what's in it, erase it.
    class EraseForm : Form
    {
        readonly IBurner _burner;
        readonly ComboBox _drive = new ComboBox();
        readonly Label _disc = Theme.Label("", Theme.Dim);
        readonly Label _state = Theme.Label("", Theme.Ink);
        readonly BlueBar _bar = new BlueBar();
        readonly Button _erase, _stop, _close;
        readonly DiscWatcher _watch;
        List<BurnDrive> _drives = new List<BurnDrive>();
        CancellationTokenSource _cancel;

        public EraseForm(IBurner burner, string preferRoot = null)
        {
            _burner = burner;
            Text = "Erase a disc";
            ClientSize = new Size(600, 260);
            BackColor = Theme.Back;
            ForeColor = Theme.Ink;
            Font = new Font("Segoe UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18) };
            var intro = Theme.Label("Wipes a rewritable disc (CD-RW, DVD-RW, DVD+RW or BD-RE) so it can be burned again. Write-once discs (CD-R, DVD-R, DVD+R, BD-R) can't be erased.", Theme.Dim);
            intro.MaximumSize = new Size(560, 0);
            t.Controls.Add(intro);

            var top = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 6), WrapContents = false };
            Label dl = Theme.Label("Drive", Theme.Dim);
            dl.Margin = new Padding(0, 6, 8, 0);
            top.Controls.Add(dl);
            _drive.DropDownStyle = ComboBoxStyle.DropDownList; _drive.FlatStyle = FlatStyle.Flat;
            _drive.BackColor = Theme.Field; _drive.ForeColor = Theme.Ink; _drive.Width = 380; _drive.Margin = new Padding(0, 2, 8, 0);
            _drive.SelectedIndexChanged += async (s, e) => { _disc.Text = "Looking at the disc..."; _disc.ForeColor = Theme.Dim; await _watch.Look(); };
            top.Controls.Add(_drive);
            top.Controls.Add(Theme.Button("Refresh", false, (s, e) => FindDrives(null)));
            t.Controls.Add(top);

            _disc.MaximumSize = new Size(560, 0);
            _disc.Margin = new Padding(0, 4, 0, 8);
            t.Controls.Add(_disc);
            _state.AutoSize = false; _state.Height = 36; _state.Dock = DockStyle.Fill; _state.TextAlign = ContentAlignment.MiddleLeft;
            t.Controls.Add(_state);
            _bar.Dock = DockStyle.Fill; _bar.Margin = new Padding(0, 0, 0, 12);
            t.Controls.Add(_bar);

            var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            _erase = Theme.Button("Erase...", true, async (s, e) => await EraseNow());
            _stop = Theme.Button("Stop", false, (s, e) => { if (_cancel != null) { _cancel.Cancel(); _stop.Enabled = false; _state.Text = "Stopping..."; } });
            _close = Theme.Button("Close", false, (s, e) => Close());
            _stop.Enabled = false;
            bar.Controls.AddRange(new Control[] { _erase, _stop, _close });
            t.Controls.Add(bar);
            Controls.Add(t);

            _watch = new DiscWatcher(_burner, Selected, () => _cancel != null, Show);
            Shown += (s, e) => FindDrives(preferRoot);
            FormClosing += (s, e) =>
            {
                if (_cancel == null) return;
                e.Cancel = true;
                MessageBox.Show(this, "The disc is being erased. Wait for it to finish" + (_stop.Enabled ? ", or click Stop." : "."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            FormClosed += (s, e) => _watch.Dispose();
        }

        BurnDrive Selected() { return _drive.SelectedIndex >= 0 && _drive.SelectedIndex < _drives.Count ? _drives[_drive.SelectedIndex] : null; }

        void Show(DiscStatus.Line l)
        {
            _disc.Text = l.Text;
            _disc.ForeColor = l.Color;
        }

        void FindDrives(string preferRoot)
        {
            string keep = preferRoot ?? Selected()?.Root;
            _drive.Items.Clear();
            try { _drives = _burner.Available ? _burner.Drives().Where(d => d.Root != "").ToList() : new List<BurnDrive>(); }
            catch (Exception) { _drives = new List<BurnDrive>(); }
            foreach (BurnDrive d in _drives) _drive.Items.Add(d);
            if (_drives.Count == 0) { _drive.Items.Add("No disc burner found"); _disc.Text = "No disc burner was found. Plug one in and click Refresh."; }
            int at = keep == null ? -1 : _drives.FindIndex(d => string.Equals(d.Root, keep, StringComparison.OrdinalIgnoreCase));
            _drive.SelectedIndex = Math.Max(0, at);
            _drive.Enabled = _erase.Enabled = _drives.Count > 0;
        }

        async Task EraseNow()
        {
            BurnDrive drive = Selected();
            string letter = EraseUi.Letter(drive);
            if (letter == null) return;
            _erase.Enabled = _drive.Enabled = false;
            try
            {
                _state.Text = "Looking at the disc in " + drive.Root.TrimEnd('\\') + "...";
                var info = await Task.Run(() => Engine.QueryErase(letter));
                if (!info.CanErase) { _state.Text = info.Problem ?? "This disc can't be erased."; return; }
                bool? full = EraseUi.Ask(this, Text, info, null);
                if (full == null) { _state.Text = ""; return; }
                _cancel = new CancellationTokenSource();
                _close.Enabled = false;
                _stop.Enabled = info.Direct;      // only DVD+RW and BD-RE can be stopped, and they're blank by then
                await EraseUi.Run(letter, info, full.Value, _cancel.Token, s => _state.Text = s, v => _bar.Value = v);
            }
            finally
            {
                _cancel = null;
                _stop.Enabled = false;
                _close.Enabled = _erase.Enabled = _drive.Enabled = true;
                await Task.Delay(1500);
                await _watch.Look();
            }
        }
    }
}
