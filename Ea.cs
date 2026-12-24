using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Xml.Linq;
using Microsoft.Win32;

namespace ShelfPress
{
    // EA app games. An EA game is a plain folder with EA's install script in it (__Installer\installerdata.xml), which names
    // the game and its content IDs. The EA app's own list of installed games is kept in its own scrambled files, which
    // ShelfPress can't write. But when the person presses Download on a game in the EA app and picks the folder the game is
    // already in, the EA app checks the files that are there, re-runs the game's touch-up installer and marks it installed
    // within seconds instead of downloading it. So Setup puts the folder back and then asks the person to do just that.
    // ShelfPress knows an EA game as "a" + its first numeric content ID.
    public static class Ea
    {
        public static bool IsEa(string id) { return id != null && id.Length > 1 && id[0] == 'a' && id.Skip(1).All(c => c >= '0' && c <= '9'); }

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        public class Script { public string Title, Version, Id; public List<string> ContentIds = new List<string>(); }

        // The game's __Installer\installerdata.xml, or null.
        public static Script ReadScript(string dir)
        {
            try
            {
                string f = Path.Combine(dir, "__Installer", "installerdata.xml");
                if (!File.Exists(f)) return null;
                XDocument x;
                using (var r = System.Xml.XmlReader.Create(f, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore })) x = XDocument.Load(r);
                XElement root = x.Root;
                if (root == null) return null;
                var s = new Script { Version = (string)root.Attribute("gameVersion") ?? "" };
                XElement ids = root.Element("contentIDs");
                if (ids != null) s.ContentIds = ids.Elements("contentID").Select(e => e.Value.Trim()).Where(v => v != "").ToList();
                string first = s.ContentIds.FirstOrDefault(v => v.All(char.IsDigit));
                if (first == null) return null;
                s.Id = "a" + first;
                // the English title, otherwise the first one
                var infos = root.Descendants("localeInfo").ToList();
                XElement info = infos.FirstOrDefault(e => (string)e.Attribute("locale") == "en_US") ?? infos.FirstOrDefault();
                s.Title = info == null ? null : ((string)info.Element("title") ?? "").Trim();
                if (string.IsNullOrEmpty(s.Title)) s.Title = Path.GetFileName(dir);
                return s;
            }
            catch (Exception) { return null; }
        }

        // ------------------------------------------------------------------ finding installed games

        // "EA Games" folders: from EA's registry entries, then one on each fixed drive and under Program Files.
        public static List<string> Roots()
        {
            var roots = new List<string>();
            Action<string> add = p =>
            {
                if (string.IsNullOrEmpty(p)) return;
                p = p.TrimEnd('\\', '/');
                if (p.Length > 0 && Directory.Exists(p) && !roots.Contains(p, StringComparer.OrdinalIgnoreCase)) roots.Add(p);
            };
            try
            {
                using (RegistryKey hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                using (RegistryKey ea = hk.OpenSubKey(@"SOFTWARE\EA Games"))
                    if (ea != null)
                        foreach (string name in ea.GetSubKeyNames())
                            using (RegistryKey k = ea.OpenSubKey(name))
                            {
                                string dir = k == null ? null : Convert.ToString(k.GetValue("Install Dir") ?? "");
                                if (!string.IsNullOrEmpty(dir)) add(Path.GetDirectoryName(dir.TrimEnd('\\', '/')));
                            }
            }
            catch (Exception) { }
            foreach (DriveInfo d in DriveInfo.GetDrives())
                try { if (d.DriveType == DriveType.Fixed && d.IsReady) add(Path.Combine(d.Name, "EA Games")); } catch (Exception) { }
            foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                try { add(Path.Combine(Environment.GetFolderPath(f), "EA Games")); } catch (Exception) { }
            return roots;
        }

        static readonly Dictionary<string, string> _found = new Dictionary<string, string>();

        public static List<Game> Scan(Action<string> log)
        {
            var games = new List<Game>();
            var seen = new HashSet<string>();
            foreach (string root in Roots())
            {
                string[] dirs;
                try { dirs = Directory.GetDirectories(root); } catch (Exception) { continue; }
                foreach (string dir in dirs)
                {
                    Script s = ReadScript(dir);
                    if (s == null || !seen.Add(s.Id)) continue;
                    string folder = Path.GetFileName(dir);
                    if (!Steam.IsPlainName(folder)) { log(s.Title + " was skipped: its folder name has characters ShelfPress can't put on a disc."); continue; }
                    long n = 0;
                    foreach (string f in Steam.EnumerateFiles(dir, 40)) try { n += new FileInfo(f).Length; } catch (Exception) { }
                    lock (_found) _found[s.Id] = dir;
                    games.Add(new Game { AppId = s.Id, Name = s.Title, InstallDir = folder, EaDir = dir, BuildId = s.Version, Installed = true, StateFlags = 4, Size = n });
                }
            }
            return games;
        }

        // Where the game is on this PC: in an EA Games folder, found by its content ID. Null when it isn't there.
        public static string InstalledDir(string appId)
        {
            lock (_found) { string d; if (_found.TryGetValue(appId, out d) && Directory.Exists(d)) return d; }
            foreach (string root in Roots())
            {
                string[] dirs;
                try { dirs = Directory.GetDirectories(root); } catch (Exception) { continue; }
                foreach (string dir in dirs)
                {
                    Script s = ReadScript(dir);
                    if (s != null && s.Id == appId) return dir;
                }
            }
            return null;
        }

        public static bool IsInstalled(string appId) { return InstalledDir(appId) != null; }

        // ------------------------------------------------------------------ the record on the disc

        public static byte[] Record(Game g)
        {
            Script s = ReadScript(g.EaDir);
            if (s == null) throw new IOException("EA's install script is missing from " + g.EaDir);
            var rec = new Dictionary<string, object>
            {
                { "id", s.Id }, { "title", s.Title }, { "version", s.Version }, { "folder", g.InstallDir }, { "path", g.EaDir },
                { "contentIds", s.ContentIds.ToArray() }
            };
            return new UTF8Encoding(false).GetBytes(Json().Serialize(rec));
        }

        static Dictionary<string, object> Parse(byte[] data, string appId)
        {
            var d = Json().DeserializeObject(Encoding.UTF8.GetString(data)) as Dictionary<string, object>;
            if (d == null || Convert.ToString(d.ContainsKey("id") ? d["id"] : "") != appId) throw new InvalidDataException("The EA record on the disc is damaged.");
            return d;
        }

        public static void CheckRecord(byte[] data, string appId) { Parse(data, appId); }

        public static string RecordVersion(byte[] data, string appId)
        {
            Dictionary<string, object> d = Parse(data, appId);
            return d.ContainsKey("version") ? Convert.ToString(d["version"]) : "";
        }

        public static string Title(byte[] data, string appId)
        {
            Dictionary<string, object> d = Parse(data, appId);
            return d.ContainsKey("title") ? Convert.ToString(d["title"]) : "";
        }

        // Folders to offer in Setup: the EA Games folder the game came from, other EA Games folders, then one on each drive.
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
            try
            {
                Dictionary<string, object> d = Parse(record, appId);
                string old = d.ContainsKey("path") ? Convert.ToString(d["path"]) : "";
                if (old != "") add(Path.GetDirectoryName(old.TrimEnd('\\', '/')));
            }
            catch (Exception) { }
            foreach (string r in Roots()) add(r);
            foreach (DriveInfo dr in DriveInfo.GetDrives())
                try { if (dr.DriveType == DriveType.Fixed && dr.IsReady && dr.Name.Length == 3) add(Path.Combine(dr.Name, "EA Games")); } catch (Exception) { }
            return list;
        }

        // The EA app, when it is installed: Setup opens it for the last step.
        public static string AppExe()
        {
            foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                string dir = Path.Combine(Environment.GetFolderPath(f), "Electronic Arts", "EA Desktop", "EA Desktop");
                foreach (string exe in new[] { "EALauncher.exe", "EADesktop.exe" })
                    if (File.Exists(Path.Combine(dir, exe))) return Path.Combine(dir, exe);
            }
            return null;
        }

        // The EA app's own processes. EABackgroundService is a Windows service and is left alone.
        static readonly string[] AppProcesses = { "EADesktop", "EALauncher", "EACefSubProcess", "EALocalHostSvc" };

        public static bool IsRunning()
        {
            foreach (string name in new[] { "EADesktop", "EALauncher" })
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

        // What to do in the EA app to finish, for Setup's last screen.
        public static string FinishSteps(string title, string place)
        {
            return "The files are in place. Press Open the EA app, then:\n\n" +
                   "1. Find " + title + " in your library and press Download.\n" +
                   "2. Pick " + place + " as the install location.\n\n" +
                   "The EA app checks the files that are already there and finishes in a few seconds, without downloading the game.";
        }
    }
}
