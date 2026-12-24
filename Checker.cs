using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ShelfPress
{
    public class CheckResult
    {
        public string Name;
        public long Bytes;
        public int Files;
        public bool ReadOnlyTest;                              // no checksums on this disc, so only a read test
        public List<string> Problems = new List<string>();
    }

    // Reads a finished disc or USB copy from start to end and compares it with the checksums on it.
    public static class Checker
    {
        // Sets on a drive: in its root, or one folder down like on a USB stick.
        public static List<string> FindSets(string root)
        {
            var list = new List<string>();
            try
            {
                if (IsSet(root)) list.Add(root);
                foreach (string d in Directory.GetDirectories(root)) if (IsSet(d)) list.Add(d);
            }
            catch (Exception) { }
            return list;
        }

        public static bool IsSet(string dir)
        {
            return File.Exists(Path.Combine(dir, "Data", "disc.json")) || File.Exists(Path.Combine(dir, "sku.sis"));
        }

        public static string Title(string dir)
        {
            try
            {
                DiscInfo d = DiscInfo.Load(dir);
                if (d != null) return d.Name + (d.Total > 1 ? " - Disc " + d.Number + " of " + d.Total : "");
                return Backup.Read(dir).Name + " (Steam backup)";
            }
            catch (Exception) { return "Can't be read"; }
        }

        // For a damaged data part with recovery data next to it: can Setup repair it?
        static string RecoveryNote(string part, CancellationToken cancel)
        {
            string rec = Recovery.RecName(part);
            if (!File.Exists(rec)) return "";
            try
            {
                RecoveryReport rep = Recovery.Scan(part, rec, null, cancel);
                if (rep.BadBlocks == 0) return "";
                return rep.Repairable
                    ? ", but its recovery data can repair it (" + rep.BadBlocks + " MB damaged). Setup repairs it by itself while installing."
                    : ", too badly to repair (" + rep.BadBlocks + " MB damaged, more than its recovery data can rebuild).";
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { return ", and its recovery data can't be read either."; }
        }

        public static CheckResult Run(string dir, Action<int> percent, CancellationToken cancel)
        {
            var r = new CheckResult { Name = Title(dir) };
            DiscInfo info = DiscInfo.Load(dir);
            List<DiscFile> files;
            if (info != null)
            {
                files = info.Format == 2 ? info.Files.ToList()
                      : (info.Format == 3 ? info.Files : info.Games.SelectMany(g => g.Parts).Where(p => p.Disc == info.Number))
                        .Select(p => new DiscFile { Name = "Data/" + p.Name, Size = p.Size, Sha256 = p.Sha256 }).ToList();
                if (info.Extras != null) files.AddRange(info.Extras);
            }
            else
            {
                // a disc made by hand from a Steam backup: no checksums, but unreadable or missing files still show up
                r.ReadOnlyTest = true;
                Backup b = Backup.Read(dir);
                if (b.Problem != null) r.Problems.Add(b.Problem);
                files = Directory.GetFiles(dir).Select(f => new DiscFile { Name = Path.GetFileName(f), Size = new FileInfo(f).Length }).ToList();
            }

            Action<int> count = Hashing.Percent(files.Sum(f => f.Size), percent);
            foreach (DiscFile f in files)
            {
                string path = Path.Combine(dir, f.Name.Replace('/', Path.DirectorySeparatorChar));
                r.Files++;
                try
                {
                    if (!File.Exists(path)) { r.Problems.Add(f.Name + ": missing"); continue; }
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                    {
                        if (fs.Length != f.Size) { r.Problems.Add(f.Name + ": wrong size"); continue; }
                        string sha = Hashing.Copy(fs, f.Size, (b, n) => r.Bytes += n, count, cancel);
                        if (f.Sha256 != null && sha != f.Sha256) r.Problems.Add(f.Name + ": damaged" + RecoveryNote(path, cancel));
                    }
                }
                catch (IOException ex) { r.Problems.Add(f.Name + ": can't be read (" + ex.Message + ")" + RecoveryNote(path, cancel)); }
                catch (UnauthorizedAccessException ex) { r.Problems.Add(f.Name + ": can't be read (" + ex.Message + ")"); }
            }
            return r;
        }
    }
}
