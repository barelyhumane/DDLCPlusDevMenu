# DDLC+ Dev Menu

<img width="979" height="742" alt="image" src="https://github.com/user-attachments/assets/9071853a-6339-4482-ac18-d68133d6c6de" />


An in-game developer menu and scene sandbox for Doki Doki Literature Club Plus (Windows, Steam). It adds a draggable, resizable overlay with global search, two themes (Obsidian Graphite and Warm Paper), and tools for jumping between acts, staging sprites and backgrounds, editing unlocks, and inspecting Ren'Py runtime state.

## Installation

1. Download the release `.zip` from Releases and extract it to a folder (do not run `install.bat` directly from inside the zip). The archive contains:
   - `install.bat`
   - `DDLCPlusLoader.exe`
   - `DDLCPlusBootstrap.dll`
   - `DDLCPlusDevMenu.dll`
2. Close Doki Doki Literature Club Plus if it is running.
3. Double-click `install.bat` in the extracted folder. It finds your Steam DDLC+ install (or asks you to drag in the folder if it is in a custom location) and copies each file to the right spot.
4. Run `DDLCPlusLoader.exe` from your DDLC+ folder. It launches DDLC+ through Steam (App ID `1388880`) and attaches automatically.
5. Press `F8` in-game to open or hide the menu.

If you prefer to copy the files manually after extracting the zip:

- Put `DDLCPlusLoader.exe` and `DDLCPlusBootstrap.dll` in your DDLC+ root folder next to `Doki Doki Literature Club Plus.exe`.
- Put `DDLCPlusDevMenu.dll` in `Doki Doki Literature Club Plus_Data\Managed\`.

To uninstall, close the game and delete those three files (and `DDLCPlusBootstrap.log` if present).

## Controls

| Key | Action |
| --- | --- |
| `F8` | Show or hide the menu |
| `F7` | Toggle Photo Mode (hides the dialogue HUD and locks story clicks) |
| `F9` | Pause or resume the Unity game clock |
| `F10` | Cleanly reload the active scene |
| `F11` | Stop all screen and native effects immediately |
| `Esc` | Clear search or unfocus text inputs |

## Features

- Home: live completion percentage, current act and playthrough state, active script label, quick act jumps, and theme toggle (Obsidian Graphite dark / Warm Paper light).
- Story & Scenes: consistent Act 1 to Act 4 jumps (sets `persistent.playthrough`, syncs `.chr` files, resets story variables, and repairs UI, cursor, and dialogue style state), full `IsMainLabel` scene browser with optional backup quick-saves, character file deletion/restore, and Act 1 route forcing.
- Composer: stage Sayori, Natsuki, Yuri, or Monika with any loaded pose, transform (`t`/`f`/`l`/`i`/`h`/`s` slots or motion presets), and Z-order, swap complete backgrounds or base CGs with automatic cross-chapter bundle loading, and capture clean screenshots with Photo Mode (`F7`).
- Poems: live word scores for the current page, auto-pick through the game's own word handler, perfect-score shortcuts, speed-poem timer lock, Act 2 glitch trigger, forced word slots, and forced sticker reactions.
- Effects & Remix: custom overlay effects and presets (flashing effects are disabled by default for photosensitivity safety and `F11` stops everything), DDLC+ native tear and invert shaders, a replayable script-effect catalog, and undoable in-memory character swaps and dialogue shuffling.
- Unlocks & Steam: browse, unlock, or reset local DDLC+ collectibles by category or target percentage, unlock Gallery sections, and manage Steam achievements through the running game's Steamworks session.
- Desktop: jump directly to Mail, Files, Music, Gallery, Settings, or the DDLC story, reveal hidden virtual files, clear time locks, and pin the virtual desktop clock.
- Debug & Tools: quick save/load/delete slots, free camera, time scale, corner debug overlay, scalar and `persistent.*` variable editor with snapshot diffing, Ren'Py function caller, script label/event tables, and runtime dumps.
- Sidebar search & character roster: filter across tabs, actions, scenes, backgrounds, CGs, and character poses from the sidebar search box, or check live `.chr` status and click a character to open them in Composer.

## Troubleshooting

- Back up your save folder before experimenting: `%USERPROFILE%\AppData\LocalLow\Team Salvato\Doki Doki Literature Club Plus`.
- If the menu does not appear after pressing `F8`, check `DDLCPlusBootstrap.log` in the DDLC+ root folder.
- Make sure `DDLCPlusDevMenu.dll` is inside `Doki Doki Literature Club Plus_Data\Managed\`, not only next to the `.exe`. The bootstrap DLL looks for it specifically in `Managed`.
- If Steam achievements report unavailable, wait until you reach the main screen and click Refresh. Always launch via `DDLCPlusLoader.exe` or Steam so Steamworks initializes.
- Window position and theme preferences are saved to `%USERPROFILE%\AppData\LocalLow\Team Salvato\Doki Doki Literature Club Plus\DDLCPlusDevMenu\ui_prefs.txt`.

## Building from source

Requires the .NET SDK and a local Windows copy of Doki Doki Literature Club Plus:

```powershell
dotnet build DDLCPlusDevMenu.csproj -c Release
```

If your game is installed outside the default Steam path, pass `-p:DDLC_GAME_DIR="D:\Path\To\Doki Doki Literature Club Plus"`. The built DLL is written to `bin\Release\netstandard2.0\DDLCPlusDevMenu.dll`.
