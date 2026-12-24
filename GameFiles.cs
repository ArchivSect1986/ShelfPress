using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ShelfPress
{
    // Plain tar, so the data on the discs can be opened by 7-Zip or any tar tool without ShelfPress.
    public static class Tar
    {
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        const long OctalMax = 8589934591;      // bigger files need an extended header

        public static void WriteEntry(Stream o, string path, bool dir, long size, DateTime mtimeUtc)
        {
            if (dir) path += "/";
            byte[] name = Encoding.UTF8.GetBytes(path);
            bool plain = name.Length <= 100 && name.Length == path.Length;
            if (!plain || size > OctalMax)
            {
                var ms = new MemoryStream();
                if (!plain) Pax(ms, "path", path);
                if (size > OctalMax) Pax(ms, "size", size.ToString());
                byte[] data = ms.ToArray();
                Header(o, Encoding.ASCII.GetBytes("PaxHeader"), 'x', data.Length, mtimeUtc);
                o.Write(data, 0, data.Length);
                Pad(o, data.Length);
            }
            byte[] shortName = plain ? name : Encoding.ASCII.GetBytes(dir ? "long-name/" : "long-name");
            Header(o, shortName, dir ? '5' : '0', size > OctalMax ? 0 : size, mtimeUtc);
        }

        public static void Pad(Stream o, long size)
        {
            int n = (int)(size % 512);
            if (n != 0) o.Write(new byte[512 - n], 0, 512 - n);
        }

        public static void WriteEnd(Stream o) { o.Write(new byte[1024], 0, 1024); }

        static void Pax(Stream o, string key, string value)
        {
            byte[] body = Encoding.UTF8.GetBytes(" " + key + "=" + value + "\n");
            int len = body.Length + 1;
            while (len != body.Length + len.ToString().Length) len = body.Length + len.ToString().Length;
            byte[] n = Encoding.ASCII.GetBytes(len.ToString());
            o.Write(n, 0, n.Length);
            o.Write(body, 0, body.Length);
        }

        static void Header(Stream o, byte[] name, char type, long size, DateTime mtime)
        {
            var h = new byte[512];
            name.CopyTo(h, 0);
            Octal(h, 100, 8, type == '5' ? 493 : 420);
            Octal(h, 108, 8, 0);
            Octal(h, 116, 8, 0);
            Octal(h, 124, 12, size);
            Octal(h, 136, 12, Math.Max(0, (long)(mtime - Epoch).TotalSeconds));
            h[156] = (byte)type;
            Encoding.ASCII.GetBytes("ustar").CopyTo(h, 257);
            h[263] = h[264] = (byte)'0';
            for (int i = 148; i < 156; i++) h[i] = 32;
            int sum = 0;
            foreach (byte b in h) sum += b;
            Octal(h, 148, 7, sum);
            o.Write(h, 0, 512);
        }

        static void Octal(byte[] h, int at, int len, long v)
        {
            Encoding.ASCII.GetBytes(Convert.ToString(v, 8).PadLeft(len - 1, '0')).CopyTo(h, at);
            h[at + len - 1] = 0;
        }

        public class Item
        {
            public string Path;
            public bool Dir;
            public long Size;
            public DateTime Time;
        }

        static Exception Damaged() { return new InvalidDataException("The game data on the disc is damaged."); }

        // open() returns the stream to fill for a file, or null for a folder.
        public static void Read(Stream s, Func<Item, Stream> open, Action<Item> close, Action<int> bytes, CancellationToken cancel)
        {
            var h = new byte[512];
            var buf = new byte[1 << 20];
            string longPath = null;
            long longSize = -1;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                Fill(s, h, 512);
                if (h[0] == 0)
                {
                    while (s.Read(buf, 0, buf.Length) > 0) cancel.ThrowIfCancellationRequested();   // so the last part is checked too
                    return;
                }
                int sum = 0;
                for (int i = 0; i < 512; i++) sum += i >= 148 && i < 156 ? 32 : h[i];
                if (sum != ParseOctal(h, 148, 8)) throw Damaged();
                long size = ParseOctal(h, 124, 12);
                char type = (char)h[156];
                if (type == 'x')
                {
                    if (size > 1 << 20) throw Damaged();
                    var d = new byte[size];
                    Fill(s, d, d.Length);
                    Skip(s, size);
                    foreach (KeyValuePair<string, string> kv in ParsePax(d))
                    {
                        if (kv.Key == "path") longPath = kv.Value;
                        else if (kv.Key == "size" && !long.TryParse(kv.Value, out longSize)) throw Damaged();
                    }
                    continue;
                }
                if (type != '0' && type != '5') throw Damaged();
                int end = Array.IndexOf(h, (byte)0, 0, 100);
                var item = new Item
                {
                    Path = (longPath ?? Encoding.UTF8.GetString(h, 0, end < 0 ? 100 : end)).TrimEnd('/'),
                    Dir = type == '5',
                    Size = longSize >= 0 ? longSize : size,
                    Time = Epoch.AddSeconds(ParseOctal(h, 136, 12))
                };
                longPath = null;
                longSize = -1;
                using (Stream o = open(item))
                {
                    long left = item.Size;
                    while (left > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        int n = s.Read(buf, 0, (int)Math.Min(left, buf.Length));
                        if (n <= 0) throw new EndOfStreamException("The game data ends too early.");
                        if (o != null) o.Write(buf, 0, n);
                        left -= n;
                        bytes(n);
                    }
                }
                Skip(s, item.Size);
                close(item);
            }
        }

        static IEnumerable<KeyValuePair<string, string>> ParsePax(byte[] d)
        {
            int at = 0;
            while (at < d.Length)
            {
                int sp = Array.IndexOf(d, (byte)' ', at);
                int len;
                if (sp < 0 || !int.TryParse(Encoding.ASCII.GetString(d, at, sp - at), out len) || len <= sp - at + 1 || at + len > d.Length) throw Damaged();
                string body = Encoding.UTF8.GetString(d, sp + 1, at + len - sp - 2);
                int eq = body.IndexOf('=');
                if (eq > 0) yield return new KeyValuePair<string, string>(body.Substring(0, eq), body.Substring(eq + 1));
                at += len;
            }
        }

        static void Skip(Stream s, long size)
        {
            int n = (int)(size % 512);
            if (n != 0) Fill(s, new byte[512 - n], 512 - n);
        }

        static void Fill(Stream s, byte[] b, int count)
        {
            int at = 0;
            while (at < count)
            {
                int n = s.Read(b, at, count - at);
                if (n <= 0) throw new EndOfStreamException("The game data ends too early.");
                at += n;
            }
        }

        static long ParseOctal(byte[] h, int at, int len)
        {
            long v = 0;
            for (int i = at; i < at + len; i++)
            {
                if (h[i] == 0 || h[i] == 32) { if (v > 0) break; continue; }
                if (h[i] < '0' || h[i] > '7') throw Damaged();
                v = v * 8 + (h[i] - '0');
            }
            return v;
        }
    }

    public abstract class OneWayStream : Stream
    {
        public override bool CanRead { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override bool CanSeek { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override void Flush() { }
        public override int Read(byte[] b, int o, int c) { throw new NotSupportedException(); }
        public override void Write(byte[] b, int o, int c) { throw new NotSupportedException(); }
        public override long Seek(long o, SeekOrigin r) { throw new NotSupportedException(); }
        public override void SetLength(long v) { throw new NotSupportedException(); }
    }

    public class OpenDisc
    {
        public DiscWriter Iso;
        public DiscInfo Info;
        public List<DiscWriter.Entry> Entries = new List<DiscWriter.Entry>();
    }

    // Cuts what is written to it into parts just under 2 GB, and starts a new disc whenever one is full.
    public class DiscSpanner : OneWayStream
    {
        const long MaxPart = 2147481600;
        public readonly List<OpenDisc> Discs = new List<OpenDisc>();
        readonly Func<int, OpenDisc> _newDisc;
        readonly long _limit;
        readonly string _name;
        readonly int _recovery;        // percent of repair data per part, 0 for none
        readonly bool _fill;           // fill the last disc: more recovery data, then blank padding before and after the data
        readonly long _total;          // the most the game can come to, for working out what is left (0 = unknown)
        int _pct;                      // recovery percent for the parts being written now
        long _written;
        int _count;
        long _left;
        public const int MaxFillPercent = 25;
        SHA256 _sha;
        RecoveryEncoder _rec;
        string _partName;

        public DiscSpanner(Func<int, OpenDisc> newDisc, long limit, string name, int recovery = 0, bool fill = false, long total = 0)
        {
            _newDisc = newDisc;
            _limit = limit;
            _name = name;
            _recovery = _pct = recovery;
            _fill = fill && limit > 0 && total > 0;
            _total = total;
            Discs.Add(newDisc(1));
        }

        OpenDisc Last { get { return Discs[Discs.Count - 1]; } }
        long Room { get { return _limit == 0 ? MaxPart : (_limit - DiscBuilder.Tail - Last.Iso.Length) / IsoWriter.Sector * IsoWriter.Sector; } }
        public override bool CanWrite { get { return true; } }

        public override void Write(byte[] b, int off, int count)
        {
            while (count > 0)
            {
                if (_left == 0) NextPart();
                int n = (int)Math.Min(count, _left);
                Last.Iso.Write(b, off, n);
                _sha.TransformBlock(b, off, n, null, 0);
                if (_rec != null) _rec.Write(b, off, n);
                _left -= n;
                _written += n;
                off += n;
                count -= n;
            }
        }

        void NextPart()
        {
            EndPart();
            if (_count == 0) StartDisc();
            if (Usable <= 0) { Discs.Add(_newDisc(Discs.Count + 1)); StartDisc(); }
            if (Usable <= 0) throw new IOException("The disc type is too small.");
            _left = Usable;
            string name = _name + "." + (++_count).ToString("000");
            Last.Entries.Add(Last.Iso.Begin("Data/" + name));
            Last.Info.Files.Add(new DiscFile { Name = name });
            _sha = SHA256.Create();
            _partName = name;
            if (_pct > 0) _rec = new RecoveryEncoder(_left, _pct);
        }

        public void EndPart()
        {
            if (_sha == null) return;
            _sha.TransformFinalBlock(new byte[0], 0, 0);
            DiscFile p = Last.Info.Files[Last.Info.Files.Count - 1];
            p.Sha256 = Hashing.Hex(_sha.Hash);
            p.Size = Last.Entries[Last.Entries.Count - 1].Size;
            _sha.Dispose();
            _sha = null;
            Last.Iso.End();
            if (_rec != null)
            {
                // the part's repair blocks, right after it on the same disc
                byte[] rec = _rec.Finish();
                _rec = null;
                Last.Iso.Add("Data/" + Recovery.RecName(_partName), rec);
            }
        }

        // When a disc starts: if the rest of the game fits on it with room to spare, this is the last disc. Then the spare
        // room is used the way TargetFill Pro uses it: first for more recovery data (up to 25%, only when recovery data is
        // on at all), and what is still left becomes blank padding, half here before the data and half after it (the
        // builder adds that), so the data sits in the middle of the disc, away from the edges where discs wear first.
        void StartDisc()
        {
            if (!_fill) return;
            long room = Room, rest = Math.Max(0, _total - _written);
            if (rest == 0 || Recovery.WithRecovery(rest, MaxPart, _recovery) > room) return;     // not the last disc
            for (int p = MaxFillPercent; p > _recovery; p--)
                if (Recovery.WithRecovery(rest, MaxPart, p) + Slack <= room) { _pct = p; break; }
            long spare = room - Recovery.WithRecovery(rest, MaxPart, _pct) - Slack;
            Pad(Last.Iso, spare / 2, "start");
        }

        // Room kept free on the last disc for rounding and the files written at the end.
        const long Slack = 8L << 20;

        // Blank padding in pieces of at most 2 GB (an ISO file can't pass 4 GB).
        public static void Pad(DiscWriter w, long bytes, string where)
        {
            bytes = bytes / IsoWriter.Sector * IsoWriter.Sector;
            if (bytes < (1L << 20)) return;
            int n = 0;
            for (long left = bytes; left > 0; left -= MaxPart)
                w.AddPadding("padding_" + where + "_" + (++n).ToString("00") + ".bin", Math.Min(left, MaxPart));
        }

        public int PercentUsed { get { return _pct; } }

        // The next part's size: what's left on the disc, less room for its recovery data.
        long Usable
        {
            get
            {
                long room = Room;
                if (room <= 0) return 0;
                return _pct > 0 ? Recovery.PartFor(room, MaxPart, _pct) : Math.Min(room, MaxPart);
            }
        }
    }

    // The parts of every disc as one stream. Each part is checked against its SHA-256 as it goes by.
    // A part with recovery data (a .rec file next to it) is read a block at a time and every block is checked before it is
    // handed on, so nothing damaged reaches the game folder; the first bad block repairs the whole part into a temp file.
    public class DiscSetStream : OneWayStream
    {
        readonly Func<int, KeyValuePair<string, DiscInfo>> _getDisc;
        KeyValuePair<string, DiscInfo> _disc;
        int _number, _index, _total = 1;
        Stream _part;
        SHA256 _sha;
        RecoveryLayout _rec;
        string _partPath, _repaired;
        byte[] _block;
        int _blockNo, _blockLen, _blockAt;
        System.Threading.CancellationToken _cancel;

        public int Repaired;           // blocks rebuilt from recovery data so far
        public Action<string> Status;  // "Repairing Disc 1..." while a part is being repaired

        public DiscSetStream(Func<int, KeyValuePair<string, DiscInfo>> getDisc, System.Threading.CancellationToken cancel = default(System.Threading.CancellationToken))
        {
            _getDisc = getDisc;
            _cancel = cancel;
        }
        public override bool CanRead { get { return true; } }

        public override int Read(byte[] buffer, int offset, int count)
        {
            while (true)
            {
                if (_part == null)
                {
                    while (_number == 0 || _index >= _disc.Value.Files.Count)
                    {
                        if (_number >= _total) return 0;
                        _disc = _getDisc(++_number);
                        _total = _disc.Value.Total;
                        _index = 0;
                    }
                    string f = Path.Combine(_disc.Key, "Data", _disc.Value.Files[_index].Name);
                    _partPath = f;
                    _rec = null;
                    string recFile = Recovery.RecName(f);
                    if (File.Exists(recFile))
                        try { _rec = Recovery.Load(recFile); _block = _block ?? new byte[RecoveryLayout.Block]; _blockNo = 0; _blockLen = _blockAt = 0; }
                        catch (Exception) { _rec = null; }      // damaged recovery data: read the part the plain way
                    try { _part = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan); }
                    catch (IOException ex)
                    {
                        if (_rec == null) throw Bad(ex.Message);
                        _part = RepairPart();
                    }
                    _sha = SHA256.Create();
                }
                int n;
                if (_rec != null) n = ReadChecked(buffer, offset, count);
                else
                {
                    try { n = _part.Read(buffer, offset, count); }
                    catch (IOException ex) { throw Bad(ex.Message); }
                }
                if (n > 0) { _sha.TransformBlock(buffer, offset, n, null, 0); return n; }
                _sha.TransformFinalBlock(new byte[0], 0, 0);
                bool ok = Hashing.Hex(_sha.Hash) == _disc.Value.Files[_index].Sha256;
                ClosePart();
                if (!ok) throw Bad(_disc.Value.Files[_index].Name + " doesn't match its checksum.");
                _index++;
            }
        }

        Exception Bad(string why) { return new InvalidDataException("Disc " + _number + " is damaged or could not be read: " + why); }

        // From the current checked block, reading and checking the next one when it runs out.
        int ReadChecked(byte[] buffer, int offset, int count)
        {
            if (_blockAt == _blockLen)
            {
                if ((long)_blockNo * RecoveryLayout.Block >= _rec.Size) return 0;
                if (!NextBlock())
                {
                    // bad block: repair the whole part once, then carry on from the repaired copy
                    if (_repaired != null) throw Bad(_disc.Value.Files[_index].Name + " couldn't be repaired.");
                    _part.Dispose();
                    _part = RepairPart();
                    if (!NextBlock()) throw Bad(_disc.Value.Files[_index].Name + " couldn't be repaired.");
                }
            }
            int n = Math.Min(count, _blockLen - _blockAt);
            Buffer.BlockCopy(_block, _blockAt, buffer, offset, n);
            _blockAt += n;
            return n;
        }

        bool NextBlock()
        {
            long at = (long)_blockNo * RecoveryLayout.Block;
            int want = (int)Math.Min(RecoveryLayout.Block, _rec.Size - at), got = 0;
            try
            {
                _part.Position = at;
                while (got < want) { int n = _part.Read(_block, got, want - got); if (n <= 0) break; got += n; }
            }
            catch (IOException) { return false; }
            if (got < want) return false;
            Array.Clear(_block, got, _block.Length - got);
            if (!RecoveryLayout.Md5(_block).SequenceEqual(_rec.DataHash[_blockNo])) return false;
            _blockLen = want;
            _blockAt = 0;
            _blockNo++;
            return true;
        }

        Stream RepairPart()
        {
            if (Status != null) Status("Disc " + _number + " has damaged spots. Repairing them from its recovery data...");
            _repaired = Path.Combine(Path.GetTempPath(), "ShelfPress_repair_" + Guid.NewGuid().ToString("N") + ".part");
            int fixedBlocks;
            try { fixedBlocks = Recovery.Repair(_partPath, Recovery.RecName(_partPath), _repaired, _cancel); }
            catch (InvalidDataException ex) { throw Bad(ex.Message); }
            Repaired += fixedBlocks;
            return new FileStream(_repaired, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.DeleteOnClose);
        }

        void ClosePart()
        {
            if (_part != null) _part.Dispose();
            if (_sha != null) _sha.Dispose();
            _part = null;
            _sha = null;
            _rec = null;
            if (_repaired != null) { try { File.Delete(_repaired); } catch (Exception) { } _repaired = null; }
        }

        protected override void Dispose(bool disposing) { ClosePart(); base.Dispose(disposing); }
    }

    // The installed game folder, written as one tar.
    public class GameFolder
    {
        readonly Game _game;
        readonly List<FileInfo> _files = new List<FileInfo>();
        readonly List<string> _dirs = new List<string>();
        readonly string _root;
        public long Size { get { return _files.Sum(f => f.Length); } }

        // The tar is never bigger than this: data rounded up, plus room for headers and long names.
        public long TarSizeLimit
        {
            get { return _files.Sum(f => (f.Length + 511) / 512 * 512) + (_files.Count + _dirs.Count + 1) * 3072L + 1024 + (Size / 2000000000 + 1) * IsoWriter.Sector; }
        }

        public GameFolder(Game g, CancellationToken cancel)
        {
            _game = g;
            _root = Path.GetFullPath(g.Folder).TrimEnd('\\', '/');
            Walk(new DirectoryInfo(_root), "", cancel);
            if (_files.Count == 0) throw new IOException("The game folder is empty.");
        }

        void Walk(DirectoryInfo dir, string rel, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            _files.AddRange(dir.GetFiles());
            foreach (DirectoryInfo d in dir.GetDirectories())
            {
                string r = rel + "/" + d.Name;
                _dirs.Add(r);
                Walk(d, r, cancel);
            }
        }

        public void WriteTo(Stream s, Action<int> bytes, CancellationToken cancel)
        {
            Tar.WriteEntry(s, _game.InstallDir, true, 0, DateTime.UtcNow);
            foreach (string d in _dirs) Tar.WriteEntry(s, _game.InstallDir + d, true, 0, DateTime.UtcNow);
            var buf = new byte[1 << 20];
            foreach (FileInfo f in _files)
                using (var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                {
                    long left = f.Length;
                    if (fs.Length != left) throw new IOException(f.Name + " changed while it was being read.");
                    Tar.WriteEntry(s, _game.InstallDir + f.FullName.Substring(_root.Length).Replace('\\', '/'), false, left, f.LastWriteTimeUtc);
                    while (left > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                        if (n <= 0) throw new IOException(f.Name + " changed while it was being read.");
                        s.Write(buf, 0, n);
                        bytes(n);
                        left -= n;
                    }
                    Tar.Pad(s, f.Length);
                }
            Tar.WriteEnd(s);
        }
    }

    // Puts a game from the discs into a Steam library, or into a folder for Epic games.
    public class GameInstaller : IDisposable
    {
        readonly DiscInfo _info;
        readonly bool _epic, _gog, _ea, _ubi;
        readonly byte[] _record;
        readonly string _tmp, _gameDir, _manifestTarget;

        // Set when the files are in place but Epic's list couldn't be updated, so the user has to press Install there.
        public string Note { get; private set; }

        // place: steamapps for Steam, the folder that holds the games for Epic. dataDir: where the store's record is.
        public GameInstaller(DiscInfo info, string dataDir, string place)
        {
            _info = info;
            _epic = Stores.IsEpic(info.AppId);
            _gog = Stores.IsGog(info.AppId);
            _ea = Stores.IsEa(info.AppId);
            _ubi = Stores.IsUbisoft(info.AppId);
            _record = File.ReadAllBytes(Path.Combine(dataDir, Stores.RecordName(info.AppId)));
            _tmp = Path.Combine(place, "ShelfPress_install_" + info.AppId);
            _gameDir = _epic || _gog || _ea || _ubi ? Path.Combine(place, info.InstallDir) : Path.Combine(place, "common", info.InstallDir);
            _manifestTarget = Path.Combine(place, Stores.RecordName(info.AppId));
        }

        void Check()
        {
            if (_epic)
            {
                Epic.CheckRecord(_record, _info.AppId);
                if (Epic.IsInstalled(_info.AppId)) throw new IOException("Epic already lists this game as installed.");
            }
            else if (_ubi)
            {
                Ubisoft.CheckRecord(_record, _info.AppId);
                if (Ubisoft.IsInstalled(_info.AppId)) throw new IOException("Ubisoft Connect already has this game installed in " + Ubisoft.InstalledDir(_info.AppId));
            }
            else if (_ea)
            {
                Ea.CheckRecord(_record, _info.AppId);
                if (Ea.IsInstalled(_info.AppId)) throw new IOException("This game is already installed in " + Ea.InstalledDir(_info.AppId));
            }
            else if (_gog)
            {
                Gog.CheckRecord(_record, _info.AppId);
                if (Gog.IsInstalled(_info.AppId)) throw new IOException("This game is already installed in " + Gog.InstalledDir(_info.AppId));
            }
            else
            {
                if (File.Exists(_manifestTarget)) throw new IOException("Steam already lists this game in that library. Uninstall it in Steam first.");
                Game g = Steam.ReadManifest(_record);
                if (g.AppId != _info.AppId || g.InstallDir != _info.InstallDir) throw new InvalidDataException("The Steam manifest on the disc is damaged.");
            }
            if (Directory.Exists(_gameDir))
                throw new IOException("There is already a folder for this game:\n" + _gameDir + "\n\nMove or delete it, then try again.");
        }

        // Copies to a holding folder in the same library. The store sees nothing until Commit.
        public void Copy(Func<int, KeyValuePair<string, DiscInfo>> getDisc, Action<int> percent, CancellationToken cancel)
        {
            Check();
            DiscBuilder.TryDelete(_tmp);
            Directory.CreateDirectory(_tmp);
            long done = 0;
            Action<int> count = Hashing.Percent(_info.Size, percent);
            using (var s = new DiscSetStream(getDisc, cancel) { Status = Status })
            {
                Tar.Read(s,
                    item =>
                    {
                        string path = SafePath(item.Path);
                        if (item.Dir) { Directory.CreateDirectory(path); return null; }
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
                    },
                    item => { if (!item.Dir) File.SetLastWriteTimeUtc(SafePath(item.Path), item.Time); },
                    n => { done += n; count(n); }, cancel);
                Repaired = s.Repaired;
            }
            if (done != _info.Size) throw new InvalidDataException("The copied game is not the right size.");
        }

        string SafePath(string p)
        {
            string[] bits = p.Split('/');
            if (bits[0] != _info.InstallDir || !bits.All(Steam.IsPlainName)) throw new InvalidDataException("The disc has a file with an invalid path.");
            return Path.Combine(_tmp, Path.Combine(bits));
        }

        // The store has to be closed for this: both only read their records when they start.
        public void Commit()
        {
            Check();
            Directory.CreateDirectory(Path.GetDirectoryName(_gameDir));
            MoveIn(Path.Combine(_tmp, _info.InstallDir), _gameDir);
            if (_ea) return;           // the EA app finishes it: Setup tells the person how
            if (_ubi)
            {
                try { Note = Ubisoft.Register(_record, _info.AppId, _gameDir); }
                catch (Exception ex) { Note = _info.Name + " is copied to " + _gameDir + ", but Ubisoft Connect couldn't be told about it: " + ex.Message; }
                return;
            }
            if (_gog)
            {
                try { Note = Gog.Register(_record, _info.AppId, _gameDir); }
                catch (Exception ex) { Note = _info.Name + " is copied to " + _gameDir + ", but it couldn't be set up: " + ex.Message; }
                return;
            }
            if (_epic)
            {
                try { Epic.Register(_record, _info.AppId, _gameDir); }
                catch (Exception ex)
                {
                    // the files are good, and Epic finds them itself
                    Note = _info.Name + " is copied, but Epic's list couldn't be updated (" + ex.Message + ")\n\nIn the Epic launcher, press Install on the game and choose this folder:\n" +
                           Path.GetDirectoryName(_gameDir) + "\nIt finds the files and doesn't download them again.";
                }
                return;
            }
            try { File.WriteAllBytes(_manifestTarget, _record); }
            catch (Exception) { Directory.Move(_gameDir, Path.Combine(_tmp, _info.InstallDir)); throw; }
        }

        public string GameDir { get { return _gameDir; } }

        // Renames the copied folder into place. Right after a big copy, a virus scanner is often still reading the new exe
        // files, and while it has one open Windows refuses to rename the folder. So this waits and tries again for up to
        // half a minute, and if the folder still can't be renamed it moves what's inside it one piece at a time, which
        // only needs each piece to be free for a moment.
        static void MoveIn(string from, string to)
        {
            for (int i = 0; ; i++)
            {
                try { Directory.Move(from, to); return; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (Directory.Exists(to) && !Directory.Exists(from)) return;
                    if (i >= 15) break;
                    System.Threading.Thread.Sleep(2000);
                }
            }
            MoveContents(from, to);
            try { Directory.Delete(from, true); } catch (Exception) { }
        }

        static void MoveContents(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from))
                Retry(() => File.Move(f, Path.Combine(to, Path.GetFileName(f))));
            foreach (string d in Directory.GetDirectories(from))
            {
                string target = Path.Combine(to, Path.GetFileName(d));
                bool moved = false;
                try { if (!Directory.Exists(target)) { Directory.Move(d, target); moved = true; } }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                if (!moved)
                {
                    MoveContents(d, target);
                    try { Directory.Delete(d, true); } catch (Exception) { }
                }
            }
        }

        static void Retry(Action a)
        {
            for (int i = 0; ; i++)
            {
                try { a(); return; }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && i < 15) { System.Threading.Thread.Sleep(2000); }
            }
        }
        public int Repaired;               // 1 MB blocks rebuilt from the discs' recovery data
        public Action<string> Status;      // set to hear when a disc is being repaired

        public void Dispose() { DiscBuilder.TryDelete(_tmp); }
    }
}
