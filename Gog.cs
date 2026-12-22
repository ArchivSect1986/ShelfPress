using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ShelfPress
{
    // GOG games. They have no DRM, so a GOG game is just its folder: the goggame-<id>.info file in it names the game and how
    // to start it. The offline installers (and GOG Galaxy) also write the game into the registry under GOG.com\Games, which is
    // how Galaxy and the uninstaller know it is there. ShelfPress copies those registry values onto the disc and writes them
    // back during Setup, with the game's new folder put in place of the old one. ShelfPress knows a GOG game as "g" + its id.
    public static class Gog
    {
        public static bool IsGog(string id) { return id != null && id.Length > 1 && id[0] == 'g' && id.Skip(1).All(c => c >= '0' && c <= '9'); }
        public static string Id(string gogId) { return "g" + gogId; }
        public static string GogId(string appId) { return appId.Substring(1); }

        const string GamesKey = @"SOFTWARE\GOG.com\Games";
        const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        static RegistryKey Hklm32(bool write = false) { return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32); }

        static string Str(Dictionary<string, object> d, string key)
        {
            object o;
            return d != null && d.TryGetValue(key, out o) && o != null ? Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture) : "";
        }

        // ------------------------------------------------------------------ the game's own files

        public class Info { public string Id, Root, Name, BuildId, Exe, Args, WorkDir; }

        // goggame-<id>.info in a game folder. Null when it isn't there or can't be read.
        public static Info ReadInfo(string dir, string gogId)
        {
            try
            {
                string f = Path.Combine(dir, "goggame-" + gogId + ".info");
                if (!File.Exists(f)) return null;
                var d = Json().DeserializeObject(File.ReadAllText(f, Encoding.UTF8)) as Dictionary<string, object>;
                if (d == null) return null;
                var i = new Info { Id = Str(d, "gameId"), Root = Str(d, "rootGameId"), Name = Str(d, "name"), BuildId = Str(d, "buildId") };
                if (i.Id == "") return null;
                if (i.Root == "") i.Root = i.Id;
                object tasks;
                if (d.TryGetValue("playTasks", out tasks) && tasks is object[])
                {
                    var list = ((object[])tasks).OfType<Dictionary<string, object>>().Where(t => Str(t, "type") == "FileTask" && Str(t, "category") != "document").ToList();
                    Dictionary<string, object> main = list.FirstOrDefault(t => d.ContainsKey("playTasks") && t.ContainsKey("isPrimary") && t["isPrimary"] is bool && (bool)t["isPrimary"]) ?? list.FirstOrDefault();
                    if (main != null) { i.Exe = Str(main, "path"); i.Args = Str(main, "arguments"); i.WorkDir = Str(main, "workingDir"); }
                }
                return i;
            }
            catch (Exception) { return null; }
        }

        // Every base game's info file in a folder (DLC info files sit next to the base game's and are left out).
        static IEnumerable<Info> InfosIn(string dir)
        {
            string[] files;
            try { files = Directory.GetFiles(dir, "goggame-*.info"); } catch (Exception) { yield break; }
            foreach (string f in files)
            {
                string id = Path.GetFileNameWithoutExtension(f).Substring(8);
                if (!id.All(char.IsDigit)) continue;
                Info i = ReadInfo(dir, id);
                if (i != null && i.Id == i.Root) yield return i;
            }
        }

        // ------------------------------------------------------------------ finding installed games

        // Games the registry lists, then game folders in GOG Galaxy's library folder that the registry doesn't list.
        public static List<Game> Scan(Action<string> log)
        {
            var games = new List<Game>();
            var seen = new HashSet<string>();
            try
            {
                foreach (KeyValuePair<string, string> kv in Listed())
                {
                    string dir = kv.Value.TrimEnd('\\', '/');
                    Info i = ReadInfo(dir, kv.Key);
                    if (i == null || i.Id != i.Root) continue;
                    Game g = Make(i, dir);
                    if (g != null && seen.Add(g.AppId)) games.Add(g);
                }
            }
            catch (Exception ex) { log("GOG games in the registry were skipped: " + ex.Message); }
            foreach (string lib in Libraries())
            {
                string[] dirs;
                try { dirs = Directory.GetDirectories(lib); } catch (Exception) { continue; }
                foreach (string dir in dirs)
                    foreach (Info i in InfosIn(dir))
                    {
                        Game g = Make(i, dir);
                        if (g != null && seen.Add(g.AppId)) games.Add(g);
                    }
            }
            return games;
        }

        // Folders of games found by the last scan, so their art is found even when the registry doesn't list them.
        static readonly Dictionary<string, string> _found = new Dictionary<string, string>();

        static Game Make(Info i, string dir)
        {
            lock (_found) _found[Id(i.Id)] = dir;
            string folder = Path.GetFileName(dir);
            if (!Steam.IsPlainName(folder) || !Directory.Exists(dir)) return null;
            long n = 0;
            foreach (string f in Steam.EnumerateFiles(dir, 40)) try { n += new FileInfo(f).Length; } catch (Exception) { }
            return new Game { AppId = Id(i.Id), Name = i.Name == "" ? folder : i.Name, InstallDir = folder, GogDir = dir, BuildId = i.BuildId, Installed = true, StateFlags = 4, Size = n };
        }

        // GOG id -> game folder, for base games in the registry.
        static Dictionary<string, string> Listed()
        {
            var list = new Dictionary<string, string>();
            using (RegistryKey hk = Hklm32())
            using (RegistryKey games = hk.OpenSubKey(GamesKey))
            {
                if (games == null) return list;
                foreach (string name in games.GetSubKeyNames())
                    using (RegistryKey k = games.OpenSubKey(name))
                    {
                        if (k == null || !name.All(char.IsDigit)) continue;
                        string dep = Convert.ToString(k.GetValue("dependsOn") ?? ""), path = Convert.ToString(k.GetValue("path") ?? "");
                        if (dep.Trim() != "" || path == "") continue;
                        list[name] = path;
                    }
            }
            return list;
        }

        // GOG Galaxy's game folders, from its settings.
        static List<string> Libraries()
        {
            var l = new List<string>();
            try
            {
                string cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GOG.com", "Galaxy", "config.json");
                if (!File.Exists(cfg)) return l;
                var d = Json().DeserializeObject(File.ReadAllText(cfg)) as Dictionary<string, object>;
                string lib = Str(d, "libraryPath");
                if (lib != "") l.Add(lib);
                object more;
                if (d != null && d.TryGetValue("installationPaths", out more) && more is object[]) l.AddRange(((object[])more).OfType<string>());
            }
            catch (Exception) { }
            return l.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static bool IsInstalled(string appId) { return InstalledDir(appId) != null; }

        public static string InstalledDir(string appId)
        {
            try
            {
                string id = GogId(appId), dir;
                if (Listed().TryGetValue(id, out dir) && ReadInfo(dir, id) != null) return dir.TrimEnd('\\', '/');
            }
            catch (Exception) { }
            return null;
        }

        // ------------------------------------------------------------------ the record that goes on the disc

        // The game's registry values (and its DLCs' and uninstaller's), with the folder they were written for.
        public static byte[] Record(Game g)
        {
            string id = GogId(g.AppId);
            Info info = ReadInfo(g.GogDir, id);
            if (info == null) throw new IOException("The goggame-" + id + ".info file is missing from " + g.GogDir);
            var rec = new Dictionary<string, object>
            {
                { "id", id }, { "name", g.Name }, { "path", g.GogDir }, { "buildId", info.BuildId },
                { "exe", info.Exe ?? "" }, { "args", info.Args ?? "" }, { "workDir", info.WorkDir ?? "" }
            };
            var keys = new Dictionary<string, object>();
            using (RegistryKey hk = Hklm32())
            {
                using (RegistryKey games = hk.OpenSubKey(GamesKey))
                    if (games != null)
                        foreach (string name in games.GetSubKeyNames())
                            using (RegistryKey k = games.OpenSubKey(name))
                            {
                                if (k == null) continue;
                                bool mine = name == id || Convert.ToString(k.GetValue("dependsOn") ?? "").Split(' ', ',').Contains(id) ||
                                            File.Exists(Path.Combine(g.GogDir, "goggame-" + name + ".info"));
                                if (mine) keys[GamesKey + "\\" + name] = Values(k);
                            }
                using (RegistryKey un = hk.OpenSubKey(UninstallKey))
                    if (un != null)
                        foreach (string name in un.GetSubKeyNames().Where(n => n.EndsWith("_is1")))
                        {
                            string gid = name.Substring(0, name.Length - 4);
                            if (!keys.ContainsKey(GamesKey + "\\" + gid)) continue;
                            using (RegistryKey k = un.OpenSubKey(name)) if (k != null) keys[UninstallKey + "\\" + name] = Values(k);
                        }
            }
            rec["keys"] = keys;
            return new UTF8Encoding(false).GetBytes(Json().Serialize(rec));
        }

        static Dictionary<string, object> Values(RegistryKey k)
        {
            var d = new Dictionary<string, object>();
            foreach (string v in k.GetValueNames())
            {
                RegistryValueKind kind = k.GetValueKind(v);
                object o = k.GetValue(v, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                object data;
                switch (kind)
                {
                    case RegistryValueKind.MultiString: data = (string[])o; break;
                    case RegistryValueKind.Binary: data = Convert.ToBase64String((byte[])o ?? new byte[0]); break;
                    case RegistryValueKind.DWord: data = Convert.ToInt64(o); break;
                    case RegistryValueKind.QWord: data = Convert.ToInt64(o); break;
                    case RegistryValueKind.String: case RegistryValueKind.ExpandString: data = Convert.ToString(o); break;
                    default: continue;
                }
                d[v] = new object[] { kind.ToString(), data };
            }
            return d;
        }

        static Dictionary<string, object> Parse(byte[] data, string appId)
        {
            var d = Json().DeserializeObject(Encoding.UTF8.GetString(data)) as Dictionary<string, object>;
            if (d == null || Id(Str(d, "id")) != appId) throw new InvalidDataException("The GOG record on the disc is damaged.");
            return d;
        }

        public static void CheckRecord(byte[] data, string appId) { Parse(data, appId); }
        public static string RecordVersion(byte[] data, string appId) { return Str(Parse(data, appId), "buildId"); }

        // ------------------------------------------------------------------ putting a game back

        // Writes the registry values for the game's new folder, and makes Start menu and desktop shortcuts.
        // Writing to the registry needs administrator rights, so Windows asks once. Returns a note when part of it didn't work.
        public static string Register(byte[] record, string appId, string gameDir)
        {
            Dictionary<string, object> d = Parse(record, appId);
            string id = Str(d, "id"), name = Str(d, "name"), old = Str(d, "path").TrimEnd('\\', '/');
            if (ReadInfo(gameDir, id) == null) throw new FileNotFoundException("The game's goggame-" + id + ".info file is missing.");
            string note = null;

            var keys = d.ContainsKey("keys") ? d["keys"] as Dictionary<string, object> : null;
            if (keys != null && keys.Count > 0)
            {
                string fixedJson = Json().Serialize(new Dictionary<string, object> { { "old", old }, { "new", gameDir }, { "keys", keys } });
                string file = Path.Combine(Path.GetTempPath(), "ShelfPress_gog_" + id + ".json");
                File.WriteAllText(file, fixedJson, new UTF8Encoding(false));
                try
                {
                    try { WriteRegistry(file); }
                    catch (Exception ex) when (ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                        var psi = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, "--gog-register \"" + file + "\"") { UseShellExecute = true, Verb = "runas" };
                        using (Process p = Process.Start(psi))
                        {
                            p.WaitForExit();
                            if (p.ExitCode != 0) throw new IOException("the registry couldn't be written");
                        }
                    }
                }
                catch (System.ComponentModel.Win32Exception) { note = "Windows wasn't allowed to add the game to the registry, so GOG Galaxy won't list it by itself."; }
                catch (Exception ex) { note = "The game couldn't be added to the registry (" + ex.Message + "), so GOG Galaxy won't list it by itself."; }
                finally { try { File.Delete(file); } catch (Exception) { } }
            }
            else note = "This game wasn't in the registry when the disc was made, so GOG Galaxy won't list it by itself.";
            if (note != null) note += "\n\nTo add it to Galaxy: Add games > Scan and import folders, and pick " + Path.GetDirectoryName(gameDir);

            try { Shortcuts(d, gameDir); }
            catch (Exception ex) { note = (note == null ? "" : note + "\n\n") + "The shortcuts couldn't be made: " + ex.Message; }
            return note;
        }

        // Run as administrator by "ShelfPress.exe --gog-register file". Old folder -> new folder in every text value.
        public static void WriteRegistry(string file)
        {
            var d = Json().DeserializeObject(File.ReadAllText(file, Encoding.UTF8)) as Dictionary<string, object>;
            string old = Str(d, "old"), now = Str(d, "new");
            var keys = d["keys"] as Dictionary<string, object>;
            using (RegistryKey hk = Hklm32(true))
                foreach (var kv in keys)
                {
                    if (!kv.Key.StartsWith(GamesKey + "\\") && !kv.Key.StartsWith(UninstallKey + "\\")) continue;     // only GOG's own keys
                    using (RegistryKey k = hk.CreateSubKey(kv.Key))
                        foreach (var v in (Dictionary<string, object>)kv.Value)
                        {
                            object[] pair = v.Value as object[];
                            if (pair == null || pair.Length != 2) continue;
                            var kind = (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), Convert.ToString(pair[0]));
                            object data = pair[1];
                            switch (kind)
                            {
                                case RegistryValueKind.String: case RegistryValueKind.ExpandString: data = Move(Convert.ToString(data), old, now); break;
                                case RegistryValueKind.MultiString: data = ((object[])data).Select(x => Move(Convert.ToString(x), old, now)).ToArray(); break;
                                case RegistryValueKind.Binary: data = Convert.FromBase64String(Convert.ToString(data)); break;
                                case RegistryValueKind.DWord: data = unchecked((int)Convert.ToInt64(data)); break;
                                case RegistryValueKind.QWord: data = Convert.ToInt64(data); break;
                            }
                            k.SetValue(v.Key, data, kind);
                        }
                }
        }

        // "D:\Games\Alan Wake\alanwake.exe" -> "E:\GOG Games\Alan Wake\alanwake.exe" when the game moved.
        public static string Move(string s, string old, string now)
        {
            if (string.IsNullOrEmpty(s) || string.IsNullOrEmpty(old) || string.Equals(old, now, StringComparison.OrdinalIgnoreCase)) return s;
            var sb = new StringBuilder();
            int i = 0;
            while (true)
            {
                int at = s.IndexOf(old, i, StringComparison.OrdinalIgnoreCase);
                if (at < 0) { sb.Append(s.Substring(i)); break; }
                int end = at + old.Length;
                bool whole = end == s.Length || s[end] == '\\' || s[end] == '/' || s[end] == '"' || s[end] == ';';
                sb.Append(s.Substring(i, at - i)).Append(whole ? now : s.Substring(at, old.Length));
                i = end;
            }
            return sb.ToString();
        }

        static void Shortcuts(Dictionary<string, object> d, string gameDir)
        {
            string exe = Str(d, "exe"), name = Str(d, "name");
            if (exe == "" || !File.Exists(Path.Combine(gameDir, exe))) return;
            string file = Text.FileName(name) + ".lnk";
            string menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "GOG.com");
            Directory.CreateDirectory(menu);
            Link(Path.Combine(menu, file), d, gameDir);
            Link(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), file), d, gameDir);
        }

        static void Link(string lnk, Dictionary<string, object> d, string gameDir)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return;
            dynamic shell = Activator.CreateInstance(t);
            try
            {
                dynamic s = shell.CreateShortcut(lnk);
                string work = Str(d, "workDir");
                s.TargetPath = Path.Combine(gameDir, Str(d, "exe"));
                s.Arguments = Str(d, "args");
                s.WorkingDirectory = work == "" ? Path.GetDirectoryName(Path.Combine(gameDir, Str(d, "exe"))) : Path.Combine(gameDir, work);
                string ico = Path.Combine(gameDir, "goggame-" + Str(d, "id") + ".ico");
                if (File.Exists(ico)) s.IconLocation = ico + ",0";
                s.Save();
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(s);
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        }

        public static void Play(string appId)
        {
            string dir = InstalledDir(appId);
            Info i = dir == null ? null : ReadInfo(dir, GogId(appId));
            if (i == null || string.IsNullOrEmpty(i.Exe)) throw new FileNotFoundException("The game's folder wasn't found.");
            string exe = Path.Combine(dir, i.Exe);
            using (Process.Start(new ProcessStartInfo(exe, i.Args ?? "") { UseShellExecute = true, WorkingDirectory = string.IsNullOrEmpty(i.WorkDir) ? Path.GetDirectoryName(exe) : Path.Combine(dir, i.WorkDir) })) { }
        }

        public static void PlayAt(string gameDir, string appId)
        {
            Info i = ReadInfo(gameDir, GogId(appId));
            if (i == null || string.IsNullOrEmpty(i.Exe)) throw new FileNotFoundException("The game's start file wasn't found.");
            string exe = Path.Combine(gameDir, i.Exe);
            using (Process.Start(new ProcessStartInfo(exe, i.Args ?? "") { UseShellExecute = true, WorkingDirectory = string.IsNullOrEmpty(i.WorkDir) ? Path.GetDirectoryName(exe) : Path.Combine(gameDir, i.WorkDir) })) { }
        }

        // Folders to offer in Setup: where the game was, where other GOG games are, then "GOG Games" on each drive.
        // Program Files is left out because Setup runs without administrator rights.
        public static List<string> Places(byte[] record, string appId)
        {
            var list = new List<string>();
            Action<string> add = p =>
            {
                if (string.IsNullOrEmpty(p) || !Path.IsPathRooted(p)) return;
                p = p.TrimEnd('\\', '/');
                if (p.EndsWith(":")) p += Path.DirectorySeparatorChar;
                foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows })
                {
                    string b = Environment.GetFolderPath(f);
                    if (b != "" && p.StartsWith(b, StringComparison.OrdinalIgnoreCase)) return;
                }
                if (!list.Contains(p, StringComparer.OrdinalIgnoreCase) && DiscSet.Free(p) >= 0) list.Add(p);
            };
            try { add(Path.GetDirectoryName(Str(Parse(record, appId), "path").TrimEnd('\\', '/'))); } catch (Exception) { }
            try { foreach (string p in Listed().Values) add(Path.GetDirectoryName(p.TrimEnd('\\', '/'))); } catch (Exception) { }
            foreach (DriveInfo d in DriveInfo.GetDrives())
                try { if (d.DriveType == DriveType.Fixed && d.IsReady && d.Name.Length == 3) add(Path.Combine(d.Name, "GOG Games")); } catch (Exception) { }
            return list;
        }

        // ------------------------------------------------------------------ pictures

        // The offline installers leave webcache.zip in the game folder: Galaxy's background and wide logo for the game.
        // wide: the background, otherwise the wide logo. Saved next to ShelfPress's art cache so covers and Setup can use it.
        static string DirOf(string appId)
        {
            string d;
            lock (_found) if (_found.TryGetValue(appId, out d)) return d;
            return InstalledDir(appId);
        }

        public static string Art(string appId, bool wide)
        {
            try
            {
                string dir = DirOf(appId);
                if (dir == null) return null;
                string zip = Path.Combine(dir, "webcache.zip");
                if (!File.Exists(zip)) return null;
                string outDir = Path.Combine(ArtCache.Dir(appId), "gog");
                string want = wide ? "images\\background" : "images\\logo2x";
                string to = Path.Combine(outDir, (wide ? "background" : "logo") + ".jpg");
                if (File.Exists(to)) return to;
                using (ZipArchive z = ZipFile.OpenRead(zip))
                {
                    ZipArchiveEntry res = z.GetEntry("resources.json");
                    if (res == null) return null;
                    Dictionary<string, object> map;
                    using (var r = new StreamReader(res.Open())) map = Json().DeserializeObject(r.ReadToEnd()) as Dictionary<string, object>;
                    string name = Str(map, want);
                    if (name == "" && !wide) name = Str(map, "images\\logo");
                    if (name == "" || !Steam.IsPlainName(name)) return null;
                    ZipArchiveEntry e = z.GetEntry(name);
                    if (e == null) return null;
                    Directory.CreateDirectory(outDir);
                    e.ExtractToFile(to, true);
                    return to;
                }
            }
            catch (Exception) { return null; }
        }

        public static string Icon(string appId)
        {
            string dir = DirOf(appId);
            if (dir == null) return null;
            string f = Path.Combine(dir, "goggame-" + GogId(appId) + ".ico");
            return File.Exists(f) ? f : null;
        }
    }
}
