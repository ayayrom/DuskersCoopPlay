using System.Collections.Generic;
using System.IO;
using CoopPlay;
using DuskersAPI;

public sealed partial class Probe
{
    // Capture the pending native order, restore it as a new host would and
    // check the actual arguments before the drone can reach the terminal.
    static void CheckInterfaceApproaches(Drone drone, DungeonTerminal target)
    {
        var link = (InterfaceUpgrade)drone.GetUpgrade(DroneUpgradeType.Interface);
        foreach (string argument in new[] { null, "on", "off", "list" })
        {
            var arguments = new List<string>();
            if (argument != null) arguments.Add(argument);
            var order = new ExecutedCommand(new CommandDefinition("interface", ""), arguments, new List<int>(), "interface");
            drone.brain.NavigateToObjectAndExecuteCommand(target.gameObject, order, CollisionType.BoundsIntesect);
            Ok(InterfaceOrders.Result(link, order, argument));
            using (var data = new MemoryStream())
            {
                RouteFrame.Write(new BinaryWriter(data), drone.brain);
                drone.StopPriorNavigation();
                data.Position = 0;
                var route = RouteFrame.Read(new BinaryReader(data));
                Check(route != null && data.Position == data.Length, "Missing interface approach");
                route.ResumeCommand(drone);
                var restored = RouteFrame.PendingCommand(drone.brain);
                Check(restored != null && restored != order && restored.Command.CommandNameLower == "interface" &&
                    restored.Arguments.Count == arguments.Count && (argument == null || restored.Arguments[0] == argument),
                    "Changed interface action during recovery " + argument);
                drone.StopPriorNavigation();
            }
        }
        // Some generated terminals start broken. Exercise the same case on
        // intact seeds and use the game's repair path before the valid order.
        if (!target.IsDead) target.TakeDamage(target.TotalHitpoints, DamageType.Physical, null, true);
        Check(target.IsDead, "Expected a broken terminal");
    }

    bool CheckBrokenInterface()
    {
        if (index == 1 && !Seen("tested-broken", index))
        {
            if (!terminal.Destroyed || !terminal.Room.IsPowered || MissionControl.IsPaused ||
                !Session.AllReady || Session.Synchronizing || !Terminal.Available) return false;
            Issue("interface 1");
            Mark("tested-broken");
        }
        if (!Seen("refused-broken", index))
        {
            Check(results.Count == 0 && !terminal.Connected && !heardInterface, "Broken terminal reported success");
            if (index == 1 && denied == 0) return false;
        }
        if (!Together("refused-broken")) return false;
        if (Host && terminal.Destroyed)
            Check(((DungeonTerminal)terminal.Native).Fix(out _), "Native terminal repair failed");
        return !terminal.Destroyed && Together("repaired-terminal");
    }
}
