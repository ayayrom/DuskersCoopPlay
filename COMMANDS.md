# Duskers 1.205 command and upgrade coverage

The lobby probe enumerates all 38 groups in the native command library, including providers that are absent from a starting fleet. Names below are case insensitive. The host resolves every shared reference in the current ship and checks the pilot revision. The network suite round-trips each order and rejects truncated requests. The evidence column distinguishes those checks from actual guest execution.

| Native name or shortcut | Authority and form | Local game evidence |
|---|---|---|
| say | Session chat, plain text before alias expansion | Four-player message with a command separator |
| help, clear, alias, info, status, time, degauss | Local display, alias editor and diagnostics | Private output checks |
| a, d, toggle, open/close all, open/close r[x], open, close, openall, closeall | Shared for numbered doors, airlocks, room labels, multiple doors and all ordinary doors. Bare internal toggle stays host-only | Terminal door, airlock and rejection |
| flag | Shared room list or clear | Systems |
| navigate, nav, stop | Shared drone numbers or all, room, door or home | Terminal movement and stop |
| dock | Shared airlock | World state |
| generator, gather, pickup | Shared drone number, power on/off, gather list/all, pickup all | Terminal power and gathering |
| scan, motion, stealth, shield, sonic | Shared drone number and toggles where applicable | Protocol |
| turret | Shared on, off or safety. Brute or legacy swarm turret | Terminal brute turret |
| interface, shipscan, defense, survey | Shared interface, room scan, defenses and survey | World state |
| sensor, lure, probe, mine, trap, stun | Shared deploy and pickup. Trap also supports detonate | Equipment deployment and recovery |
| repair | Shared list or repair ID from the host's eligible targets | Protocol |
| teleport, pry | Shared room or adjacent door | Protocol |
| tow | Shared target drone, wreck name or equipment ID, off to release | Terminal attach and release |
| swap, loot | Shared numbered slots or named salvage item. Native freeform swap panel stays host-only | Terminal transfers |
| destruct | Shared drone and optional t1 through t60. Confirm before use | Protocol |
| remote, power | Shared inlet room and optional on/off. No room lists inlets | Protocol |
| reroute | Shared inlet room plus status, destination rooms or signed changes | Protocol |
| transport | Shared one drone and destination receiver or home | Protocol |
| cannon, overload, solder (also soder) | Shared confirmed room or door | Systems cannon hit and denied home shot |
| decontaminate | Shared contaminated room | Protocol |
| exit, commandeer | Host extraction and takeover | Campaign tests |
| run, restart_same | Host native execution | Registry |
| speedboost | Passive drone upgrade, speed travels with drone state. Native command stays host-only | Registry |
| list | Local inventory and inspection | Registry |
| areasensorall, powerall, scanall, pa, sa, nr, tree, reloadalias, wtf, breakrooms, listall, radiate, killdoor, dbf, brute, swarm, bot, slime, static, show, hide, discard, drop, die, breakall, damage, breakshield | Host-only native developer commands | Registry and private damage rejection |

Ship Surveyor and Quarantine Bypass apply during discovery and boarding. Long Range Scanner affects the campaign chart. Collector recovery belongs to the host. These four passive systems have no dedicated terminal verb. The stock test installation lacks native definitions for Repair and SwarmTurret despite their command registrations. Their handlers require a build with working definitions. The other seven ship systems appear in the table. The installed fleet, charge counts, wear, power routes, receiver availability, jump timers, targets and resulting world state travel separately from command messages.

CoopPlay also supplies local `coop` diagnostics and the shared `salvage` synonym for loot. Player aliases expand locally before validation. Automatic abbreviations and every combination of native parameters have not been tested. Rows marked Protocol or Registry still require successful and denied guest gameplay runs. Live multiplayer checks are outstanding throughout.
