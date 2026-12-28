using System;
using System.Collections.Generic;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;

public sealed partial class Probe
{
    // Compare both players' routing with the installed game's registry, including
    // providers missing from this fleet. Execution tests cover the actual equipment.
    void CheckCommandCoverage(DoorHandle door)
    {
        var commands = new HashSet<string>();
        List<PilotInput> Parse(string line)
        {
            var orders = new List<PilotInput>();
            string error = OrderSyntax.Parse(line, Session, orders);
            Check(error == null, line + " rejected: " + error);
            return orders;
        }
        void Shared(string line, Order expected, int count = 1)
        {
            var orders = Parse(line);
            Check(orders.Count == count && orders.TrueForAll(o => o.Command == expected), "Wrong routing for " + line);
            commands.Add(line.Split(' ')[0]);
        }
        void Invalid(string line)
        {
            var orders = new List<PilotInput> { new PilotInput { Command = Order.Stop, OrderDrone = 1 } };
            Check(OrderSyntax.Parse(line, Session, orders) != null && orders.Count == 1 &&
                orders[0].Command == Order.Stop && orders[0].OrderDrone == 1, "Partial order for " + line);
        }

        foreach (string local in new[] { "help", "clear", "alias", "info", "status", "time", "degauss", "list" })
        {
            Check(Parse(local).Count == 0, "Local command sent to host: " + local);
            commands.Add(local);
        }
        foreach (string host in new[] { "exit", "commandeer", "run", "speedboost", "restart_same", "damage" })
        {
            var orders = new List<PilotInput>();
            Check((OrderSyntax.Parse(host, Session, orders) == null) == Host && orders.Count == 0, "Host command " + host);
            commands.Add(host);
        }
        Shared("navigate 1 2 r1", Order.Navigate, 2);
        Shared("navigate all 2", Order.Navigate, 1); // Drone 3 was removed in the world scenario.
        Shared("navigate 1 2", Order.Navigate);
        Shared("nav 1 " + door.Label, Order.NavigateDoor);
        int home = Array.FindIndex(World.Rooms, r => r.Native == World.BoardingRoom.Native);
        foreach (var prefix in new[] { "h", "ho", "hom", "home" })
        {
            var batch = Parse("NAV 1 2 " + prefix);
            Check(home >= 0 && batch.Count == 2 && batch[0].OrderDrone == 1 && batch[1].OrderDrone == 2 &&
                batch.TrueForAll(o => o.Command == Order.Navigate && o.Target == home), "Home shortcut " + prefix);
        }
        foreach (var prefix in new[] { "b", "bo", "boo", "boom" })
            Check(Parse("trap 1 " + prefix)[0].Option == Option.Detonate, "Detonation shortcut " + prefix);
        Shared("open all", Order.Open);
        Shared("close all", Order.Close);
        Check(Parse("openall")[0].Option == Option.All && Parse("closeall")[0].Option == Option.All,
            "Door group shortcuts");
        Shared("toggle d2 d3", Order.Toggle, 2);
        Shared("d2 d3", Order.Toggle, 2);
        Shared(World.DockedAirlock.Label, Order.Toggle);
        Shared("dock " + World.DockedAirlock.Label, Order.Dock);
        var opening = new HashSet<int>();
        var closing = new HashSet<int>();
        foreach (var room in door.Rooms)
            foreach (var d in room.Doors)
            {
                closing.Add(d.Native.GetInstanceID());
                if (!d.ExposesVacuum) opening.Add(d.Native.GetInstanceID());
            }
        string rooms = door.Rooms[0].Label + " " + door.Rooms[1].Label;
        Shared("open " + rooms, Order.Open, opening.Count);
        Shared("close " + rooms, Order.Close, closing.Count);
        Shared("flag " + rooms, Order.Flag, 2);
        foreach (var line in new[] { "toggle d2 d2", "d2 d9999", "open d2 d3 confirm", "closeall d3",
            "flag " + rooms + " r9999", "flag " + rooms + " " + door.Rooms[0].Label, "flag clear r1",
            "motion 1 2 1", "motion 1 999", "navigate 1 1", "nav 1 hoax", "navigate all 1 r1",
            "swap 1 0 2 1", "swap 1 1 1 2", "swap 1 1 2 5", "destruct 1 tbad", "destruct 1 2",
            "loot 1 2 3", "tow 1 2 3", "transport 1 1 r1", "reroute r1 +r1", "trap 1 b off" })
            Invalid(line);
        commands.UnionWith(new[] { "a", "d", "open/close all", "open/close r[x]" });
        Shared("swap 1 1 2 1", Order.Swap);
        Shared("transport 1 2", Order.Transport);
        Shared("transport", Order.Transport);
        Shared("power", Order.Remote);
        Shared("remote", Order.Remote);
        Shared("reroute r1 status", Order.Reroute);
        Shared("solder " + door.Label, Order.Solder);
        Shared("shipscan", Order.ShipScan);
        Shared("defense", Order.Defense);
        Shared("survey", Order.Survey);
        Shared("teleport 1 r1", Order.Teleport);
        Shared("pry 1 " + door.Label, Order.Pry);
        Shared("destruct 1", Order.Destruct);
        Check(Parse("destruct 1")[0].Target == 3, "Wrong default fuse");
        foreach (var order in new[] { Order.Cannon, Order.Decontaminate, Order.Overload })
            Shared(order.ToString().ToLowerInvariant() + " r1", order);
        foreach (var order in new[] { Order.Gather, Order.Generator, Order.Motion, Order.Interface, Order.Lure,
            Order.Mine, Order.Pickup, Order.Probe, Order.Repair, Order.Scan, Order.Sensor, Order.Shield,
            Order.Sonic, Order.Stealth, Order.Stun, Order.Tow, Order.Trap, Order.Turret })
            Shared(order.ToString().ToLowerInvariant() + " 1", order);
        Shared("motion 1 2", Order.Motion, 2);
        var library = (Dictionary<string, List<CommandDefinition>>)
            AccessTools.Field(typeof(CommandHelper), "_commandLookup").GetValue(null);
        foreach (var group in library)
            foreach (var definition in group.Value)
                Check(definition.DeveloperCommand || commands.Contains(definition.CommandName),
                    "Missing coverage for " + group.Key + " " + definition.CommandName);
        Log("Checked command routing for " + library.Count + " groups");
    }
}
