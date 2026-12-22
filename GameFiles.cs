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
        int _count;
        long _left;
        SHA256 _sha;

        public DiscSpanner(Func<int, OpenDisc> newDisc, long limit, string name)
        {
            _newDisc = newDisc;
            _limit = limit;
            _name = name;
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
                _left -= n;
                off += n;
                count -= n;
            }
        }

        void NextPart()
        {
            EndPart();
            if (Room <= 0) Discs.Add(_newDisc(Discs.Count + 1));
            if (Room <= 0) throw new IOException("The disc type is too small.");
            _left = Math.Min(Room, MaxPart);
            string name = _name + "." + (++_count).ToString("000");
            Last.Entries.Add(Last.Iso.Begin("Data/" + name));
            Last.Info.Files.Add(new DiscFile { Name = name });
            _sha = SHA256.Create();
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
        }
    }

    // The parts of every disc as one stream. Each part is checked against its SHA-256 as it goes by.
    public class DiscSetStream : OneWayStream
    {
        readonly Func<int, KeyValuePair<string, DiscInfo>> _getDisc;
        KeyValuePair<string, DiscInfo> _disc;
        int _number, _index, _total = 1;
        FileStream _part;
        SHA256 _sha;

        public DiscSetStream(Func<int, KeyValuePair<string, DiscInfo>> getDisc) { _getDisc = getDisc; }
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
                    try { _part = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan); }
                    catch (IOException ex) { throw Bad(ex.Message); }
                    _sha = SHA256.Create();
                }
                int n;
                try { n = _part.Read(buffer, offset, count); }
                catch (IOException ex) { throw Bad(ex.Message); }
                if (n > 0) { _sha.TransformBlock(buffer, offset, n, null, 0); return n; }
                _sha.TransformFinalBlock(new byte[0], 0, 0);
                bool ok = Hashing.Hex(_sha.Hash) == _disc.Value.Files[_index].Sha256;
                ClosePart();
                if (!ok) throw Bad(_disc.Value.Files[_index].Name + " doesn't match its checksum.");
                _index++;
            }
        }

        Exception Bad(string why) { return new InvalidDataException("Disc " + _number + " is damaged or could not be read: " + why); }

        void ClosePart()
        {
            if (_part != null) _part.Dispose();
            if (_sha != null) _sha.Dispose();
            _part = null;
            _sha = null;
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
        readonly bool _epic, _gog;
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
            _record = File.ReadAllBytes(Path.Combine(dataDir, Stores.RecordName(info.AppId)));
            _tmp = Path.Combine(place, "ShelfPress_install_" + info.AppId);
            _gameDir = _epic || _gog ? Path.Combine(place, info.InstallDir) : Path.Combine(place, "common", info.InstallDir);
            _manifestTarget = Path.Combine(place, Stores.RecordName(info.AppId));
        }

        void Check()
        {
            if (_epic)
            {
                Epic.CheckRecord(_record, _info.AppId);
                if (Epic.IsInstalled(_info.AppId)) throw new IOException("Epic already lists this game as installed.");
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
            using (var s = new DiscSetStream(getDisc))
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
            Directory.Move(Path.Combine(_tmp, _info.InstallDir), _gameDir);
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

        public void Dispose() { DiscBuilder.TryDelete(_tmp); }
    }
}
