# CoopPlay 0.11.0

This is a pre-1.0 test build for Windows. Earlier builds used the labels 1.0.0 and 1.1.0. Replace those builds on every machine before connecting. Gameplay synchronization still needs testing across computers, including Steam and Epic sessions and live EOS host transfers.

Play a shared Duskers campaign with up to four operators. Everyone can manage the fleet, fly drones and use their own map and cameras. The host runs the simulation, controls travel, boarding and extraction, and owns the save.

## Install

1. Close Duskers. Install BepInEx 5 and DuskersAPI 1.0.0 for Duskers 1.205 on each machine. Use the same builds and gameplay mods. For builds without Steamworks, use the adjacent DuskersAPI checkout with the optional Steam stats check.
2. Keep one copy of the plugin at `BepInEx/plugins/CoopPlay/CoopPlay.dll`. Protocol 17 requires matching versions.
3. Launch Duskers and check F3 for both plugins. If you use a named plugin selection, enable both and restart.

For the Windows ZIP, install BepInEx 5 x86 first. Extract both folders beside `Duskers.exe`. The ZIP includes the API, profile patcher, EOS game client configuration, helper and a private x64 .NET 10 runtime. Keep the configuration private. See [EOS setup and release checks](native/README.md). Live Steam and Epic interoperability still needs verification. LAN works without the SDK.

## Connect

Choose **Online Play** at the main menu. Set your name with **N** and an optional password with **W**. Select a set password again to clear it.

- **Private online** is the default. Press **H** to host. Wait for the roster. Hosts and guests can select **Private code** or press **P** to copy the 20-character code. Dismiss the confirmation with **OK** and share the code privately. Press **J** to enter a code and join. Both players use the same password. EOS Connect uses a device identity. If the relay is unavailable, private play stops.
- **Steam invitations** are available in the private lobby when Steamworks is active. Cycle online friends with **T** and invite the selected friend with **I**. Accepting an invitation fills in the code at the main menu. Enter any password separately, then press **J** to confirm.
- **LAN / Direct** is a separate mode selected with **L**. Enter the host's reachable IPv4 address with **A** and TCP port with **P** (default 27835). Use **F5** to host or **F6** to join. The default address 127.0.0.1 works only on one machine. Use a trusted LAN or private VPN. Direct connections reveal addresses and carry unencrypted traffic, including the reconnect token.

Check the roster. The host starts a new campaign with **S** or resumes the displayed save with **R**. Use **C** to cycle saves. Back leaves the lobby. Everyone dismisses their own mission logs, prompts and reports.

## Chat and lobby controls

Choose **Chat** or press **F4** in the lobby, on the map or during boarding. In a mission type `say I found a generator in room 5`. Chat keeps the last 64 messages in order for the session. The prompt shows the latest four. Wait at least 0.75 seconds between messages. Use plain text up to 160 characters and 240 UTF-8 bytes.

In the lobby the host can press **O** to close or reopen admission and select another operator to see round-trip time or confirm removal. On a stable campaign map the host can press **F6** for the roster. Enter **O** to toggle admission or **REMOVE 2** to release seat 2, including an offline reservation. Removal blocks that EOS identity for this session. LAN has no authenticated identity to block.

### Mod developers

CoopPlay checks the game, API and protocol and compares active BepInEx plugin identifiers, versions and SHA-256 DLL fingerprints. Unknown plugins count as gameplay mods. A plugin can expose a public static string property named `CoopPlayCompatibility` on its main class. Return exactly `"cosmetic"` or `"interface"` only for purely local changes. Otherwise return a deterministic string of gameplay settings for hashing, excluding secrets and machine-specific paths. An absent or empty declaration skips settings comparison. These declarations rely on truthful plugins.

CoopPlay shares DuskersAPI inventory and usage, charges and cooldowns, story choices and objectives, multistop routes, weapon shots, door timers and microphone faults. Register matching content on every machine. For scheduled hazards, use the same IDs, parameters and registration order. A successor needs its own copy of each callback to continue running the timer.

Private mod data such as `ModItem.Data`, custom log books, delegates and arbitrary scene objects stay local. A matching mod list alone cannot guarantee that a mod's own simulation will agree. Keep gameplay decisions on the host.

## Manage the campaign

Guests browse independently by default. **F** toggles Follow Host while browsing. The crew panel shows each operator's view. Use the native Modifications, Drone Config and Ship Config screens to spend shared scrap, repair, craft, equip and store items. Guests can submit up to eight modifications per batch. Wait for the host's automatic result before sending another edit. If the fleet changed while you were editing, review the refreshed selection and retry.

Travel temporarily takes over the map. Opening boarding discards unconfirmed changes and brings everyone into the same loadout. Everyone can arrange and rename drones and edit equipment. During boarding, press **F7** for Modifications or **F8** for Ship Config. Close that panel to return to the boarding loadout. Only the host can cancel or launch. Launch closes outstanding selections, locks edits and waits for everyone to acknowledge the last loadout. Cancellation restores the previous guest view where possible. The final loadout travels with the synchronized mission start.

Each launch uses a dedicated directory under the DuskersAPI profile's `CoopPlay` folder. Keep the host's entire directory for later sessions. Return to the main menu to restore the ordinary modded profile. A completed game-over run stays on disk and leaves the resume list. Guest profiles never appear as hosted saves.

## Pilot a drone

Select an available drone to pilot it with the usual controls. Selecting an occupied drone lets you watch. Try to move it to request control. Both operators receive a terminal message and the queue advances in order. A stationary pilot keeps control. Switch drones, enter schematic view or disconnect to give up a seat or leave its queue. Other drones can be flown at the same time.

## Use the terminal

The host validates each shared command against the current mission and pilot assignments. A queued command can still fail. Successful actions are reported to the group and rejections go to the sender. Use an explicit drone number from the schematic.

| Task | Examples |
|---|---|
| Check the session | `coop`, `coop pilots`, `coop routes`, `coop hazards`, `coop net`, `coop sync` |
| Move or stop | `nav 2 r3`, `navigate 1 2 home`, `nav 2 d3`, `stop 2`, `stop all` |
| Manage doors and docking | `d1`, `open a1`, `close d1 d2`, `close all`, `dock a2` |
| Power and scan | `generator 2 on`, `generator 2 off`, `scan 1`, `motion 3 on` |
| Operate upgrades | `interface 2`, `survey`, `shipscan r4`, `defense off`, `turret 3 safety`, `shield 1 on` |
| Place and recover devices | `sensor 1`, `sensor 1 pickup`, `lure 2`, `probe 2`, `trap 1 detonate` |
| Recover supplies and wrecks | `gather 1 all`, `gather 1 list`, `tow 2 3`, `tow 2 off`, `loot 2 scan 3` |
| Ship systems | `remote r3 on`, `reroute r3 +r4 -r5`, `transport 1 home`, `cannon r5`, `overload r3`, `decontaminate r2`, `solder d2` |
| Manage targets | `flag r2 r3`, `flag clear`, `repair 2 list`, `repair 2 d4`, `destruct 2 t10` |
| Transfer equipment | `swap 2 1 3 2` exchanges drone 2 slot 1 with drone 3 slot 2. Slots start at 1. Stop both drones in the same room and turn active upgrades off first. |

Cannon, overload, solder and self-destruction request confirmation. See the [command and upgrade matrix](COMMANDS.md) for authority and test coverage.

To open an airlock exposed to vacuum, check the warning and deliberately enter `open a2 confirm` with the correct label. Opening all doors excludes airlocks and vacuum hazards. The host handles native commands outside the shared set, including extraction and operations requiring local confirmation.

### Routes, warnings and countdowns

Type `coop routes` to check automatic movement, including the destination room when known and the number of waypoints left. The host handles pathfinding and pending actions. If a transporter receiver loses its signal it disappears from the available destinations until it responds again.

`coop hazards` includes self-destruct fuses, impending door failures and corruption of the `close` command. During corruption you can still close the airlock currently attached to the boarding ship. A normal guest reconnect restores active timers. See [Recovery](#recovery) for how timers and pending events survive a host change.

The host shares mission warnings, native status icons, delayed results and multiline output. Type `coop hazards` for current threats and remaining mission seconds. The list refreshes with each world update. Pausing the host pauses the countdowns. Terminal input, help, diagnostics and rejection messages remain private.

## Recovery

A disconnected guest retries for 45 seconds. Disconnecting releases pilot assignments. A new player can join an open campaign on a stable map if an unreserved slot is available. Wait for travel, boarding, missions and extraction to finish.

On Windows private play, restart Duskers on the same EOS device, open Online Play, enter the password again if required and press **J**. The profile remembers the last private code and name in `CoopPlay/last-lobby.txt`. Keep that file private. It contains no password or reconnect token. Only the active lobby can honor a reservation. A returning operator can catch up during a mission, including when admission is closed.

If EOS selects another operator as owner, the crew reloads in new isolated profiles. The previous host keeps the last save on that machine. The new host takes over saving and rebuilds the ship from the shared boarding loadout. Keep `coopplay-journal.bin` with the new host's campaign directory to retain inherited log pages for display.

**The new host resumes from the last complete update they applied.** That update includes casualties, salvage, docking, hazards, equipment, active shots and enemy decisions. If the new host received the confirmed extraction, the crew continues through the debrief with the same transport choices and equipment wear. Everyone needs to acknowledge the report again. A reset ordered by the host instead discards the old attempt. Only the host can restart.

The handoff can lose actions still in transit. Pilot assignments, pending input, open confirmation windows and personal pauses clear during the reload. Future random choices can differ. If the successor has the boarding checkpoint but no usable mission update, the crew restarts from boarding. If the shared checkpoint is missing or invalid, resume the last hosted save in a fresh lobby. These updates live in memory. LAN recovery still uses the original host's save. Live EOS transfers remain unverified.

`coop net` shows update rate, traffic, round-trip time, reconnects and repairs. A guest can request fresh campaign and world state with `coop sync`. The same command on the host refreshes every guest. If generated rooms or identifiers disagree, check the game, API and mod builds on every computer.

During a mission, a full repair, a rejoin or 1.25 seconds without progress can trigger a shared sync pause. The host keeps sending updates and waits for connected players to apply them. The pause lasts between a quarter second and two seconds, with at least five seconds between pauses. Pilot seats stay assigned and small movement corrections continue during normal play. A pause you started yourself stays under your control.

## Development and verification

Keep a DuskersAPI checkout next to CoopPlay. Its build properties locate the game libraries. Set `DUSKERS_GAME_DIR` to override discovery. With the .NET 10 SDK, run

```powershell
dotnet build -c Release
dotnet run -c Release --project tests
dotnet run -c Release --project tests/Integration/Runner -- --four --mission
```

Use `./Package-Windows.ps1 -ClientConfig <path>` on Windows with the restricted EOS game client configuration. It builds, extracts, compares every file, and runs an offline preflight against the extracted helper. Archives and credentials stay outside Git.

The first suite uses loopback TCP and a simulated ordered packet relay without launching Duskers. It checks a 512 KiB snapshot, back pressure, dropped connections, stale edits and error handling. The integration runner launches two isolated game copies by default, or four with `--four`. It redirects each test profile, checks the vanilla save sentinel and inspects game and plugin logs. It retains failed runs under `obj/games`. Use `--keep` to retain a successful run.

Choose one scenario per invocation. The default covers the lobby. Use `--late`, `--chat`, `--migration`, `--restart`, `--loss`, `--travel`, `--galaxy`, `--gate-resume`, `--fleet`, `--resume`, `--mission`, `--motion`, `--queue`, `--world`, `--hazards`, `--systems`, `--combat`, `--equipment`, `--terminal`, `--campaign`, `--ending`, `--offline`, `--recovery`, `--catchup`, `--impaired` or `--soak`. Use `--fleet --four` to exercise four independent panels, competing purchases and forced boarding. Use `--resume` to verify a guest repair, purchase and equipment change after restarting. Add `--no-steam` to hide two optional Steam types inside the runner's disposable game copies. The catch-up test stalls a guest during play and disconnects them during extraction and travel. The impaired link uses a private loopback relay with delayed and dropped datagrams. The stability test runs for a real hour. All of these scenarios run on one machine.

The migration, process restart and host loss scenarios replace the EOS service with local ordered mailboxes and simulated membership. They run the ordinary relay transport and game code. The restart and loss tests terminate one isolated game process during a mission.

Use `--abilities` for successful guest commands and private rejection checks across every shared order. The `--security`, `--transport`, `--solder`, `--overload` and `--decontaminate` scenarios exercise separate native installations. Use `--legacy` for targeted repair and swarm turret checks with test-only upgrade definitions. Use `--transfers` for ownership changes on the map, in boarding, during a mission and in extraction. Use `--travel-loss` and `--save-loss` to interrupt the isolated host during travel and at the native save-write boundary.

For an upgrade test, set `COOP_TEST_SAVE_BUILD` to an earlier runner's `validation` directory and run `--resume`. The runner creates a campaign with the old plugin, API and probe, restarts the games with the current build and compares the saved state. Omit the variable for a same-version restart.

Use `--endurance --four` for a two-hour local check with rotating pilots, a shared order and a world comparison each minute. Use `--ten` for ten consecutive boarding and extraction cycles after a gate crossing and restart.

Use `--expedition` to cross a stargate, close all games, resume from the other side and test three generated derelicts using the game's normal generation settings.

In `--motion --four`, one observer runs at 30 FPS while the host sends around 40 updates per second. The test compares positions and headings directly, checks a collision and times each guest's correction after an injected movement error.

Use `--cameras` or `--solo-cameras` to repeat 160 view changes with the native console active in co-op or singleplayer. These checks keep the game's default rendering settings. The hour-long `--soak` test requests 60 FPS and compares the live world once a minute. Add `--fast` to any of these three tests to request 240 FPS in the test processes. The logs show the actual frame rate.

See [the checklist and verification log](PROGRESS.md) for measured results and outstanding checks. For the separate-computer check, host on one LAN address and join from a second machine. Compare the chart and boarding loadout, fly different drones, queue for one seat, force a disconnect, compare the debrief and resume from a freshly launched lobby. Record the versions, round-trip time and any divergence.
