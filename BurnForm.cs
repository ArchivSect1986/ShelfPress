using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ShelfPress
{
    // Burns the ISOs of one set, asking for a blank disc each time, and can check every disc after it is burned.
    class BurnForm : Form
    {
        readonly IBurner _burner;
        readonly List<BurnDisc> _discs;
        readonly string _name;
        readonly Action<string, CheckResult> _checked;      // a checked disc goes into the catalog
        readonly ComboBox _drive = new ComboBox();
        readonly DataGridView _grid = new DataGridView();
        readonly CheckBox _check = new CheckBox();
        readonly Label _state = Theme.Label("", Theme.Ink);
        readonly Label _disc = Theme.Label("", Theme.Dim);
        DiscWatcher _watch;
        readonly BlueBar _bar = new BlueBar();
        readonly Button _go, _stop, _close, _erase;
        CancellationTokenSource _cancel;
        bool _burning, _closeAfter;
        List<BurnDrive> _drives = new List<BurnDrive>();

        public BurnForm(IBurner burner, List<BurnDisc> discs, string name, Action<string, CheckResult> checkedDisc)
        {
            _burner = burner; _discs = discs; _name = name; _checked = checkedDisc;
            Text = "Burn " + name;
            ClientSize = new Size(660, 500);
            BackColor = Theme.Back;
            ForeColor = Theme.Ink;
            Font = new Font("Segoe UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18) };
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            t.Controls.Add(Theme.Label(name + ": " + discs.Count + (discs.Count == 1 ? " disc, " : " discs, ") + ShelfPress.Text.Size(discs.Sum(d => d.Size)), Theme.Ink));

            var top = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 10, 0, 10), WrapContents = false };
            Label dl = Theme.Label("Drive", Theme.Dim);
            dl.Margin = new Padding(0, 6, 8, 0);
            top.Controls.Add(dl);
            _drive.DropDownStyle = ComboBoxStyle.DropDownList; _drive.FlatStyle = FlatStyle.Flat;
            _drive.BackColor = Theme.Field; _drive.ForeColor = Theme.Ink; _drive.Width = 380; _drive.Margin = new Padding(0, 2, 8, 0);
            top.Controls.Add(_drive);
            top.Controls.Add(Theme.Button("Refresh", false, (s, e) => FindDrives()));
            _erase = Theme.Button("Erase disc...", false, (s, e) => EraseClicked());
            top.Controls.Add(_erase);
            _erase.Visible = _disc.Visible = Features.OwnBurner;      // erasing and the disc line come with the own burner (1.5)
            t.Controls.Add(top);
            // what's in the drive: blank or not, write-once or rewritable
            _disc.MaximumSize = new Size(620, 0);
            _disc.Margin = new Padding(0, 0, 0, 10);
            t.Controls.Add(_disc);
            _drive.SelectedIndexChanged += async (s, e) => { if (_watch != null) await _watch.Look(); };

            Theme.Grid(_grid, Font);
            _grid.Dock = DockStyle.Fill;
            _grid.ReadOnly = true;
            _grid.AllowUserToAddRows = _grid.AllowUserToDeleteRows = _grid.AllowUserToResizeRows = false;
            _grid.RowHeadersVisible = false;
            _grid.MultiSelect = false;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Disc", HeaderText = "Disc", FillWeight = 14 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "File", HeaderText = "ISO", FillWeight = 52 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Size", HeaderText = "Size", FillWeight = 14 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", FillWeight = 24 });
            foreach (BurnDisc d in discs)
            {
                int i = _grid.Rows.Add(d.Number + " of " + d.Total, Path.GetFileName(d.Iso), ShelfPress.Text.Size(d.Size), d.Status);
                _grid.Rows[i].Tag = d;
            }
            t.Controls.Add(_grid);

            _check.Text = "Check each disc after burning (the drive opens and closes once)";
            _check.Checked = true; _check.AutoSize = true; _check.ForeColor = Theme.Ink; _check.Margin = new Padding(0, 10, 0, 6);
            t.Controls.Add(_check);
            _state.AutoSize = false; _state.Height = 40; _state.Dock = DockStyle.Fill; _state.TextAlign = ContentAlignment.MiddleLeft;
            t.Controls.Add(_state);
            _bar.Dock = DockStyle.Fill; _bar.Margin = new Padding(0, 0, 0, 12);
            t.Controls.Add(_bar);

            var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            _go = Theme.Button("Burn", true, async (s, e) => await Run());
            _stop = Theme.Button("Stop", false, (s, e) => { if (_cancel != null) { _cancel.Cancel(); _stop.Enabled = false; _state.Text = "Stopping..."; } });
            _close = Theme.Button("Close", false, (s, e) => Close());
            _stop.Enabled = false;
            bar.Controls.AddRange(new Control[] { _go, _stop, _close });
            t.Controls.Add(bar);
            Controls.Add(t);

            if (Features.OwnBurner) _watch = new DiscWatcher(_burner, () => _drive.SelectedIndex >= 0 && _drive.SelectedIndex < _drives.Count ? _drives[_drive.SelectedIndex] : null,
                                     () => _cancel != null, l => { _disc.Text = l.Text; _disc.ForeColor = l.Color; });
            FormClosed += (s, e) => { if (_watch != null) _watch.Dispose(); };
            Shown += (s, e) => FindDrives();
            FormClosing += (s, e) =>
            {
                if (_cancel == null) return;
                e.Cancel = true;
                if (_burning) MessageBox.Show(this, "A disc is being burned. Click Stop first if you really want to stop: that disc can't be used afterwards.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                else { _closeAfter = true; _cancel.Cancel(); }      // only waiting or checking: stop and close
            };
        }

        void FindDrives()
        {
            _drive.Items.Clear();
            try { _drives = _burner.Drives(); }
            catch (Exception ex) { _drives = new List<BurnDrive>(); _state.Text = ex.Message; }
            foreach (BurnDrive d in _drives) _drive.Items.Add(d);
            if (_drives.Count == 0) { _drive.Items.Add("No disc burner found"); _state.Text = _state.Text == "" ? "No disc burner was found. Plug one in and click Refresh." : _state.Text; }
            else if (_state.Text.StartsWith("No disc burner")) _state.Text = "";
            _drive.SelectedIndex = 0;
            _erase.Enabled = _drives.Count > 0 && _drives.Any(x => x.Root != "");
            _drive.Enabled = _go.Enabled = _drives.Count > 0 && _discs.Any(d => d.Status != "Burned" && d.Status != "Burned, OK");
        }

        void Set(BurnDisc d, string status, Color color)
        {
            d.Status = status;
            foreach (DataGridViewRow r in _grid.Rows)
                if (ReferenceEquals(r.Tag, d)) { r.Cells["Status"].Value = status; r.Cells["Status"].Style.ForeColor = r.Cells["Status"].Style.SelectionForeColor = color; }
        }

        void Ui(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        static string Kind(long size)
        {
            return size <= 736960512 ? "CD-R" : size <= 4700372992 ? "DVD" : size <= 8543666176 ? "DVD DL" : size <= 25025314816 ? "BD-R 25 GB"
                 : size <= 50050629632 ? "BD-R 50 GB" : size <= 100103356416 ? "BD-R 100 GB" : "BD-R 128 GB";
        }

        async Task Run()
        {
            BurnDrive drive = _drives[_drive.SelectedIndex];
            bool check = _check.Checked;
            _cancel = new CancellationTokenSource();
            CancellationToken token = _cancel.Token;
            _go.Enabled = _drive.Enabled = _check.Enabled = _close.Enabled = _erase.Enabled = false;
            _stop.Enabled = true;
            int done = 0, problems = 0;
            try
            {
                foreach (BurnDisc d in _discs.Where(x => x.Status != "Burned" && x.Status != "Burned, OK"))
                {
                    string which = d.Total > 1 ? "disc " + d.Number + " of " + d.Total : "the disc";
                    Set(d, "Waiting for a disc", Theme.Warn);
                    await WaitForBlank(drive, d, which, token);

                    Set(d, "Burning", Theme.Ink);
                    _bar.Value = 0;
                    _burning = true;
                    try
                    {
                        await Task.Run(() => _burner.Burn(drive, d.Iso, (what, p) => Ui(() =>
                        {
                            _state.Text = what + " " + which + (what == "Burning" ? " " + p + "%" : "") + "...";
                            _bar.Value = p;
                        }), token));
                    }
                    finally { _burning = false; }
                    done++;

                    if (!check) { Set(d, "Burned", Theme.Good); _burner.Eject(drive); continue; }
                    Set(d, "Checking", Theme.Ink);
                    CheckResult r = await CheckBurned(drive, which, token);
                    if (r == null) { Set(d, "Burned, not checked", Theme.Warn); continue; }
                    if (_checked != null) _checked(drive.Root, r);
                    if (r.Problems.Count == 0) Set(d, "Burned, OK", Theme.Good);
                    else { problems++; Set(d, r.Problems.Count + (r.Problems.Count == 1 ? " problem" : " problems"), Theme.Warn); }
                    await Task.Run(() => _burner.Eject(drive));
                }
                _bar.Value = 100;
                _state.Text = problems > 0 ? problems + (problems == 1 ? " disc has" : " discs have") + " problems. Burn " + (problems == 1 ? "it" : "them") + " again on a new disc."
                            : done == 0 ? "Nothing left to burn." : "All done. " + done + (done == 1 ? " disc" : " discs") + " burned" + (check ? " and checked." : ".");
            }
            catch (OperationCanceledException)
            {
                bool wasBurning = _discs.Any(x => x.Status == "Burning");
                _state.Text = wasBurning ? "Stopped. The disc that was being burned can't be used." : "Stopped.";
                foreach (BurnDisc d in _discs.Where(x => x.Status == "Burning" || x.Status == "Waiting for a disc" || x.Status == "Checking")) Set(d, d.Status == "Burning" ? "Stopped" : "Waiting", Theme.Dim);
            }
            catch (Exception ex)
            {
                _state.Text = "The burn failed: " + ex.Message;
                foreach (BurnDisc d in _discs.Where(x => x.Status == "Burning" || x.Status == "Checking" || x.Status == "Waiting for a disc")) Set(d, "Failed", Theme.Warn);
            }
            finally
            {
                _cancel = null;
                _stop.Enabled = false;
                _close.Enabled = _check.Enabled = _erase.Enabled = true;
                _drive.Enabled = true;
                _go.Enabled = _discs.Any(d => d.Status != "Burned" && d.Status != "Burned, OK");
                _go.Text = _discs.Any(d => d.Status == "Burned" || d.Status == "Burned, OK") ? "Burn the rest" : "Burn";
                if (_closeAfter) BeginInvoke(new Action(Close));
            }
        }

        // Asks for a blank disc until one that is big enough is in the drive.
        async Task WaitForBlank(BurnDrive drive, BurnDisc d, string which, CancellationToken token)
        {
            string asked = null;
            bool offered = false;       // the erase question is asked once for each disc that goes in
            while (true)
            {
                DiscState s = await Task.Run(() => _burner.Disc(drive), token);
                if (!s.Present) offered = false;
                string say;
                if (!s.Present) say = "Put a blank " + Kind(d.Size) + " (or bigger) in " + Where(drive) + " for " + which + ".";
                else if (!s.Supported) say = "The " + s.Kind + " in " + Where(drive) + " can't be burned. Put in a blank " + Kind(d.Size) + " for " + which + ".";
                else if (Features.OwnBurner && !s.Blank && !offered && (offered = true) && await OfferErase(drive, which, token)) { asked = null; continue; }      // erased: look again
                else if (!s.Blank) say = "The " + s.Kind + " in " + Where(drive) + " isn't blank. Put in a blank " + Kind(d.Size) + " for " + which + ".";
                else if (s.Free < d.Size) say = "That " + s.Kind + " holds " + ShelfPress.Text.Size(s.Free) + " and " + which + " needs " + ShelfPress.Text.Size(d.Size) + ". Put in a " + Kind(d.Size) + ".";
                else { _state.Text = "Found a blank " + s.Kind + "."; return; }
                if (say != asked)
                {
                    _state.Text = say;
                    if (asked == null && s.Present) _burner.Eject(drive);       // a used disc goes back out so the next one can go in
                    asked = say;
                }
                await Task.Delay(2000, token);
            }
        }

        // ------------------------------------------------------------------ erasing a rewritable disc

        // The Erase disc window, on the drive picked here.
        void EraseClicked()
        {
            BurnDrive d = _drive.SelectedIndex >= 0 && _drive.SelectedIndex < _drives.Count ? _drives[_drive.SelectedIndex] : null;
            using (var f = new EraseForm(_burner, d?.Root)) f.ShowDialog(this);
            if (_watch != null) { var _ = _watch.Look(); }
        }

        // During a burn: the disc in the drive isn't blank. If it's rewritable, ask to erase it. True when it was erased.
        async Task<bool> OfferErase(BurnDrive drive, string which, CancellationToken token)
        {
            string letter = EraseUi.Letter(drive);
            if (letter == null) return false;
            var info = await Task.Run(() => ArchivSector_OD.Burning.BurnEngine.QueryErase(letter), token);
            if (!info.CanErase) return false;
            bool? full = EraseUi.Ask(this, Text, info, which);
            if (full == null) return false;
            _stop.Enabled = info.Direct;      // a CD-RW or DVD-RW erase can't be stopped
            try { return (await EraseUi.Run(letter, info, full.Value, token, x => _state.Text = x, v => _bar.Value = v)).Ok; }
            finally { _stop.Enabled = true; }
        }

        static string Where(BurnDrive d) { return d.Root == "" ? "the drive" : d.Root.TrimEnd('\\'); }

        // Windows only sees what is on a new disc after it has been taken out and put back, so the tray goes out and in.
        async Task<CheckResult> CheckBurned(BurnDrive drive, string which, CancellationToken token)
        {
            if (drive.Root == "") return null;
            _state.Text = "Reloading the disc to check it...";
            bool closed = await Task.Run(() =>
            {
                _burner.Eject(drive);
                Thread.Sleep(3000);       // let the tray open all the way first
                for (int i = 0; i < 3; i++)
                {
                    if (_burner.CloseTray(drive)) return true;
                    Thread.Sleep(2000);
                }
                return false;
            });
            if (!closed) _state.Text = "Push the tray back in (or put the disc back in) so ShelfPress can check " + which + ".";
            DateTime until = DateTime.Now.AddMinutes(closed ? 2 : 10);
            while (!Ready(drive.Root))
            {
                if (DateTime.Now > until) { _state.Text = "The disc didn't show up, so " + which + " wasn't checked. You can check it later with Check a disc."; return null; }
                await Task.Delay(2000, token);
            }
            return await Task.Run(() => Checker.Run(drive.Root, p => Ui(() => { _state.Text = "Checking " + which + " " + p + "%..."; _bar.Value = p; }), token), token);
        }

        static bool Ready(string root)
        {
            try { return new DriveInfo(root).IsReady && Checker.IsSet(root); } catch (Exception) { return false; }
        }
    }
}
