using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ShelfPress
{
    // What goes on the back of a game's case, from its Steam store page: the short description, screenshots, developer,
    // publisher and year, features, genres, age rating, languages and minimum system requirements. Steam games are looked up
    // by their app number; games from the other stores by name in Steam's store search, and only when the name matches.
    // One store call gets all of it. The person can change any of it by hand.
    public class StoreInfo
    {
        public string Requirements, Description, Credits, Features, Genres, Rating, Languages;
        public List<string> Shots = new List<string>();      // screenshot addresses, best first
    }

    public static class Requirements
    {
        // Which requirement lines go on the cover, in Steam's own words, and the shorter label each gets.
        static readonly string[][] Keep =
        {
            new[] { "OS", "OS" }, new[] { "Processor", "Processor" }, new[] { "Memory", "Memory" }, new[] { "Graphics", "Graphics" },
            new[] { "DirectX", "DirectX" }, new[] { "Storage", "Storage" }, new[] { "Hard Drive", "Storage" }, new[] { "Hard Disk Space", "Storage" },
            new[] { "Disk Space", "Storage" },
        };

        // Steam's category names -> the words on the cover, in the order they're shown.
        static readonly string[][] FeatureWords =
        {
            new[] { "Single-player", "Single-player" }, new[] { "Multi-player", "Multiplayer" }, new[] { "Online Co-op", "Online co-op" },
            new[] { "Shared/Split Screen Co-op", "Split-screen co-op" }, new[] { "Shared/Split Screen", "Split screen" },
            new[] { "Full controller support", "Controller support" }, new[] { "Partial Controller Support", "Partial controller support" },
            new[] { "Steam Achievements", "Achievements" }, new[] { "Steam Cloud", "Cloud saves" },
        };

        public static string Lookup(CatalogGame g, out string problem)
        {
            bool reached;
            StoreInfo i = LookupAll(g, out problem, out reached);
            if (i != null && string.IsNullOrEmpty(i.Requirements)) { problem = "The Steam store doesn't list system requirements for " + g.Name + "."; return null; }
            return i == null ? null : i.Requirements;
        }

        // Everything for the back cover. reached: the store answered, so a "nothing found" is final and needn't be asked again.
        public static StoreInfo LookupAll(CatalogGame g, out string problem, out bool reached)
        {
            problem = null;
            reached = false;
            string appId = Steam.IsDigits(g.AppId) ? g.AppId : Search(g.Name);
            if (appId == null) { reached = _searched; problem = "No matching game was found in the Steam store for " + g.Name + ". You can type the details in yourself."; return null; }
            string json = Get("https://store.steampowered.com/api/appdetails?appids=" + appId + "&l=english");
            reached = json != null;
            if (json == null) { problem = "The Steam store couldn't be reached. Check the internet connection, or type the details in yourself."; return null; }
            try
            {
                var root = Json().DeserializeObject(json) as Dictionary<string, object>;
                var app = root != null && root.ContainsKey(appId) ? root[appId] as Dictionary<string, object> : null;
                var data = app != null && app.ContainsKey("data") ? app["data"] as Dictionary<string, object> : null;
                if (data == null) { problem = "The Steam store has no page for " + g.Name + "."; return null; }
                return Read(data);
            }
            catch (Exception) { problem = "The Steam store's answer couldn't be read."; return null; }
        }

        // The game's release year from its Steam store page, 0 when not known.
        public static int ReleaseYear(CatalogGame g)
        {
            string appId = Steam.IsDigits(g.AppId) ? g.AppId : Search(g.Name);
            if (appId == null) return 0;
            string json = Get("https://store.steampowered.com/api/appdetails?appids=" + appId + "&filters=release_date&l=english");
            if (json == null) return 0;
            try
            {
                var root = Json().DeserializeObject(json) as Dictionary<string, object>;
                var app = root != null && root.ContainsKey(appId) ? root[appId] as Dictionary<string, object> : null;
                var rel = Obj(Obj(app, "data"), "release_date");
                Match y = Regex.Match(rel == null ? "" : Str(rel, "date"), @"\b(19|20)\d\d\b");
                return y.Success ? int.Parse(y.Value) : 0;
            }
            catch (Exception) { return 0; }
        }

        // The "data" part of Steam's appdetails answer.
        public static StoreInfo Read(Dictionary<string, object> data)
        {
            var i = new StoreInfo();
            var pc = Obj(data, "pc_requirements");      // [] when there are none
            i.Requirements = Parse(pc == null ? "" : Str(pc, "minimum"));
            i.Description = Plain(Str(data, "short_description"), 600);

            var who = new List<string>();
            foreach (string key in new[] { "developers", "publishers" })
                foreach (object o in Arr(data, key).Take(2))
                {
                    string n = Plain(Convert.ToString(o), 60);
                    if (n != "" && !who.Contains(n, StringComparer.OrdinalIgnoreCase)) who.Add(n);
                }
            var rel = Obj(data, "release_date");
            Match year = Regex.Match(rel == null ? "" : Str(rel, "date"), @"\b(19|20)\d\d\b");
            if (year.Success) who.Add(year.Value);
            i.Credits = string.Join("  ·  ", who);

            var cats = new HashSet<string>(Arr(data, "categories").OfType<Dictionary<string, object>>().Select(c => Str(c, "description")), StringComparer.OrdinalIgnoreCase);
            var feats = FeatureWords.Where(w => cats.Contains(w[0])).Select(w => w[1]).ToList();
            if (feats.Contains("Controller support")) feats.Remove("Partial controller support");
            if (feats.Contains("Split-screen co-op")) feats.Remove("Split screen");
            i.Features = string.Join("  ·  ", feats.Take(6));

            i.Genres = string.Join(", ", Arr(data, "genres").OfType<Dictionary<string, object>>().Select(x => Plain(Str(x, "description"), 30)).Where(x => x != "").Take(3));
            i.Rating = RatingText(data);
            i.Languages = LanguagesText(Str(data, "supported_languages"));
            i.Shots = Arr(data, "screenshots").OfType<Dictionary<string, object>>().Select(x => Str(x, "path_full")).Where(x => x.StartsWith("https://")).Take(3).ToList();
            return i;
        }

        static readonly Dictionary<string, string> Esrb = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "ec", "EC (Early Childhood)" }, { "e", "E (Everyone)" }, { "e10", "E10+ (Everyone 10+)" }, { "t", "T (Teen)" },
            { "m", "M (Mature 17+)" }, { "ao", "AO (Adults Only 18+)" },
        };

        // "ESRB: Rated M (Mature 17+)", else "PEGI 18", else "Ages 18+" from Steam's own age gate. Plain words, no rating logos.
        static string RatingText(Dictionary<string, object> data)
        {
            var r = Obj(data, "ratings");
            if (r != null)
            {
                var esrb = Obj(r, "esrb");
                string e;
                if (esrb != null && Esrb.TryGetValue(Str(esrb, "rating"), out e)) return "ESRB: Rated " + e;
                var pegi = Obj(r, "pegi");
                string p = pegi == null ? "" : Str(pegi, "rating");
                if (p != "" && p.All(char.IsDigit)) return "PEGI " + p;
                // any other board (USK, OFLC, CERO...): its age, as "Ages 16+"
                foreach (var kv in r)
                {
                    var board = kv.Value as Dictionary<string, object>;
                    if (board == null) continue;
                    foreach (string key in new[] { "required_age", "rating" })
                    {
                        int n;
                        if (int.TryParse(Str(board, key), out n) && n > 0 && n <= 21) return "Ages " + n + "+";
                    }
                }
                if (esrb != null)
                {
                    int n;
                    if (int.TryParse(Str(esrb, "required_age"), out n) && n > 0) return "Ages " + n + "+";
                }
            }
            int age;
            object o;
            if (data.TryGetValue("required_age", out o) && int.TryParse(Convert.ToString(o), out age) && age > 0) return "Ages " + age + "+";
            return "";
        }

        // "English<strong>*</strong>, French<strong>*</strong><br><strong>*</strong>languages with full audio support"
        // -> "English, French"; past eight, "and 12 more".
        static string LanguagesText(string html)
        {
            if (string.IsNullOrWhiteSpace(html)) return "";
            string s = Regex.Split(html, @"<br\s*/?>", RegexOptions.IgnoreCase)[0];
            s = Plain(s, 2000).Replace("*", "");
            var list = s.Split(',').Select(x => x.Trim()).Where(x => x != "").ToList();
            if (list.Count == 0) return "";
            return list.Count <= 8 ? string.Join(", ", list) : string.Join(", ", list.Take(7)) + " and " + (list.Count - 7) + " more";
        }

        // Steam's requirement list ("<strong>Minimum:</strong><br><ul class="bb_ul"><li><strong>OS:</strong> Windows 7<br></li>...")
        // as plain "Label: value" lines, only the ones that fit on a cover.
        public static string Parse(string html)
        {
            if (string.IsNullOrWhiteSpace(html)) return "";
            var lines = new List<string>();
            var seen = new HashSet<string>();
            foreach (Match m in Regex.Matches(html, @"<li>(.*?)</li>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                string item = m.Groups[1].Value;
                Match head = Regex.Match(item, @"<strong>\s*(.*?)\s*</strong>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                if (!head.Success) continue;      // "Requires a 64-bit processor and operating system" and other notes
                string label = Plain(head.Groups[1].Value, 160).TrimEnd(':', ' ', '*').Trim();
                string value = Plain(item.Substring(head.Index + head.Length), 160).TrimStart(':', ' ').Trim();
                if (value == "") continue;
                string[] keep = Keep.FirstOrDefault(k => string.Equals(k[0], label, StringComparison.OrdinalIgnoreCase));
                if (keep == null || !seen.Add(keep[1])) continue;
                lines.Add(keep[1] + ": " + value);
            }
            return string.Join("\n", lines);
        }

        static string Plain(string html, int max)
        {
            string s = Regex.Replace(html ?? "", @"<br\s*/?>", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, "<[^>]+>", "");
            s = WebUtility.HtmlDecode(s);
            s = Regex.Replace(s, @"\s+", " ").Trim();
            return s.Length > max ? s.Substring(0, max - 3).TrimEnd() + "..." : s;
        }

        static string Str(Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) && o != null ? Convert.ToString(o) : ""; }
        static Dictionary<string, object> Obj(Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) ? o as Dictionary<string, object> : null; }
        static object[] Arr(Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) && o is object[] ? (object[])o : new object[0]; }

        [ThreadStatic] static bool _searched;      // the last search got an answer from the store

        // The Steam app number of the game with this name, when the store search finds that exact name (letters and digits).
        static string Search(string name)
        {
            _searched = false;
            if (string.IsNullOrWhiteSpace(name)) return null;
            string json = Get("https://store.steampowered.com/api/storesearch/?term=" + Uri.EscapeDataString(name) + "&l=english&cc=US");
            if (json == null) return null;
            _searched = true;
            try
            {
                var root = Json().DeserializeObject(json) as Dictionary<string, object>;
                string want = Key(name);
                foreach (var it in Arr(root, "items").OfType<Dictionary<string, object>>())
                    if (Key(Str(it, "name")) == want && Str(it, "id") != "") return Str(it, "id");
            }
            catch (Exception) { }
            return null;
        }

        // "WATCH_DOGS™" and "Watch Dogs" both become "watchdogs".
        public static string Key(string s) { return new string((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()); }

        // Saves the screenshots as shot1.jpg, shot2.jpg... with the game's other downloaded art. Returns how many were saved.
        public static int SaveShots(string appId, List<string> urls)
        {
            int n = 0;
            foreach (string url in urls)
            {
                byte[] b = GetBytes(url);
                if (b == null || b.Length < 5000) continue;
                try
                {
                    Directory.CreateDirectory(ArtCache.Dir(appId));
                    File.WriteAllBytes(Path.Combine(ArtCache.Dir(appId), "shot" + (++n) + ".jpg"), b);
                }
                catch (Exception) { n--; }
            }
            return n;
        }

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        static string Get(string url) { byte[] b = GetBytes(url); return b == null ? null : Encoding.UTF8.GetString(b); }

        static byte[] GetBytes(string url)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "ShelfPress";
                req.Timeout = 20000;
                req.ReadWriteTimeout = 30000;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var s = resp.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    if (resp.StatusCode != HttpStatusCode.OK) return null;
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }
            catch (Exception) { return null; }
        }
    }
}
