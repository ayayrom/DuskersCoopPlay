# CoopPlay 0.1.0

Two players share one Duskers mission. The host selects a drone for the guest and keeps control of the campaign, doors, and local terminal. The guest sees a live schematic in their own copy of Duskers and can route the shared drone or use its generator. Only the host simulates the mission and saves its progress.

## Install on both computers

Use Duskers 1.205 with BepInEx 5 and [DuskersAPI 1.0.0](https://github.com/ayayrom/DuskersAPI). Older 0.x builds do not provide the required gameplay controls. The API uses a separate modded profile.

Close Duskers and merge the zip's `BepInEx` folder into the game folder. The plugin goes in `BepInEx/plugins/CoopPlay/CoopPlay.dll`. On the next launch, check F3 for both plugins. If you use a named plugin selection, enable both and restart.

## Connect

Use a trusted private LAN or a private VPN between the two computers. Traffic and the invite token travel over plain TCP. Keep the invite private and avoid exposing the port to the public internet. There is no matchmaking, relay, or automatic port forwarding.

1. On the host, launch the game once and close it. In `BepInEx/config/hatom.duskers.coopplay.cfg`, set `Address` to the host computer's LAN or VPN IPv4 address. The default `127.0.0.1` only accepts connections on that computer. The guest must be able to reach the host on TCP port `27835`, or the custom `Port` in that file.
2. Start a mission and select a working drone. Press **F9** to start hosting and copy a single-use invite to the clipboard. Paste it into a private message to the guest. The host can now select another drone.
3. The guest copies the entire invite, stays at the Duskers main menu, and presses **F10**. The guest does not need to edit their config or load a mission.
4. The guest can press **F10** to leave. The host can press **F9** to close the session. To reconnect or switch drones, start hosting again and send the fresh invite.

## Guest controls

| Key | Action |
| --- | --- |
| F5 / F6 | Select the previous or next known room |
| F7 | Route the assigned drone to the highlighted room |
| F8 | Cancel the drone's route |
| F4 / Shift+F4 | Request generator on / off, if equipped |
| F10 | Disconnect |

The schematic shows the boarding vessel, discovered rooms, power, fleet positions, and health. Green marks your drone and powered rooms. Amber marks your destination. The activity line shows your drone's room and movement state. The bottom line reports the last order's result. A route can be accepted and still get blocked. Ask the host to open doors within eight mission seconds.

The host can still override the drone. Orders already accepted by the game can continue after disconnect. Pausing blocks new orders. Ending the mission, losing the shared drone, or leaving the guest's main menu ends the link. A silent connection times out after ten seconds.

This build sends up to five snapshots per second and takes one order per exchange. If you press several controls between updates, only the latest order is sent. It does not stream cameras, enemies, or the terminal, and guests cannot run arbitrary commands.

## Build from this folder

Keep the DuskersAPI source checkout next to CoopPlay. Its build props locate the game and BepInEx libraries. Set `DUSKERS_GAME_DIR` to override discovery. With the .NET 10 SDK installed, run

```powershell
dotnet build -c Release
dotnet run --project tests -c Release
```

The DLL is in `bin/Release/net35`. The network tests use loopback and run without the game. To install both projects from source with the game closed, run

```powershell
dotnet build ../DuskersAPI -c Release -p:InstallMod=true
dotnet build -c Release -p:InstallMod=true
```

## Smoke test

Share a drone in a mission with two discovered rooms and a closed door between them. Have the guest route the drone to the second room. Check that the guest sees it waiting for the door. Open the door on the host, confirm the room changes on the guest, then press F8 on the guest and check for `Route cancelled`. End hosting and verify the guest returns to the menu.
