# CoopPlay 0.2.1

Choose **Online Play** from the Duskers main menu to host or join a new campaign with up to four players. Setup and the lobby use the same Duskers menu as Options. Each computer runs Duskers and renders its own galaxy map, boarding screen, schematic, drone cameras and terminal.

This is an experimental direct-connect build. Use the same Duskers version and mods on every computer. Use a trusted LAN or private VPN. Lobby passwords are optional and checked with a fresh challenge for each connection. Gameplay traffic is unencrypted. There is no public server browser, relay or port forwarding service.

## Install

1. Close Duskers. Install BepInEx 5 and [DuskersAPI 1.0.0](https://github.com/ayayrom/DuskersAPI) for Duskers 1.205 on each machine.
2. Merge the zip's `BepInEx` folder into the game folder, replacing the old CoopPlay DLL if present. Keep one copy at `BepInEx/plugins/CoopPlay/CoopPlay.dll`.
3. Launch Duskers. Check F3 for both plugins. If a named plugin selection is active, enable both and restart.

## Play

1. Choose **Online Play**. Use the arrow keys and Enter or the shortcuts shown in the menu. Select **Name** (N), **Address** (A), **Port** (P) or **Password** (W) to edit a field. Enter saves and Escape cancels. Select a set password again to clear it.
2. The host enters their LAN or VPN IPv4 address and chooses **Host Lobby** (F5). Guests enter that same address, port and optional password, then choose **Join Lobby** (F6).
3. The host checks the roster and chooses **Start Game** (S). New connections close when the game starts. **Back** (B or Escape) leaves the lobby and returns to setup.

The default port is 27835. The default address 127.0.0.1 is for local testing only. For play across computers, the host must bind the address the guests can reach. The old clipboard invitation and separate drone console have been removed.

## In the game

The host chooses destinations, boards ships, starts missions and initiates extraction. Guests follow through the native game scenes. Dismiss local story or help popups as usual. Each player can change camera and drone selection independently. Coordinate who is flying which drone. There is no exclusive ownership.

Use the normal movement controls on a selected drone. Guest terminal requests include `navigate 2 r3`, `stop 2`, `generator 2 on`, `generator 2 off`, `open d1`, `close d1` and door labels such as `d1`. The host checks requests against the current mission. An order sent to the host can still be blocked by the ship or equipment. Use the host terminal for other gameplay commands.

### Current limits

- Each start creates a separate fresh campaign under the modded profile's `CoopPlay` directory on each computer. Return to the main menu to restore the regular modded campaign. Online resuming, joining in progress and reconnecting are unavailable.
- The host shares the universe seed, current system and ships, selection, boarding state, mission clock, drone positions and health, room discovery and power, door states and matching enemy positions. The guest also simulates locally. Combat, enemy spawns and deaths, hazards, upgrades, loot, inventory, story events and end-of-mission outcomes can diverge. Host equipment changes and crew swaps are not replicated. Keep the default roster for testing.
- The game can still show local dialogs and require local confirmation. Long loads or losing the connection can leave a guest in an independent copy. Return to the main menu and start a new lobby if the games diverge.

## Development

Keep the DuskersAPI checkout next to CoopPlay. Its build props locate the installed game libraries. Set `DUSKERS_GAME_DIR` to override discovery. From this folder with the .NET 10 SDK, run

```powershell
dotnet build -c Release
dotnet run --project tests -c Release
```

The network tests run without the game. To install from source with Duskers closed, run

```powershell
dotnet build ../DuskersAPI -c Release -p:InstallMod=true
dotnet build -c Release -p:InstallMod=true
```

For an in-game check, join a password-protected lobby from a second computer. Start on the host, compare the ship names and positions, then board. Open the docked airlock on the host. Use the guest terminal to navigate drone 2 to the first discovered room. Verify the drone changes rooms on both screens while each player keeps their own camera.
