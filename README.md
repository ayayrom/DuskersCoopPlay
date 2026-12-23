# CoopPlay 0.3.0

Play a shared Duskers campaign with up to four operators. Each player uses their own copy of the game, with its original menus, schematic, drone cameras and terminal. The host manages the campaign, runs the simulation and owns the resumable save.

## Install

1. Close Duskers. Install BepInEx 5 and [DuskersAPI](https://github.com/ayayrom/DuskersAPI) 1.0.0 for Duskers 1.205 on each machine. Use the same builds and gameplay mods.
2. Merge the release archive's `BepInEx` folder into the game directory. Keep one copy at `BepInEx/plugins/CoopPlay/CoopPlay.dll`.
3. Launch Duskers and check F3 for both plugins. If you use a named plugin selection, enable both and restart.

This is an experimental direct-connect build. Use a trusted LAN or private VPN. The password is optional and checked with a fresh challenge. Traffic, including the reconnect token, is unencrypted. The mod does not open firewall ports or provide a public server list. Protocol 8 requires matching versions.

## Connect

1. Choose **Online Play** on the main menu. Use the displayed shortcuts or the arrow keys and Enter. Edit **Name** (N), **Address** (A), **Port** (P) and **Password** (W). Select a set password again to clear it.
2. The host enters their own reachable IPv4 address and chooses **Host Lobby** (F5). Guests use that same address, TCP port and password and choose **Join Lobby** (F6). The default port is 27835. The default address `127.0.0.1` only works on the same computer.
3. Check the roster. The host chooses **Start Game** (S) for a new campaign or **Resume** (R) for the displayed save. Use **Cycle saves** (C) to see other hosted campaigns. Back leaves the lobby.
4. Read and dismiss local logs and prompts. The loading screen shows how many operators are ready. The host selects destinations, manages the fleet, prepares loadouts, boards and initiates extraction. Everyone must dismiss the mission report before returning to the map.

Each launch uses a dedicated directory under the DuskersAPI profile's `CoopPlay` folder. Keep the host's entire directory for later sessions. Return to the main menu to restore the ordinary modded profile. A completed game-over run stays on disk and leaves the resume list. Guest profiles never appear as hosted saves.

## Pilot a drone

Select an available drone to pilot it with the usual controls. Selecting an occupied drone lets you watch. Try to move it to request control. Both operators receive a terminal message and the queue advances in order. A stationary pilot keeps control. Switch drones, enter schematic view or disconnect to give up a seat or leave its queue. Other drones can be flown at the same time.

## Use the terminal

The host validates each shared command against the current mission and pilot assignments. A queued command can still fail. Successful actions are reported to the group and rejections go to the sender. Use an explicit drone number from the schematic.

| Task | Examples |
|---|---|
| Check the session | `coop`, `coop pilots`, `coop net`, `coop sync` |
| Move or stop | `nav 2 r3`, `navigate 1 2 home`, `nav 2 d3`, `stop 2`, `stop all` |
| Manage doors and docking | `d1`, `open a1`, `close d1 d2`, `close all`, `dock a2` |
| Power and scan | `generator 2 on`, `generator 2 off`, `scan 1`, `motion 3 on` |
| Operate upgrades | `interface 2`, `survey`, `shipscan r4`, `defense off`, `turret 3 safety`, `shield 1 on` |
| Place and recover devices | `sensor 1`, `sensor 1 pickup`, `lure 2`, `probe 2`, `trap 1 detonate` |
| Recover supplies and wrecks | `gather 1 all`, `gather 1 list`, `tow 2 3`, `tow 2 off`, `loot 2 scan 3` |
| Transfer equipment | `swap 2 1 3 2` exchanges drone 2 slot 1 with drone 3 slot 2. Slots start at 1. Stop both drones in the same room and turn active upgrades off first. |

To open an airlock exposed to vacuum, check the warning and deliberately enter `open a2 confirm` with the correct label. Opening all doors excludes airlocks and vacuum hazards. The host handles native commands outside the shared set, including extraction and operations requiring local confirmation.

## Recovery

A disconnected guest retries automatically for 45 seconds while the game remains open. Rejoining restores the current state and releases the previous pilot assignment. If the process closes or the host leaves, meet in a new lobby and resume the host save. A new guest cannot enter a running mission through the join screen.

`coop net` shows update rate, traffic, round-trip time, reconnects and repairs. A guest can request fresh campaign and world state with `coop sync`. The same command on the host refreshes every guest. If generated rooms or identifiers disagree, check the game, API and mod builds on every computer.

During a mission, a full repair, a rejoin or 1.25 seconds without progress can trigger a shared sync pause. The host keeps sending updates and waits for connected players to apply them. The pause lasts between a quarter second and two seconds, with at least five seconds between pauses. Pilot seats stay assigned and small movement corrections continue during normal play. A pause you started yourself stays under your control.

## Development and verification

Keep a DuskersAPI checkout next to CoopPlay. Its build properties locate the game libraries. Set `DUSKERS_GAME_DIR` to override discovery. With the .NET 10 SDK, run

```powershell
dotnet build -c Release
dotnet run -c Release --project tests
dotnet run -c Release --project tests/Integration/Runner -- --four --mission
```

The first suite uses TCP sockets without launching Duskers. The integration runner launches two isolated game copies by default, or four with `--four`. It redirects each test profile, checks the vanilla save sentinel and inspects game and plugin logs. It retains failed runs under `obj/games`. Use `--keep` to retain a successful run.

Choose one scenario per invocation. The default covers the lobby. Use `--travel`, `--galaxy`, `--gate-resume`, `--fleet`, `--resume`, `--mission`, `--motion`, `--queue`, `--world`, `--combat`, `--equipment`, `--terminal`, `--campaign`, `--ending`, `--offline`, `--recovery`, `--catchup`, `--impaired` or `--soak`. The catch-up test stalls a guest during play and disconnects them during extraction and travel. The impaired link uses a private loopback relay with delayed and dropped datagrams. The stability test runs for a real hour. All of these scenarios run on one machine.

Use `--expedition` to cross a stargate, close all games, resume from the other side and test three generated derelicts using the game's normal generation settings.

In `--motion --four`, one observer runs at 30 FPS while the host sends around 40 updates per second. The test compares positions and headings directly, checks a collision and times each guest's correction after an injected movement error.

Use `--cameras` or `--solo-cameras` to repeat 160 view changes with the native console active in co-op or singleplayer. These checks keep the game's default rendering settings. The hour-long `--soak` test requests 60 FPS and compares the live world once a minute. Add `--fast` to any of these three tests to request 240 FPS in the test processes. The logs show the actual frame rate.

See [the checklist and verification log](PROGRESS.md) for measured results and outstanding checks. For the separate-computer check, host on one LAN address and join from a second machine. Compare the chart and boarding loadout, fly different drones, queue for one seat, force a disconnect, compare the debrief and resume from a freshly launched lobby. Record the versions, round-trip time and any divergence.
