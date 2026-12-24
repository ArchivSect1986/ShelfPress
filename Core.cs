using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ShelfPress
{
    // A row in the list: an installed game, a Steam backup, or both.
    public class Game
    {
        public string AppId;
        public string Name;
        public long Size;
        public int StateFlags;       // 4 = fully installed
        public bool Installed;
        public string InstallDir, SteamApps, ManifestPath, BuildId;
        public string SavesText = "";
        public Backup Backup;        // an existing Steam backup, or null

        public string EpicDir, EpicId;      // Epic games: the game folder and the installation ID
        public bool NotListed;              // an Epic game folder that Epic's launcher doesn't list, so it can't be archived
        public string GogDir;               // GOG games: the game folder
        public string EaDir;                // EA app games: the game folder
        public string UbisoftDir;           // Ubisoft Connect games: the game folder

        public string Folder { get { return EpicDir ?? GogDir ?? EaDir ?? UbisoftDir ?? Path.Combine(SteamApps, "common", InstallDir); } }

        public bool Ready { get { return Backup != null && Backup.Problem == null; } }

        // Installed and not mid-download, so its files can go straight onto discs.
        public bool HasFiles { get { return Installed && (StateFlags == 4 || StateFlags == 6); } }

        public bool CanMake { get { return Ready || HasFiles; } }

        public string StatusText
        {
            get
            {
                if (Ready) return "Ready (Steam backup)";
                if (HasFiles) return "Ready";
                if (NotListed) return "Not in Epic's list";
                return Backup != null ? Backup.Problem : "Not fully installed";
            }
        }
    }

    // A folder made by Steam's "Backup game files": sku.sis plus .csd / .csm pairs.
    public class Backup
    {
        public string Folder, Name, AppId, Problem;
        public List<FileInfo> Files = new List<FileInfo>();
        public long Size { get { return Files.Sum(f => f.Length); } }

        public static List<Backup> Find(string root, Action<string> log)
        {
            var list = new List<Backup>();
            if (!string.IsNullOrEmpty(root) && Directory.Exists(root)) Search(root, 3, list, log);
            return list;
        }

        static void Search(string dir, int depth, List<Backup> list, Action<string> log)
        {
            string sku = Path.Combine(dir, "sku.sis");
            if (File.Exists(sku))
            {
                try { list.Add(Read(dir)); }
                catch (Exception ex) { log("Skipped " + sku + ": " + ex.Message); }
                return;
            }
            if (depth == 0) return;
            string[] subs;
            try { subs = Directory.GetDirectories(dir); }
            catch (Exception) { return; }      // no permission
            foreach (string d in subs) Search(d, depth - 1, list, log);
        }

        // Where to look: the chosen folder, plus the one Steam uses when nobody picks another.
        public static List<string> Roots(string folder)
        {
            var list = new List<string>();
            if (!string.IsNullOrEmpty(folder)) list.Add(folder);
            string steam = Steam.InstallPath();
            if (steam != null) list.Add(Path.Combine(steam, "Backups"));
            return list;
        }

        public static List<Backup> FindAll(IEnumerable<string> roots, Action<string> log)
        {
            return roots.SelectMany(r => Find(r, log)).GroupBy(b => Path.GetFullPath(b.Folder).ToLowerInvariant()).Select(g => g.First()).ToList();
        }

        public static Backup Read(string dir)
        {
            VdfNode sku = VdfNode.Parse(File.ReadAllText(Path.Combine(dir, "sku.sis"), Encoding.UTF8))["sku"];
            if (sku == null || sku["apps"] == null || sku["apps"].Children == null || sku["chunkstores"] == null || sku["chunkstores"].Children == null)
                throw new FormatException("it isn't a game backup this program knows.");
            var b = new Backup { Folder = dir, Name = sku.Get("name") };
            b.AppId = sku["apps"].Children.Values.Select(v => v.Value).FirstOrDefault(Steam.IsDigits);
            if (b.AppId == null) throw new FormatException("it has no app ID.");
            if (b.Name == "") b.Name = "Steam app " + b.AppId;
            if (sku["apps"].Children.Count > 1) b.Name += " (+" + (sku["apps"].Children.Count - 1) + " more)";

            int disks;
            if (int.TryParse(sku.Get("disks"), out disks) && disks > 1) { b.Problem = "Old split backup"; return b; }
            b.Files.Add(new FileInfo(Path.Combine(dir, "sku.sis")));
            foreach (var depot in sku["chunkstores"].Children)
            {
                if (!Steam.IsDigits(depot.Key) || depot.Value.Children == null) throw new FormatException("its file list is damaged.");
                foreach (var part in depot.Value.Children)
                {
                    if (!Steam.IsDigits(part.Key)) throw new FormatException("its file list is damaged.");
                    string name = depot.Key + "_depotcache_" + part.Key;
                    var csd = new FileInfo(Path.Combine(dir, name + ".csd"));
                    var csm = new FileInfo(Path.Combine(dir, name + ".csm"));
                    if (!csd.Exists || !csm.Exists || csd.Length.ToString() != part.Value.Value) { b.Problem = "Backup is incomplete"; return b; }
                    b.Files.Add(csd);
                    b.Files.Add(csm);
                }
            }
            return b;
        }
    }

    // ---------------------------------------------------------------- VDF

    public class VdfNode
    {
        public string Value;
        public Dictionary<string, VdfNode> Children;

        public VdfNode this[string key]
        {
            get
            {
                VdfNode n;
                return Children != null && Children.TryGetValue(key, out n) ? n : null;
            }
        }

        public string Get(string key)
        {
            VdfNode n = this[key];
            return n == null || n.Value == null ? "" : n.Value;
        }

        public static VdfNode Parse(string text)
        {
            int pos = 0;
            return ParseBlock(text, ref pos, true);
        }

        static VdfNode ParseBlock(string s, ref int pos, bool root)
        {
            var node = new VdfNode { Children = new Dictionary<string, VdfNode>(StringComparer.OrdinalIgnoreCase) };
            while (true)
            {
                string key = NextToken(s, ref pos);
                if (key == null)
                {
                    if (root) return node;
                    throw new FormatException("The file ends too early.");
                }
                if (key == "}") return node;
                if (key == "{") throw new FormatException("Unexpected { in file.");
                string val = NextToken(s, ref pos);
                if (val == null || val == "}") throw new FormatException("A value is missing in the file.");
                node.Children[key.Substring(1)] = val == "{"
                    ? ParseBlock(s, ref pos, false)
                    : new VdfNode { Value = val.Substring(1) };
            }
        }

        // Returns "{", "}", or the text with a leading marker so a quoted brace is never confused with a real one.
        static string NextToken(string s, ref int pos)
        {
            while (pos < s.Length)
            {
                char c = s[pos];
                if (char.IsWhiteSpace(c) || c == '\uFEFF' || c == '\0') { pos++; continue; }
                if (c == '/' && pos + 1 < s.Length && s[pos + 1] == '/')
                {
                    while (pos < s.Length && s[pos] != '\n') pos++;
                    continue;
                }
                break;
            }
            if (pos >= s.Length) return null;
            if (s[pos] == '{' || s[pos] == '}') return s[pos++].ToString();

            var sb = new StringBuilder("=");
            if (s[pos] == '"')
            {
                pos++;
                while (pos < s.Length && s[pos] != '"')
                {
                    if (s[pos] == '\\' && pos + 1 < s.Length)
                    {
                        pos++;
                        char e = s[pos++];
                        sb.Append(e == 'n' ? '\n' : e == 't' ? '\t' : e);
                    }
                    else sb.Append(s[pos++]);
                }
                if (pos >= s.Length) throw new FormatException("A quote is not closed.");
                pos++;
            }
            else
            {
                while (pos < s.Length && !char.IsWhiteSpace(s[pos]) && s[pos] != '{' && s[pos] != '}' && s[pos] != '"')
                    sb.Append(s[pos++]);
            }
            return sb.ToString();
        }
    }

    // ---------------------------------------------------------------- Steam

    public static class Steam
    {
        const string SharedRedistAppId = "228980";

        public static string InstallPath()
        {
            foreach (var pair in new[]
            {
                new[] { @"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath" },
                new[] { @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath" },
                new[] { @"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath" }
            })
            {
                try
                {
                    var v = Registry.GetValue(pair[0], pair[1], null) as string;
                    if (!string.IsNullOrEmpty(v))
                    {
                        v = v.Replace('/', Path.DirectorySeparatorChar);
                        if (Directory.Exists(v)) return v;
                    }
                }
                catch (Exception) { }
            }
            return null;
        }

        public static bool IsRunning()
        {
            var list = Process.GetProcessesByName("steam");
            foreach (var p in list) p.Dispose();
            return list.Length > 0;
        }

        // Accepts a library folder, its steamapps folder, or steamapps\common.
        public static string NormalizeLibrary(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            path = path.TrimEnd('\\', '/');
            if (path.EndsWith(":")) path += Path.DirectorySeparatorChar;
            // ...\steamapps\common is fine too: the game list is one folder up
            if (string.Equals(Path.GetFileName(path), "common", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "steamapps", StringComparison.OrdinalIgnoreCase))
                path = Path.GetDirectoryName(path);
            if (string.Equals(Path.GetFileName(path), "steamapps", StringComparison.OrdinalIgnoreCase))
                return Directory.Exists(path) ? path : null;
            string apps = Path.Combine(path, "steamapps");
            return Directory.Exists(apps) ? apps : null;
        }

        public static List<string> FindLibraries(IEnumerable<string> extra, Action<string> log)
        {
            var found = new List<string>();
            Action<string> add = p =>
            {
                string n = NormalizeLibrary(p);
                if (n != null && !found.Contains(n, StringComparer.OrdinalIgnoreCase)) found.Add(n);
            };

            string steam = InstallPath();
            if (steam != null)
            {
                add(steam);
                string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                try
                {
                    if (File.Exists(vdf))
                        foreach (string p in ParseLibraryFolders(File.ReadAllText(vdf))) add(p);
                }
                catch (Exception ex) { log("Could not read libraryfolders.vdf: " + ex.Message); }
            }
            foreach (string e in extra) add(e);
            return found;
        }

        public static List<string> ParseLibraryFolders(string text)
        {
            var result = new List<string>();
            VdfNode root = VdfNode.Parse(text)["libraryfolders"];
            if (root == null || root.Children == null) return result;
            foreach (var kv in root.Children)
            {
                int dummy;
                if (!int.TryParse(kv.Key, out dummy)) continue;
                string p = kv.Value.Value ?? kv.Value.Get("path");   // old layout, new layout
                if (!string.IsNullOrEmpty(p)) result.Add(p);
            }
            return result;
        }

        public static List<Game> Scan(IEnumerable<string> libraries, Action<string> log)
        {
            var games = new List<Game>();
            foreach (string apps in libraries)
            {
                string[] files;
                try { files = Directory.GetFiles(apps, "appmanifest_*.acf"); }
                catch (Exception ex) { log("Could not read " + apps + ": " + ex.Message); continue; }

                foreach (string file in files)
                {
                    try
                    {
                        Game g = ReadManifest(file);
                        // queued games have no folder yet, but are still worth listing
                        if (g.AppId != SharedRedistAppId && (!g.HasFiles || Directory.Exists(g.Folder))) games.Add(g);
                    }
                    catch (Exception ex) { log("Skipped " + Path.GetFileName(file) + ": " + ex.Message); }
                }
            }
            return games;
        }

        public static Game ReadManifest(string file) { return ReadManifest(File.ReadAllBytes(file), file); }
        public static Game ReadManifest(byte[] data) { return ReadManifest(data, "manifest"); }

        static Game ReadManifest(byte[] data, string file)
        {
            VdfNode a = VdfNode.Parse(Encoding.UTF8.GetString(data))["AppState"];
            if (a == null || a.Children == null) throw new FormatException("it isn't a Steam manifest.");
            var g = new Game { AppId = a.Get("appid"), Name = a.Get("name"), Installed = true,
                InstallDir = a.Get("installdir"), BuildId = a.Get("buildid"), SteamApps = Path.GetDirectoryName(file), ManifestPath = file };
            long.TryParse(a.Get("SizeOnDisk"), out g.Size);
            int.TryParse(a.Get("StateFlags"), out g.StateFlags);
            if (!IsDigits(g.AppId) || !IsPlainName(g.InstallDir)) throw new FormatException("the manifest has an invalid app ID or folder name.");
            if (g.Name == "") g.Name = "Steam app " + g.AppId;
            return g;
        }

        public static bool IsDigits(string s)
        {
            return !string.IsNullOrEmpty(s) && s.All(c => c >= '0' && c <= '9');
        }

        public static IEnumerable<string> EnumerateFiles(string dir, int depth)
        {
            string[] files, dirs;
            try { files = Directory.GetFiles(dir); dirs = Directory.GetDirectories(dir); }
            catch (Exception) { yield break; }
            foreach (string f in files) yield return f;
            if (depth <= 0) yield break;
            foreach (string d in dirs) foreach (string f in EnumerateFiles(d, depth - 1)) yield return f;
        }

        // A single folder name: no path separators, no "..", nothing that could point somewhere else.
        public static bool IsPlainName(string s)
        {
            return !string.IsNullOrWhiteSpace(s) && s != "." && s != ".." &&
                   s.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) < 0 &&
                   !s.Any(char.IsControl);
        }

        // The wide picture Steam already keeps for the game, used on the disc's install screen.
        public static string FindArt(string appId)
        {
            string steam = InstallPath();
            if (steam == null) return null;
            string cache = Path.Combine(steam, "appcache", "librarycache");
            string flat = Path.Combine(cache, appId + "_header.jpg");
            if (File.Exists(flat)) return flat;
            try
            {
                string dir = Path.Combine(cache, appId);
                if (Directory.Exists(dir))
                    return Directory.GetFiles(dir, "*header*.jpg", SearchOption.AllDirectories)
                        .OrderBy(f => Path.GetFileName(f).Length).FirstOrDefault();
            }
            catch (Exception) { }
            return null;
        }

        // Artwork for a collection's picture: the wide background for a few games, the tall cover for many.
        public static string FindWideArt(string appId, bool wide)
        {
            string steam = InstallPath();
            if (steam == null) return null;
            string cache = Path.Combine(steam, "appcache", "librarycache");
            foreach (string kind in wide ? new[] { "library_hero", "library_600x900", "header" } : new[] { "library_600x900", "library_hero", "header" })
            {
                string flat = Path.Combine(cache, appId + "_" + kind + ".jpg");
                if (File.Exists(flat)) return flat;
                try
                {
                    string dir = Path.Combine(cache, appId);
                    if (!Directory.Exists(dir)) continue;
                    string f = Directory.GetFiles(dir, "*" + kind + "*.jpg", SearchOption.AllDirectories)
                        .Where(x => x.IndexOf("blur", StringComparison.OrdinalIgnoreCase) < 0).OrderBy(x => Path.GetFileName(x).Length).FirstOrDefault();
                    if (f != null) return f;
                }
                catch (Exception) { }
            }
            return FindArt(appId);
        }

        // Asks Steam to close and waits. False if it is still there after a minute.
        public static bool Close(CancellationToken cancel)
        {
            if (!IsRunning()) return true;
            string path = InstallPath();
            string exe = path == null ? null : Path.Combine(path, "steam.exe");
            if (exe != null && File.Exists(exe)) using (Process.Start(exe, "-shutdown")) { }
            for (int i = 0; i < 120; i++)
            {
                if (!IsRunning()) return true;
                if (cancel.WaitHandle.WaitOne(500)) cancel.ThrowIfCancellationRequested();
            }
            return false;
        }

        // The game's own icon. Steam keeps it for the Windows "installed apps" list.
        public static string FindIcon(string appId)
        {
            foreach (string root in new[] { @"HKEY_LOCAL_MACHINE\SOFTWARE\", @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\" })
                try
                {
                    var v = Registry.GetValue(root + @"Microsoft\Windows\CurrentVersion\Uninstall\Steam App " + appId, "DisplayIcon", null) as string;
                    if (v != null && v.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) && File.Exists(v)) return v;
                }
                catch (Exception) { }
            return null;
        }

        public static void Start(string args)
        {
            string path = InstallPath();
            if (path == null) throw new FileNotFoundException("Steam isn't installed on this PC.");
            using (Process.Start(new ProcessStartInfo(Path.Combine(path, "steam.exe"), args) { UseShellExecute = false })) { }
        }

        // The command Steam Support gives for retail discs: steam.exe -install E:
        public static string InstallArgs(string folder)
        {
            folder = folder.TrimEnd('\\', '/');
            return "-install " + (folder.EndsWith(":") ? folder : "\"" + folder + "\"");
        }
    }

    // ---------------------------------------------------------------- Settings

    // Where the settings and the catalog are kept.
    public static class AppFolder
    {
        // Test versions were called ArchivSteam and ShelfCopy: their files are carried over once.
        public static string File(string name)
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string file = Path.Combine(root, "ShelfPress", name);
            foreach (string old in new[] { "ShelfCopy", "ArchivSteam" })
            {
                string from = Path.Combine(root, old, name);
                if (System.IO.File.Exists(file) || !System.IO.File.Exists(from)) continue;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    System.IO.File.Copy(from, file);
                    if (System.IO.File.Exists(from + ".bak")) System.IO.File.Copy(from + ".bak", file + ".bak", true);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return file;
        }
    }

    public class Settings
    {
        public string GamesFolder { get; set; }
        public string EpicFolder { get; set; }
        public string SetupPicture { get; set; }       // empty: the game's own artwork
        public string SetupMusic { get; set; }         // empty: no music
        public bool RetailArt { get; set; }            // covers use LaunchBox's retail box and disc scans when there are some
        public string BackHidden { get; set; }         // parts left off the back cover, like "shots,rating" (see CoverMaker.Parts)
        public string GridKey { get; set; }            // the person's own free SteamGridDB API key, for art online
        public bool NoUpdateCheck { get; set; }
        public int Recovery { get; set; }              // percent of recovery data on new discs: 0, 5 or 10
        public bool FillDiscs { get; set; }            // fill each disc to the edge (extra recovery data, then padding)        // true: don't look for a new version when ShelfPress starts
        public string BackupFolder { get; set; }
        public string OutputFolder { get; set; }
        public int Media { get; set; }                 // 1.2 and before: position in the disc list
        public string MediaName { get; set; }          // from 1.3: the disc type by name
        public bool Verify { get; set; }
        public bool IncludeSaves { get; set; }
        public Dictionary<string, List<string>> SaveFolders { get; set; }      // app ID -> places the user added

        public Settings()
        {
            GamesFolder = @"D:\SteamLibrary\steamapps\common";
            EpicFolder = "";
            SetupPicture = "";
            SetupMusic = "";
            GridKey = "";
            BackupFolder = "";
            OutputFolder = "";
            Media = 3;
            Verify = true;
            IncludeSaves = true;
            Recovery = 5;
            FillDiscs = true;
            SaveFolders = new Dictionary<string, List<string>>();
        }

        static readonly string FilePath = AppFolder.File("settings.json");

        public static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(FilePath, Encoding.UTF8));
                    if (s != null)
                    {
                        if (s.SaveFolders == null) s.SaveFolders = new Dictionary<string, List<string>>();
                        if (s.EpicFolder == null) s.EpicFolder = "";
                        if (s.SetupPicture == null) s.SetupPicture = "";
                        if (s.SetupMusic == null) s.SetupMusic = "";
                        if (s.GridKey == null) s.GridKey = "";
                        return s;
                    }
                }
            }
            catch (Exception) { }
            return new Settings();
        }

        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(this), Encoding.UTF8);
            if (File.Exists(FilePath)) File.Delete(FilePath);
            File.Move(tmp, FilePath);
        }
    }

    public static class Text
    {
        public static string Size(long b)
        {
            if (b <= 0) return "-";
            if (b >= 1000000000) return (b / 1e9).ToString("0.0") + " GB";
            if (b >= 1000000) return (b / 1e6).ToString("0") + " MB";
            return Math.Max(1, b / 1000) + " KB";
        }

        // "1", "1-3" or "1, 3"
        public static string Discs(List<int> d)
        {
            if (d.Count == 0) return "";
            return d.Count > 2 && d.Last() - d[0] == d.Count - 1 ? d[0] + "-" + d.Last() : string.Join(", ", d);
        }

        // Safe as a Windows file or folder name.
        public static string FileName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name)
            {
                if (c == '\u2122' || c == '\u00AE' || c == '\u00A9') continue;
                if (c == ':') { sb.Append(" -"); continue; }
                sb.Append(char.IsControl(c) || "\\/*?\"<>|".IndexOf(c) >= 0 ? ' ' : c);
            }
            string s = Regex.Replace(sb.ToString(), @"\s+", " ").Trim().TrimEnd('.', ' ');
            if (s.Length > 80) s = s.Substring(0, 80).TrimEnd('.', ' ');
            if (s == "" || Regex.IsMatch(s, @"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)) s = "Game " + s;
            return s.Trim();
        }

        public static string Ascii(string s)
        {
            s = s.Replace('\u2019', '\'').Normalize(NormalizationForm.FormD);
            return new string(s.Where(c => c >= ' ' && c < 127).ToArray()).Trim();
        }
    }
}
