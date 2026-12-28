# Duskers 1.205 command and upgrade coverage

The development build uses protocol 30 and requires DuskersAPI 2.2.0 or newer. The
command coverage below identifies the builds on which it was recorded.

The crew panel appears on the left of the system, galaxy and universe maps and below the ship specs during boarding. It shows each operator's screen. The arrow marks you and [H] marks the host.

Each seat has a color that stays with it through host changes. Map pins show the seat number. In boarding and drone configuration, move the mouse over a drone or use the keyboard to mark it. Colored segments along the frame show everyone pointing at the same slot. Ship equipment, inventory, modifications and swap selections appear when you can see the corresponding panel. Your selection stays independent.

On the mission schematic, the colored name beside a drone identifies its pilot and moves with the icon at each native refresh. Spectators and queued operators get the marker when they take control. The seat colors are pink, lemon yellow, violet and mint.

An asterisk on a drone's name means it is under automatic control. The asterisk can remain after arrival until you steer manually. Each player's camera determines which movement, equipment and warning sounds they hear.

When a drone touches a wall, everyone sees the same explored segments in the schematic and drone views. Approaching a doorway changes its dotted outline to a solid one for the whole crew.

On the map, press F to follow the host or stop following. Closing a configuration window opened by Follow Host returns you to independent browsing.

The guest confirms the game's workshop warnings before the queue reaches the host. You can scrap a mounted upgrade even when cargo is full. The host's cargo limit follows the fleet through resynchronization.

When browsing independently, you can preview a scanned system without moving the crew's ship. The numbers on a guest's preview are provisional until the host opens that system.

The host names constellations and records Super-Predator scans. Guests can browse systems independently without advancing the objective. Constellation names and their member galaxies survive a gate jump and a change of host.

When you follow the host into a trading post, you can browse its stock while the host buys and sells. Both sides of a trade update together. The crew keeps the post’s remaining fuel and equipment after a reload, a gate jump or a change of host.

The host sets difficulty in the pause menu under Options. New guests use the campaign’s rules, including current upgrade wear, environmental hazards and soft resets. The Easy First Galaxy setting takes effect on a new universe. Changing it leaves the current universe intact.

After a signal failure, the repair stays available even when the picture returns. The crew can spend seven scrap to repair a drone camera or twenty to repair the ship’s schematic. A successful repair updates the shared balance and removes that repair from everyone’s menu.

Hosts can press F6 on the map to check seats, screens and ping. Press O to close or reopen the lobby, or Esc to go back. Select a bracketed seat number to remove a guest or release a reservation. The confirmation defaults to No.

Press F4 in the lobby, on the map or during boarding to read crew chat. Enter sends a message and Esc cancels it.

If a guest is still reading the opening briefing, the host can repeat the same mission command to close the briefing. For an alias such as `begin`, type `begin` again. CoopPlay submits the original line once everyone has loaded. A different command prompts again.

You can steer with the arrow keys while typing a mission command. Switching to the schematic holds your drone for 1.5 seconds. Return to the same drone within that time to keep control. Switching directly to another drone releases the first one immediately. Only queued pilots see a control acquisition message.

Use `gather` over visible scrap in an open doorway. In a corridor, `gather all` uses the same pickup behavior and collects overlapping piles. In a room it still searches the room and collects fuel and scrap.

Steering on the way to a pump cancels the approach and its queued follow-ups. Once pumping starts, use `stop 1` to interrupt drone 1. Fuel already collected stays aboard the drone. The pump remains available if fuel is left.

Type `alias` in a mission to edit your local shortcuts. DuskersAPI imports vanilla aliases into your modded solo profile at startup, even without CoopPlay. New and resumed co-op campaigns inherit those shortcuts and your solo edits. New aliases and updates to unchanged imports carry over automatically. Custom definitions in the current profile take priority over imports, which take priority over stock defaults. Co-op edits stay in the local campaign. The vanilla file stays untouched.

The game expands aliases and semicolon sequences locally. Co-op sends the shared orders together and uses each drone’s own queue. In `begin=open a1;navigate 1 2 a1; generator 2; status`, the host opens the airlock and routes both drones. Drone 2 waits until it arrives to run its generator. The player who typed the alias sees `status` locally.

You can switch between the schematic and your drone’s camera while it travels. A separate `stop 2` interrupts the trip and clears that drone’s pending commands. Another pilot taking control or the issuing player disconnecting invalidates that player’s queued orders for the drone.

The stock `end` alias returns drones to the boarding vessel and skips empty fleet slots. The isolated tests also import eight custom shortcuts. `gen`, `ga`, `see` and `int` follow navigation with an upgrade action. `drag` tows a disabled drone home, `st` opens and closes an airlock before activating stealth, `def` switches defenses, and `sw` opens the swap window. These extra aliases are test examples. Players keep their own definitions.

The world probe checks command routing on both players against all 38 groups in the installed library, including providers absent from a starting fleet. It checks a representative form for each non-developer name. Names are case insensitive. The host checks the pilot revision for each affected drone. The network suite round-trips each order and rejects truncated requests. The abilities test sent all 42 nonempty orders from a guest with an invalid drone selector. Only the sender saw the rejections. The table distinguishes routing checks from actions tested in a mission.

| Native name or shortcut | Authority and form | Local game evidence |
|---|---|---|
| say | Session chat, plain text before alias expansion | Four-player message with a command separator |
| help, clear, alias, info, status, time, degauss | Local display, alias editor and diagnostics | Private output checks |
| a, d, toggle, open/close all, open/close r[x], open, close, openall, closeall | The host toggles each label in `d2 d3 d4` using its current state. Room lists such as `close r2 r3` count a shared door once. Closing a room seals its airlocks. Opening a room can open the docked airlock and skips doors exposed to vacuum. | World mixed door states and room routing, Terminal door and airlock |
| flag | Shared room list or `flag clear`. Short forms from `flag c` through `flag clea` also clear all flags. | Systems, World |
| navigate, nav, stop | Specify a room, door, `home` (also `h`, `ho` or `hom`) or another drone. `navigate 1 2 3` sends 1 and 2 to drone 3. In drone view, `navigate 2` calls 2 to the selected drone. | Terminal interrupted sequence, Aliases `begin`, `end`, abbreviated rendezvous and round trip |
| dock | Shared airlock | Security redock |
| generator, gather, pickup | Shared drone number, power on/off, gather list/all, pickup all | Terminal power and gathering, World fuel followed by scrap and a queued cargo list, Abilities pickup |
| scan, motion, stealth, shield, sonic | Shared drone number and toggles where applicable | Abilities scan, activation and deactivation |
| turret | Shared on, off or safety. Brute or legacy swarm turret | Terminal brute turret and Legacy swarm turret on/off |
| interface, shipscan, defense, survey | Shared interface, room scan, defenses and survey. A broken terminal reports its refusal to the issuing player. Pending interface orders retain `on`, `off` or `list` through a host change. | Security |
| sensor, lure, probe, mine, trap, stun | Supports explicit `drop`, pickup by type and `trap boom`. In schematic view, unnumbered `trap boom` targets trap carriers subject to pilot permissions. | Equipment deployed six, recovered five and detonated a replacement trap. Native sensor retrieval always refuses |
| repair | One eligible item is repaired directly. Multiple items produce a list. A repair ID selects one, and `repair all` checks available charges. | Legacy fixture listed two damaged upgrades, repaired one by ID and the remaining one with all |
| teleport, pry | Shared room or adjacent door | Abilities teleport and Security pry |
| tow | Use a drone number, wreck name or equipment ID, including spaces. A unique prefix works in the pilot's room. For example, `tow 3 Remote Power_2` drives drone 3 to the module and attaches it. Use `tow 3 off` to release it. | Terminal drone tow, Security equipment tow and Gather Approach host transfer |
| swap, loot | Use `swap` from drone view to open the local window, or supply upgrade names and an optional target. Guest selections send numbered slots for host validation. Loot accepts an upgrade name or a unique prefix such as `sca` for `scan`. | Terminal transfers, Aliases guest panel exchange and named reversal |
| destruct | Shared drone and optional t1 through t60. Defaults to three seconds. Confirm before arming. Repeat while armed to cancel immediately. | Abilities compared arming, cancellation and a separate host detonation with matching casualties |
| remote, power | Shared inlet room and optional on/off. Omit the room to list inlets | Abilities listing and on/off |
| reroute | Shared inlet room plus status, destination rooms or signed changes | Abilities status, disconnect and reconnect with matching grids |
| transport | List signals with `transport`. Specify one or more fleet drones or all, then a receiver room, home or another drone. The host checks every passenger before a group jump. | Transport checked signal loss, recovery, a two-drone jump and `transport all home` |
| cannon, overload, solder (also soder) | Shared confirmed room or door | Systems cannon hit and denied home shot, Overload and Solder |
| decontaminate | Shared contaminated room | Decontaminate waited for matching cleanup |
| coop routes, coop hazards | Local reports from shared state | Terminal compared the destination and final waypoint. Hazards compared warnings and a corrupted close after reconnect |
| exit, commandeer | The host confirms extraction or a ship takeover. The mission clock stops for the crew during the Fleet Full warning. Declining keeps the original ship and allows a retry. The crew shares the report, hulls and cargo. | Campaign, Collector, Collector Breach, Takeover, Takeover Late, Takeover Full and Takeover Cancel |
| run, restart_same | Host native execution. Guests leave the discarded mission and apply the host's new map and fleet on reset. | Registry, mission restart and campaign reset |
| speedboost | Passive drone upgrade, speed travels with drone state. Native command stays host-only | Registry |
| list | Local inventory and inspection | Registry |
| areasensorall, powerall, scanall, pa, sa, nr, tree, reloadalias, wtf, breakrooms, listall, radiate, killdoor, dbf, brute, swarm, bot, slime, static, show, hide, discard, drop, die, breakall, damage, breakshield | Host-only native developer commands | Registry and private damage rejection |

Ship Surveyor and Quarantine Bypass apply during discovery and boarding. Long Range Scanner affects the campaign chart. The host rolls for Collector recovery after an airlock ejection or a hull breach. Recovered drones, scrap, probes and deployed equipment stay with the crew through a host change. Repeating `exit` after a warning credits each item once. These four passive systems have no dedicated terminal verb.

The stock test installation lacks native definitions for Repair and SwarmTurret despite their command registrations. The isolated `--legacy` probe temporarily adds definitions based on Scanner and Brute Turret to exercise the game's Repair and Swarm Turret classes. These definitions exist only in the test process. The other seven ship systems appear in the table. The installed fleet, charge counts, wear, power routes, receiver availability, jump timers, targets and resulting world state travel separately from command messages.

During a private lobby host change, the new host resumes the last mission update it applied. This includes routes, approach targets, tow links, gathering progress, deployed devices, shots in flight and manual pauses. Accepted follow-up orders stay with the drone while the issuing player remains connected and authorized. If the pilot left, the next connected player in line takes control. Check `coop pilots` after a transfer.

Check the recovered state before reissuing a command that was still in transit. CoopPlay avoids automatically repeating an action that may already have spent a charge. Online fleet edits stay pending until the other lobby members have received a recovery checkpoint containing the change.

CoopPlay also supplies local `coop` diagnostics and the shared `salvage` synonym for loot. Unique abbreviations use the native terminal predictions. In schematic view, specify a drone number if more than one drone can handle the command. The tests use isolated game copies. Other parameter combinations, cooldowns, mod-defined commands and live online sessions on separate machines remain unverified.
