using System.Text.RegularExpressions;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ShelfPress
{
    public enum CoverKind { DvdCase, BluRayCase, JewelCase, DiscLabel, DvdOutside, DvdInside, BluRayOutside, BluRayInside, JewelOutside, JewelInside }

    // Printable case covers for a set: the front art, a spine with the title and a back with the discs and games.
    // Drawn at 300 dpi with 3 mm of bleed and crop marks, so they can be printed at 100% and cut out.
    public static class CoverMaker
    {
        public const int Dpi = 300;
        [ThreadStatic] static int _dpi;                    // 300 for printing, less for the quick preview while art is moved
        [ThreadStatic] static Dictionary<string, ArtPos> _art;
        static int D { get { return _dpi == 0 ? Dpi : _dpi; } }
        const float Bleed = 3f, Margin = 12f;

        public static string KindName(CoverKind k)
        {
            return k == CoverKind.DvdCase ? "DVD case (273 x 183 mm)" : k == CoverKind.BluRayCase ? "Blu-ray case (267 x 149 mm)"
                 : k == CoverKind.JewelCase ? "CD jewel case (front 120 x 120 mm, back 150 x 118 mm)"
                 : k == CoverKind.DvdOutside ? "DVD booklet, outside (cover and back)" : k == CoverKind.DvdInside ? "DVD booklet, inside"
                 : k == CoverKind.BluRayOutside ? "Blu-ray booklet, outside (cover and back)" : k == CoverKind.BluRayInside ? "Blu-ray booklet, inside"
                 : k == CoverKind.JewelOutside ? "CD booklet, outside (cover and back)" : k == CoverKind.JewelInside ? "CD booklet, inside" : "Disc label (120 mm)";
        }

        // The size of the sheet in millimetres, crop marks included.
        public static SizeF SheetMm(CoverKind k)
        {
            if (k == CoverKind.DvdCase) return new SizeF(273 + 2 * Margin, 183 + 2 * Margin);
            if (k == CoverKind.BluRayCase) return new SizeF(267 + 2 * Margin, 149 + 2 * Margin);
            if (IsBooklet(k)) { SizeF pg = PageMm(k); return new SizeF(pg.Width * 2 + 2 * Margin, pg.Height + 2 * Margin); }
            if (k == CoverKind.DiscLabel) return new SizeF(120 + 2 * Margin, 120 + 2 * Margin);
            return new SizeF(150 + 2 * Margin, 120 + 118 + 3 * Margin);
        }

        // A booklet that sits inside the case: two pages the size of the case's front, folded in the middle.
        public static bool IsBooklet(CoverKind k) { return k >= CoverKind.DvdOutside; }
        public static bool IsBookletInside(CoverKind k) { return k == CoverKind.DvdInside || k == CoverKind.BluRayInside || k == CoverKind.JewelInside; }
        static SizeF PageMm(CoverKind k)
        {
            if (k == CoverKind.DvdInside || k == CoverKind.DvdOutside) return new SizeF(129.5f, 183);
            if (k == CoverKind.BluRayInside || k == CoverKind.BluRayOutside) return new SizeF(128, 149);
            return new SizeF(120, 120);
        }
        // The case the booklet goes in, for the band across the top of its cover.
        static CoverKind CaseOf(CoverKind k)
        {
            return k == CoverKind.DvdInside || k == CoverKind.DvdOutside ? CoverKind.DvdCase : k == CoverKind.BluRayInside || k == CoverKind.BluRayOutside ? CoverKind.BluRayCase : CoverKind.JewelCase;
        }

        class Art : IDisposable
        {
            public Image Front, Wide, Logo, Disc;
            public bool Retail;       // the front is a scan of the real box: it fills the whole front, with no band
            public bool Collage;      // the front is a collage, so its title is drawn by the cover
            public void Dispose() { if (Front != null) Front.Dispose(); if (Wide != null) Wide.Dispose(); if (Logo != null) Logo.Dispose(); if (Disc != null) Disc.Dispose(); }
        }

        // Pictures from Steam's and Epic's caches on this PC; a set whose games aren't here gets a plain blue design.
        static Art FindArt(CatalogSet s, int frontW, int frontH)
        {
            var a = new Art();
            var tall = s.Games.Select(g => (UseRetail ? ArtCache.Get(g.AppId, "box") : null) ?? ArtCache.Get(g.AppId, "cover") ?? Safe(() => Stores.FindWideArt(g.AppId, false))).Where(f => f != null).ToList();
            var wide = s.Games.Select(g => ArtCache.Get(g.AppId, "hero") ?? Safe(() => Stores.FindWideArt(g.AppId, true))).Where(f => f != null).ToList();
            a.Collage = s.Games.Count > 1 && tall.Count > 0;
            if (a.Collage) a.Front = Banner.Make(s.Name, tall.Take(6).ToList(), frontW, frontH, false);
            else if (tall.Count > 0) a.Front = Banner.Load(tall[0]);
            else if (wide.Count > 0) a.Front = Banner.Load(wide[0]);
            bool steamOne = s.Games.Count == 1 && !Stores.IsEpic(s.Games[0].AppId) && !IsGog(s.Games[0].AppId) && !Stores.IsEa(s.Games[0].AppId) && !Stores.IsUbisoft(s.Games[0].AppId);
            string one = s.Games.Count == 1 ? s.Games[0].AppId : null;
            string hero = one == null ? null : ArtCache.Get(one, "hero") ?? (steamOne ? Safe(() => SetupLook.SteamFile(one, "library_hero", ".jpg")) : null);
            // Steam keeps each game's logo as its own picture with a clear background: the disc uses it for the name
            if (one != null) a.Logo = Banner.Load(ArtCache.Get(one, "logo") ?? (steamOne ? Safe(() => SetupLook.SteamFile(one, "library_logo", ".png")) : null));
            if (s.Games.Count > 1 && tall.Count > 1) a.Wide = Banner.Make(s.Name, tall.Take(6).ToList(), frontW, frontW * 9 / 16, false);
            else a.Wide = Banner.Load(hero ?? wide.FirstOrDefault() ?? tall.FirstOrDefault());
            if (UseRetail && one != null)
            {
                a.Retail = ArtCache.Get(one, "box") != null;
                a.Disc = Banner.Load(ArtCache.Get(one, "disc"));
            }
            return a;
        }

        // Set by the cover window from the "Retail box art" tick: real box and disc scans from LaunchBox, when downloaded.
        public static bool UseRetail;

        // Which parts go on the back of a single game's case. Off by default: rating, genres, languages (for completionists).
        public static readonly string[] AllParts = { "description", "features", "shots", "requirements", "credits", "genres", "rating", "languages", "badge" };
        static readonly string[] OffParts = { "genres", "languages" };
        static HashSet<string> _hidden;
        public static HashSet<string> Hidden
        {
            get
            {
                if (_hidden == null)
                {
                    string h = null;
                    try { h = Settings.Load().BackHidden; } catch (Exception) { }
                    // what earlier test versions saved as their defaults (ratings off) counts as not chosen yet: ratings are on now
                    if (h == "genres,rating,languages" || h == "genres,rating,languages,badge") h = null;
                    _hidden = new HashSet<string>((h ?? string.Join(",", OffParts)).Split(',').Where(x => x != ""));
                }
                return _hidden;
            }
            set { _hidden = value; }
        }
        public static bool Shows(string part)
        {
            // what this release has (see Features): the back cover details in 1.8, ratings and badges in 1.9
            if ((part == "rating" || part == "badge") && !Features.BookletsAndBadges) return false;
            if (part != "rating" && part != "badge" && !Features.BackCovers) return false;
            return !Hidden.Contains(part);
        }

        static string Safe(Func<string> f) { try { return f(); } catch (Exception) { return null; } }

        public static Bitmap Render(CatalogSet s, CoverKind k, int disc = 1, int dpi = Dpi)
        {
            _dpi = dpi;
            _art = s.Art ?? new Dictionary<string, ArtPos>();
            SizeF sheet = SheetMm(k);
            _look = LookFor(s);
            var bmp = new Bitmap(Px(sheet.Width), Px(sheet.Height), PixelFormat.Format24bppRgb);
            bmp.SetResolution(D, D);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.PageUnit = GraphicsUnit.Pixel;
                if (IsBooklet(k))
                {
                    // two pages side by side, folded in the middle. Outside: the back page on the left, the cover on the right.
                    // Inside (printed on the other side, flipped on the short edge): requirements on the left, screenshots on the right.
                    SizeF pg = PageMm(k);
                    bool small = k == CoverKind.JewelInside || k == CoverKind.JewelOutside;
                    using (Art a = FindArt(s, Px(pg.Width), Px(pg.Height)))
                    {
                        RectangleF lt = Mm(Margin, Margin, pg.Width, pg.Height), rt = Mm(Margin + pg.Width, Margin, pg.Width, pg.Height);
                        RectangleF lp = Bleeds(Margin, Margin, pg.Width, pg.Height, true, true, false, true), rp = Bleeds(Margin + pg.Width, Margin, pg.Width, pg.Height, false, true, true, true);
                        if (IsBookletInside(k)) { InsideLeft(g, s, a, lt, lp, small); InsideRight(g, s, a, rt, rp); }
                        else { Back(g, s, a, lt, lp, small); Front(g, s, a, rt, rp, CaseOf(k)); }
                        using (var fold = new Pen(Color.FromArgb(70, 255, 255, 255), P(0.2f)) { DashPattern = new[] { 6f, 6f } })
                            g.DrawLine(fold, rt.X, rt.Y, rt.X, rt.Bottom);
                        Marks(g, Margin, Margin, pg.Width * 2, pg.Height, new[] { pg.Width });
                    }
                }
                else if (k == CoverKind.DiscLabel)
                {
                    // a collection's disc shows the games that are on that disc, not the whole collection
                    bool perDisc = s.Games.Count > 1 && Features.CollectionCovers;      // 2.0
                    List<CatalogGame> here = perDisc ? GamesOnDisc(s, disc) : s.Games;
                    var part = perDisc ? new CatalogSet { Name = s.Name, Total = s.Total, Media = s.Media, Games = here, Art = s.Art } : s;
                    using (Art a = FindArt(part, Px(120), Px(120)))
                    {
                        // a collection's disc with one game on it can use that game's real disc scan; with two, the art of both
                        if (perDisc) { if (a.Logo != null) { a.Logo.Dispose(); a.Logo = null; } if (a.Disc != null && here.Count > 1) { a.Disc.Dispose(); a.Disc = null; } }
                        Label(g, s, a, disc, perDisc ? here : null);
                    }
                }
                else if (k == CoverKind.JewelCase)
                {
                    float fx = Margin + 15, fy = Margin;     // the front centred over the wider back
                    using (Art a = FindArt(s, Px(120), Px(120)))
                    {
                        Front(g, s, a, Mm(fx, fy, 120, 120), Bleeds(fx, fy, 120, 120, true, true, true, true), k);
                        float by = Margin * 2 + 120;
                        RectangleF back = Mm(Margin + 6.5f, by, 137, 118);
                        Back(g, s, a, back, Bleeds(Margin + 6.5f, by, 137, 118, false, true, false, true), true);
                        Spine(g, s, Mm(Margin, by, 6.5f, 118), Bleeds(Margin, by, 6.5f, 118, true, true, false, true), false);
                        Spine(g, s, Mm(Margin + 143.5f, by, 6.5f, 118), Bleeds(Margin + 143.5f, by, 6.5f, 118, false, true, true, true), true);
                        Marks(g, Margin + 15, fy, 120, 120, new float[0]);
                        Marks(g, Margin, by, 150, 118, new[] { 6.5f, 143.5f });
                    }
                }
                else
                {
                    float w = k == CoverKind.DvdCase ? 273 : 267, h = k == CoverKind.DvdCase ? 183 : 149, sp = k == CoverKind.DvdCase ? 14 : 11, panel = (w - sp) / 2;
                    using (Art a = FindArt(s, Px(panel), Px(h)))
                    {
                        Back(g, s, a, Mm(Margin, Margin, panel, h), Bleeds(Margin, Margin, panel, h, true, true, false, true), false);
                        Spine(g, s, Mm(Margin + panel, Margin, sp, h), Bleeds(Margin + panel, Margin, sp, h, false, true, false, true), true, BandMm(k));
                        Front(g, s, a, Mm(Margin + panel + sp, Margin, panel, h), Bleeds(Margin + panel + sp, Margin, panel, h, false, true, true, true), k);
                        Marks(g, Margin, Margin, w, h, new[] { panel, panel + sp });
                    }
                }
            }
            return bmp;
        }

        static int Px(float mm) { return (int)Math.Round(mm * D / 25.4f); }
        static float P(float mm) { return mm * D / 25.4f; }
        static RectangleF Mm(float x, float y, float w, float h) { return new RectangleF(P(x), P(y), P(w), P(h)); }

        // The area a panel paints: its trim plus bleed on the outer edges.
        static RectangleF Bleeds(float x, float y, float w, float h, bool l, bool t, bool r, bool b)
        {
            float x0 = x - (l ? Bleed : 0), y0 = y - (t ? Bleed : 0), x1 = x + w + (r ? Bleed : 0), y1 = y + h + (b ? Bleed : 0);
            return Mm(x0, y0, x1 - x0, y1 - y0);
        }

        static readonly Color Blue = Color.FromArgb(37, 99, 235);
        static Color Navy { get { return _look.Back; } }      // the background of the back, spine and label for this store
        static Color Pale { get { return _look.Pale; } }

        // Fills the area with the picture, cropped to fit. With a key, the person's own move and zoom for that art are used,
        // kept so the picture still covers the whole area.
        static void CoverFill(Graphics g, Image img, RectangleF area, float focusY, string key = null)
        {
            ArtPos pos;
            if (key == null || _art == null || !_art.TryGetValue(key, out pos)) pos = new ArtPos();
            float scale = Math.Max(area.Width / img.Width, area.Height / img.Height) * Math.Max(1, pos.Zoom);
            float w = img.Width * scale, h = img.Height * scale;
            float x = area.X - (w - area.Width) / 2 + pos.X * area.Width, y = area.Y - (h - area.Height) * focusY + pos.Y * area.Height;
            x = Math.Min(area.X, Math.Max(area.Right - w, x));
            y = Math.Min(area.Y, Math.Max(area.Bottom - h, y));
            var state = g.Save();
            g.SetClip(area);
            g.DrawImage(img, x, y, w, h);
            g.Restore(state);
        }

        // Where each piece of art sits on the sheet, in millimetres, so the cover window knows what is being dragged.
        public static List<KeyValuePair<string, RectangleF>> Areas(CoverKind k)
        {
            var l = new List<KeyValuePair<string, RectangleF>>();
            Action<string, float, float, float, float> add = (n, x, y, w, h) => l.Add(new KeyValuePair<string, RectangleF>(n, new RectangleF(x, y, w, h)));
            if (IsBookletInside(k)) return l;      // no art to move inside
            if (IsBooklet(k))
            {
                SizeF pg = PageMm(k);
                add("back", Margin, Margin, pg.Width, pg.Height);
                add("front", Margin + pg.Width, Margin, pg.Width, pg.Height);
                return l;
            }
            if (k == CoverKind.DiscLabel) add("disc", Margin, Margin, 120, 120);
            else if (k == CoverKind.JewelCase) { add("front", Margin + 15, Margin, 120, 120); add("back", Margin + 6.5f, Margin * 2 + 120, 137, 118); }
            else
            {
                float w = k == CoverKind.DvdCase ? 273 : 267, h = k == CoverKind.DvdCase ? 183 : 149, sp = k == CoverKind.DvdCase ? 14 : 11, panel = (w - sp) / 2;
                add("back", Margin, Margin, panel, h);
                add("front", Margin + panel + sp, Margin, panel, h);
            }
            return l;
        }

        static string MediaWord(CatalogSet s, CoverKind k)
        {
            string m = (s.Media ?? "").ToUpperInvariant();
            if (m.Contains("BD")) return "BLU-RAY";
            if (m.Contains("DVD")) return "DVD";
            if (m.Contains("CD")) return "CD-ROM";
            if (m.Contains("USB")) return "USB";
            return k == CoverKind.BluRayCase ? "BLU-RAY" : k == CoverKind.JewelCase ? "CD-ROM" : "DVD";
        }

        // GOG games will get IDs of "g" and their product number when ShelfPress supports them.
        public static bool IsGog(string id) { return Gog.IsGog(id); }

        static List<string> StoresOf(CatalogSet s)
        {
            var l = new List<string>();
            if (s.Games.Any(x => !Stores.IsEpic(x.AppId) && !IsGog(x.AppId) && !Stores.IsEa(x.AppId) && !Stores.IsUbisoft(x.AppId))) l.Add("Steam");
            if (s.Games.Any(x => Stores.IsEpic(x.AppId))) l.Add("Epic Games");
            if (s.Games.Any(x => IsGog(x.AppId))) l.Add("GOG");
            if (s.Games.Any(x => Stores.IsEa(x.AppId))) l.Add("EA");
            if (s.Games.Any(x => Stores.IsUbisoft(x.AppId))) l.Add("Ubisoft");
            if (l.Count == 0) l.Add("Steam");
            return l;
        }

        static string Store(CatalogSet s) { return string.Join(" and ", StoresOf(s)); }

        // What goes in the band on the right: the store's name in plain text, never its logo.
        static string StoreWord(CatalogSet s)
        {
            var l = StoresOf(s);
            return l.Count == 1 ? l[0].ToUpperInvariant() : string.Join(" + ", l.Select(x => x == "Epic Games" ? "EPIC" : x.ToUpperInvariant()));
        }

        static string Launchers(CatalogSet s)
        {
            return string.Join(" and ", StoresOf(s).Where(x => x != "GOG").Select(x => x == "Steam" ? "Steam" : x == "EA" ? "the EA app" : x == "Ubisoft" ? "Ubisoft Connect" : "the Epic Games Launcher"));
        }

        // Each store gets its own colours for our band: navy and ShelfPress blue for Steam, black with an orange stripe for Epic,
        // purple for GOG. A set from more than one store keeps the ShelfPress colours.
        struct Look { public Color Top, Bottom, Stripe, Body, Back, Pale; }

        [ThreadStatic] static Look _look;

        static Look LookFor(CatalogSet s)
        {
            var l = StoresOf(s);
            if (l.Count == 1 && l[0] == "Epic Games")
                return new Look { Top = Color.FromArgb(42, 42, 44), Bottom = Color.FromArgb(14, 14, 16), Stripe = Color.FromArgb(245, 128, 32), Body = Color.FromArgb(52, 52, 56), Back = Color.FromArgb(16, 16, 18), Pale = Color.FromArgb(200, 202, 208) };
            if (l.Count == 1 && l[0] == "EA")
                return new Look { Top = Color.FromArgb(70, 24, 30), Bottom = Color.FromArgb(28, 9, 12), Stripe = Color.FromArgb(240, 68, 80), Body = Color.FromArgb(96, 32, 40), Back = Color.FromArgb(22, 10, 12), Pale = Color.FromArgb(246, 196, 200) };
            if (l.Count == 1 && l[0] == "Ubisoft")
                return new Look { Top = Color.FromArgb(16, 40, 70), Bottom = Color.FromArgb(6, 14, 28), Stripe = Color.FromArgb(56, 196, 230), Body = Color.FromArgb(20, 60, 100), Back = Color.FromArgb(8, 16, 28), Pale = Color.FromArgb(180, 228, 245) };
            if (l.Count == 1 && l[0] == "GOG")
                return new Look { Top = Color.FromArgb(76, 36, 120), Bottom = Color.FromArgb(32, 13, 56), Stripe = Color.FromArgb(178, 112, 242), Body = Color.FromArgb(88, 44, 140), Back = Color.FromArgb(24, 12, 40), Pale = Color.FromArgb(214, 190, 245) };
            return new Look { Top = Color.FromArgb(29, 52, 97), Bottom = Color.FromArgb(11, 20, 36), Stripe = Blue, Body = Color.FromArgb(30, 74, 150), Back = Color.FromArgb(13, 22, 38), Pale = Color.FromArgb(185, 205, 247) };
        }

        static void Front(Graphics g, CatalogSet s, Art a, RectangleF trim, RectangleF paint, CoverKind k)
        {
            using (var b = new LinearGradientBrush(paint, _look.Body, Navy, 90F)) g.FillRectangle(b, paint);
            // the art starts under the band, top first, so the game's logo at the top of its cover stays in view
            float under = trim.Y + P(BandMm(k)) + P(1.2f);
            if (a.Retail && a.Front != null) { CoverFill(g, a.Front, paint, 0.5f, "front"); return; }
            if (a.Front != null) CoverFill(g, a.Front, new RectangleF(paint.X, under, paint.Width, paint.Bottom - under), 0f, "front");
            else Title(g, s.Name, new RectangleF(trim.X + P(8), trim.Y + trim.Height * 0.35f, trim.Width - P(16), trim.Height * 0.3f), P(14), StringAlignment.Center);

            // ShelfPress's band across the top: our disc mark and the disc type on the left, the store on the right.
            // It carries on over the spine at the same height, so the set reads as one.
            float band = P(BandMm(k));
            Band(g, paint.X, paint.Y, paint.Width, trim.Y + band);
            float mid = trim.Y + band / 2, mark = band * 0.56f;
            Mark(g, trim.X + P(4) + mark / 2, mid, mark);
            using (var bold = new Font("Segoe UI", band * 0.36f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var thin = new Font("Segoe UI", band * 0.36f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var left = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (var right = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (var pale = new SolidBrush(Pale))
            {
                float x = trim.X + P(4) + mark + P(2.5f);
                g.DrawString("PC", bold, Brushes.White, x, mid, left);
                g.DrawString(MediaWord(s, k), thin, pale, x + (g.MeasureString("PC", bold, PointF.Empty, StringFormat.GenericTypographic).Width + P(1.6f)), mid, left);
                g.DrawString(StoreWord(s), bold, Brushes.White, new RectangleF(trim.X, trim.Y, trim.Width - P(4), band), right);
            }

            if (a.Collage)
            {
                // the collection's name above the disc count, fading the art behind it so it reads
                var fade = new RectangleF(paint.X, trim.Bottom - trim.Height * 0.48f, paint.Width, paint.Bottom - (trim.Bottom - trim.Height * 0.48f));
                using (var b = new LinearGradientBrush(RectangleF.Inflate(fade, 0, 2), Color.FromArgb(0, Navy), Navy, 90F))
                {
                    b.InterpolationColors = new ColorBlend { Colors = new[] { Color.FromArgb(0, Navy), Color.FromArgb(200, Navy), Color.FromArgb(245, Navy) }, Positions = new[] { 0f, 0.45f, 1f } };
                    g.FillRectangle(b, fade);
                }
                string ba, bw;
                bool badge = Shows("badge") && AgeOf(RatingOf(s), out ba, out bw);      // the title sits above the age badge
                float pad = P(k == CoverKind.JewelCase ? 5 : 7), bottom = trim.Bottom - P(badge ? 22 : s.Total > 1 ? 14 : 7);
                if (Features.CollectionCovers) FancyTitle(g, s, new RectangleF(trim.X + pad, bottom - trim.Height * 0.24f, trim.Width - 2 * pad, trim.Height * 0.24f), P(k == CoverKind.JewelCase ? 8 : 10.5f));
                else Title(g, s.Name, new RectangleF(trim.X + pad, bottom - trim.Height * 0.2f, trim.Width - 2 * pad, trim.Height * 0.2f), P(k == CoverKind.JewelCase ? 7 : 9), StringAlignment.Center);
            }

            if (s.Total > 1)
            {
                // bottom left, a plate with a little disc and the count; the age badge goes bottom right
                string discs = s.Total + " DISCS";
                using (var f = new Font("Segoe UI", P(3.2f), FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    SizeF sz = g.MeasureString(discs, f, PointF.Empty, StringFormat.GenericTypographic);
                    float h = P(7), icon = h * 0.58f;
                    var r = new RectangleF(trim.X + P(4), trim.Bottom - h - P(5), P(2.6f) + icon + P(1.8f) + sz.Width + P(2.8f), h);
                    Plate(g, r, h / 2);
                    float cx = r.X + P(2.6f) + icon / 2, cy = r.Y + h / 2;
                    using (var disc = new LinearGradientBrush(new RectangleF(cx - icon / 2, cy - icon / 2, icon, icon), Color.White, Pale, 45F))
                        g.FillEllipse(disc, cx - icon / 2, cy - icon / 2, icon, icon);
                    using (var hole = new SolidBrush(Navy)) g.FillEllipse(hole, cx - icon * 0.14f, cy - icon * 0.14f, icon * 0.28f, icon * 0.28f);
                    using (var ring = new Pen(Color.FromArgb(120, _look.Stripe), P(0.25f))) g.DrawEllipse(ring, cx - icon * 0.3f, cy - icon * 0.3f, icon * 0.6f, icon * 0.6f);
                    using (var sf = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center })
                        Shadowed(g, discs, f, Color.White, new RectangleF(cx + icon / 2 + P(1.8f), r.Y, sz.Width + P(2), h), sf);
                }
            }
            AgeBadge(g, s, trim);
        }

        // ShelfPress's own age badge, bottom right of the front: the age in big type and a word under it, in the store's colours.
        // Not the ESRB or PEGI icon (those are their trademarks), just what the rating says.
        static void AgeBadge(Graphics g, CatalogSet s, RectangleF trim)
        {
            if (!Shows("badge")) return;
            float w = P(12.5f), h = P(15);
            BadgeAt(g, RatingOf(s), new RectangleF(trim.Right - w - P(4), trim.Bottom - h - P(5), w, h));
        }

        // The age badge itself, in any box (the front cover's corner, or the side of a disc label).
        static void BadgeAt(Graphics g, string rating, RectangleF r)
        {
            string age, word;
            if (!AgeOf(rating, out age, out word)) return;
            float w = r.Width, h = r.Height, k = h / P(15);
            Plate(g, r, P(2) * k);
            // the word sits on a band of the store's colour across the bottom, with a fine line above it
            float split = r.Y + h * 0.66f;
            using (var clip = Rounded(RectangleF.Inflate(r, -P(0.9f), -P(0.9f)), P(1.3f)))
            {
                var state = g.Save();
                g.SetClip(clip);
                var band = new RectangleF(r.X, split, w, r.Bottom - split);
                using (var b = new LinearGradientBrush(RectangleF.Inflate(band, 0, 1), Mix(_look.Stripe, Color.White, 0.15f), Mix(_look.Stripe, Navy, 0.35f), 90F)) g.FillRectangle(b, band);
                g.Restore(state);
            }
            using (var line = new Pen(Color.FromArgb(150, 255, 255, 255), P(0.2f))) g.DrawLine(line, r.X + P(0.9f), split, r.Right - P(0.9f), split);
            using (var big = FitBold(g, age, P(age.Length > 3 ? 4.4f : 5.8f) * k, w * 0.84f))
            using (var small = FitBold(g, word, P(word.Length > 7 ? 1.65f : 2.05f) * k, w * 0.9f))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip })
            {
                Shadowed(g, age, big, Color.White, new RectangleF(r.X - w, r.Y + h * 0.04f, w * 3, split - r.Y), sf);
                Shadowed(g, word, small, Color.White, new RectangleF(r.X - w, split, w * 3, r.Bottom - split - P(0.5f) * k), sf);
            }
        }

        // A bold font no bigger than start that fits the text in the width.
        static Font FitBold(Graphics g, string text, float start, float width)
        {
            for (float size = start; ; size *= 0.94f)
            {
                var f = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
                if (g.MeasureString(text, f, PointF.Empty, StringFormat.GenericTypographic).Width <= width || size < start * 0.5f) return f;
                f.Dispose();
            }
        }

        // A raised plate for the front's badges: a soft shadow under it, a gradient from the store's colour to navy, a glossy top
        // and a double edge (the store's colour outside, a fine light line inside).
        static void Plate(Graphics g, RectangleF r, float rad)
        {
            for (int i = 3; i >= 1; i--)
                using (var sh = Rounded(new RectangleF(r.X + P(0.35f) * i, r.Y + P(0.5f) * i, r.Width, r.Height), rad))
                using (var b = new SolidBrush(Color.FromArgb(38, 0, 0, 0))) g.FillPath(b, sh);
            using (var body = Rounded(r, rad))
            {
                using (var b = new LinearGradientBrush(RectangleF.Inflate(r, 0, 1), Mix(_look.Stripe, Navy, 0.55f), Mix(Navy, Color.Black, 0.35f), 90F)) g.FillPath(b, body);
                var top = new RectangleF(r.X, r.Y, r.Width, r.Height * 0.5f);
                var state = g.Save();
                g.SetClip(body);
                using (var gloss = new LinearGradientBrush(RectangleF.Inflate(top, 0, 1), Color.FromArgb(70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90F)) g.FillRectangle(gloss, top);
                g.Restore(state);
                using (var pen = new Pen(_look.Stripe, P(0.5f))) g.DrawPath(pen, body);
            }
            float inset = P(0.9f);
            using (var inner = Rounded(RectangleF.Inflate(r, -inset, -inset), Math.Max(P(0.4f), rad - inset)))
            using (var pen = new Pen(Color.FromArgb(70, 255, 255, 255), P(0.2f))) g.DrawPath(pen, inner);
        }

        static GraphicsPath Rounded(RectangleF r, float rad)
        {
            rad = Math.Min(rad, Math.Min(r.Width, r.Height) / 2);
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, rad * 2, rad * 2, 180, 90);
            p.AddArc(r.Right - rad * 2, r.Y, rad * 2, rad * 2, 270, 90);
            p.AddArc(r.Right - rad * 2, r.Bottom - rad * 2, rad * 2, rad * 2, 0, 90);
            p.AddArc(r.X, r.Bottom - rad * 2, rad * 2, rad * 2, 90, 90);
            p.CloseFigure();
            return p;
        }

        static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        // A single game's rating, or for a collection the highest rating among its games.
        static string RatingOf(CatalogSet s)
        {
            if (s.Games.Count == 1) return s.Rating ?? s.Games[0].Rating;
            string best = null; int bestAge = -1;
            foreach (CatalogGame x in s.Games)
            {
                string a, w;
                if (!AgeOf(x.Rating, out a, out w)) continue;
                int n = a == "ALL" ? 0 : int.Parse(new string(a.Where(char.IsDigit).ToArray()));
                if (n > bestAge) { bestAge = n; best = x.Rating; }
            }
            return best;
        }

        // "ESRB: Rated M (Mature 17+)" -> "Rated M", for a collection's game list.
        static string ShortRating(string r)
        {
            if (string.IsNullOrWhiteSpace(r)) return "";
            int at = r.IndexOf(" (", StringComparison.Ordinal);
            return (r.StartsWith("ESRB: ", StringComparison.Ordinal) ? r.Substring(6) : r).Split('(')[0].Trim();
        }

        // "ESRB: Rated M (Mature 17+)" -> 17+ / MATURE, "PEGI 18" -> 18+ / ADULTS, "Ages 16+" -> 16+ / AGES.
        public static bool AgeOf(string rating, out string age, out string word)
        {
            age = word = null;
            if (string.IsNullOrWhiteSpace(rating)) return false;
            string r = rating.Trim();
            Match esrb = Regex.Match(r, @"Rated\s+(EC|E10\+|AO|E|T|M)(?![A-Za-z0-9+])", RegexOptions.IgnoreCase);
            if (esrb.Success)
            {
                switch (esrb.Groups[1].Value.ToUpperInvariant())
                {
                    case "EC": age = "3+"; word = "EARLY"; break;
                    case "E": age = "ALL"; word = "EVERYONE"; break;
                    case "E10+": age = "10+"; word = "EVERYONE"; break;
                    case "T": age = "13+"; word = "TEEN"; break;
                    case "M": age = "17+"; word = "MATURE"; break;
                    case "AO": age = "18+"; word = "ADULTS"; break;
                }
                return age != null;
            }
            Match n = Regex.Match(r, @"(\d{1,2})");
            if (!n.Success) return false;
            int a = int.Parse(n.Value);
            age = a + "+";
            word = a >= 18 ? "ADULTS" : a >= 16 ? "MATURE" : a >= 12 ? "TEEN" : "ALL AGES";
            return true;
        }

        // Text with a soft dark shadow, for words sitting straight on the art.
        static void Shadowed(Graphics g, string text, Font f, Color color, RectangleF box, StringFormat sf)
        {
            float off = Math.Max(1, f.Size * 0.06f);
            using (var sh = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
            {
                g.DrawString(text, f, sh, new RectangleF(box.X + off, box.Y + off, box.Width, box.Height), sf);
                g.DrawString(text, f, sh, new RectangleF(box.X + off / 2, box.Y + off / 2, box.Width, box.Height), sf);
            }
            using (var b = new SolidBrush(color)) g.DrawString(text, f, b, box, sf);
        }

        static float BandMm(CoverKind k) { return k == CoverKind.JewelCase ? 9 : 12; }


        // A gradient band from y0 down to bottom, with a thin ShelfPress-blue stripe under it.
        static void Band(Graphics g, float x, float y0, float w, float bottom)
        {
            var r = new RectangleF(x, y0, w, bottom - y0);
            using (var b = new LinearGradientBrush(RectangleF.Inflate(r, 0, 2), _look.Top, _look.Bottom, 90F)) g.FillRectangle(b, r);
            using (var b = new SolidBrush(_look.Stripe)) g.FillRectangle(b, x, bottom, w, P(1.2f));
        }

        // ShelfPress's own mark: a disc, drawn as a white ring with its hole.
        static void Mark(Graphics g, float cx, float cy, float size)
        {
            float r = size / 2;
            using (var pen = new Pen(Color.White, size * 0.16f)) g.DrawEllipse(pen, cx - r * 0.84f, cy - r * 0.84f, r * 1.68f, r * 1.68f);
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, cx - r * 0.26f, cy - r * 0.26f, r * 0.52f, r * 0.52f);
            using (var pen = new Pen(Color.FromArgb(150, Pale), size * 0.07f)) g.DrawArc(pen, cx - r * 0.55f, cy - r * 0.55f, r * 1.1f, r * 1.1f, 200, 70);
        }

        static void Badge(Graphics g, string text, RectangleF r)
        {
            using (var b = new SolidBrush(Blue)) g.FillRectangle(b, r);
            using (var f = new Font("Segoe UI", r.Height * 0.62f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(text, f, Brushes.White, r, sf);
        }

        // The biggest bold title that fits the box, down to a smallest size.
        static void Title(Graphics g, string text, RectangleF box, float start, StringAlignment align)
        {
            using (var sf = new StringFormat { Alignment = align, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisWord })
                for (float size = start; ; size *= 0.92f)
                    using (var f = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        SizeF need = g.MeasureString(text, f, (int)box.Width, sf);
                        if (need.Height <= box.Height || size < P(2.2f))
                        {
                            // a soft shadow keeps the title readable on bright art
                            float off = Math.Max(1, size * 0.05f);
                            using (var sh = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) g.DrawString(text, f, sh, new RectangleF(box.X + off, box.Y + off, box.Width, box.Height), sf);
                            g.DrawString(text, f, Brushes.White, box, sf);
                            return;
                        }
                    }
        }

        // A collection's name on its front: "3-GAME COLLECTION" between two fine lines above it, the name in big letters
        // filled white to pale with an edge in the store's colour and a soft glow, then a line with a small diamond under it.
        static void FancyTitle(Graphics g, CatalogSet s, RectangleF box, float start)
        {
            float headH = P(4.2f), footH = P(3.4f);
            var room = new RectangleF(box.X, box.Y + headH, box.Width, box.Height - headH - footH);
            var family = new FontFamily("Segoe UI");
            var style = FontStyle.Bold;
            List<string> lines = null;
            float size = start;
            GraphicsPath text = null;
            for (; ; size *= 0.93f)
            {
                foreach (var tryLines in new[] { new List<string> { s.Name }, TwoLines(s.Name) })
                {
                    if (tryLines == null) continue;
                    var path = new GraphicsPath();
                    float lineH = size * 1.08f;
                    for (int i = 0; i < tryLines.Count; i++)
                        using (var sf = new StringFormat { Alignment = StringAlignment.Center })
                            path.AddString(tryLines[i], family, (int)style, size, new RectangleF(0, i * lineH, room.Width * 4, lineH * 1.4f), sf);
                    RectangleF b = path.GetBounds();
                    if (b.Width <= room.Width && b.Height <= room.Height || size < P(2.5f)) { text = path; lines = tryLines; break; }
                    path.Dispose();
                }
                if (text != null) break;
            }
            // centre the text in its room, sitting low so it stays close to the line under it
            RectangleF tb = text.GetBounds();
            using (var m = new Matrix())
            {
                m.Translate(room.X + (room.Width - tb.Width) / 2 - tb.X, room.Bottom - tb.Height - tb.Y);
                text.Transform(m);
            }
            tb = text.GetBounds();

            var smooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // glow: a few wide, see-through dark edges behind the letters
            for (int i = 4; i >= 1; i--)
                using (var glow = new Pen(Color.FromArgb(40, 0, 0, 0), size * 0.06f * i) { LineJoin = LineJoin.Round })
                    g.DrawPath(glow, text);
            using (var edge = new Pen(Mix(_look.Stripe, Navy, 0.25f), size * 0.07f) { LineJoin = LineJoin.Round }) g.DrawPath(edge, text);
            using (var fill = new LinearGradientBrush(RectangleF.Inflate(tb, 0, 1), Color.White, Mix(Pale, Color.White, 0.35f), 90F))
            {
                fill.InterpolationColors = new ColorBlend { Colors = new[] { Color.White, Color.White, Mix(Pale, _look.Stripe, 0.15f) }, Positions = new[] { 0f, 0.5f, 1f } };
                g.FillPath(fill, text);
            }
            text.Dispose();

            // above: "3-GAME COLLECTION" in spaced capitals between two fine lines
            string head = (s.Name ?? "").IndexOf("collection", StringComparison.OrdinalIgnoreCase) >= 0 ? s.Games.Count + " GAMES IN ONE SET" : s.Games.Count + "-GAME COLLECTION";      // no "Collection" twice
            using (var hf = new Font("Segoe UI", Math.Max(P(2.2f), Math.Min(P(3.2f), size * 0.3f)), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var stripe = new SolidBrush(Mix(_look.Stripe, Color.White, 0.25f)))
            {
                string spaced = string.Join("\u2009", head.ToCharArray());      // thin spaces between the letters
                SizeF hs = g.MeasureString(spaced, hf);
                float hy = tb.Y - P(1.2f) - hs.Height, cx = box.X + box.Width / 2;
                Shadowed(g, spaced, hf, stripe.Color, new RectangleF(cx - hs.Width / 2, hy, hs.Width, hs.Height), StringFormat.GenericDefault);
                float ly = hy + hs.Height / 2, gap = P(2), len = Math.Min(P(14), (box.Width - hs.Width) / 2 - gap);
                if (len > P(2))
                    using (var pen = new Pen(Color.FromArgb(200, stripe.Color), P(0.3f)))
                    {
                        g.DrawLine(pen, cx - hs.Width / 2 - gap - len, ly, cx - hs.Width / 2 - gap, ly);
                        g.DrawLine(pen, cx + hs.Width / 2 + gap, ly, cx + hs.Width / 2 + gap + len, ly);
                    }
            }
            // under: a line in the store's colour, fading at both ends, with a small diamond in the middle
            float uy = tb.Bottom + P(1.8f), half = Math.Min(tb.Width / 2 + P(4), box.Width / 2), ucx = box.X + box.Width / 2;
            var lineBox = new RectangleF(ucx - half, uy - P(0.3f), half * 2, P(0.6f));
            using (var lb = new LinearGradientBrush(RectangleF.Inflate(lineBox, 1, 0), Color.Transparent, _look.Stripe, 0F))
            {
                lb.InterpolationColors = new ColorBlend { Colors = new[] { Color.FromArgb(0, _look.Stripe), _look.Stripe, Color.FromArgb(0, _look.Stripe) }, Positions = new[] { 0f, 0.5f, 1f } };
                g.FillRectangle(lb, lineBox);
            }
            float d = P(1.3f);
            using (var dia = new GraphicsPath())
            {
                dia.AddPolygon(new[] { new PointF(ucx, uy - d), new PointF(ucx + d, uy), new PointF(ucx, uy + d), new PointF(ucx - d, uy) });
                using (var b = new SolidBrush(Mix(_look.Stripe, Color.White, 0.3f))) g.FillPath(b, dia);
                using (var pen = new Pen(Navy, P(0.25f))) g.DrawPath(pen, dia);
            }
            g.SmoothingMode = smooth;
        }

        // The name split into two lines of about the same length, or null for one word.
        static List<string> TwoLines(string name)
        {
            var words = (name ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2) return null;
            int best = 1; float bestDiff = float.MaxValue;
            for (int i = 1; i < words.Length; i++)
            {
                float diff = Math.Abs(string.Join(" ", words.Take(i)).Length - string.Join(" ", words.Skip(i)).Length);
                if (diff < bestDiff) { bestDiff = diff; best = i; }
            }
            return new List<string> { string.Join(" ", words.Take(best)), string.Join(" ", words.Skip(best)) };
        }

        static void Spine(Graphics g, CatalogSet s, RectangleF trim, RectangleF paint, bool topToBottom, float bandMm = 0)
        {
            using (var b = new LinearGradientBrush(paint, _look.Body, Navy, 0F)) g.FillRectangle(b, paint);
            bool thin = trim.Width < P(9);
            float band = P(bandMm);
            if (band > 0)
            {
                Band(g, paint.X, paint.Y, paint.Width, trim.Y + band);
                Mark(g, trim.X + trim.Width / 2, trim.Y + band / 2, Math.Min(trim.Width * 0.62f, band * 0.56f));
            }
            float start = trim.Y + (band > 0 ? band + P(4) : P(4)), end = trim.Bottom - (s.Total > 1 && !thin ? P(16) : P(4));
            var state = g.Save();
            g.TranslateTransform(trim.X + trim.Width / 2, topToBottom ? start : end);
            g.RotateTransform(topToBottom ? 90 : -90);
            using (var f = Fit(g, s.Name, end - start, trim.Width * 0.62f))
            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(s.Name, f, Brushes.White, new RectangleF(0, -trim.Width / 2, end - start, trim.Width), sf);
            g.Restore(state);
            if (s.Total > 1 && !thin)
                using (var f = new Font("Segoe UI", P(2.6f), FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (var b = new SolidBrush(Pale))
                    g.DrawString(s.Total + "\nDISCS", f, b, new RectangleF(trim.X, end + P(2), trim.Width, P(11)), sf);
        }

        static Font Fit(Graphics g, string text, float length, float height)
        {
            for (float size = height; ; size *= 0.92f)
            {
                var f = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
                if (g.MeasureString(text, f).Width <= length || size < P(1.8f)) return f;
                f.Dispose();
            }
        }

        static void Back(Graphics g, CatalogSet s, Art a, RectangleF trim, RectangleF paint, bool small)
        {
            using (var b = new SolidBrush(Navy)) g.FillRectangle(b, paint);
            bool one = s.Games.Count == 1;
            var shots = one && Shows("shots") ? Enumerable.Range(1, 3).Select(i => ArtCache.Get(s.Games[0].AppId, "shot" + i)).Where(x => x != null).ToList() : new List<string>();
            bool needs = one && Shows("requirements") && !string.IsNullOrWhiteSpace(s.Requirements);
            bool desc = one && Shows("description") && !string.IsNullOrWhiteSpace(s.Description);
            int more = (needs ? 1 : 0) + (desc ? 1 : 0) + (shots.Count > 0 ? 1 : 0);      // the more there is to say, the less room the art gets
            float artH = trim.Height * (!one ? (small ? 0.34f : 0.38f) : more >= 3 ? (small ? 0.12f : 0.17f) : more == 2 ? (small ? 0.22f : 0.27f) : more == 1 ? (small ? 0.36f : 0.42f) : (small ? 0.42f : 0.5f));
            var art = new RectangleF(paint.X, paint.Y, paint.Width, trim.Y - paint.Y + artH);
            if (a.Wide != null)
            {
                CoverFill(g, a.Wide, art, 0.35f, "back");
                var fade = new RectangleF(art.X, art.Y + art.Height * 0.45f, art.Width, art.Height * 0.55f + 1);
                var grad = RectangleF.Inflate(fade, 0, 2);     // a brush the exact size of the area leaves a thin line at its top
                using (var b = new LinearGradientBrush(grad, Color.FromArgb(0, Navy), Navy, 90F)) g.FillRectangle(b, fade);
            }
            float pad = P(small ? 6 : 8), y = trim.Y + artH;
            // small print above the "Requires..." lines: credits, genres and rating on one line, languages on the next
            var extra = new List<string>();
            if (one)
            {
                var first = new List<string>();
                if (Shows("credits") && !string.IsNullOrWhiteSpace(s.Credits)) first.Add(s.Credits);
                if (Shows("genres") && !string.IsNullOrWhiteSpace(s.Genres)) first.Add(s.Genres);
                if (Shows("rating") && !string.IsNullOrWhiteSpace(s.Rating)) first.Add(s.Rating);
                if (first.Count > 0) extra.Add(string.Join("  ·  ", first));
                if (Shows("languages") && !string.IsNullOrWhiteSpace(s.Languages)) extra.Add("Languages: " + s.Languages);
            }
            var inner = new RectangleF(trim.X + pad, y, trim.Width - 2 * pad, 0);
            Title(g, s.Name, new RectangleF(inner.X, y, inner.Width, P(small ? 11 : 14)), P(small ? 6 : 7.5f), StringAlignment.Near);
            y += P(small ? 12 : 15);

            long size = s.Games.Sum(x => x.Size);
            var lines = new List<string> { s.Total + (s.Total == 1 ? " disc" : " discs") + (string.IsNullOrEmpty(s.Media) ? "" : ", " + s.Media) + ", " + Text.Size(size) };
            lines.Add(Launchers(s) == "" ? "Installs on its own, no launcher needed" : "Installs to " + Launchers(s) + (StoresOf(s).Contains("GOG") ? " (GOG games install on their own)" : ""));
            using (var f = new Font("Segoe UI", P(small ? 2.7f : 3.2f), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var bold = new Font("Segoe UI", P(small ? 2.7f : 3.2f), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var pale = new SolidBrush(Pale))
            {
                foreach (string l in lines) { g.DrawString(l, f, pale, inner.X, y); y += f.Height * 1.15f; }
                y += f.Height * 0.6f;
                if (s.Games.Count > 1)
                {
                    float bottom = trim.Bottom - P(small ? 13 : 16);
                    var games = s.Games.ToList();      // in the collection's order: by release date, or the person's own
                    var thumbs = Shows("shots") && Features.CollectionCovers ? games.Select(x => ArtCache.Get(x.AppId, "shot1")).ToList() : games.Select(x => (string)null).ToList();
                    if (thumbs.Any(x => x != null))
                    {
                        // one screenshot per game, with its name and discs beside it, as many rows as fit
                        float rowH = Math.Min(P(small ? 9 : 13), (bottom - y) / Math.Max(1, games.Count));
                        if (rowH >= P(small ? 6 : 8))
                        {
                            float tw = rowH * 0.9f * 16f / 9f;
                            foreach (var pair in games.Zip(thumbs, (x, th) => new { x, th }))
                            {
                                float th = rowH * 0.9f;
                                var shot = new RectangleF(inner.X, y, tw, th);
                                if (pair.th != null) using (Image img = LoadImage(pair.th)) if (img != null) Shot(g, img, shot);
                                if (pair.th == null) using (var b = new SolidBrush(Color.FromArgb(40, 255, 255, 255))) g.FillRectangle(b, shot);
                                float tx = inner.X + tw + P(2.5f);
                                string where = pair.x.Discs.Count == 0 ? "" : (pair.x.Discs.Count == 1 ? "Disc " : "Discs ") + Text.Discs(pair.x.Discs);
                                using (var left = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                                {
                                    g.DrawString(pair.x.Name, bold, Brushes.White, new RectangleF(tx, y + th / 2 - f.Height * 1.05f, inner.Right - tx, f.Height * 1.2f), left);
                                    string sub = Join(where, pair.x.Year > 0 ? pair.x.Year.ToString() : null, Shows("rating") ? ShortRating(pair.x.Rating) : null);
                                    g.DrawString(sub, f, pale, new RectangleF(tx, y + th / 2 + f.Height * 0.05f, inner.Right - tx, f.Height * 1.2f), left);
                                }
                                y += rowH;
                                if (y + rowH > bottom + 1) break;
                            }
                            goto listed;
                        }
                    }
                    int fits = Math.Max(1, (int)((bottom - y) / (f.Height * 1.1f)));
                    foreach (CatalogGame x in games.Take(games.Count > fits ? fits - 1 : fits))
                    {
                        string where = x.Discs.Count == 0 ? "" : (x.Discs.Count == 1 ? "Disc " : "Discs ") + Text.Discs(x.Discs);
                        using (var right = new StringFormat { Alignment = StringAlignment.Far })
                            g.DrawString(where, f, pale, new RectangleF(inner.X, y, inner.Width, f.Height * 1.2f), right);
                        float room = inner.Width - g.MeasureString(where, f).Width - P(3);
                        using (var left = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                            g.DrawString(x.Name, bold, Brushes.White, new RectangleF(inner.X, y, room, f.Height * 1.2f), left);
                        y += f.Height * 1.1f;
                    }
                    if (games.Count > fits) g.DrawString("and " + (games.Count - fits + 1) + " more", f, pale, inner.X, y);
                    listed:;
                }
                else
                {
                    float bottom = trim.Bottom - P(small ? 11.5f : 14) - extra.Count * P(small ? 3.1f : 3.6f);
                    using (var stripe = new SolidBrush(_look.Stripe))
                    using (var small_ = new Font("Segoe UI", P(small ? 2.4f : 2.8f), FontStyle.Regular, GraphicsUnit.Pixel))
                    {
                        if (desc)
                        {
                            // the store's short description, up to five lines
                            float lh = small_.GetHeight(g);
                            var box = new RectangleF(inner.X, y, inner.Width, lh * 5.05f);
                            using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisWord })
                            {
                                SizeF used = g.MeasureString(s.Description, small_, new SizeF(box.Width, box.Height), sf);
                                g.DrawString(s.Description, small_, pale, box, sf);
                                y += Math.Min(box.Height, used.Height) + lh * 0.6f;
                            }
                        }
                        if (Shows("features") && !string.IsNullOrWhiteSpace(s.Features))
                        {
                            using (var fb = new Font("Segoe UI", P(small ? 2.3f : 2.7f), FontStyle.Bold, GraphicsUnit.Pixel))
                            using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                                g.DrawString(s.Features, fb, stripe, new RectangleF(inner.X, y, inner.Width, fb.Height * 1.3f), sf);
                            y += small_.GetHeight(g) * 1.7f;
                        }
                    }
                    // screenshots: three across, 16:9, only when there's still room for the requirements under them
                    float gap = P(1.5f), shotW = shots.Count == 0 ? 0 : (inner.Width - gap * 2) / 3f, shotH = shotW * 9f / 16f;
                    float needH = needs ? NeedsHeight(g, s.Requirements, small, inner.Width) : 0;
                    float room = bottom - y - (needs ? P(3f) + needH : 0), left = inner.X;
                    if (shots.Count > 0 && room < shotH && room >= shotH * 0.55f) { shotH = room; shotW = shotH * 16f / 9f; left = inner.X + (inner.Width - shotW * 3 - gap * 2) / 2f; }      // smaller, kept together in the middle
                    if (shots.Count > 0 && room >= shotH)
                    {
                        for (int i = 0; i < shots.Count; i++)
                            using (Image img = LoadImage(shots[i]))
                                if (img != null) Shot(g, img, new RectangleF(left + i * (shotW + gap), y, shotW, shotH));
                        y += shotH + P(2.5f);
                    }
                    if (needs) Needs(g, s.Requirements, new RectangleF(inner.X, y, inner.Width, bottom - y), small);
                }
            }
            using (var f = new Font("Segoe UI", P(small ? 2.1f : 2.5f), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var dim = new SolidBrush(Color.FromArgb(150, 165, 195)))
            {
                string need = Launchers(s) == "" ? "DRM-free: no launcher or account needed to install or play."
                    : "Requires " + Launchers(s) + " and the account that owns the game" + (s.Games.Count > 1 ? "s" : "") + ".";
                string made = (string.IsNullOrEmpty(s.Made) ? "" : "Made " + s.Made + " with ShelfPress") + (string.IsNullOrEmpty(s.SetId) ? "" : "   Set " + s.SetId.Substring(0, Math.Min(8, s.SetId.Length)));
                float fy = trim.Bottom - P(small ? 9 : 11);
                using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisWord })
                {
                    float ey = fy - extra.Count * P(small ? 3.1f : 3.6f);
                    using (var one_ = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    using (var pale = new SolidBrush(Pale))
                        foreach (string e in extra) { g.DrawString(e, f, pale, new RectangleF(inner.X, ey, inner.Width, f.Height * 1.2f), one_); ey += P(small ? 3.1f : 3.6f); }
                    g.DrawString(need, f, dim, new RectangleF(inner.X, fy, inner.Width, f.Height * 2.2f), sf);
                    g.DrawString(made, f, dim, inner.X, fy + f.Height * (g.MeasureString(need, f, (int)inner.Width).Height > f.Height * 1.5f ? 2.1f : 1.1f));
                }
            }
        }

        // ------------------------------------------------------------------ the inside of the case

        // Left inside (behind the front cover): system requirements. A collection gets one box per game; a single game gets its
        // description, features and details too.
        static void InsideLeft(Graphics g, CatalogSet s, Art a, RectangleF trim, RectangleF paint, bool small)
        {
            using (var b = new LinearGradientBrush(paint, Mix(_look.Body, Navy, 0.5f), Navy, 90F)) g.FillRectangle(b, paint);
            float pad = P(small ? 6 : 8), y = trim.Y + pad;
            var inner = new RectangleF(trim.X + pad, y, trim.Width - 2 * pad, trim.Height - 2 * pad);
            Title(g, s.Name, new RectangleF(inner.X, y, inner.Width, P(small ? 9 : 11)), P(small ? 5.5f : 6.5f), StringAlignment.Near);
            y += P(small ? 10 : 12.5f);
            using (var stripe = new SolidBrush(_look.Stripe)) g.FillRectangle(stripe, inner.X, y, P(18), P(0.6f));
            y += P(3.5f);
            float bottom = inner.Bottom;
            if (s.Games.Count == 1)
            {
                using (var f = new Font("Segoe UI", P(small ? 2.6f : 3.0f), FontStyle.Regular, GraphicsUnit.Pixel))
                using (var pale = new SolidBrush(Pale))
                using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisWord })
                {
                    if (!string.IsNullOrWhiteSpace(s.Description))
                    {
                        var box = new RectangleF(inner.X, y, inner.Width, f.GetHeight(g) * 8);
                        SizeF used = g.MeasureString(s.Description, f, new SizeF(box.Width, box.Height), sf);
                        g.DrawString(s.Description, f, pale, box, sf);
                        y += Math.Min(box.Height, used.Height) + P(3);
                    }
                    foreach (string line in new[] { s.Features, s.Credits, Join(s.Genres, s.Rating), string.IsNullOrWhiteSpace(s.Languages) ? null : "Languages: " + s.Languages })
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        SizeF used = g.MeasureString(line, f, (int)inner.Width);
                        g.DrawString(line, f, pale, new RectangleF(inner.X, y, inner.Width, used.Height + 2));
                        y += used.Height + P(1);
                    }
                    y += P(2);
                }
                if (!string.IsNullOrWhiteSpace(s.Requirements)) Needs(g, s.Requirements, new RectangleF(inner.X, y, inner.Width, bottom - y), small);
                return;
            }
            // a collection: one requirements box per game, in two columns when they don't fit in one
            var withNeeds = s.Games.Where(x => !string.IsNullOrWhiteSpace(x.Requirements)).ToList();
            if (withNeeds.Count == 0)
            {
                using (var f = new Font("Segoe UI", P(3f), FontStyle.Regular, GraphicsUnit.Pixel))
                using (var pale = new SolidBrush(Pale))
                    g.DrawString("System requirements weren't found for these games. Open the cover once while online to look them up.", f, pale, new RectangleF(inner.X, y, inner.Width, P(20)));
                return;
            }
            float colGap = P(3);
            // one full-width column keeps long lines readable: at the normal size if it fits, else a size smaller;
            // two columns only when even that doesn't fit
            int cols = 1;
            bool tight = small;
            if (withNeeds.Sum(x => NeedsHeight(g, x.Requirements, tight, inner.Width) + P(2.5f)) > bottom - y)
            {
                tight = true;
                if (withNeeds.Sum(x => NeedsHeight(g, x.Requirements, true, inner.Width) + P(2.5f)) > bottom - y) cols = 2;
            }
            float colW = (inner.Width - colGap * (cols - 1)) / cols;
            float[] colY = Enumerable.Repeat(y, cols).ToArray();
            foreach (CatalogGame x in withNeeds)
            {
                int c = Array.IndexOf(colY, colY.Min());
                float h = NeedsHeight(g, x.Requirements, tight, colW);
                if (colY[c] + P(3) > bottom) break;
                Needs(g, x.Requirements, new RectangleF(inner.X + c * (colW + colGap), colY[c], colW, Math.Min(h + P(1), bottom - colY[c])), tight, x.Name.ToUpperInvariant());
                colY[c] += h + P(2.5f);
            }
        }

        // Right inside (behind the disc tray, seen through a clear tray): the screenshots. A collection gets each game's
        // screenshot with its name; a single game gets its three screenshots.
        static void InsideRight(Graphics g, CatalogSet s, Art a, RectangleF trim, RectangleF paint)
        {
            using (var b = new SolidBrush(Navy)) g.FillRectangle(b, paint);
            if (a.Wide != null)
            {
                var state = g.Save();
                g.SetClip(paint);
                CoverFill(g, a.Wide, paint, 0.35f);
                using (var dim = new SolidBrush(Color.FromArgb(200, Navy))) g.FillRectangle(dim, paint);
                g.Restore(state);
            }
            float pad = P(8);
            var inner = RectangleF.Inflate(trim, -pad, -pad);
            var shots = s.Games.Count == 1
                ? Enumerable.Range(1, 3).Select(i => new KeyValuePair<string, string>(i == 1 ? s.Name : null, ArtCache.Get(s.Games[0].AppId, "shot" + i))).Where(p => p.Value != null).ToList()
                : s.Games.Select(x => new KeyValuePair<string, string>(x.Name, ArtCache.Get(x.AppId, "shot1"))).Where(p => p.Value != null).ToList();
            if (shots.Count == 0) return;
            // more than three games: two columns, so the pictures stay big enough to see
            int cols = shots.Count > 3 ? 2 : 1, rows = (shots.Count + cols - 1) / cols;
            float gap = P(3), colGap = P(4);
            float cellW = (inner.Width - colGap * (cols - 1)) / cols;
            using (var bold = new Font("Segoe UI", P(cols > 1 ? 2.8f : 3.2f), FontStyle.Bold, GraphicsUnit.Pixel))
            {
                // room for the names on up to two lines, so a long name is never cut short
                float labelH = s.Games.Count > 1 ? bold.GetHeight(g) * 2.25f : 0;
                float shotH = Math.Min(cellW * 9f / 16f, (inner.Height - (rows - 1) * gap) / rows - labelH);
                float shotW = shotH * 16f / 9f;
                float top = inner.Y + (inner.Height - rows * (shotH + labelH) - (rows - 1) * gap) / 2;
                for (int n = 0; n < shots.Count; n++)
                {
                    int c = n % cols, row = n / cols;
                    float cellX = inner.X + c * (cellW + colGap), y = top + row * (labelH + shotH + gap);
                    if (cols > 1 && n == shots.Count - 1 && c == 0) cellX = inner.X + (inner.Width - cellW) / 2;      // an odd one out sits in the middle
                    float x = cellX + (cellW - shotW) / 2;
                    if (labelH > 0) NameAbove(g, shots[n].Key, bold, new RectangleF(cellX, y, cellW, labelH));
                    using (Image img = LoadImage(shots[n].Value)) if (img != null) Shot(g, img, new RectangleF(x, y + labelH, shotW, shotH));
                }
            }
        }

        // A game's name over its picture: centred, on one line when it fits, otherwise two, getting smaller only if it must.
        static void NameAbove(Graphics g, string name, Font start, RectangleF box)
        {
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Far, Trimming = StringTrimming.Word })
                for (float size = start.Size; ; size *= 0.92f)
                    using (var f = new Font(start.FontFamily, size, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        SizeF need = g.MeasureString(name, f, (int)box.Width, sf);
                        if (need.Height <= box.Height + 1 && need.Width <= box.Width + 1 || size < start.Size * 0.6f)
                        {
                            Shadowed(g, name, f, Color.White, new RectangleF(box.X, box.Y, box.Width, box.Height - P(0.8f)), sf);
                            return;
                        }
                    }
        }

        static string Join(params string[] parts) { return string.Join("  ·  ", parts.Where(x => !string.IsNullOrWhiteSpace(x))); }

        static Image LoadImage(string file)
        {
            try { using (var fs = File.OpenRead(file)) using (var img = Image.FromStream(fs)) return new Bitmap(img); }
            catch (Exception) { return null; }
        }

        // A screenshot cut to fill its frame, with a thin light edge.
        static void Shot(Graphics g, Image img, RectangleF r)
        {
            float scale = Math.Max(r.Width / img.Width, r.Height / img.Height);
            float w = img.Width * scale, h = img.Height * scale;
            var state = g.Save();
            g.SetClip(r);
            g.DrawImage(img, r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
            g.Restore(state);
            using (var pen = new Pen(Color.FromArgb(90, 255, 255, 255), P(0.25f))) g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        }

        // The minimum system requirements box on the back: a heading, then "Label  value" lines, as many as fit.
        static void Needs(Graphics g, string text, RectangleF r, bool small) { Needs(g, text, r, small, "MINIMUM SYSTEM REQUIREMENTS"); }

        // How the requirement lines lay out in a box this wide: the label column's width, and for each line how many rows it
        // takes. A long value (like Windows 7's OS line) wraps onto more rows instead of being cut short.
        static List<KeyValuePair<string, int>> NeedRows(Graphics g, List<string> lines, float boxW, bool small, out float labelW)
        {
            using (var f = new Font("Segoe UI", P(small ? 2.3f : 2.7f), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var bold = new Font("Segoe UI", P(small ? 2.3f : 2.7f), FontStyle.Bold, GraphicsUnit.Pixel))
            {
                float lw = lines.Select(x => x.Contains(":") ? g.MeasureString(x.Substring(0, x.IndexOf(':')), bold).Width : 0f).DefaultIfEmpty(0f).Max() + P(2.5f);
                labelW = lw;
                float w = boxW - 2 * P(2.5f) - P(0.8f);
                var rows = new List<KeyValuePair<string, int>>();
                foreach (string l in lines)
                {
                    int at = l.IndexOf(':');
                    string value = at > 0 ? l.Substring(at + 1).Trim() : l;
                    float room = at > 0 ? w - lw : w;
                    float one = g.MeasureString(value, f, PointF.Empty, StringFormat.GenericTypographic).Width;
                    int need = one <= room ? 1 : (int)Math.Ceiling(one * 1.12f / Math.Max(1, room));      // a little extra for where words break
                    rows.Add(new KeyValuePair<string, int>(l, Math.Max(1, Math.Min(3, need))));      // up to three rows in a narrow column
                }
                return rows;
            }
        }

        static void Needs(Graphics g, string text, RectangleF r, bool small, string heading)
        {
            var lines = text.Replace("\r", "").Split('\n').Select(x => x.Trim()).Where(x => x != "").ToList();
            if (lines.Count == 0 || r.Height < P(10)) return;
            using (var head = new Font("Segoe UI", P(small ? 2.4f : 2.8f), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var f = new Font("Segoe UI", P(small ? 2.3f : 2.7f), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var bold = new Font("Segoe UI", P(small ? 2.3f : 2.7f), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var pale = new SolidBrush(Pale))
            using (var stripe = new SolidBrush(_look.Stripe))
            using (var box = new SolidBrush(Color.FromArgb(60, 0, 0, 0)))
            using (var one = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (var two = new StringFormat { Trimming = StringTrimming.EllipsisWord })
            {
                float pad = P(2.5f), lineH = f.Height * 1.25f, labelW;
                var rows = NeedRows(g, lines, r.Width, small, out labelW);
                // as many lines as fit in the room given
                float room = r.Height - head.Height * 1.5f - 2 * pad, used = 0;
                var shown = new List<KeyValuePair<string, int>>();
                foreach (var row in rows)
                {
                    if (used + row.Value * lineH > room + 0.5f) break;
                    shown.Add(row);
                    used += row.Value * lineH;
                }
                if (shown.Count == 0) return;
                var area = new RectangleF(r.X, r.Y, r.Width, 2 * pad + head.Height * 1.5f + used);
                g.FillRectangle(box, area);
                g.FillRectangle(stripe, area.X, area.Y, P(0.8f), area.Height);
                float x = area.X + pad + P(0.8f), y = area.Y + pad, w = area.Width - 2 * pad - P(0.8f);
                g.DrawString(heading, head, stripe, x, y);
                y += head.Height * 1.5f;
                foreach (var row in shown)
                {
                    string l = row.Key;
                    float h = row.Value * lineH;
                    var sf = row.Value > 1 ? two : one;
                    int at = l.IndexOf(':');
                    if (at > 0)
                    {
                        g.DrawString(l.Substring(0, at), bold, Brushes.White, new RectangleF(x, y, labelW, lineH), one);
                        g.DrawString(l.Substring(at + 1).Trim(), f, pale, new RectangleF(x + labelW, y, w - labelW, h), sf);
                    }
                    else g.DrawString(l, f, pale, new RectangleF(x, y, w, h), sf);
                    y += h;
                }
            }
        }

        static float NeedsHeight(Graphics g, string text, bool small, float boxW)
        {
            var lines = text.Replace("\r", "").Split('\n').Select(x => x.Trim()).Where(x => x != "").ToList();
            float labelW;
            int rows = NeedRows(g, lines, boxW, small, out labelW).Sum(x => x.Value);
            using (var head = new Font("Segoe UI", P(small ? 2.4f : 2.8f), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var f = new Font("Segoe UI", P(small ? 2.3f : 2.7f), FontStyle.Regular, GraphicsUnit.Pixel))
                return 2 * P(2.5f) + head.Height * 1.5f + rows * f.Height * 1.25f;
        }


        // Big letters with a soft glow, an edge in the store's colour and a white-to-pale fill, fitted into the box.
        static void FancyText(Graphics g, string text, RectangleF box, float start)
        {
            var family = new FontFamily("Segoe UI");
            GraphicsPath path = null;
            float size = start;
            for (; ; size *= 0.93f)
            {
                path = new GraphicsPath();
                using (var sf = new StringFormat { Alignment = StringAlignment.Center }) path.AddString(text, family, (int)FontStyle.Bold, size, new RectangleF(0, 0, box.Width * 4, size * 1.5f), sf);
                RectangleF b = path.GetBounds();
                if (b.Width <= box.Width && b.Height <= box.Height || size < P(2.5f)) break;
                path.Dispose();
            }
            RectangleF tb = path.GetBounds();
            using (var m = new Matrix()) { m.Translate(box.X + (box.Width - tb.Width) / 2 - tb.X, box.Y + (box.Height - tb.Height) / 2 - tb.Y); path.Transform(m); }
            tb = path.GetBounds();
            for (int i = 4; i >= 1; i--)
                using (var glow = new Pen(Color.FromArgb(45, 0, 0, 0), size * 0.06f * i) { LineJoin = LineJoin.Round }) g.DrawPath(glow, path);
            using (var edge = new Pen(Mix(_look.Stripe, Navy, 0.25f), size * 0.07f) { LineJoin = LineJoin.Round }) g.DrawPath(edge, path);
            using (var fill = new LinearGradientBrush(RectangleF.Inflate(tb, 0, 1), Color.White, Pale, 90F))
            {
                fill.InterpolationColors = new ColorBlend { Colors = new[] { Color.White, Color.White, Mix(Pale, _look.Stripe, 0.15f) }, Positions = new[] { 0f, 0.5f, 1f } };
                g.FillPath(fill, path);
            }
            path.Dispose();
        }

        // The games on a disc, on a raised plate: white names with small diamonds in the store's colour between them,
        // on one line when they fit, otherwise two.
        static void GameNames(Graphics g, List<string> names, float cx, float top, float maxW)
        {
            using (var f = new Font("Segoe UI", P(2.7f), FontStyle.Bold, GraphicsUnit.Pixel))
            {
                float dia = P(1.1f), sep = P(3.2f), padX = P(3), lineH = f.GetHeight(g) * 1.05f;
                Func<List<string>, float> width = l => l.Sum(n => g.MeasureString(n, f, PointF.Empty, StringFormat.GenericTypographic).Width) + sep * (l.Count - 1);
                var lines = new List<List<string>> { names };
                if (width(names) > maxW - 2 * padX && names.Count > 1)
                    lines = new List<List<string>> { names.Take((names.Count + 1) / 2).ToList(), names.Skip((names.Count + 1) / 2).ToList() };
                float w = Math.Min(maxW, lines.Max(width) + 2 * padX), h = lines.Count * lineH + P(1.6f);
                var plate = new RectangleF(cx - w / 2, top, w, h);
                Plate(g, plate, Math.Min(h / 2, P(2.5f)));
                float y = top + P(0.8f);
                using (var stripe = new SolidBrush(Mix(_look.Stripe, Color.White, 0.3f)))
                using (var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                    foreach (var line in lines)
                    {
                        float lw = Math.Min(width(line), w - 2 * padX), x = cx - lw / 2;
                        for (int i = 0; i < line.Count; i++)
                        {
                            if (i > 0)
                            {
                                float dx = x + sep / 2, dy = y + lineH / 2;
                                g.FillPolygon(stripe, new[] { new PointF(dx, dy - dia), new PointF(dx + dia, dy), new PointF(dx, dy + dia), new PointF(dx - dia, dy) });
                                x += sep;
                            }
                            float nw = Math.Min(g.MeasureString(line[i], f, PointF.Empty, StringFormat.GenericTypographic).Width, cx + w / 2 - padX - x);
                            Shadowed(g, line[i], f, Color.White, new RectangleF(x, y + (lineH - f.GetHeight(g)) / 2, nw + P(0.5f), lineH), sf);
                            x += nw;
                        }
                        y += lineH;
                    }
            }
        }

        // The games on one disc of a collection: the ones the catalog says are on it. When that doesn't tell them apart (every
        // game on every disc, or none listed), the games are shared out over the discs in order.
        public static List<CatalogGame> GamesOnDisc(CatalogSet s, int disc)
        {
            var on = s.Games.Where(x => x.Discs != null && x.Discs.Contains(disc)).ToList();
            int n = s.Games.Count, total = Math.Max(1, s.Total);
            if (total == 1 || on.Count > 0 && on.Count < n) return on.Count > 0 ? on : s.Games.ToList();      // one disc holds them all
            int from = (disc - 1) * n / total, to = disc * n / total;
            if (to <= from) to = Math.Min(n, from + 1);
            return s.Games.Skip(from).Take(to - from).ToList();
        }

        // A label for one disc: the art across the disc, the title and disc number along the bottom,
        // and guide circles for printable discs (23 mm hub) and sticky labels (41 mm hole).
        static void Label(Graphics g, CatalogSet s, Art a, int disc, List<CatalogGame> here = null)
        {
            float cx = P(Margin + 60), cy = P(Margin + 60), r = P(59 + Bleed / 2);
            var outer = new RectangleF(cx - r, cy - r, 2 * r, 2 * r);
            // drawn square first, then painted through a round brush, so nothing lands outside the disc
            using (var face = new Bitmap((int)Math.Ceiling(outer.Width), (int)Math.Ceiling(outer.Height), PixelFormat.Format24bppRgb))
            {
                using (Graphics d = Graphics.FromImage(face))
                {
                    d.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    d.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    var all = new RectangleF(0, 0, face.Width, face.Height);
                    using (var b = new LinearGradientBrush(RectangleF.Inflate(all, 0, 2), _look.Body, Navy, 90F)) d.FillRectangle(b, all);
                    Image art = a.Wide ?? a.Front;
                    if (a.Disc != null)
                    {
                        // the real disc: drawn to the printed edge, on white where the scan is clear
                        d.Clear(Color.White);
                        // the scan's round edge is the disc's 120 mm edge
                        float size = P(120.5f), off = (all.Width - size) / 2;
                        d.DrawImage(a.Disc, new RectangleF(off, off, size, size));
                    }
                    else if (art != null) CoverFill(d, art, all, 0.3f, "disc");
                }
                using (var tb = new TextureBrush(face, WrapMode.Clamp))
                {
                    tb.TranslateTransform(outer.X, outer.Y);
                    g.FillEllipse(tb, outer);
                }
            }
            if (a.Disc != null)
            {
                Hub(g, cx, cy);
                if (here != null && s.Total > 1)
                    // the real disc scan says which game it is; a small tag says which disc of the set it is
                    using (var f = new Font("Segoe UI", P(2.8f), FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        string tag = "DISC " + disc + " OF " + s.Total;
                        SizeF sz = g.MeasureString(tag, f);
                        var pill = new RectangleF(cx - sz.Width / 2 - P(2), cy + P(48), sz.Width + P(4), P(5.5f));
                        Plate(g, pill, pill.Height / 2);
                        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }) g.DrawString(tag, f, Brushes.White, pill, sf);
                    }
                return;
            }
            // the game's name: its logo when Steam has one, otherwise the title in text
            var nameBox = new RectangleF(cx - P(36), cy + P(25), P(72), P(16));
            if (a.Logo != null)
            {
                float ls = Math.Min(nameBox.Width / a.Logo.Width, nameBox.Height / a.Logo.Height);
                float lw = a.Logo.Width * ls, lh = a.Logo.Height * ls;
                g.DrawImage(a.Logo, cx - lw / 2, nameBox.Bottom - lh, lw, lh);
            }
            else if (Features.CollectionCovers) FancyText(g, s.Name, new RectangleF(cx - P(38), cy + P(here != null && here.Count > 1 ? 31 : 29.5f), P(76), P(here != null && here.Count > 1 ? 9 : 10)), P(6.5f));
            else Title(g, s.Name, new RectangleF(cx - P(38), cy + P(30), P(76), P(11)), P(5.5f), StringAlignment.Center);
            if (here != null && here.Count > 0) GameNames(g, here.Select(x => x.Name).ToList(), cx, cy + P(21f), P(74));      // outside the 41 mm sticker hole

            // along the bottom: which disc of the set, and the age badge beside it
            string which = s.Total > 1 ? "DISC " + disc + " OF " + s.Total : "PC GAME";
            string rating = here == null ? RatingOf(s) : RatingOf(new CatalogSet { Games = here });
            string ra, rw;
            bool badge = Shows("badge") && AgeOf(rating, out ra, out rw);
            using (var f = new Font("Segoe UI", P(3f), FontStyle.Bold, GraphicsUnit.Pixel))
            {
                SizeF sz = g.MeasureString(which, f);
                float bw = P(9), bh = P(11), gapX = P(2.5f), pillW = sz.Width + P(4.5f), pillH = P(6);
                float rowW = pillW + (badge ? gapX + bw : 0), x0 = cx - rowW / 2, midY = cy + P(46.5f);
                var pill = new RectangleF(x0, midY - pillH / 2, pillW, pillH);
                Plate(g, pill, pillH / 2);
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }) Shadowed(g, which, f, Color.White, pill, sf);
                if (badge) BadgeAt(g, rating, new RectangleF(x0 + pillW + gapX, midY - bh / 2, bw, bh));
            }
            // centred row: mark, PC and disc type, a gap, then the stores of the games on this disc. Near the top the disc is
            // narrow, so the row gets smaller until it fits inside the edge.
            string media = MediaWord(s, CoverKind.DiscLabel), store = StoreWord(here == null ? s : new CatalogSet { Games = here });
            float scale = 1f;
            for (; scale > 0.5f; scale *= 0.94f)
                using (var tb = new Font("Segoe UI", P(4.2f) * scale, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var tt = new Font("Segoe UI", P(4.2f) * scale, FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    float need = P(6) * scale + P(2) * scale + g.MeasureString("PC", tb, PointF.Empty, StringFormat.GenericTypographic).Width + P(1.6f) * scale
                               + g.MeasureString(media, tt).Width + P(4) * scale + g.MeasureString(store, tb).Width;
                    if (need <= P(68)) break;
                }
            using (var bold = new Font("Segoe UI", P(4.2f) * scale, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var thin = new Font("Segoe UI", P(4.2f) * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var pale = new SolidBrush(Pale))
            using (var left = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                float mark = P(6) * scale, gap = P(4) * scale, y = cy - P(45);
                float w = mark + P(2) * scale + (g.MeasureString("PC", bold, PointF.Empty, StringFormat.GenericTypographic).Width + P(1.6f) * scale) + g.MeasureString(media, thin).Width + gap + g.MeasureString(store, bold).Width;
                float x = cx - w / 2;
                using (var sh = new Pen(Color.FromArgb(150, 0, 0, 0), mark * 0.3f)) g.DrawEllipse(sh, x + mark * 0.1f + P(0.3f), y - mark * 0.4f + P(0.3f), mark * 0.8f, mark * 0.8f);
                Mark(g, x + mark / 2, y, mark); x += mark + P(2) * scale;
                Shadowed(g, "PC", bold, Color.White, new RectangleF(x, y - P(4), P(30), P(8)), left); x += (g.MeasureString("PC", bold, PointF.Empty, StringFormat.GenericTypographic).Width + P(1.6f) * scale);
                Shadowed(g, media, thin, Color.White, new RectangleF(x, y - P(4), P(40), P(8)), left); x += g.MeasureString(media, thin).Width + gap;
                Shadowed(g, store, bold, Color.White, new RectangleF(x, y - P(4), P(70), P(8)), left);
            }
            Hub(g, cx, cy);
        }

        // The hub: white where nothing prints, with the hole cut out, and the guide circles.
        static void Hub(Graphics g, float cx, float cy)
        {
            using (var w = new SolidBrush(Color.White)) g.FillEllipse(w, cx - P(11.5f), cy - P(11.5f), P(23), P(23));
            using (var pen = new Pen(Color.Black, P(0.2f)))
            {
                g.DrawEllipse(pen, cx - P(60), cy - P(60), P(120), P(120));
                g.DrawEllipse(pen, cx - P(7.5f), cy - P(7.5f), P(15), P(15));
                pen.DashStyle = DashStyle.Dash;
                using (var light = new Pen(Color.FromArgb(160, 255, 255, 255), P(0.2f)) { DashStyle = DashStyle.Dash })
                    g.DrawEllipse(light, cx - P(20.5f), cy - P(20.5f), P(41), P(41));
                g.DrawEllipse(pen, cx - P(11.5f), cy - P(11.5f), P(23), P(23));
            }
        }

        // Crop marks at the corners, and fold marks where the spines are.
        static void Marks(Graphics g, float x, float y, float w, float h, float[] folds)
        {
            using (var pen = new Pen(Color.Black, P(0.2f)))
            {
                float gap = Bleed + 1, len = 5;
                foreach (float cx in new[] { x, x + w })
                    foreach (float cy in new[] { y, y + h })
                    {
                        float dy = cy == y ? -1 : 1, dx = cx == x ? -1 : 1;
                        g.DrawLine(pen, P(cx), P(cy + dy * gap), P(cx), P(cy + dy * (gap + len)));
                        g.DrawLine(pen, P(cx + dx * gap), P(cy), P(cx + dx * (gap + len)), P(cy));
                    }
                pen.DashStyle = DashStyle.Dash;
                foreach (float fx in folds)
                {
                    g.DrawLine(pen, P(x + fx), P(y - gap), P(x + fx), P(y - gap - len));
                    g.DrawLine(pen, P(x + fx), P(y + h + gap), P(x + fx), P(y + h + gap + len));
                }
            }
        }

        // Prints at exactly 100%, so the cover comes out at the real size.
        public static void Print(IWin32Window owner, Bitmap sheet, CoverKind k)
        {
            SizeF mm = SheetMm(k);
            var doc = new PrintDocument { DocumentName = "ShelfPress cover" };
            doc.DefaultPageSettings.Landscape = mm.Width > mm.Height;
            using (var d = new PrintDialog { Document = doc, UseEXDialog = true })
            {
                if (d.ShowDialog(owner) != DialogResult.OK) return;
                float wIn = mm.Width / 25.4f * 100, hIn = mm.Height / 25.4f * 100;     // hundredths of an inch
                doc.PrintPage += (s, e) =>
                {
                    RectangleF page = e.PageSettings.PrintableArea;
                    if (e.PageSettings.Landscape) page = new RectangleF(page.Y, page.X, page.Height, page.Width);
                    float x = (e.PageBounds.Width - wIn) / 2 - e.PageSettings.HardMarginX, y = (e.PageBounds.Height - hIn) / 2 - e.PageSettings.HardMarginY;
                    e.Graphics.PageUnit = GraphicsUnit.Display;
                    e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    e.Graphics.DrawImage(sheet, x, y, wIn, hIn);
                };
                SizeF paper = new SizeF(doc.DefaultPageSettings.PaperSize.Width, doc.DefaultPageSettings.PaperSize.Height);
                if (doc.DefaultPageSettings.Landscape) paper = new SizeF(paper.Height, paper.Width);
                float trimW = (mm.Width - 2 * Margin + 2 * Bleed) / 25.4f * 100, trimH = (k == CoverKind.JewelCase ? 150 : mm.Height - 2 * Margin) / 25.4f * 100;      // the inside sheets are the same size as their covers
                if (paper.Width < trimW || paper.Height < trimH)
                    MessageBox.Show(owner, "The cover is bigger than that paper, so some of it will be cut off. Pick A4 or Legal paper in the printer's settings.", "Print cover", MessageBoxButtons.OK, MessageBoxIcon.Information);
                doc.Print();
            }
        }
    }

    class CoverForm : Form
    {
        readonly CatalogSet _set;
        readonly Action _saved;
        readonly ComboBox _case = new ComboBox(), _part = new ComboBox(), _disc = new ComboBox();
        readonly PictureBox _view = new PictureBox();
        readonly Timer _quick = new Timer { Interval = 60 };
        Bitmap _sheet;
        string _drag;             // the art being moved
        PointF _from;             // where the drag started, in millimetres
        ArtPos _start;
        bool _changed;
        Button _online;
        readonly CheckBox _retail = new CheckBox();

        public CoverForm(CatalogSet set, Action saved = null)
        {
            _set = set; _saved = saved;
            if (_set.Art == null) _set.Art = new Dictionary<string, ArtPos>();
            Text = "Cover: " + set.Name;
            ClientSize = new Size(940, 700);
            BackColor = Theme.Back; ForeColor = Theme.Ink;
            Font = new Font("Segoe UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F); AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = ShowInTaskbar = false;

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(16) };
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            // two short menus instead of one long one: which case, then what to print for it
            var top = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 0, 0, 10) };
            Func<string, Label> cap = x => { Label lb = Theme.Label(x, Theme.Dim); lb.Margin = new Padding(0, 7, 8, 0); return lb; };
            top.Controls.Add(cap("Case"));
            Menu(_case, 230, new[]
            {
                new Choice("DVD case", "273 × 183 mm"), new Choice("Blu-ray case", "267 × 149 mm"), new Choice("CD jewel case", "120 × 120 mm"),
            });
            string m = (set.Media ?? "").ToUpperInvariant();
            _case.SelectedIndex = m.Contains("BD") ? 1 : m.StartsWith("CD") ? 2 : 0;
            top.Controls.Add(_case);
            top.Controls.Add(cap("Print"));
            var parts = new List<Choice> { new Choice("Case cover", "front, spine and back") };
            if (Features.BookletsAndBadges) { parts.Add(new Choice("Booklet, outside", "its cover and back page")); parts.Add(new Choice("Booklet, inside", "requirements and screenshots")); }
            parts.Add(new Choice("Disc label", "120 mm, for printable discs"));
            Menu(_part, 330, parts.ToArray());
            _part.SelectedIndex = 0;
            EventHandler changed = (s, e) => { _disc.Visible = Kind == CoverKind.DiscLabel && _set.Total > 1; Draw(); };
            _case.SelectedIndexChanged += changed;
            _part.SelectedIndexChanged += changed;
            top.Controls.Add(_part);
            _disc.DropDownStyle = ComboBoxStyle.DropDownList; _disc.FlatStyle = FlatStyle.Flat;
            _disc.BackColor = Theme.Field; _disc.ForeColor = Theme.Ink; _disc.Width = 120; _disc.Margin = new Padding(0, 2, 12, 0);
            for (int i = 1; i <= Math.Max(1, set.Total); i++) _disc.Items.Add("Disc " + i);
            _disc.SelectedIndex = 0;
            _disc.Visible = false;
            _disc.SelectedIndexChanged += (s, e) => Draw();
            top.Controls.Add(_disc);
            var end = new Panel { Width = 0, Height = 0, Margin = new Padding(0, 0, 0, 8) };      // the buttons go on the next line
            top.Controls.Add(end);
            top.SetFlowBreak(end, true);
            top.Controls.Add(Theme.Button("Reset art", false, (s, e) => { _set.Art.Clear(); _changed = true; Draw(); }));
            _online = Theme.Button("Find art online", false, async (s, e) => await FindOnline());
            top.Controls.Add(_online);
            top.Controls.Add(Theme.Button("SteamGridDB key...", false, (s, e) => GridKey()));
            if (set.Games.Count == 1) { if (Features.BackCovers) top.Controls.Add(Theme.Button("Cover details...", false, async (s, e) => await EditBack())); }
            else if (Features.CollectionCovers)
            {
                top.Controls.Add(Theme.Button("Cover details...", false, async (s, e) => await EditBack()));
                top.Controls.Add(Theme.Button("Game order...", false, (s, e) => EditOrder()));
            }
            t.Controls.Add(top);

            _view.Dock = DockStyle.Fill; _view.SizeMode = PictureBoxSizeMode.Zoom; _view.BackColor = Color.FromArgb(40, 48, 64);
            _view.MouseDown += Down;
            _view.MouseMove += Move_;
            _view.MouseUp += (s, e) => { if (_drag != null) { _drag = null; _quick.Stop(); Draw(); } };
            _view.MouseWheel += Wheel;
            _view.MouseEnter += (s, e) => _view.Focus();
            _quick.Tick += (s, e) => { _quick.Stop(); Draw(_drag != null ? 100 : 150); };
            t.Controls.Add(_view);

            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
            _retail.Text = "Retail box and disc art (LaunchBox)";
            _retail.AutoSize = true; _retail.ForeColor = Theme.Ink; _retail.Margin = new Padding(0, 2, 18, 0);
            _retail.Checked = CoverMaker.UseRetail = Settings.Load().RetailArt;
            _retail.CheckedChanged += (s, e) =>
            {
                CoverMaker.UseRetail = _retail.Checked;
                try { Settings st = Settings.Load(); st.RetailArt = _retail.Checked; st.Save(); } catch (Exception) { }
                Draw();
            };
            row.Controls.Add(_retail);
            var how = Theme.Label("Drag the art to move it, and scroll the mouse wheel over it to zoom. Reset art puts it back.", Theme.Dim);
            how.Margin = new Padding(0, 4, 0, 0);
            row.Controls.Add(how);
            t.Controls.Add(row);

            var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
            bar.Controls.Add(Theme.Button("Save picture...", true, (s, e) => Save()));
            bar.Controls.Add(Theme.Button("Print...", false, (s, e) => Print()));
            bar.Controls.Add(Theme.Button("Close", false, (s, e) => Close()));
            var hint = Theme.Label("Print at 100% (actual size), then cut along the corner marks and fold at the dashed marks.", Theme.Dim);
            hint.Margin = new Padding(16, 8, 0, 0);
            bar.Controls.Add(hint);
            t.Controls.Add(bar);
            Controls.Add(t);
            Shown += async (s, e) => { Draw(); await AutoBack(); await AutoOrder(); };
            FormClosed += (s, e) =>
            {
                _quick.Dispose();
                if (_sheet != null) _sheet.Dispose();
                if (_changed && _saved != null) _saved();
            };
        }

        CoverKind Kind
        {
            get
            {
                int c = Math.Max(0, _case.SelectedIndex);
                string pick = _part.SelectedItem == null ? "" : ((Choice)_part.SelectedItem).Name;
                int p = pick == "Booklet, outside" ? 1 : pick == "Booklet, inside" ? 2 : pick == "Disc label" ? 3 : 0;
                if (p == 3) return CoverKind.DiscLabel;
                if (p == 0) return c == 0 ? CoverKind.DvdCase : c == 1 ? CoverKind.BluRayCase : CoverKind.JewelCase;
                CoverKind[] outside = { CoverKind.DvdOutside, CoverKind.BluRayOutside, CoverKind.JewelOutside };
                CoverKind[] inside = { CoverKind.DvdInside, CoverKind.BluRayInside, CoverKind.JewelInside };
                return p == 1 ? outside[c] : inside[c];
            }
        }

        // An item in the cover window's menus: its name, and a dimmer word or two about it.
        class Choice
        {
            public readonly string Name, Detail;
            public Choice(string name, string detail) { Name = name; Detail = detail; }
            public override string ToString() { return Name; }
        }

        // A menu drawn in ShelfPress's colours: the name in white, the detail after it in grey, the picked item in blue.
        static void Menu(ComboBox box, int width, Choice[] items)
        {
            box.DropDownStyle = ComboBoxStyle.DropDownList; box.FlatStyle = FlatStyle.Flat;
            box.BackColor = Theme.Field; box.ForeColor = Theme.Ink; box.Width = width; box.Margin = new Padding(0, 2, 16, 0);
            box.DrawMode = DrawMode.OwnerDrawFixed;
            box.ItemHeight = 24;
            box.Items.AddRange(items);
            box.DrawItem += (s, e) =>
            {
                if (e.Index < 0) return;
                var c = (Choice)box.Items[e.Index];
                bool picked = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
                using (var b = new SolidBrush(picked ? Theme.Blue : Theme.Field)) e.Graphics.FillRectangle(b, e.Bounds);
                if ((e.State & DrawItemState.ComboBoxEdit) == 0 && !picked && e.Index > 0)
                    using (var pen = new Pen(Theme.Line)) e.Graphics.DrawLine(pen, e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Right - 8, e.Bounds.Y);
                var font = box.Font;
                using (var bold = new Font(font, FontStyle.Bold))
                {
                    float x = e.Bounds.X + 8, y = e.Bounds.Y + (e.Bounds.Height - font.Height) / 2f;
                    TextRenderer.DrawText(e.Graphics, c.Name, bold, new Point((int)x, (int)y), Theme.Ink, TextFormatFlags.NoPadding);
                    x += TextRenderer.MeasureText(e.Graphics, c.Name, bold, Size.Empty, TextFormatFlags.NoPadding).Width + 10;
                    TextRenderer.DrawText(e.Graphics, c.Detail, font, new Rectangle((int)x, (int)y, Math.Max(0, e.Bounds.Right - (int)x - 4), font.Height + 2),
                        picked ? Color.FromArgb(220, 230, 255) : Theme.Dim, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                }
            };
        }

        // The preview is drawn at 150 dpi, and at 100 dpi while art is being moved so it keeps up with the mouse.
        void Draw(int dpi = 150)
        {
            if (dpi > 100) Cursor = Cursors.WaitCursor;
            try
            {
                Bitmap old = _sheet;
                _sheet = CoverMaker.Render(_set, Kind, _disc.SelectedIndex + 1, dpi);
                _view.Image = _sheet;
                if (old != null) old.Dispose();
            }
            catch (Exception ex) { Note("The cover could not be made: " + ex.Message); }
            finally { Cursor = Cursors.Default; }
        }

        // The mouse position in millimetres on the sheet, or null when it is off the picture.
        PointF? Mm(Point p)
        {
            if (_view.Image == null) return null;
            SizeF mm = CoverMaker.SheetMm(Kind);
            float scale = Math.Min((float)_view.ClientSize.Width / _view.Image.Width, (float)_view.ClientSize.Height / _view.Image.Height);
            float w = _view.Image.Width * scale, h = _view.Image.Height * scale, x0 = (_view.ClientSize.Width - w) / 2, y0 = (_view.ClientSize.Height - h) / 2;
            if (p.X < x0 || p.Y < y0 || p.X > x0 + w || p.Y > y0 + h) return null;
            return new PointF((p.X - x0) / w * mm.Width, (p.Y - y0) / h * mm.Height);
        }

        KeyValuePair<string, RectangleF>? AreaAt(PointF mm)
        {
            foreach (var a in CoverMaker.Areas(Kind)) if (a.Value.Contains(mm)) return a;
            return null;
        }

        ArtPos Pos(string key)
        {
            ArtPos p;
            if (!_set.Art.TryGetValue(key, out p)) _set.Art[key] = p = new ArtPos();
            return p;
        }

        void Down(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            PointF? mm = Mm(e.Location);
            if (mm == null) return;
            var a = AreaAt(mm.Value);
            if (a == null) return;
            _drag = a.Value.Key; _from = mm.Value;
            ArtPos p = Pos(_drag);
            _start = new ArtPos { X = p.X, Y = p.Y, Zoom = p.Zoom };
        }

        void Move_(object sender, MouseEventArgs e)
        {
            PointF? mm = Mm(e.Location);
            if (_drag == null)
            {
                _view.Cursor = mm != null && AreaAt(mm.Value) != null ? Cursors.SizeAll : Cursors.Default;
                return;
            }
            if (mm == null) return;
            RectangleF area = CoverMaker.Areas(Kind).First(a => a.Key == _drag).Value;
            ArtPos p = Pos(_drag);
            p.X = Clamp(_start.X + (mm.Value.X - _from.X) / area.Width);
            p.Y = Clamp(_start.Y + (mm.Value.Y - _from.Y) / area.Height);
            _changed = true;
            if (!_quick.Enabled) _quick.Start();
        }

        void Wheel(object sender, MouseEventArgs e)
        {
            PointF? mm = Mm(e.Location);
            if (mm == null) return;
            var a = AreaAt(mm.Value);
            if (a == null) return;
            ArtPos p = Pos(a.Value.Key);
            p.Zoom = Math.Max(1, Math.Min(4, p.Zoom * (e.Delta > 0 ? 1.1f : 1 / 1.1f)));
            _changed = true;
            _quick.Stop(); _quick.Start();
        }

        static float Clamp(float v) { return Math.Max(-1.5f, Math.Min(1.5f, v)); }

        // Saving and printing are drawn again at the full 300 dpi.
        void Save()
        {
            string name = new string(_set.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c).ToArray()).Trim();
            using (var d = new SaveFileDialog { Filter = "PNG picture (*.png)|*.png", FileName = name + " - " + (Kind == CoverKind.DvdCase ? "DVD cover" : Kind == CoverKind.BluRayCase ? "Blu-ray cover" : Kind == CoverKind.JewelCase ? "Jewel cover"
                : CoverMaker.IsBookletInside(Kind) ? "booklet inside" : CoverMaker.IsBooklet(Kind) ? "booklet outside" : "Disc " + (_disc.SelectedIndex + 1) + " label") + ".png" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { using (Bitmap full = CoverMaker.Render(_set, Kind, _disc.SelectedIndex + 1)) full.Save(d.FileName, ImageFormat.Png); }
                catch (Exception ex) { Note("Could not save it: " + ex.Message); }
            }
        }

        void Print()
        {
            try { using (Bitmap full = CoverMaker.Render(_set, Kind, _disc.SelectedIndex + 1)) CoverMaker.Print(this, full, Kind); }
            catch (Exception ex) { Note("Printing failed: " + ex.Message); }
        }

        // Downloads the art for the games of this set, then draws the cover again with it.
        async System.Threading.Tasks.Task FindOnline()
        {
            Settings st = Settings.Load();
            _online.Enabled = false;
            string was = Text;
            try
            {
                List<string> said = await System.Threading.Tasks.Task.Run(() => ArtOnline.Fetch(_set.Games, st.GridKey, _retail.Checked, p => BeginInvoke(new Action(() => Text = p))));
                if (_set.Games.Count == 1 && !_set.RequirementsLooked && Features.BackCovers)
                {
                    // the back cover's details come along with the art, when the Steam store has them
                    string got = await LookUp(false);
                    if (got != null) said.Add("Back cover details: " + got.Substring(0, 1).ToLower() + got.Substring(1));
                }
                Text = was;
                Draw();
                Note(string.Join("\n", said) + (string.IsNullOrWhiteSpace(st.GridKey) ? "\n\nFor more choices, and for Epic and GOG games, add a free SteamGridDB key." : "")
                    + (_retail.Checked ? "" : "\n\nTick \"Retail box and disc art\" to also look for scans of the real box and disc in the LaunchBox Games Database."));
            }
            catch (Exception ex) { Text = was; Note("Looking for art failed: " + ex.Message); }
            finally { _online.Enabled = true; }
        }

        // A single game's set: look up what goes on the back (description, screenshots, credits, features, requirements...)
        // on the Steam store by itself, once. Parts the person already has aren't replaced.
        async System.Threading.Tasks.Task AutoBack()
        {
            if (_set.RequirementsLooked || !Features.BackCovers) return;
            if (_set.Games.Count > 1) { if (Features.CollectionCovers) await AutoGames(); return; }
            string was = Text;
            Text = was + "  (looking up the back cover details...)";
            bool found = await LookUp(false) != null;
            if (IsDisposed) return;
            Text = was;
            if (found) Draw();
        }

        // A collection: each game's requirements, description and a screenshot, for the back and the inside of the case.
        async System.Threading.Tasks.Task AutoGames()
        {
            string was = Text;
            Text = was + "  (looking up the games' details...)";
            var games = _set.Games.ToList();
            bool anyReached = false;
            var found = await System.Threading.Tasks.Task.Run(() => games.Select(x =>
            {
                string why; bool reached;
                StoreInfo i = Requirements.LookupAll(x, out why, out reached);
                anyReached |= reached;
                if (i != null && i.Shots.Count > 0 && ArtCache.Get(x.AppId, "shot1") == null) Requirements.SaveShots(x.AppId, i.Shots);
                return i;
            }).ToList());
            if (IsDisposed) return;
            Text = was;
            if (!anyReached) return;          // offline: try again next time
            for (int n = 0; n < games.Count; n++)
            {
                StoreInfo i = found[n];
                if (i == null) continue;
                if (string.IsNullOrWhiteSpace(games[n].Requirements)) games[n].Requirements = NullIfEmpty(i.Requirements);
                if (string.IsNullOrWhiteSpace(games[n].Description)) games[n].Description = NullIfEmpty(i.Description);
                if (string.IsNullOrWhiteSpace(games[n].Rating)) games[n].Rating = NullIfEmpty(i.Rating);
                Match yr = Regex.Match(i.Credits ?? "", @"\b(19|20)\d\d\b");
                if (games[n].Year == 0 && yr.Success) games[n].Year = int.Parse(yr.Value);
            }
            _set.RequirementsLooked = true;
            _changed = true;
            Draw();
        }

        // One store call for all of it. replace: overwrite what's there (Look up on Steam); otherwise fill only empty parts.
        // Returns null with why when nothing came back.
        async System.Threading.Tasks.Task<string> LookUp(bool replace)
        {
            CatalogGame game = _set.Games[0];
            string why = null;
            bool reached = false;
            int shots = 0;
            StoreInfo i = await System.Threading.Tasks.Task.Run(() =>
            {
                StoreInfo got = Requirements.LookupAll(game, out why, out reached);
                if (got != null && got.Shots.Count > 0 && (replace || ArtCache.Get(game.AppId, "shot1") == null)) shots = Requirements.SaveShots(game.AppId, got.Shots);
                return got;
            });
            if (i == null && !reached) return null;              // offline: try again next time
            _set.RequirementsLooked = true;
            _changed = true;
            if (i == null) return null;
            Func<string, string, string> pick = (now, got) => replace ? (string.IsNullOrWhiteSpace(got) ? now : got) : (string.IsNullOrWhiteSpace(now) ? NullIfEmpty(got) : now);
            _set.Requirements = pick(_set.Requirements, i.Requirements);
            _set.Description = pick(_set.Description, i.Description);
            _set.Credits = pick(_set.Credits, i.Credits);
            _set.Features = pick(_set.Features, i.Features);
            _set.Genres = pick(_set.Genres, i.Genres);
            _set.Rating = pick(_set.Rating, i.Rating);
            _set.Languages = pick(_set.Languages, i.Languages);
            return "Found on the Steam store" + (shots > 0 ? ", with " + shots + " screenshots." : ".");
        }

        // A collection: look up each game's release year once, and put them in that order unless the person chose their own.
        async System.Threading.Tasks.Task AutoOrder()
        {
            if (_set.Games.Count < 2 || _set.YearsLooked || !Features.CollectionCovers) return;
            string was = Text;
            Text = was + "  (putting the games in release order...)";
            var games = _set.Games.ToList();
            int[] years = await System.Threading.Tasks.Task.Run(() => games.Select(x => x.Year > 0 ? x.Year : Requirements.ReleaseYear(x)).ToArray());
            if (IsDisposed) return;
            Text = was;
            if (years.All(y => y == 0) && games.All(x => x.Year == 0)) return;      // nothing known (offline?): try again next time
            for (int i = 0; i < games.Count; i++) games[i].Year = years[i];
            _set.YearsLooked = true;
            _changed = true;
            if (!_set.Ordered) { ByYear(_set.Games); Draw(); }
        }

        // Oldest first; games with no known year at the end, by name.
        static void ByYear(List<CatalogGame> games)
        {
            var sorted = games.OrderBy(x => x.Year == 0 ? int.MaxValue : x.Year).ThenBy(x => SeriesNumber(x.Name)).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            games.Clear();
            games.AddRange(sorted);
        }

        // "BioShock 2 Remastered" -> 2, "Far Cry III" -> 3, "BioShock Remastered" -> 1: breaks ties between games out the same year.
        public static int SeriesNumber(string name)
        {
            foreach (string w in (name ?? "").Split(new[] { ' ', ':', '-' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int n;
                if (int.TryParse(w, out n) && n > 0 && n < 30) return n;
                int r = Array.IndexOf(new[] { "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X" }, w);
                if (r >= 0) return r + 2;
            }
            return 1;
        }

        // The person's own order for a collection's games: on the front, on the back and in the catalog.
        void EditOrder()
        {
            var list = _set.Games.ToList();
            using (Form f = Theme.Dialog("Game order", 480, 420))
            {
                var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(18) };
                t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var info = Theme.Label("The order the games go in, left to right on the front and top to bottom on the back.", Theme.Ink);
                info.MaximumSize = new Size(430, 0);
                t.Controls.Add(info, 0, 0);
                t.SetColumnSpan(info, 2);
                var box = new ListBox { Dock = DockStyle.Fill, BackColor = Theme.Field, ForeColor = Theme.Ink, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 10, 10, 0), IntegralHeight = false };
                Action fill = () =>
                {
                    int at = box.SelectedIndex;
                    box.Items.Clear();
                    foreach (CatalogGame x in list) box.Items.Add(x.Name + (x.Year > 0 ? "  (" + x.Year + ")" : ""));
                    box.SelectedIndex = Math.Max(0, Math.Min(at, list.Count - 1));
                };
                fill();
                t.Controls.Add(box, 0, 1);
                Action<int> move = d =>
                {
                    int i = box.SelectedIndex, j = i + d;
                    if (i < 0 || j < 0 || j >= list.Count) return;
                    CatalogGame x = list[i]; list[i] = list[j]; list[j] = x;
                    fill();
                    box.SelectedIndex = j;
                };
                var side = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
                Func<string, EventHandler, Button> btn = (txt, h) => { Button b = Theme.Button(txt, false, h); b.AutoSize = false; b.Width = 130; b.Height = 32; b.Margin = new Padding(0, 0, 0, 6); return b; };
                side.Controls.Add(btn("Move up", (s2, e2) => move(-1)));
                side.Controls.Add(btn("Move down", (s2, e2) => move(1)));
                side.Controls.Add(btn("Release date", (s2, e2) => { ByYear(list); fill(); }));
                side.Controls.Add(btn("A to Z", (s2, e2) =>
                {
                    var az = list.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                    list.Clear(); list.AddRange(az); fill();
                }));
                t.Controls.Add(side, 1, 1);
                var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
                Button ok = Theme.Button("Save", true, (s2, e2) => f.DialogResult = DialogResult.OK);
                bar.Controls.Add(ok);
                bar.Controls.Add(Theme.Button("Cancel", false, (s2, e2) => f.DialogResult = DialogResult.Cancel));
                t.Controls.Add(bar, 0, 2);
                t.SetColumnSpan(bar, 2);
                f.Controls.Add(t);
                f.AcceptButton = ok;
                if (f.ShowDialog(this) != DialogResult.OK) return;
            }
            if (list.SequenceEqual(_set.Games)) return;
            _set.Games.Clear();
            _set.Games.AddRange(list);
            _set.Ordered = true;
            _changed = true;
            Draw();
        }

        static string NullIfEmpty(string s) { return string.IsNullOrWhiteSpace(s) ? null : s; }

        // What goes on the back: tick the parts to show, change the description or requirements, or look it all up again.
        async System.Threading.Tasks.Task EditBack()
        {
            bool one = _set.Games.Count == 1;      // a collection only has the ticks: each game's details come from the store
            using (Form f = Theme.Dialog("Cover details", 620, one ? 600 : 260))
            {
                var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18) };
                for (int r = 0; r < 7; r++) t.RowStyles.Add(new RowStyle(r == 3 || r == 5 ? SizeType.Percent : SizeType.AutoSize, 50));
                var info = Theme.Label("Tick what goes on the case. It's filled in from the game's Steam store page; change any of it here. The ticks are used for every cover.", Theme.Ink);
                info.MaximumSize = new Size(580, 0);
                t.Controls.Add(info);

                var ticks = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 10, 0, 6), MaximumSize = new Size(590, 0) };
                var names = new Dictionary<string, string>
                {
                    { "description", "Description" }, { "features", "Features" }, { "shots", "Screenshots" }, { "requirements", "System requirements" },
                    { "credits", "Developer, publisher, year" }, { "genres", "Genres" }, { "rating", "Age rating (back)" }, { "languages", "Languages" },
                    { "badge", "Age badge (front)" },
                };
                var boxes = new Dictionary<string, CheckBox>();
                foreach (string part in CoverMaker.AllParts.Where(x => Features.BookletsAndBadges || x != "rating" && x != "badge"))
                {
                    var c = new CheckBox { Text = names[part], Checked = CoverMaker.Shows(part), AutoSize = true, ForeColor = Theme.Ink, Margin = new Padding(0, 2, 16, 2) };
                    boxes[part] = c;
                    ticks.Controls.Add(c);
                }
                t.Controls.Add(ticks);

                Func<string, Label> head = x => { var l = Theme.Label(x, Theme.Dim); l.Margin = new Padding(0, 8, 0, 2); return l; };
                Func<string, TextBox> area = x => new TextBox { Text = (x ?? "").Replace("\n", "\r\n"), Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Theme.Field, ForeColor = Theme.Ink, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0) };
                TextBox desc = area(_set.Description), needs = area(_set.Requirements);
                if (one)
                {
                    t.Controls.Add(head("Description"));
                    t.Controls.Add(desc);
                    t.Controls.Add(head("Minimum system requirements, one per line, like \"Memory: 4 GB RAM\""));
                    t.Controls.Add(needs);
                }

                var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
                Button ok = Theme.Button("Save", true, (s2, e2) => f.DialogResult = DialogResult.OK);
                Button look = null;
                look = Theme.Button("Look up on Steam", false, async (s2, e2) =>
                {
                    look.Enabled = false;
                    string said;
                    if (one) said = await LookUp(true);
                    else
                    {
                        // look every game up again, replacing what was there
                        foreach (CatalogGame x in _set.Games) { x.Requirements = x.Description = x.Rating = null; }
                        _set.RequirementsLooked = false;
                        await AutoGames();
                        said = _set.RequirementsLooked ? "The games' details were looked up again on the Steam store." : null;
                    }
                    look.Enabled = true;
                    desc.Text = (_set.Description ?? "").Replace("\n", "\r\n");
                    needs.Text = (_set.Requirements ?? "").Replace("\n", "\r\n");
                    Draw();
                    MessageBox.Show(f, said ?? "Nothing was found on the Steam store for " + (one ? _set.Games[0].Name : "these games") + ", or the store couldn't be reached.", f.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                });
                bar.Controls.Add(ok);
                bar.Controls.Add(look);
                bar.Controls.Add(Theme.Button("Cancel", false, (s2, e2) => f.DialogResult = DialogResult.Cancel));
                t.Controls.Add(bar);
                f.Controls.Add(t);
                if (f.ShowDialog(this) != DialogResult.OK) { Draw(); return; }

                var hidden = new HashSet<string>(boxes.Where(kv => !kv.Value.Checked).Select(kv => kv.Key));
                CoverMaker.Hidden = hidden;
                try { Settings st = Settings.Load(); st.BackHidden = string.Join(",", hidden); st.Save(); } catch (Exception) { }
                Func<TextBox, string> text = b => NullIfEmpty(string.Join("\n", b.Text.Replace("\r", "").Split('\n').Select(x => x.Trim()).Where(x => x != "")));
                if (one)
                {
                    _set.Description = NullIfEmpty(desc.Text.Replace("\r", " ").Replace("\n", " ").Trim());
                    _set.Requirements = text(needs);
                    _set.RequirementsLooked = true;      // what's left empty on purpose isn't filled in again by itself
                }
                _changed = true;
                Draw();
            }
            await System.Threading.Tasks.Task.CompletedTask;
        }

        void GridKey()
        {
            Settings st = Settings.Load();
            using (Form f = Theme.Dialog("SteamGridDB key", 480, 210))
            {
                var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18) };
                var info = Theme.Label("SteamGridDB has free community art for Steam, Epic and GOG games. Make a free account at steamgriddb.com, then copy your key from your profile, under Preferences > API.", Theme.Ink);
                info.MaximumSize = new Size(440, 0);
                t.Controls.Add(info);
                var box = new TextBox { Text = st.GridKey, Width = 440, BackColor = Theme.Field, ForeColor = Theme.Ink, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 10, 0, 10), UseSystemPasswordChar = true };
                t.Controls.Add(box);
                var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
                Button ok = Theme.Button("Save", true, (s2, e2) => f.DialogResult = DialogResult.OK);
                bar.Controls.Add(ok);
                bar.Controls.Add(Theme.Button("Cancel", false, (s2, e2) => f.DialogResult = DialogResult.Cancel));
                t.Controls.Add(bar);
                f.Controls.Add(t);
                f.AcceptButton = ok;
                if (f.ShowDialog(this) != DialogResult.OK) return;
                string key = box.Text.Trim();
                if (key != "")
                {
                    Cursor = Cursors.WaitCursor;
                    string problem = ArtOnline.CheckKey(key);
                    Cursor = Cursors.Default;
                    if (problem != null) { Note(problem); return; }
                }
                st.GridKey = key;
                try { st.Save(); } catch (Exception ex) { Note("The key could not be saved: " + ex.Message); }
            }
        }

        void Note(string s) { MessageBox.Show(this, s, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
    }
}
