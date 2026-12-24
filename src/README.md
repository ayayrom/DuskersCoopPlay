# CoopPlay source guide

Start in [Plugin.Update](Plugin/Plugin.cs). Each frame, the host prepares game state, [Session.Tick](Network/Session.cs) exchanges inputs and updates, and [GameSync.Update](Sync/GameSync.cs) applies orders on the host or follows the host on a guest.

| Folder | What lives here |
| --- | --- |
| [Plugin](Plugin/) | BepInEx entry point, lobby menus and plugin compatibility information |
| [Network](Network/) | Session, packets, chat, pilot ownership, fleet edits and reconnects |
| [Network/Transport](Network/Transport/) | LAN connections, private lobby codes, relay transport and EOS helper communication |
| [Sync](Sync/) | Host authority, world snapshots, reconciliation and mission recovery |
| [Campaign](Campaign/) | Co-op saves, star chart, map navigation, supplies and story progress |
| [Campaign/Fleet](Campaign/Fleet/) | Crew records, fleet snapshots, menus and transactions |
| [Commands](Commands/) | Pilot input, terminal parsing, confirmations and host execution |
| [Mission](Mission/) | Briefings, messages, effects, ship takeovers and extraction |
| [Mission/Ship](Mission/Ship/) | Rooms, doors, docking, fixed devices, ship systems and hazards |
| [Mission/Drones](Mission/Drones/) | Drone state, movement, routes and actions on arrival |
| [Mission/Equipment](Mission/Equipment/) | Upgrades, deployed devices, salvage and Collector recovery |
| [Mission/Combat](Mission/Combat/) | Combat effects, enemy state, awareness and decisions |

For a host change, [Network/Recovery.cs](Network/Recovery.cs) handles lobby ownership and validates the checkpoint. [Sync/MissionRecovery.cs](Sync/MissionRecovery.cs) restores gameplay on the new host.

The [plugin](../CoopPlay.csproj) compiles all C# files under `src`. The [standalone network project](../tests/NetworkTests.csproj) compiles the entire `Network` folder without Unity or DuskersAPI. The [EOS helper](../eos/CoopPlay.EosHost.csproj) shares only [EosPipe.cs](Network/Transport/EosPipe.cs).
