# Install CoopPlay for Windows

1. Close Duskers. Install BepInEx 5 x86 for the 32-bit Windows game.
2. When upgrading, move the old `CoopPlayEOS/` folder aside to avoid mixing runtimes. Keep your existing `BepInEx/config/` settings.
3. Extract `BepInEx/` and `CoopPlayEOS/` beside `Duskers.exe`. Keep one copy each of CoopPlay, DuskersAPI and the matching profile patcher. The helper includes its own x64 runtime.
4. Use the same CoopPlay build and gameplay mods on each machine. Open **Online Play** with **F9** at the main menu. Use **F10** if another mod has taken F9.

LAN play works without an Epic account or a client configuration. For private sessions, obtain the correct EOS game client configuration from the deployment owner and save it as `BepInEx/config/ayayrom.duskers.coopplay.cfg`. Public releases omit this file. Keep it private. See [private play deployment](https://github.com/ayayrom/DuskersCoopPlay/blob/main/native/README.md).

Use `coop net` for connection information. See `COMMANDS.md` for orders and permissions. Back up your modded profile before upgrading.
