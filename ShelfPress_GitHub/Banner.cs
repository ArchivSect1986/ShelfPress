using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;

namespace ShelfPress
{
    // The big picture on a collection's Setup, and the disc icon that goes with it.
    public static class Banner
    {
        static readonly Color Dark = Color.FromArgb(8, 16, 30);

        // Slanted strips of each game's own artwork, fading into the collection name.
        public static Bitmap Make(string name, List<string> art, int width, int height, bool text)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                using (var b = new LinearGradientBrush(new Rectangle(0, 0, width, height), Color.FromArgb(30, 74, 150), Dark, 90F)) g.FillRectangle(b, 0, 0, width, height);

                int strips = text ? height * 82 / 100 : height;
                float each = (float)width / Math.Max(1, art.Count), slant = Math.Min(each * 0.16F, strips * 0.12F);
                for (int i = 0; i < art.Count; i++)
                {
                    // edges lean the same way; the outer ones run past the picture so no gap shows
                    float l = i * each, r = l + each;
                    float lt = i == 0 ? -1 : l + slant / 2, lb = i == 0 ? -1 : l - slant / 2;
                    float rt = i == art.Count - 1 ? width + 1 : r + slant / 2, rb = i == art.Count - 1 ? width + 1 : r - slant / 2;
                    using (var path = new GraphicsPath())
                    using (Image img = Load(art[i]))
                    {
                        if (img == null) continue;
                        path.AddPolygon(new[] { new PointF(lt, 0), new PointF(rt, 0), new PointF(rb, strips), new PointF(lb, strips) });
                        g.SetClip(path);
                        Cover(g, img, RectangleF.FromLTRB(Math.Min(lt, lb), 0, Math.Max(rt, rb), strips));
                        g.ResetClip();
                    }
                }
                using (var pen = new Pen(Color.FromArgb(210, 235, 245, 255), Math.Max(1.5F, width / 420F)))
                    for (int i = 1; i < art.Count; i++) g.DrawLine(pen, i * each + slant / 2, 0, i * each - slant / 2, strips);

                if (text)
                {
                    int top = height * 42 / 100;
                    using (var b = new LinearGradientBrush(new Rectangle(0, top - 1, width, strips - top + 2), Color.FromArgb(0, Dark), Dark, 90F))
                        g.FillRectangle(b, 0, top, width, strips - top + 1);
                    using (var b = new SolidBrush(Dark)) g.FillRectangle(b, 0, strips, width, height - strips);
                    Title(g, name.ToUpper(), new RectangleF(width * 0.05F, height * 0.70F, width * 0.9F, height * 0.26F));
                }
            }
            return bmp;
        }

        static void Title(Graphics g, string s, RectangleF box)
        {
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                for (float size = box.Height * 0.62F; ; size *= 0.92F)
                    using (var font = new Font("Segoe UI Semibold", size, FontStyle.Regular, GraphicsUnit.Pixel))
                    {
                        if (g.MeasureString(s, font).Width > box.Width && size > 8) continue;
                        var shadow = box;
                        shadow.Offset(size / 18, size / 18);
                        using (var b = new SolidBrush(Color.FromArgb(170, 0, 0, 0))) g.DrawString(s, font, b, shadow, fmt);
                        using (var b = new LinearGradientBrush(box, Color.White, Color.FromArgb(140, 190, 255), 90F)) g.DrawString(s, font, b, box, fmt);
                        return;
                    }
        }

        // Fills the box and crops what is left over. Tall pictures keep their upper part, where the faces are.
        static void Cover(Graphics g, Image img, RectangleF box)
        {
            float scale = Math.Max(box.Width / img.Width, box.Height / img.Height);
            float w = img.Width * scale, h = img.Height * scale;
            g.DrawImage(img, box.X + (box.Width - w) / 2, box.Y + (box.Height - h) * 0.3F, w, h);
        }

        public static Bitmap Load(string file)
        {
            try { using (var ms = new MemoryStream(File.ReadAllBytes(file))) using (Image i = Image.FromStream(ms)) return new Bitmap(i); }
            catch (Exception) { return null; }
        }

        public static byte[] ToJpeg(Image img, int maxWidth)
        {
            int w = Math.Min(maxWidth, img.Width), h = Math.Max(1, (int)((long)img.Height * w / img.Width));
            using (var b = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            using (var ms = new MemoryStream())
            using (var p = new EncoderParameters(1))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(Dark);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(img, 0, 0, w, h);
                }
                p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
                b.Save(ms, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), p);
                return ms.ToArray();
            }
        }

        // The middle square of a picture.
        public static Bitmap Square(Image img, int size)
        {
            var b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            int s = Math.Min(img.Width, img.Height);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using (var wrap = new ImageAttributes())
                {
                    wrap.SetWrapMode(WrapMode.TileFlipXY);      // no faint border from the resize
                    g.DrawImage(img, new Rectangle(0, 0, size, size), (img.Width - s) / 2, (img.Height - s) / 2, s, s, GraphicsUnit.Pixel, wrap);
                }
            }
            return b;
        }

        // A normal Windows icon: plain bitmaps for the small sizes, PNG for 256.
        public static byte[] ToIcon(Image square)
        {
            int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
            var data = new List<byte[]>();
            foreach (int n in sizes)
                using (Bitmap b = Square(square, n))
                using (var ms = new MemoryStream())
                {
                    if (n == 256) b.Save(ms, ImageFormat.Png);
                    else
                    {
                        var w = new BinaryWriter(ms);
                        int mask = (n + 31) / 32 * 4 * n;
                        w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32);
                        w.Write(0); w.Write(n * n * 4 + mask); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                        for (int y = n - 1; y >= 0; y--)
                            for (int x = 0; x < n; x++) { Color c = b.GetPixel(x, y); w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write((byte)255); }
                        w.Write(new byte[mask]);
                        w.Flush();
                    }
                    data.Add(ms.ToArray());
                }
            using (var ms = new MemoryStream())
            {
                var w = new BinaryWriter(ms);
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int at = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] % 256)); w.Write((byte)(sizes[i] % 256)); w.Write((short)0);
                    w.Write((short)1); w.Write((short)32); w.Write(data[i].Length); w.Write(at);
                    at += data[i].Length;
                }
                foreach (byte[] d in data) w.Write(d);
                w.Flush();
                return ms.ToArray();
            }
        }
    }
}
