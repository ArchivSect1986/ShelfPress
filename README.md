<p align="center">
  <img src="banner.png" alt="ShelfPress: physical copies of your PC games" width="100%">
</p>

<p align="center">
  <a href="https://github.com/ArchivSect1986/ShelfPress/releases/latest"><img src="https://img.shields.io/github/v/release/ArchivSect1986/ShelfPress?style=for-the-badge&color=2563EB&label=download" alt="Download the latest release"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-2563EB?style=for-the-badge" alt="Windows 10 and 11">
  <img src="https://img.shields.io/badge/games-Steam%20%2B%20Epic%20%2B%20GOG-2563EB?style=for-the-badge" alt="Steam, Epic and GOG games">
  <img src="https://img.shields.io/badge/license-MIT-2563EB?style=for-the-badge" alt="MIT license">
</p>

<p align="center">
  Turn your installed Steam, Epic and GOG games into physical discs or USB sticks<br>
  that install like classic retail PC games.
</p>

<p align="center">
  <img src="screenshot-main.png" alt="The ShelfPress main window with a Steam game and an Epic game ready" width="90%">
</p>

ShelfPress packages your installed Steam, Epic and GOG games into multi-disc ISOs or ready-to-run USB installers, complete with a classic setup wizard, save-game backups, and built-in bit-rot verification.

## 📥 Download

1. Get the latest zip from [Releases](https://github.com/ArchivSect1986/ShelfPress/releases/latest).
2. Unzip it anywhere and run `ShelfPress.exe`. There is nothing to install.

Windows may show a "Windows protected your PC" message, because the program isn't code-signed. Click **More info**, then **Run anyway**.

## ✨ Features

- **Creates Discs & USB Drives:** Tick any installed game to generate ISOs sized for DVD or BD-R (automatically spanning multiple discs when needed), or copy directly to a USB stick.
- **Setup That Looks the Part:** Setup shows the game's own background art and logo, and can play music of your choice.
- **Burns Them Too:** Burn a whole set straight from ShelfPress. It asks for each blank disc and checks every disc after burning.
- **Steam, Epic and GOG:** Games from all three stores show up in one list. Steam and Epic games can even share a collection.
- **Custom Collections:** Bundle multiple games into a single set (such as your entire LEGO or Half-Life collection) with custom cover art and disc icons.
- **Classic Retail Setup Experience:** Insert Disc 1 and run `Setup.exe`. ShelfPress copies the files into your Steam library, Epic folder, GOG games folder, prompts for the next disc when needed, and adds the game to the launcher (or, for GOG, back into GOG Galaxy with Start menu and desktop shortcuts) so it is ready to play. When installing a collection, simply check the specific titles you want.
- **Packs Your Save Games:** Locates and bundles save files for thousands of games, and can restore them during installation. You can add a save folder yourself if one isn't found.
- **Fill Each Disc:** Like TargetFill Pro, every disc is filled to the edge: spare room on the last disc goes to extra recovery data, then padding that keeps the game data away from the disc's edges. Works for CD-R, DVD and Blu-ray.
- **Recovery Data:** Optional repair blocks on every disc, so a scratched or ageing disc still installs exactly as it went on.
- **Printable Case Covers:** Make a DVD, Blu-ray or CD jewel case cover, and a label for each disc, for any set, in a Steam, Epic or GOG look, with the game's art on the front, the title on the spine and the disc list on the back. **Find art online** pulls Steam store art (no account needed) or SteamGridDB art with your own free key, and can use real retail box and disc scans from the LaunchBox Games Database.
- **Disc Catalog:** Every set is added to a searchable list, so you can find which disc a game is on, where you keep it, and when you last checked it.
- **Built-In Integrity Checks:** Every archive includes checksums so you can verify a disc years later and catch any media degradation or bit rot.

## 🖥️ Requirements

- Windows 10 or 11 with .NET Framework 4.8 (built in on current versions)
- Steam and/or the Epic Games Launcher, signed in to the account that owns the games
- GOG games need no launcher: they are DRM-free
- For Epic games, the new launcher Epic released in October 2026. The old one is not supported.

Keep `SaveLocations.txt` next to `ShelfPress.exe`. See [HELP.md](HELP.md) for instructions and how to build from source.

<details>
<summary>📸 <b>More screenshots</b></summary>
<br>
<p align="center"><img src="screenshot-covers.png" alt="Printable DVD case covers and disc labels made by ShelfPress, in the Epic and GOG looks" width="80%"></p>
<p align="center"><img src="screenshot-setup.png" alt="Setup installing Bulletstorm: Full Clip Edition from a ShelfPress disc" width="60%"></p>
<p align="center"><img src="screenshot-about.png" alt="The About ShelfPress window" width="60%"></p>
</details>

## 🔒 How DRM Works

ShelfPress does not remove, bypass, or modify any copy protection or DRM. You still need the Steam or Epic Games client installed and logged into an account that owns the games to launch and play them. GOG games are DRM-free by GOG’s own design.

## 🙏 Credits

Save locations come from [PCGamingWiki](https://www.pcgamingwiki.com) ([CC BY-NC-SA 3.0](https://creativecommons.org/licenses/by-nc-sa/3.0/)), by way of [ludusavi-manifest](https://github.com/mtkennerly/ludusavi-manifest) (MIT). `SaveLocations.txt` is a trimmed and reformatted version, shared under the same CC BY-NC-SA 3.0 license, so it can't be used commercially.

## ⚖️ Disclaimer

ShelfPress is an independent third-party utility and is not affiliated with, endorsed by, or sponsored by Valve Corporation, Epic Games, Inc. or GOG sp. z o.o.. Steam is a trademark or registered trademark of Valve Corporation in the U.S. and/or other countries. Epic Games and the Epic Games Launcher are trademarks or registered trademarks of Epic Games, Inc. in the U.S. and/or other countries. GOG and GOG Galaxy are trademarks of GOG sp. z o.o.

## 📄 License

The ShelfPress code is released under the [MIT License](LICENSE). `SaveLocations.txt` is the exception: it is shared under CC BY-NC-SA 3.0, as described under Credits.

---

<p align="center">Made by <a href="https://github.com/ArchivSect1986">ArchivSect1986</a> 💙</p>
