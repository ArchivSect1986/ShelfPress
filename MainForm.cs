using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ShelfPress
{
    public class MainForm : Form
    {
        readonly Settings _set = Settings.Load();
        readonly Catalog _cat = new Catalog();
        List<string> _libs = new List<string>();
        List<Game> _games = new List<Game>();
        readonly HashSet<string> _checked = new HashSet<string>();
        CancellationTokenSource _cancel;
        bool _busy;

        readonly DataGridView _grid = new DataGridView();
        readonly TextBox _filter = new TextBox();
        readonly TextBox _out = new TextBox();
        readonly ComboBox _media = new ComboBox();
        readonly TextBox _src = new TextBox();
        readonly TextBox _lib = new TextBox();
        readonly TextBox _epic = new TextBox();
        readonly CheckBox _verify = new CheckBox();
        readonly CheckBox _saves = new CheckBox();
        readonly ComboBox _recovery = new ComboBox();
        readonly CheckBox _fill = new CheckBox();
        readonly Label _discLine = Theme.Label("", Theme.Dim);
        readonly System.Windows.Forms.Timer _discTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        readonly OwnBurner _discBurner = new OwnBurner();
        List<BurnDrive> _discDrives;
        DateTime _discDrivesAt;
        bool _discLooking, _discWindowOpen;
        static readonly int[] RecoveryChoices = { 0, 5, 10 };
        int _scanId;
        readonly TextBox _log = new TextBox();
        readonly BlueBar _bar = new BlueBar();
        readonly Label _state = Theme.Label("Ready", Theme.Ink);
        readonly Label _summary = Theme.Label("", Theme.Dim);
        Button _pack, _stop;
        readonly List<Control> _lock = new List<Control>();

        public MainForm()
        {
            Text = "ShelfPress";
            Font = new Font("Segoe UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1060, 700);
            MinimumSize = new Size(900, 560);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Back;
            ForeColor = Theme.Ink;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(14) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));
            Controls.Add(root);

            root.Controls.Add(BuildTop(), 0, 0);
            BuildGrid();
            root.Controls.Add(_grid, 0, 1);
            root.Controls.Add(BuildOptions(), 0, 2);
            root.Controls.Add(BuildActions(), 0, 3);

            _bar.Dock = DockStyle.Fill;
            _bar.Margin = new Padding(0, 4, 0, 8);
            root.Controls.Add(_bar, 0, 4);

            _log.Multiline = true; _log.ReadOnly = true; _log.ScrollBars = ScrollBars.Vertical; _log.Dock = DockStyle.Fill;
            _log.BackColor = Theme.Panel; _log.ForeColor = Theme.Dim; _log.BorderStyle = BorderStyle.FixedSingle;
            _log.Margin = new Padding(0);
            var menu = new ContextMenuStrip();
            menu.Items.Add("Copy all", null, (s2, e2) => { try { if (_log.Text != "") Clipboard.SetText(_log.Text); } catch (Exception) { } });
            menu.Items.Add("Open the log file", null, (s2, e2) =>
            {
                try { if (File.Exists(LogFile)) using (Process.Start(new ProcessStartInfo("notepad.exe", "\"" + LogFile + "\"") { UseShellExecute = true })) { } else Warn("Nothing has been logged yet."); }
                catch (Exception ex) { Warn(ex.Message); }
            });
            _log.ContextMenuStrip = menu;
            root.Controls.Add(_log, 0, 5);

            Shown += async (s, e) => { Rescan(); await StartupUpdateCheck(); };
            FormClosing += OnClosingForm;
        }

        // ------------------------------------------------------------ layout

        Control BuildTop()
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 8, Margin = new Padding(0, 0, 0, 10) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 6; i++) t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.Controls.Add(Theme.Label("Search", Theme.Dim), 0, 0);
            StyleBox(_filter);
            _filter.Dock = DockStyle.Fill;
            _filter.Margin = new Padding(0, 4, 16, 4);
            _filter.TextChanged += (s, e) => FillGrid();
            t.Controls.Add(_filter, 1, 0);

            Button rescan = Theme.Button("Rescan", false, (s, e) => Rescan());
            Button restore = Theme.Button("Open output folder", false, (s, e) => OpenOutput());
            Button catalog = Theme.Button("Catalog", false, (s, e) => ShowCatalog());
            Button update = null;
            update = Theme.Button("Check for updates", false, async (s, e) => await CheckUpdates(update));
            Button about = Theme.Button("About", false, (s, e) => { using (var d = new AboutForm()) d.ShowDialog(this); });
            about.Margin = new Padding(0);
            t.Controls.Add(rescan, 2, 0);
            t.Controls.Add(restore, 3, 0);
            t.Controls.Add(catalog, 4, 0);
            t.Controls.Add(update, 5, 0);
            t.Controls.Add(about, 6, 0);
            _lock.AddRange(new Control[] { rescan, restore, catalog, update });
            return t;
        }

        void BuildGrid()
        {
            Theme.Grid(_grid, Font);
            _grid.MultiSelect = true;

            _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Pick", HeaderText = "", FillWeight = 5, MinimumWidth = 34, SortMode = DataGridViewColumnSortMode.NotSortable });
            AddColumn("Name", "Game", 34);
            AddColumn("Store", "Store", 8);
            AddColumn("Size", "Size", 10);
            _grid.Columns["Size"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            AddColumn("Status", "Status", 17);
            AddColumn("Discs", "Discs", 8);
            AddColumn("Saves", "Saves", 14);
            AddColumn("Archived", "In catalog", 11);
            AddColumn("Folder", "Folder", 20);

            _grid.SortCompare += (s, e) =>
            {
                if (e.Column.Name != "Size") return;
                e.SortResult = ((Game)_grid.Rows[e.RowIndex1].Tag).Size.CompareTo(((Game)_grid.Rows[e.RowIndex2].Tag).Size);
                e.Handled = true;
            };
            _grid.CellClick += (s, e) => { if (e.RowIndex >= 0 && e.ColumnIndex == 0) ToggleRows(new[] { _grid.Rows[e.RowIndex] }); };
            _grid.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Space) return;
                ToggleRows(_grid.SelectedRows.Cast<DataGridViewRow>().ToArray());
                e.Handled = true;
            };

            var menu = new ContextMenuStrip();
            menu.Items.Add("Open folder", null, (s, e) => { Game g = Current(); if (g != null) OpenFolder(g.Backup != null ? g.Backup.Folder : g.Folder); });
            menu.Items.Add("Save folders...", null, (s, e) => { Game g = Current(); if (g != null) EditSaves(g); });
            menu.Opening += (s, e) => { if (_busy || Current() == null) e.Cancel = true; };
            _grid.ContextMenuStrip = menu;
            _grid.CellMouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Right || e.RowIndex < 0 || _grid.Rows[e.RowIndex].Selected) return;
                _grid.ClearSelection();
                _grid.CurrentCell = _grid.Rows[e.RowIndex].Cells[1];
                _grid.Rows[e.RowIndex].Selected = true;
            };
        }

        void AddColumn(string name, string header, float weight)
        {
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = header, FillWeight = weight });
        }

        Control BuildOptions()
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 5, Margin = new Padding(0, 10, 0, 0) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            AddFolderRow(t, 0, "Steam games are in", _lib, _set.GamesFolder, "Pick steamapps\\common in your Steam library", Rescan);
            AddFolderRow(t, 1, "Epic games are in", _epic, _set.EpicFolder, "Pick the folder your Epic games are installed in", Rescan);
            AddFolderRow(t, 2, "Steam backups (optional)", _src, _set.BackupFolder, "Which folder holds your Steam backups?", Rescan);
            AddFolderRow(t, 3, "Save ISOs to", _out, _set.OutputFolder, "Where should the ISOs go?", null);

            var flow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0) };
            flow.Controls.Add(Theme.Label("Disc type", Theme.Dim));
            StyleCombo(_media, 170);
            _media.Items.AddRange(Media.All);
            _media.SelectedIndex = Math.Max(0, Media.IndexOf(_set.MediaName, _set.Media));
            _media.SelectedIndexChanged += (s, e) => { foreach (DataGridViewRow r in _grid.Rows) PaintRow(r); };
            flow.Controls.Add(_media);
            StyleCheck(_verify, "Verify when done", _set.Verify);
            StyleCheck(_saves, "Include save games", _set.IncludeSaves);
            flow.Controls.Add(_verify);
            flow.Controls.Add(_saves);
            StyleCombo(_recovery, 150);
            _recovery.Items.AddRange(new object[] { "No recovery data", "Recovery data 5%", "Recovery data 10%" });
            _recovery.SelectedIndex = Math.Max(0, Array.IndexOf(RecoveryChoices, _set.Recovery));
            _recovery.SelectedIndexChanged += (s, e) => { foreach (DataGridViewRow r in _grid.Rows) PaintRow(r); };
            _recovery.Margin = new Padding(0, 0, 16, 0);
            StyleCheck(_fill, "Fill each disc", _set.FillDiscs);
            if (Features.RecoveryAndFill) { flow.Controls.Add(_recovery); flow.Controls.Add(_fill); }
            Button look = Theme.Button("Setup look...", false, (s, e) => ChooseLook());
            look.Margin = new Padding(0, 0, 16, 0);
            flow.Controls.Add(look);
            _lock.Add(look);
            t.Controls.Add(flow, 0, 4);
            t.SetColumnSpan(flow, 3);
            // what's in the burner right now: blank or used, write-once or rewritable
            _discLine.AutoSize = false;
            _discLine.AutoEllipsis = true;
            _discLine.Dock = DockStyle.Fill;
            _discLine.Height = 22;
            _discLine.Margin = new Padding(0, 2, 0, 4);
            t.RowCount = 6;
            t.Controls.Add(_discLine, 0, 5);
            t.SetColumnSpan(_discLine, 3);
            _discLine.Visible = Features.OwnBurner;
            _media.SelectedIndexChanged += async (s, e) => await LookAtDiscs();
            _discTimer.Tick += async (s, e) => await LookAtDiscs();
            if (Features.OwnBurner) _discTimer.Start();
            _lock.AddRange(new Control[] { _media, _verify, _saves, _recovery, _fill });
            return t;
        }

        void AddFolderRow(TableLayoutPanel t, int row, string label, TextBox box, string value, string title, Action picked)
        {
            t.Controls.Add(Theme.Label(label, Theme.Dim), 0, row);
            StyleBox(box);
            box.Text = value;
            box.Dock = DockStyle.Fill;
            box.Margin = new Padding(0, 4, 8, 4);
            t.Controls.Add(box, 1, row);
            Button b = Theme.Button("Browse...", false, (s, e) =>
            {
                string p = PickFolder(title, box.Text);
                if (p == null) return;
                box.Text = p;
                if (picked != null) picked();
            });
            b.Margin = new Padding(0, 0, 0, 4);
            t.Controls.Add(b, 2, row);
            _lock.AddRange(new Control[] { box, b });
        }

        Control BuildActions()
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 8, 0, 4) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var flow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            _pack = Theme.Button("Make ISOs", true, async (s, e) => await BuildChecked());
            Button check = Theme.Button("Check a disc...", false, async (s, e) => await CheckDisc());
            Button usb = Theme.Button("Copy to USB...", false, async (s, e) => await CopyToUsb());
            Button burn = Theme.Button("Burn...", false, (s, e) => Burn(null));
            Button erase = Theme.Button("Erase disc...", false, (s, e) => EraseDisc());
            Button cover = Theme.Button("Make cover...", false, (s, e) => MakeCover());
            Button all = Theme.Button("Tick all / none", false, (s, e) => TickAll());
            _stop = Theme.Button("Cancel", false, (s, e) => { if (_cancel != null) { _cancel.Cancel(); _stop.Enabled = false; } });
            _stop.Enabled = false;
            flow.Controls.AddRange(new Control[] { _pack, usb, burn, erase, cover, all, check, _stop });
            erase.Visible = Features.OwnBurner;
            t.Controls.Add(flow, 0, 0);
            _state.AutoEllipsis = true;
            _state.AutoSize = false;
            _state.Dock = DockStyle.Fill;
            _state.TextAlign = ContentAlignment.MiddleLeft;
            _state.Margin = new Padding(8, 0, 8, 0);
            t.Controls.Add(_state, 1, 0);
            _summary.Margin = new Padding(0, 4, 0, 4);
            t.Controls.Add(_summary, 2, 0);
            _lock.AddRange(new Control[] { _pack, usb, burn, cover, all, check });
            return t;
        }

        static int Clamp(int v, int count) { return v < 0 || v >= count ? 0 : v; }

        static void StyleBox(TextBox b)
        {
            b.BackColor = Theme.Field; b.ForeColor = Theme.Ink; b.BorderStyle = BorderStyle.FixedSingle;
        }

        static void StyleCombo(ComboBox c, int width)
        {
            c.DropDownStyle = ComboBoxStyle.DropDownList; c.FlatStyle = FlatStyle.Flat;
            c.BackColor = Theme.Field; c.ForeColor = Theme.Ink; c.Width = width; c.Margin = new Padding(0, 1, 16, 0);
        }

        static void StyleCheck(CheckBox c, string text, bool on)
        {
            c.Text = text; c.Checked = on; c.AutoSize = true; c.ForeColor = Theme.Ink; c.Margin = new Padding(0, 4, 16, 0);
        }

        // ------------------------------------------------------------ list

        void Rescan()
        {
            string games = _lib.Text.Trim();
            // this folder, plus any library Steam itself knows about
            _libs = Steam.FindLibraries(new[] { games }, Log);
            if (games != "" && Steam.NormalizeLibrary(games) == null) Log("That isn't a Steam library folder: " + games);
            List<Backup> backups = Backup.FindAll(Backup.Roots(_src.Text.Trim()), Log);
            // one row per backup, then the installed games that don't have one
            _games = backups.Select(b => new Game { AppId = b.AppId, Name = b.Name, Size = b.Size, Backup = b }).ToList();
            foreach (Game g in Steam.Scan(_libs, Log))
            {
                List<Game> same = _games.Where(x => x.AppId == g.AppId).ToList();
                if (same.Count == 0) _games.Add(g);
                foreach (Game x in same) 
                {
                    x.Installed = true; x.StateFlags = g.StateFlags; x.Name = g.Name; x.BuildId = g.BuildId;
                    x.InstallDir = g.InstallDir; x.SteamApps = g.SteamApps; x.ManifestPath = g.ManifestPath;
                    if (!x.Ready) x.Size = g.Size;
                }
            }
            List<Game> epic = Epic.Scan(Log);      // Epic's launcher says itself where its games are
            _games.AddRange(epic);
            if (_epic.Text.Trim() == "") _epic.Text = Epic.DefaultFolder();
            string epicDir = _epic.Text.Trim();
            if (epicDir != "" && !Directory.Exists(epicDir)) Log("The Epic games folder doesn't exist: " + epicDir);
            List<Game> lost = Epic.NotListed(epicDir, epic.Select(g => g.EpicDir));
            _games.AddRange(lost);
            if (lost.Count > 0)
                Log(lost.Count + (lost.Count == 1 ? " game folder" : " game folders") + " in " + epicDir + (lost.Count == 1 ? " isn't" : " aren't") +
                    " in Epic's list, so ShelfPress can't archive " + (lost.Count == 1 ? "it" : "them") + ". Install or locate the game in the Epic Games Launcher first, then click Rescan.");
            _games.AddRange(Gog.Scan(Log));
            if (Features.Ubisoft) _games.AddRange(Ubisoft.Scan(Log));  // Ubisoft Connect games, from its Installs registry key
            if (Features.Ea) _games.AddRange(Ea.Scan(Log));       // EA app games, in EA Games folders      // GOG's offline installers and Galaxy list their games in the registry
            if (Epic.OldLauncherOnly) Log("Epic games: ShelfPress needs the new Epic Games Launcher. The old one isn't supported.");
            _games = _games.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var ids = new HashSet<string>(_games.Where(g => g.CanMake).Select(Key));
            _checked.RemoveWhere(k => !ids.Contains(k));
            FillGrid();
            int found = _games.Count(g => g.Installed);
            Log("Found " + found + (found == 1 ? " installed game (" : " installed games (") + _games.Count(g => g.Installed && Stores.IsEpic(g.AppId)) + " from Epic, " + _games.Count(g => g.Installed && Stores.IsGog(g.AppId)) + " from GOG" + (Features.Ea ? ", " + _games.Count(g => g.Installed && Stores.IsEa(g.AppId)) + " from EA" : "") + (Features.Ubisoft ? ", " + _games.Count(g => g.Installed && Stores.IsUbisoft(g.AppId)) + " from Ubisoft" : "") + ") and " + backups.Count + (backups.Count == 1 ? " Steam backup." : " Steam backups."));
            SaveSettings();
            ScanSaves();
        }

        List<SaveFile> FindSaves(Game g)
        {
            List<string> extra;
            lock (_set.SaveFolders) _set.SaveFolders.TryGetValue(g.AppId, out extra);
            return Saves.Find(g.AppId, extra == null ? null : extra.ToArray(), g.Name);
        }

        void ScanSaves()
        {
            int id = ++_scanId;
            List<Game> list = _games;
            if (!Saves.HasList) Log("SaveLocations.txt is missing next to ShelfPress.exe, so only Steam Cloud saves and folders you add are found.");
            Task.Run(() =>
            {
                foreach (Game g in list)
                {
                    if (id != _scanId || IsDisposed) return;
                    string text = SavesText(FindSaves(g));
                    Game done = g;
                    Ui(() => { if (id == _scanId) ShowSaves(done, text); });
                }
            });
        }

        static string SavesText(List<SaveFile> files)
        {
            return files.Count == 0 ? "None found" : files.Count + (files.Count == 1 ? " file, " : " files, ") + Text_(files.Sum(f => f.Size));
        }

        void ShowSaves(Game g, string text)
        {
            g.SavesText = text;
            foreach (DataGridViewRow r in _grid.Rows) if (ReferenceEquals(r.Tag, g)) r.Cells["Saves"].Value = text;
        }

        // Called from the worker while a set is being made.
        byte[] PackSaves(Game g)
        {
            List<SaveFile> files = FindSaves(g);
            if (files.Count == 0) { Log(g.Name + ": no save games found to include."); return null; }
            long size = files.Sum(f => f.Size);
            if (size > Saves.Limit)
            {
                Log(g.Name + ": SAVES NOT INCLUDED, they are " + Text_(size) + " and the limit is " + Text_(Saves.Limit) + ".");
                return null;
            }
            try
            {
                byte[] zip = Saves.Pack(files);
                Log(g.Name + ": " + SavesText(files) + " of saves included.");
                return zip;
            }
            catch (Exception ex) { Log(g.Name + ": SAVES NOT INCLUDED. " + ex.Message); return null; }
        }

        void EditSaves(Game g)
        {
            using (Form f = Theme.Dialog("Save games of " + g.Name, 640, 360))
            {
                var list = new ListBox { Dock = DockStyle.Fill, BackColor = Theme.Panel, ForeColor = Theme.Ink, BorderStyle = BorderStyle.None, IntegralHeight = false, HorizontalScrollbar = true };
                Label info = Theme.Label("", Theme.Dim);
                List<string> mine;
                if (!_set.SaveFolders.TryGetValue(g.AppId, out mine)) mine = new List<string>();
                mine = new List<string>(mine);
                Action store = () =>
                {
                    lock (_set.SaveFolders) { if (mine.Count == 0) _set.SaveFolders.Remove(g.AppId); else _set.SaveFolders[g.AppId] = new List<string>(mine); }
                    SaveSettings();
                };
                Action fill = () =>
                {
                    List<SaveFile> files = FindSaves(g);
                    list.Items.Clear();
                    foreach (string m in mine) list.Items.Add("Added by you:  " + Saves.ToFull(m));
                    foreach (SaveFile x in files) list.Items.Add(x.Full + "   " + Text_(x.Size));
                    info.Text = files.Count == 0 ? "Nothing found. If you know the folder, add it here." : SavesText(files) + " will go on the disc.";
                    ShowSaves(g, SavesText(files));
                };
                var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(14) };
                t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
                bar.Controls.Add(Theme.Button("Add folder...", true, (s, e) =>
                {
                    string p = PickFolder("Which folder holds the saves of " + g.Name + "?", "");
                    if (p == null) return;
                    if (g.Installed && (p + "\\").StartsWith(g.Folder + "\\", StringComparison.OrdinalIgnoreCase)) { Warn("That is inside the game folder, so it is already on the disc."); return; }
                    string place = Saves.ToPlace(p);
                    if (place == null) { Warn("Pick a folder inside your user folder (Documents, AppData, Saved Games...), so it can be put back on another PC."); return; }
                    if (place.StartsWith("Home/AppData") || place.Split('/').Length < 3 && (place.StartsWith("SteamUser/") ||
                        new[] { "microsoft", "my games", "saved games", "desktop", "downloads", "documents" }.Contains(Path.GetFileName(p).ToLower())))
                    { Warn("That folder holds more than this game. Pick the game's own folder inside it."); return; }
                    if (!mine.Contains(place)) mine.Add(place);
                    store();
                    fill();
                }));
                bar.Controls.Add(Theme.Button("Remove added folder", false, (s, e) =>
                {
                    if (list.SelectedIndex < 0 || list.SelectedIndex >= mine.Count) { Warn("Click one of the folders you added first."); return; }
                    mine.RemoveAt(list.SelectedIndex);
                    store();
                    fill();
                }));
                bar.Controls.Add(Theme.Button("Close", false, (s, e) => f.Close()));
                t.Controls.Add(info, 0, 0);
                t.Controls.Add(list, 0, 1);
                t.Controls.Add(bar, 0, 2);
                f.Controls.Add(t);
                fill();
                f.ShowDialog(this);
            }
        }

        // ------------------------------------------------------------ checking a disc

        async Task CheckDisc()
        {
            string dir = PickSet(this);
            if (dir == null) return;
            CheckResult r = null;
            Exception error = null;
            string title = Checker.Title(dir);
            Log("Checking " + title + " in " + dir);
            bool stopped = await Work(token =>
            {
                try { r = Checker.Run(dir, p => Progress("Checking " + title, p), token); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { error = ex; }
            });
            if (stopped) { _state.Text = "Check cancelled."; return; }
            if (error != null) { _state.Text = "The check stopped."; Log("Check failed: " + error.Message); Warn(error.Message); return; }
            foreach (string p in r.Problems) Log("  " + p);
            RememberCheck(dir, r);
            string read = r.Files + " files, " + Text_(r.Bytes);
            if (r.Problems.Count > 0)
            {
                _state.Text = r.Name + ": " + r.Problems.Count + (r.Problems.Count == 1 ? " problem." : " problems.");
                MessageBox.Show(this, r.Name + " has problems:\n\n" + string.Join("\n", r.Problems.Take(12)) +
                    (r.Problems.Count > 12 ? "\n...and more, see the messages at the bottom of the window" : "") + "\n\nMake a new copy while you still can.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else if (r.ReadOnlyTest)
            {
                _state.Text = r.Name + ": everything could be read.";
                Warn("Everything on it could be read (" + read + ").\n\nThis one has no checksums, so ShelfPress can't tell whether the contents changed.");
            }
            else
            {
                _state.Text = r.Name + " is OK.";
                Warn(r.Name + " is OK.\n\n" + read + " read and all checksums match.");
            }
            Log(_state.Text + " (" + read + ")");
        }

        string PickSet(IWin32Window owner)
        {
            var sets = new List<string>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
                try { if ((d.DriveType == DriveType.CDRom || d.DriveType == DriveType.Removable) && d.IsReady) sets.AddRange(Checker.FindSets(d.Name)); }
                catch (Exception) { }
            using (Form f = Theme.Dialog("Check a disc or USB stick", 520, 175))
            {
                var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18) };
                t.Controls.Add(Theme.Label("Reads everything on it and compares it with the checksums made at the start.", Theme.Ink));
                var combo = new ComboBox();
                StyleCombo(combo, 480);
                combo.Margin = new Padding(0, 6, 0, 12);
                foreach (string s in sets) combo.Items.Add(Path.GetPathRoot(s) + "   " + Checker.Title(s));
                if (sets.Count == 0) { combo.Items.Add("No ShelfPress disc or stick found"); combo.Enabled = false; }
                combo.SelectedIndex = 0;
                t.Controls.Add(combo);
                var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
                Button go = Theme.Button("Check", true, (s, e) => f.DialogResult = DialogResult.OK);
                go.Enabled = sets.Count > 0;
                bar.Controls.Add(go);
                bar.Controls.Add(Theme.Button("Other folder...", false, (s, e) => f.DialogResult = DialogResult.Yes));
                bar.Controls.Add(Theme.Button("Cancel", false, (s, e) => f.DialogResult = DialogResult.Cancel));
                t.Controls.Add(bar);
                f.Controls.Add(t);
                DialogResult r = f.ShowDialog(owner);
                if (r == DialogResult.OK) return sets[combo.SelectedIndex];
                if (r != DialogResult.Yes) return null;
            }
            string p = PickFolder("Pick the disc, or the folder that has Setup.exe in it", "", owner);
            if (p == null) return null;
            if (Checker.IsSet(p)) return p;
            MessageBox.Show(owner, "There is no ShelfPress set or Steam backup in " + p, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return null;
        }

        static string Key(Game g) { return g.Backup == null ? g.AppId : g.Backup.Folder; }

        void FillGrid()
        {
            string f = _filter.Text.Trim();
            _grid.Rows.Clear();
            foreach (Game g in _games)
            {
                if (f != "" && g.AppId != f && f.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Any(w => g.Name.IndexOf(w, StringComparison.CurrentCultureIgnoreCase) < 0)) continue;
                int i = _grid.Rows.Add(_checked.Contains(Key(g)), g.Name, Stores.Name(g.AppId), Text_(g.Size), "", "", g.SavesText, "", g.Backup == null ? g.Folder : g.Backup.Folder);
                _grid.Rows[i].Tag = g;
                PaintRow(_grid.Rows[i]);
            }
            UpdateSummary();
        }

        static string Text_(long size) { return ShelfPress.Text.Size(size); }

        void PaintRow(DataGridViewRow r)
        {
            var g = (Game)r.Tag;
            r.Cells["Status"].Value = g.StatusText;
            string arch = _cat.Archived(g);
            r.Cells["Archived"].Value = arch;
            r.Cells["Archived"].Style.ForeColor = r.Cells["Archived"].Style.SelectionForeColor = arch == "Yes" ? Theme.Good : Theme.Warn;
            long cap = ((Media)_media.SelectedItem).Bytes;
            r.Cells["Discs"].Value = DiscCount(g, cap, RecoveryPercent);
            Color c = g.CanMake ? Theme.Good : g.Backup != null ? Theme.Warn : Theme.Dim;
            r.Cells["Status"].Style.ForeColor = c;
            r.Cells["Status"].Style.SelectionForeColor = c;
        }

        int RecoveryPercent { get { return Features.RecoveryAndFill ? RecoveryChoices[Math.Max(0, _recovery.SelectedIndex)] : 0; } }

        static string DiscCount(Game g, long cap, int recovery)
        {
            if (!g.CanMake) return "";
            long size = Recovery.WithRecovery(g.Size, 2147481600, recovery);
            if (!g.Ready) return cap == 0 ? "1" : size <= cap ? "1" : "about " + (size + cap - 1) / cap;
            try { return DiscBuilder.Plan(g.Backup.Files, cap, 2000000).Count.ToString(); }
            catch (IOException) { return "won't fit"; }
        }

        void ToggleRows(DataGridViewRow[] rows)
        {
            if (_busy || rows.Length == 0) return;
            bool on = rows.Any(r => !_checked.Contains(Key((Game)r.Tag)));
            foreach (DataGridViewRow r in rows) SetTick(r, on);
            UpdateSummary();
        }

        void SetTick(DataGridViewRow r, bool on)
        {
            var g = (Game)r.Tag;
            if (on && !g.CanMake) { _state.Text = g.Name + ": " + g.StatusText.ToLower() + "."; return; }
            if (on) _checked.Add(Key(g)); else _checked.Remove(Key(g));
            r.Cells[0].Value = on;
        }

        void TickAll()
        {
            var rows = _grid.Rows.Cast<DataGridViewRow>().Where(r => ((Game)r.Tag).CanMake).ToArray();
            ToggleRows(rows);
        }

        void UpdateSummary()
        {
            List<Game> l = Ticked();
            _summary.Text = l.Count == 0 ? "Nothing ticked" : l.Count + " ticked, " + Text_(l.Sum(g => g.Size));
        }

        List<Game> Ticked() { return _games.Where(g => _checked.Contains(Key(g))).ToList(); }

        Game Current()
        {
            return _grid.SelectedRows.Count > 0 ? (Game)_grid.SelectedRows[0].Tag : null;
        }

        // ------------------------------------------------------------ case covers

        // The cover is for what is ticked, or else the game that is selected. A set already in the catalog gives
        // the real disc count and date; otherwise the cover is made from the games as they are on this PC.
        void MakeCover()
        {
            List<Game> games = Ticked().Where(g => g.Installed).ToList();
            if (games.Count == 0) { Game c = Current(); if (c != null && c.Installed) games.Add(c); }
            if (games.Count == 0) { Warn("Tick a game, or click one in the list, to make its cover."); return; }
            var ids = new HashSet<string>(games.Select(g => g.AppId));
            long capNow = ((Media)_media.SelectedItem).Bytes;
            string mediaNow = capNow <= 0 ? "" : _media.SelectedItem.ToString();
            var made = _cat.Sets.Where(x => x.Games.Count == ids.Count && x.Games.All(y => ids.Contains(y.AppId))).OrderByDescending(x => x.Made ?? "").ToList();
            // the set made for the Disc type picked now; a set made earlier for another disc type would show the wrong discs
            CatalogSet set = made.FirstOrDefault(x => (x.Media ?? "") == mediaNow);
            CatalogSet earlier = made.FirstOrDefault();
            if (set == null)
            {
                // the same count the list shows: the games plus their recovery data, over the disc size
                long cap = capNow, size = games.Sum(g => Recovery.WithRecovery(g.Size, 2147481600, RecoveryPercent));
                int total = cap <= 0 ? 1 : (int)Math.Max(1, (size + cap - 1) / cap);
                set = new CatalogSet { Name = games.Count == 1 ? games[0].Name : "Game Collection", Made = DateTime.Now.ToString("yyyy-MM-dd"), Media = cap <= 0 ? "" : _media.SelectedItem.ToString(), Total = total };
                foreach (Game g in games) set.Games.Add(new CatalogGame { AppId = g.AppId, Name = g.Name, Version = g.BuildId ?? "", Size = g.Size, Discs = Enumerable.Range(1, total).ToList() });
                if (earlier != null)
                {
                    // same games made before on another disc type: keep the name, the back cover details and where the art was moved
                    set.Name = earlier.Name;
                    set.Description = earlier.Description; set.Requirements = earlier.Requirements; set.Credits = earlier.Credits;
                    set.Features = earlier.Features; set.Genres = earlier.Genres; set.Rating = earlier.Rating; set.Languages = earlier.Languages;
                    set.RequirementsLooked = earlier.RequirementsLooked;
                    if (earlier.Art != null) set.Art = new Dictionary<string, ArtPos>(earlier.Art);
                    // and a collection keeps its game order and release years
                    var order = earlier.Games.Select(x => x.AppId).ToList();
                    foreach (CatalogGame x in set.Games) x.Year = earlier.Games.First(y => y.AppId == x.AppId).Year;
                    set.Games.Sort((x, y) => order.IndexOf(x.AppId).CompareTo(order.IndexOf(y.AppId)));
                    set.Ordered = earlier.Ordered; set.YearsLooked = earlier.YearsLooked;
                }
                else if (games.Count > 1)
                {
                    string name = Prompt("Name for the collection's cover:", "Game Collection");
                    if (name == null) return;
                    set.Name = name;
                }
            }
            bool inCatalog = _cat.Sets.Contains(set);
            using (var f = new CoverForm(set, inCatalog ? (Action)(() => { try { _cat.Save(); } catch (Exception ex) { Log("The catalog could not be saved: " + ex.Message); } }) : null)) f.ShowDialog(this);
        }

        string Prompt(string question, string value)
        {
            using (Form f = Theme.Dialog("Make cover", 420, 150))
            {
                var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18) };
                t.Controls.Add(Theme.Label(question, Theme.Ink));
                var box = new TextBox { Text = value, Width = 380, BackColor = Theme.Field, ForeColor = Theme.Ink, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 6, 0, 10) };
                t.Controls.Add(box);
                var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
                Button ok = Theme.Button("OK", true, (s2, e2) => f.DialogResult = DialogResult.OK);
                bar.Controls.Add(ok);
                bar.Controls.Add(Theme.Button("Cancel", false, (s2, e2) => f.DialogResult = DialogResult.Cancel));
                t.Controls.Add(bar);
                f.Controls.Add(t);
                f.AcceptButton = ok;
                return f.ShowDialog(this) == DialogResult.OK && box.Text.Trim() != "" ? box.Text.Trim() : null;
            }
        }

        // ------------------------------------------------------------ making discs

        async Task BuildChecked()
        {
            string output = _out.Text.Trim();
            if (Ticked().Count > 0 && (output == "" || !Path.IsPathRooted(output))) { Warn("Pick a folder to save the ISOs to."); return; }
            await Choose(output, false);
        }

        async Task CopyToUsb()
        {
            if (Ticked().Count == 0) { Warn("Tick at least one game first."); return; }
            string place = PickUsb();
            if (place != null) await Choose(place, true);
        }

        string PickUsb()
        {
            using (Form f = Theme.Dialog("Copy to USB", 460, 170))
            {
                var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18) };
                t.Controls.Add(Theme.Label("Each game gets its own folder. Nothing else on the stick is changed.", Theme.Ink));
                var roots = new List<string>();
                var combo = new ComboBox();
                StyleCombo(combo, 420);
                combo.Margin = new Padding(0, 6, 0, 12);
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (d.DriveType != DriveType.Removable || !d.IsReady) continue;
                        combo.Items.Add(d.Name + "  " + d.VolumeLabel + "   " + Text_(d.AvailableFreeSpace) + " free");
                        roots.Add(d.Name);
                    }
                    catch (Exception) { }     // pulled out just now
                }
                bool any = roots.Count > 0;
                if (!any) { combo.Items.Add("No USB stick found"); combo.Enabled = false; }
                combo.SelectedIndex = 0;
                t.Controls.Add(combo);
                var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
                Button go = Theme.Button("Copy", true, (s, e) => f.DialogResult = DialogResult.OK);
                go.Enabled = any;
                bar.Controls.Add(go);
                bar.Controls.Add(Theme.Button("Other drive or folder...", false, (s, e) => f.DialogResult = DialogResult.Yes));
                bar.Controls.Add(Theme.Button("Cancel", false, (s, e) => f.DialogResult = DialogResult.Cancel));
                t.Controls.Add(bar);
                f.Controls.Add(t);
                DialogResult r = f.ShowDialog(this);
                if (r == DialogResult.OK) return roots[combo.SelectedIndex];
                return r == DialogResult.Yes ? PickFolder("Pick the drive or folder to copy to", "") : null;
            }
        }

        // With more than one game ticked: one set with a menu, or a set for each?
        async Task Choose(string output, bool usb)
        {
            List<Game> list = Ticked().Where(g => g.CanMake).ToList();
            if (list.Count < 2) { await Make(output, usb); return; }
            long size = list.Sum(g => g.Size), cap = usb ? 0 : ((Media)_media.SelectedItem).Bytes;
            using (var d = new CollectionDialog(list, Text_(size) + " in total" +
                (cap > 0 ? ", about " + Math.Max(1, (size + cap - 1) / cap) + " x " + _media.SelectedItem : "")))
            {
                DialogResult r = d.ShowDialog(this);
                if (r == DialogResult.No) await Make(output, usb);
                else if (r == DialogResult.Yes) await MakeCollection(d.CollectionName, d.PictureFile(), d.IconFile(), output, usb);
            }
        }

        async Task MakeCollection(string name, byte[] banner, byte[] icon, string output, bool usb)
        {
            List<Game> list = Ticked().Where(g => g.CanMake).GroupBy(g => g.AppId).Select(x => x.First()).ToList();
            List<Game> no = list.Where(g => !g.HasFiles).ToList();
            List<Game> gog = list.Where(g => Stores.IsGog(g.AppId) || Stores.IsEa(g.AppId) || Stores.IsUbisoft(g.AppId)).ToList();
            if (gog.Count > 0) { Warn((Features.Ubisoft ? "GOG, EA and Ubisoft" : Features.Ea ? "GOG and EA" : "GOG") + " games can't go in a collection yet. Untick these and make them on their own discs:\n\n" + string.Join("\n", gog.Select(g => g.Name))); return; }
            if (no.Count > 0) { Warn("A collection needs the games installed. Untick these, or install them first:\n\n" + string.Join("\n", no.Select(g => g.Name))); return; }
            if (!Prepare(output, list)) return;
            string target = CollectionBuilder.TargetFolder(name, output, usb);
            bool overwrite = Directory.Exists(target);
            if (overwrite && !Ask("There is already one called \"" + name + "\" there. Replace it?")) return;

            var opt = new BuildOptions
            {
                Output = output, DiscBytes = usb ? 0 : ((Media)_media.SelectedItem).Bytes, ToFolder = usb, Verify = _verify.Checked, Saves = _saves.Checked ? PackSaves : (Func<Game, byte[]>)null, Overwrite = overwrite, Recovery = RecoveryPercent, Fill = Features.RecoveryAndFill && _fill.Checked,
                SetupExe = Application.ExecutablePath, Banner = banner, Icon = icon
            };
            SetupLook.FillMusic(opt, _set);
            Exception error = null;
            bool stopped = await Work(token =>
            {
                try { CollectionBuilder.Build(name, list, opt, id => Stores.IsEpic(id) ? Epic.Art(id, true) : Steam.FindArt(id), (what, p) => Progress(name + " - " + what, p), Log, token); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { error = ex; }
            });
            if (stopped) { _state.Text = "Cancelled."; return; }
            if (error != null) { _state.Text = "The collection failed (see the messages below)."; Log(name + ": FAILED - " + error.Message); return; }
            AddToCatalog(opt, usb ? "USB" : opt.DiscBytes == 0 ? "" : _media.SelectedItem.ToString());
            foreach (Game g in list) _checked.Remove(Key(g));
            FillGrid();
            _state.Text = "Finished. " + name + (usb ? " is copied. Eject the stick before you pull it out." : " is ready to burn.");
            if (!usb && opt.Result != null && opt.Result.Output != null) OfferBurn(opt.Result.Output);
        }

        bool Prepare(string output, List<Game> list)
        {
            SaveSettings();
            try
            {
                Directory.CreateDirectory(output);
                return RoomOn(Path.GetPathRoot(Path.GetFullPath(output)), list.Sum(g => g.Size));
            }
            catch (ArgumentException) { return true; }   // network path: free space can't be read
            catch (Exception ex) { Warn("Can't use that folder: " + ex.Message); return false; }
        }

        async Task Make(string output, bool usb)
        {
            List<Game> list = Ticked().Where(g => g.CanMake).ToList();
            if (list.Count == 0) { Warn("Tick at least one game first."); return; }
            if (!Prepare(output, list)) return;

            int exists = list.Count(g => Directory.Exists(DiscBuilder.TargetFolder(g, output, usb)));
            bool overwrite = false;
            if (exists > 0)
            {
                DialogResult r = MessageBox.Show(this, exists + (exists == 1 ? " game is" : " games are") +
                    " already there.\n\nYes = replace\nNo = skip",
                    Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) return;
                overwrite = r == DialogResult.Yes;
                if (!overwrite) list = list.Where(g => !Directory.Exists(DiscBuilder.TargetFolder(g, output, usb))).ToList();
                if (list.Count == 0) { _state.Text = "Nothing left to do."; return; }
            }

            long disc = ((Media)_media.SelectedItem).Bytes;
            string media = usb ? "USB" : disc == 0 ? "" : _media.SelectedItem.ToString();
            bool verify = _verify.Checked;
            int recovery = RecoveryPercent;
            bool fill = Features.RecoveryAndFill && _fill.Checked;
            Func<Game, byte[]> saves = _saves.Checked ? PackSaves : (Func<Game, byte[]>)null;
            string self = Application.ExecutablePath;
            int ok = 0, bad = 0;
            var made = new List<string>();
            bool stopped = await Work(token =>
            {
                for (int i = 0; i < list.Count; i++)
                {
                    Game g = list[i];
                    string head = "(" + (i + 1) + "/" + list.Count + ") " + g.Name + " - ";
                    try
                    {
                        var opt = new BuildOptions
                        {
                            Output = output, DiscBytes = usb ? 0 : disc, ToFolder = usb, Saves = saves, Verify = verify, Overwrite = overwrite, Recovery = recovery, Fill = fill,
                            SetupExe = self
                        };
                        if (Stores.IsEpic(g.AppId)) EpicPictures(g, opt);
                        else if (Stores.IsGog(g.AppId)) GogPictures(g, opt);
                        else if (Stores.IsEa(g.AppId)) EaPictures(g, opt);
                        else if (Stores.IsUbisoft(g.AppId)) EaPictures(g, opt);
                        else { opt.ArtFile = Steam.FindArt(g.AppId); opt.IconFile = Steam.FindIcon(g.AppId); if (opt.IconFile == null) SteamIcon(g, opt); }
                        try { SetupLook.Fill(opt, g, _set); } catch (Exception ex) { Log(g.Name + ": Setup's picture or music was left out. " + ex.Message); }
                        DiscBuilder.Build(g, opt, (what, p) => Progress(head + what, p), Log, token);
                        AddToCatalog(opt, media);
                        if (opt.Result != null && opt.Result.Output != null) lock (made) made.Add(opt.Result.Output);
                        ok++;
                        Ui(() =>
                        {
                            _checked.Remove(Key(g));
                            foreach (DataGridViewRow r in _grid.Rows) if (ReferenceEquals(r.Tag, g)) r.Cells[0].Value = false;
                            UpdateSummary();
                        });
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { bad++; Log(g.Name + ": FAILED - " + ex.Message); }
                }
            });
            _state.Text = (stopped ? "Cancelled. " : "Finished. ") + ok + (ok == 1 ? " game" : " games") + (usb ? " copied" : " ready to burn") +
                          (bad > 0 ? ", " + bad + " failed (see the messages below)" : "") + "." + (usb && ok > 0 ? " Eject the stick before you pull it out." : "");
            if (!usb && !stopped && made.Count == 1) OfferBurn(made[0]);
        }

        // Right after a set is made: burn it now?
        void OfferBurn(string folder)
        {
            string iso = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.iso").OrderBy(f => f).FirstOrDefault() : null;
            if (iso == null || !NewBurner().Available) return;
            if (Ask("The ISOs are ready. Burn them now?")) Burn(iso);
        }

        // The line under Disc type: what's in each burner, looked at every few seconds while no burn or erase window is open.
        async Task LookAtDiscs()
        {
            if (_discLooking || _discWindowOpen || !Visible || _cancel != null) return;     // not while making ISOs or checking a disc
            _discLooking = true;
            try
            {
                long want = _media.SelectedItem is Media m ? m.Bytes : 0;
                string mediaName = _media.SelectedItem == null ? "" : _media.SelectedItem.ToString();
                var lines = await Task.Run(() =>
                {
                    var list = new List<KeyValuePair<string, DiscStatus.Line>>();
                    if (!_discBurner.Available) return list;
                    if (_discDrives == null || DateTime.Now - _discDrivesAt > TimeSpan.FromMinutes(1))
                    {
                        try { _discDrives = _discBurner.Drives().Where(d => d.Root != "").ToList(); } catch (Exception) { _discDrives = new List<BurnDrive>(); }
                        _discDrivesAt = DateTime.Now;
                    }
                    foreach (BurnDrive d in _discDrives)
                    {
                        string letter = EraseUi.Letter(d);
                        if (letter != null && ArchivSector_OD.Burning.BurnEngine.IsBusy(letter)) continue;
                        DiscState st;
                        try { st = _discBurner.Disc(d); } catch (Exception) { continue; }
                        DiscStatus.Line l = DiscStatus.Describe(st);
                        if (st != null && st.Present && st.Blank && st.Free > 0 && want > 0 && st.Free < want - (want / 50))
                        {
                            l.Text += " It's smaller than the Disc type picked above (" + mediaName + ").";
                            l.Color = Theme.Warn;
                        }
                        list.Add(new KeyValuePair<string, DiscStatus.Line>(d.Root.TrimEnd('\\'), l));
                    }
                    return list;
                });
                if (_discWindowOpen) return;
                if (lines.Count == 0) { _discLine.Text = ""; return; }
                // drives with a disc in them get a line each; empty drives are only mentioned when no drive has a disc
                const string empty = "No disc in the drive.";
                var full = lines.Where(kv => kv.Value.Text != empty).ToList();
                var none = lines.Where(kv => kv.Value.Text == empty).Select(kv => kv.Key).ToList();
                _discLine.Text = full.Count > 0
                    ? string.Join("     ", full.Select(kv => kv.Key + "  " + kv.Value.Text))
                    : "No disc in " + (none.Count == 1 ? none[0] : string.Join(", ", none.Take(none.Count - 1)) + " or " + none.Last()) + ".";
                _discLine.ForeColor = lines.Any(kv => kv.Value.Color == Theme.Warn) ? Theme.Warn : lines.Any(kv => kv.Value.Color == Theme.Good) ? Theme.Good : Theme.Dim;
            }
            finally { _discLooking = false; }
        }

        // ShelfPress's own burner from 1.5 on; Windows' burning before that.
        static IBurner NewBurner() { return Features.OwnBurner ? (IBurner)new OwnBurner() : new WindowsBurner(); }

        void EraseDisc()
        {
            var burner = new OwnBurner();
            if (!burner.Available) { Warn("Windows' disc burning isn't available on this PC."); return; }
            _discWindowOpen = true;
            try { using (var f = new EraseForm(burner)) f.ShowDialog(this); }
            finally { _discWindowOpen = false; }
        }

        void Burn(string iso)
        {
            IBurner burner = NewBurner();
            if (!burner.Available) { Warn("Windows' disc burning isn't available on this PC."); return; }
            if (iso == null)
            {
                using (var d = new OpenFileDialog { Title = "Pick an ISO of the set to burn (the other discs are found by themselves)", Filter = "Disc images (*.iso)|*.iso" })
                {
                    string start = _out.Text.Trim();
                    if (Directory.Exists(start)) d.InitialDirectory = start;
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    iso = d.FileName;
                }
            }
            string name;
            List<BurnDisc> discs;
            try { discs = BurnSet.Find(iso, out name); }
            catch (Exception ex) { Warn("Can't read that ISO: " + ex.Message); return; }
            string missing = BurnSet.Missing(discs);
            if (missing != "" && !Ask(missing + "\n\nBurn the discs that are there anyway?")) return;
            Log("Burning " + name + " (" + discs.Count + (discs.Count == 1 ? " disc)" : " discs)"));
            using (var f = new BurnForm(burner, discs, name, (root, r) => Ui(() => { RememberCheck(root, r); Log(name + ": " + r.Name + (r.Problems.Count == 0 ? " burned and checked OK." : " has " + r.Problems.Count + " problems.")); })))
            {
                _discWindowOpen = true;
                try { f.ShowDialog(this); }
                finally { _discWindowOpen = false; }
            }
        }

        bool RoomOn(string root, long need)
        {
            long free = new DriveInfo(root).AvailableFreeSpace;
            return free >= need || Ask("This needs up to " + Text_(need) + " on " + root + " and it has " + Text_(free) + " free. Carry on anyway?");
        }

        // Not every Steam game has an icon file, so then the disc icon is cut from its cover, as for Epic games.
        void SteamIcon(Game g, BuildOptions opt)
        {
            try
            {
                string tall = Steam.FindWideArt(g.AppId, false);
                if (tall == null) { Log(g.Name + ": no icon or cover found, so the disc uses the ShelfPress icon."); return; }
                using (var b = Banner.Make("", new List<string> { tall }, 256, 256, false)) opt.Icon = Banner.ToIcon(b);
            }
            catch (Exception ex) { Log(g.Name + ": the disc icon could not be made. " + ex.Message); }
        }

        // Epic only keeps covers, so the Setup picture and the disc icon are cut from those.
        static void EpicPictures(Game g, BuildOptions opt)
        {
            string wide = Epic.Art(g.AppId, true), tall = Epic.Art(g.AppId, false);
            if (wide == null) return;
            using (var b = Banner.Make("", new List<string> { wide }, 920, 430, false)) opt.Art = Banner.ToJpeg(b, 920);
            using (var b = Banner.Make("", new List<string> { tall }, 256, 256, false)) opt.Icon = Banner.ToIcon(b);
        }

        // EA games keep no pictures of their own: the disc icon comes from the game's exe, and the Setup picture from art
        // that Find art online downloaded, when there is some.
        static void EaPictures(Game g, BuildOptions opt)
        {
            try
            {
                string dir = g.EaDir ?? g.UbisoftDir;
                // the game's own exe: at the top of its folder, or in bin\ (Watch_Dogs keeps it there)
                var exes = Directory.GetFiles(dir, "*.exe").ToList();
                if (exes.Count == 0 && Directory.Exists(Path.Combine(dir, "bin"))) exes.AddRange(Directory.GetFiles(Path.Combine(dir, "bin"), "*.exe"));
                string exe = exes.OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
                if (exe != null)
                    using (Icon ic = Icon.ExtractAssociatedIcon(exe))
                    using (Bitmap b = ic.ToBitmap())
                    using (var big = new Bitmap(b, 256, 256)) opt.Icon = Banner.ToIcon(big);
            }
            catch (Exception) { }
            string wide = ArtCache.Get(g.AppId, "hero");
            if (wide == null) return;
            try { using (var b = Banner.Make("", new List<string> { wide }, 920, 430, false)) opt.Art = Banner.ToJpeg(b, 920); } catch (Exception) { }
        }

        // GOG: the background from the game's webcache.zip for the Setup picture, and the game's own icon for the disc.
        static void GogPictures(Game g, BuildOptions opt)
        {
            string ico = Path.Combine(g.GogDir, "goggame-" + Gog.GogId(g.AppId) + ".ico");
            if (File.Exists(ico)) opt.IconFile = ico;
            string wide = Gog.Art(g.AppId, true) ?? ArtCache.Get(g.AppId, "hero");
            if (wide == null) return;
            try { using (var b = Banner.Make("", new List<string> { wide }, 920, 430, false)) opt.Art = Banner.ToJpeg(b, 920); } catch (Exception) { }
        }

        void ShowCatalog()
        {
            using (var f = new CatalogForm(_cat, PickSet, id => _games.Where(g => g.AppId == id && g.Installed).Select(g => g.BuildId).FirstOrDefault(), _out.Text.Trim()))
                f.ShowDialog(this);
            foreach (DataGridViewRow r in _grid.Rows) PaintRow(r);
        }

        void AddToCatalog(BuildOptions o, string media)
        {
            CatalogSet s = o.Result;
            if (s == null) return;
            s.Media = media;
            Ui(() =>
            {
                try { _cat.Add(s); }
                catch (Exception ex) { Log("The catalog could not be saved: " + ex.Message); }
                foreach (DataGridViewRow r in _grid.Rows) PaintRow(r);
            });
        }

        // A checked disc is remembered in the catalog, and added to it when it isn't there yet.
        void ChooseLook()
        {
            using (var d = new SetupLookDialog(_set.SetupPicture, _set.SetupMusic))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                _set.SetupPicture = d.Picture;
                _set.SetupMusic = d.MusicPath;
                SaveSettings();
                Log("Setup look: " + (d.Picture == "" ? "the game's own artwork" : Path.GetFileName(d.Picture)) + ", " + (d.MusicPath == "" ? "no music." : "music " + Path.GetFileName(d.MusicPath) + "."));
            }
        }

        void RememberCheck(string dir, CheckResult r)
        {
            try
            {
                int disc;
                CatalogSet s = CatalogSet.FromFolder(dir, out disc);
                if (s == null) return;
                if (_cat.Add(s)) Log(s.Name + " was added to the catalog.");
                _cat.Find(s.SetId).Checks[disc.ToString()] = DateTime.Now.ToString("yyyy-MM-dd") +
                    (r.Problems.Count == 0 ? " OK" : " " + r.Problems.Count + (r.Problems.Count == 1 ? " problem" : " problems"));
                _cat.Save();
                foreach (DataGridViewRow x in _grid.Rows) PaintRow(x);
            }
            catch (Exception ex) { Log("The check could not be written to the catalog: " + ex.Message); }
        }

        void OpenOutput()
        {
            string p = _out.Text.Trim();
            if (Directory.Exists(p)) OpenFolder(p); else Warn("Pick a folder to save the ISOs to first.");
        }

        // ------------------------------------------------------------ updates

        // A few seconds after start, unless the About window turned it off. Says nothing unless there is an update.
        async Task StartupUpdateCheck()
        {
            if (Settings.Load().NoUpdateCheck) return;
            await Task.Delay(4000);
            Updater.Result r = await Task.Run(() => Updater.Check());
            if (r.Status != Updater.Status.UpdateAvailable || IsDisposed) return;
            await Updater.OfferAndRun(r, this, () => _busy);
        }

        async Task CheckUpdates(Button b)
        {
            b.Enabled = false;
            string was = b.Text;
            b.Text = "Checking...";
            Updater.Result r = await Task.Run(() => Updater.Check());
            b.Text = was;
            b.Enabled = !_busy;
            if (r.Status == Updater.Status.UpdateAvailable) await Updater.OfferAndRun(r, this, () => _busy);
            else MessageBox.Show(this, r.Message, "Check for updates", MessageBoxButtons.OK, r.Status == Updater.Status.Failed ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        // ------------------------------------------------------------ plumbing

        // Runs work off the UI thread. Returns true if it was cancelled.
        async Task<bool> Work(Action<CancellationToken> job)
        {
            _cancel = new CancellationTokenSource();
            SetBusy(true);
            _stop.Enabled = true;
            try
            {
                CancellationToken token = _cancel.Token;
                await Task.Run(() => job(token));
                return false;
            }
            catch (OperationCanceledException) { Log("Cancelled."); return true; }
            finally
            {
                _stop.Enabled = false;
                _cancel.Dispose();
                _cancel = null;
                _bar.Value = 0;
                SetBusy(false);
            }
        }

        void SetBusy(bool on)
        {
            _busy = on;
            foreach (Control c in _lock) c.Enabled = !on;
        }

        void Progress(string text, int pct)
        {
            Ui(() => { _state.Text = text + " " + pct + "%"; _bar.Value = pct; });
        }

        void Ui(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        void Log(string s)
        {
            if (InvokeRequired) { Ui(() => Log(s)); return; }
            _log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + s + Environment.NewLine);
            // also kept in %AppData%\ShelfPress\ShelfPress.log, so a problem can be looked at (or sent) after closing
            try
            {
                string f = LogFile;
                if (File.Exists(f) && new FileInfo(f).Length > 2000000) { File.Delete(f + ".old"); File.Move(f, f + ".old"); }
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine);
            }
            catch (Exception) { }
        }

        static string LogFile { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShelfPress", "ShelfPress.log"); } }

        void Warn(string s) { MessageBox.Show(this, s, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
        bool Ask(string s) { return MessageBox.Show(this, s, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes; }

        string PickFolder(string title, string start, IWin32Window owner = null)
        {
            using (var d = new FolderBrowserDialog { Description = title })
            {
                if (Directory.Exists(start)) d.SelectedPath = start;
                return d.ShowDialog(owner ?? this) == DialogResult.OK ? d.SelectedPath : null;
            }
        }

        void OpenFolder(string p)
        {
            try { using (Process.Start(new ProcessStartInfo(p) { UseShellExecute = true })) { } }
            catch (Exception ex) { Log("Could not open the folder: " + ex.Message); }
        }

        void SaveSettings()
        {
            _set.OutputFolder = _out.Text.Trim();
            _set.Media = _media.SelectedIndex;
            _set.MediaName = ((Media)_media.SelectedItem).Name;
            _set.GamesFolder = _lib.Text.Trim();
            _set.EpicFolder = _epic.Text.Trim();
            _set.BackupFolder = _src.Text.Trim();
            _set.Verify = _verify.Checked;
            _set.IncludeSaves = _saves.Checked;
            _set.Recovery = RecoveryPercent;
            _set.FillDiscs = _fill.Checked;
            try { _set.Save(); } catch (Exception ex) { Log("Could not save settings: " + ex.Message); }
        }

        void OnClosingForm(object sender, FormClosingEventArgs e)
        {
            if (_cancel != null)
            {
                e.Cancel = true;
                if (Ask("A job is still running. Cancel it?") && _cancel != null) { _cancel.Cancel(); _stop.Enabled = false; }
                return;
            }
            SaveSettings();
        }
    }
}
