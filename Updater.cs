using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace ShelfPress
{
    // "Check for updates", the same way ArchivSector-OD does it: asks GitHub for the latest published release, compares its
    // tag (such as "v1.3") with this build's version, and finds the release's .zip and its SHA-256. It runs a few seconds after
    // ShelfPress starts (the About window can turn that off) and from the Check for updates button.
    //
    // "Update now" downloads the zip, checks it against GitHub's SHA-256 and that it holds ShelfPress.exe, unpacks it, then
    // hands over to a small script that waits for ShelfPress to close, backs up the program folder, copies the new files in
    // (putting the backup back if that fails) and starts ShelfPress again. Only files that come with ShelfPress are replaced.
    // Settings, the catalog and downloaded art live in %AppData%\ShelfPress and aren't touched.
    public static class Updater
    {
        public const string GitHubRepo = "ArchivSect1986/ShelfPress";

        public enum Status { UpToDate, UpdateAvailable, NoReleases, Failed }

        public class Result
        {
            public Status Status;
            public string Latest = "", ReleaseUrl = "", Message = "", DownloadUrl = "", AssetName = "", Sha256 = "";
            public long AssetSize;
        }

        public static Version Current
        {
            get { Version v = Assembly.GetExecutingAssembly().GetName().Version; return Normalize(v); }
        }

        public static string CurrentText { get { return Display(Current); } }

        static HttpWebRequest Request(string url, int timeout)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "ShelfPress-UpdateCheck";
            req.Accept = "application/vnd.github+json";
            req.Timeout = timeout;
            req.ReadWriteTimeout = timeout;
            return req;
        }

        public static Result Check()
        {
            try
            {
                string json;
                try
                {
                    using (var resp = (HttpWebResponse)Request("https://api.github.com/repos/" + GitHubRepo + "/releases/latest", 15000).GetResponse())
                    using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) json = r.ReadToEnd();
                }
                catch (WebException ex)
                {
                    var r = ex.Response as HttpWebResponse;
                    if (r != null && r.StatusCode == HttpStatusCode.NotFound)
                        return new Result { Status = Status.NoReleases, Message = "No releases found on GitHub yet." };
                    throw;
                }
                var root = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as Dictionary<string, object>;
                string tag = Str(root, "tag_name"), url = Str(root, "html_url");
                if (url == "") url = "https://github.com/" + GitHubRepo + "/releases";
                Version latest = ParseTag(tag);
                if (latest == null) return new Result { Status = Status.Failed, Message = "Couldn't read a version number from the latest release (\"" + tag + "\")." };
                if (latest > Current)
                {
                    var res = new Result
                    {
                        Status = Status.UpdateAvailable, Latest = Display(latest), ReleaseUrl = url,
                        Message = "ShelfPress " + Display(latest) + " is available (you have " + CurrentText + ")."
                    };
                    ReadZip(root, res);
                    return res;
                }
                return new Result { Status = Status.UpToDate, Latest = Display(latest), ReleaseUrl = url, Message = "You have the latest version (" + CurrentText + ")." };
            }
            catch (Exception ex) { return new Result { Status = Status.Failed, Message = "Couldn't check for updates: " + ex.Message }; }
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object o;
            return d != null && d.TryGetValue(k, out o) && o != null ? Convert.ToString(o) : "";
        }

        // The first .zip on the release. GitHub gives each upload a "digest" of "sha256:<hex>".
        static void ReadZip(Dictionary<string, object> release, Result res)
        {
            object list;
            if (!release.TryGetValue("assets", out list) || !(list is object[])) return;
            foreach (Dictionary<string, object> a in ((object[])list).OfType<Dictionary<string, object>>())
            {
                string name = Str(a, "name");
                if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.IndexOf("GitHub", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("source", StringComparison.OrdinalIgnoreCase) >= 0) continue;      // the program, not a source code zip
                res.AssetName = name;
                res.DownloadUrl = Str(a, "browser_download_url");
                long size;
                res.AssetSize = long.TryParse(Str(a, "size"), out size) ? size : 0;
                string digest = Str(a, "digest");
                if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) res.Sha256 = digest.Substring(7).Trim().ToLowerInvariant();
                return;
            }
        }

        // "v1.3", "1.3.1" or "v1.4-beta": the numbers count, anything around them doesn't.
        static Version ParseTag(string tag)
        {
            Match m = Regex.Match(tag ?? "", @"(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?");
            if (!m.Success) return null;
            Func<int, int> part = i => { int n; return m.Groups[i].Success && int.TryParse(m.Groups[i].Value, out n) ? n : 0; };
            return new Version(part(1), part(2), part(3), part(4));
        }

        // Missing parts count as 0, so "1.2" isn't older than "1.2.0.0".
        static Version Normalize(Version v) { return new Version(Math.Max(v.Major, 0), Math.Max(v.Minor, 0), Math.Max(v.Build, 0), Math.Max(v.Revision, 0)); }

        static string Display(Version v) { return v.Revision > 0 ? v.ToString(4) : v.Build > 0 ? v.ToString(3) : v.ToString(2); }

        // ------------------------------------------------------------------ installing

        static string AppFolder { get { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/'); } }
        static string ExeName { get { return Path.GetFileName(Application.ExecutablePath); } }

        // Asks first, then updates. busy: ShelfPress is making, burning or checking something right now.
        public static async Task OfferAndRun(Result res, Form owner, Func<bool> busy)
        {
            if (MessageBox.Show(owner, res.Message + "\n\nUpdate now? ShelfPress closes, installs the new version and opens again by itself. " +
                "Your settings, catalog and downloaded art are kept.\n\n(The About window can turn off this check.)",
                "Update available", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
            await Run(res, owner, busy);
        }

        public static async Task Run(Result res, Form owner, Func<bool> busy)
        {
            if (busy())
            {
                MessageBox.Show(owner, "ShelfPress is still working on something. Update when it's finished, with Check for updates.", "Update later", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (OtherCopiesRunning())
            {
                MessageBox.Show(owner, "Another ShelfPress window is open. Close it, then use Check for updates.", "Update later", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string reason;
            if (string.IsNullOrWhiteSpace(res.DownloadUrl)) { OfferPage(owner, res, "Can't update by itself: this release has no .zip download."); return; }
            if (!CanWrite(out reason)) { OfferPage(owner, res, "Can't update by itself: " + reason); return; }

            var progress = new UpdateWindow(res.Latest);
            progress.Show(owner);
            string work = Path.Combine(Path.GetTempPath(), "ShelfPress-update", res.Latest);
            try
            {
                await Task.Run(() =>
                {
                    if (Directory.Exists(work)) Directory.Delete(work, true);
                    Directory.CreateDirectory(work);
                    string zip = Path.Combine(work, "update.zip");
                    Download(res, zip, progress);

                    progress.Set("Checking the download...", -1);
                    if (res.Sha256 != "" && !Sha256Of(zip).Equals(res.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The download didn't match GitHub's checksum (it may be damaged). Nothing was changed.");

                    progress.Set("Unpacking...", -1);
                    string files = Path.Combine(work, "files");
                    ZipFile.ExtractToDirectory(zip, files);
                    string fresh = FindAppFolder(files);
                    if (fresh == null) throw new InvalidDataException("The download doesn't contain " + ExeName + ". Nothing was changed.");

                    progress.Set("Restarting to finish the update...", -1);
                    string script = Path.Combine(work, "apply-update.cmd");
                    File.WriteAllText(script, Script(fresh, AppFolder, Path.Combine(work, "backup"), Path.Combine(AppFolder, ExeName), Path.Combine(work, "update-log.txt")), new UTF8Encoding(false));
                    using (Process.Start(new ProcessStartInfo("cmd.exe", "/c \"\"" + script + "\"\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work })) { }
                });
                await Task.Delay(300);
                Application.Exit();
            }
            catch (Exception ex)
            {
                progress.Close();
                try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch (Exception) { }
                OfferPage(owner, res, "The update didn't finish: " + ex.Message);
            }
        }

        static bool OtherCopiesRunning()
        {
            try
            {
                using (Process me = Process.GetCurrentProcess())
                    foreach (Process p in Process.GetProcessesByName(me.ProcessName))
                        using (p)
                        {
                            if (p.Id == me.Id) continue;
                            try { if (string.Equals(p.MainModule.FileName, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) return true; }
                            catch (Exception) { return true; }      // can't look at it: assume it's ours
                        }
            }
            catch (Exception) { }
            return false;
        }

        static bool CanWrite(out string reason)
        {
            try
            {
                string probe = Path.Combine(AppFolder, ".update-probe-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "");
                File.Delete(probe);
                reason = "";
                return true;
            }
            catch (Exception)
            {
                reason = "ShelfPress's folder (" + AppFolder + ") can't be written to. Move the ShelfPress folder somewhere like your Desktop or Documents, or update by hand.";
                return false;
            }
        }

        static void Download(Result res, string target, UpdateWindow progress)
        {
            using (var resp = (HttpWebResponse)Request(res.DownloadUrl, 60000).GetResponse())
            using (Stream input = resp.GetResponseStream())
            using (FileStream output = File.Create(target))
            {
                long total = resp.ContentLength > 0 ? resp.ContentLength : res.AssetSize, done = 0;
                var buf = new byte[81920];
                int n, last = -1;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    output.Write(buf, 0, n);
                    done += n;
                    if (total <= 0) continue;
                    int pct = (int)(done * 100 / total);
                    if (pct == last) continue;
                    last = pct;
                    progress.Set("Downloading... " + (done / 1048576.0).ToString("F1") + " of " + (total / 1048576.0).ToString("F1") + " MB", pct);
                }
            }
        }

        static string Sha256Of(string path)
        {
            using (FileStream s = File.OpenRead(path))
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }

        static string FindAppFolder(string root)
        {
            if (File.Exists(Path.Combine(root, ExeName))) return root;
            return Directory.EnumerateFiles(root, ExeName, SearchOption.AllDirectories).Select(Path.GetDirectoryName).OrderBy(d => d.Length).FirstOrDefault();
        }

        // Runs after ShelfPress has closed (robocopy retries files that are still open). robocopy exit codes 0 to 7 mean it
        // worked; 8 and up mean something couldn't be copied, so the backup goes back.
        public static string Script(string source, string target, string backup, string exe, string log)
        {
            return string.Join("\r\n", new[]
            {
                "@echo off",
                "chcp 65001 >nul",
                "setlocal",
                "set \"SRC=" + source + "\"",
                "set \"DST=" + target + "\"",
                "set \"BAK=" + backup + "\"",
                "set \"EXE=" + exe + "\"",
                "set \"LOG=" + log + "\"",
                "ping -n 3 127.0.0.1 >nul",
                "echo Backing up >\"%LOG%\"",
                "robocopy \"%DST%\" \"%BAK%\" /E /R:2 /W:1 /NFL /NDL /NJH /NJS /NP >>\"%LOG%\"",
                "echo Installing >>\"%LOG%\"",
                "robocopy \"%SRC%\" \"%DST%\" /E /R:60 /W:1 /NFL /NDL /NJH /NJS /NP >>\"%LOG%\"",
                "if %ERRORLEVEL% GEQ 8 (",
                "  echo Install failed, restoring backup >>\"%LOG%\"",
                "  robocopy \"%BAK%\" \"%DST%\" /E /R:30 /W:1 /NFL /NDL /NJH /NJS /NP >>\"%LOG%\"",
                ") else (",
                "  echo Done >>\"%LOG%\"",
                ")",
                "start \"\" \"%EXE%\"",
                "endlocal",
                ""
            });
        }

        static void OfferPage(Form owner, Result res, string message)
        {
            if (MessageBox.Show(owner, message + "\n\nOpen the download page instead?", "Update", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try { using (Process.Start(new ProcessStartInfo(res.ReleaseUrl) { UseShellExecute = true })) { } } catch (Exception) { }
        }
    }

    // The small window shown while an update downloads.
    class UpdateWindow : Form
    {
        readonly Label _text;
        readonly BlueBar _bar = new BlueBar();

        public UpdateWindow(string version)
        {
            Text = "Updating to ShelfPress " + version;
            Font = new Font("Segoe UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Theme.Back;
            ForeColor = Theme.Ink;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            ControlBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(420, 90);
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(16) };
            _text = Theme.Label("Starting the download...", Theme.Ink);
            _text.Margin = new Padding(0, 0, 0, 10);
            t.Controls.Add(_text);
            _bar.Dock = DockStyle.Top;
            _bar.Height = 14;
            t.Controls.Add(_bar);
            Controls.Add(t);
        }

        // pct below 0: no percentage to show.
        public void Set(string text, int pct)
        {
            if (IsDisposed) return;
            BeginInvoke(new Action(() => { _text.Text = text; if (pct >= 0) _bar.Value = pct; }));
        }
    }
}
