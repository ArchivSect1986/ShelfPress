using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace ShelfPress
{
    class CatalogForm : Form
    {
        class Row { public CatalogSet Set; public CatalogGame Game; }

        readonly Catalog _cat;
        readonly Func<IWin32Window, string> _pickSet;
        readonly Func<string, string> _installed;      // app ID -> installed version, or null
        readonly string _isoFolder;
        readonly DataGridView _grid = new DataGridView();
        readonly TextBox _search = new TextBox();
        readonly Label _count = Theme.Label("", Theme.Dim), _detail = Theme.Label("", Theme.Ink);

        public CatalogForm(Catalog cat, Func<IWin32Window, string> pickSet, Func<string, string> installed, string isoFolder)
        {
            _cat = cat;
            _pickSet = pickSet;
            _installed = installed;
            _isoFolder = isoFolder;
            Text = "Disc catalog";
            ClientSize = new Size(1000, 600);
            MinimumSize = new Size(760, 420);
            BackColor = Theme.Back;
            ForeColor = Theme.Ink;
            Font = new Font("Segoe UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = MinimizeBox = false;

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(14) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 0, 0, 10) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(Theme.Label("Search", Theme.Dim), 0, 0);
            _search.Dock = DockStyle.Fill;
            _search.BackColor = Theme.Field;
            _search.ForeColor = Theme.Ink;
            _search.BorderStyle = BorderStyle.FixedSingle;
            _search.Margin = new Padding(0, 2, 16, 2);
            _search.TextChanged += (s, e) => Fill();
            top.Controls.Add(_search, 1, 0);
            top.Controls.Add(_count, 2, 0);
            t.Controls.Add(top, 0, 0);

            Theme.Grid(_grid, Font);
            Column("Game", 26); Column("Store", 8); Column("Set", 22); Column("Disc", 8); Column("Size", 9); Column("Made", 11); Column("Kept in", 15); Column("Last check", 15); Column("Version", 15);
            _grid.SortCompare += (s, e) =>
            {
                if (e.Column.Name != "Size") return;
                e.SortResult = ((Row)_grid.Rows[e.RowIndex1].Tag).Game.Size.CompareTo(((Row)_grid.Rows[e.RowIndex2].Tag).Game.Size);
                e.Handled = true;
            };
            _grid.SelectionChanged += (s, e) => ShowDetail();
            _grid.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) Edit(); };
            t.Controls.Add(_grid, 0, 1);

            _detail.AutoSize = false;
            _detail.Dock = DockStyle.Fill;
            _detail.Height = Font.Height * 3 + 8;
            _detail.UseMnemonic = false;
            _detail.Margin = new Padding(0, 8, 0, 4);
            t.Controls.Add(_detail, 0, 2);

            var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            bar.Controls.Add(Theme.Button("Edit details...", true, (s, e) => Edit()));
            bar.Controls.Add(Theme.Button("Add a disc or stick...", false, (s, e) => AddDisc()));
            bar.Controls.Add(Theme.Button("Add ISOs from a folder...", false, (s, e) => AddIsos()));
            bar.Controls.Add(Theme.Button("Remove from catalog", false, (s, e) => RemoveSet()));
            bar.Controls.Add(Theme.Button("Export list...", false, (s, e) => Export()));
            bar.Controls.Add(Theme.Button("Close", false, (s, e) => Close()));
            t.Controls.Add(bar, 0, 3);
            Controls.Add(t);
            Fill();
        }

        void Column(string name, float weight) { _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = name, FillWeight = weight }); }

        Row Current { get { return _grid.SelectedRows.Count == 0 ? null : (Row)_grid.SelectedRows[0].Tag; } }

        void Fill()
        {
            string[] words = _search.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Row was = Current;
            _grid.Rows.Clear();
            foreach (Row r in _cat.Sets.SelectMany(s => s.Games.Select(g => new Row { Set = s, Game = g })).OrderBy(r => r.Game.Name, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(r => r.Set.Made))
            {
                CatalogSet s = r.Set;
                string all = string.Join(" ", r.Game.Name, s.Name, s.KeptIn, s.Notes, s.Media, s.Made, Stores.Name(r.Game.AppId));
                if (words.Any(w => all.IndexOf(w, StringComparison.CurrentCultureIgnoreCase) < 0)) continue;
                string now = _installed(r.Game.AppId), version = string.IsNullOrEmpty(r.Game.Version) ? "Unknown" : now == null ? "" : now == r.Game.Version ? "Same as installed" : "Different";
                string check = s.CheckFor(r.Game.Discs);
                int i = _grid.Rows.Add(r.Game.Name, Stores.Name(r.Game.AppId), s.Name, ShelfPress.Text.Discs(r.Game.Discs) + (s.Total > 1 ? " of " + s.Total : ""),
                    ShelfPress.Text.Size(r.Game.Size), s.Made, s.KeptIn, check, version);
                DataGridViewRow row = _grid.Rows[i];
                row.Tag = r;
                Color c = check.StartsWith("Problem") ? Theme.Warn : check.StartsWith("OK") ? Theme.Good : Theme.Dim;
                row.Cells["Last check"].Style.ForeColor = row.Cells["Last check"].Style.SelectionForeColor = c;
                if (version == "Different") row.Cells["Version"].Style.ForeColor = row.Cells["Version"].Style.SelectionForeColor = Theme.Warn;
                if (was != null && was.Set == s && was.Game == r.Game) { _grid.ClearSelection(); row.Selected = true; }
            }
            int discs = _cat.Sets.Sum(s => s.Total);
            _count.Text = _cat.Sets.Count + (_cat.Sets.Count == 1 ? " set, " : " sets, ") + discs + (discs == 1 ? " disc" : " discs");
            ShowDetail();
        }

        void ShowDetail()
        {
            Row r = Current;
            if (r == null)
            {
                _detail.Text = _cat.Sets.Count == 0 ? "Nothing here yet. New sets are added by themselves. Use the Add buttons for the ones you already have." : "";
                return;
            }
            CatalogSet s = r.Set;
            _detail.Text = s.Name + ": " + s.Games.Count + (s.Games.Count == 1 ? " game" : " games") + " on " + s.Total + (s.Total == 1 ? " disc" : " discs") +
                (string.IsNullOrEmpty(s.Media) ? "" : " (" + s.Media + ")") + (string.IsNullOrEmpty(r.Game.Version) ? "" : ".  " + r.Game.Name + " is version " + r.Game.Version) +
                (s.Checks.Count == 0 ? "" : "\nChecks: " + string.Join(",  ", s.Checks.OrderBy(c => c.Key.PadLeft(3)).Select(c => "disc " + c.Key + " " + c.Value))) +
                (string.IsNullOrEmpty(s.Notes) ? "" : "\nNotes: " + s.Notes);
        }

        bool Store()
        {
            try { _cat.Save(); return true; }
            catch (Exception ex) { Warn("The catalog could not be saved: " + ex.Message); return false; }
        }

        void Edit()
        {
            Row r = Current;
            if (r == null) { Warn("Click a game in the list first."); return; }
            CatalogSet s = r.Set;
            using (Form f = Theme.Dialog(s.Name, 460, 290))
            {
                var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18) };
                Func<string, string, TextBox> field = (label, value) =>
                {
                    t.Controls.Add(Theme.Label(label, Theme.Dim));
                    var b = new TextBox { Text = value, Width = 420, BackColor = Theme.Field, ForeColor = Theme.Ink, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 0, 0, 8) };
                    t.Controls.Add(b);
                    return b;
                };
                TextBox kept = field("Kept in (like \"Binder 2, page 4\")", s.KeptIn), media = field("Disc type", s.Media), notes = field("Notes", s.Notes);
                var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
                Button ok = Theme.Button("Save", true, (a, e) => f.DialogResult = DialogResult.OK);
                Button no = Theme.Button("Cancel", false, (a, e) => f.DialogResult = DialogResult.Cancel);
                bar.Controls.Add(ok);
                bar.Controls.Add(no);
                t.Controls.Add(bar);
                f.Controls.Add(t);
                f.AcceptButton = ok;
                f.CancelButton = no;
                if (f.ShowDialog(this) != DialogResult.OK) return;
                s.KeptIn = kept.Text.Trim();
                s.Media = media.Text.Trim();
                s.Notes = notes.Text.Trim();
                Store();
                Fill();
            }
        }

        void AddDisc()
        {
            string dir = _pickSet(this);
            if (dir == null) return;
            try
            {
                int disc;
                CatalogSet s = CatalogSet.FromFolder(dir, out disc);
                if (s == null) { Warn("There is no set in " + dir); return; }
                bool isNew = _cat.Add(s);
                _search.Text = "";
                Fill();
                Warn(isNew ? s.Name + " is in the catalog now." : s.Name + " was in the catalog already.");
            }
            catch (Exception ex) { Warn("That disc could not be read: " + ex.Message); }
        }

        void AddIsos()
        {
            string root;
            using (var d = new FolderBrowserDialog { Description = "Which folder are the ISOs in? Folders inside it are searched too." })
            {
                if (Directory.Exists(_isoFolder)) d.SelectedPath = _isoFolder;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                root = d.SelectedPath;
            }
            int added = 0, known = 0, other = 0;
            Cursor = Cursors.WaitCursor;
            try
            {
                foreach (string iso in Steam.EnumerateFiles(root, 4).Where(f => f.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f).ToList())
                {
                    CatalogSet s = null;
                    try { s = CatalogSet.FromIso(iso); } catch (Exception) { }
                    if (s == null) { other++; continue; }
                    s.Output = Path.GetDirectoryName(iso);
                    if (_cat.Find(s.SetId) != null) { _cat.Add(s); known++; } else { _cat.Add(s); added++; }
                }
            }
            catch (Exception ex) { Warn("The catalog could not be saved: " + ex.Message); }
            finally { Cursor = Cursors.Default; }
            _search.Text = "";
            Fill();
            Warn(added + (added == 1 ? " set" : " sets") + " added." + (known > 0 ? "\n" + known + " ISOs belong to sets that are in the catalog." : "") +
                 (other > 0 ? "\n" + other + " other ISOs were skipped, because ShelfPress didn't make them." : ""));
        }

        void RemoveSet()
        {
            Row r = Current;
            if (r == null) { Warn("Click a game in the list first."); return; }
            if (MessageBox.Show(this, "Remove " + r.Set.Name + " and its " + r.Set.Games.Count + (r.Set.Games.Count == 1 ? " game" : " games") +
                " from the catalog?\n\nThe discs and ISOs themselves are not touched.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            _cat.Sets.Remove(r.Set);
            Store();
            Fill();
        }

        void Export()
        {
            using (var d = new SaveFileDialog { Filter = "Spreadsheet list (*.csv)|*.csv", FileName = "ShelfPress catalog " + DateTime.Now.ToString("yyyy-MM-dd") + ".csv" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllText(d.FileName, _cat.ToCsv(), new UTF8Encoding(true)); }
                catch (Exception ex) { Warn("The list could not be saved: " + ex.Message); }
            }
        }

        void Warn(string s) { MessageBox.Show(this, s, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
    }
}
