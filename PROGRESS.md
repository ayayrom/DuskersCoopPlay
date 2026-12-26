# CoopPlay — Multiplayer Progression Checklist

### Development build (protocol 28)

Use CoopPlay 0.17.2 with DuskersAPI 1.1.1 and its matching profile patcher on every PC. Protocol 27 and earlier clients cannot join.

- New campaigns use the host's previous co-op upgrade discoveries and first uses, including completed runs. Duskers chooses the starting equipment. The crew shares this progress through host transfers.
- New campaigns start with procedural ships. Saved games retain their seed and opening type. Session profiles use the installed game version for ship generation and the crew shares ship scrap limits.
- Guests can execute drone and equipment modifications. Fleet updates preserve local configuration cursors and the selected upgrade slot.
- Refreshing the modification queue and available actions uses native row highlights. A guest can keep either list focused when a fleet update arrives.
- Touched wall segments appear in both camera views for the whole crew. Pilot names follow the native schematic icon's 0.2-second refresh.
- The crew panel shows each player's screen on the campaign map and under the ship specs during boarding. Hosts can manage lobby access and confirm seat removals with F6 on the map.
- Crew colors identify shared map and loadout selections, fleet notices and manual pilots. Multiple operators can mark the same drone.
- The host can repeat a command or alias to close outstanding opening briefings. The original input runs once after the crew loads.

- Everyone can use modifications, ship configuration and drone configuration on the map. Opening a personal panel turns off Follow Host. During boarding, use F7 for modifications and F8 for the ship. The crew sees who made each change.
- The pause banner explains loading, reconnection, sync and loadout waits and names the players involved when known.
- Pilots can steer while typing a mission command. The schematic holds the pilot's seat for 1.5 seconds.
- Fuel pump indicators follow the host. Pilots can gather visible scrap stranded in open doorways.
- Shared orders in an alias travel together in one input.

- `gather all` checks for scrap again after pumping fuel. Queued orders
  wait for the gatherer to finish collecting the remaining piles.
- Swapping or looting an upgrade refreshes both drones’ equipment slots
  on the host and each guest, including slots that become empty.
- The host checks pilot ownership when accepting and running each drone order.
  Switching your own view keeps pending orders. A takeover cancels them.

### Historical 0.13.4 development build (protocol 21)

Use CoopPlay 0.13.4 on every PC. Group transport carries the pilot revision
for each passenger. Protocol 20 and earlier clients cannot join.

- Host and guest routing checks cover all 38 native command groups. See
  [command coverage](COMMANDS.md) for the forms tested during play.
- The stock aliases and eight imported examples cover drone sequencing,
  navigation, gathering, towing, security and the guest swap panel.
- Multiple rooms can share doors, multiple drones can share a destination,
  and a group transport uses a single native jump request.

### Historical 0.13.3 development build (protocol 20)

Use CoopPlay 0.13.3 on every PC. Protocol 20 carries drone sequence information
and a door toggle order. Clients using protocol 19 or earlier cannot join.

- Commands from aliases and semicolon sequences use each drone’s native queue.
  The host checks pilot ownership again when a queued command runs.
- Door and airlock shortcuts accept lists such as `d2 d3 d4`. The host checks
  each door’s state at execution time and keeps vacuum and corruption checks.

### Historical 0.13.2 development build (protocol 19)

Use the same build on every PC. Protocol 19 changes checkpoint acknowledgements,
chat history and gathering state. Clients using protocol 18 or earlier cannot join.

- Online fleet changes remain pending until each potential successor has verified
  a recovery checkpoint containing the edit. A host change can still discard an
  unconfirmed edit. The game asks the editor to check the recovered loadout.
- Full updates have a separate packet budget for the combined world, campaign,
  checkpoint, history and messages. The world limit remains 1 MiB.
- Mission recovery preserves manual pauses and pilot queues. Temporary network
  pauses expire. Chat follows the new host's history, even if another player
  saw a later message from the old host.
- Guests check enemy health and targets, upgrade cooldowns, gathered cargo and
  registered multiplayer mod state for drift. Private mod data stays local.

### Historical 0.12.0 development build (protocol 18)

Install DuskersAPI 1.1.0 and its matching profile patcher on every machine.
All operators must use the same CoopPlay build. Protocol 18 changes the
campaign and mission frames. Older clients are rejected at login.

- CoopPlay registers one simulation controller. The host supplies per-drone
  inputs and guests retain local camera, menus and pilot prediction.
- A session slot contains the native campaign and API storage. Leaving
  restores the original modded profile. Each machine chooses its own slot.
- The lobby checks declared gameplay settings and state schemas. Mods
  without an API declaration retain the legacy `CoopPlayCompatibility`
  behavior. A mod can opt in to sharing a bounded payload of gameplay state.
- Mission frames carry versioned API checkpoints for hazard schedules,
  random streams, routes, projectiles, cooldowns, timers and mod state. The new
  host binds live entities and resumes the checkpoint after rebuilding.
  Each connection reuses unchanged bytes from its last queued world frame.
  Guests with the same baseline share one calculation of changed byte ranges.
  Rejoining or resynchronizing starts with a full update. Roster updates include
  EOS reservations and edit acknowledgements whenever they change.
- The host targets 40 world updates per second. Guest input targets 60 per second
  in missions and 20 on maps and boarding screens. Fleet edits, chat and readiness
  changes can trigger an earlier send. Repeated maps reuse decoded state while
  travel, boarding and recovery checks keep running.
- Transport, pilot permissions, the boarding barrier, host selection and
  recovery policy remain in CoopPlay. A rejected checkpoint must use the
  existing recovery path. Native save files never cross the connection.
- The local save upgrade test creates a campaign with CoopPlay 0.11.0 and
  DuskersAPI 1.0.0, then resumes with the new pair and checks the ship,
  roster, inventory and resources. Back up existing saves before switching.

#### Verification with isolated Windows game copies

- With Steam bindings hidden, four players joined a password-protected LAN
  lobby and saw it close and reopen. In the simulated online test, the host
  copied a private code and three guests entered it through the join menu.
  All four reached the same mission.
- Host migration restored the active waypoint, queued stop, upgrade
  cooldown, hazard timer and a projectile that dealt damage exactly once.
- A fresh guest joining beyond a gate now receives the nursery completion
  flag before travel. This keeps ordinary ships out of the starting system's
  save data. Both two and four players completed ten generated derelicts
  with matching reports, survivors and supplies, including a return through
  the gate after the eighth ship.
- The Windows EOS helper passed the offline preflight from 32-bit Unity.
  Lobby migration and impaired connections use test transports.
  Live cross-machine play still needs separate verification.

To reproduce the return trip in PowerShell, set the seed for a fresh test host.
The second launch reads the saved host campaign. Omit `--four` for two players.

```powershell
$previousSeed = $env:COOP_TEST_SEED
try {
    $env:COOP_TEST_SEED = '610260618'
    dotnet run --project tests/Integration/Runner -c Release -- --four --ten --fast
} finally {
    $env:COOP_TEST_SEED = $previousSeed
}
```

### Historical 0.11.0 development build (protocol 17)

Every operator needs the same build. DuskersAPI remains at 1.0.0. This section describes implementation changes. Gameplay and network results further down apply to the older versions named there.

| When the host changes | State available to the new owner |
|---|---|
| Active mission | Last applied ship layout, roster, gear, discovery, salvage, Collector contents, boarding vessel and passengers, rooms, doors, devices, projectiles, enemies and orders in progress |
| Scheduled hazards | Event schedules, random streams for the native events and slime, asteroid targets, airlock stabilization, video failures, radiation and decompression progress |
| Confirmed extraction | A frozen snapshot after wear and before transport, including cargo, takeover choices, reserved fuel and scrap, plus the host's report if received |
| Campaign | Shared chart, fleet, discoveries, objectives, story queues and inherited log pages in the new host's co-op directory |
| DuskersAPI | Items, materials, usage and activation timers, registered story progress, multistop routes, weapon shots and cooldowns, door and microphone faults and matching scheduled hazards |

The new owner validates the boarding checkpoint and regenerates the scene before applying the saved mission. Input waits for the crew to load. A missing mission update falls back to boarding. A rejected campaign checkpoint requires the host's saved campaign. A same-ship restart starts a fresh epoch. A return to the map without extraction discards local mission loot.

Protocol 17 sends each guest a full copy of the additional mission state at the start of an attempt, on reconnect and on resync. Subsequent updates can reuse the previous copy or replace a changed range. The limits are 128 KiB for mission history and 256 KiB for confirmed extraction. The host also records random state for native events, enemy decisions, upgrades and other gameplay systems.

The Windows plugin and EOS helper compile in Release. No gameplay or network checks have been run for 0.11.0.

#### Open before 1.0

- [ ] Verify the new paths in gameplay, including owner loss during docking, active combat, overlapping hazards, Collector recovery, restart, takeover and extraction. The migration and loss probes now expect retained progress.
- [ ] Compare long multiplayer sessions on separate PCs, Steam and Epic builds, real EOS transfers and interruptions during travel or saving.
- [ ] Check mod-specific gameplay and presentation separately. Private mod data and callbacks remain local. Recovery drops in-flight requests, personal UI and pilot queues. Future random choices may differ. LAN still relies on the original host's save.

### Historical 0.10.0 development build (protocol 16)

The earlier 1.x labels below identify historical test builds. Gameplay verification is still open. Protocol 16 changes the mission frame format. The DuskersAPI dependency stays at 1.0.0.

#### Local gameplay checks

The integration runner uses isolated Duskers 1.205 processes on one Windows PC. The probe sets up rare events deliberately. A passing scenario covers the conditions listed in this table.

| Scenario | Observations |
|---|---|
| Four-player `--hazards` | The probe enumerated all five concrete BaseGameEvent types in the game assembly and triggered each on the host. It checked an asteroid warning and resolution, an airlock seal countdown, a pending door failure and disconnection, a corrupted close command and a radiation warning. A separate room at half speed with 10 of 60 units filled reported 100 seconds remaining. The guest recovered a deliberately removed close restriction on reconnect. Only the sender saw the rejection of `close all`. |
| Four-player `--abilities` | The players checked the teleport cooldown, self-destruct arming and cancellation. The host paused a separate three-second fuse. A guest disconnected, cleared its local fuse and recovered the exact value on reconnect. Resuming produced one host detonation, zero guest detonations and matching health and repairability. |
| `--terminal` and four-player `--mission` | The guest saw automatic navigation and the final waypoint in the correct destination room. The crew tested shared piloting and independent views. |
| Four-player `--combat` and two-player `--equipment` | Patrol and swarm targets, AI state, charge cooldown, movement, deaths and replacements matched. The equipment test resolved a 13-point hit to the deployed sensor and checked the remaining health. |
| `--transport` | A receiver stayed online while losing its signal. Both players saw the destination disappear, return with a weak signal and accept a jump after signal recovery. |
| `--world`, `--security`, `--recovery`, `--impaired`, `--campaign` and `--offline` | Two-player tests checked doors, redocking, salvage, equipment, repairs after drift, delayed and dropped traffic, three successive extraction reports and independent solo play. |

The network suite passed, including explicit rejection of protocol 9 and 15 clients. The release builds of the plugin, probe and Windows EOS helper succeeded. The two-player `--legacy` test used temporary definitions for repair and swarm turret checks.

#### Remaining work recorded for 0.10.0

- [ ] Exercise combinations of events during long missions, including simultaneous damage, delayed jumps, vent releases, fuel collection and missed updates during unpaused fuses. Compare terminal output, sound and rendering on separate PCs.
- [ ] Verify the live Steam, Epic and EOS scenarios below. The host still makes random choices and runs AI. Replicas receive decisions, targets, timers and outcomes. They cannot resume the exact simulation after losing the host. Owner changes during a mission or extraction still restore boarding.
- [ ] Check mod-specific events separately. The native event inventory test covers classes in the game assembly. The plugin manifest checks compatibility and does not serialize arbitrary mod state.

### Historical 1.1.0 Windows candidate (protocol 15)

#### Implemented

- [x] Generate transporter receivers in a stable order from the campaign seed and current ship. Earlier tests found mismatched receiver placement. Protocol 15 keeps older clients with a different layout out.
- [x] Resolve tow IDs containing spaces. Dispatch pickup and timed self-destruction once without a second drone selector. Audit chart drift before a periodic update can obscure it.
- [x] Add host-only map controls for admission and occupied or vacant reservations. A disconnected online host returns to the menu to prevent divergent saves.

#### Verified locally on Windows with Duskers 1.205

All games used isolated profiles on one PC. The LAN scenarios used loopback. The migration and restart scenarios substituted ordered local mailboxes and simulated membership for the online service. Times below measure whole scenarios, including startup.

- [x] Network tests passed, including passwords, plugin compatibility, chat history, permissions, disconnects, damaged checkpoints and an explicit protocol 9 rejection. Two isolated clients saved on the 0.5.2 Windows build and resumed on 1.1.0 twice. The final run took 22.6 s to save and 16.3 s to resume. Campaign, location, fleet, equipment, cargo and resources matched. A same-build save and restart also passed.
- [x] The four-player endurance run stayed in a single mission with rotating pilots for 7,200.17 real seconds. Each game matched 120 shared orders and 120 once-per-minute world checks. All four reported 40.1 updates per second, no resyncs and no reconnects. Peak reported RTT was 647 ms on one guest and 182 ms on the other three processes. Managed memory at the end ranged from 53 to 114 MiB. The runner completed in 7,221.9 s including startup and shutdown.
- [x] Two players crossed a stargate in 34.0 s, restarted and completed ten consecutive generated ships in 122.6 s. All ten reports matched, including a casualty on the second ship. A separate four-ship game reached native game over, matched final statistics and returned both clients to independent solo missions in 66.8 s.
- [x] Four players verified competing purchases and the sealed loadout, late joining, admission controls, all four chat locations and a mission without Steam types. Two solo and four online camera probes each completed 160 view changes per player. The slowest movement correction took 130 ms on the 30 FPS observer.
- [x] Four players saw the same hazard resolution after a pause and reconnect. Maximum deadline drift was 16.7 ms. All six devices deployed. The crew retrieved five and confirmed native rejection for the disposable sensor. Combat covered a brute, patrol bot, slime and swarm. Both views observed one shot and one hit for seven damage.
- [x] The abilities test accepted 20 guest actions including power-grid changes and rejected 41 invalid order types privately. Security, transporter, solder, overload, decontamination, cannon and terminal scenarios passed. Two temporary definitions let the native Repair and Swarm Turret classes run in the test process. A guest repaired one of two damaged upgrades with one charge and toggled the turret. See [the coverage matrix](COMMANDS.md) for the distinction between these tests and stock definitions.
- [x] With 65–135 ms added each way, the simulator dropped 57 of 1,205 segments and retransmitted 56. All 13 commands matched across two connections with two resyncs and a maximum observed RTT of 661 ms. A separate stall test preserved a manual pause and recovered across extraction and travel.
- [x] Four games changed owner four times in 68.0 s during the map, boarding, mission and extraction. The first probe missed the extraction transition by waiting for readiness. It now checks ownership during that transition. A restarted guest reclaimed its slot in 37.5 s. After the host process was killed during combat, three survivors restarted with boarding health and one save owner in 39.7 s. The initial combat setup needed to wait for the new patrol bot to initialize before firing.
- [x] Killing the host during travel (27.6 s) and just before a native save write (22.0 s) restored the exact prior fleet and balances. This test covers the write boundary. A partial disk write remains untested.
- [x] All six Windows archives were extracted and compared to staging. The 1.1.0 archive passed the x64 helper's offline forced-relay preflight from two 32-bit Unity processes and a LAN lobby test in 20.6 s. Its plugin matched the binary in the endurance test. Archive SHA-256 is `7FFE15E30A7EBA790B304ABD3FE6E108EF83AC126F70465AAAE53F6E2823EDD7`.

#### Outstanding verification

| Host | Crew | Live status |
|---|---|---|
| Steam | Steam guest | Unverified |
| Steam | Epic guest | Unverified |
| Epic | Steam guest | Unverified |
| Epic | Epic guest | Unverified |
| Steam | Mixed four players | Unverified |
| Epic | Mixed four players | Unverified |

- [ ] Test separate PCs on LAN and separate internet connections, live forced EOS relay routing, device login, private lobby codes, voluntary departure, interruption, owner reassignment and rejoining.
- [ ] Review rendered effects, sound and controls across different hardware. Verify remaining native command variations, mod configurations and event permutations. Non-Windows transport remains unverified.
**Recovery limit**

Mid-mission recovery always uses the last verified boarding loadout. The native enemy simulation cannot be reconstructed safely from the replicated state. A restart discards progress since boarding. LAN uses the original host's saved campaign.

### Historical 1.0.0 session recovery (protocol 14)

- [x] Windows helper reports authenticated session-specific identities, follows EOS owner changes and leaves the lobby on shutdown. Generation and stream checks retire old input. The current host can occupy any roster slot.
- [x] Map and boarding recovery stores the campaign, resources and destination together with a digest. Guests acknowledge snapshot versions and the final fleet revision. The promoted operator restores into a fresh profile. In-flight inputs and post-boarding outcomes are discarded on mission restart.
- [x] Four isolated games passed late admission. The first owner change stalled behind an opening log. Waiting for the log before boarding fixed the failure. Two and four games passed simulated transfers. The network suite also checked two successive transfers, removal, a closed lobby and the returning former host.
- [x] Terminating the guest process and launching a new one restored its mission and slot in 42.2 s total test time. Terminating the host left three of four games on the regenerated ship in 37.3 s total. These tests simulated EOS membership, including selection of the successor.
- [ ] Live device login, lobby owner callbacks, internet loss, transfers during travel, saving and extraction, and non-Windows transport remain unverified. The native simulation lacks a safe mid-mission resume path. Recovery uses the approved boarding fallback.

### 0.9.0 communication and admission (protocol 13)

- [x] Added ordered chat, rate limits, a 64-line history, a gameplay plugin manifest and host roster controls.
- [x] Four local game processes exchanged messages on all four screens including a terminal separator. Automated tests verified reconnect deduplication, closing and reopening, host removal, guest restrictions, gameplay mod rejection and cosmetic acceptance.
- [x] The first helper stress run stalled at frame 253. Removed the second layer of buffering on Mono's reply stream. Both packaged preflights then passed. Two independent solo runs passed.
- [ ] Live EOS removal, storefront builds and third-party plugin declarations need independent verification.

### 0.8.0 boarding and effects (protocol 12)

- [x] Boarding accepts the same versioned fleet edits as the map. F7 and F8 switch to native management panels. Launch seals a new fleet revision and waits for connected clients to apply it before boarding.
- [x] The four-player fleet run opened and closed both panels, renamed a drone from a guest, exercised competing map purchases, rejoined and cancelled, then launched with the final repair. The relay test rejects a stale acknowledgement and an edit following the lock.
- [x] Added one-shot audio and room impact cues. Two-player combat observed one patrol shot, matching health and enemy removals. Two independent solo profiles passed.
- [ ] Visual and audio fidelity on distinct cameras, physical machines and every supported device and enemy still need live verification. The headless combat test checks state and event counts.

### 0.7.0 command and upgrade coverage (protocol 11)

- [x] Added targeted repairs, ship systems, flags, room door commands, pickup and timed destruction. Added native confirmation for destructive orders and replication of ship charges, wear, power and transporter state. See [the command matrix](COMMANDS.md).
- [x] Network suite passed including serialization and truncation of every order. Two game copies verified a private rejection, confirmed cannon shot, room flag, breach and matching ammunition. Four game copies verified device deployment and recovery. Two solo profiles passed.
- [x] The lobby probe listed 38 native groups. The first factory test encountered missing definitions. The revised probe reproduced all 11 ship and 19 available drone definitions. This 1.205 fixture lists Repair and SwarmTurret in the command registry but lacks their upgrade definitions.
- [x] The first packaged-helper preflight exceeded 15 seconds. After allowing up to 35 seconds for cold startup, both offline relay checks passed. The production relay policy and deadlines are unchanged.
- [ ] Individual gameplay success and denial tests for every verb, all native variations, rendered presentation, physical LAN and EOS sessions remain open.

### 0.6.0 shared warnings (protocol 10)

- [x] Implemented native console and banner replay with severity and icon, ordered per mission. Suppress replica echoes and keep command entry and rejection local. Active timers use the host mission clock and appear in `coop hazards`.
- [x] Locally verified the network suite, two-player terminal (16 shared results, one private denial), solo profiles, and four-player world state including vacuum, radiation, security, salvage and docking. The initial hazard fixture timed out in a nursery where the game suppresses random events. It now advances the injected asteroid through its native update in that system.
- [x] Two local players reproduced the same warning, multiline response, pause, reconnect and asteroid resolution. Four local players also checked seal failure and ship signal loss and restoration. Maximum observed deadline drift was 16.1 ms at 0.75 speed on one PC. This measures a simulation deadline, not physical LAN latency.
- [x] Windows archive extracted and compared against staging. Two 32-bit players passed the bundled x64 helper's offline forced-relay check and reached the map.
- [ ] Separate machines, live EOS, storefront combinations and exhaustive random-event permutations remain unverified. The native test injects events and checks the console sink. It does not measure rendered icon placement or sound.

**0.5.2** lets hosts and guests select the private code or press **P** to copy it. The two-player lobby test used a simulated clipboard to check the native success and failure dialogs, retry, and return to the same lobby. Both players passed the EOS preflight and reached the same campaign map over LAN.

**0.5.1 development build** adds shared fleet transactions, independent views, protocol 9, a separate LAN mode, a native EOS bridge and optional Steam invitations. Local tests cover the game controls, simultaneous purchases, boarding, recovery, saves and a simulated relay. The [native release checks](native/README.md) remain open.

### Local checks for 0.5.1

- The .NET 3.5 Release build and the network suite passed. The simulated relay delivered a 512 KiB snapshot across more than 470 fragments, retried under back pressure and resumed boarding. The Steam callback test used a fake Steamworks binding.
- `--fleet --four` opened three different guest panels while the host stayed on the map. The host rolled back an unaffordable batch. Three competing purchases spent eight scrap once. A guest swapped a drone, reconnected during mandatory boarding and returned to the original panel on cancellation. Deployment matched on all four games.
- `--resume` restored a guest repair, crafted generator and equipped scanner after closing and reopening both games. Travel, galaxy, queue, recovery, catch-up, impaired link and offline scenarios passed. The four-player camera run completed 160 switches per player.
- `--mission --four --no-steam` passed with two Steam types hidden in disposable copies. The Windows fixture is 32-bit.
- The x64 Windows helper built against EOS C# SDK 1.20.1.3. With `--eos-check --four --no-steam`, each 32-bit Unity process started its own helper, initialized the native SDK, verified forced relays and exchanged 257 full-size packets plus a close over its pipes. The LAN lobby and `--fleet` runs passed with four players, including concurrent crafting, forced boarding, rejoin, cancellation and mission launch. Device login, live relay traffic, storefront invitations and the non-Windows C bridge still require verification.

**Historical 0.3.0 status** — 99 of 100 checklist items have multiplayer or solo regression evidence on one PC. The two-computer session and LAN measurement remain open. Two earlier builds completed the hour-long test. The release build reached 59 full minutes before shutdown. See the [release checks](#release-checks-for-030) for conditions and limits.

## Goal

Deliver a fully synchronized Duskers campaign using the original game interface, with independent browsing, host-controlled travel, shared missions, independent cameras and cooperative drone piloting.

## Phase 1 — Online lobby

- [x] Native Online Play main menu option.
- [x] Native Host Lobby and Join Lobby screens.
- [x] Direct IP connections.
- [x] Optional password protection.
- [x] Synchronized player roster.
- [x] Four-player capacity.
- [x] Host-only Start Game.
- [x] Connection and loading indicators.

## Phase 2 — Shared campaign

- [x] Distribute the host's universe seed.
- [x] Automatically start the campaign for everyone.
- [x] Wait for all players to finish loading.
- [x] Synchronize universes, systems and ships.
- [x] Synchronize starting resources, drones and equipment.
- [x] Maintain separate multiplayer saves.

## Phase 3 — Independent navigation

- [x] Browse the universe, systems and ships independently.
- [x] Allow guests to follow host navigation.
- [x] Keep travel host-only.
- [x] Apply shared fleet changes through host-validated requests.
- [x] Synchronize fuel consumption and campaign time.
- [x] Prevent guests from bypassing navigation restrictions.

## Phase 4 — Shared boarding

- [x] Host-only boarding initiation.
- [x] Synchronize boarding preparation and loadouts.
- [x] Load identical ship layouts.
- [x] Synchronize initial enemies and environmental conditions.
- [x] Wait for every player to finish loading.
- [x] Start the mission simultaneously.

## Phase 5 — Shared drone control

### Basic controls

- [x] Every player can pilot any available drone.
- [x] Independent cameras and drone selection.
- [x] Synchronize movement, rotation, velocity and collisions.
- [x] Synchronize automatic navigation.
- [x] Allow simultaneous piloting of different drones.

### Pilot queue and automatic handoff

- [x] Assign one active pilot per drone.
- [x] Allow other players to observe an occupied drone.
- [x] Queue players who attempt to pilot an occupied drone.
- [x] Notify the current pilot when someone requests control.
- [x] Notify the requester that they are queued.
- [x] Preserve the current pilot's control while they remain in drone view.
- [x] Automatically release control when the pilot enters top-down schematic view, switches drones or disconnects.
- [x] Automatically transfer control to the next queued player.
- [x] Process multiple requests in first-come, first-served order.
- [x] Remove queued players who disconnect or leave that drone's view.
- [x] Prevent duplicate requests and notification spam.
- [x] Synchronize pilot assignments across all clients.

**Current pilot notification**

```text
> Alex is waiting to pilot Drone 2.
```

**Queued player notification**

```text
> Drone 2 is currently piloted by Sam.
> Waiting for control... [Queue position: 1]
```

**Automatic handoff notification**

```text
> Drone 2 control acquired.
```

There are no acceptance prompts, forced takeovers or inactivity timers. The current pilot can remain stationary without losing control.

| Action | Result |
|---|---|
| Player selects an available drone | Gains control silently |
| Player observes an occupied drone | Spectates |
| Player attempts to move an occupied drone | Joins the queue |
| Current pilot stops moving | Retains control |
| Current pilot enters schematic view | Next queued player gains control after 1.5 seconds unless the pilot returns |
| Current pilot switches drones | Next queued player gains control |
| Current pilot disconnects | Next queued player gains control |
| No players are queued upon release | Drone becomes available |

## Phase 6 — Complete world synchronization

- [x] Drone positions, rotation and velocity.
- [x] Drone health, damage and destruction.
- [x] Upgrades and cooldowns.
- [x] Doors and airlocks.
- [x] Room discovery and visibility.
- [x] Generators and power distribution.
- [x] Enemy movement, spawning, attacks and deaths.
- [x] Turrets and security systems.
- [x] Radiation, vacuum and environmental hazards.
- [x] Scrap, fuel and salvage.
- [x] Inventory and equipment transfers.
- [x] Mission clock and pause state.
- [x] Story events and objectives.

## Phase 7 — Shared terminal

- [x] Native terminal access for every player.
- [x] Synchronized navigation commands.
- [x] Synchronized door and airlock commands.
- [x] Synchronized upgrade commands.
- [x] Synchronized gathering, towing and salvage.
- [x] Host validation of gameplay commands.
- [x] Respect active pilot assignments for movement commands.
- [x] Prevent duplicate command execution.
- [x] Synchronize relevant command results.

## Phase 8 — Extraction and campaign persistence

- [x] Host-only extraction.
- [x] Simultaneous mission completion.
- [x] Identical mission results.
- [x] Synchronize recovered resources and casualties.
- [x] Synchronize repairs, upgrades and fleet management.
- [x] Return everyone to the same campaign map.
- [x] Preserve all campaign changes when traveling to the next ship.
- [x] Host-authoritative campaign saves.
- [x] Multiplayer campaign resumption.

## Phase 9 — Network precision and reliability

- [x] Host-authoritative gameplay simulation.
- [x] Persistent network identifiers for gameplay entities.
- [x] Numbered input requests and simulation ticks.
- [x] Host-managed pilot queues and ownership changes.
- [x] Movement prediction and interpolation.
- [x] Authoritative position correction.
- [x] Reliable gameplay event delivery.
- [x] Reject stale inputs following pilot handoffs.
- [x] Automatic desynchronization detection.
- [x] Full world-state resynchronization.
- [x] Reconnection support.
- [x] Network diagnostics.

| Performance metric | Target |
|---|---|
| State updates | 30–60 Hz |
| Movement convergence | Within 250 ms on LAN |
| Simultaneous pilots per drone | 1 |
| Duplicate gameplay events | Zero |
| Persistent desynchronization | Zero |
| Continuous stability test | 60 minutes |

## Phase 10 — Acceptance testing

- [ ] Two-player session on separate computers.
- [x] Four-player session.
- [x] Unauthorized guest navigation attempts.
- [x] Simultaneous drone movement.
- [x] Three players queued for the same drone.
- [x] Automatic handoff through schematic view.
- [x] Automatic handoff following disconnection.
- [x] Stationary pilot retains control.
- [x] Combat and environmental synchronization.
- [x] High latency, jitter and packet loss.
- [x] Three consecutive synchronized missions.
- [x] Save and resume a shared campaign.
- [x] Complete an entire multiplayer campaign.
- [x] Verify singleplayer remains unaffected.

## Development rules

- Maintain this checklist in `CoopPlay/PROGRESS.md`.
- Use the original Duskers rendering and interface throughout.
- Implement networking foundations alongside each phase.
- Extend the network protocol with typed pilot requests, queue updates, ownership changes and authoritative world events.
- Make a local Git commit for every completed code change.
- Mark gameplay features complete only after multiplayer verification.

**Starting baseline** — Version 0.2.1 passed lobby and transport tests. Its gameplay synchronization was partial and required in-game verification.

**Definition of completion:** Multiple players can progress through an entire shared campaign, cooperate through drone piloting, experience identical gameplay outcomes and continue between ships without permanent desynchronization.

## Verification log

Checked items beyond the 0.2.1 baseline require multiplayer evidence. Each game test uses isolated Duskers 1.205 processes on one Windows PC unless otherwise stated. These runs do not establish cross-computer results.

### Release checks for 0.3.0

The release DLL was built from `9b055d3` for protocol 8, BepInEx 5 and DuskersAPI 1.0.0. Its SHA-256 is `FC014B5C5B4186DEFB094E77B6174AB714900BE615BEBE299EEF508868FBE874`. The integration runner checks the game and plugin logs, save isolation and each process's exit status. The host generates the campaign. The test driver supplies inputs, dismisses dialogs and sets up the conditions noted below.

| Measure | Observation |
|---|---|
| Motion convergence | Across two four-player tests of the release DLL, the three local guests corrected injected position and heading errors in 54.4–156.1 ms. The observer at 30.1 FPS took 111.6 and 156.1 ms. The 250 ms LAN target still needs a separate-computer check. |
| Control and command ordering | Four players shared three drones with one pilot per drone. Three requests for a single seat transferred in order. The terminal run delivered 16 shared results per player and one private rejection. |
| Delayed and lost traffic | The relay delayed each direction by 65–135 ms and dropped 208 of 4,503 segments, then retransmitted all 208. Each game saw one recovery pause and 13 results. The reconnecting guest's one-second sample dropped to 15.8 updates/s while the host remained at 40.6 updates/s. |
| Recovery | Injected health, position, equipment, room, chart and objective changes converged. A stalled guest triggered a two-second pause, then caught up after missing extraction and travel. The host also recovered a stall before the guest applied its first update on the next ship. |
| Campaign continuity | Tested a fresh launch, gate travel, a restart, three generated ships, shared losses and extraction. The campaign completion check used a deliberate fleet loss on the fourth ship. All four games showed the same native defeat report on day six and returned to solo play. Full story exploration remains untested. |
| Continuous play | On the release DLL, four games averaged 40.0 Hz for 59 full minutes and 39.9 Hz for 27 full minutes in a separate high-frame-rate test. Neither run completed the hour. |

All 22 short integration scenarios passed with this DLL across 25 launches and 96 isolated game processes. The three restart scenarios each launch the games twice. The terminal and camera tests were also repeated after changes to their test inputs and assertions.

### Stability investigation

Two four-player tests on earlier builds reached 3,600 real seconds. The normal run on `3519be5` averaged 38.9 updates/s at 60.2 FPS. The fast run on `4498965` averaged 40.0 updates/s at 244.2 FPS. Each game recorded 60 shared results, 60 successful world comparisons, zero resyncs and zero reconnects. The probe rotated pilots every minute, turned the drones and compared pilot queues, drone positions, headings, health and equipment, rooms and doors.

Windows shut down during the two release tests on `9b055d3`. The last complete minutes were 59 at 60.3 FPS and 27 at 244.1–244.3 FPS. All four games in each session reported zero resyncs. A separate check of the saved pilot, drone, room and door samples found all 522 groups matched across the four games. The two partial durations cannot establish an uninterrupted hour.

Two earlier headless runs on development builds ended in native Unity access violations after 4 and 39 complete minutes. The first stack included text mesh generation. The second had no managed stack trace. Neither run had reported a sync repair when it failed. The cause remains unknown. The test-only frame rate settings have no effect on normal play.

Three runs using the original test reader stopped when Windows denied access to a comparison file. In each case, the saved samples from all four games matched byte for byte. The test reader now shares access during file publication and retries brief I/O failures. A mismatch still fails immediately. Interrupted runs do not count toward the hour.

### Scenario evidence

- `dotnet run -c Release --project tests/Integration/Runner -- --four` opened the native menus in four games, entered the address, port, player names and masked password, verified the roster and host-only start, and reached the same initial system and ship for all four players. Each player used a separate CoopPlay profile and preserved the original test save.

- `--four --mission` delayed one guest's map and mission acknowledgements, checked native boarding permissions, matched room and door coordinates, then exercised four independent cameras, three waiters, queue notices, idle control, handoffs by schematic, disconnect and switch, and automatic rejoin. Two simultaneous pilots reached matching positions across four games. The probe supplies directional buttons to the mod and uses the native drone movement loop. It dismisses story screens for unattended runs.
- Socket tests check the 40 Hz schedule with a synthetic clock, request a full snapshot and exercise stale controls, numbered commands, seat revisions and reconnect authentication. These tests alone do not establish LAN latency or 60-minute stability.

- `--travel` and `--travel --four` exercised guest map, travel and boarding attempts, then compared host selection on all three map levels, a local trip, a system jump, ship IDs and names, elapsed days and fuel. A second route checked a host-renamed stargate and two randomly named trade posts.

- `--fleet` and `--fleet --four` compared the entire typed fleet snapshot and balances on arrival and after a host refit. The tests checked guest restrictions, ship hardware, a spare scanner, sensor charges and wear, a reserve slot, renaming, a last-moment repair and the persistent IDs and equipment of both deployed drones. The runner also rejects exceptions in Unity logs.

- `--resume` ran two separate launches of both games. The host refitted the fleet and traveled to a second ship. Only the host could resume the saved campaign. The fresh guest matched the seed, galaxy, system, dock, renamed mothership, days, fuel, scrap, reserve drone, damage, item IDs, charges, use counts and cargo.

- `--campaign` and `--campaign --four` boarded and extracted from three successive derelicts, compared the real statistics window, change list, stranded drone IDs, inventory, damage and balances, and returned to the same map after each. Each run collected a placed scrap pile and added jump fuel through the host gatherer. The second mission deliberately stranded a disabled drone. In the four-player run all three other clients waited for the slow summary reader.

- `--motion --four` detected a native impact from a remote pilot, measured a peak speed of 2.4 in all games, verified observer interpolation and local prediction, and corrected an injected position and angle error on the guests in 115–124 ms on loopback. `--queue` removed both a schematic viewer and a disconnected waiter, reconnected without reinstating the queue entry, rejected movement under the old revision for 35 ticks, then accepted fresh input. `--mission --four` and `--campaign --four` passed with the new movement code.

- `--world` and `--world --four` boarded a generated ship with 15 rooms, 27 doors, four terminals, four defenses and a pump. The games matched generator connections, door and airlock state, discovery, scanning, sensor failures, security controls, a damaged and repaired gun, pressure loss, sealing, radiation cleanup, drone damage, revival and destruction, and a pause at 123 seconds. The four-player run also verified fuel extraction, scrap, a spawned salvage drone, scanner identity and cooldown after transfer, and redocking at A3. The probe sets generation rules and the host drives these actions. Terminal input and live combat are separate tests.

- `--combat` and two `--combat --four` runs checked a host-only brute and sensor and radiation flags before mission readiness, spawned a patrol, slime and three-member swarm, blocked guest damage and spawns, and observed one projectile and a single seven-point hit. The games matched slime hibernation, enemy death, removal, replacement and the new patrol's position after native navigation. A socket test delivered 140 alternating combat events in order to three guests, with no duplicates after reconnect.

- `--terminal --four` matched 16 native console results across all four processes. The host rejected a spectator's route privately. Guest commands opened and closed the bay, navigated, powered and disconnected a generator, gathered scrap, towed and released a disabled drone, looted and swapped a scanner, opened a door by label and interrupted a route. Two different players armed and disarmed the turret. Socket checks rejected a repeated sequence and an unauthorized swap.

- `--galaxy` compared a renamed galaxy and star system, the host's chart and visit history, a completed objective in the native viewer and the number of unfiled ship logs. A guest gate attempt was blocked. Both players crossed to the same galaxy and matched the chart, fleet, balances and objective there. The headless probe skips the gate screenshot animation.
- `--equipment` compared the identity and state of loose ship hardware and a dropped scanner. A guest deployed a sensor, trap, probe, lure, mine and stun bomb. Both processes observed damage, a disconnection, charge changes, a recovered trap and a replacement with a fresh ID.
- `--recovery` and `--impaired` verified the native loading indicator and ship briefing, session and pilot diagnostics, automatic and manual full updates, recovery of corrupted position, health, drone and equipment IDs and room state, and a reconnect after host damage. All 13 console results appeared once per player. In the impaired run the relay delayed each direction by 65–135 ms, dropped 48 of 1,071 segments and retransmitted all 48. The guest measured up to 483 ms RTT. A separate TCP test delivered 1,024 sequenced combat events in order without replay.
- `--offline` played independent campaigns in two processes with seeds 32711 and 32712. Both used their usual modded profile and exercised navigation, boarding, damage, terminal commands, pause, extraction and return to the map.

- `--ending` started a two-player campaign, extracted from three ships and deliberately disabled the remaining fleet on a fourth. The game declared defeat and both players saw the same final report on day six. This was a native game-over run, without a custom victory rule or a full search for every story log. In those same processes the probe checked that the ordinary profile was restored, the completed game had left the resume list and both players could complete new solo missions without any online controls or network connection.

- `--gate-resume` repeated the gate trip, closed both processes, selected the native Resume entry on the host and compared the objective, chart, docking location, drone and equipment IDs, days and fuel with the previous arrival.
- With sync pauses enabled, `--recovery` and `--impaired` passed with two and four players. The four-player impaired run dropped 187 of 3,870 datagrams. The relay retried 186 before the connections closed. Each player recorded one pause, an unchanged mission clock during the repair, the same active pilot and 13 results. A TCP test withheld applied-state acknowledgements, verified a two-second maximum, flooded repair requests during cooldown and checked that a manual pause kept precedence.

- `--ending --four` verified the complete game-over and profile restoration sequence on all four players. Each process entered its own solo mission and extracted successfully.

- `--catchup` and `--catchup --four` kept one guest's connection live while blocking application of host updates. The host paused the mission for 2.00 seconds and respected an existing manual pause when another refresh arrived. That guest then disconnected through extraction and a trip to a new derelict. On reconnect the players matched the fleet, balances, damage and next ship's briefing.

- The updated `--gate-resume` and `--gate-resume --four` tests deliberately changed each guest's galaxy and system names, waited for a repair, then independently cleared an objective. Each guest detected both changes and recovered before the host crossed the gate. All players matched again after a fresh launch.

- `--expedition` and `--expedition --four` resumed a gate arrival, then boarded and extracted from three ordinary procedural derelicts. The test supplies fuel, places recoverable scrap, adds jump fuel to the host's gatherer and strands a disabled drone. The game generates the ships and their enemies. The two-player run included a 17-room ship with 31 doors and 52 enemies. The four-player run crossed multiple systems and finished on day 109 with identical reports, two remaining drones and matching resources.

- The extended `--catchup` and `--catchup --four` checks blocked the returning guest just after the next briefing, before the first live update could be applied. The host issued one recovery pause. Every game resumed with the same ship, briefing and drone health. Socket tests also verified that normal loading time is excluded and interrupting a recovery pause preserves the cooldown.

- `--cameras --four` and `--solo-cameras --four` each performed 160 view changes per game while issuing console commands. Four local games passed at their default rate near 60 FPS and again with `--fast` at 237–245 FPS. Unity 5.3.4 selected the null renderer in batch mode. These checks inspect native view selection, ownership and console state. They do not inspect rendered pixels.

- On the initial mixed-rate `--motion --four` run, the slow observer was still 85.8 degrees behind after a turn. Advancing interpolation to the arrival time of each packet fixed this. Two repeats measured 30.1 FPS on the slow observer, zero heading error after the turn, and corrections in 84.1 and 122.1 ms after a separate injected error. The tests now compare raw coordinates and headings and start timing without an artificial ten-frame wait. The four-player handoff test records each player's observation before the next disconnect.

- One generated ship had an extra scrap pile within reach of the gatherer. The terminal test now adds two piles and records the IDs of every eligible pile under the drone. Each player must see those piles in the room before gathering and exactly those IDs in the gatherer afterward. All 14 games across one two-player and three four-player repeats matched, with 16 shared command results per game and one private rejection per session.

- Final four-player repeats of `--world`, `--catchup` and `--impaired` passed. The stalled guest recovered after 2.00 seconds of shared pause, kept the host's manual pause intact and rejoined the next ship. The delayed link recorded 188 losses in 3,918 segments and 187 retransmissions before the test connections closed. All players saw one shared pause and 13 command results. The reconnecting guest measured 26.0 updates/s during recovery and the host measured 40.9.

### Local implementation history

| Area | Commits |
|---|---|
| Approved checklist and native lobby tests | `91bbc2f`, `dd0df3c` |
| Pilots, queues, transport and loading | `2ed9357`, `4a6223a` |
| Navigation, fleet, shared saves and extraction | `7911b9a`, `2c3270b`, `7566d3b`, `8f095be` |
| Motion, world state, combat and terminal | `c3efe3b`, `717da06`, `634d9d5`, `b0d6c86` |
| Campaign history, equipment, endings, drift checks and expeditions | `bcce4a6`, `e884670`, `3519be5`, `d545670` |
| First-update recovery, motion at different frame rates and stability checks | `4498965`, `9b055d3` |
| Multiplayer test timing, shared file access and exact scrap pickups | `3334c45` |
