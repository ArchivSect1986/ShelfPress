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
    public enum CoverKind { DvdCase, BluRayCase, JewelCase, DiscLabel }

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
                 : k == CoverKind.JewelCase ? "CD jewel case (front 120 x 120 mm, back 150 x 118 mm)" : "Disc label (120 mm)";
        }

        // The size of the sheet in millimetres, crop marks included.
        public static SizeF SheetMm(CoverKind k)
        {
            if (k == CoverKind.DvdCase) return new SizeF(273 + 2 * Margin, 183 + 2 * Margin);
            if (k == CoverKind.BluRayCase) return new SizeF(267 + 2 * Margin, 149 + 2 * Margin);
            if (k == CoverKind.DiscLabel) return new SizeF(120 + 2 * Margin, 120 + 2 * Margin);
            return new SizeF(150 + 2 * Margin, 120 + 118 + 3 * Margin);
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
            bool steamOne = s.Games.Count == 1 && !Stores.IsEpic(s.Games[0].AppId) && !IsGog(s.Games[0].AppId);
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
                if (k == CoverKind.DiscLabel)
                {
                    using (Art a = FindArt(s, Px(120), Px(120))) Label(g, s, a, disc);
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
            if (s.Games.Any(x => !Stores.IsEpic(x.AppId) && !IsGog(x.AppId))) l.Add("Steam");
            if (s.Games.Any(x => Stores.IsEpic(x.AppId))) l.Add("Epic Games");
            if (s.Games.Any(x => IsGog(x.AppId))) l.Add("GOG");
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
            return string.Join(" and ", StoresOf(s).Where(x => x != "GOG").Select(x => x == "Steam" ? "Steam" : "the Epic Games Launcher"));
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
                float pad = P(k == CoverKind.JewelCase ? 5 : 7), bottom = trim.Bottom - P(s.Total > 1 ? 14 : 7);
                Title(g, s.Name, new RectangleF(trim.X + pad, bottom - trim.Height * 0.2f, trim.Width - 2 * pad, trim.Height * 0.2f), P(k == CoverKind.JewelCase ? 7 : 9), StringAlignment.Center);
            }

            if (s.Total > 1)
            {
                string discs = s.Total + " DISCS";
                using (var f = new Font("Segoe UI", P(3.6f), FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    SizeF sz = g.MeasureString(discs, f);
                    var r = new RectangleF(trim.Right - sz.Width - P(7), trim.Bottom - sz.Height - P(6), sz.Width + P(3), sz.Height + P(1));
                    using (var b = new SolidBrush(Color.FromArgb(225, Navy))) g.FillRectangle(b, r);
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }) g.DrawString(discs, f, Brushes.White, r, sf);
                }
            }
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
            float artH = trim.Height * (s.Games.Count > 1 ? (small ? 0.34f : 0.38f) : (small ? 0.42f : 0.5f));
            var art = new RectangleF(paint.X, paint.Y, paint.Width, trim.Y - paint.Y + artH);
            if (a.Wide != null)
            {
                CoverFill(g, a.Wide, art, 0.35f, "back");
                var fade = new RectangleF(art.X, art.Y + art.Height * 0.45f, art.Width, art.Height * 0.55f + 1);
                var grad = RectangleF.Inflate(fade, 0, 2);     // a brush the exact size of the area leaves a thin line at its top
                using (var b = new LinearGradientBrush(grad, Color.FromArgb(0, Navy), Navy, 90F)) g.FillRectangle(b, fade);
            }
            float pad = P(small ? 6 : 8), y = trim.Y + artH;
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
                    int fits = Math.Max(1, (int)((bottom - y) / (f.Height * 1.1f)));
                    var games = s.Games.OrderBy(x => x.Discs.Count == 0 ? 0 : x.Discs.Min()).ThenBy(x => x.Name).ToList();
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
                    g.DrawString(need, f, dim, new RectangleF(inner.X, fy, inner.Width, f.Height * 2.2f), sf);
                    g.DrawString(made, f, dim, inner.X, fy + f.Height * (g.MeasureString(need, f, (int)inner.Width).Height > f.Height * 1.5f ? 2.1f : 1.1f));
                }
            }
        }

        // A label for one disc: the art across the disc, the title and disc number along the bottom,
        // and guide circles for printable discs (23 mm hub) and sticky labels (41 mm hole).
        static void Label(Graphics g, CatalogSet s, Art a, int disc)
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
            if (a.Disc != null) { Hub(g, cx, cy); return; }
            // the game's name: its logo when Steam has one, otherwise the title in text
            var nameBox = new RectangleF(cx - P(36), cy + P(25), P(72), P(16));
            if (a.Logo != null)
            {
                float ls = Math.Min(nameBox.Width / a.Logo.Width, nameBox.Height / a.Logo.Height);
                float lw = a.Logo.Width * ls, lh = a.Logo.Height * ls;
                g.DrawImage(a.Logo, cx - lw / 2, nameBox.Bottom - lh, lw, lh);
            }
            else Title(g, s.Name, new RectangleF(cx - P(38), cy + P(30), P(76), P(11)), P(5.5f), StringAlignment.Center);
            using (var f = new Font("Segoe UI", P(3.4f), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                Shadowed(g, s.Total > 1 ? "DISC " + disc + " OF " + s.Total : "PC GAME", f, Color.White, new RectangleF(cx - P(30), cy + P(42), P(60), P(6)), sf);
            using (var bold = new Font("Segoe UI", P(4.2f), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var thin = new Font("Segoe UI", P(4.2f), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var pale = new SolidBrush(Pale))
            using (var left = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                // centred row: mark, PC and disc type, a gap, then the store
                string media = MediaWord(s, CoverKind.DiscLabel), store = StoreWord(s);
                float mark = P(6), gap = P(4), y = cy - P(45);
                float w = mark + P(2) + (g.MeasureString("PC", bold, PointF.Empty, StringFormat.GenericTypographic).Width + P(1.6f)) + g.MeasureString(media, thin).Width + gap + g.MeasureString(store, bold).Width;
                float x = cx - w / 2;
                using (var sh = new Pen(Color.FromArgb(150, 0, 0, 0), mark * 0.3f)) g.DrawEllipse(sh, x + mark * 0.1f + P(0.3f), y - mark * 0.4f + P(0.3f), mark * 0.8f, mark * 0.8f);
                Mark(g, x + mark / 2, y, mark); x += mark + P(2);
                Shadowed(g, "PC", bold, Color.White, new RectangleF(x, y - P(4), P(30), P(8)), left); x += (g.MeasureString("PC", bold, PointF.Empty, StringFormat.GenericTypographic).Width + P(1.6f));
                Shadowed(g, media, thin, Color.White, new RectangleF(x, y - P(4), P(40), P(8)), left); x += g.MeasureString(media, thin).Width + gap;
                Shadowed(g, store, bold, Color.White, new RectangleF(x, y - P(4), P(50), P(8)), left);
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
                float trimW = (mm.Width - 2 * Margin + 2 * Bleed) / 25.4f * 100, trimH = (k == CoverKind.JewelCase ? 150 : mm.Height - 2 * Margin) / 25.4f * 100;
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
        readonly ComboBox _kind = new ComboBox(), _disc = new ComboBox();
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
            var top = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 10) };
            Label l = Theme.Label("Case", Theme.Dim);
            l.Margin = new Padding(0, 6, 8, 0);
            top.Controls.Add(l);
            _kind.DropDownStyle = ComboBoxStyle.DropDownList; _kind.FlatStyle = FlatStyle.Flat;
            _kind.BackColor = Theme.Field; _kind.ForeColor = Theme.Ink; _kind.Width = 380; _kind.Margin = new Padding(0, 2, 12, 0);
            foreach (CoverKind k in Enum.GetValues(typeof(CoverKind))) _kind.Items.Add(CoverMaker.KindName(k));
            string m = (set.Media ?? "").ToUpperInvariant();
            _kind.SelectedIndex = m.Contains("BD") ? 1 : m.StartsWith("CD") ? 2 : 0;
            _kind.SelectedIndexChanged += (s, e) => { _disc.Visible = Kind == CoverKind.DiscLabel && _set.Total > 1; Draw(); };
            top.Controls.Add(_kind);
            _disc.DropDownStyle = ComboBoxStyle.DropDownList; _disc.FlatStyle = FlatStyle.Flat;
            _disc.BackColor = Theme.Field; _disc.ForeColor = Theme.Ink; _disc.Width = 120; _disc.Margin = new Padding(0, 2, 12, 0);
            for (int i = 1; i <= Math.Max(1, set.Total); i++) _disc.Items.Add("Disc " + i);
            _disc.SelectedIndex = 0;
            _disc.Visible = false;
            _disc.SelectedIndexChanged += (s, e) => Draw();
            top.Controls.Add(_disc);
            top.Controls.Add(Theme.Button("Reset art", false, (s, e) => { _set.Art.Clear(); _changed = true; Draw(); }));
            _online = Theme.Button("Find art online", false, async (s, e) => await FindOnline());
            top.Controls.Add(_online);
            top.Controls.Add(Theme.Button("SteamGridDB key...", false, (s, e) => GridKey()));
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
            Shown += (s, e) => Draw();
            FormClosed += (s, e) =>
            {
                _quick.Dispose();
                if (_sheet != null) _sheet.Dispose();
                if (_changed && _saved != null) _saved();
            };
        }

        CoverKind Kind { get { return (CoverKind)_kind.SelectedIndex; } }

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
            using (var d = new SaveFileDialog { Filter = "PNG picture (*.png)|*.png", FileName = name + " - " + (Kind == CoverKind.DvdCase ? "DVD cover" : Kind == CoverKind.BluRayCase ? "Blu-ray cover" : Kind == CoverKind.JewelCase ? "Jewel cover" : "Disc " + (_disc.SelectedIndex + 1) + " label") + ".png" })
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
                Text = was;
                Draw();
                Note(string.Join("\n", said) + (string.IsNullOrWhiteSpace(st.GridKey) ? "\n\nFor more choices, and for Epic and GOG games, add a free SteamGridDB key." : "")
                    + (_retail.Checked ? "" : "\n\nTick \"Retail box and disc art\" to also look for scans of the real box and disc in the LaunchBox Games Database."));
            }
            catch (Exception ex) { Text = was; Note("Looking for art failed: " + ex.Message); }
            finally { _online.Enabled = true; }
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
