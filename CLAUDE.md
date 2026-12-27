# Ultimate Chicken Horse modding

BepInEx 5.4 (Mono, Unity 2021.3, `net472`) mods for Ultimate Chicken Horse, Steam app 386940. One folder per mod.

- Build and install: `dotnet build -c Release ModMenu`. It copies the DLL to `BepInEx\plugins`, which fails while the game runs (the DLL is locked).
- `GameDir` in the csproj is the default game folder; override it with `-p:GameDir=...`.
- After a launch, read `BepInEx\LogOutput.log` for load errors.

## ModMenu
GUID `uchmods.modmenu`, opened with F8 (`Toggle Menu Key`).

- `ModMenuPlugin.cs`: plugin, data (`Refresh` runs each time the menu opens), rebinding and all pages.
- `InputBlock.cs`: Harmony prefixes on Unity's legacy `Input` plus Rewired's keyboard and mouse switched off, while the menu is open. Joystick keys and axes pass.
  - The menu's own `Input` calls need `InputBlock.Bypass = true` (done around `Update`). IMGUI events are not affected.
  - The block is released only after every key and button is up, so the game doesn't react to the Esc or click that closed the menu.
- The look is the NeonUI house style: `NeonUI.cs` and `DragWindow.cs` are compiled from `../../catcar/Shared` (guide: `UI.md` there). Change the style there, not here.
- `KnownDescriptions` and `KnownFixedHotkeys` hold text for mods that ship none, keyed by GUID. Other mods fall back to their assembly description.
- Hotkeys are found by type (`KeyCode`, `KeyboardShortcut`), or as a string entry with "key" in its name that parses as key names joined with `+`. UCH Input Display reads those strings only at startup.
- Disabling a mod renames its DLL to `.dll.disabled`.

Not tested in game: controller input while the menu is open, and disabling a loaded mod.
