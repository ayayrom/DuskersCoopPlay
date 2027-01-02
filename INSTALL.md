# Install CoopPlay for Windows

## Configure BepInEx

Close Duskers. Install BepInEx 5 x86 for the 32-bit Windows game if needed. Open the folder containing `Duskers.exe`.

- **Existing configuration** — Back up `BepInEx/config/BepInEx.cfg`. Under `[Preloader.Entrypoint]`, change `Type = Application` to `Type = MonoBehaviour`. Keep the other settings. If the section is missing, append the block below.
- **First install** — Create `BepInEx/config/` if needed and save the following as `BepInEx.cfg` in that folder before launching the game.

```ini
[Preloader.Entrypoint]
Assembly = UnityEngine.dll
Type = MonoBehaviour
Method = .cctor
```

If Duskers crashes with `Script error: OnLevelWasLoaded` while loading DuskersAPI, check this setting first. After restarting, look for `Loading [CoopPlay` followed by `Chainloader startup complete` in `BepInEx/LogOutput.log`.

## Install or upgrade CoopPlay

1. When upgrading, move the old `CoopPlayEOS/` folder aside to avoid mixing runtimes. Keep your existing `BepInEx/config/` settings.
2. Extract `BepInEx/` and `CoopPlayEOS/` beside `Duskers.exe`. Keep one copy each of CoopPlay, DuskersAPI and the matching profile patcher. The helper includes its own x64 runtime.
3. Use matching builds and gameplay mods when possible. Version differences and missing mods trigger warnings and let you continue joining. Incompatible builds can still cause disconnects or sync issues. Open **Online Play** with **F9** at the main menu. Use **F10** if another mod has taken F9.

## Play online

Private online is the default. No Epic account or separate configuration is required. The host presses **H**, then **P** to copy the lobby code. Guests press **J** and enter the code. Use **L** for LAN instead.

For two games under one Windows account on the same PC, press **L** in both games and keep `127.0.0.1` and port `27835`. Press **F5** to host in one game and **F6** to join in the other.

If the game reports missing or damaged online files, extract the entire `CoopPlayEOS/` folder from this ZIP beside `Duskers.exe`. CoopPlay uses the included game client automatically, even if a previous version left an empty settings file.

Use `coop net` for connection information. See `COMMANDS.md` for orders and permissions. Back up your modded profile before upgrading.
