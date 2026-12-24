using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ShelfPress
{
    // Ubisoft Connect games. Ubisoft Connect keeps where each game is in the registry, at
    // HKLM\SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs\<product id>\InstallDir, written with forward slashes and a slash
    // at the end ("D:/Ubisoft Games/Tom Clancy's Rainbow Six Siege/"). The game folder holds Ubisoft's own uplay_install.state
    // and uplay_install.manifest, which go on the disc with the rest of the files. Setup puts the folder back, writes that one
    // registry value (and the game's entry in Installed apps) while Ubisoft Connect is closed, and Ubisoft Connect then lists
    // the game as installed and checks it. If it doesn't, its own "Locate installed game" finds the folder.
    // ShelfPress knows a Ubisoft game as "u" + its product number.
    public static class Ubisoft
    {
        public const string InstallsKey = @"SOFTWARE\Ubisoft\Launcher\Installs";
        const string LauncherKey = @"SOFTWARE\Ubisoft\Launcher";
        const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        const string StateFile = "uplay_install.state";

        public static bool IsUbisoft(string id) { return id != null && id.Length > 1 && id[0] == 'u' && id.Skip(1).All(c => c >= '0' && c <= '9'); }
        public static string ProductId(string id) { return id.Substring(1); }

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }
        static RegistryKey Hklm32() { return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32); }

        static string Str(Dictionary<string, object> d, string key)
        {
            object o;
            return d != null && d.TryGetValue(key, out o) && o != null ? Convert.ToString(o) : "";
        }

        // "D:/Ubisoft Games/Game/" <-> "D:\Ubisoft Games\Game"
        public static string ToWindows(string p) { string s = (p ?? "").Replace('/', Path.DirectorySeparatorChar); return s.Length > 1 ? s.TrimEnd(Path.DirectorySeparatorChar) : s; }
        public static string ToUbisoft(string p) { return ToWindows(p).Replace(Path.DirectorySeparatorChar, '/').TrimEnd('/') + "/"; }

        // The first value in uplay_install.state is the SHA-1 of the build's manifest: it changes with every update,
        // so it serves as the game's version.
        public static string ReadVersion(string dir)
        {
            try
            {
                byte[] b = File.ReadAllBytes(Path.Combine(dir, StateFile));
                if (b.Length >= 42 && b[0] == 0x0A && b[1] == 40)
                {
                    string s = Encoding.ASCII.GetString(b, 2, 40);
                    if (s.All(Uri.IsHexDigit)) return s;
                }
                return "";
            }
            catch (Exception) { return null; }
        }

        public static bool HasState(string dir) { return File.Exists(Path.Combine(dir, StateFile)); }

        // ------------------------------------------------------------------ finding installed games

        // Product number -> game folder, from Ubisoft Connect's Installs key. Keys with no InstallDir are leftovers.
        public static Dictionary<string, string> Installs()
        {
            var list = new Dictionary<string, string>();
            try
            {
                using (RegistryKey hk = Hklm32())
                using (RegistryKey ins = hk.OpenSubKey(InstallsKey))
                    if (ins != null)
                        foreach (string name in ins.GetSubKeyNames())
                        {
                            if (name == "" || !name.All(char.IsDigit)) continue;
                            using (RegistryKey k = ins.OpenSubKey(name))
                            {
                                string dir = k == null ? "" : Convert.ToString(k.GetValue("InstallDir") ?? "");
                                if (dir != "") list[name] = ToWindows(dir);
                            }
                        }
            }
            catch (Exception) { }
            return list;
        }

        // The game's entry in Installed apps ("Uplay Install 635"), as name -> [kind, value], or null.
        static Dictionary<string, object> UninstallEntry(string product)
        {
            try
            {
                using (RegistryKey hk = Hklm32())
                using (RegistryKey k = hk.OpenSubKey(UninstallKey + @"\Uplay Install " + product))
                {
                    if (k == null) return null;
                    var d = new Dictionary<string, object>();
                    foreach (string v in k.GetValueNames())
                    {
                        RegistryValueKind kind = k.GetValueKind(v);
                        object data = k.GetValue(v, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if (kind == RegistryValueKind.String || kind == RegistryValueKind.ExpandString) d[v] = new object[] { kind.ToString(), Convert.ToString(data) };
                        else if (kind == RegistryValueKind.DWord) d[v] = new object[] { kind.ToString(), Convert.ToInt64((int)data) };
                    }
                    return d;
                }
            }
            catch (Exception) { return null; }
        }

        static string UninstallName(Dictionary<string, object> entry)
        {
            object o;
            if (entry == null || !entry.TryGetValue("DisplayName", out o)) return null;
            object[] pair = o as object[];
            return pair != null && pair.Length == 2 ? Convert.ToString(pair[1]).Trim() : null;
        }

        static readonly Dictionary<string, string> _found = new Dictionary<string, string>();

        public static List<Game> Scan(Action<string> log)
        {
            var games = new List<Game>();
            foreach (var kv in Installs())
            {
                string dir = kv.Value;
                if (!Directory.Exists(dir) || !HasState(dir)) continue;
                string id = "u" + kv.Key;
                string name = UninstallName(UninstallEntry(kv.Key));
                string folder = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(name)) name = folder;
                if (!Steam.IsPlainName(folder)) { log(name + " was skipped: its folder name has characters ShelfPress can't put on a disc."); continue; }
                long n = 0;
                foreach (string f in Steam.EnumerateFiles(dir, 40)) try { n += new FileInfo(f).Length; } catch (Exception) { }
                lock (_found) _found[id] = dir;
                games.Add(new Game { AppId = id, Name = name, InstallDir = folder, UbisoftDir = dir, BuildId = ReadVersion(dir) ?? "", Installed = true, StateFlags = 4, Size = n });
            }
            return games;
        }

        // Where Ubisoft Connect says the game is, when that folder is really there. Null otherwise.
        public static string InstalledDir(string appId)
        {
            string dir;
            if (Installs().TryGetValue(ProductId(appId), out dir) && Directory.Exists(dir) && HasState(dir)) return dir;
            return null;
        }

        public static bool IsInstalled(string appId) { return InstalledDir(appId) != null; }

        // ------------------------------------------------------------------ the record on the disc

        public static byte[] Record(Game g)
        {
            string product = ProductId(g.AppId);
            string language = "";
            try
            {
                using (RegistryKey hk = Hklm32())
                using (RegistryKey k = hk.OpenSubKey(InstallsKey + "\\" + product))
                    if (k != null) language = Convert.ToString(k.GetValue("Language") ?? "");
            }
            catch (Exception) { }
            string version = ReadVersion(g.UbisoftDir);
            if (version == null) throw new IOException("Ubisoft's install record (uplay_install.state) is missing from " + g.UbisoftDir);
            var rec = new Dictionary<string, object>
            {
                { "id", g.AppId }, { "product", product }, { "title", g.Name }, { "version", version }, { "folder", g.InstallDir },
                { "path", g.UbisoftDir }, { "language", language }
            };
            Dictionary<string, object> entry = UninstallEntry(product);
            if (entry != null) rec["uninstall"] = entry;
            return new UTF8Encoding(false).GetBytes(Json().Serialize(rec));
        }

        static Dictionary<string, object> Parse(byte[] data, string appId)
        {
            var d = Json().DeserializeObject(Encoding.UTF8.GetString(data)) as Dictionary<string, object>;
            if (d == null || Str(d, "id") != appId || Str(d, "product") != ProductId(appId)) throw new InvalidDataException("The Ubisoft record on the disc is damaged.");
            return d;
        }

        public static void CheckRecord(byte[] data, string appId) { Parse(data, appId); }
        public static string RecordVersion(byte[] data, string appId) { return Str(Parse(data, appId), "version"); }
        public static string Title(byte[] data, string appId) { return Str(Parse(data, appId), "title"); }

        // Folders to offer in Setup: the folder the game came from, the folders other Ubisoft games are in, then
        // "Ubisoft Games" on each drive. Program Files is left out because Setup runs without administrator rights.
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
            try
            {
                string old = Str(Parse(record, appId), "path");
                if (old != "") add(Path.GetDirectoryName(ToWindows(old)));
            }
            catch (Exception) { }
            foreach (string dir in Installs().Values) try { add(Path.GetDirectoryName(dir)); } catch (Exception) { }
            foreach (DriveInfo dr in DriveInfo.GetDrives())
                try { if (dr.DriveType == DriveType.Fixed && dr.IsReady && dr.Name.Length == 3) add(Path.Combine(dr.Name, "Ubisoft Games")); } catch (Exception) { }
            return list;
        }

        // ------------------------------------------------------------------ putting a game back

        // Writes Ubisoft Connect's InstallDir for the new folder, and the game's Installed apps entry with its paths moved.
        // HKLM needs administrator rights, so Windows asks once. Returns a note when it didn't work.
        public static string Register(byte[] record, string appId, string gameDir)
        {
            Dictionary<string, object> d = Parse(record, appId);
            if (!HasState(gameDir)) throw new FileNotFoundException("Ubisoft's uplay_install.state is missing from the copied game.");
            var job = new Dictionary<string, object>
            {
                { "product", Str(d, "product") }, { "dir", gameDir }, { "old", ToWindows(Str(d, "path")) }, { "language", Str(d, "language") },
                { "uninstall", d.ContainsKey("uninstall") ? d["uninstall"] : null }
            };
            string file = Path.Combine(Path.GetTempPath(), "ShelfPress_ubisoft_" + Str(d, "product") + ".json");
            File.WriteAllText(file, Json().Serialize(job), new UTF8Encoding(false));
            try
            {
                try { WriteRegistry(file); return null; }
                catch (Exception ex) when (ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    var psi = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, "--ubisoft-register \"" + file + "\"") { UseShellExecute = true, Verb = "runas" };
                    using (Process p = Process.Start(psi))
                    {
                        p.WaitForExit();
                        if (p.ExitCode != 0) throw new IOException("the registry couldn't be written");
                    }
                    return null;
                }
            }
            catch (System.ComponentModel.Win32Exception) { return LocateNote("Windows wasn't allowed to tell Ubisoft Connect where the game is.", gameDir); }
            catch (Exception ex) { return LocateNote("Ubisoft Connect couldn't be told where the game is (" + ex.Message + ").", gameDir); }
            finally { try { File.Delete(file); } catch (Exception) { } }
        }

        static string LocateNote(string why, string gameDir)
        {
            return why + "\n\nIn Ubisoft Connect, open the game's page, choose Locate installed game and pick " + gameDir + ".";
        }

        // Run as administrator by "ShelfPress.exe --ubisoft-register file".
        public static void WriteRegistry(string file)
        {
            var d = Json().DeserializeObject(File.ReadAllText(file, Encoding.UTF8)) as Dictionary<string, object>;
            string product = Str(d, "product"), dir = ToWindows(Str(d, "dir")), old = Str(d, "old"), language = Str(d, "language");
            if (product == "" || !product.All(char.IsDigit) || dir == "" || !Path.IsPathRooted(dir)) throw new InvalidDataException("bad request");
            using (RegistryKey hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            {
                using (RegistryKey k = hk.CreateSubKey(InstallsKey + "\\" + product))
                {
                    if (language != "") k.SetValue("Language", language, RegistryValueKind.String);
                    k.SetValue("InstallDir", ToUbisoft(dir), RegistryValueKind.String);
                }
                var entry = d.ContainsKey("uninstall") ? d["uninstall"] as Dictionary<string, object> : null;
                if (entry != null && entry.Count > 0)
                    using (RegistryKey k = hk.CreateSubKey(UninstallKey + @"\Uplay Install " + product))
                        foreach (var v in entry)
                        {
                            object[] pair = v.Value as object[];
                            if (pair == null || pair.Length != 2) continue;
                            var kind = (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), Convert.ToString(pair[0]));
                            if (kind == RegistryValueKind.DWord) k.SetValue(v.Key, unchecked((int)Convert.ToInt64(pair[1])), kind);
                            else if (kind == RegistryValueKind.String || kind == RegistryValueKind.ExpandString)
                            {
                                // Ubisoft writes some of these with forward slashes, so both spellings of the old folder move
                                string s = Gog.Move(Convert.ToString(pair[1]), old, dir);
                                s = Gog.Move(s, old.Replace('\\', '/'), dir.Replace('\\', '/'));
                                k.SetValue(v.Key, s, kind);
                            }
                        }
            }
        }

        // ------------------------------------------------------------------ Ubisoft Connect itself

        public static string AppExe()
        {
            var dirs = new List<string>();
            try
            {
                using (RegistryKey hk = Hklm32())
                using (RegistryKey k = hk.OpenSubKey(LauncherKey))
                    if (k != null) dirs.Add(Convert.ToString(k.GetValue("InstallDir") ?? ""));
            }
            catch (Exception) { }
            foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
                dirs.Add(Path.Combine(Environment.GetFolderPath(f), "Ubisoft", "Ubisoft Game Launcher"));
            foreach (string dir in dirs)
                foreach (string exe in new[] { "UbisoftConnect.exe", "upc.exe" })
                    try { string p = Path.Combine(ToWindows(dir), exe); if (dir != "" && File.Exists(p)) return p; } catch (Exception) { }
            return null;
        }

        static readonly string[] AppProcesses = { "upc", "UbisoftConnect", "UplayWebCore", "UplayService" };

        public static bool IsRunning()
        {
            foreach (string name in new[] { "upc", "UbisoftConnect" })
            {
                Process[] list = Process.GetProcessesByName(name);
                foreach (Process p in list) p.Dispose();
                if (list.Length > 0) return true;
            }
            return false;
        }

        public static void Stop(System.Threading.CancellationToken token)
        {
            foreach (string name in AppProcesses)
                foreach (Process p in Process.GetProcessesByName(name))
                    using (p) { try { p.Kill(); } catch (Exception) { } }      // already gone, or not ours to end
            for (int i = 0; i < 30 && IsRunning(); i++) token.WaitHandle.WaitOne(500);
        }

        public static void OpenApp()
        {
            string exe = AppExe();
            if (exe == null) return;
            try { using (Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true })) { } } catch (Exception) { }
        }

        public static string FinishSteps(string title, string gameDir)
        {
            return "The files are in place and Ubisoft Connect has been told where they are. Press Open Ubisoft Connect: it lists " + title +
                   " as installed and checks the files, which takes a few minutes for a big game. If a newer version is out, it downloads only the update.\n\n" +
                   "If it shows Download instead, open the game's page, choose Locate installed game and pick " + gameDir + ".";
        }
    }
}
