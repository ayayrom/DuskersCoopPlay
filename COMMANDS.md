# Duskers 1.205 command and upgrade coverage

The development build uses protocol 20 and requires DuskersAPI 1.1.0. The
command coverage below identifies the builds on which it was recorded.

Type `alias` in a mission to edit your local shortcuts. When a co-op campaign has no `alias.txt`, CoopPlay imports your vanilla and modded aliases. If names overlap, custom modded aliases take priority, followed by vanilla aliases and then unchanged modded defaults. Edits stay in your local campaign folder. Resuming keeps that file intact.

The game expands aliases and semicolon sequences locally. In `begin=open a1;navigate 1 2 a1; generator 2; status`, the host opens the airlock and routes both drones. Drone 2 queues its generator order until arrival. The player who typed the alias sees `status` locally. A separate `stop 2` interrupts the trip and clears that drone’s pending commands.

The lobby probe enumerates all 38 groups in the native command library, including providers that are absent from a starting fleet. Names below are case insensitive. The host resolves every shared reference in the current ship and checks the pilot revision. The network suite round-trips each order and rejects truncated requests. The abilities test also sent all 42 nonempty orders from a guest with an invalid drone selector. Only the sender saw the rejections. This checks authorization and input shape separately from the successful commands listed below.

| Native name or shortcut | Authority and form | Local game evidence |
|---|---|---|
| say | Session chat, plain text before alias expansion | Four-player message with a command separator |
| help, clear, alias, info, status, time, degauss | Local display, alias editor and diagnostics | Private output checks |
| a, d, toggle, open/close all, open/close r[x], open, close, openall, closeall | The host toggles each label in `d2 d3 d4` or `toggle d2 d3 d4` using its current state. Open and close also accept a room label or all ordinary doors. | World mixed door states, Terminal door and airlock |
| flag | Shared room list or clear | Systems |
| navigate, nav, stop | Shared drone numbers or all, room, door or home | Terminal interrupted sequence, Aliases guest `begin` and host parameterized round trip |
| dock | Shared airlock | Security redock |
| generator, gather, pickup | Shared drone number, power on/off, gather list/all, pickup all | Terminal power and gathering, Abilities pickup |
| scan, motion, stealth, shield, sonic | Shared drone number and toggles where applicable | Abilities scan, activation and deactivation |
| turret | Shared on, off or safety. Brute or legacy swarm turret | Terminal brute turret and Legacy swarm turret on/off |
| interface, shipscan, defense, survey | Shared interface, room scan, defenses and survey | Security |
| sensor, lure, probe, mine, trap, stun | Shared deploy and pickup. Trap also supports detonate | Equipment deployed all six and retrieved all five recoverable items. Native sensor retrieval always refuses |
| repair | Shared list or repair ID from the host's eligible targets | Legacy fixture listed two damaged upgrades, repaired the selected one and consumed one charge |
| teleport, pry | Shared room or adjacent door | Abilities teleport and Security pry |
| tow | Shared target drone, wreck name or equipment ID, off to release | Terminal drone tow and Security loose equipment tow |
| swap, loot | Shared numbered slots or named salvage item. Native freeform swap panel stays host-only | Terminal transfers |
| destruct | Shared drone and optional t1 through t60. Confirm before use | Abilities compared arming, cancellation and a separate host detonation with matching casualties |
| remote, power | Shared inlet room and optional on/off. Omit the room to list inlets | Abilities listing and on/off |
| reroute | Shared inlet room plus status, destination rooms or signed changes | Abilities status, disconnect and reconnect with matching grids |
| transport | Shared one drone and destination receiver or home | Transport checked a lost signal, weak signal, destination availability and a successful jump |
| cannon, overload, solder (also soder) | Shared confirmed room or door | Systems cannon hit and denied home shot, Overload and Solder |
| decontaminate | Shared contaminated room | Decontaminate waited for matching cleanup |
| coop routes, coop hazards | Local reports from shared state | Terminal compared the destination and final waypoint. Hazards compared warnings and a corrupted close after reconnect |
| exit, commandeer | Host extraction and takeover | Campaign tests |
| run, restart_same | Host native execution. Guests leave the discarded mission and apply the host's new map and fleet on reset. | Registry |
| speedboost | Passive drone upgrade, speed travels with drone state. Native command stays host-only | Registry |
| list | Local inventory and inspection | Registry |
| areasensorall, powerall, scanall, pa, sa, nr, tree, reloadalias, wtf, breakrooms, listall, radiate, killdoor, dbf, brute, swarm, bot, slime, static, show, hide, discard, drop, die, breakall, damage, breakshield | Host-only native developer commands | Registry and private damage rejection |

Ship Surveyor and Quarantine Bypass apply during discovery and boarding. Long Range Scanner affects the campaign chart. Collector recovery belongs to the host. These four passive systems have no dedicated terminal verb. The stock test installation lacks native definitions for Repair and SwarmTurret despite their command registrations. The isolated `--legacy` probe temporarily adds definitions based on Scanner and Brute Turret to exercise the game's Repair and Swarm Turret classes. These definitions exist only in the test process. The other seven ship systems appear in the table. The installed fleet, charge counts, wear, power routes, receiver availability, jump timers, targets and resulting world state travel separately from command messages.

During a private lobby host change, the new host resumes the last mission update it applied. This includes routes, approach targets, tow links, gathering progress, deployed devices, shots in flight and manual pauses. Pilots and their queues return for available drones. If the pilot left, the next connected player in line takes control. Check `coop pilots` after a transfer.

Check the recovered state before reissuing a command that was still in transit. CoopPlay avoids automatically repeating an action that may already have spent a charge. Online fleet edits stay pending until the other lobby members have received a recovery checkpoint containing the change.

CoopPlay also supplies local `coop` diagnostics and the shared `salvage` synonym for loot. Player aliases expand locally before validation. Automatic abbreviations and every combination of native parameters have not been tested. Native rejection conditions, targeting variations and every possible cooldown still need broader gameplay testing. Local tests use isolated game copies. Live online sessions with separate machines remain unverified.
