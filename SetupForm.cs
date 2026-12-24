using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ShelfPress
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // The same program is the disc maker and, when it sits on a game disc, the installer.
            string here = AppDomain.CurrentDomain.BaseDirectory;
            try
            {
                if (args.Length == 2 && args[0] == "--gog-register")
                {
                    // Setup asked Windows to run this part as administrator: it writes a GOG game's registry values
                    try { Gog.WriteRegistry(args[1]); Environment.Exit(0); }
                    catch (Exception) { Environment.Exit(1); }
                }
                if (args.Length == 2 && args[0] == "--ubisoft-register")
                {
                    // the same for a Ubisoft game: Ubisoft Connect's InstallDir and the Installed apps entry
                    try { Ubisoft.WriteRegistry(args[1]); Environment.Exit(0); }
                    catch (Exception) { Environment.Exit(1); }
                }
                if (args.Length == 3 && args[0] == "--setup") RunSetup(args[1], args[2]);
                else if (File.Exists(Path.Combine(here, "Data", "disc.json"))) StartFromDisc(here);
                else Application.Run(new MainForm());
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "ShelfPress", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        static void RunSetup(string data, string disc)
        {
            DiscInfo info = DiscInfo.Parse(File.ReadAllText(Path.Combine(data, "disc.json"), Encoding.UTF8));
            disc = disc.TrimEnd('\\') + Path.DirectorySeparatorChar;     // "E:" alone would mean the current folder on E
            Application.Run(info.Games != null ? (Form)new CollectionForm(data, disc, info) : new SetupForm(data, disc, info));
        }

        // Setup runs from the temp folder, otherwise Disc 1 could not be taken out for Disc 2.
        static void StartFromDisc(string disc)
        {
            string temp = Path.GetTempPath();
            foreach (string old in Directory.GetDirectories(temp, "ShelfPress_Setup_*"))
            {
                try { File.Delete(Path.Combine(old, "Setup.exe")); Directory.Delete(old, true); }
                catch (Exception) { }       // still running
            }
            string dir = Path.Combine(temp, "ShelfPress_Setup_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var files = new List<string> { Path.Combine(disc, "Setup.exe"), Path.Combine(disc, "Setup.exe.config"), Path.Combine(disc, "game.ico") };
            string data = Path.Combine(disc, "Data");
            // everything Setup needs from Data: all of it except the game data itself (the .tar parts) and its recovery
            // data, which Setup reads from the discs. Listing every kind of file here by hand is how GOG's and EA's
            // records were once left behind, so nothing is listed.
            files.AddRange(Directory.GetFiles(data).Where(f => !IsGameData(Path.GetFileName(f))));
            foreach (string f in files)
                if (File.Exists(f)) File.WriteAllBytes(Path.Combine(dir, Path.GetFileName(f)), File.ReadAllBytes(f));
            using (Process.Start(new ProcessStartInfo(Path.Combine(dir, "Setup.exe"),
                "--setup " + "\"" + dir + "\" \"" + disc.TrimEnd('\\') + "\"") { UseShellExecute = false, WorkingDirectory = dir })) { }
        }

        // "1234.tar.001", "e0123456789.tar.002", "1234.tar.001.rec": the game's own data and its repair blocks.
        public static bool IsGameData(string name)
        {
            if (name.EndsWith(".rec", StringComparison.OrdinalIgnoreCase)) return true;
            int at = name.LastIndexOf(".tar.", StringComparison.OrdinalIgnoreCase);
            return at > 0 && name.Substring(at + 5).Length == 3 && name.Substring(at + 5).All(char.IsDigit);
        }
    }

    // What both kinds of Setup need while a set of discs is being installed.
    static class DiscSet
    {
        public static long Free(string path)
        {
            try { return new DriveInfo(Path.GetPathRoot(path)).AvailableFreeSpace; }
            catch (Exception) { return -1; }
        }

        // Looks where Setup was started from and in every optical drive, so a second drive or mounted ISOs work too.
        public static KeyValuePair<string, DiscInfo> Wait(DiscInfo set, string start, int number, CancellationToken cancel, Action ask)
        {
            bool asked = false;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                foreach (string root in Roots(start))
                {
                    try
                    {
                        DiscInfo d = DiscInfo.Load(root);
                        if (d != null && d.SetId == set.SetId && d.Number == number) return new KeyValuePair<string, DiscInfo>(root, d);
                    }
                    catch (Exception) { }     // empty drive, or the disc is still spinning up
                }
                if (!asked) { asked = true; ask(); }
                cancel.WaitHandle.WaitOne(1000);
            }
        }

        static IEnumerable<string> Roots(string start)
        {
            yield return start;
            foreach (DriveInfo d in DriveInfo.GetDrives())
                if (d.DriveType == DriveType.CDRom && d.Name != start) yield return d.Name;
        }

        // Epic and the EA app have no command to close them, and closing their window only hides them, so this asks.
        // "Close ... for me" ends the app like End task in Task Manager, only when the person presses it.
        public static void CloseEpic(Form owner, CancellationToken token)
        {
            CloseApp(owner, token, "The Epic Games Launcher", "Epic", "Anything Epic is downloading right now stops.", Epic.IsRunning, Epic.Stop);
        }

        public static void CloseEa(Form owner, CancellationToken token)
        {
            CloseApp(owner, token, "The EA app", "the EA app", "Anything the EA app is downloading right now stops.", Ea.IsRunning, Ea.Stop);
        }

        public static void CloseUbisoft(Form owner, CancellationToken token)
        {
            CloseApp(owner, token, "Ubisoft Connect", "Ubisoft Connect", "Anything Ubisoft Connect is downloading right now stops.", Ubisoft.IsRunning, Ubisoft.Stop);
        }

        static void CloseApp(Form owner, CancellationToken token, string app, string shortName, string warning, Func<bool> running, Action<CancellationToken> stop)
        {
            while (running())
            {
                token.ThrowIfCancellationRequested();
                DialogResult r = (DialogResult)owner.Invoke(new Func<DialogResult>(() => AskClose(owner, app, shortName, warning)));
                if (r == DialogResult.Cancel) throw new OperationCanceledException();
                if (r == DialogResult.Yes) stop(token);
                token.WaitHandle.WaitOne(1500);
            }
        }

        static DialogResult AskClose(Form owner, string app, string shortName, string warning)
        {
            using (Form f = Theme.Dialog(owner.Text, 470, 200))
            {
                var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18) };
                var l = Theme.Label(app + " has to be closed for the last step.\n\nRight-click its icon by the clock, choose Exit, then press Retry. " +
                    "Or press Close " + shortName + " for me: Setup ends it like End task in Task Manager. " + warning, Theme.Ink);
                l.MaximumSize = new Size(430, 0);
                t.Controls.Add(l);
                var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 14, 0, 0) };
                Button retry = Theme.Button("Retry", true, (s, e) => f.DialogResult = DialogResult.Retry);
                bar.Controls.Add(retry);
                bar.Controls.Add(Theme.Button("Close " + shortName + " for me", false, (s, e) => f.DialogResult = DialogResult.Yes));
                bar.Controls.Add(Theme.Button("Cancel", false, (s, e) => f.DialogResult = DialogResult.Cancel));
                t.Controls.Add(bar);
                f.Controls.Add(t);
                f.AcceptButton = retry;
                f.StartPosition = FormStartPosition.CenterParent;
                DialogResult r = f.ShowDialog(owner);
                return r == DialogResult.Yes || r == DialogResult.Retry ? r : DialogResult.Cancel;
            }
        }

        public static string SavesFile(string data, string appId)
        {
            string f = Path.Combine(data, "saves_" + appId + ".zip");
            return File.Exists(f) ? f : null;
        }

        // Puts saves back. Steam has to be closed. Returns a line to show, or null when there was nothing to do.
        public static string RestoreSaves(Form owner, string data, string appId, string name)
        {
            string zip = SavesFile(data, appId);
            if (zip == null) return null;
            try
            {
                bool done = Saves.Restore(zip, name, () => (bool)owner.Invoke(new Func<bool>(() => MessageBox.Show(owner,
                    "This PC already has different saves for " + name + ".\n\nReplace them with the ones from this set (" + Saves.Describe(zip) + ")?\n\n" +
                    "The saves on this PC would be kept as a zip in Documents\\ShelfPress\\Old saves.", owner.Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)));
                return name + (done ? ": saves restored." : ": the saves on this PC were kept.");
            }
            catch (Exception ex) { return name + ": the saves could not be restored. " + ex.Message; }
        }

        public static CheckBox SavesBox(string text)
        {
            return new CheckBox { Text = text, Checked = true, AutoSize = true, ForeColor = Theme.Ink, Margin = new Padding(0, 6, 0, 2) };
        }

        public static void CloseSteam(Form owner, CancellationToken token)
        {
            while (!Steam.Close(token))
            {
                bool retry = (bool)owner.Invoke(new Func<bool>(() => MessageBox.Show(owner,
                    "Steam is still open. Close it from its icon by the clock, then press Retry.", owner.Text,
                    MessageBoxButtons.RetryCancel, MessageBoxIcon.Information) == DialogResult.Retry));
                if (!retry) throw new OperationCanceledException();
            }
        }
    }

    class SetupForm : Form
    {
        enum Step { Start, NoSteam, Waiting, Done }

        readonly string _data, _disc;
        readonly DiscInfo _info;
        readonly bool _cd;       // false when started from a USB stick or a folder
        readonly bool _epic, _gog, _ea, _ubi;
        string _eaPlace;     // the EA Games folder an EA game was put in, for the EA app's last step
        string _gogDir;      // where a GOG game was put, for Play
        readonly bool _multi, _files, _pick;     // _files: the discs hold the game itself, not a Steam backup
        readonly List<string> _places = new List<string>();      // what the drop-down offers: Steam libraries, or drives
        readonly ComboBox _drive = new ComboBox();
        readonly Label _state = Theme.Label("", Theme.Ink);
        readonly BlueBar _bar = new BlueBar();
        readonly Button _go, _close;
        readonly System.Windows.Forms.Timer _watch = new System.Windows.Forms.Timer { Interval = 3000 };
        CancellationTokenSource _cancel;
        Step _step;
        CheckBox _saves;     // null when the set has no saves
        Button _saveButton;
        string _folder;      // where the files of a multi-disc set were gathered

        public SetupForm(string data, string disc, DiscInfo info)
        {
            _data = data;
            _disc = disc;
            _info = info;
            _multi = _info.Total > 1;
            _files = _info.InstallDir != null;
            _epic = Stores.IsEpic(_info.AppId);
            _gog = Stores.IsGog(_info.AppId);
            _ea = Stores.IsEa(_info.AppId);
            _ubi = Stores.IsUbisoft(_info.AppId);
            _pick = _files || _multi;
            try { _cd = new DriveInfo(Path.GetPathRoot(_disc)).DriveType == DriveType.CDRom; } catch (Exception) { _cd = true; }

            Text = "Install " + _info.Name;
            Font = new Font("Segoe UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Theme.Back;
            ForeColor = Theme.Ink;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            Image hero = Banner.Load(Path.Combine(_data, "hero.jpg"));
            Image art = hero == null ? LoadArt() : null;
            string zip = DiscSet.SavesFile(_data, _info.AppId);
            ClientSize = new Size(hero == null ? 500 : 620, 190 + (zip == null ? 0 : 28) + (art == null ? 0 : 227) + (hero == null ? 0 : 250) + (_pick ? 78 : 0));
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(20, hero == null ? 20 : 4, 20, 20) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            if (hero != null)
            {
                Controls.Add(new HeroPanel(hero, Banner.Load(Path.Combine(_data, "logo.png"))) { Dock = DockStyle.Top, Height = 250 });
                string tune = SetupLook.MusicFile(_data);
                if (tune != null)
                {
                    Shown += (s, e) => _music.Play(tune);
                    FormClosed += (s, e) => _music.Dispose();
                }
            }
            if (art != null)
                t.Controls.Add(new PictureBox { Image = art, SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Top, Height = 215, Margin = new Padding(0, 0, 0, 12) });
            Label title = Theme.Label(_info.Name, Color.White);
            title.Font = new Font("Segoe UI Semibold", 15F);
            title.AutoSize = false;
            title.AutoEllipsis = true;
            title.UseMnemonic = false;
            title.Dock = DockStyle.Top;
            title.Height = title.Font.Height + 4;
            title.Margin = new Padding(0);
            t.Controls.Add(title);
            t.Controls.Add(Theme.Label(Size_(_info.Size) + (_multi ? " on " + _info.Total + " discs" : _cd ? " on this disc" : ""), Theme.Dim));

            if (_pick)
            {
                t.Controls.Add(Theme.Label(_epic || _gog || _ea || _ubi ? "Install to this folder" : _files ? "Install to this Steam library" : "Copy the discs to this drive first (removed again after the install)", Theme.Dim));
                _drive.DropDownStyle = ComboBoxStyle.DropDownList;
                _drive.FlatStyle = FlatStyle.Flat;
                _drive.BackColor = Theme.Field;
                _drive.ForeColor = Theme.Ink;
                _drive.Dock = DockStyle.Top;
                _drive.Margin = new Padding(0, 0, 0, 6);
                if (_epic) _places.AddRange(Epic.Places());
                else if (_ubi) _places.AddRange(Ubisoft.Places(File.ReadAllBytes(Path.Combine(_data, Stores.RecordName(_info.AppId))), _info.AppId));
                else if (_ea) _places.AddRange(Ea.Places(File.ReadAllBytes(Path.Combine(_data, Stores.RecordName(_info.AppId))), _info.AppId));
                else if (_gog) _places.AddRange(Gog.Places(File.ReadAllBytes(Path.Combine(_data, Stores.RecordName(_info.AppId))), _info.AppId));
                else if (_files) _places.AddRange(Steam.FindLibraries(new string[0], x => { }));
                else foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    try { if (d.DriveType == DriveType.Fixed && d.IsReady) _places.Add(d.Name); }
                    catch (Exception) { }
                }
                if (!_epic && !_gog && !_ea && !_ubi) _places.Sort((a, b) => DiscSet.Free(b).CompareTo(DiscSet.Free(a)));
                foreach (string f in _places) _drive.Items.Add((_files && !_epic && !_gog && !_ea && !_ubi ? Path.GetDirectoryName(f) : f) + "   " + Size_(Math.Max(0, DiscSet.Free(f))) + " free");
                if (_places.Count > 0) _drive.SelectedIndex = 0;
                t.Controls.Add(_drive);
                _bar.Dock = DockStyle.Top;
                _bar.Margin = new Padding(0, 4, 0, 4);
                t.Controls.Add(_bar);
            }
            if (zip != null)
            {
                string what;
                try { what = Saves.Describe(zip); } catch (Exception) { what = "can't be read"; }
                _saves = DiscSet.SavesBox("Restore save games (" + what + ")");
                t.Controls.Add(_saves);
            }
            _state.AutoSize = false;
            _state.Dock = DockStyle.Top;
            _state.Height = Font.Height * 3 + 6;
            _state.UseMnemonic = false;
            t.Controls.Add(_state);
            var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            _go = Theme.Button("Install", true, async (s, e) => await Go());
            _close = Theme.Button("Cancel", false, (s, e) => Close());
            _saveButton = Theme.Button("Restore saves", false, async (s, e) => await OnlySaves());
            _saveButton.Visible = false;
            buttons.Controls.Add(_go);
            buttons.Controls.Add(_saveButton);
            buttons.Controls.Add(_close);
            if (SetupLook.MusicFile(_data) != null) buttons.Controls.Add(MuteButton(_music));
            t.Controls.Add(buttons);
            Controls.Add(t);
            t.BringToFront();

            _watch.Tick += (s, e) => CheckInstalled();
            Shown += (s, e) => Begin();
            FormClosing += OnClosingForm;
        }

        static string Size_(long n) { return ShelfPress.Text.Size(n); }

        readonly Music _music = new Music();

        public static Button MuteButton(Music m)
        {
            Button b = null;
            b = Theme.Button("Music off", false, (s, e) => { m.Mute(!m.Muted); b.Text = m.Muted ? "Music on" : "Music off"; });
            b.Margin = new Padding(24, b.Margin.Top, 0, b.Margin.Bottom);
            return b;
        }

        Image LoadArt()
        {
            try
            {
                string f = Path.Combine(_data, "header.jpg");
                if (!File.Exists(f)) return null;
                using (Image i = Image.FromFile(f)) return new Bitmap(i);      // a copy, so the file isn't kept open
            }
            catch (Exception) { return null; }
        }

        void Begin()
        {
            if (_epic && !Epic.Found)
            {
                _step = Step.NoSteam;
                _state.Text = "The new Epic Games Launcher isn't set up on this PC. Install it and sign in, then run Setup again.";
                _go.Text = "Get Epic";
                return;
            }
            if (!_epic && !_gog && !_ea && !_ubi && Steam.InstallPath() == null)
            {
                _step = Step.NoSteam;
                _state.Text = "Steam isn't installed on this PC. Install it and sign in, then run Setup again.";
                _go.Text = "Get Steam";
                return;
            }
            if (IsInstalled())
            {
                Finish("This game is already installed in " + Stores.Name(_info.AppId) + ".");
                // reinstalling isn't needed, but the saves may still be wanted
                if (_saves != null) { _saves.Visible = false; _saveButton.Visible = true; }
                return;
            }
            if (_ubi) _state.Text = Ubisoft.AppExe() == null ? "You'll need Ubisoft Connect and the account that owns the game to play it." : "Setup closes Ubisoft Connect for the last step and tells it where the game is.";
            else if (_ea) _state.Text = Ea.AppExe() == null ? "You'll need the EA app and the account that owns the game to finish." : "Setup closes the EA app for the last step. Afterwards, Open the EA app and Setup tells you what to press.";
            else if (_gog) _state.Text = "GOG games have no DRM, so this needs no launcher or internet. Windows asks once to add the game to the registry for GOG Galaxy.";
            else if (_epic) _state.Text = "The Epic launcher has to be closed for the last step. Setup tells you when.";
            else _state.Text = Steam.IsRunning()
                ? "Steam has to restart to install the game. Quit any Steam game you have open first."
                : _files ? "Steam will open when the game is installed." : "Steam will open and ask where to install the game.";
        }

        bool IsInstalled()
        {
            if (_epic) return Epic.IsInstalled(_info.AppId);
            if (_gog) return Gog.IsInstalled(_info.AppId);
            if (_ea) return Ea.IsInstalled(_info.AppId);
            if (_ubi) return Ubisoft.IsInstalled(_info.AppId);
            foreach (string lib in Steam.FindLibraries(new string[0], s => { }))
            {
                try
                {
                    string f = Path.Combine(lib, "appmanifest_" + _info.AppId + ".acf");
                    if (File.Exists(f) && Steam.ReadManifest(f).StateFlags == 4) return true;
                }
                catch (Exception) { }     // Steam is writing it right now
            }
            return false;
        }

        void Finish(string text)
        {
            _watch.Stop();
            _step = Step.Done;
            _bar.Value = 100;
            _drive.Enabled = false;
            _state.Text = text;
            _go.Text = "Play";
            _go.Enabled = true;
            _close.Text = "Close";
        }

        void CheckInstalled()
        {
            if (!IsInstalled()) return;
            if (_folder != null) { DiscBuilder.TryDelete(_folder); _folder = null; }
            Finish(_cd ? "The game is installed. You can take the disc out." : "The game is installed.");
        }

        async Task OnlySaves()
        {
            bool steam = _gog || _ea || _ubi ? false : _epic ? Epic.IsRunning() : Steam.IsRunning();
            if (steam && !_epic && !Ask("Steam has to restart to restore the saves. Quit any Steam game first.\n\nCarry on?")) return;
            _go.Enabled = _saveButton.Enabled = false;
            _cancel = new CancellationTokenSource();
            CancellationToken token = _cancel.Token;
            string result = null;
            try
            {
                await Task.Run(() =>
                {
                    if (_epic) DiscSet.CloseEpic(this, token); else if (!_gog && !_ea && !_ubi) DiscSet.CloseSteam(this, token);
                    result = DiscSet.RestoreSaves(this, _data, _info.AppId, _info.Name);
                    if (steam && _epic) Epic.Start();
                    else if (steam) Steam.Start("steam://nav/games/details/" + _info.AppId);
                });
            }
            catch (OperationCanceledException) { result = "Cancelled."; }
            catch (Exception ex) { result = ex.Message; }
            _cancel.Dispose();
            _cancel = null;
            _go.Enabled = _saveButton.Enabled = true;
            _state.Text = result;
        }

        async Task Go()
        {
            try
            {
                if (_step == Step.NoSteam)
                {
                    using (Process.Start(new ProcessStartInfo(_epic ? "https://store.epicgames.com/download" : "https://store.steampowered.com/about/") { UseShellExecute = true })) { }
                    return;
                }
                if (_step == Step.Done && _ea) { Ea.OpenApp(); Close(); return; }
                if (_step == Step.Done && _ubi) { Ubisoft.OpenApp(); Close(); return; }
                if (_step == Step.Done && _gog)
                {
                    if (_gogDir != null) Gog.PlayAt(_gogDir, _info.AppId); else Gog.Play(_info.AppId);
                    Close(); return;
                }
                if (_step == Step.Done && _epic) { Epic.Play(File.ReadAllBytes(Path.Combine(_data, Stores.RecordName(_info.AppId))), _info.AppId); Close(); return; }
                if (_step == Step.Done) { Steam.Start("steam://rungameid/" + _info.AppId); Close(); return; }
            }
            catch (Exception ex) { Warn(ex.Message); return; }

            bool gather = !_files && _multi && _folder == null;
            string folder = _multi ? _folder : _disc;
            if (_files || gather)
            {
                if (_places.Count == 0) { Warn(_epic ? "No folder to install to was found." : _files ? "No Steam library was found. Start Steam once, then try again." : "No hard drive was found."); return; }
                string place = _places[_drive.SelectedIndex];
                long free = DiscSet.Free(place);
                if (free >= 0 && free < _info.Size) { Warn("There isn't enough room there. This needs " + Size_(_info.Size) + (_files ? "." : " to copy the discs, plus room for the game itself.")); return; }
                folder = _files ? place : Path.Combine(place, "ShelfPress_" + _info.AppId);
            }

            _go.Enabled = _drive.Enabled = false;
            _cancel = new CancellationTokenSource();
            CancellationToken token = _cancel.Token;
            string error = null;
            bool ok = false, copied = false, saves = _saves != null && _saves.Checked;
            string saved = null, note = null;
            int repaired = 0;
            try
            {
                await Task.Run(() =>
                {
                    if (_files)
                    {
                        using (var ins = new GameInstaller(_info, _data, folder))
                        {
                            ins.Status = msg => Ui(() => _state.Text = msg);
                            ins.Copy(n => DiscSet.Wait(_info, _disc, n, token, () => Ui(() => AskForDisc(n))), p => Ui(() => { _bar.Value = p; _state.Text = "Installing the game... " + p + "%"; }), token);
                            CloseSteam(token);
                            repaired = ins.Repaired;
                            ins.Commit();
                            note = ins.Note;
                            if (_gog) _gogDir = ins.GameDir;
                            if (_ea) _eaPlace = Path.GetDirectoryName(ins.GameDir);
                            if (_ubi) _eaPlace = ins.GameDir;
                        }
                        if (saves) saved = DiscSet.RestoreSaves(this, _data, _info.AppId, _info.Name);
                        if (_gog) return;
                        if (_ea || _ubi) return;            // the EA app is opened by the Open the EA app button, once the person is ready
                        if (_epic) Epic.Start(); else Steam.Start("steam://nav/games/details/" + _info.AppId);
                        return;
                    }
                    if (gather)
                    {
                        Gatherer.Run(_info, folder, n => DiscSet.Wait(_info, _disc, n, token, () => Ui(() => AskForDisc(n))),
                            p => Ui(() => { _bar.Value = p; _state.Text = "Copying the discs... " + p + "%"; }), token);
                        copied = true;
                    }
                    CloseSteam(token);
                    if (saves) saved = DiscSet.RestoreSaves(this, _data, _info.AppId, _info.Name);
                    Steam.Start(Steam.InstallArgs(folder));
                });
                ok = true;
            }
            catch (OperationCanceledException) { }
            catch (UnauthorizedAccessException) { error = "Windows doesn't allow writing to " + folder; }
            catch (Exception ex) { error = ex.Message; }
            _cancel.Dispose();
            _cancel = null;

            if (copied) _folder = folder;                        // keep it, so a retry doesn't need the discs again
            else if (gather) DiscBuilder.TryDelete(folder);
            _go.Enabled = true;
            _drive.Enabled = _folder == null;
            if (ok && _saves != null) _saves.Enabled = _saves.Checked = false;      // done, so a retry doesn't ask again
            if (ok && repaired > 0)
                saved = (saved == null ? "" : saved + "\n") + "Setup repaired " + repaired + " MB of damaged spots on the disc using its recovery data. Making a fresh copy of that disc is a good idea.";
            if (ok && _ea)
            {
                // the files are back; the EA app takes them over when Download is pressed on the game
                string title = _info.Name;
                try { title = Ea.Title(File.ReadAllBytes(Path.Combine(_data, Stores.RecordName(_info.AppId))), _info.AppId); } catch (Exception) { }
                Finish(Ea.FinishSteps(title, _eaPlace) + (saved == null ? "" : "\n\n" + saved));
                _go.Text = Ea.AppExe() == null ? "Close" : "Open the EA app";
                return;
            }
            if (ok && _ubi)
            {
                string title = _info.Name;
                try { title = Ubisoft.Title(File.ReadAllBytes(Path.Combine(_data, Stores.RecordName(_info.AppId))), _info.AppId); } catch (Exception) { }
                Finish(Ubisoft.FinishSteps(title, _eaPlace) + (saved == null ? "" : "\n\n" + saved));
                _go.Text = Ubisoft.AppExe() == null ? "Close" : "Open Ubisoft Connect";
                if (note != null) Warn(note);
                return;
            }
            if (ok && note != null && _gog)
            {
                // the game itself is installed and plays; only Galaxy's listing or the shortcuts are missing
                Finish("The game is installed in " + _gogDir + "." + (saved == null ? "" : "\n" + saved));
                Warn(note);
                return;
            }
            if (ok && note != null)
            {
                _bar.Value = 100;
                _state.Text = "The files are in place. Press Install in the Epic launcher to finish.";
                _go.Enabled = _drive.Enabled = false;
                _close.Text = "Close";
                Warn(note);
                return;
            }
            if (ok && _files)
            {
                Finish((_cd ? "The game is installed. You can take the disc out." : "The game is installed.") + (saved == null ? "" : "\n" + saved));
                return;
            }
            if (ok)
            {
                _step = Step.Waiting;
                _go.Text = "Try again";
                _close.Text = "Close";
                _state.Text = "Follow the steps in Steam. " + (_multi ? "" : (_cd ? "Leave the disc in until it's done. " : "Leave the USB stick in until it's done. ")) +
                    "If Steam doesn't ask to install the game, use Steam > Restore Game Backup and pick " + folder;
                if (saved != null && !saved.EndsWith("restored.")) Warn(saved);
                _watch.Start();
                return;
            }
            _bar.Value = 0;
            _state.Text = error == null ? "Cancelled." : "The install stopped.";
            if (error != null) Warn(error);
        }

        void CloseSteam(CancellationToken token)
        {
            if (_gog) { Ui(() => _state.Text = "Adding the game to the registry and the Start menu..."); return; }
            if (_ea) { Ui(() => _state.Text = "Closing the EA app for the last step..."); DiscSet.CloseEa(this, token); return; }
            if (_ubi) { Ui(() => _state.Text = "Telling Ubisoft Connect where the game is..."); DiscSet.CloseUbisoft(this, token); return; }
            Ui(() => _state.Text = "Adding the game to " + Stores.Name(_info.AppId) + "...");
            if (_epic) DiscSet.CloseEpic(this, token); else DiscSet.CloseSteam(this, token);
        }

        void AskForDisc(int number)
        {
            _state.Text = "Please insert Disc " + number + " of " + _info.Total + ". The copy carries on by itself.";
            System.Media.SystemSounds.Asterisk.Play();
            Activate();
        }

        void OnClosingForm(object sender, FormClosingEventArgs e)
        {
            if (_cancel != null)
            {
                e.Cancel = true;
                if (Ask("Stop installing?") && _cancel != null) { _cancel.Cancel(); _state.Text = "Stopping..."; }
                return;
            }
            if (_folder == null) return;
            DialogResult r = MessageBox.Show(this, "Steam needs the copied files until the install is finished.\n\nDelete them now?\n" + _folder,
                Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (r == DialogResult.Cancel) e.Cancel = true;
            else if (r == DialogResult.Yes) DiscBuilder.TryDelete(_folder);
        }

        void Ui(Action a) { try { if (!IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { } }
        void Warn(string s) { MessageBox.Show(this, s, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
        bool Ask(string s) { return MessageBox.Show(this, s, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes; }
    }
}
