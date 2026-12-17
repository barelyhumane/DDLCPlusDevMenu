# Internal loader build

This folder contains a narrowly scoped Windows loader for the managed menu:

- `LoadLibraryInjector.cpp` finds only a running DDLC+ executable (`Doki Doki Literature Club Plus.exe` or `DDLC.exe`) whose folder also contains `Doki Doki Literature Club Plus_Data`.
- `DDLCPlusBootstrap.cpp` is the DLL loaded into that process. It waits for Unity Mono, loads `DDLCPlusDevMenu.dll` from the game's `Managed` folder, and invokes `DDLCPlusDevMenu.Mod.Start()`.

Build all three artifacts as x64 with Visual Studio:

```text
DDLCPlusDevMenu.dll       managed class library
DDLCPlusBootstrap.dll     x64 DLL
DDLCPlusLoader.exe        x64 console executable
```

Copy the managed DLL to:

```text
<DDLC+ folder>\\Doki Doki Literature Club Plus_Data\\Managed\\DDLCPlusDevMenu.dll
```

Copy `DDLCPlusBootstrap.dll` next to `Doki Doki Literature Club Plus.exe` in the same game folder. The loader checks this location so the bootstrap can resolve the correct game root.

Then run the loader while DDLC+ is open, or let it start the game through Steam:

```text
DDLCPlusLoader.exe DDLCPlusBootstrap.dll
```

The loader uses Steam App ID `1388880` when starting the game so Steamworks initializes correctly. Starting the executable directly can leave DDLC+ on a black `LauncherScene`.

This loader intentionally does not implement manual mapping, reflective loading, anti-cheat changes, or kernel components. It is only a `LoadLibraryW` bootstrap for the local DDLC+ executable.
