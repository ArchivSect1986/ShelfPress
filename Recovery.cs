using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace ShelfPress
{
    // Recovery data: repair blocks that let a scratched or ageing disc still be read in full.
    //
    // Each data part (up to 2 GB) gets a "<part>.rec" file right after it on the same disc. The part is split into 1 MB
    // blocks, and every block's MD5 is kept so a bad block is found without guessing. The blocks are dealt out into groups
    // of at most 200, interleaved (block 0 to group 0, block 1 to group 1, and so on), and each group gets a few repair
    // blocks made with a Reed-Solomon code over GF(256) (a Cauchy matrix). Any bad blocks in a group can be rebuilt as long as
    // the group has at least as many good repair blocks. Because the groups are interleaved, one scratch that wipes out a run
    // of blocks in a row costs each group only a few of them: at 5%, about 100 MB in a row per 2 GB part can be lost.
    //
    // Nothing here unlocks or changes game files: it only rebuilds the bytes ShelfPress itself put on the disc.
    public static class GF
    {
        static readonly byte[] Exp = new byte[512];
        static readonly byte[] Log = new byte[256];
        public static readonly byte[] Table = new byte[256 * 256];     // Table[a * 256 + b] = a times b

        static GF()
        {
            int x = 1;
            for (int i = 0; i < 255; i++)
            {
                Exp[i] = (byte)x;
                Log[x] = (byte)i;
                x <<= 1;
                if ((x & 0x100) != 0) x ^= 0x11D;
            }
            for (int i = 255; i < 512; i++) Exp[i] = Exp[i - 255];
            for (int a = 1; a < 256; a++)
                for (int b = 1; b < 256; b++)
                    Table[a * 256 + b] = Exp[Log[a] + Log[b]];
        }

        public static byte Mul(byte a, byte b) { return Table[a * 256 + b]; }
        public static byte Inv(byte a) { if (a == 0) throw new DivideByZeroException(); return Exp[255 - Log[a]]; }

        // dst ^= c * src, for count bytes
        public static unsafe void MulAdd(byte[] dst, byte[] src, byte c, int count)
        {
            if (c == 0) return;
            if (count > dst.Length || count > src.Length) throw new ArgumentOutOfRangeException("count");
            fixed (byte* d0 = dst, s0 = src, t0 = &Table[c * 256])
            {
                // eight bytes at a time: look each one up, put them back together and XOR them in as one ulong
                ulong* d = (ulong*)d0;
                byte* s = s0;
                int words = count / 8;
                for (int w = 0; w < words; w++, s += 8)
                {
                    ulong v = t0[s[0]] | (ulong)t0[s[1]] << 8 | (ulong)t0[s[2]] << 16 | (ulong)t0[s[3]] << 24
                            | (ulong)t0[s[4]] << 32 | (ulong)t0[s[5]] << 40 | (ulong)t0[s[6]] << 48 | (ulong)t0[s[7]] << 56;
                    d[w] ^= v;
                }
                for (int i = words * 8; i < count; i++) d0[i] ^= t0[s0[i]];
            }
        }
    }

    public class RecoveryLayout
    {
        public const int Block = 1 << 20;
        public const int MaxGroup = 200;
        public const string Magic = "SPREC1";

        public long Size;          // the part's real length
        public int Blocks, Groups, Percent;
        public int Base;           // the Cauchy matrix's first data column: the most repair blocks any group was planned with
        public int[] Repair;       // repair blocks in each group
        public byte[][] DataHash, RepairHash;
        public long RepairStart;   // where the repair blocks start in the .rec file

        public int GroupOf(int block) { return block % Groups; }
        public int IndexOf(int block) { return block / Groups; }
        public int CountIn(int group) { return Blocks / Groups + (group < Blocks % Groups ? 1 : 0); }

        // Repair blocks per group from the planned size; the real part may end up shorter.
        public static RecoveryLayout Plan(long plannedSize, int percent)
        {
            var l = new RecoveryLayout { Percent = percent };
            int n = (int)Math.Max(1, (plannedSize + Block - 1) / Block);
            l.Groups = Math.Max(1, (n + MaxGroup - 1) / MaxGroup);
            l.Repair = new int[l.Groups];
            l.Blocks = n;
            for (int g = 0; g < l.Groups; g++) l.Repair[g] = Math.Max(1, (int)Math.Ceiling(l.CountIn(g) * percent / 100.0));
            l.Base = l.Repair.Max();
            return l;
        }

        // The Cauchy matrix entry for repair row p and data index i in a group.
        public byte Coef(int p, int i) { return GF.Inv((byte)(p ^ (Base + i))); }

        public int HeaderSize { get { return 7 + 4 + 8 + 4 + 4 + 4 + 4 + 4 * Groups + 16 * Blocks + 16 * Repair.Sum() + 32; } }

        // The .rec file's size for a part of this many bytes.
        public static long FileSize(long partSize, int percent)
        {
            RecoveryLayout l = Plan(partSize, percent);
            return l.HeaderSize + (long)l.Repair.Sum() * Block;
        }

        public byte[] Header()
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(Encoding.ASCII.GetBytes(Magic));
                w.Write((byte)1);
                w.Write(Block);
                w.Write(Size);
                w.Write(Blocks);
                w.Write(Groups);
                w.Write(Percent);
                w.Write(Base);
                foreach (int r in Repair) w.Write(r);
                foreach (byte[] h in DataHash) w.Write(h);
                foreach (byte[] h in RepairHash) w.Write(h);
                w.Flush();
                byte[] body = ms.ToArray();
                using (var sha = SHA256.Create()) w.Write(sha.ComputeHash(body));
                w.Flush();
                return ms.ToArray();
            }
        }

        public static RecoveryLayout Read(Stream s)
        {
            var r = new BinaryReader(s);
            byte[] magic = r.ReadBytes(7);
            if (magic.Length != 7 || Encoding.ASCII.GetString(magic, 0, 6) != Magic || magic[6] != 1) throw new InvalidDataException("This isn't ShelfPress recovery data.");
            if (r.ReadInt32() != Block) throw new InvalidDataException("Unknown recovery block size.");
            var l = new RecoveryLayout { Size = r.ReadInt64(), Blocks = r.ReadInt32(), Groups = r.ReadInt32(), Percent = r.ReadInt32(), Base = r.ReadInt32() };
            if (l.Blocks < 1 || l.Groups < 1 || l.Groups > 1 << 16 || l.Blocks > 1 << 22 || l.Size > (long)l.Blocks * Block || l.Base < 1 || l.Base > 60)
                throw new InvalidDataException("The recovery data is damaged.");
            l.Repair = new int[l.Groups];
            for (int g = 0; g < l.Groups; g++) l.Repair[g] = r.ReadInt32();
            if (l.Repair.Any(x => x < 0 || x > l.Base) || l.Base + (l.Blocks + l.Groups - 1) / l.Groups > 256) throw new InvalidDataException("The recovery data is damaged.");
            l.DataHash = new byte[l.Blocks][];
            for (int i = 0; i < l.Blocks; i++) l.DataHash[i] = r.ReadBytes(16);
            l.RepairHash = new byte[l.Repair.Sum()][];
            for (int i = 0; i < l.RepairHash.Length; i++) l.RepairHash[i] = r.ReadBytes(16);
            byte[] check = r.ReadBytes(32);
            if (!check.SequenceEqual(SHA(l.HeaderBody()))) throw new InvalidDataException("The recovery data is damaged.");
            l.RepairStart = l.HeaderSize;
            return l;
        }

        byte[] HeaderBody() { byte[] h = Header(); return h.Take(h.Length - 32).ToArray(); }

        static byte[] SHA(byte[] b) { using (var sha = SHA256.Create()) return sha.ComputeHash(b); }

        // Index of a repair block among all of them, in group order.
        public int RepairIndex(int group, int p) { int n = 0; for (int g = 0; g < group; g++) n += Repair[g]; return n + p; }

        public static byte[] Md5(byte[] block)
        {
            using (var md5 = MD5.Create()) return md5.ComputeHash(block, 0, Block);
        }
    }

    // Built while a part is written: every byte also goes in here, and Finish gives the .rec file.
    public class RecoveryEncoder
    {
        readonly RecoveryLayout _l;
        readonly byte[][][] _repair;          // [group][row] = repair block
        readonly List<byte[]> _hashes = new List<byte[]>();
        readonly byte[] _block = new byte[RecoveryLayout.Block];
        int _fill, _index;
        long _size;

        public RecoveryEncoder(long plannedSize, int percent)
        {
            _l = RecoveryLayout.Plan(plannedSize, percent);
            _repair = new byte[_l.Groups][][];
        }

        public void Write(byte[] b, int off, int count)
        {
            while (count > 0)
            {
                int n = Math.Min(count, _block.Length - _fill);
                Buffer.BlockCopy(b, off, _block, _fill, n);
                _fill += n; off += n; count -= n; _size += n;
                if (_fill == _block.Length) Flush();
            }
        }

        void Flush()
        {
            if (_index >= _l.Blocks) throw new InvalidOperationException("The part is bigger than planned.");
            if (_fill < _block.Length) Array.Clear(_block, _fill, _block.Length - _fill);
            _hashes.Add(RecoveryLayout.Md5(_block));
            int g = _l.GroupOf(_index), i = _l.IndexOf(_index);
            if (_repair[g] == null) { _repair[g] = new byte[_l.Repair[g]][]; for (int p = 0; p < _l.Repair[g]; p++) _repair[g][p] = new byte[RecoveryLayout.Block]; }
            byte[][] rows = _repair[g];
            Parallel.For(0, rows.Length, p => GF.MulAdd(rows[p], _block, _l.Coef(p, i), RecoveryLayout.Block));
            _index++;
            _fill = 0;
        }

        public byte[] Finish()
        {
            if (_fill > 0 || _index == 0) Flush();
            // The part may be shorter than planned (a game's last part). Blocks were dealt out with the planned number of
            // groups, so that stays; each group keeps only the repair rows its real block count needs (every row is an
            // equation of its own, so dropping the last ones is fine), and groups that got no blocks keep none.
            var l = new RecoveryLayout { Size = _size, Blocks = _index, Groups = _l.Groups, Percent = _l.Percent, Base = _l.Base };
            l.Repair = new int[l.Groups];
            for (int g = 0; g < l.Groups; g++)
            {
                int k = l.CountIn(g);
                l.Repair[g] = k == 0 ? 0 : Math.Min(_l.Repair[g], Math.Max(1, (int)Math.Ceiling(k * l.Percent / 100.0)));
            }
            l.DataHash = _hashes.ToArray();
            var rows = new List<byte[]>();
            for (int g = 0; g < l.Groups; g++)
                for (int p = 0; p < l.Repair[g]; p++)
                    rows.Add(_repair[g] != null && p < _repair[g].Length ? _repair[g][p] : new byte[RecoveryLayout.Block]);
            l.RepairHash = rows.Select(RecoveryLayout.Md5).ToArray();
            byte[] head = l.Header();
            var all = new byte[head.Length + (long)rows.Count * RecoveryLayout.Block];
            Buffer.BlockCopy(head, 0, all, 0, head.Length);
            long at = head.Length;
            foreach (byte[] r in rows) { Buffer.BlockCopy(r, 0, all, (int)at, r.Length); at += r.Length; }
            return all;
        }
    }

    public class RecoveryReport
    {
        public int BadBlocks, BadRepair;
        public bool Repairable = true;
    }

    public static class Recovery
    {
        public static string RecName(string part) { return part + ".rec"; }

        // The biggest part (in whole sectors) that fits in room together with its .rec file.
        public static long PartFor(long room, long maxPart, int percent)
        {
            long cap = Math.Min(room, maxPart) / IsoWriter.Sector;
            long lo = 0, hi = cap;
            while (lo < hi)
            {
                long mid = (lo + hi + 1) / 2;
                long p = mid * IsoWriter.Sector;
                if (p + Round(RecoveryLayout.FileSize(p, percent)) <= room) lo = mid; else hi = mid - 1;
            }
            return lo * IsoWriter.Sector;
        }

        // How much room a game of this size takes with recovery data, in parts of at most maxPart.
        public static long WithRecovery(long size, long maxPart, int percent)
        {
            if (percent <= 0) return size;
            long total = 0;
            for (long left = size; left > 0; left -= maxPart)
            {
                long p = Math.Min(left, maxPart);
                total += Round(p) + Round(RecoveryLayout.FileSize(p, percent));
            }
            return total;
        }

        static long Round(long n) { return (n + IsoWriter.Sector - 1) / IsoWriter.Sector * IsoWriter.Sector; }

        // Reads one block of a part, zero-padded. False when it can't be read or doesn't match its MD5.
        static bool ReadBlock(Stream part, RecoveryLayout l, int j, byte[] buf)
        {
            try
            {
                part.Position = (long)j * RecoveryLayout.Block;
                int want = (int)Math.Min(RecoveryLayout.Block, l.Size - part.Position), got = 0;
                while (got < want)
                {
                    int n = part.Read(buf, got, want - got);
                    if (n <= 0) break;
                    got += n;
                }
                if (got < want) return false;
                Array.Clear(buf, got, buf.Length - got);
            }
            catch (IOException) { return false; }
            return RecoveryLayout.Md5(buf).SequenceEqual(l.DataHash[j]);
        }

        static bool ReadRepair(Stream rec, RecoveryLayout l, int group, int p, byte[] buf)
        {
            int idx = l.RepairIndex(group, p);
            try
            {
                rec.Position = l.RepairStart + (long)idx * RecoveryLayout.Block;
                int got = 0;
                while (got < buf.Length)
                {
                    int n = rec.Read(buf, got, buf.Length - got);
                    if (n <= 0) return false;
                    got += n;
                }
            }
            catch (IOException) { return false; }
            return RecoveryLayout.Md5(buf).SequenceEqual(l.RepairHash[idx]);
        }

        public static RecoveryLayout Load(string recPath)
        {
            using (var s = new FileStream(recPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16)) return RecoveryLayout.Read(s);
        }

        // Finds the bad blocks of a part, and whether the recovery data can rebuild them.
        public static RecoveryReport Scan(string partPath, string recPath, Action<int> bytes, System.Threading.CancellationToken cancel)
        {
            RecoveryLayout l = Load(recPath);
            var rep = new RecoveryReport();
            var bad = new int[l.Groups];
            var buf = new byte[RecoveryLayout.Block];
            using (var part = OpenOrNull(partPath))
                for (int j = 0; j < l.Blocks; j++)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (part == null || !ReadBlock(part, l, j, buf)) { rep.BadBlocks++; bad[l.GroupOf(j)]++; }
                    if (bytes != null) bytes((int)Math.Min(RecoveryLayout.Block, l.Size - (long)j * RecoveryLayout.Block));
                }
            using (var rec = new FileStream(recPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
                for (int g = 0; g < l.Groups; g++)
                {
                    if (bad[g] == 0) continue;
                    int good = 0;
                    for (int p = 0; p < l.Repair[g]; p++) if (ReadRepair(rec, l, g, p, buf)) good++; else rep.BadRepair++;
                    if (good < bad[g]) rep.Repairable = false;
                }
            return rep;
        }

        static FileStream OpenOrNull(string path)
        {
            try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16); }
            catch (IOException) { return null; }
        }

        // Writes a repaired copy of the part to outPath. Returns how many blocks were rebuilt. Throws when it can't be done.
        public static int Repair(string partPath, string recPath, string outPath, System.Threading.CancellationToken cancel)
        {
            RecoveryLayout l = Load(recPath);
            var buf = new byte[RecoveryLayout.Block];
            var badIn = new List<int>[l.Groups];
            using (var outp = new FileStream(outPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16))
            {
                outp.SetLength(l.Size);
                int badCount = 0;
                using (var part = OpenOrNull(partPath))
                    for (int j = 0; j < l.Blocks; j++)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (part != null && ReadBlock(part, l, j, buf)) WriteBlock(outp, l, j, buf);
                        else
                        {
                            int g = l.GroupOf(j);
                            (badIn[g] = badIn[g] ?? new List<int>()).Add(l.IndexOf(j));
                            badCount++;
                        }
                    }
                if (badCount == 0) return 0;

                using (var rec = new FileStream(recPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
                    for (int g = 0; g < l.Groups; g++)
                    {
                        if (badIn[g] == null) continue;
                        cancel.ThrowIfCancellationRequested();
                        List<int> missing = badIn[g];
                        int e = missing.Count, k = l.CountIn(g);
                        // the good repair rows, as many as there are missing blocks
                        var rows = new List<int>();
                        var syn = new List<byte[]>();
                        for (int p = 0; p < l.Repair[g] && rows.Count < e; p++)
                        {
                            var r = new byte[RecoveryLayout.Block];
                            if (!ReadRepair(rec, l, g, p, r)) continue;
                            rows.Add(p);
                            syn.Add(r);
                        }
                        if (rows.Count < e)
                            throw new InvalidDataException("Too much of this part is damaged to repair (" + e + " bad blocks in one group, " + rows.Count + " good repair blocks).");
                        // take the good blocks out of each repair row, leaving only the missing ones
                        var missingSet = new HashSet<int>(missing);
                        for (int i = 0; i < k; i++)
                        {
                            if (missingSet.Contains(i)) continue;
                            ReadOut(outp, l, g + i * l.Groups, buf);
                            int ii = i;
                            Parallel.For(0, rows.Count, r => GF.MulAdd(syn[r], buf, l.Coef(rows[r], ii), RecoveryLayout.Block));
                        }
                        // solve the e x e Cauchy system
                        byte[,] inv = Invert(e, (r, c) => l.Coef(rows[r], missing[c]));
                        for (int c = 0; c < e; c++)
                        {
                            var d = new byte[RecoveryLayout.Block];
                            for (int r = 0; r < e; r++) GF.MulAdd(d, syn[r], inv[c, r], RecoveryLayout.Block);
                            WriteBlock(outp, l, g + missing[c] * l.Groups, d);
                        }
                    }
                return badCount;
            }
        }

        static void WriteBlock(FileStream o, RecoveryLayout l, int j, byte[] b)
        {
            o.Position = (long)j * RecoveryLayout.Block;
            o.Write(b, 0, (int)Math.Min(RecoveryLayout.Block, l.Size - o.Position));
        }

        static void ReadOut(FileStream o, RecoveryLayout l, int j, byte[] b)
        {
            o.Position = (long)j * RecoveryLayout.Block;
            int want = (int)Math.Min(RecoveryLayout.Block, l.Size - o.Position), got = 0;
            while (got < want) { int n = o.Read(b, got, want - got); if (n <= 0) throw new IOException("Short read while repairing."); got += n; }
            Array.Clear(b, got, b.Length - got);
        }

        // Gauss-Jordan in GF(256).
        static byte[,] Invert(int n, Func<int, int, byte> at)
        {
            var a = new byte[n, 2 * n];
            for (int r = 0; r < n; r++) { for (int c = 0; c < n; c++) a[r, c] = at(r, c); a[r, n + r] = 1; }
            for (int col = 0; col < n; col++)
            {
                int piv = col;
                while (piv < n && a[piv, col] == 0) piv++;
                if (piv == n) throw new InvalidDataException("The recovery data can't be used.");
                if (piv != col) for (int c = 0; c < 2 * n; c++) { byte t = a[col, c]; a[col, c] = a[piv, c]; a[piv, c] = t; }
                byte iv = GF.Inv(a[col, col]);
                for (int c = 0; c < 2 * n; c++) a[col, c] = GF.Mul(a[col, c], iv);
                for (int r = 0; r < n; r++)
                {
                    if (r == col || a[r, col] == 0) continue;
                    byte f = a[r, col];
                    for (int c = 0; c < 2 * n; c++) a[r, c] ^= GF.Mul(f, a[col, c]);
                }
            }
            var inv = new byte[n, n];
            for (int r = 0; r < n; r++) for (int c = 0; c < n; c++) inv[r, c] = a[r, n + c];
            return inv;
        }
    }
}
