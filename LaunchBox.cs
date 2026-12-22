using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ShelfPress
{
    // The LaunchBox Games Database: community scans of real retail boxes and discs, plus clear logos and backgrounds.
    // It has no API; LaunchBox publishes the whole database as a free Metadata.zip, updated daily. ShelfPress downloads it
    // when asked, keeps a small index of the PC games' pictures in %AppData%\ShelfPress\LaunchBox\index.txt, and deletes the zip.
    public static class LaunchBoxDb
    {
        public const string ZipUrl = "https://gamesdb.launchbox-app.com/Metadata.zip";
        const string ImageHost = "https://images.launchbox-app.com/";
        static readonly string[] Platforms = { "Windows", "MS-DOS", "Windows 3.X" };
        public static readonly string[] Types = { "Box - Front", "Box - Front - Reconstructed", "Disc", "Clear Logo", "Fanart - Background" };

        public static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShelfPress", "LaunchBox"); } }
        public static string IndexFile { get { return Path.Combine(Folder, "index.txt"); } }

        public static bool Have { get { return File.Exists(IndexFile); } }
        public static DateTime Updated { get { return Have ? File.GetLastWriteTime(IndexFile) : DateTime.MinValue; } }

        // Downloads Metadata.zip and makes the index. progress gets plain text such as "Downloading 40 of 120 MB".
        public static void Update(Action<string> progress)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Directory.CreateDirectory(Folder);
            string zip = Path.Combine(Folder, "Metadata.zip"), part = zip + ".part";
            var req = (HttpWebRequest)WebRequest.Create(ZipUrl);
            req.UserAgent = "ShelfPress";
            req.Timeout = 30000; req.ReadWriteTimeout = 60000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var s = resp.GetResponseStream())
            using (var o = File.Create(part))
            {
                long total = resp.ContentLength, got = 0, said = -1;
                var buf = new byte[1 << 16];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    o.Write(buf, 0, n); got += n;
                    long mb = got >> 20;
                    if (mb != said) { said = mb; progress("Downloading the LaunchBox Games Database: " + mb + (total > 0 ? " of " + (total >> 20) : "") + " MB"); }
                }
            }
            if (File.Exists(zip)) File.Delete(zip);
            File.Move(part, zip);
            progress("Reading the LaunchBox Games Database...");
            BuildIndex(zip);
            try { File.Delete(zip); } catch (Exception) { }
        }

        // Reads Metadata.xml out of the zip and keeps only PC games and the picture types ShelfPress uses.
        public static void BuildIndex(string zip)
        {
            var names = new Dictionary<int, List<string>>();       // database id -> names (main name first)
            var images = new List<string[]>();                     // id, type, region, file
            using (ZipArchive z = ZipFile.OpenRead(zip))
            {
                ZipArchiveEntry e = z.Entries.FirstOrDefault(x => x.Name.Equals("Metadata.xml", StringComparison.OrdinalIgnoreCase));
                if (e == null) throw new InvalidDataException("Metadata.xml isn't in the LaunchBox download.");
                var alt = new List<KeyValuePair<int, string>>();
                var set = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, CheckCharacters = false, IgnoreComments = true, IgnoreWhitespace = true };
                using (Stream st = e.Open())
                using (XmlReader r = XmlReader.Create(st, set))
                {
                    r.MoveToContent();
                    r.Read();
                    while (!r.EOF)
                    {
                        if (r.NodeType != XmlNodeType.Element) { r.Read(); continue; }
                        string kind = r.LocalName;
                        if (kind != "Game" && kind != "GameImage" && kind != "GameAlternateName") { r.Skip(); continue; }
                        XElement x = (XElement)XNode.ReadFrom(r);
                        int id;
                        if (!int.TryParse(V(x, "DatabaseID"), out id)) continue;
                        if (kind == "Game")
                        {
                            if (!Platforms.Contains(V(x, "Platform"))) continue;
                            string name = V(x, "Name");
                            if (name == "") continue;
                            List<string> l;
                            if (!names.TryGetValue(id, out l)) names[id] = l = new List<string>();
                            l.Insert(0, name);
                        }
                        else if (kind == "GameAlternateName") alt.Add(new KeyValuePair<int, string>(id, V(x, "AlternateName")));
                        else
                        {
                            string type = V(x, "Type"), file = V(x, "FileName");
                            if (Types.Contains(type) && file != "" && file.IndexOfAny(new[] { '\t', '\n', '\r' }) < 0)
                                images.Add(new[] { id.ToString(), type, V(x, "Region"), file });
                        }
                    }
                }
                foreach (var a in alt)
                {
                    List<string> l;
                    if (a.Value != "" && names.TryGetValue(a.Key, out l)) l.Add(a.Value);
                }
            }
            var sb = new StringBuilder();
            foreach (var kv in names)
                foreach (string n in kv.Value.Select(Norm).Where(n => n != "").Distinct())
                    sb.Append("G\t").Append(kv.Key).Append('\t').Append(n).Append('\n');
            foreach (string[] i in images)
            {
                int id = int.Parse(i[0]);
                if (names.ContainsKey(id)) sb.Append("I\t").Append(string.Join("\t", i)).Append('\n');
            }
            Directory.CreateDirectory(Folder);
            string tmp = IndexFile + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
            if (File.Exists(IndexFile)) File.Delete(IndexFile);
            File.Move(tmp, IndexFile);
            _ids = null;
        }

        static string V(XElement x, string name)
        {
            XElement c = x.Element(name);
            return c == null ? "" : c.Value.Trim();
        }

        // "The Elder Scrolls V: Skyrim™ Special Edition" -> "elder scrolls v skyrim special edition"
        public static string Norm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder();
            foreach (char c in s.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            {
                if (char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
                sb.Append(char.IsLetterOrDigit(c) ? c : c == '&' ? '+' : ' ');
            }
            var words = sb.ToString().Replace("+", " and ").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (words.Count > 1 && words[0] == "the") words.RemoveAt(0);
            return string.Join(" ", words);
        }

        // ------------------------------------------------------------------ lookups

        static Dictionary<string, int> _ids;
        static Dictionary<int, List<string[]>> _images;

        static void Load()
        {
            if (_ids != null) return;
            var ids = new Dictionary<string, int>();
            var images = new Dictionary<int, List<string[]>>();
            if (Have)
                foreach (string line in File.ReadLines(IndexFile, Encoding.UTF8))
                {
                    string[] f = line.Split('\t');
                    int id;
                    if (f.Length == 3 && f[0] == "G" && int.TryParse(f[1], out id)) { if (!ids.ContainsKey(f[2])) ids[f[2]] = id; }
                    else if (f.Length == 5 && f[0] == "I" && int.TryParse(f[1], out id))
                    {
                        List<string[]> l;
                        if (!images.TryGetValue(id, out l)) images[id] = l = new List<string[]>();
                        l.Add(new[] { f[2], f[3], f[4] });
                    }
                }
            _images = images;
            _ids = ids;
        }

        // The game's database id, trying its full name, then without "(...)" and edition words, then the part before ":" or " - ".
        public static int Find(string name)
        {
            Load();
            int id;
            foreach (string n in Tries(name))
                if (n != "" && _ids.TryGetValue(n, out id)) return id;
            // Steam often shortens names ("Skyrim Special Edition"): take a longer name that ends with it, when only one game does
            string full = Norm(name);
            if (full.Split(' ').Length >= 2)
            {
                var ends = _ids.Where(kv => kv.Key.EndsWith(" " + full)).Select(kv => kv.Value).Distinct().Take(2).ToList();
                if (ends.Count == 1) return ends[0];
            }
            return 0;
        }

        static IEnumerable<string> Tries(string name)
        {
            yield return Norm(name);
            string plain = System.Text.RegularExpressions.Regex.Replace(name ?? "", @"\(.*?\)|\[.*?\]", " ");
            yield return Norm(plain);
            string n = Norm(plain);
            foreach (string tail in new[] { " game of the year edition", " goty edition", " goty", " definitive edition", " complete edition", " enhanced edition", " remastered", " special edition", " gold edition", " deluxe edition", " anniversary edition", " directors cut", " edition" })
                if (n.EndsWith(tail)) { yield return n.Substring(0, n.Length - tail.Length); break; }
            foreach (string sep in new[] { ":", " - " })
            {
                int i = plain.IndexOf(sep, StringComparison.Ordinal);
                if (i > 2) yield return Norm(plain.Substring(0, i));
            }
        }

        // The download address of the best picture of a type: North American first, then World, then no region, then any.
        public static string Image(int id, string type)
        {
            Load();
            List<string[]> l;
            if (id == 0 || !_images.TryGetValue(id, out l)) return null;
            var of = l.Where(x => x[0] == type).ToList();
            if (of.Count == 0) return null;
            string[] best = of.OrderBy(x => RegionRank(x[1])).First();
            return ImageHost + best[2].TrimStart('/');
        }

        static int RegionRank(string r)
        {
            switch (r)
            {
                case "North America": return 0;
                case "United States": return 1;
                case "Canada": return 2;
                case "World": return 3;
                case "": return 4;
                default: return 5;
            }
        }
    }
}
