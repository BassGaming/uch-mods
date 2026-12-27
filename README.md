# Ultimate Chicken Horse mods

BepInEx 5 mods for [Ultimate Chicken Horse](https://store.steampowered.com/app/386940/).

| Project | What it does |
|---|---|
| [ModMenu](ModMenu/) | An in-game menu (F8) for every installed BepInEx mod. |

## Mod Menu

Press **F8** at any time to open it. F8, Esc or the X closes it.

- Every loaded mod with its version, description, file, Harmony patches, and errors and warnings from the log.
- Every mod's settings, edited in place and saved to its own `.cfg` file.
- Every hotkey on one page: click one to rebind it. Keys used more than once are marked.
- Disable a mod for the next launch, or enable it again.
- The BepInEx log, filtered by mod or to warnings and errors.
- Keyboard and mouse input doesn't reach the game while the menu is open. Controllers keep working.

The menu key can be changed in the menu itself or in `BepInEx/config/uchmods.modmenu.cfg`.

## Install

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (x64) into the game folder and start the game once.
2. Close the game and put `ModMenu.dll` from the [latest release](https://github.com/BassGaming/uch-mods/releases/latest) into `BepInEx\plugins`.
3. Start the game and press F8.

## Build

You need the .NET SDK and the game with [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (x64) installed. Close the game first, then:

```
dotnet build -c Release ModMenu -p:GameDir="C:\path\to\Ultimate Chicken Horse"
```

This also copies `ModMenu.dll` to `BepInEx\plugins`.

The window is drawn by two shared files, `NeonUI.cs` and `DragWindow.cs`, which are not part of this repo. The project expects them in `catcar/Shared`, next to this repo's folder, and doesn't build without them. That code is not public yet, sorry. I might release it once CATCAR and our Automedon mod collection launches.
