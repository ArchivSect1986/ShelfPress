using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ShelfPress
{
    public class SaveFile
    {
        public string Path;      // where it belongs, like Documents/BioShock/SaveGames/a.bsb
        public string Full;      // where it is on this PC
        public long Size;
        public DateTime Time;
    }

    // Finds, packs and restores save games. Places are stored by name (Documents, AppData...),
    // so saves go back to the right spot on a PC with another user name.
    public static class Saves
    {
        public const long Limit = 300000000;      // per game
        static Dictionary<string, string[]> _known;

        static string Base(string token)
        {
            switch (token)
            {
                case "Documents": return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                case "AppData": return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                case "LocalAppData": return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                case "LocalLow": return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
                case "ProgramData": return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                case "Public": return Environment.GetEnvironmentVariable("PUBLIC");
                case "Home": return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                case "SteamUser":
                    string steam = Steam.InstallPath();
                    return steam == null ? null : Path.Combine(steam, "userdata");
            }
            return null;
        }

        static readonly string[] Tokens = { "SteamUser", "Documents", "LocalLow", "LocalAppData", "AppData", "ProgramData", "Public", "Home" };

        static Dictionary<string, string[]> Known()
        {
            if (_known != null) return _known;
            var d = new Dictionary<string, string[]>();
            string f = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SaveLocations.txt");
            if (File.Exists(f))
                foreach (string line in File.ReadAllLines(f, Encoding.UTF8))
                {
                    if (line.StartsWith("#")) continue;
                    string[] bits = line.Split('\t');
                    if (bits.Length < 2) continue;
                    // "500=left4dead": Steam app number and title, either may be empty
                    string[] keys = bits[0].Split('=');
                    if (keys[0] != "") d[keys[0]] = bits.Skip(1).ToArray();
                    if (keys.Length > 1) d["=" + keys[1]] = bits.Skip(1).ToArray();
                }
            return _known = d;
        }

        public static bool HasList { get { return Known().Count > 0; } }

        // Turns a folder the user picked into a stored place. Null when it isn't under a folder every PC has.
        public static string ToPlace(string folder)
        {
            string full = Path.GetFullPath(folder).TrimEnd('\\', '/');
            foreach (string t in Tokens)
            {
                string b = Base(t);
                if (string.IsNullOrEmpty(b)) continue;
                b = Path.GetFullPath(b).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                if (full.StartsWith(b, StringComparison.OrdinalIgnoreCase)) return t + "/" + full.Substring(b.Length).Replace('\\', '/');
            }
            return null;
        }

        public static string ToFull(string place)
        {
            string[] bits = place.Split('/');
            string b = Base(bits[0]);
            if (string.IsNullOrEmpty(b) || bits.Length < 2 || !bits.Skip(1).All(Steam.IsPlainName)) return null;
            return Path.Combine(b, Path.Combine(bits.Skip(1).ToArray()));
        }

        static string Plain(string title) { return new string(title.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()); }

        public static List<SaveFile> Find(string appId, IEnumerable<string> extra, string title = "")
        {
            var places = new List<string>();
            string[] known;
            if (Stores.IsEpic(appId) || Stores.IsGog(appId) || Stores.IsEa(appId) || Stores.IsUbisoft(appId))
            {
                string cloud = Stores.IsEpic(appId) ? Epic.SavePlace(appId) : null;
                if (cloud != null) places.Add(cloud);
                if (Known().TryGetValue("=" + Plain(title), out known)) places.AddRange(known);      // Epic games are looked up by name
            }
            else
            {
                places.Add("SteamUser/*/" + appId);      // Steam Cloud's local copy
                if (Known().TryGetValue(appId, out known)) places.AddRange(known);
            }
            if (extra != null) places.AddRange(extra);

            var found = new Dictionary<string, SaveFile>(StringComparer.OrdinalIgnoreCase);
            foreach (string place in places)
            {
                string[] bits = place.Split('/');
                string b = Base(bits[0]);
                if (string.IsNullOrEmpty(b) || !Directory.Exists(b)) continue;
                foreach (string hit in Expand(b, bits, 1))
                    foreach (string f in File.Exists(hit) ? new[] { hit } : Steam.EnumerateFiles(hit, 12))
                    {
                        try
                        {
                            var i = new FileInfo(f);
                            if (found.ContainsKey(i.FullName)) continue;
                            string rel = i.FullName.Substring(Path.GetFullPath(b).TrimEnd('\\', '/').Length + 1).Replace('\\', '/');
                            found.Add(i.FullName, new SaveFile { Path = bits[0] + "/" + rel, Full = i.FullName, Size = i.Length, Time = i.LastWriteTime });
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
            }
            return found.Values.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // Follows a path that may have * or ? in its parts.
        static IEnumerable<string> Expand(string dir, string[] bits, int i)
        {
            if (i == bits.Length) { yield return dir; yield break; }
            if (bits[i].IndexOfAny(new[] { '*', '?' }) < 0)
            {
                string next = Path.Combine(dir, bits[i]);
                if (Directory.Exists(next)) foreach (string s in Expand(next, bits, i + 1)) yield return s;
                else if (i == bits.Length - 1 && File.Exists(next)) yield return next;
                yield break;
            }
            var rx = new Regex("^" + Regex.Escape(bits[i]).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase);
            string[] dirs, files;
            try { dirs = Directory.GetDirectories(dir); files = i == bits.Length - 1 ? Directory.GetFiles(dir) : new string[0]; }
            catch (Exception) { yield break; }
            foreach (string d in dirs) if (rx.IsMatch(Path.GetFileName(d))) foreach (string s in Expand(d, bits, i + 1)) yield return s;
            foreach (string f in files) if (rx.IsMatch(Path.GetFileName(f))) yield return f;
        }

        public static byte[] Pack(List<SaveFile> files)
        {
            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true, Encoding.UTF8))
                    foreach (SaveFile f in files)
                    {
                        ZipArchiveEntry e = zip.CreateEntry(f.Path, CompressionLevel.Optimal);
                        e.LastWriteTime = f.Time.Year < 1980 ? new DateTime(1980, 1, 1) : f.Time;
                        using (Stream o = e.Open())
                        using (var s = new FileStream(f.Full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) s.CopyTo(o);
                    }
                return ms.ToArray();
            }
        }

        public static string Describe(string zipFile)
        {
            using (ZipArchive zip = ZipFile.OpenRead(zipFile))
                return zip.Entries.Count + (zip.Entries.Count == 1 ? " file" : " files") + ", newest from " +
                       zip.Entries.Max(e => e.LastWriteTime).LocalDateTime.ToString("yyyy-MM-dd");
        }

        // ask(): some of these saves already exist here and are different. True = replace them.
        // Returns false when the saves on this PC were kept.
        public static bool Restore(string zipFile, string game, Func<bool> ask)
        {
            using (ZipArchive zip = ZipFile.OpenRead(zipFile))
            {
                var todo = new List<KeyValuePair<ZipArchiveEntry, string>>();
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    string full = ToFull(e.FullName);
                    if (full == null) throw new InvalidDataException("The save file has an invalid path in it: " + e.FullName);
                    todo.Add(new KeyValuePair<ZipArchiveEntry, string>(e, full));
                }
                List<SaveFile> old = todo.Where(x => File.Exists(x.Value) && Differs(x.Key, x.Value))
                    .Select(x => new SaveFile { Path = x.Key.FullName, Full = x.Value, Time = File.GetLastWriteTime(x.Value) }).ToList();
                if (old.Count > 0)
                {
                    if (!ask()) return false;
                    // never throw away somebody's progress: keep what was here
                    string keep = Path.Combine(Base("Documents"), "ShelfPress", "Old saves");
                    Directory.CreateDirectory(keep);
                    File.WriteAllBytes(Path.Combine(keep, Text.FileName(game) + " " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".zip"), Pack(old));
                }
                foreach (var x in todo)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(x.Value));
                    string tmp = x.Value + ".shelfpress";
                    try
                    {
                        using (Stream s = x.Key.Open())
                        using (var o = new FileStream(tmp, FileMode.Create, FileAccess.Write)) s.CopyTo(o);      // also checks the zip's CRC
                        if (new FileInfo(tmp).Length != x.Key.Length) throw new InvalidDataException("A save file is damaged: " + x.Key.FullName);
                        File.SetLastWriteTime(tmp, x.Key.LastWriteTime.LocalDateTime);
                        if (File.Exists(x.Value)) { File.SetAttributes(x.Value, FileAttributes.Normal); File.Delete(x.Value); }
                        File.Move(tmp, x.Value);
                    }
                    finally { if (File.Exists(tmp)) File.Delete(tmp); }
                }
                return true;
            }
        }

        static bool Differs(ZipArchiveEntry e, string file)
        {
            if (new FileInfo(file).Length != e.Length) return true;
            using (Stream a = e.Open())
            using (var b = new BufferedStream(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
            using (var c = new BufferedStream(a))
            {
                int x;
                while ((x = c.ReadByte()) >= 0) if (x != b.ReadByte()) return true;
                return false;
            }
        }
    }
}
