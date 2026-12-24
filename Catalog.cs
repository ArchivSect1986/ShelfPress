using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace ShelfPress
{
    public class CatalogGame
    {
        public string AppId { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public long Size { get; set; }
        public List<int> Discs { get; set; }
        public int Year { get; set; }          // release year from the Steam store, 0 when not known: puts a collection in order
        public string Requirements { get; set; }   // a collection's games each keep their own, for the inside of the case
        public string Description { get; set; }
        public string Rating { get; set; }         // "ESRB: Rated M (Mature 17+)": a collection's badge shows the highest of its games
    }

    // How far the art on a cover was moved (as a share of its panel) and how much it was zoomed.
    public class ArtPos
    {
        public float X { get; set; }
        public float Y { get; set; }
        public float Zoom { get; set; }
        public ArtPos() { Zoom = 1; }
    }

    // One set of discs, or one USB copy.
    public class CatalogSet
    {
        public string SetId { get; set; }
        public string Name { get; set; }
        public string Made { get; set; }           // yyyy-MM-dd
        public string Media { get; set; }
        public string KeptIn { get; set; }
        public string Notes { get; set; }
        public string Requirements { get; set; }   // minimum system requirements for the back cover: "OS: Windows 7" lines
        public string Description { get; set; }    // the store's short description, for the back cover
        public string Credits { get; set; }        // "Developer  ·  Publisher  ·  2010"
        public string Features { get; set; }       // "Single-player  ·  Controller support  ·  Achievements"
        public string Genres { get; set; }
        public string Rating { get; set; }         // "ESRB: Rated M (Mature 17+)"
        public string Languages { get; set; }
        public bool RequirementsLooked { get; set; }
        public bool Ordered { get; set; }          // the person put the collection's games in their own order
        public bool YearsLooked { get; set; }      // release years looked up once already   // looked up once already (found or not), so opening the cover again doesn't ask the store again
        public string Output { get; set; }         // where the ISOs or the copy were written
        public int Total { get; set; }
        public List<CatalogGame> Games { get; set; }
        public Dictionary<string, string> Checks { get; set; }      // disc number -> "2026-12-19 OK" or "2026-12-19 2 problems"
        public Dictionary<string, ArtPos> Art { get; set; }       // where the art was moved on its covers: "front", "back", "disc"

        public CatalogSet() { Games = new List<CatalogGame>(); Checks = new Dictionary<string, string>(); Art = new Dictionary<string, ArtPos>(); }

        public string CheckText { get { return CheckFor(Enumerable.Range(1, Total).ToList()); } }

        // Only the discs a game is on count for that game.
        public string CheckFor(List<int> discs)
        {
            var done = Checks.Where(c => discs.Select(d => d.ToString()).Contains(c.Key)).ToList();
            var bad = done.Where(c => !c.Value.EndsWith(" OK")).Select(c => c.Key).ToList();
            if (bad.Count > 0) return Total == 1 ? "Problems found" : "Problem on disc " + string.Join(", ", bad);
            if (done.Count == 0) return "Not checked";
            return done.Count >= discs.Count ? "OK " + done.Min(c => c.Value).Substring(0, 10) : done.Count + " of " + discs.Count + " OK";
        }

        public static CatalogSet From(DiscInfo i)
        {
            var s = new CatalogSet { SetId = i.SetId, Name = i.Name, Made = i.Made ?? "", Total = i.Total };
            if (i.Games != null)
                s.Games = i.Games.Select(g => new CatalogGame { AppId = g.AppId, Name = g.Name, Version = g.Version ?? "", Size = g.Size, Discs = g.Discs() }).ToList();
            else
                s.Games.Add(new CatalogGame { AppId = i.AppId, Name = i.Name, Version = i.Version ?? "", Size = i.Size, Discs = Enumerable.Range(1, i.Total).ToList() });
            return s;
        }

        // read() returns a small file from the disc, or null. Discs made before 4.1 don't say their date and version,
        // so those come from the file date and from the store records on Disc 1.
        static CatalogSet From(Func<string, byte[]> read, Func<DateTime> date, out int disc)
        {
            disc = 1;
            byte[] json = read("disc.json");
            if (json == null) return null;
            DiscInfo info = DiscInfo.Parse(Encoding.UTF8.GetString(json));
            disc = info.Number;
            CatalogSet s = From(info);
            if (s.Made == "") s.Made = date().ToString("yyyy-MM-dd");
            foreach (CatalogGame g in s.Games.Where(g => g.Version == ""))
            {
                try
                {
                    byte[] rec = read(Stores.RecordName(g.AppId));
                    if (rec != null) g.Version = Stores.RecordVersion(rec, g.AppId);
                }
                catch (Exception) { }
            }
            return s;
        }

        public static CatalogSet FromFolder(string dir, out int disc)
        {
            string data = Path.Combine(dir, "Data");
            CatalogSet s = From(n => { string f = Path.Combine(data, n); return File.Exists(f) ? File.ReadAllBytes(f) : null; },
                () => File.GetLastWriteTime(Path.Combine(data, "disc.json")), out disc);
            if (s != null) return s;

            // made by hand from a Steam backup
            string sku = Path.Combine(dir, "sku.sis");
            if (!File.Exists(sku)) return null;
            Backup b = Backup.Read(dir);
            using (var sha = SHA256.Create())
                s = new CatalogSet { SetId = Hashing.Hex(sha.ComputeHash(File.ReadAllBytes(sku))).Substring(0, 32), Name = b.Name, Made = File.GetLastWriteTime(sku).ToString("yyyy-MM-dd"), Total = 1 };
            s.Games.Add(new CatalogGame { AppId = b.AppId, Name = b.Name, Version = "", Size = b.Size, Discs = new List<int> { 1 } });
            return s;
        }

        public static CatalogSet FromIso(string iso)
        {
            Dictionary<string, byte[]> files = IsoReader.SmallFiles(iso, "Data");
            int disc;
            return files == null ? null : From(n => { byte[] b; return files.TryGetValue(n, out b) ? b : null; }, () => File.GetLastWriteTime(iso), out disc);
        }
    }

    public class Catalog
    {
        public List<CatalogSet> Sets { get; private set; }
        readonly string _file;

        public Catalog(string file = null)
        {
            _file = file ?? AppFolder.File("catalog.json");
            Sets = Read(_file);
            if (Sets == null)
            {
                // damaged: keep it for a look later, and go on with the copy from the save before
                if (File.Exists(_file)) File.Copy(_file, _file + ".damaged", true);
                Sets = Read(_file + ".bak") ?? new List<CatalogSet>();
            }
        }

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        static List<CatalogSet> Read(string file)
        {
            try
            {
                if (!File.Exists(file)) return null;
                var l = Json().Deserialize<List<CatalogSet>>(File.ReadAllText(file, Encoding.UTF8));
                if (l == null) return null;
                l.RemoveAll(s => s == null || string.IsNullOrEmpty(s.SetId) || s.Games == null);
                foreach (CatalogSet s in l)
                {
                    if (s.Checks == null) s.Checks = new Dictionary<string, string>();
                    foreach (CatalogGame g in s.Games) if (g.Discs == null) g.Discs = new List<int>();
                }
                return l;
            }
            catch (Exception) { return null; }
        }

        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file));
            File.WriteAllText(_file + ".tmp", Json().Serialize(Sets), new UTF8Encoding(false));
            if (File.Exists(_file)) File.Replace(_file + ".tmp", _file, _file + ".bak"); else File.Move(_file + ".tmp", _file);
        }

        public CatalogSet Find(string setId) { return Sets.FirstOrDefault(s => s.SetId == setId); }

        // Adds a set, or fills in what was missing when it is already there. True if it is new.
        public bool Add(CatalogSet s)
        {
            CatalogSet old = Find(s.SetId);
            if (old != null)
            {
                if (string.IsNullOrEmpty(old.Made)) old.Made = s.Made;
                if (string.IsNullOrEmpty(old.Media)) old.Media = s.Media;
                foreach (CatalogGame g in old.Games.Where(g => string.IsNullOrEmpty(g.Version)))
                {
                    CatalogGame n = s.Games.FirstOrDefault(x => x.AppId == g.AppId);
                    if (n != null) g.Version = n.Version;
                }
                Save();
                return false;
            }
            // Made again over the same files: drop the earlier one, unless something was written down about it.
            if (!string.IsNullOrEmpty(s.Output))
                Sets.RemoveAll(x => string.Equals(x.Output, s.Output, StringComparison.OrdinalIgnoreCase) &&
                    string.IsNullOrEmpty(x.KeptIn) && string.IsNullOrEmpty(x.Notes) && x.Checks.Count == 0);
            Sets.Add(s);
            Save();
            return true;
        }

        // "", "Yes", or "Older version" for a game as it is installed now.
        public string Archived(Game g)
        {
            List<CatalogGame> all = Sets.SelectMany(s => s.Games).Where(x => x.AppId == g.AppId).ToList();
            if (all.Count == 0) return "";
            return string.IsNullOrEmpty(g.BuildId) || all.Any(x => string.IsNullOrEmpty(x.Version) || x.Version == g.BuildId) ? "Yes" : "Older version";
        }

        public string ToCsv()
        {
            Func<string, string> q = x => "\"" + (x ?? "").Replace("\"", "\"\"") + "\"";
            var sb = new StringBuilder("Game,Store,Set,Disc,Discs in set,Size (GB),Version,Made,Disc type,Kept in,Last check,Notes\r\n");
            foreach (CatalogSet s in Sets)
                foreach (CatalogGame g in s.Games)
                    sb.Append(string.Join(",", new[]
                    {
                        q(g.Name), q(Stores.Name(g.AppId)), q(s.Name), q(Text.Discs(g.Discs)), s.Total.ToString(),
                        (g.Size / 1e9).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), q(g.Version), q(s.Made), q(s.Media), q(s.KeptIn), q(s.CheckFor(g.Discs)), q(s.Notes)
                    })).Append("\r\n");
            return sb.ToString();
        }
    }

    // Reads the small files of one folder straight out of an ISO made by ShelfPress, without mounting it.
    public static class IsoReader
    {
        public static Dictionary<string, byte[]> SmallFiles(string iso, string folder)
        {
            try
            {
                using (var fs = new FileStream(iso, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    for (int i = 16; i < 32; i++)
                    {
                        byte[] v = At(fs, i, IsoWriter.Sector);
                        if (v[0] == 255 || Encoding.ASCII.GetString(v, 1, 5) != "CD001") return null;
                        if (v[0] != 2 || v[88] != 0x25 || v[89] != 0x2F) continue;      // Joliet, for the real names
                        Item dir = List(fs, BitConverter.ToUInt32(v, 158), BitConverter.ToUInt32(v, 166)).FirstOrDefault(x => x.Dir && x.Name == folder);
                        if (dir == null) return null;
                        return List(fs, dir.Lba, dir.Size).Where(x => !x.Dir && x.Size <= 4000000 && (x.Name.EndsWith(".json") || x.Name.EndsWith(".acf")))
                            .ToDictionary(x => x.Name, x => At(fs, x.Lba, (int)x.Size));
                    }
                }
            }
            catch (Exception) { }
            return null;
        }

        class Item { public string Name; public uint Lba, Size; public bool Dir; }

        static byte[] At(FileStream fs, long sector, int size)
        {
            var b = new byte[size];
            fs.Position = sector * IsoWriter.Sector;
            int n, at = 0;
            while (at < size && (n = fs.Read(b, at, size - at)) > 0) at += n;
            if (at < size) throw new EndOfStreamException();
            return b;
        }

        static List<Item> List(FileStream fs, uint lba, uint size)
        {
            var l = new List<Item>();
            if (size > 4000000) return l;
            byte[] d = At(fs, lba, (int)size);
            int p = 0;
            while (p < d.Length)
            {
                int len = d[p];
                if (len == 0) { p = (p / IsoWriter.Sector + 1) * IsoWriter.Sector; continue; }
                int n = d[p + 32];
                if (n > 1)
                {
                    string name = Encoding.BigEndianUnicode.GetString(d, p + 33, n);
                    int semi = name.IndexOf(';');
                    l.Add(new Item { Name = semi < 0 ? name : name.Substring(0, semi), Lba = BitConverter.ToUInt32(d, p + 2), Size = BitConverter.ToUInt32(d, p + 10), Dir = (d[p + 25] & 2) != 0 });
                }
                p += len;
            }
            return l;
        }
    }
}
