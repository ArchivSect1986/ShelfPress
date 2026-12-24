using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace ShelfPress
{
    // What differs between Steam and Epic. Steam games are known by their app number, Epic games by "e" and ten hex digits.
    public static class Stores
    {
        public static bool IsEpic(string id) { return id.Length == 11 && id[0] == 'e' && id.Skip(1).All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f'); }
        public static bool IsGog(string id) { return Gog.IsGog(id); }
        public static bool IsEa(string id) { return Ea.IsEa(id); }
        public static bool IsUbisoft(string id) { return Ubisoft.IsUbisoft(id); }
        public static bool IsId(string id) { return !string.IsNullOrEmpty(id) && (Steam.IsDigits(id) || IsEpic(id) || IsGog(id) || IsEa(id) || IsUbisoft(id)); }
        public static string Name(string id) { return IsEpic(id) ? "Epic" : IsGog(id) ? "GOG" : IsEa(id) ? "EA" : IsUbisoft(id) ? "Ubisoft" : "Steam"; }

        // The store's own note that a game is installed. It goes on Disc 1 and back into the store during Setup.
        public static string RecordName(string id) { return IsEpic(id) ? "epic_" + id + ".json" : IsGog(id) ? "gog_" + id.Substring(1) + ".json" : IsEa(id) ? "ea_" + id.Substring(1) + ".json" : IsUbisoft(id) ? "ubisoft_" + id.Substring(1) + ".json" : "appmanifest_" + id + ".acf"; }

        public static byte[] Record(Game g) { return IsEpic(g.AppId) ? Epic.Record(g) : IsGog(g.AppId) ? Gog.Record(g) : IsEa(g.AppId) ? Ea.Record(g) : IsUbisoft(g.AppId) ? Ubisoft.Record(g) : File.ReadAllBytes(g.ManifestPath); }

        // The store's own version of the game, from its record on the disc.
        public static string RecordVersion(byte[] rec, string id) { return IsEpic(id) ? Epic.RecordVersion(rec, id) : IsGog(id) ? Gog.RecordVersion(rec, id) : IsEa(id) ? Ea.RecordVersion(rec, id) : IsUbisoft(id) ? Ubisoft.RecordVersion(rec, id) : Steam.ReadManifest(rec).BuildId; }

        public static void CheckUnchanged(Game g, byte[] before)
        {
            bool same;
            if (IsEpic(g.AppId)) same = Epic.Record(g).SequenceEqual(before);
            else if (IsGog(g.AppId)) same = Gog.Record(g).SequenceEqual(before);
            else if (IsEa(g.AppId)) same = Ea.Record(g).SequenceEqual(before);
            else if (IsUbisoft(g.AppId)) same = Ubisoft.Record(g).SequenceEqual(before);
            else
            {
                Game now = Steam.ReadManifest(g.ManifestPath);
                same = now.HasFiles && now.BuildId == Steam.ReadManifest(before).BuildId;
            }
            if (!same) throw new IOException(Name(g.AppId) + " updated " + g.Name + " while it was being read. Try again.");
        }

        public static string FindWideArt(string id, bool wide) { return IsEpic(id) ? Epic.Art(id, wide) : IsGog(id) ? (wide ? Gog.Art(id, true) : null) : IsEa(id) || IsUbisoft(id) ? null : Steam.FindWideArt(id, wide); }
    }

    // The new Epic Games Launcher (2026). It keeps one line per change in installations.jsonl and reads the file when it starts;
    // the last line for an installation counts. Epic doesn't document this, so anything unexpected means: leave the file alone.
    public static class Epic
    {
        static string DataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2"); }
        }

        static string ListFile { get { return Path.Combine(DataDir, "installations.jsonl"); } }

        static string LauncherExe
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Epic Games", "Launcher", "EpicGamesLauncher.exe"); }
        }

        public static bool Found { get { return Directory.Exists(DataDir); } }

        public static bool OldLauncherOnly
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
                try { return !Found && Directory.Exists(d) && Directory.GetFiles(d, "*.item").Length > 0; } catch (Exception) { return false; }
            }
        }

        public static bool IsRunning()
        {
            Process[] list = Process.GetProcessesByName("EpicGamesLauncher");
            foreach (Process p in list) p.Dispose();
            return list.Length > 0;
        }

        // Ends the launcher and its helper processes, like End task, and waits up to 15 seconds for them to go.
        public static void Stop(System.Threading.CancellationToken token)
        {
            foreach (string name in new[] { "EpicGamesLauncher", "EpicWebHelper" })
                foreach (Process p in Process.GetProcessesByName(name))
                    using (p) { try { p.Kill(); } catch (Exception) { } }      // already gone, or not ours to end
            for (int i = 0; i < 30 && IsRunning(); i++) token.WaitHandle.WaitOne(500);
        }

        public static string Id(string artifactId)
        {
            using (var sha = SHA1.Create()) return "e" + Hashing.Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(artifactId))).Substring(0, 10);
        }

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 }; }

        static string Str(Dictionary<string, object> d, string key)
        {
            object o;
            return d != null && d.TryGetValue(key, out o) ? o as string ?? "" : "";
        }

        static bool True(Dictionary<string, object> d, string key)
        {
            object o;
            return d.TryGetValue(key, out o) && o is bool && (bool)o;
        }

        static Dictionary<string, object> Sub(Dictionary<string, object> d, string key)
        {
            object o;
            return d != null && d.TryGetValue(key, out o) ? o as Dictionary<string, object> : null;
        }

        static string ReadShared(string file)
        {
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs, Encoding.UTF8)) return r.ReadToEnd();
        }

        static Dictionary<string, object> ReadCache(params string[] path)
        {
            try
            {
                string f = Path.Combine(DataDir, Path.Combine(path));
                return File.Exists(f) ? Json().DeserializeObject(ReadShared(f)) as Dictionary<string, object> : null;
            }
            catch (Exception) { return null; }
        }

        // The current state of every installation, by installation ID.
        static Dictionary<string, Dictionary<string, object>> Installs()
        {
            var all = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(ListFile)) return all;
            string[] lines = ReadShared(ListFile).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "") continue;
                var d = Json().DeserializeObject(lines[i]) as Dictionary<string, object>;
                if (d == null) throw new FormatException("Epic's list of installed games can't be read.");
                string id = Str(d, "installationId");
                if (id == "")
                {
                    object v;
                    if (i == 0 && d.TryGetValue("version", out v) && v is int && (int)v == 1) continue;
                    throw new FormatException("Epic has changed how it lists installed games. ShelfPress needs an update for this.");
                }
                if (i == 0) throw new FormatException("Epic's list of installed games starts in an unexpected way.");
                if (True(d, "deleted")) all.Remove(id); else all[id] = d;
            }
            return all;
        }

        static bool IsGame(Dictionary<string, object> d)
        {
            return Str(d, "parentInstallationId") == "" && Str(d, "namespace") != "ue" && Str(d, "artifactId") != "" && Str(d, "dir") != "";
        }

        public static List<Game> Scan(Action<string> log)
        {
            var games = new List<Game>();
            if (!Found) return games;
            try
            {
                Dictionary<string, object> catalog = Sub(ReadCache("cache", "prod", "catalog-cache.json"), "items"), sizes = ReadCache("cache", "disk-size-cache.json");
                foreach (Dictionary<string, object> d in Installs().Values.Where(IsGame))
                {
                    string dir = Str(d, "dir").TrimEnd('\\', '/'), name = Str(Sub(Sub(catalog, Str(d, "itemId")), "item"), "title");
                    string folder = Path.GetFileName(dir);
                    if (!Steam.IsPlainName(folder)) continue;
                    bool done = True(d, "complete") && Str(d, "pendingVersion") == "" && Directory.Exists(dir);
                    games.Add(new Game
                    {
                        AppId = Id(Str(d, "artifactId")), Name = name == "" ? folder : name, InstallDir = folder, EpicDir = dir, EpicId = Str(d, "installationId"),
                        BuildId = Str(d, "version"), Installed = true, StateFlags = done ? 4 : 0, Size = Size(sizes, Str(d, "artifactId"), dir)
                    });
                }
            }
            catch (Exception ex) { log("Epic games were skipped: " + ex.Message); }
            return games;
        }

        // Where Epic puts new games: its own setting, or else the folder most of the installed games are in.
        public static string DefaultFolder()
        {
            try
            {
                string d = Str(ReadCache("settings", "app-settings.json"), "defaultInstallDir").TrimEnd('\\', '/');
                if (d != "" && Path.IsPathRooted(d)) return d;
                return Installs().Values.Where(IsGame).Select(x => Path.GetDirectoryName(Str(x, "dir").TrimEnd('\\', '/')))
                    .Where(x => !string.IsNullOrEmpty(x)).GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault() ?? "";
            }
            catch (Exception) { return ""; }
        }

        // Game folders in this folder (or the folder itself) that Epic installed but its launcher no longer lists,
        // for example after Windows was reinstalled. They're shown so it's clear why they can't be archived.
        public static List<Game> NotListed(string folder, IEnumerable<string> listed)
        {
            var games = new List<Game>();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return games;
            var known = new HashSet<string>(listed.Where(x => !string.IsNullOrEmpty(x)).Select(x => x.TrimEnd('\\', '/')), StringComparer.OrdinalIgnoreCase);
            var dirs = new List<string> { folder.TrimEnd('\\', '/') };
            try { dirs.AddRange(Directory.GetDirectories(folder)); } catch (Exception) { }
            foreach (string dir in dirs)
            {
                string name = Path.GetFileName(dir), store = Path.Combine(dir, ".egstore");
                if (string.IsNullOrEmpty(name) || known.Contains(dir) || !Directory.Exists(store)) continue;
                try { if (Directory.GetFiles(store, "*.manifest").Length == 0) continue; } catch (Exception) { continue; }
                games.Add(new Game { AppId = Id("folder:" + dir.ToLowerInvariant()), Name = name, InstallDir = name, EpicDir = dir, NotListed = true });
            }
            return games;
        }

        static long Size(Dictionary<string, object> sizes, string artifactId, string dir)
        {
            object list;
            if (sizes != null && sizes.TryGetValue("entries", out list) && list is object[])
                foreach (Dictionary<string, object> e in ((object[])list).OfType<Dictionary<string, object>>())
                {
                    object b;
                    if (Str(Sub(e, "app_id"), "appName") == artifactId && e.TryGetValue("bytes", out b)) return Convert.ToInt64(b);
                }
            long n = 0;
            if (Directory.Exists(dir))
                foreach (string f in Steam.EnumerateFiles(dir, 40)) try { n += new FileInfo(f).Length; } catch (Exception) { }
            return n;
        }

        // The game's own line and those of its add-ons, ready to be put back on another PC.
        public static byte[] Record(Game g)
        {
            var all = Installs();
            Dictionary<string, object> main;
            if (!all.TryGetValue(g.EpicId, out main) || !True(main, "complete") || Str(main, "pendingVersion") != "")
                throw new IOException("Epic is changing " + g.Name + " right now. Wait until it is done.");
            var list = new List<Dictionary<string, object>> { main };
            list.AddRange(all.Values.Where(d => Str(d, "parentInstallationId") == g.EpicId && True(d, "complete")).OrderBy(d => Str(d, "installationId"), StringComparer.Ordinal));
            foreach (Dictionary<string, object> d in list) d.Remove("lastPrereqSucceededSha1Hash");     // so Epic runs the game's own installers again
            return new UTF8Encoding(false).GetBytes(Json().Serialize(list));
        }

        static List<Dictionary<string, object>> ParseRecord(byte[] data, string appId)
        {
            var list = (Json().DeserializeObject(Encoding.UTF8.GetString(data)) as object[] ?? new object[0]).OfType<Dictionary<string, object>>().ToList();
            if (list.Count == 0 || Id(Str(list[0], "artifactId")) != appId || !IsGame(list[0]) || list.Any(d => Str(d, "installationId") == "") ||
                list.Skip(1).Any(d => Str(d, "parentInstallationId") != Str(list[0], "installationId")))
                throw new InvalidDataException("The Epic record on the disc is damaged.");
            return list;
        }

        public static void CheckRecord(byte[] data, string appId) { ParseRecord(data, appId); }

        public static string RecordVersion(byte[] data, string appId) { return Str(ParseRecord(data, appId)[0], "version"); }

        public static bool IsInstalled(string appId)
        {
            try { return Installs().Values.Any(d => IsGame(d) && True(d, "complete") && Id(Str(d, "artifactId")) == appId && Directory.Exists(Str(d, "dir"))); }
            catch (Exception) { return false; }
        }

        // Adds the game to Epic's list. The launcher must be closed.
        public static void Register(byte[] record, string appId, string gameDir)
        {
            List<Dictionary<string, object>> list = ParseRecord(record, appId);
            string manifest = Path.Combine(gameDir, ".egstore", Str(list[0], "installationId") + ".manifest");
            if (!File.Exists(manifest)) throw new FileNotFoundException("The game's .egstore folder is incomplete.");
            if (IsRunning()) throw new IOException("The Epic launcher is still running.");
            Installs();      // throws when the list isn't in the form ShelfPress knows

            string now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
            var sb = new StringBuilder();
            if (!File.Exists(ListFile)) sb.Append("{\"version\":1,\"writtenAt\":\"" + now + "\",\"entries\":0}\n");
            else
            {
                File.Copy(ListFile, ListFile + ".shelfpress", true);
                string old = ReadShared(ListFile);
                if (old == "") sb.Append("{\"version\":1,\"writtenAt\":\"" + now + "\",\"entries\":0}\n");
                else if (!old.EndsWith("\n")) sb.Append("\n");
            }
            foreach (Dictionary<string, object> d in list)
            {
                d["dir"] = gameDir;
                d["writtenAt"] = now;
                sb.Append(Json().Serialize(d)).Append("\n");
            }
            byte[] add = new UTF8Encoding(false).GetBytes(sb.ToString());
            using (var fs = new FileStream(ListFile, FileMode.Append, FileAccess.Write, FileShare.None)) { fs.Write(add, 0, add.Length); fs.Flush(true); }
        }

        // Folders to offer for an install: Epic's default first, then where other games are, then each drive.
        public static List<string> Places()
        {
            var list = new List<string>();
            Action<string> add = p =>
            {
                if (string.IsNullOrEmpty(p) || !Path.IsPathRooted(p)) return;
                p = p.TrimEnd('\\', '/');
                if (p.EndsWith(":")) p += Path.DirectorySeparatorChar;
                // Setup has no administrator rights, so Program Files can't be written to
                foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows })
                {
                    string b = Environment.GetFolderPath(f);
                    if (b != "" && p.StartsWith(b, StringComparison.OrdinalIgnoreCase)) return;
                }
                if (!list.Contains(p, StringComparer.OrdinalIgnoreCase) && DiscSet.Free(p) >= 0) list.Add(p);
            };
            add(Str(ReadCache("settings", "app-settings.json"), "defaultInstallDir"));
            try { foreach (var d in Installs().Values.Where(IsGame)) add(Path.GetDirectoryName(Str(d, "dir"))); } catch (Exception) { }
            add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Epic Games"));
            foreach (DriveInfo d in DriveInfo.GetDrives())
                try { if (d.DriveType == DriveType.Fixed && d.IsReady && d.Name.Length == 3) add(Path.Combine(d.Name, "Epic Games")); } catch (Exception) { }
            return list;
        }

        public static void Start()
        {
            if (File.Exists(LauncherExe)) using (Process.Start(new ProcessStartInfo(LauncherExe) { UseShellExecute = false })) { }
            else using (Process.Start(new ProcessStartInfo("com.epicgames.launcher://") { UseShellExecute = true })) { }
        }

        public static void Play(byte[] record, string appId)
        {
            Dictionary<string, object> d = ParseRecord(record, appId)[0];
            string app = string.Join("%3A", new[] { "namespace", "itemId", "artifactId" }.Select(k => Uri.EscapeDataString(Str(d, k))));
            using (Process.Start(new ProcessStartInfo("com.epicgames.launcher://apps/" + app + "?action=launch&silent=true") { UseShellExecute = true })) { }
        }

        static Dictionary<string, object> CatalogItem(string appId)
        {
            try
            {
                Dictionary<string, object> d = Installs().Values.FirstOrDefault(x => IsGame(x) && Id(Str(x, "artifactId")) == appId);
                return d == null ? null : Sub(Sub(Sub(ReadCache("cache", "prod", "catalog-cache.json"), "items"), Str(d, "itemId")), "item");
            }
            catch (Exception) { return null; }
        }

        // Pictures the launcher has already downloaded.
        public static string Art(string appId, bool wide)
        {
            object list;
            Dictionary<string, object> item = CatalogItem(appId);
            if (item == null || !item.TryGetValue("keyImages", out list) || !(list is object[])) return null;
            string[] kinds = wide ? new[] { "DieselGameBox", "DieselGameBoxTall" } : new[] { "DieselGameBoxTall", "DieselGameBox" };
            foreach (string kind in kinds)
                foreach (Dictionary<string, object> k in ((object[])list).OfType<Dictionary<string, object>>().Where(x => Str(x, "type") == kind))
                {
                    if (kind == "DieselGameBox")
                        using (var sha = SHA1.Create())
                        {
                            string hero = Path.Combine(DataDir, "heroes", Hashing.Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(Str(k, "url")))) + ".jpg");
                            if (File.Exists(hero)) return hero;
                        }
                    string md5 = Str(k, "md5");
                    if (!Steam.IsPlainName(md5)) continue;
                    string f = Path.Combine(DataDir, "images", md5 + ".jpg");
                    if (File.Exists(f)) return f;
                }
            return null;
        }

        // Where Epic's cloud sync finds the saves, as a place Saves understands. Null when the game has none.
        public static string SavePlace(string appId)
        {
            string p = Str(Sub(Sub(CatalogItem(appId), "customAttributes"), "CloudSaveFolder"), "value");
            return p == "" ? null : ToPlace(p);
        }

        public static string ToPlace(string p)
        {
            p = p.Replace('\\', '/').Trim('/');
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "{AppData}", "Home/AppData/Local" }, { "{LocalAppData}", "Home/AppData/Local" }, { "{UserDir}", "Documents" },
                { "{UserProfile}", "Home" }, { "{UserSavedGames}", "Home/Saved Games" }
            };
            string[] bits = p.Split('/');
            string first;
            if (!names.TryGetValue(bits[0], out first)) return null;        // {InstallDir} is on the disc already
            var path = new List<string>(first.Split('/'));
            foreach (string b in bits.Skip(1))
            {
                if (b == "" || b == ".") continue;
                if (b == "..") { if (path.Count < 2) return null; path.RemoveAt(path.Count - 1); continue; }
                string x = System.Text.RegularExpressions.Regex.Replace(b, @"\{[^}]*\}", "*");
                path.Add(x);
            }
            string s = string.Join("/", path);
            foreach (var t in new[] { new[] { "Home/AppData/LocalLow/", "LocalLow/" }, new[] { "Home/AppData/Local/", "LocalAppData/" }, new[] { "Home/AppData/Roaming/", "AppData/" } })
                if (s.StartsWith(t[0])) s = t[1] + s.Substring(t[0].Length);
            string[] parts = s.Split('/');
            // never a whole shared folder, and never a wildcard right at the top
            return parts.Length < 2 || s.StartsWith("Home/AppData") || s == "Home/Saved Games" || parts[1].Trim('*', '?') == "" ? null : s;
        }
    }
}
