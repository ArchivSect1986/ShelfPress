using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ShelfPress
{
    // Where the files of one disc go: an ISO image, or a plain folder such as a USB stick.
    public abstract class DiscWriter : IDisposable
    {
        public class Entry
        {
            public string Dir, Name;
            public long Lba, Size;
        }

        public readonly string Path;
        protected DiscWriter(string path) { Path = path; }

        public abstract long Length { get; }
        public abstract Entry Begin(string path);
        public abstract void Write(byte[] buf, int off, int count);
        public abstract void End();
        public abstract void Finish(string label);
        public abstract void Dispose();

        // Checksums of everything added whole, so a finished disc can be checked completely.
        public readonly List<DiscFile> Added = new List<DiscFile>();

        // Blank space that takes up room on the disc without being written: in an ISO it is a sparse run of zeros, so even
        // gigabytes of it are instant and take no space on the drive the ISO is saved to. Nothing reads it.
        public virtual void AddPadding(string path, long bytes) { }

        public void Add(string path, byte[] data)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                Added.Add(new DiscFile { Name = path, Size = data.Length, Sha256 = Hashing.Hex(sha.ComputeHash(data)) });
            Begin(path);
            Write(data, 0, data.Length);
            End();
        }
    }

    public class FolderWriter : DiscWriter
    {
        FileStream _fs;
        Entry _open;
        long _total;

        public FolderWriter(string path) : base(path) { Directory.CreateDirectory(path); }
        public override long Length { get { return _total; } }

        public override Entry Begin(string path)
        {
            int i = path.IndexOf('/');
            _open = new Entry { Dir = i < 0 ? "" : path.Substring(0, i), Name = path.Substring(i + 1) };
            string dir = System.IO.Path.Combine(Path, _open.Dir);
            Directory.CreateDirectory(dir);
            _fs = new FileStream(System.IO.Path.Combine(dir, _open.Name), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
            return _open;
        }

        public override void Write(byte[] buf, int off, int count)
        {
            _fs.Write(buf, off, count);
            _open.Size += count;
            _total += count;
        }

        public override void End()
        {
            _fs.Flush(true);      // really on the stick, not just in memory
            _fs.Dispose();
            _fs = null;
        }

        public override void Finish(string label) { }
        public override void Dispose() { if (_fs != null) _fs.Dispose(); }
    }

    // Writes an ISO 9660 + Joliet image straight to disk, front to back.
    // File data goes in as it is produced; the folder tables are written last and the volume headers patched in.
    // Holds the root folder and one level of subfolders, which is all a game disc needs.
    public class IsoWriter : DiscWriter
    {
        public const int Sector = 2048;

        class Dir
        {
            public string Name;                 // "" = root
            public List<Entry> Files = new List<Entry>();
            public uint Lba, Size;
        }

        readonly FileStream _fs;
        readonly List<Entry> _files = new List<Entry>();
        Entry _open;

        public IsoWriter(string path) : base(path)
        {
            _fs = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1 << 20);
            MakeSparse(_fs);
            _fs.Write(new byte[Sector * 20], 0, Sector * 20);
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, IntPtr inBuf, uint inSize, IntPtr outBuf, uint outSize, out uint returned, IntPtr overlapped);

        // On NTFS, a sparse file keeps runs of zeros it skipped over without storing them (as TargetFill's fillers do).
        static void MakeSparse(FileStream fs)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;      // other systems leave skipped runs empty anyway
            try { uint n; DeviceIoControl(fs.SafeFileHandle, 0x000900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out n, IntPtr.Zero); }
            catch (Exception) { }      // FAT and exFAT have no sparse files: the zeros are then really written
        }

        public override void AddPadding(string path, long bytes)
        {
            bytes = bytes / Sector * Sector;
            if (bytes <= 0) return;
            Begin(path);
            _fs.Flush();
            _fs.Seek(bytes, SeekOrigin.Current);
            _open.Size = bytes;
            End();
        }

        public override long Length { get { return _fs.Position; } }

        public override Entry Begin(string path)
        {
            if (_open != null) throw new InvalidOperationException("The previous file is still open.");
            int i = path.IndexOf('/');
            _open = new Entry { Dir = i < 0 ? "" : path.Substring(0, i), Name = path.Substring(i + 1), Lba = _fs.Position / Sector };
            if (_open.Name.Length > 60) throw new ArgumentException("Disc file name is too long: " + path);
            return _open;
        }

        public override void Write(byte[] buf, int off, int count)
        {
            _fs.Write(buf, off, count);
            _open.Size += count;
        }

        public override void End()
        {
            if (_open.Size >= uint.MaxValue) throw new IOException("A file on the disc is over 4 GB.");
            Pad();
            _files.Add(_open);
            _open = null;
        }

        void Pad()
        {
            int extra = (int)(_fs.Position % Sector);
            if (extra != 0) _fs.Write(new byte[Sector - extra], 0, Sector - extra);
        }

        public override void Finish(string label)
        {
            DateTime now = DateTime.Now;
            byte[] pvd = Tree(false, label, now);
            byte[] svd = Tree(true, label, now);
            _fs.Write(new byte[Sector * 150], 0, Sector * 150);    // run-out, so drives can read ahead safely
            uint total = checked((uint)(_fs.Position / Sector));
            Both32(pvd, 80, total);
            Both32(svd, 80, total);
            var end = new byte[Sector];
            end[0] = 255;
            Encoding.ASCII.GetBytes("CD001").CopyTo(end, 1);
            end[6] = 1;
            _fs.Position = 16 * Sector;
            _fs.Write(pvd, 0, Sector);
            _fs.Write(svd, 0, Sector);
            _fs.Write(end, 0, Sector);
            _fs.Flush(true);
            _fs.Dispose();
        }

        byte[] Tree(bool joliet, string label, DateTime now)
        {
            var dirs = new List<Dir> { new Dir { Name = "" } };
            foreach (string n in _files.Select(f => f.Dir).Where(d => d != "").Distinct()) dirs.Add(new Dir { Name = n });
            dirs = dirs.OrderBy(d => d.Name, StringComparer.Ordinal).ToList();
            foreach (Dir d in dirs) d.Files = _files.Where(f => f.Dir == d.Name).ToList();

            // Sizes don't depend on positions, so lay out once to measure and again to fill in.
            foreach (Dir d in dirs) d.Size = (uint)DirData(d, dirs, joliet, now).Length;
            uint lba = (uint)(_fs.Position / Sector);
            foreach (Dir d in dirs) { d.Lba = lba; lba += d.Size / Sector; }
            foreach (Dir d in dirs) { byte[] b = DirData(d, dirs, joliet, now); _fs.Write(b, 0, b.Length); }

            byte[] le = PathTable(dirs, joliet, false), be = PathTable(dirs, joliet, true);
            uint leLba = (uint)(_fs.Position / Sector);
            _fs.Write(le, 0, le.Length); Pad();
            uint beLba = (uint)(_fs.Position / Sector);
            _fs.Write(be, 0, be.Length); Pad();

            var v = new byte[Sector];
            v[0] = (byte)(joliet ? 2 : 1);
            Encoding.ASCII.GetBytes("CD001").CopyTo(v, 1);
            v[6] = 1;
            Str(v, 8, 32, "", joliet);
            Str(v, 40, 32, label, joliet);
            if (joliet) { v[88] = 0x25; v[89] = 0x2F; v[90] = 0x45; }
            Both16(v, 120, 1); Both16(v, 124, 1); Both16(v, 128, Sector);
            Both32(v, 132, (uint)le.Length);
            Le32(v, 140, leLba);
            Be32(v, 148, beLba);
            Record(new byte[] { 0 }, dirs[0].Lba, dirs[0].Size, true, now).CopyTo(v, 156);
            Str(v, 190, 128, label, joliet);
            Str(v, 318, 128, "", joliet);
            Str(v, 446, 128, "", joliet);
            Str(v, 574, 128, "SHELFCOPY", joliet);
            Str(v, 702, 37, "", joliet); Str(v, 739, 37, "", joliet); Str(v, 776, 37, "", joliet);
            byte[] stamp = Encoding.ASCII.GetBytes(now.ToString("yyyyMMddHHmmss") + "00");
            stamp.CopyTo(v, 813); v[829] = Zone(now);
            stamp.CopyTo(v, 830); v[846] = Zone(now);
            for (int i = 847; i < 881; i++) v[i] = (byte)'0';
            v[863] = 0; v[880] = 0;
            v[881] = 1;
            return v;
        }

        static byte[] DirData(Dir d, List<Dir> dirs, bool joliet, DateTime now)
        {
            Dir root = dirs[0];
            var items = new List<KeyValuePair<byte[], byte[]>>();
            if (d == root)
                foreach (Dir s in dirs.Skip(1))
                {
                    byte[] n = Name(s.Name, joliet, true);
                    items.Add(new KeyValuePair<byte[], byte[]>(n, Record(n, s.Lba, s.Size, true, now)));
                }
            foreach (Entry f in d.Files)
            {
                byte[] n = Name(f.Name, joliet, false);
                items.Add(new KeyValuePair<byte[], byte[]>(n, Record(n, (uint)f.Lba, (uint)f.Size, false, now)));
            }
            if (!joliet) items = Unique(items, now);
            items.Sort((a, b) => Compare(a.Key, b.Key));
            for (int i = 1; i < items.Count; i++)
                if (Compare(items[i - 1].Key, items[i].Key) == 0) throw new IOException("Two files on the disc have the same name.");

            var ms = new MemoryStream();
            foreach (byte[] r in new[] { Record(new byte[] { 0 }, d.Lba, d.Size, true, now), Record(new byte[] { 1 }, root.Lba, root.Size, true, now) }
                                 .Concat(items.Select(i => i.Value)))
            {
                int left = Sector - (int)(ms.Length % Sector);
                if (r.Length > left) ms.Write(new byte[left], 0, left);
                ms.Write(r, 0, r.Length);
            }
            int tail = (int)(ms.Length % Sector);
            if (tail != 0) ms.Write(new byte[Sector - tail], 0, Sector - tail);
            return ms.ToArray();
        }

        static byte[] PathTable(List<Dir> dirs, bool joliet, bool big)
        {
            var ms = new MemoryStream();
            foreach (Dir d in dirs)
            {
                byte[] n = d.Name == "" ? new byte[] { 0 } : Name(d.Name, joliet, true);
                var r = new byte[8 + n.Length + n.Length % 2];
                r[0] = (byte)n.Length;
                if (big) { Be32(r, 2, d.Lba); r[7] = 1; } else { Le32(r, 2, d.Lba); r[6] = 1; }
                n.CopyTo(r, 8);
                ms.Write(r, 0, r.Length);
            }
            return ms.ToArray();
        }

        static byte[] Record(byte[] name, uint lba, uint size, bool dir, DateTime t)
        {
            int len = 33 + name.Length;
            var r = new byte[len + len % 2];
            r[0] = (byte)r.Length;
            Both32(r, 2, lba);
            Both32(r, 10, size);
            r[18] = (byte)(t.Year - 1900); r[19] = (byte)t.Month; r[20] = (byte)t.Day;
            r[21] = (byte)t.Hour; r[22] = (byte)t.Minute; r[23] = (byte)t.Second; r[24] = Zone(t);
            r[25] = (byte)(dir ? 2 : 0);
            Both16(r, 28, 1);
            r[32] = (byte)name.Length;
            name.CopyTo(r, 33);
            return r;
        }

        // The short ISO 9660 names are cut to 22 characters, so two long names can come out the same. Windows reads the
        // long (Joliet) names, but the short table must still have no two alike: the later ones get ~2, ~3 and so on.
        static List<KeyValuePair<byte[], byte[]>> Unique(List<KeyValuePair<byte[], byte[]>> items, DateTime now)
        {
            var seen = new HashSet<string>();
            var list = new List<KeyValuePair<byte[], byte[]>>();
            foreach (var it in items)
            {
                string n = Encoding.ASCII.GetString(it.Key);
                if (seen.Add(n)) { list.Add(it); continue; }
                bool file = n.EndsWith(";1");
                string stem = file ? n.Substring(0, n.LastIndexOf('.')) : n, ext = file ? n.Substring(n.LastIndexOf('.')) : "";
                int max = file ? 22 : 30;
                string fresh = null;
                for (int k = 2; fresh == null || !seen.Add(fresh); k++)
                {
                    string tag = "_" + k;
                    fresh = (stem.Length + tag.Length > max ? stem.Substring(0, max - tag.Length) : stem) + tag + ext;
                }
                byte[] name = Encoding.ASCII.GetBytes(fresh);
                // the record holds the name: build it again with the new one, keeping where it points
                byte[] old = it.Value, rec = new byte[(33 + name.Length + 1) / 2 * 2];
                Array.Copy(old, 0, rec, 0, 33);
                rec[0] = (byte)rec.Length;
                rec[32] = (byte)name.Length;
                name.CopyTo(rec, 33);
                list.Add(new KeyValuePair<byte[], byte[]>(name, rec));
            }
            return list;
        }

        static byte[] Name(string s, bool joliet, bool dir)
        {
            if (joliet) return Encoding.BigEndianUnicode.GetBytes(dir ? s : s + ";1");
            Func<string, int, string> clean = (x, max) =>
            {
                x = new string(x.ToUpperInvariant().Select(c => c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' ? c : '_').ToArray());
                return x.Length > max ? x.Substring(0, max) : x;
            };
            if (dir) return Encoding.ASCII.GetBytes(clean(s, 30));
            int dot = s.LastIndexOf('.');
            string ext = dot < 0 ? "" : clean(s.Substring(dot + 1), 6);
            return Encoding.ASCII.GetBytes(clean(dot < 0 ? s : s.Substring(0, dot), 22) + "." + ext + ";1");
        }

        static int Compare(byte[] a, byte[] b)
        {
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++) if (a[i] != b[i]) return a[i] - b[i];
            return a.Length - b.Length;
        }

        static void Str(byte[] v, int at, int len, string s, bool joliet)
        {
            if (joliet)
            {
                for (int i = 0; i + 1 < len; i += 2) v[at + i + 1] = 0x20;
                byte[] b = Encoding.BigEndianUnicode.GetBytes(s.Length > len / 2 ? s.Substring(0, len / 2) : s);
                b.CopyTo(v, at);
            }
            else
            {
                for (int i = 0; i < len; i++) v[at + i] = 0x20;
                Encoding.ASCII.GetBytes(s.Length > len ? s.Substring(0, len) : s).CopyTo(v, at);
            }
        }

        static byte Zone(DateTime t) { return unchecked((byte)(sbyte)(TimeZoneInfo.Local.GetUtcOffset(t).TotalMinutes / 15)); }
        static void Le32(byte[] b, int i, uint v) { b[i] = (byte)v; b[i + 1] = (byte)(v >> 8); b[i + 2] = (byte)(v >> 16); b[i + 3] = (byte)(v >> 24); }
        static void Be32(byte[] b, int i, uint v) { b[i + 3] = (byte)v; b[i + 2] = (byte)(v >> 8); b[i + 1] = (byte)(v >> 16); b[i] = (byte)(v >> 24); }
        static void Both32(byte[] b, int i, uint v) { Le32(b, i, v); Be32(b, i + 4, v); }
        static void Both16(byte[] b, int i, int v) { b[i] = b[i + 3] = (byte)v; b[i + 1] = b[i + 2] = (byte)(v >> 8); }

        public override void Dispose() { _fs.Dispose(); }
    }
}
