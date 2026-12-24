using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ShelfPress
{
    // Setup for a collection: tick games, pick a library, install.
    class CollectionForm : Form
    {
        readonly string _data, _disc;
        readonly DiscInfo _info;
        readonly List<string> _libs;
        readonly DataGridView _grid = new DataGridView();
        readonly PictureBox _art = new PictureBox();
        readonly Music _music = new Music();
        readonly ComboBox _lib = new ComboBox(), _epicLib = new ComboBox();
        readonly List<string> _epicPlaces;
        readonly bool _hasSteam, _hasEpic;      // which stores the games in this set are from
        readonly Label _sum = Theme.Label("", Theme.Dim);
        readonly Label _state = Theme.Label("", Theme.Ink);
        readonly BlueBar _bar = new BlueBar();
        readonly Button _go, _close;
        readonly CheckBox _saves = DiscSet.SavesBox("Restore save games");
        readonly Button _saveButton;
        readonly HashSet<string> _installed = new HashSet<string>();
        readonly HashSet<string> _ticked = new HashSet<string>();
        CancellationTokenSource _cancel;

        public CollectionForm(string data, string disc, DiscInfo info)
        {
            _data = data;
            _disc = disc;
            _info = info;
            _libs = Steam.FindLibraries(new string[0], s => { }).OrderByDescending(DiscSet.Free).ToList();
            _hasEpic = info.Games.Any(g => Stores.IsEpic(g.AppId));
            _hasSteam = info.Games.Any(g => !Stores.IsEpic(g.AppId));
            _epicPlaces = _hasEpic && Epic.Found ? Epic.Places() : new List<string>();

            Text = "Install " + info.Name;
            Font = new Font("Segoe UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Theme.Back;
            ForeColor = Theme.Ink;
            // sets made before 3.4 have no banner and show the selected game's picture instead
            Image banner = Banner.Load(Path.Combine(data, "banner.jpg"));
            int tall = banner == null ? 0 : Math.Max(160, Math.Min(290, 624 * banner.Height / banner.Width));
            ClientSize = new Size(660, Math.Min(banner == null ? 600 : (_hasSteam && _hasEpic ? 470 : 440) + tall, Screen.PrimaryScreen.WorkingArea.Height * 96 / DeviceDpiNow() - 50));
            MinimumSize = new Size(560, 480);
            StartPosition = FormStartPosition.CenterScreen;
            try { string ico = Path.Combine(data, "game.ico"); Icon = File.Exists(ico) ? new Icon(ico) : Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new Padding(18) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 8; i++) t.RowStyles.Add(i == 1 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));

            var head = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 10) };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            if (banner != null)
            {
                var top = new PictureBox { Image = banner, SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Top, Height = tall, Margin = new Padding(0, 0, 0, 10) };
                head.Controls.Add(top, 0, 0);
                head.SetColumnSpan(top, 2);
            }
            var words = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = new Padding(0) };
            Label title = Theme.Label(info.Name, Color.White);
            title.Font = new Font("Segoe UI Semibold", 15F);
            title.AutoSize = false;
            title.AutoEllipsis = true;
            title.UseMnemonic = false;
            title.Dock = DockStyle.Top;
            title.Height = title.Font.Height + 4;
            title.Margin = new Padding(0);
            if (banner == null) words.Controls.Add(title);      // the name is in the picture and the title bar
            string count = info.Games.Count + " games" + (info.Total > 1 ? " on " + info.Total + " discs" : "");
            if (banner == null)
            {
                words.Controls.Add(Theme.Label(count, Theme.Dim));
                words.Controls.Add(Theme.Label("Tick the games you want to install.", Theme.Ink));
                _art.SizeMode = PictureBoxSizeMode.Zoom;
                _art.Size = new Size(230, 107);
                _art.Margin = new Padding(0);
                head.Controls.Add(_art, 1, 0);
            }
            else words.Controls.Add(Theme.Label(count + ". Tick the ones you want to install.", Theme.Ink));
            head.Controls.Add(words, 0, banner == null ? 0 : 1);
            t.Controls.Add(head, 0, 0);

            BuildGrid();
            t.Controls.Add(_grid, 0, 1);

            var place = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 10, 0, 0) };
            place.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            place.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            place.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            if (_hasSteam) AddPlace(place, 0, "Steam library", _lib, _libs, Path.GetDirectoryName);
            if (_hasEpic) AddPlace(place, 1, "Epic folder", _epicLib, _epicPlaces, p => p);
            place.Controls.Add(_sum, 2, _hasSteam ? 0 : 1);
            t.Controls.Add(place, 0, 2);

            _bar.Dock = DockStyle.Top;
            _bar.Margin = new Padding(0, 10, 0, 4);
            t.Controls.Add(_saves, 0, 3);
            t.Controls.Add(_bar, 0, 4);
            _state.AutoSize = false;
            _state.Dock = DockStyle.Top;
            _state.Height = Font.Height * 2 + 4;
            _state.UseMnemonic = false;
            t.Controls.Add(_state, 0, 5);

            var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            _go = Theme.Button("Install", true, async (s, e) => await Go());
            _close = Theme.Button("Close", false, (s, e) => Close());
            _saveButton = Theme.Button("Restore saves of selected game", false, async (s, e) => await OnlySaves());
            bool any = info.Games.Any(g => DiscSet.SavesFile(data, g.AppId) != null);
            _saves.Visible = _saves.Checked = _saveButton.Visible = any;
            buttons.Controls.Add(_go);
            buttons.Controls.Add(_saveButton);
            buttons.Controls.Add(_close);
            string tune = SetupLook.MusicFile(data);
            if (tune != null)
            {
                buttons.Controls.Add(SetupForm.MuteButton(_music));
                Shown += (s, e) => _music.Play(tune);
                FormClosed += (s, e) => _music.Dispose();
            }
            t.Controls.Add(buttons, 0, 6);
            Controls.Add(t);

            Shown += (s, e) => Begin();
            FormClosing += (s, e) =>
            {
                if (_cancel == null) return;
                e.Cancel = true;
                if (MessageBox.Show(this, "Stop installing? Nothing from this run will be kept.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes
                    && _cancel != null) { _cancel.Cancel(); _state.Text = "Stopping..."; }
            };
        }

        static void AddPlace(TableLayoutPanel t, int row, string label, ComboBox box, List<string> places, Func<string, string> show)
        {
            t.Controls.Add(Theme.Label(label, Theme.Dim), 0, row);
            box.DropDownStyle = ComboBoxStyle.DropDownList;
            box.FlatStyle = FlatStyle.Flat;
            box.BackColor = Theme.Field;
            box.ForeColor = Theme.Ink;
            box.Dock = DockStyle.Fill;
            box.Margin = new Padding(0, 2, 10, 2);
            foreach (string l in places) box.Items.Add(show(l) + "   " + Size_(Math.Max(0, DiscSet.Free(l))) + " free");
            if (places.Count > 0) box.SelectedIndex = 0;
            t.Controls.Add(box, 1, row);
        }

        bool StoreReady(GameEntry g) { return Stores.IsEpic(g.AppId) ? _epicPlaces.Count > 0 : _libs.Count > 0; }
        string PlaceFor(GameEntry g) { return Stores.IsEpic(g.AppId) ? _epicPlaces[_epicLib.SelectedIndex] : _libs[_lib.SelectedIndex]; }

        int DeviceDpiNow() { using (Graphics g = CreateGraphics()) return (int)g.DpiY; }

        static string Size_(long n) { return ShelfPress.Text.Size(n); }

        void BuildGrid()
        {
            Theme.Grid(_grid, Font);
            _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Pick", HeaderText = "", FillWeight = 7, MinimumWidth = 34 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Name", HeaderText = "Game", FillWeight = 52 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Size", HeaderText = "Size", FillWeight = 14 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Disc", HeaderText = "Disc", FillWeight = 11, Visible = _info.Total > 1 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", FillWeight = 22 });
            foreach (DataGridViewColumn c in _grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            foreach (GameEntry g in _info.Games)
            {
                List<int> d = g.Discs();
                int i = _grid.Rows.Add(false, g.Name, Size_(g.Size), d.Count == 1 ? d[0].ToString() : d.First() + "-" + d.Last(), "");
                _grid.Rows[i].Tag = g;
            }
            _grid.CellClick += (s, e) => { if (e.RowIndex >= 0) Toggle(_grid.Rows[e.RowIndex]); };
            _grid.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Space || _grid.CurrentRow == null) return;
                Toggle(_grid.CurrentRow);
                e.Handled = true;
            };
            _grid.SelectionChanged += (s, e) => 
            {
                if (_grid.CurrentRow == null) return;
                var g = (GameEntry)_grid.CurrentRow.Tag;
                ShowArt(g);
                if (_saveButton != null) _saveButton.Enabled = _cancel == null && DiscSet.SavesFile(_data, g.AppId) != null;
            };
        }

        void Toggle(DataGridViewRow r)
        {
            var g = (GameEntry)r.Tag;
            if (_cancel != null || _installed.Contains(g.AppId)) return;
            if (!StoreReady(g)) { _state.Text = g.Name + " needs " + Stores.Name(g.AppId) + ", which isn't set up on this PC."; return; }
            if (!_ticked.Remove(g.AppId)) _ticked.Add(g.AppId);
            r.Cells["Pick"].Value = _ticked.Contains(g.AppId);
            ShowSum();
        }

        void ShowSum()
        {
            long n = _info.Games.Where(g => _ticked.Contains(g.AppId)).Sum(g => g.Size);
            _sum.Text = _ticked.Count == 0 ? "Nothing ticked" : _ticked.Count + " ticked, " + Size_(n);
        }

        void ShowArt(GameEntry g)
        {
            Image old = _art.Image, now = null;
            try
            {
                string f = Path.Combine(_data, "art_" + g.AppId + ".jpg");
                if (File.Exists(f)) using (Image i = Image.FromFile(f)) now = new Bitmap(i);
            }
            catch (Exception) { }
            _art.Image = now;
            if (old != null) old.Dispose();
        }

        void Begin()
        {
            MarkInstalled();
            if (_grid.CurrentRow != null)
            {
                ShowArt((GameEntry)_grid.CurrentRow.Tag);
                _saveButton.Enabled = DiscSet.SavesFile(_data, ((GameEntry)_grid.CurrentRow.Tag).AppId) != null;
            }
            var missing = new List<string>();
            if (_hasSteam && _libs.Count == 0) missing.Add("Steam");
            if (_hasEpic && _epicPlaces.Count == 0) missing.Add("the new Epic Games Launcher");
            _go.Enabled = _info.Games.Any(StoreReady);
            if (missing.Count > 0)
            {
                _state.Text = string.Join(" and ", missing) + (missing.Count > 1 ? " aren't" : " isn't") + " set up on this PC. Install " +
                    (missing.Count > 1 ? "them" : "it") + " and sign in, then run Setup again" + (_go.Enabled ? " to get those games too." : ".");
                _state.Text = char.ToUpper(_state.Text[0]) + _state.Text.Substring(1);
                return;
            }
            _state.Text = (_hasEpic ? "Steam and Epic have to be closed for the last step. Setup tells you when."
                : Steam.IsRunning() ? "Steam has to restart to add the games. Quit any Steam game you have open first."
                : "Steam will open when the games are installed.");
            if (!_hasSteam) _state.Text = "The Epic launcher has to be closed for the last step. Setup tells you when.";
        }

        void MarkInstalled()
        {
            foreach (DataGridViewRow r in _grid.Rows)
            {
                var g = (GameEntry)r.Tag;
                bool has = Stores.IsEpic(g.AppId) ? Epic.IsInstalled(g.AppId) : _libs.Any(l => File.Exists(Path.Combine(l, Stores.RecordName(g.AppId))));
                if (has) { _installed.Add(g.AppId); _ticked.Remove(g.AppId); }
                r.Cells["Pick"].Value = _ticked.Contains(g.AppId);
                r.Cells["Status"].Value = has ? "In " + Stores.Name(g.AppId) : !StoreReady(g) ? "Needs " + Stores.Name(g.AppId) : _hasSteam && _hasEpic ? Stores.Name(g.AppId) : "";
                r.DefaultCellStyle.ForeColor = has || !StoreReady(g) ? Theme.Dim : Theme.Ink;
            }
            ShowSum();
        }

        async Task OnlySaves()
        {
            if (_grid.CurrentRow == null) return;
            var g = (GameEntry)_grid.CurrentRow.Tag;
            bool epic = Stores.IsEpic(g.AppId), steam = epic ? Epic.IsRunning() : Steam.IsRunning();
            if (MessageBox.Show(this, "Restore the saves of " + g.Name + "?" + (steam && !epic ? "\n\nSteam has to restart for this. Quit any Steam game first." : ""),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _go.Enabled = _saveButton.Enabled = false;
            _cancel = new CancellationTokenSource();
            CancellationToken token = _cancel.Token;
            string result = null;
            try
            {
                await Task.Run(() =>
                {
                    if (epic) DiscSet.CloseEpic(this, token); else DiscSet.CloseSteam(this, token);
                    result = DiscSet.RestoreSaves(this, _data, g.AppId, g.Name);
                    if (steam && epic) Epic.Start();
                    else if (steam) Steam.Start("steam://nav/games");
                });
            }
            catch (OperationCanceledException) { result = "Cancelled."; }
            catch (Exception ex) { result = ex.Message; }
            _cancel.Dispose();
            _cancel = null;
            _go.Enabled = _info.Games.Any(StoreReady);
            _saveButton.Enabled = true;
            _state.Text = result;
        }

        async Task Go()
        {
            // in disc order, so nobody has to go back to an earlier disc for the next game if it can be helped
            List<GameEntry> list = _info.Games.Where(g => _ticked.Contains(g.AppId)).OrderBy(g => g.Discs().First()).ThenBy(g => g.Discs().Last()).ToList();
            if (list.Count == 0) { Warn("Tick at least one game first."); return; }
            long total = list.Sum(g => g.Size);
            foreach (var drive in list.GroupBy(g => Path.GetPathRoot(PlaceFor(g)).ToUpper()))
            {
                long need = drive.Sum(g => g.Size), free = DiscSet.Free(drive.Key);
                if (free >= 0 && free < need) { Warn("There isn't enough room on " + drive.Key + " These games need " + Size_(need) + "."); return; }
            }
            Dictionary<string, string> places = list.ToDictionary(g => g.AppId, PlaceFor);

            _go.Enabled = _lib.Enabled = _epicLib.Enabled = _saveButton.Enabled = _saves.Enabled = false;
            bool saves = _saves.Checked;
            int saved = 0;
            _close.Text = "Cancel";
            _cancel = new CancellationTokenSource();
            CancellationToken token = _cancel.Token;
            var errors = new List<string>();
            var notes = new List<string>();
            int ok = 0;
            bool stopped = false;
            try
            {
                await Task.Run(() =>
                {
                    var copied = new List<KeyValuePair<GameEntry, GameInstaller>>();
                    try
                    {
                        long before = 0;
                        for (int i = 0; i < list.Count; i++)
                        {
                            GameEntry g = list[i];
                            long start = before;
                            string head = (list.Count > 1 ? "(" + (i + 1) + "/" + list.Count + ") " : "") + g.Name + "... ";
                            var ins = new GameInstaller(g.AsDisc(_info.SetId, 1), _data, places[g.AppId]);
                            ins.Status = msg => Ui(() => _state.Text = head + msg);
                            List<int> discs = g.Discs();
                            try
                            {
                                ins.Copy(n => new KeyValuePair<string, DiscInfo>(
                                        DiscSet.Wait(_info, _disc, discs[n - 1], token, () => Ui(() => AskForDisc(discs[n - 1]))).Key, g.AsDisc(_info.SetId, n)),
                                    p => Ui(() => { _bar.Value = (int)((start + g.Size * p / 100) * 100 / Math.Max(1, total)); _state.Text = head + p + "%"; }), token);
                                copied.Add(new KeyValuePair<GameEntry, GameInstaller>(g, ins));
                            }
                            catch (OperationCanceledException) { ins.Dispose(); throw; }
                            catch (Exception ex) { ins.Dispose(); errors.Add(g.Name + ": " + ex.Message); }
                            before += g.Size;
                        }
                        if (copied.Count == 0) return;
                        bool epic = copied.Any(c => Stores.IsEpic(c.Key.AppId)), steam = copied.Any(c => !Stores.IsEpic(c.Key.AppId));
                        Ui(() => _state.Text = "Adding the games...");
                        if (epic) DiscSet.CloseEpic(this, token);
                        if (steam) DiscSet.CloseSteam(this, token);
                        foreach (var c in copied)
                        {
                            try { c.Value.Commit(); ok++; if (c.Value.Note != null) notes.Add(c.Value.Note); }
                            catch (Exception ex) { errors.Add(c.Key.Name + ": " + ex.Message); continue; }
                            string r = saves ? DiscSet.RestoreSaves(this, _data, c.Key.AppId, c.Key.Name) : null;
                            if (r == null) continue;
                            if (r.EndsWith("restored.")) saved++; else notes.Add(r);
                        }
                        if (ok > 0 && steam) Steam.Start("steam://nav/games");
                        if (ok > 0 && epic) Epic.Start();
                    }
                    finally { foreach (var c in copied) c.Value.Dispose(); }
                });
            }
            catch (OperationCanceledException) { stopped = true; }
            catch (Exception ex) { errors.Add(ex.Message); }
            _cancel.Dispose();
            _cancel = null;

            _go.Enabled = _lib.Enabled = _epicLib.Enabled = _saves.Enabled = true;
            _saveButton.Enabled = _grid.CurrentRow != null && DiscSet.SavesFile(_data, ((GameEntry)_grid.CurrentRow.Tag).AppId) != null;
            _close.Text = "Close";
            _bar.Value = stopped || ok == 0 ? 0 : 100;
            MarkInstalled();
            _state.Text = stopped ? "Cancelled. Nothing was installed."
                : ok + (ok == 1 ? " game" : " games") + " installed" + (saved > 0 ? ", saves restored for " + saved : "") + "." + (errors.Count > 0 ? " " + errors.Count + " failed." : " Tick more, or close Setup.");
            if (errors.Count + notes.Count > 0) Warn(string.Join("\n\n", errors.Concat(notes)));
        }

        void AskForDisc(int number)
        {
            _state.Text = "Please insert Disc " + number + " of " + _info.Total + ". The copy carries on by itself.";
            System.Media.SystemSounds.Asterisk.Play();
            Activate();
        }

        void Ui(Action a) { try { if (!IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { } }
        void Warn(string s) { MessageBox.Show(this, s, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
    }
}
