using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace ShelfPress
{
    // One game inside a collection. Parts say which disc they are on.
    public class GameEntry
    {
        public string AppId { get; set; }
        public string Name { get; set; }
        public string InstallDir { get; set; }
        public long Size { get; set; }
        public string Version { get; set; }
        public List<DiscFile> Parts { get; set; }

        public List<int> Discs() { return Parts.Select(p => p.Disc).Distinct().OrderBy(n => n).ToList(); }

        // The same shape a single-game disc has, so the normal installer can be used for it.
        public DiscInfo AsDisc(string setId, int index)
        {
            List<int> discs = Discs();
            return new DiscInfo
            {
                Format = 3, SetId = setId, Number = index, Total = discs.Count, AppId = AppId, Name = Name, InstallDir = InstallDir, Size = Size,
                Files = Parts.Where(p => p.Disc == discs[index - 1]).ToList()
            };
        }
    }

    public static class CollectionBuilder
    {
        public static string TargetFolder(string name, string output, bool toFolder)
        {
            return Path.Combine(output, Text.FileName(name) + (toFolder ? " - Setup" : " (collection)"));
        }

        // "LEGO Batman", "The LEGO Movie" -> "LEGO Collection"
        public static string SuggestName(IEnumerable<string> names)
        {
            List<string[]> words = names.Select(n => Text.FileName(n).Split(new[] { ' ', '-', ',' }, StringSplitOptions.RemoveEmptyEntries)).ToList();
            string s = string.Join(" ", words[0].TakeWhile((w, i) => words.All(x => x.Length > i && Same(x[i], w))));
            if (s == "") s = words[0].FirstOrDefault(w => w.Length > 2 && !Same(w, "the") && words.All(x => x.Any(y => Same(w, y)))) ?? "Game";
            return s + " Collection";
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase); }

        public static string[] Build(string name, List<Game> games, BuildOptions o, Func<string, string> art, Action<string, int> progress,
                                     Action<string> log, CancellationToken cancel)
        {
            if (games.Any(g => !g.HasFiles)) throw new InvalidOperationException("Every game in a collection has to be installed.");
            if (games.Select(g => g.AppId).Distinct().Count() != games.Count) throw new InvalidOperationException("A game is in the list twice.");
            return DiscBuilder.Place(name, TargetFolder(name, o.Output, o.ToFolder), games.Select(g => g.Folder), o, log,
                work => Write(name, games, o, art, work, progress, cancel));
        }

        static List<string> Write(string name, List<Game> games, BuildOptions o, Func<string, string> art, string work,
                                  Action<string, int> progress, CancellationToken cancel)
        {
            var discs = new List<OpenDisc>();
            try
            {
                string setId = Guid.NewGuid().ToString("N");
                var folders = games.ToDictionary(g => g, g => new GameFolder(g, cancel));
                var manifests = games.ToDictionary(g => g, g => Stores.Record(g));
                long total = folders.Values.Sum(f => f.Size);

                Dictionary<string, byte[]> first = DiscBuilder.StartFiles(o, ReadMe(name, games, o.ToFolder));
                foreach (Game g in games)
                {
                    first.Add("Data/" + Stores.RecordName(g.AppId), manifests[g]);
                    DiscBuilder.AddSaves(first, g, o);
                    string pic = art(g.AppId);
                    if (pic != null) first.Add("Data/art_" + g.AppId + ".jpg", File.ReadAllBytes(pic));
                }
                bool icon = first.ContainsKey("game.ico");

                Func<OpenDisc> addDisc = () =>
                {
                    int number = discs.Count + 1;
                    var d = new OpenDisc
                    {
                        Iso = o.ToFolder ? (DiscWriter)new FolderWriter(work) : new IsoWriter(Path.Combine(work, "disc" + number + ".iso")),
                        Info = new DiscInfo { Number = number, Files = new List<DiscFile>() }
                    };
                    discs.Add(d);
                    if (number == 1) foreach (var kv in first) d.Iso.Add(kv.Key, kv.Value);
                    else if (icon) d.Iso.Add("game.ico", first["game.ico"]);
                    return d;
                };

                // Biggest first, each into the first disc it fits on whole. Only a game too big for one disc is split,
                // so installing one game needs as few discs as possible.
                var entries = new List<GameEntry>();
                Action<int> count = Hashing.Percent(total, p => progress("Writing", p));
                foreach (Game g in games.OrderByDescending(x => folders[x].Size))
                {
                    long need = Recovery.WithRecovery(folders[g].TarSizeLimit, 2147481600, o.Recovery);
                    OpenDisc fits = o.DiscBytes == 0 ? discs.FirstOrDefault()
                                                     : discs.FirstOrDefault(d => o.DiscBytes - DiscBuilder.Tail - d.Iso.Length >= need);
                    var span = new DiscSpanner(n => n == 1 && fits != null ? fits : addDisc(), o.DiscBytes, g.AppId + ".tar", o.Recovery);
                    folders[g].WriteTo(span, count, cancel);
                    span.EndPart();
                    Stores.CheckUnchanged(g, manifests[g]);
                    entries.Add(new GameEntry
                    {
                        AppId = g.AppId, Name = g.Name, InstallDir = g.InstallDir, Size = folders[g].Size, Version = g.BuildId,
                        Parts = discs.SelectMany(d => d.Info.Files.Where(f => f.Name.StartsWith(g.AppId + ".tar."))
                            .Select(f => new DiscFile { Name = f.Name, Size = f.Size, Sha256 = f.Sha256, Disc = d.Info.Number })).ToList()
                    });
                }
                entries = entries.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

                var made = new List<string>();
                string file = Text.FileName(name);
                foreach (OpenDisc d in discs)
                {
                    int number = d.Info.Number;
                    var info = new DiscInfo
                    {
                        Format = 4, SetId = setId, Number = number, Total = discs.Count, AppId = "0", Name = name, Size = total,
                        Files = new List<DiscFile>(), Games = entries, Made = DateTime.Now.ToString("yyyy-MM-dd")
                    };
                    if (o.Fill && !o.ToFolder) DiscBuilder.FillEnd(d, o);
                    d.Iso.Add("autorun.inf", DiscBuilder.AutoRun(name, number, discs.Count, icon));
                    o.Result = CatalogSet.From(info);
                    info.Extras = d.Iso.Added.ToList();
                    d.Iso.Add("Data/disc.json", DiscBuilder.Utf8(new JavaScriptSerializer().Serialize(info)));
                    d.Iso.Finish(DiscBuilder.Label(name, number, discs.Count));
                    if (o.ToFolder) { made.Add(work); continue; }
                    if (o.DiscBytes > 0 && new FileInfo(d.Iso.Path).Length > o.DiscBytes) throw new IOException("A disc came out too big.");
                    string iso = Path.Combine(work, discs.Count == 1 ? file + ".iso" : file + " - Disc " + number + " of " + discs.Count + ".iso");
                    File.Move(d.Iso.Path, iso);
                    made.Add(iso);
                }
                if (o.Verify)
                {
                    Action<int> check = Hashing.Percent(discs.Sum(d => d.Info.Files.Sum(f => f.Size)), p => progress("Verifying", p));
                    for (int i = 0; i < discs.Count; i++) DiscBuilder.CheckIso(made[i], discs[i].Info, discs[i].Entries, check, cancel);
                }
                return made;
            }
            finally { foreach (OpenDisc d in discs) d.Iso.Dispose(); }
        }

        static string ReadMe(string name, List<Game> games, bool toFolder)
        {
            var t = new List<string> { name, "" };
            t.AddRange(games.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => "  " + g.Name + (Stores.IsEpic(g.AppId) ? "  (Epic, files " + g.AppId + ")" : Stores.IsGog(g.AppId) ? "  (GOG, files " + g.AppId + ")" : Stores.IsEa(g.AppId) ? "  (EA app, files " + g.AppId + ")" : Stores.IsUbisoft(g.AppId) ? "  (Ubisoft Connect, files " + g.AppId + ")" : "  (Steam app " + g.AppId + ")")));
            t.AddRange(new[]
            {
                "", "Run Setup.exe" + (toFolder ? "" : " on Disc 1") + " and tick the games you want.",
                "You need " + string.Join(" and ", games.Select(g => Stores.Name(g.AppId)).Distinct().OrderByDescending(x => x)) + ", signed in to the account that owns them.", "",
                "TO INSTALL A GAME WITHOUT SETUP",
                "1. Copy every file named after its number (like " + games[0].AppId + ".tar.001) from the Data folder" + (toFolder ? "" : " of each disc") + " into one folder.",
                "2. Open the .001 file with 7-Zip and extract it.",
                "3. Steam games: close Steam, move the game's folder into steamapps\\common and copy its appmanifest file from Data" + (toFolder ? "" : " on Disc 1") + " into steamapps.",
                "   Epic games: move the game's folder to where you keep your Epic games, press Install in the launcher and choose that place.", "",
                DiscBuilder.SavesNote
            });
            return string.Join("\r\n", t);
        }
    }
}
