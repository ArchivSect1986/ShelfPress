using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace ShelfPress
{
    // Game art downloaded from the internet for covers and Setup: kept in %AppData%\ShelfPress\Art\<game id>\ as
    // cover.jpg (tall box art), hero.jpg (wide background) and logo.png. What is found here is used before the
    // pictures in Steam's and Epic's own caches, because the person asked for it.
    public static class ArtCache
    {
        public static string Dir(string appId)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShelfPress", "Art", appId);
        }

        public static string Get(string appId, string kind)
        {
            if (string.IsNullOrEmpty(appId)) return null;
            string f = Path.Combine(Dir(appId), kind + (kind == "logo" || kind == "disc" ? ".png" : ".jpg"));
            return File.Exists(f) ? f : null;
        }

        public static void Clear(string appId)
        {
            try { if (Directory.Exists(Dir(appId))) Directory.Delete(Dir(appId), true); } catch (Exception) { }
        }
    }

    // Finds a game's art online. Steam games: Steam's own store pictures, no account needed. Any game, when the person
    // has entered a free SteamGridDB API key: the community art on steamgriddb.com, which also covers Epic and GOG games.
    public static class ArtOnline
    {
        const string Cdn1 = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/", Cdn2 = "https://cdn.cloudflare.steamstatic.com/steam/apps/";
        const string Grid = "https://www.steamgriddb.com/api/v2/";

        // Returns one line per game saying what was found.
        public static List<string> Fetch(IEnumerable<CatalogGame> games, string gridKey, Action<string> progress) { return Fetch(games, gridKey, false, progress); }

        // retail: also look in the LaunchBox Games Database (downloaded first if ShelfPress doesn't have it yet, or it is
        // over a month old) for the real retail box front and disc, plus a logo and background when nothing else had one.
        public static List<string> Fetch(IEnumerable<CatalogGame> games, string gridKey, bool retail, Action<string> progress)
        {
            string lbProblem = null;
            if (retail && (!LaunchBoxDb.Have || (DateTime.Now - LaunchBoxDb.Updated).TotalDays > 30))
            {
                try { LaunchBoxDb.Update(progress); }
                catch (Exception ex) { lbProblem = ex.Message; }
            }
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var said = new List<string>();
            foreach (CatalogGame g in games)
            {
                progress("Looking for art for " + g.Name + "...");
                var found = new List<string>();
                bool steam = Steam.IsDigits(g.AppId);
                string dir = ArtCache.Dir(g.AppId);
                Directory.CreateDirectory(dir);
                foreach (string kind in new[] { "cover", "hero", "logo" })
                {
                    string to = Path.Combine(dir, kind + (kind == "logo" ? ".png" : ".jpg"));
                    byte[] data = null;
                    if (steam) data = FromSteam(g.AppId, kind);
                    if (data == null && Gog.IsGog(g.AppId)) data = FromGog(Gog.GogId(g.AppId), kind);
                    if (data == null && !string.IsNullOrWhiteSpace(gridKey)) data = FromGrid(g, kind, gridKey.Trim());
                    if (data == null) continue;
                    File.WriteAllBytes(to, data);
                    found.Add(kind == "cover" ? "box art" : kind == "hero" ? "background" : "logo");
                }
                if (retail && LaunchBoxDb.Have)
                {
                    progress("Looking for " + g.Name + " in the LaunchBox Games Database...");
                    int id = LaunchBoxDb.Find(g.Name);
                    if (id == 0) found.Add("no LaunchBox match");
                    else
                    {
                        var want = new List<string[]> { new[] { "box", "Box - Front", "retail box" }, new[] { "disc", "Disc", "retail disc" } };
                        if (ArtCache.Get(g.AppId, "logo") == null) want.Add(new[] { "logo", "Clear Logo", "logo" });
                        if (ArtCache.Get(g.AppId, "hero") == null) want.Add(new[] { "hero", "Fanart - Background", "background" });
                        foreach (string[] w in want)
                        {
                            string url = LaunchBoxDb.Image(id, w[1]) ?? (w[0] == "box" ? LaunchBoxDb.Image(id, "Box - Front - Reconstructed") : null);
                            string kind = w[0] == "disc" ? "logo" : w[0] == "box" ? "cover" : w[0];   // disc art is a clear PNG like a logo
                            byte[] b = url == null ? null : Download(url, null);
                            if (!Usable(b, kind)) continue;
                            b = ToFormat(b, kind);
                            if (b == null) continue;
                            File.WriteAllBytes(Path.Combine(dir, w[0] + (kind == "logo" ? ".png" : ".jpg")), b);
                            found.Add(w[2]);
                        }
                    }
                }
                found.Remove("no LaunchBox match");
                if (found.Count == 0 && !steam && !Gog.IsGog(g.AppId) && string.IsNullOrWhiteSpace(gridKey) && !retail)
                    said.Add(g.Name + ": nothing found. Art for " + (CoverMaker.IsGog(g.AppId) ? "GOG" : Stores.IsEa(g.AppId) ? "EA" : Stores.IsUbisoft(g.AppId) ? "Ubisoft" : "Epic") + " games can come from SteamGridDB, which needs your free API key.");
                else said.Add(g.Name + ": " + (found.Count == 0 ? "nothing found online." : "found the " + string.Join(", ", found) + "."));
            }
            if (lbProblem != null) said.Insert(0, "The LaunchBox Games Database couldn't be downloaded: " + lbProblem + (LaunchBoxDb.Have ? " The copy from " + LaunchBoxDb.Updated.ToShortDateString() + " was used." : ""));
            else if (retail && !LaunchBoxDb.Have) said.Insert(0, "The LaunchBox Games Database isn't available.");
            return said;
        }

        // --------------------------------------------------------------- Steam

        static readonly Dictionary<string, string[]> SteamNames = new Dictionary<string, string[]>
        {
            { "cover", new[] { "library_600x900_2x.jpg", "library_600x900.jpg" } },
            { "hero", new[] { "library_hero.jpg" } },
            { "logo", new[] { "logo.png" } },
        };

        static byte[] FromSteam(string appId, string kind)
        {
            // the plain addresses work for most games
            foreach (string name in SteamNames[kind])
                foreach (string cdn in new[] { Cdn1, Cdn2 })
                {
                    byte[] b = Download(cdn + appId + "/" + name, null);
                    if (Usable(b, kind)) return b;
                }
            // newer games keep them under a hashed folder, which Steam's store data names
            string file = StoreAsset(appId, kind);
            if (file != null)
                foreach (string cdn in new[] { Cdn1, Cdn2 })
                {
                    byte[] b = Download(cdn + file, null);
                    if (Usable(b, kind)) return b;
                }
            return null;
        }

        static readonly Dictionary<string, Dictionary<string, object>> _assets = new Dictionary<string, Dictionary<string, object>>();

        // "12200/abc123.../library_600x900.jpg" from Steam's public store data, or null.
        static string StoreAsset(string appId, string kind)
        {
            Dictionary<string, object> assets;
            if (!_assets.TryGetValue(appId, out assets))
            {
                string q = "{\"ids\":[{\"appid\":" + appId + "}],\"context\":{\"language\":\"english\",\"country_code\":\"US\"},\"data_request\":{\"include_assets\":true}}";
                byte[] b = Download("https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(q), null);
                assets = null;
                try
                {
                    var root = b == null ? null : new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(b)) as Dictionary<string, object>;
                    var resp = root != null && root.ContainsKey("response") ? root["response"] as Dictionary<string, object> : null;
                    var items = resp != null && resp.ContainsKey("store_items") ? resp["store_items"] as object[] : null;
                    var item = items != null && items.Length > 0 ? items[0] as Dictionary<string, object> : null;
                    assets = item != null && item.ContainsKey("assets") ? item["assets"] as Dictionary<string, object> : null;
                }
                catch (Exception) { }
                _assets[appId] = assets;
            }
            if (assets == null) return null;
            string[] keys = kind == "cover" ? new[] { "library_capsule_2x", "library_capsule" } : kind == "hero" ? new[] { "library_hero_2x", "library_hero" } : new[] { "library_logo_2x", "library_logo" };
            string format = assets.ContainsKey("asset_url_format") ? assets["asset_url_format"] as string : null;
            foreach (string k in keys)
            {
                string name = assets.ContainsKey(k) ? assets[k] as string : null;
                if (string.IsNullOrEmpty(name)) continue;
                if (format != null && format.Contains("${FILENAME}")) return format.Replace("${FILENAME}", name).Replace("steam/apps/", "").Split('?')[0];
                return appId + "/" + name;
            }
            return null;
        }

        // ----------------------------------------------------------------- GOG

        static readonly Dictionary<string, Dictionary<string, string>> _gogLinks = new Dictionary<string, Dictionary<string, string>>();

        // GOG's public game data names its box art, background and logo.
        static byte[] FromGog(string id, string kind)
        {
            Dictionary<string, string> links;
            if (!_gogLinks.TryGetValue(id, out links))
            {
                links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string url in new[] { "https://api.gog.com/v2/games/" + id + "?locale=en-US", "https://api.gog.com/products/" + id + "?expand=images" })
                    try { Collect(Parse(Get(url, null)), links); } catch (Exception) { }
                _gogLinks[id] = links;
            }
            string[] names = kind == "cover" ? new[] { "boxArtImage", "verticalCover" } : kind == "hero" ? new[] { "galaxyBackgroundImage", "backgroundImage", "background" } : new[] { "logo", "logo2x" };
            foreach (string n in names)
            {
                string u;
                if (!links.TryGetValue(n, out u)) continue;
                u = u.Replace("_{formatter}", "").Replace("{formatter}", "");
                if (u.StartsWith("//")) u = "https:" + u;
                foreach (string tryUrl in new[] { u, System.Text.RegularExpressions.Regex.Replace(u, @"\.(webp|png)(\?.*)?$", ".jpg"), System.Text.RegularExpressions.Regex.Replace(u, @"\.(webp|jpg)(\?.*)?$", ".png") }.Distinct())
                {
                    byte[] b = Download(tryUrl, null);
                    if (Usable(b, kind)) { b = ToFormat(b, kind); if (b != null) return b; }
                }
            }
            return null;
        }

        // Every "name": "https://..." pair, and "name": { "href": "https://..." }, anywhere in GOG's answer.
        static void Collect(object o, Dictionary<string, string> links)
        {
            var d = o as Dictionary<string, object>;
            if (d != null)
            {
                foreach (var kv in d)
                {
                    var s = kv.Value as string;
                    var sub = kv.Value as Dictionary<string, object>;
                    if (s != null && (s.StartsWith("http") || s.StartsWith("//")) && !links.ContainsKey(kv.Key)) links[kv.Key] = s;
                    else if (sub != null && sub.ContainsKey("href") && sub["href"] is string && !links.ContainsKey(kv.Key)) links[kv.Key] = (string)sub["href"];
                    Collect(kv.Value, links);
                }
                return;
            }
            var a = o as object[];
            if (a != null) foreach (object x in a) Collect(x, links);
        }

        // ---------------------------------------------------------- SteamGridDB

        static readonly Dictionary<string, int> _gridIds = new Dictionary<string, int>();

        static byte[] FromGrid(CatalogGame g, string kind, string key)
        {
            string what = kind == "cover" ? "grids" : kind == "hero" ? "heroes" : "logos";
            string filter = kind == "cover" ? "?dimensions=600x900" : "";
            string list = null;
            if (Steam.IsDigits(g.AppId)) list = Get(Grid + what + "/steam/" + g.AppId + filter, key);
            if (FirstUrl(list) == null)
            {
                int id = GridId(g.Name, key);
                if (id > 0) list = Get(Grid + what + "/game/" + id + filter, key);
            }
            string url = FirstUrl(list);
            byte[] b = url == null ? null : Download(url, null);
            return Usable(b, kind) ? ToFormat(b, kind) : null;
        }

        static int GridId(string name, string key)
        {
            int id;
            if (_gridIds.TryGetValue(name, out id)) return id;
            id = 0;
            try
            {
                var root = Parse(Get(Grid + "search/autocomplete/" + Uri.EscapeDataString(name), key));
                var data = root != null && root.ContainsKey("data") ? root["data"] as object[] : null;
                var first = data != null && data.Length > 0 ? data[0] as Dictionary<string, object> : null;
                if (first != null && first.ContainsKey("id")) id = Convert.ToInt32(first["id"]);
            }
            catch (Exception) { }
            _gridIds[name] = id;
            return id;
        }

        static string FirstUrl(string json)
        {
            try
            {
                var root = Parse(json);
                var data = root != null && root.ContainsKey("data") ? root["data"] as object[] : null;
                if (data == null) return null;
                foreach (Dictionary<string, object> d in data.OfType<Dictionary<string, object>>())
                {
                    string u = d.ContainsKey("url") ? d["url"] as string : null;
                    // still pictures only: no animated ones
                    if (u != null && (u.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || u.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || u.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))) return u;
                }
            }
            catch (Exception) { }
            return null;
        }

        // A key that doesn't work is said plainly instead of looking like "nothing found".
        public static string CheckKey(string key)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(Grid + "search/autocomplete/portal");
                req.UserAgent = "ShelfPress"; req.Timeout = 15000;
                req.Headers["Authorization"] = "Bearer " + key.Trim();
                using (req.GetResponse()) { }
                return null;
            }
            catch (WebException ex)
            {
                var r = ex.Response as HttpWebResponse;
                if (r != null && (r.StatusCode == HttpStatusCode.Unauthorized || r.StatusCode == HttpStatusCode.Forbidden)) return "SteamGridDB didn't accept that key. Copy it again from your SteamGridDB profile, under Preferences > API.";
                return "SteamGridDB couldn't be reached: " + ex.Message;
            }
        }

        // --------------------------------------------------------------- helpers

        static Dictionary<string, object> Parse(string json)
        {
            return string.IsNullOrEmpty(json) ? null : new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as Dictionary<string, object>;
        }

        static string Get(string url, string key)
        {
            byte[] b = Download(url, key);
            return b == null ? null : Encoding.UTF8.GetString(b);
        }

        static byte[] Download(string url, string bearer)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "ShelfPress";
                req.Timeout = 20000;
                req.ReadWriteTimeout = 30000;
                if (bearer != null) req.Headers["Authorization"] = "Bearer " + bearer;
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

        // A real picture of a sensible size: Steam answers some missing files with a tiny placeholder.
        static bool Usable(byte[] b, string kind)
        {
            if (b == null || b.Length < 2000) return false;
            try
            {
                using (var ms = new MemoryStream(b))
                using (var img = System.Drawing.Image.FromStream(ms))
                    return kind == "logo" ? img.Width >= 100 : img.Width >= 200 && img.Height >= 200;
            }
            catch (Exception) { return false; }
        }

        // Box art and backgrounds are kept as JPEG and logos as PNG, whatever they were downloaded as.
        static byte[] ToFormat(byte[] b, string kind)
        {
            try
            {
                using (var ms = new MemoryStream(b))
                using (var img = System.Drawing.Image.FromStream(ms))
                using (var outp = new MemoryStream())
                {
                    if (kind == "logo") { if (img.RawFormat.Guid == System.Drawing.Imaging.ImageFormat.Png.Guid) return b; img.Save(outp, System.Drawing.Imaging.ImageFormat.Png); }
                    else { if (img.RawFormat.Guid == System.Drawing.Imaging.ImageFormat.Jpeg.Guid) return b; return Banner.ToJpeg(img, 3840); }
                    return outp.ToArray();
                }
            }
            catch (Exception) { return null; }
        }
    }
}
