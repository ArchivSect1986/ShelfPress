# ShelfPress help

## Make a disc

1. Check **Steam games are in** (`steamapps\common` in your Steam library) and pick where to save the ISOs. Epic and GOG games are found by themselves, wherever they are installed. **Epic games are in** fills itself in with Epic's install folder; any game folder there that the Epic Games Launcher no longer lists (for example after reinstalling Windows) shows as "Not in Epic's list". Install or locate it in the launcher first, then click **Rescan**.
2. Tick the games, choose the disc type and press **Make ISOs**.
3. Burn them.

If the Steam backups folder holds a backup of a ticked game, the discs are made from that backup instead.

## Collections

Tick two or more games (search for "lego", then **Tick all / none**) and choose **One collection**. Setup then shows every game on the set with a tick box, and only asks for the discs the ticked games are on. A game is kept whole on one disc whenever it fits. The collection's Setup shows a picture made from the games' Steam artwork, or one you choose (JPG or PNG), and the disc icon is made from the same picture. Games in a collection have to be installed; Steam backups can't be used for it.

## Epic games

ShelfPress reads the list kept by the new Epic Games Launcher (released in October 2026). The old launcher is not supported, and Unreal Engine itself is left out.

Setup copies the game to the folder you pick and adds it to Epic's list. Epic has to be closed for that last step: right-click its icon by the clock and choose Exit. Closing the window is not enough. Or press **Close Epic for me** and Setup ends the launcher itself, like End task in Task Manager (anything Epic is downloading at that moment stops).

Epic does not document this list and could change it. If ShelfPress does not recognize it, it leaves it alone and tells you what to do: press **Install** on the game in the launcher and choose the same folder. Epic then finds the files. A copy of the list from before the change is kept next to it as `installations.jsonl.shelfpress`.

## GOG games

GOG games are found by themselves: ShelfPress reads the list the GOG offline installers and GOG Galaxy keep in the registry, and also looks in Galaxy's game folder. Add-ons (DLC) installed into the game's folder go on the disc with it. GOG games can't go in a collection yet, so make them on their own discs.

GOG games have no DRM, so Setup needs no launcher, account or internet. It copies the game to the folder you pick (where it was before, if that drive is there), adds it back to the registry with the new folder, and makes Start menu and desktop shortcuts. Writing to the registry needs administrator rights, so Windows asks once. If you say no, the game still plays from its folder; to add it to GOG Galaxy, use **Add games > Scan and import folders** in Galaxy.

The pictures come from the `webcache.zip` the GOG installer leaves in the game folder (the background), and **Find art online** gets the box art from GOG.

## Setup look

Setup shows the game's big background picture across the top with its logo on it, taken from the artwork Steam or Epic already keeps on your PC. Click **Setup look...** to use one picture of your own instead, or to add music (MP3 or WAV, up to 30 MB) that plays while Setup is open. Setup has a **Music off** button. Your choice is used for every set you make after that, until you change it.

## Case covers

Tick the games of a set (or click one game) and click **Make cover...** to make a printable cover for it. If that set is in the catalog, the cover uses its real disc count and date. The choices are: for a DVD case (273 x 183 mm), a Blu-ray case (267 x 149 mm), a CD jewel case (a 120 x 120 mm front and a 150 x 118 mm back), or a 120 mm label for each disc. The front uses the game's cover art, or a collage for a collection. The spine has the title, and the back lists the discs, the games and what is needed to install them.

To place the art yourself, drag it in the preview, and scroll the mouse wheel over it to zoom (zoom in first to move a picture that already fits the width). The front, the back and the disc label art each move on their own, **Reset art** puts them back, and the positions are remembered for sets in the catalog. Save it as a picture or print it straight away. Print at 100% (actual size), cut along the corner marks and fold at the dashed marks. A DVD cover needs A4 or Legal paper; on Letter paper the edges may be cut off. Disc labels have guide circles for printable discs (23 mm hub) and sticky labels (41 mm hole). The art comes from the Steam and Epic artwork on your PC, so a set whose games aren't installed gets a plain blue cover with its title.

**Find art online** downloads better art for the games on the cover: the box art, the wide background and the game's logo (the logo becomes the name on the disc). Steam games get Steam's own store art, with no account needed. For more choices, and for Epic and GOG games, make a free account at [steamgriddb.com](https://www.steamgriddb.com), copy your API key from your profile (Preferences > API), and paste it under **SteamGridDB key...**. Downloaded art is kept in `%AppData%\ShelfPress\Art` and is also used for the Setup look on the next discs you make. Delete a game's folder there to go back to the art on your PC.

Tick **Retail box and disc art (LaunchBox)** to use scans of the game's real retail box and disc from the [LaunchBox Games Database](https://gamesdb.launchbox-app.com), a free community database. The box scan fills the whole front (it already has the game's own logos), and the disc scan becomes the disc label. The first time, Find art online downloads LaunchBox's whole database file and keeps a small index of the PC games in `%AppData%\ShelfPress\LaunchBox`; it's refreshed when it's more than a month old. Games that were only ever sold digitally usually have no box or disc scans, so those keep the ShelfPress design.

## Burn the discs

When a set of ISOs is ready, ShelfPress asks whether to burn it now. You can also click **Burn...** and pick any ISO of a set; the other discs of the set are found by themselves.

Pick the drive and click **Burn**. ShelfPress asks for a blank disc each time, says which size it needs, and pushes out a disc that is already used or too small. With **Check each disc after burning** ticked, the drive opens and closes once after each disc so Windows can see what is on it, and the disc is then read back and compared with its checksums. The result goes into the catalog. If your drive can't close its tray by itself (a laptop or slot drive), push the disc back in when ShelfPress asks.

Burning uses the disc burning built into Windows, so nothing else has to be installed. Don't stop a burn halfway: that disc can't be used afterwards.

## Copy to a USB stick

Tick the games and press **Copy to USB...**. Each game gets its own folder (`Game Name - Setup`) with the same files a disc would have. Run `Setup.exe` in it to install. Windows does not start Setup by itself from USB.

## Save games

With **Include save games** ticked, saves are packed with each game and Setup offers to put them back. The Saves column shows what was found. Right-click a game > **Save folders...** to see the files or add a folder yourself.

- Looks in Steam's `userdata` folder, where Epic's cloud saves are kept, and in the places listed in `SaveLocations.txt`. Keep that file next to `ShelfPress.exe`.
- Up to 300 MB per game. Saves kept in the Windows registry are not included.
- Setup never overwrites different saves without asking, and keeps the old ones as a zip in `Documents\ShelfPress\Old saves`.

## Disc catalog

Press **Catalog** for a list of every set and which disc each game is on. Search works on games, sets, notes and where you keep them.

- New sets are added by themselves. Add older ones with **Add a disc or stick...** or **Add ISOs from a folder...**. Steam backup discs made by hand can be added too.
- **Edit details...** is for where you keep the discs, the disc type and notes.
- **Last check** comes from **Check a disc...**.
- **Version** says whether the copy on the disc is the version you have installed now. The main list has an **In catalog** column that does the same.
- **Export list...** saves it as a CSV file for Excel or Google Sheets.

The catalog is kept in `%AppData%\ShelfPress\catalog.json`, with the version before it as `catalog.json.bak`.

## Recovery data

Discs get scratched and age. With **Recovery data 5%** (or 10%) picked next to the disc type, every data part on a disc gets a small `.rec` file right after it, holding repair blocks for it. If part of a disc can't be read later, Setup rebuilds the damaged spots from those blocks while it installs, and the game comes out exactly as it went on. At 5%, each 2 GB part can lose about 100 MB in a row (one long scratch) and still be repaired; 10% doubles that. It takes that much more space, so the Discs column may show one more disc for a big game. **Check a disc** tells you whether a damaged disc can still be repaired. Making recovery data adds a little time to making the ISOs. Pick **No recovery data** to leave it out. Discs made from Steam backup folders don't get recovery data.

## Fill each disc

With **Fill each disc** ticked, every disc is filled out to its edge, the way TargetFill Pro fills discs. The last disc of a set usually has room left over, and that room is used two ways: first for more recovery data (up to 25% instead of 5% or 10%, when recovery data is on), then blank padding, half before the game data and half after it. That puts the game data in the middle of the disc, away from the inner and outer edges where discs wear and get handled most. The padding is a sparse part of the ISO, so it takes no space on your drive and costs no time to make, but it is burned like everything else, so a padded disc takes as long to burn as a full one. Padding is never added to a USB copy.

Blu-ray sizes leave room for the spare area Windows keeps on a blank BD-R, so the ISOs burn with Windows' own burning.

## Check a disc

**Check a disc...** reads a whole disc, stick or folder and compares it with its checksums. Hand-made discs from a Steam backup have no checksums, so those only get a read test. On a disc with recovery data, a damaged part is reported as repairable or not.

## What is on a disc

- `autorun.inf` with the game's name and icon (Disc 1 also starts Setup)
- `Setup.exe` and `README.txt` on Disc 1
- `Data`: the game as a plain tar cut into parts, its Steam manifest, and a SHA-256 checksum for every part

Discs made from a Steam backup hold `sku.sis`, `.csd` and `.csm` files instead, and Steam does that install itself.

## Installing

Put in Disc 1 and choose **Run Setup.exe** if Windows offers it. Many Windows 11 PCs only offer "Open folder to view files", even for retail game discs. Then open the disc in File Explorer and double-click `Setup.exe`.

Setup copies the game into a Steam library, checks it, asks for the next disc when needed, then restarts Steam. The game still needs Steam and the account that owns it.

Not on the discs: Workshop items.

## Needs

Windows 10 or 11 (.NET Framework 4.8 is built in on current versions).

## Build

Open `ShelfPress.csproj` in Visual Studio 2022 and build Release, or run `dotnet build -c Release`.

## Updates

A few seconds after it starts, ShelfPress asks GitHub whether there is a newer version, and says nothing unless there is. **Check for updates** does the same at any time. **Update now** downloads the new version, checks it against GitHub's checksum, closes ShelfPress, puts the new files in place and opens ShelfPress again. Your settings, catalog and downloaded art are kept. If the ShelfPress folder can't be written to (for example under Program Files), it opens the download page instead. The startup check can be turned off in the About window.

## Messages and the log

What ShelfPress is doing, and anything that went wrong, is listed in the box at the bottom of the main window. Everything there is also saved to `%AppData%\ShelfPress\ShelfPress.log`, so it is still there after you close ShelfPress. Right-click the box to copy it all or open the log file.

## Credits

`SaveLocations.txt` is made from [PCGamingWiki](https://www.pcgamingwiki.com) data (CC BY-NC-SA 3.0: credit them, non-commercial use only, share changes under the same license), by way of [ludusavi-manifest](https://github.com/mtkennerly/ludusavi-manifest) (MIT).
