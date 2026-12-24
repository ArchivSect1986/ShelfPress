using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace ShelfPress
{
    class AboutForm : Form
    {
        public AboutForm()
        {
            Text = "About ShelfPress";
            ClientSize = new Size(560, 560);
            BackColor = Theme.Back;
            ForeColor = Theme.Ink;
            Font = new Font("Segoe UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(22) };
            var head = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
            try
            {
                using (Stream ico = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                using (var i = new Icon(ico, 64, 64))
                    head.Controls.Add(new PictureBox { Image = i.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(56, 56), Margin = new Padding(0, 2, 14, 0) });
            }
            catch (Exception) { }
            var names = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            Label title = Theme.Label("ShelfPress", Color.White);
            title.Font = new Font("Segoe UI Semibold", 18F);
            title.Margin = new Padding(0);
            names.Controls.Add(title);
            names.Controls.Add(Theme.Label("Physical copies of your PC games", Theme.Ink));
            Version v = Assembly.GetExecutingAssembly().GetName().Version;
            names.Controls.Add(Theme.Label("Version " + v.Major + "." + v.Minor + "   \u00A9 2026 ArchivSect1986", Theme.Dim));
            head.Controls.Add(names);
            t.Controls.Add(head);

            Para(t, "Turns your installed " + StoreList + " games into discs or USB sticks that install like classic retail PC games.", Theme.Ink);
            Head(t, "Copy protection");
            Para(t, "ShelfPress does not remove, bypass or change any copy protection or DRM. You still need " + LauncherList + ", and the account that owns the games. GOG games are DRM-free and need no launcher.", Theme.Dim);
            Head(t, "Credits");
            if (Features.OwnBurner) Para(t, "Disc burning: ArchivSector-OD\u2019s burning engine (MIT), by ArchivSect1986.", Theme.Dim);
            Para(t, "Save locations: PCGamingWiki (CC BY-NC-SA 3.0, non-commercial use only), by way of ludusavi-manifest by mtkennerly (MIT). Trimmed and reformatted for ShelfPress.", Theme.Dim);
            var links = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            links.Controls.Add(Link("PCGamingWiki", "https://www.pcgamingwiki.com"));
            links.Controls.Add(Link("License", "https://creativecommons.org/licenses/by-nc-sa/3.0/"));
            links.Controls.Add(Link("ludusavi-manifest", "https://github.com/mtkennerly/ludusavi-manifest"));
            t.Controls.Add(links);
            Head(t, "Disclaimer");
            Para(t, Disclaimer, Theme.Dim);

            var check = new CheckBox { Text = "Check for updates when ShelfPress starts", AutoSize = true, ForeColor = Theme.Ink, Margin = new Padding(0, 14, 0, 0), Checked = !Settings.Load().NoUpdateCheck };
            check.CheckedChanged += (s, e) =>
            {
                try { Settings st = Settings.Load(); st.NoUpdateCheck = !check.Checked; st.Save(); } catch (Exception) { }
            };
            t.Controls.Add(check);

            var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 16, 0, 0) };
            Button close = Theme.Button("Close", true, (s, e) => Close());
            bar.Controls.Add(close);
            string help = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HELP.md");
            if (File.Exists(help)) bar.Controls.Add(Theme.Button("Help", false, (s, e) => Open("notepad.exe", "\"" + help + "\"")));
            bar.Controls.Add(Theme.Button("GitHub", false, (s, e) => Open("https://github.com/ArchivSect1986/ShelfPress", "")));
            t.Controls.Add(bar);
            Controls.Add(t);
            AcceptButton = CancelButton = close;
        }

        static void Head(TableLayoutPanel t, string text)
        {
            Label l = Theme.Label(text, Color.White);
            l.Font = new Font("Segoe UI Semibold", 10F);
            l.Margin = new Padding(0, 10, 0, 0);
            t.Controls.Add(l);
        }

        static void Para(TableLayoutPanel t, string text, Color c)
        {
            Label l = Theme.Label(text, c);
            l.MaximumSize = new Size(512, 0);
            l.Margin = new Padding(0, 2, 0, 2);
            t.Controls.Add(l);
        }

        LinkLabel Link(string text, string url)
        {
            var l = new LinkLabel { Text = text, AutoSize = true, LinkColor = Color.FromArgb(120, 170, 255), ActiveLinkColor = Color.White, Margin = new Padding(0, 2, 16, 2) };
            l.LinkClicked += (s, e) => Open(url, "");
            return l;
        }

        void Open(string what, string args)
        {
            try { using (Process.Start(new ProcessStartInfo(what, args) { UseShellExecute = true })) { } }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
        }

        // The stores this release supports, for the text above.
        static string StoreList { get { return Features.Ubisoft ? "Steam, Epic, GOG, EA app and Ubisoft Connect" : Features.Ea ? "Steam, Epic, GOG and EA app" : "Steam, Epic and GOG"; } }
        static string LauncherList { get { return Features.Ubisoft ? "Steam, the Epic Games Launcher, the EA app or Ubisoft Connect" : Features.Ea ? "Steam, the Epic Games Launcher or the EA app" : "Steam or the Epic Games Launcher"; } }
        static string Disclaimer
        {
            get
            {
                string owners = Features.Ubisoft ? "Valve Corporation, Epic Games, Inc., GOG sp. z o.o., Electronic Arts Inc. or Ubisoft Entertainment"
                              : Features.Ea ? "Valve Corporation, Epic Games, Inc., GOG sp. z o.o. or Electronic Arts Inc." : "Valve Corporation, Epic Games, Inc. or GOG sp. z o.o.";
                return "ShelfPress is an independent third-party utility and is not affiliated with, endorsed by, or sponsored by " + owners + ". Steam is a trademark or registered trademark of Valve Corporation in the U.S. and/or other countries. Epic Games and the Epic Games Launcher are trademarks or registered trademarks of Epic Games, Inc. in the U.S. and/or other countries. GOG and GOG Galaxy are trademarks of GOG sp. z o.o." +
                       (Features.Ea ? " EA and the EA app are trademarks of Electronic Arts Inc." : "") + (Features.Ubisoft ? " Ubisoft and Ubisoft Connect are trademarks of Ubisoft Entertainment." : "");
            }
        }
    }
}
