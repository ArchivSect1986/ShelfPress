using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace ShelfPress
{
    public class DiscFile
    {
        public string Name { get; set; }
        public long Size { get; set; }
        public string Sha256 { get; set; }
        public int Disc { get; set; }          // only used in a collection
    }

    // Data\disc.json on every disc
    public class DiscInfo
    {
        public int Format { get; set; }
        public string SetId { get; set; }
        public int Number { get; set; }
        public int Total { get; set; }
        public string AppId { get; set; }
        public string Name { get; set; }
        public string InstallDir { get; set; }         // set when the discs hold the game's own files, null for a Steam backup
        public long Size { get; set; }                 // all discs together
        public List<DiscFile> Files { get; set; }      // what is on this disc
        public List<GameEntry> Games { get; set; }     // set for a collection: every game, and where its parts are

        public string Made { get; set; }               // these two from 4.1 on
        public string Version { get; set; }
        public List<DiscFile> Extras { get; set; }     // Setup, saves and the other small files (discs from 3.3 on)

        public static DiscInfo Load(string root)
        {
            string f = Path.Combine(root, "Data", "disc.json");
            return File.Exists(f) ? Parse(File.ReadAllText(f, Encoding.UTF8)) : null;
        }

        public static DiscInfo Parse(string json)
        {
            var d = new JavaScriptSerializer().Deserialize<DiscInfo>(json);
            if (d == null || d.Format < 2 || d.Format > 4 || (d.Format == 4) != (d.Games != null) || (d.Format == 3) != (d.InstallDir != null) ||
                (d.InstallDir != null && !Steam.IsPlainName(d.InstallDir)) || !Stores.IsId(d.AppId) || d.SetId == null || !Regex.IsMatch(d.SetId, "^[0-9a-f]{32}$") ||
                d.Number < 1 || d.Total < d.Number || d.Files == null || d.Files.Any(p => !Steam.IsPlainName(p.Name)) ||
                (d.Games != null && (d.Games.Count == 0 || d.Games.Any(g => !Stores.IsId(g.AppId) || !Steam.IsPlainName(g.InstallDir) || g.Parts == null ||
                    g.Parts.Count == 0 || g.Parts.Any(p => !Steam.IsPlainName(p.Name) || p.Disc < 1 || p.Disc > d.Total)))))
                throw new InvalidDataException("The disc's information file is damaged.");
            return d;
        }
    }

    public class Media
    {
        public string Name;
        public long Bytes;
        public override string ToString() { return Name; }

        // The real size of each disc in 2 KB sectors, as TargetFill Pro and ArchivSector-OD use them: for DVD the smaller of
        // + and -, so an image fits both, and for Blu-ray the whole disc with no spare area. ShelfPress's Burn writes these
        // itself with ArchivSector-OD's writer, as ImgBurn can. The choice is saved by name, so the order can change.
        public static readonly Media[] All = Features.OwnBurner ? Full : Features.RecoveryAndFill ? WithCd : Windows;

        // With ShelfPress's own burner (1.5 on): the whole disc.
        static Media[] Full
        {
            get
            {
                return new[]
                {
                    new Media { Name = "One ISO, any size", Bytes = 0 },
                    new Media { Name = "CD-R 700 MB", Bytes = 736960512 },
                    new Media { Name = "DVD 4.7 GB", Bytes = 4700372992 },
                    new Media { Name = "DVD DL 8.5 GB", Bytes = 8543666176 },
                    new Media { Name = "BD-R 25 GB", Bytes = 25025314816 },
                    new Media { Name = "BD-R DL 50 GB", Bytes = 50050629632 },
                    new Media { Name = "BD-R XL 100 GB", Bytes = 100103356416 },
                    new Media { Name = "BD-R XL 128 GB", Bytes = 128001769472 }
                };
            }
        }

        // Burning with Windows (before 1.5): Windows keeps spare room on a Blu-ray, so these are 1.2's sizes.
        static Media[] Windows
        {
            get
            {
                return new[]
                {
                    new Media { Name = "One ISO, any size", Bytes = 0 },
                    new Media { Name = "DVD 4.7 GB", Bytes = 4700000000 },
                    new Media { Name = "DVD DL 8.5 GB", Bytes = 8540000000 },
                    new Media { Name = "BD-R 25 GB", Bytes = 24200000000 },
                    new Media { Name = "BD-R DL 50 GB", Bytes = 48400000000 },
                    new Media { Name = "BD-R XL 100 GB", Bytes = 96800000000 },
                    new Media { Name = "BD-R XL 128 GB", Bytes = 123600000000 }
                };
            }
        }

        // 1.4: CD-Rs come with Fill each disc.
        static Media[] WithCd { get { var l = new System.Collections.Generic.List<Media>(Windows); l.Insert(1, new Media { Name = "CD-R 700 MB", Bytes = 736960512 }); return l.ToArray(); } }

        // The saved choice: by name from 1.3 on; before that it was the position in 1.2's list.
        public static int IndexOf(string name, int oldIndex)
        {
            int i = Array.FindIndex(All, m => m.Name == name);
            if (i >= 0) return i;
            string[] old12 = { "One ISO, any size", "DVD 4.7 GB", "DVD DL 8.5 GB", "BD-R 25 GB", "BD-R DL 50 GB", "BD-R XL 100 GB", "BD-R XL 128 GB" };
            if (oldIndex >= 0 && oldIndex < old12.Length) return Array.FindIndex(All, m => m.Name == old12[oldIndex]);
            return 0;
        }
    }

    public static class Hashing
    {
        public static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }

        // Copies exactly size bytes and returns their SHA-256.
        public static string Copy(Stream from, long size, Action<byte[], int> to, Action<int> bytes, CancellationToken cancel)
        {
            using (var sha = SHA256.Create())
            {
                var buf = new byte[1 << 20];
                while (size > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    int n = from.Read(buf, 0, (int)Math.Min(size, buf.Length));
                    if (n <= 0) throw new EndOfStreamException("A file ended too early.");
                    sha.TransformBlock(buf, 0, n, null, 0);
                    to(buf, n);
                    bytes(n);
                    size -= n;
                }
                sha.TransformFinalBlock(buf, 0, 0);
                return Hex(sha.Hash);
            }
        }

        public static Action<int> Percent(long total, Action<int> report)
        {
            long done = 0;
            int last = -1;
            return n =>
            {
                done += n;
                int p = total == 0 ? 100 : (int)Math.Min(100, done * 100 / total);
                if (p != last) { last = p; report(p); }
            };
        }
    }

    // ---------------------------------------------------------------- making the ISOs

    public class BuildOptions
    {
        public string Output;
        public long DiscBytes;     // 0 = no limit
        public bool ToFolder;      // plain files instead of ISOs, for a USB stick
        public bool Verify;
        public bool Overwrite;
        public string SetupExe;    // this program, copied to the disc as Setup.exe
        public string ArtFile;     // may be null
        public byte[] Art;         // the same as a finished JPG, or null
        public string IconFile;    // may be null
        public byte[] Banner, Icon;        // a collection's own picture and disc icon, or null
        public byte[] Hero, Logo, Music;   // Setup's background picture, the logo on it and its music, or null
        public string MusicExt = ".mp3";
        public CatalogSet Result;  // filled in by the builder, for the catalog
        public Func<Game, byte[]> Saves;   // the game's save files as a zip, or null
        public int Recovery;       // percent of recovery data after each part, 0 for none
        public bool Fill;          // fill every disc to the edge: extra recovery data on a disc with room, the rest blank padding
    }

    public static class DiscBuilder
    {
        public const long Tail = 1000000;            // folder tables, disc.json and run-out
        const long MaxFile = 4294000000;      // ISO 9660 limit

        // The rest of a disc as blank padding after the data, so the disc is written out to its edge.
        public static void FillEnd(OpenDisc d, BuildOptions o)
        {
            if (o.DiscBytes <= 0) return;
            long left = o.DiscBytes - Tail - d.Iso.Length - (4L << 20);
            DiscSpanner.Pad(d.Iso, left, "end");
        }

        public static string TargetFolder(Game g, string output, bool toFolder = false)
        {
            return Path.Combine(output, Text.FileName(g.Name) + (toFolder ? " - Setup" : Stores.IsEpic(g.AppId) ? " (Epic)" : Stores.IsGog(g.AppId) ? " (GOG)" : Stores.IsEa(g.AppId) ? " (EA)" : Stores.IsUbisoft(g.AppId) ? " (Ubisoft)" : " (" + g.AppId + ")"));
        }

        // Whole files only, biggest first into the first disc with room, so every disc holds complete Steam backup files.
        public static List<List<FileInfo>> Plan(List<FileInfo> files, long disc, long firstDiscExtra)
        {
            var discs = new List<List<FileInfo>> { new List<FileInfo>() };
            var room = new List<long> { disc == 0 ? long.MaxValue : disc - Tail - firstDiscExtra };
            foreach (FileInfo f in files.OrderByDescending(x => x.Name == "sku.sis").ThenByDescending(x => x.Length))
            {
                long need = Round(f.Length);
                if (f.Length > MaxFile) throw new IOException(f.Name + " is over 4 GB, which an ISO can't hold.");
                int i = room.FindIndex(r => r >= need);
                if (i < 0)
                {
                    if (need > disc - Tail) throw new IOException(f.Name + " is " + Text.Size(f.Length) + ", too big for this disc type.");
                    discs.Add(new List<FileInfo>());
                    room.Add(disc - Tail - firstDiscExtra);
                    i = discs.Count - 1;
                    if (room[i] < need) throw new IOException(f.Name + " is too big for this disc type.");
                }
                discs[i].Add(f);
                room[i] -= need;
            }
            return discs.Select(d => d.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList()).ToList();
        }

        static long Round(long n) { return (n + IsoWriter.Sector - 1) / IsoWriter.Sector * IsoWriter.Sector; }

        public static string[] Build(Game g, BuildOptions o, Action<string, int> progress, Action<string> log, CancellationToken cancel)
        {
            if (!g.CanMake) throw new InvalidOperationException("The game isn't fully installed and has no complete Steam backup.");
            return Place(g.Name, TargetFolder(g, o.Output, o.ToFolder), new[] { g.Ready ? g.Backup.Folder : g.Folder }, o, log,
                work => g.Ready ? FromBackup(g, o, work, progress, cancel) : FromFiles(g, o, work, progress, cancel));
        }

        // Writes into a .partial folder and swaps it in when everything worked.
        public static string[] Place(string name, string target, IEnumerable<string> sources, BuildOptions o, Action<string> log, Func<string, List<string>> write)
        {
            if (Directory.Exists(target) && !o.Overwrite) throw new IOException("This folder already exists: " + target);
            if (Directory.Exists(target) && o.ToFolder && !File.Exists(Path.Combine(target, "Data", "disc.json")))
                throw new IOException(target + " wasn't made by ShelfPress, so it was left alone. Move or rename it first.");
            string full = Path.GetFullPath(target).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            foreach (string folder in sources)
            {
                string source = Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                if (full.StartsWith(source, StringComparison.OrdinalIgnoreCase) || source.StartsWith(full, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Save to somewhere other than the game's own folder.");
            }

            string work = target + ".partial";
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(work);
            try
            {
                List<string> isos = write(work);

                if (Directory.Exists(target))
                {
                    string old = target + ".old";
                    if (Directory.Exists(old)) Directory.Delete(old, true);
                    Directory.Move(target, old);
                    try { Directory.Move(work, target); }
                    catch (Exception) { Directory.Move(old, target); throw; }
                    Directory.Delete(old, true);
                }
                else Directory.Move(work, target);
                if (o.Result != null) o.Result.Output = target;
                if (o.ToFolder)
                {
                    log(name + ": copied to " + target);
                    return new[] { target };
                }
                string[] made = isos.Select(f => Path.Combine(target, Path.GetFileName(f))).ToArray();
                log(name + ": done, " + made.Length + (made.Length == 1 ? " ISO, " : " ISOs, ") + Text.Size(made.Sum(f => new FileInfo(f).Length)));
                return made;
            }
            finally { TryDelete(work); }
        }

        static List<string> FromBackup(Game g, BuildOptions o, string work, Action<string, int> progress, CancellationToken cancel)
        {
            // read again, in case Steam or the user changed the folder since the list was made
            Backup backup = Backup.Read(g.Backup.Folder);
            if (backup.Problem != null || backup.AppId != g.AppId) throw new IOException("The Steam backup changed. Press Rescan and try again.");
            Dictionary<string, byte[]> first = StartFiles(o, ReadMe(g, o));
            AddSaves(first, g, o);
            List<List<FileInfo>> plan = Plan(backup.Files, o.DiscBytes, first.Values.Sum(b => Round(b.Length)));
            string setId = Guid.NewGuid().ToString("N"), name = Text.FileName(g.Name);
            var isos = new List<string>();
            Action<int> count = Hashing.Percent(backup.Size, p => progress("Writing", p));
            Action<int> check = Hashing.Percent(backup.Size, p => progress("Verifying", p));
            for (int i = 0; i < plan.Count; i++)
            {
                string iso = o.ToFolder ? work : Path.Combine(work, plan.Count == 1 ? name + ".iso" : name + " - Disc " + (i + 1) + " of " + plan.Count + ".iso");
                isos.Add(iso);
                var info = new DiscInfo
                {
                    Format = 2, SetId = setId, Number = i + 1, Total = plan.Count, AppId = g.AppId, Name = g.Name,
                    Size = backup.Size, Files = new List<DiscFile>(), Made = DateTime.Now.ToString("yyyy-MM-dd")
                };
                var entries = new List<DiscWriter.Entry>();
                using (DiscWriter w = o.ToFolder ? (DiscWriter)new FolderWriter(iso) : new IsoWriter(iso))
                {
                    w.Add("autorun.inf", AutoRun(g.Name, i + 1, plan.Count, first.ContainsKey("game.ico")));
                    if (i == 0) foreach (var kv in first) w.Add(kv.Key, kv.Value);
                    else if (first.ContainsKey("game.ico")) w.Add("game.ico", first["game.ico"]);
                    foreach (FileInfo f in plan[i])
                        using (var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                        {
                            if (fs.Length != f.Length) throw new IOException(f.Name + " changed while it was being read.");
                            entries.Add(w.Begin(f.Name));
                            string sha = Hashing.Copy(fs, f.Length, (b, n) => w.Write(b, 0, n), count, cancel);
                            w.End();
                            info.Files.Add(new DiscFile { Name = f.Name, Size = f.Length, Sha256 = sha });
                        }
                    o.Result = CatalogSet.From(info);
                    info.Extras = w.Added.ToList();
                    w.Add("Data/disc.json", Utf8(new JavaScriptSerializer().Serialize(info)));
                    w.Finish(Label(g.Name, i + 1, plan.Count));
                }
                if (o.DiscBytes > 0 && new FileInfo(iso).Length > o.DiscBytes) throw new IOException("A disc came out too big.");
                if (o.Verify) CheckIso(iso, info, entries, check, cancel);
            }
            return isos;
        }

        // Straight from the installed game: no Steam backup needed.
        static List<string> FromFiles(Game g, BuildOptions o, string work, Action<string, int> progress, CancellationToken cancel)
        {
            var made = new List<OpenDisc>();
            try
            {
                byte[] manifest = Stores.Record(g);
                var folder = new GameFolder(g, cancel);
                long size = folder.Size;
                Dictionary<string, byte[]> first = StartFiles(o, ReadMe(g, o));
                first.Add("Data/" + Stores.RecordName(g.AppId), manifest);
                AddSaves(first, g, o);
                string setId = Guid.NewGuid().ToString("N"), name = Text.FileName(g.Name);
                Func<int, OpenDisc> newDisc = number =>
                {
                    var d = new OpenDisc
                    {
                        Iso = o.ToFolder ? (DiscWriter)new FolderWriter(work) : new IsoWriter(Path.Combine(work, "disc" + number + ".iso")),
                        Info = new DiscInfo
                        {
                            Format = 3, SetId = setId, Number = number, AppId = g.AppId, Name = g.Name, InstallDir = g.InstallDir,
                            Size = size, Files = new List<DiscFile>(), Made = DateTime.Now.ToString("yyyy-MM-dd"), Version = g.BuildId
                        }
                    };
                    made.Add(d);
                    if (number == 1) foreach (var kv in first) d.Iso.Add(kv.Key, kv.Value);
                    else if (first.ContainsKey("game.ico")) d.Iso.Add("game.ico", first["game.ico"]);
                    return d;
                };
                var span = new DiscSpanner(newDisc, o.DiscBytes, g.AppId + ".tar", o.Recovery, o.Fill && !o.ToFolder, folder.TarSizeLimit);
                folder.WriteTo(span, Hashing.Percent(size, p => progress("Writing", p)), cancel);
                span.EndPart();
                Stores.CheckUnchanged(g, manifest);

                // The number of discs is only known now, so every disc gets its last files at the end.
                int total = made.Count;
                var isos = new List<string>();
                foreach (OpenDisc d in made)
                {
                    d.Info.Total = total;
                    if (o.Fill && !o.ToFolder) FillEnd(d, o);
                    d.Iso.Add("autorun.inf", AutoRun(g.Name, d.Info.Number, total, first.ContainsKey("game.ico")));
                    o.Result = CatalogSet.From(d.Info);
                    d.Info.Extras = d.Iso.Added.ToList();
                    d.Iso.Add("Data/disc.json", Utf8(new JavaScriptSerializer().Serialize(d.Info)));
                    d.Iso.Finish(Label(g.Name, d.Info.Number, total));
                    if (o.DiscBytes > 0 && new FileInfo(d.Iso.Path).Length > o.DiscBytes) throw new IOException("A disc came out too big.");
                    if (o.ToFolder) { isos.Add(work); continue; }
                    string iso = Path.Combine(work, total == 1 ? name + ".iso" : name + " - Disc " + d.Info.Number + " of " + total + ".iso");
                    File.Move(d.Iso.Path, iso);
                    isos.Add(iso);
                }
                if (o.Verify)
                {
                    Action<int> check = Hashing.Percent(made.Sum(d => d.Info.Files.Sum(f => f.Size)), p => progress("Verifying", p));
                    for (int i = 0; i < made.Count; i++) CheckIso(isos[i], made[i].Info, made[i].Entries, check, cancel);
                }
                return isos;
            }
            finally { foreach (OpenDisc d in made) d.Iso.Dispose(); }
        }

        // Reads everything back, from the ISO or from the folder.
        public static void CheckIso(string path, DiscInfo info, List<DiscWriter.Entry> entries, Action<int> count, CancellationToken cancel)
        {
            bool folder = Directory.Exists(path);
            for (int k = 0; k < entries.Count; k++)
            {
                string file = folder ? Path.Combine(path, entries[k].Dir, entries[k].Name) : path;
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                {
                    if (!folder) fs.Position = entries[k].Lba * IsoWriter.Sector;
                    if (Hashing.Copy(fs, info.Files[k].Size, (b, n) => { }, count, cancel) != info.Files[k].Sha256)
                        throw new InvalidDataException("Verify failed on " + info.Files[k].Name + ".");
                }
            }
        }

        public static Dictionary<string, byte[]> StartFiles(BuildOptions o, string readme)
        {
            var d = new Dictionary<string, byte[]> { { "Setup.exe", File.ReadAllBytes(o.SetupExe) } };
            if (File.Exists(o.SetupExe + ".config")) d.Add("Setup.exe.config", File.ReadAllBytes(o.SetupExe + ".config"));
            d.Add("README.txt", Utf8(readme));
            if (o.Icon != null) d.Add("game.ico", o.Icon);
            else if (o.IconFile != null) d.Add("game.ico", File.ReadAllBytes(o.IconFile));
            if (o.Banner != null) d.Add("Data/banner.jpg", o.Banner);
            if (o.Hero != null) d.Add("Data/hero.jpg", o.Hero);
            if (o.Logo != null) d.Add("Data/logo.png", o.Logo);
            if (o.Music != null) d.Add("Data/music" + o.MusicExt, o.Music);
            if (o.Art != null) d.Add("Data/header.jpg", o.Art);
            else if (o.ArtFile != null) d.Add("Data/header.jpg", File.ReadAllBytes(o.ArtFile));
            return d;
        }

        public static void AddSaves(Dictionary<string, byte[]> first, Game g, BuildOptions o)
        {
            byte[] zip = o.Saves == null ? null : o.Saves(g);
            if (zip != null) first.Add("Data/saves_" + g.AppId + ".zip", zip);
        }

        public const string SavesNote = "SAVE GAMES\r\nSaves that were found are in Data\\saves_(app number).zip. Setup puts them back, or unzip them yourself:\r\n" +
            "the first folder in the zip says where they go (Documents, AppData, LocalAppData, SteamUser = Steam\\userdata).\r\n";

        static string ReadMe(Game g, BuildOptions o)
        {
            var text = new List<string>
            {
                g.Name + "  (Steam app " + g.AppId + ")", "",
                "Run Setup.exe" + (o.ToFolder ? "" : " on Disc 1") + " to install. You need Steam, signed in to the account that owns the game.", "",
                "TO INSTALL WITHOUT SETUP"
            };
            if (Stores.IsEpic(g.AppId))
            {
                text[0] = g.Name + "  (Epic Games)";
                text[2] = "Run Setup.exe" + (o.ToFolder ? "" : " on Disc 1") + " to install. You need the Epic Games Launcher, signed in to the account that owns the game.";
                text.AddRange(new[]
                {
                    "1. Copy every " + g.AppId + ".tar.001, .002 and so on from the Data folder" + (o.ToFolder ? "" : " of each disc") + " into one folder.",
                    "2. Open the .001 file with 7-Zip and extract the \"" + g.InstallDir + "\" folder to where you keep your Epic games.",
                    "3. In the Epic launcher, press Install on the game and choose that same place. It finds the files and checks them.", ""
                });
            }
            else if (Stores.IsUbisoft(g.AppId))
            {
                text[0] = g.Name + "  (Ubisoft Connect)";
                text[2] = "Run Setup.exe" + (o.ToFolder ? "" : " on Disc 1") + " to install. You need Ubisoft Connect and the Ubisoft account that owns the game.";
                text.AddRange(new[]
                {
                    "1. Copy every " + g.AppId + ".tar.001, .002 and so on from the Data folder" + (o.ToFolder ? "" : " of each disc") + " into one folder.",
                    "2. Open the .001 file with 7-Zip and extract the \"" + g.InstallDir + "\" folder to where you keep your Ubisoft games.",
                    "3. In Ubisoft Connect, open the game's page and choose Locate installed game, then pick that folder. It checks the files.", ""
                });
            }
            else if (Stores.IsEa(g.AppId))
            {
                text[0] = g.Name + "  (EA app)";
                text[2] = "Run Setup.exe" + (o.ToFolder ? "" : " on Disc 1") + " to install. You need the EA app and the EA account that owns the game.";
                text.AddRange(new[]
                {
                    "1. Copy every " + g.AppId + ".tar.001, .002 and so on from the Data folder" + (o.ToFolder ? "" : " of each disc") + " into one folder.",
                    "2. Open the .001 file with 7-Zip and extract the \"" + g.InstallDir + "\" folder into your EA Games folder.",
                    "3. In the EA app, press Download on the game and pick that EA Games folder. It checks the files and finishes in seconds.", ""
                });
            }
            else if (Stores.IsGog(g.AppId))
            {
                text[0] = g.Name + "  (GOG)";
                text[2] = "Run Setup.exe" + (o.ToFolder ? "" : " on Disc 1") + " to install. GOG games have no DRM: you don't need GOG Galaxy or an internet connection.";
                text.AddRange(new[]
                {
                    "1. Copy every " + g.AppId + ".tar.001, .002 and so on from the Data folder" + (o.ToFolder ? "" : " of each disc") + " into one folder.",
                    "2. Open the .001 file with 7-Zip and extract the \"" + g.InstallDir + "\" folder to where you keep your games.",
                    "3. Start the game from that folder. To add it to GOG Galaxy: Add games > Scan and import folders.", ""
                });
            }
            else if (g.Ready) text.AddRange(new[]
            {
                "1. If there is more than one disc, copy every .csd, .csm and .sis file from all the discs into one folder.",
                "2. In Steam, open the Steam menu and choose Restore Game Backup.",
                "3. Pick that folder. With a single disc or a USB stick, pick the folder this file is in.", ""
            });
            else text.AddRange(new[]
            {
                "1. Copy every " + g.AppId + ".tar.001, .002 and so on from the Data folder" + (o.ToFolder ? "" : " of each disc") + " into one folder.",
                "2. Open the .001 file with 7-Zip and extract it.",
                "3. Close Steam. Move the \"" + g.InstallDir + "\" folder into steamapps\\common in your Steam library.",
                "4. Copy Data\\appmanifest_" + g.AppId + ".acf" + (o.ToFolder ? "" : " from Disc 1") + " into steamapps.",
                "5. Start Steam.", ""
            });
            text.Add(SavesNote);
            return string.Join("\r\n", text);
        }

        public static byte[] AutoRun(string name, int number, int total, bool icon)
        {
            string title = Text.Ascii(name);
            if (title == "") title = "PC game";
            string s = "[autorun]\r\n";
            // Only Disc 1 starts Setup. Later discs go in while it is already running.
            if (number == 1) s += "open=Setup.exe\r\naction=Install " + title + "\r\n";
            if (icon || number == 1) s += "icon=" + (icon ? "game.ico" : "Setup.exe,0") + "\r\n";
            return Encoding.ASCII.GetBytes(s + "label=" + DriveName(title, number, total) + "\r\n");
        }

        // The name Windows shows for the drive. It has room for 32 characters, so a long title is shortened
        // at a word and the disc number always stays: "Bulletstorm: Full Clip - Disc 1".
        public static string DriveName(string title, int number, int total)
        {
            string end = total > 1 ? " - Disc " + number : "";
            if (title.Length + end.Length <= 32) return title + end;
            int room = 32 - end.Length;
            string cut = title.Substring(0, room);
            int space = cut.LastIndexOf(' ');
            if (title[room] != ' ' && space > room / 2) cut = cut.Substring(0, space);
            cut = cut.TrimEnd(' ', '-', ':', ',', '.', '&');
            // a cut that ends in a small word reads badly ("The Skywalker - Disc 1" is fine, "The - Disc 1" isn't)
            foreach (string w in new[] { " the", " of", " a", " an", " and", " to", " in", " for" })
                if (cut.EndsWith(w, StringComparison.OrdinalIgnoreCase) && cut.Length > w.Length + 3) { cut = cut.Substring(0, cut.Length - w.Length).TrimEnd(' ', '-', ':', ',', '.', '&'); break; }
            return cut + end;
        }

        public static byte[] Utf8(string s) { return new UTF8Encoding(false).GetBytes(s); }

        public static string Label(string name, int number, int total)
        {
            string s = Regex.Replace(Text.Ascii(name).ToUpperInvariant().Replace("'", ""), "[^A-Z0-9]+", "_").Trim('_');
            string end = total > 1 ? "_D" + number : "";
            if (s == "") s = "STEAM_GAME";
            if (s.Length + end.Length > 16) s = s.Substring(0, 16 - end.Length).TrimEnd('_');
            return s + end;
        }

        public static void TryDelete(string dir)
        {
            for (int i = 0; i < 5; i++)
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); return; }
                catch (Exception) { Thread.Sleep(200); }
            }
        }
    }

    // ---------------------------------------------------------------- gathering a multi-disc set

    public static class Gatherer
    {
        // Steam's restore only reads the first disc of a split backup, so Setup first puts all the files in one folder.
        public static void Run(DiscInfo first, string folder, Func<int, KeyValuePair<string, DiscInfo>> getDisc, Action<int> percent, CancellationToken cancel)
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            Action<int> count = Hashing.Percent(first.Size, percent);
            long total = 0;
            for (int i = 1; i <= first.Total; i++)
            {
                KeyValuePair<string, DiscInfo> disc = getDisc(i);
                foreach (DiscFile f in disc.Value.Files)
                {
                    string sha;
                    try
                    {
                        using (var from = new FileStream(Path.Combine(disc.Key, f.Name), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                        using (var to = new FileStream(Path.Combine(folder, f.Name), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                            sha = Hashing.Copy(from, f.Size, (b, n) => to.Write(b, 0, n), count, cancel);
                    }
                    catch (IOException ex) { throw new IOException("Could not copy " + f.Name + " from Disc " + i + ": " + ex.Message, ex); }
                    if (sha != f.Sha256) throw new InvalidDataException("Disc " + i + " is damaged (" + f.Name + " doesn't match its checksum).");
                    total += f.Size;
                }
            }
            if (total != first.Size) throw new InvalidDataException("Some files are missing from the discs.");
        }
    }
}
