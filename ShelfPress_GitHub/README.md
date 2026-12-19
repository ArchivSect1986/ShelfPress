# ShelfPress

**Physical copies of your PC games.**

Turn your installed Steam and Epic games into physical discs or USB sticks that install like classic retail PC games.

ShelfPress packages your installed Steam and Epic games into multi-disc ISOs or ready-to-run USB installers, complete with a classic setup wizard, save-game backups, and built-in bit-rot verification.

## Download

1. Get the latest zip from [Releases](https://github.com/ArchivSect1986/ShelfPress/releases/latest).
2. Unzip it anywhere and run `ShelfPress.exe`. There is nothing to install.

Windows may show a "Windows protected your PC" message, because the program isn't code-signed. Click **More info**, then **Run anyway**.

## Features

- **Creates Discs & USB Drives:** Tick any installed game to generate ISOs sized for DVD or BD-R (automatically spanning multiple discs when needed), or copy directly to a USB stick.
- **Steam and Epic:** Games from both stores show up in one list, and can even share a collection.
- **Custom Collections:** Bundle multiple games into a single set (such as your entire LEGO or Half-Life collection) with custom cover art and disc icons.
- **Classic Retail Setup Experience:** Insert Disc 1 and run `Setup.exe`. ShelfPress copies the files into your Steam library or Epic folder, prompts for the next disc when needed, and adds the game to the launcher so it is ready to play. When installing a collection, simply check the specific titles you want.
- **Packs Your Save Games:** Locates and bundles save files for thousands of games, and can restore them during installation. You can add a save folder yourself if one isn't found.
- **Disc Catalog:** Every set is added to a searchable list, so you can find which disc a game is on, where you keep it, and when you last checked it.
- **Built-In Integrity Checks:** Every archive includes checksums so you can verify a disc years later and catch any media degradation or bit rot.

## Requirements

- Windows 10 or 11 with .NET Framework 4.8 (built in on current versions)
- Steam and/or the Epic Games Launcher, signed in to the account that owns the games
- For Epic games, the new launcher Epic released in October 2026. The old one is not supported.

Keep `SaveLocations.txt` next to `ShelfPress.exe`. See [HELP.md](HELP.md) for instructions and how to build from source.

## How DRM Works

ShelfPress does not remove, bypass, or modify any copy protection or DRM. You still need the Steam or Epic Games client installed and logged into an account that owns the games to launch and play them.

## Credits

Save locations come from [PCGamingWiki](https://www.pcgamingwiki.com) ([CC BY-NC-SA 3.0](https://creativecommons.org/licenses/by-nc-sa/3.0/)), by way of [ludusavi-manifest](https://github.com/mtkennerly/ludusavi-manifest) (MIT). `SaveLocations.txt` is a trimmed and reformatted version, shared under the same CC BY-NC-SA 3.0 license, so it can't be used commercially.

## Disclaimer

ShelfPress is an independent third-party utility and is not affiliated with, endorsed by, or sponsored by Valve Corporation or Epic Games, Inc. Steam is a trademark or registered trademark of Valve Corporation in the U.S. and/or other countries. Epic Games and the Epic Games Launcher are trademarks or registered trademarks of Epic Games, Inc. in the U.S. and/or other countries.

## License

The ShelfPress code is released under the [MIT License](LICENSE). `SaveLocations.txt` is the exception: it is shared under CC BY-NC-SA 3.0, as described under Credits.
