using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;

namespace CoopPlay
{
    internal static class FleetOperations
    {
        static LocalPlayer Player => GlobalSettings.GameState.ThePlayer;
        static IDrone Drone(int number) => Player.Drones.Find(d => d.DroneNumber == number);

        // Both sides enumerate the same snapshot order, including empty drone
        // slots. Resolve every reference before a batch can move an item.
        static List<object> Targets()
        {
            var result = new List<object> { null, Player.MyShip };
            foreach (var drone in Player.Drones)
            {
                result.Add(drone);
                result.AddRange(drone.Upgrades.ToArray());
            }
            foreach (var item in Player.Inventory.Items) result.Add(item);
            foreach (var item in Player.MyShip.InstalledInventory.Items) result.Add(item);
            return result;
        }

        internal static int Index(object item)
        {
            if (item is TempInventoryItem temp) item = temp.OriginalItem;
            if (item == null) return -1;
            var targets = Targets();
            int index = targets.IndexOf(item);
            if (index >= 0) return index;
            // A peer's edit replaces the guest's local objects. A queued row
            // still references the previous instance. Never use its old slot.
            if (item is IDrone drone)
                return targets.FindIndex(t => t is IDrone d && d.InternalID == drone.InternalID);
            if (item is BaseDroneUpgrade tool)
                return targets.FindIndex(t => t is BaseDroneUpgrade d && d.Id == tool.Id && d.GetType() == tool.GetType());
            if (item is BaseShipUpgrade system)
                return targets.FindIndex(t => t is BaseShipUpgrade s && s.Id == system.Id && s.GetType() == system.GetType());
            return -1;
        }

        // Resolve names against the same pre-edit inventory used for validation.
        // A successful scrap, store or equip can change every subsequent index.
        internal static string[] Describe(FleetEdit[] edits)
        {
            var targets = Targets();
            return Array.ConvertAll(edits, edit =>
            {
                var item = edit.Target >= 0 && edit.Target < targets.Count ? targets[edit.Target] : null;
                string name = item is IDrone drone ? "drone " + drone.DroneNumber :
                    item == Player.MyShip ? "the ship" : (item as IInventoryItem)?.Name ?? "equipment";
                switch (edit.Action)
                {
                    case FleetAction.Assign: return "moved drone " + edit.Target + " to slot " + edit.Slot;
                    case FleetAction.Rename: return "renamed drone " + edit.Target + " to " + edit.Detail;
                    case FleetAction.Equip: return "equipped " + name + " on drone " + edit.Slot;
                    case FleetAction.Store:
                        var owner = Player.Drones.Find(d => d.Upgrades.Contains(item as BaseDroneUpgrade));
                        return "stored " + name + (owner == null ? "" : " from drone " + owner.DroneNumber);
                    case FleetAction.InstallShip: return "installed " + name + " on the ship";
                    case FleetAction.StoreShip: return "removed " + name + " from the ship";
                    case FleetAction.Scrap: return "scrapped " + name;
                    case FleetAction.Craft: return "crafted " + edit.Detail.Replace("Craft", "").Replace("Mod", "");
                    default:
                        string operation = System.Text.RegularExpressions.Regex.Replace(
                            edit.Detail.Replace("Mod", ""), "([a-z])([A-Z])", "$1 $2");
                        return "applied " + operation + " to " + name;
                }
            });
        }

        public static byte[] State(LocalPlayer player)
        {
            using (var writer = new BinaryWriter(new MemoryStream()))
                return State(player, writer, null, out _);
        }

        internal static byte[] State(LocalPlayer player, BinaryWriter writer, byte[] previous, out int fleetOffset)
        {
            var buffer = (MemoryStream)writer.BaseStream;
            buffer.SetLength(0);
            ResourcesFrame.Write(writer, player);
            fleetOffset = (int)buffer.Position;
            FleetFrame.Write(writer, player);
            return Session.Freeze(buffer, previous);
        }

        public static bool Apply(FleetEdit[] edits, byte[] before)
        {
            var targets = Targets();
            var items = new object[edits.Length];
            for (int i = 0; i < edits.Length; i++)
            {
                var edit = edits[i];
                if (edit.Action == FleetAction.Assign || edit.Action == FleetAction.Rename)
                {
                    if (edit.Target < 1 || edit.Target > 7) return false;
                    items[i] = Drone(edit.Target);
                }
                else if (edit.Target >= 0 && edit.Target < targets.Count) items[i] = targets[edit.Target];
                if (items[i] == null && edit.Action != FleetAction.Craft) return false;
                if (edits.Length > 1 && !FleetWorkshop.Accepts(edit.Action)) return false;
            }

            bool committed = false;
            UniverseSaveFile.BeginBatch();
            try
            {
                for (int i = 0; i < edits.Length; i++)
                {
                    if (items[i] != null && !Targets().Contains(items[i])) return false;
                    if (!Execute(edits[i], items[i])) return false;
                }
                committed = true;
                return true;
            }
            finally
            {
                try
                {
                    if (!committed && !Protocol.Matches(before, State(Player)))
                    {
                        using (var reader = new BinaryReader(new MemoryStream(before, false)))
                        {
                            var resources = ResourcesFrame.Read(reader);
                            FleetFrame.Read(reader).Restore(Player);
                            resources.Apply(Player);
                            // Restore replaces native objects. Rebind a visible
                            // host editor before it can reuse a stale reference.
                            var game = NativePiloting.Game;
                            if (game != null) CrewNavigation.Refresh(game, game.Slot);
                        }
                    }
                }
                finally { UniverseSaveFile.EndBatch(); }
            }
        }

        static bool Execute(FleetEdit edit, object target)
        {
            var drone = target as IDrone;
            switch (edit.Action)
            {
                case FleetAction.Assign:
                    return edit.Slot != edit.Target && Boarding.Assign(drone, edit.Slot).Succeeded;
                case FleetAction.Rename:
                    if (edit.Detail.Trim().Length == 0 || edit.Detail.Length > 20) return false;
                    drone.DroneName = edit.Detail;
                    return true;
                case FleetAction.Equip:
                    var owner = Drone(edit.Slot);
                    if (owner == null || !(target is BaseDroneUpgrade equipment)) return false;
                    int empty = owner.Upgrades.FindIndex(u => u == null);
                    return empty >= 0 && Cargo.Equip(owner, empty, equipment).Succeeded;
                case FleetAction.Store:
                    if (!(target is BaseDroneUpgrade installed)) return false;
                    foreach (var member in Player.Drones)
                    {
                        int slot = member.Upgrades.IndexOf(installed);
                        if (slot >= 0) return Cargo.Unequip(member, slot).Succeeded;
                    }
                    return false;
                case FleetAction.InstallShip:
                    return target is BaseShipUpgrade device && ShipSystems.Install(device).Succeeded;
                case FleetAction.StoreShip:
                    return target is BaseShipUpgrade system && ShipSystems.Store(system).Succeeded;
                default: return FleetWorkshop.Execute(edit, target);
            }
        }
    }
}
