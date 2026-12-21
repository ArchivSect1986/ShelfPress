# ShelfPress help

## Make a disc

1. Check **Steam games are in** (`steamapps\common` in your Steam library) and pick where to save the ISOs. Epic games are found by themselves, wherever they are installed. **Epic games are in** fills itself in with Epic's install folder; any game folder there that the Epic Games Launcher no longer lists (for example after reinstalling Windows) shows as "Not in Epic's list". Install or locate it in the launcher first, then click **Rescan**.
2. Tick the games, choose the disc type and press **Make ISOs**.
3. Burn them.

If the Steam backups folder holds a backup of a ticked game, the discs are made from that backup instead.

## Collections

Tick two or more games (search for "lego", then **Tick all / none**) and choose **One collection**. Setup then shows every game on the set with a tick box, and only asks for the discs the ticked games are on. A game is kept whole on one disc whenever it fits. The collection's Setup shows a picture made from the games' Steam artwork, or one you choose (JPG or PNG), and the disc icon is made from the same picture. Games in a collection have to be installed; Steam backups can't be used for it.

## Epic games

ShelfPress reads the list kept by the new Epic Games Launcher (released in October 2026). The old launcher is not supported, and Unreal Engine itself is left out.

Setup copies the game to the folder you pick and adds it to Epic's list. Epic has to be closed for that last step: right-click its icon by the clock and choose Exit. Closing the window is not enough.

Epic does not document this list and could change it. If ShelfPress does not recognize it, it leaves it alone and tells you what to do: press **Install** on the game in the launcher and choose the same folder. Epic then finds the files. A copy of the list from before the change is kept next to it as `installations.jsonl.shelfpress`.

## Setup look

Setup shows the game's big background picture across the top with its logo on it, taken from the artwork Steam or Epic already keeps on your PC. Click **Setup look...** to use one picture of your own instead, or to add music (MP3 or WAV, up to 30 MB) that plays while Setup is open. Setup has a **Music off** button. Your choice is used for every set you make after that, until you change it.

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

## Check a disc

**Check a disc...** reads a whole disc, stick or folder and compares it with its checksums. Hand-made discs from a Steam backup have no checksums, so those only get a read test.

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

## Credits

`SaveLocations.txt` is made from [PCGamingWiki](https://www.pcgamingwiki.com) data (CC BY-NC-SA 3.0: credit them, non-commercial use only, share changes under the same license), by way of [ludusavi-manifest](https://github.com/mtkennerly/ludusavi-manifest) (MIT).
