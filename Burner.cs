using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;

namespace ShelfPress
{
    public class BurnDrive
    {
        public string Id, Root, Name;
        public override string ToString() { return (Root == "" ? "" : Root.TrimEnd('\\') + "  ") + Name; }
    }

    public class DiscState
    {
        public bool Present, Supported, Blank;
        public long Free;
        public string Kind = "";
    }

    // One ISO of a set, in disc order.
    public class BurnDisc
    {
        public string Iso;
        public int Number = 1, Total = 1;
        public long Size;
        public string Status = "Waiting";
    }

    // What the burn window needs from a burner. Windows' own one is below; the tests use a pretend one.
    public interface IBurner
    {
        bool Available { get; }
        List<BurnDrive> Drives();
        DiscState Disc(BurnDrive d);
        void Burn(BurnDrive d, string iso, Action<string, int> progress, CancellationToken cancel);
        void Eject(BurnDrive d);
        bool CloseTray(BurnDrive d);      // false when the drive can't pull its tray in by itself
    }

    public static class BurnSet
    {
        // The ISO that was picked and the other discs of the same set next to it.
        public static List<BurnDisc> Find(string iso, out string name)
        {
            name = Path.GetFileNameWithoutExtension(iso);
            DiscInfo first = Info(iso);
            if (first == null) return new List<BurnDisc> { new BurnDisc { Iso = iso, Size = new FileInfo(iso).Length } };
            name = first.Name;
            var list = new List<BurnDisc>();
            foreach (string f in Directory.GetFiles(Path.GetDirectoryName(iso), "*.iso"))
            {
                DiscInfo d = string.Equals(f, iso, StringComparison.OrdinalIgnoreCase) ? first : Info(f);
                if (d == null || d.SetId != first.SetId || list.Any(x => x.Number == d.Number)) continue;
                list.Add(new BurnDisc { Iso = f, Number = d.Number, Total = d.Total, Size = new FileInfo(f).Length });
            }
            return list.OrderBy(x => x.Number).ToList();
        }

        static DiscInfo Info(string iso)
        {
            try
            {
                Dictionary<string, byte[]> files = IsoReader.SmallFiles(iso, "Data");
                byte[] json;
                return files != null && files.TryGetValue("disc.json", out json) ? DiscInfo.Parse(Encoding.UTF8.GetString(json)) : null;
            }
            catch (Exception) { return null; }
        }

        public static string Missing(List<BurnDisc> list)
        {
            if (list.Count == 0) return "";
            int total = list[0].Total;
            var gone = Enumerable.Range(1, total).Where(n => list.All(d => d.Number != n)).ToList();
            return gone.Count == 0 ? "" : (gone.Count == 1 ? "Disc " : "Discs ") + Text.Discs(gone) + (gone.Count == 1 ? " isn't" : " aren't") + " in that folder.";
        }
    }

    // Burns with IMAPI2, the disc burning built into Windows, so nothing else has to be installed.
    public class WindowsBurner : IBurner
    {
        static object Create(string progId)
        {
            Type t = Type.GetTypeFromProgID(progId);
            if (t == null) throw new NotSupportedException("Windows' disc burning isn't available on this PC.");
            return Activator.CreateInstance(t);
        }

        static void Free(object o)
        {
            try { if (o != null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); } catch (Exception) { }
        }

        public bool Available
        {
            get
            {
                try { return Environment.OSVersion.Platform == PlatformID.Win32NT && Type.GetTypeFromProgID("IMAPI2.MsftDiscMaster2") != null; }
                catch (Exception) { return false; }
            }
        }

        static dynamic Recorder(string id)
        {
            dynamic r = Create("IMAPI2.MsftDiscRecorder2");
            r.InitializeDiscRecorder(id);
            return r;
        }

        public List<BurnDrive> Drives()
        {
            var list = new List<BurnDrive>();
            dynamic master = Create("IMAPI2.MsftDiscMaster2");
            try
            {
                if (!(bool)master.IsSupportedEnvironment) return list;
                var ids = new List<string>();
                foreach (object o in (IEnumerable)master) ids.Add((string)o);
                foreach (string id in ids)
                {
                    dynamic rec = null, fmt = null;
                    try
                    {
                        rec = Recorder(id);
                        fmt = Create("IMAPI2.MsftDiscFormat2Data");
                        if (!(bool)fmt.IsRecorderSupported(rec)) continue;      // reads discs but can't write them
                        object[] paths = rec.VolumePathNames as object[];
                        string root = paths != null && paths.Length > 0 ? (string)paths[0] : "";
                        list.Add(new BurnDrive { Id = id, Root = root, Name = (((string)rec.VendorId ?? "").Trim() + " " + ((string)rec.ProductId ?? "").Trim()).Trim() });
                    }
                    catch (Exception) { }
                    finally { Free(fmt); Free(rec); }
                }
            }
            finally { Free(master); }
            return list.OrderBy(d => d.Root).ToList();
        }

        static readonly Dictionary<int, string> Kinds = new Dictionary<int, string>
        {
            { 1, "CD-ROM" }, { 2, "CD-R" }, { 3, "CD-RW" }, { 4, "DVD-ROM" }, { 5, "DVD-RAM" }, { 6, "DVD+R" }, { 7, "DVD+RW" },
            { 8, "DVD+R DL" }, { 9, "DVD-R" }, { 10, "DVD-RW" }, { 11, "DVD-R DL" }, { 13, "DVD+RW DL" }, { 17, "BD-ROM" }, { 18, "BD-R" }, { 19, "BD-RE" }
        };

        public DiscState Disc(BurnDrive d)
        {
            var s = new DiscState();
            dynamic rec = null, fmt = null;
            try
            {
                rec = Recorder(d.Id);
                fmt = Create("IMAPI2.MsftDiscFormat2Data");
                fmt.Recorder = rec;
                int type;
                try { type = (int)fmt.CurrentPhysicalMediaType; }
                catch (COMException) { return s; }      // no disc, or the drive is still reading it
                s.Present = type != 0;
                string kind;
                s.Kind = Kinds.TryGetValue(type, out kind) ? kind : "unknown disc";
                s.Supported = (bool)fmt.IsCurrentMediaSupported(rec);
                if (!s.Supported) return s;
                s.Blank = (bool)fmt.MediaHeuristicallyBlank;
                s.Free = (long)(int)fmt.FreeSectorsOnMedia * 2048;
                return s;
            }
            catch (COMException) { return s; }
            finally { Free(fmt); Free(rec); }
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateStreamOnFileEx(string file, uint mode, uint attributes, bool create, IStream template, out IStream stream);

        public void Burn(BurnDrive d, string iso, Action<string, int> progress, CancellationToken cancel)
        {
            dynamic rec = null, fmt = null;
            IStream stream = null;
            IConnectionPoint point = null;
            int cookie = 0;
            try
            {
                rec = Recorder(d.Id);
                fmt = Create("IMAPI2.MsftDiscFormat2Data");
                fmt.Recorder = rec;
                fmt.ClientName = "ShelfPress";
                fmt.ForceMediaToBeClosed = true;      // finished discs read everywhere
                SHCreateStreamOnFileEx(iso, 0x20 /* read, others may read too */, 0x80, false, null, out stream);
                var sink = new BurnEvents(progress, cancel);
                Guid g = typeof(DDiscFormat2DataEvents).GUID;
                ((IConnectionPointContainer)fmt).FindConnectionPoint(ref g, out point);
                point.Advise(sink, out cookie);
                try { fmt.Write(stream); }
                catch (COMException) when (cancel.IsCancellationRequested) { throw new OperationCanceledException(cancel); }
            }
            finally
            {
                if (point != null && cookie != 0) try { point.Unadvise(cookie); } catch (Exception) { }
                Free(point); Free(stream); Free(fmt); Free(rec);
            }
            cancel.ThrowIfCancellationRequested();
        }

        public void Eject(BurnDrive d)
        {
            dynamic rec = null;
            try { rec = Recorder(d.Id); rec.EjectMedia(); return; }
            catch (Exception) { }
            finally { Free(rec); }
            Tray(d, IoctlEject);      // the drive's own command, when IMAPI won't
        }

        // Some drives say they can't pull the tray in, or refuse IMAPI's command, but do it when asked directly.
        public bool CloseTray(BurnDrive d)
        {
            dynamic rec = null;
            try { rec = Recorder(d.Id); rec.CloseTray(); return true; }
            catch (Exception) { }
            finally { Free(rec); }
            return Tray(d, IoctlLoad);
        }

        const uint IoctlEject = 0x2D4808, IoctlLoad = 0x2D480C;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, IntPtr inBuf, uint inSize, IntPtr outBuf, uint outSize, out uint returned, IntPtr overlapped);

        static bool Tray(BurnDrive d, uint code)
        {
            if (d.Root.Length < 2 || d.Root[1] != ':') return false;
            try
            {
                using (var h = CreateFile(@"\\.\" + d.Root.Substring(0, 2), 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    uint n;
                    return !h.IsInvalid && DeviceIoControl(h, code, IntPtr.Zero, 0, IntPtr.Zero, 0, out n, IntPtr.Zero);
                }
            }
            catch (Exception) { return false; }
        }
    }

    [ComImport, Guid("2735413C-7F64-5B0F-8F00-5D77AFBE261E"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface DDiscFormat2DataEvents
    {
        [DispId(0x200)]
        void Update([In, MarshalAs(UnmanagedType.IDispatch)] object sender, [In, MarshalAs(UnmanagedType.IDispatch)] object progress);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public class BurnEvents : DDiscFormat2DataEvents
    {
        readonly Action<string, int> _progress;
        readonly CancellationToken _cancel;
        public BurnEvents(Action<string, int> progress, CancellationToken cancel) { _progress = progress; _cancel = cancel; }

        public void Update(object sender, object progress)
        {
            try
            {
                if (_cancel.IsCancellationRequested) { ((dynamic)sender).CancelWrite(); return; }
                dynamic e = progress;
                int action = (int)e.CurrentAction;
                if (action == 4)
                {
                    long start = (int)e.StartLba, count = (int)e.SectorCount, last = (int)e.LastWrittenLba;
                    _progress("Burning", count <= 0 ? 0 : (int)Math.Min(100, Math.Max(0, (last - start) * 100 / count)));
                }
                else _progress(action == 5 ? "Finishing the disc" : action == 6 ? "Burned" : "Getting the drive ready", action >= 5 ? 100 : 0);
            }
            catch (Exception) { }
        }
    }
}

namespace ShelfPress
{
    // Burns with ArchivSector-OD's own writer (its burning engine is in the Burning folder, MIT, by ArchivSect1986), the
    // same way ArchivSector-OD decides: when its writer handles the kind of blank disc in the drive, it writes the disc
    // itself and can use all of it (a BD-R without Windows' 768 MB spare area, like ImgBurn). Other discs, and drives that
    // have no letter, are burned with Windows' own burning, as before. Finding drives, ejecting and closing the tray stay
    // with Windows' burning either way.
    public class OwnBurner : IBurner
    {
        readonly WindowsBurner _win = new WindowsBurner();

        public bool Available { get { return _win.Available; } }
        public List<BurnDrive> Drives() { return _win.Drives(); }
        public void Eject(BurnDrive d) { _win.Eject(d); }
        public bool CloseTray(BurnDrive d) { return _win.CloseTray(d); }

        static string Letter(BurnDrive d) { return string.IsNullOrEmpty(d.Root) ? null : d.Root.TrimEnd('\\', ':'); }

        // The blank disc, when the own writer can write it.
        static ArchivSector_OD.Burning.BurnEngine.BlankInfo Writable(BurnDrive d)
        {
            string l = Letter(d);
            if (l == null) return null;
            var b = ArchivSector_OD.Burning.BurnEngine.QueryBlank(l);
            return b != null && ArchivSector_OD.Burning.BurnEngine.DirectWriteSupports(b.MediaType) ? b : null;
        }

        public DiscState Disc(BurnDrive d)
        {
            DiscState s = _win.Disc(d);
            if (!s.Present || !s.Blank) return s;
            var b = Writable(d);
            if (b != null)
            {
                s.Kind = b.MediaType;
                s.Free = ArchivSector_OD.Burning.BurnEngine.FullDiscBytes(b.MediaType, Math.Max(b.TotalBytes, b.FreeBytes));
            }
            return s;
        }

        public void Burn(BurnDrive d, string iso, Action<string, int> progress, CancellationToken cancel)
        {
            var b = Writable(d);
            if (b == null) { _win.Burn(d, iso, progress, cancel); return; }
            // ShelfPress checks the disc itself after burning (tray out and in, then every file), so no verify here
            var r = ArchivSector_OD.Burning.BurnEngine.BurnDirectAsync(Letter(d), iso, false, new EngineProgress(progress), cancel).GetAwaiter().GetResult();
            if (r.Cancelled) throw new OperationCanceledException();
            if (!r.Burned) throw new IOException(string.IsNullOrEmpty(r.Message) ? "The burn failed." : r.Message);
        }

        // The engine's progress, as the burn window's "what" and percent.
        class EngineProgress : IProgress<ArchivSector_OD.Burning.BurnEngine.Progress>
        {
            readonly Action<string, int> _to;
            public EngineProgress(Action<string, int> to) { _to = to; }
            public void Report(ArchivSector_OD.Burning.BurnEngine.Progress p)
            {
                int pct = p.Percent < 0 ? 0 : (int)Math.Min(100, p.Percent);
                string what = p.Phase == "Writing" ? "Burning" : p.Phase == "Finalizing" ? "Finishing the disc" : p.Phase == "Preparing" ? "Getting the drive ready" : p.Phase;
                _to(what, what == "Burning" ? pct : (p.Phase == "Finalizing" ? 100 : 0));
            }
        }
    }
}
