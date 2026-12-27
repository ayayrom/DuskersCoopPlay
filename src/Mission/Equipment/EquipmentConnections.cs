using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Preserve both sides of ongoing upgrade actions. Running ActivateAbility
    // again could spend a charge, power down an inlet or collect the same fuel.
    internal sealed partial class EquipmentState
    {
        static readonly FieldInfo generator = AccessTools.Field(typeof(GeneratorUpgrade), "_powerInletRoomItem");
        static readonly FieldInfo source = AccessTools.Field(typeof(DungeonPowerInlet), "poweringDrone");
        static readonly FieldInfo terminal = AccessTools.Field(typeof(InterfaceUpgrade), "_terminalRoomItem");
        static readonly FieldInfo terminalCue = AccessTools.Field(typeof(InterfaceUpgrade), "delayInterfaceSecondSound");
        static readonly FieldInfo terminalDelay = AccessTools.Field(typeof(InterfaceUpgrade), "timerInterfaceSecondSound");
        static readonly FieldInfo pump = AccessTools.Field(typeof(GathererUpgrade), "currentFuelAccess");
        static readonly FieldInfo pumping = AccessTools.Field(typeof(GathererUpgrade), "isNavigatingToFuelPump");
        static readonly FieldInfo gathering = AccessTools.Field(typeof(GathererUpgrade), "gathering");
        static readonly AccessTools.FieldRef<GathererUpgrade, Color> pumpColor =
            AccessTools.FieldRefAccess<GathererUpgrade, Color>("originalFuelAccessColor");
        static readonly MethodInfo endFuel = AccessTools.Method(typeof(GathererUpgrade), "EndPumpFuel");
        static readonly FieldInfo propulsion = AccessTools.Field(typeof(GathererUpgrade), "summaryPFuel");
        static readonly FieldInfo jumps = AccessTools.Field(typeof(GathererUpgrade), "summaryJFuel");
        static readonly FieldInfo gatherCommand = AccessTools.Field(typeof(GathererUpgrade), "gatheringLootCommand");
        static readonly FieldInfo tow = AccessTools.Field(typeof(TowUpgrade), "_itemBeingTowed");
        static readonly FieldInfo watching = AccessTools.Field(typeof(AreaSensorUpgrade), "_roomsWeActivated");
        static readonly FieldInfo blind = AccessTools.Field(typeof(AreaSensorUpgrade), "_roomsWeCouldntActivate");
        static readonly FieldInfo undocked = AccessTools.Field(typeof(AreaSensorUpgrade), "_wasActiveWhenUndocked");
        static readonly FieldInfo origin = AccessTools.Field(typeof(AreaSensorUpgrade), "prevPosition");

        int device, pumped, cells;
        bool approaching, collecting, wasActive, pickup, gatherAll, pendingCue;
        float cueDelay;
        Color beforePumping;
        int[] monitored, failed;

        internal static bool SuppliedBy(DungeonPowerInlet inlet, Drone drone) =>
            (Drone)source.GetValue(inlet) == drone && (drone == null || GeneratorSound.Motor(inlet) != null);

        internal static Drone GeneratorAt(DroneFrame[] crew, int socket)
        {
            foreach (var drone in crew)
            {
                if (drone.Salvage || drone.Dead) continue;
                foreach (var gear in drone.Gear)
                    if (gear.DroneType == DroneUpgradeType.Generator && gear.Active && gear.device == socket)
                        return DuskersAPI.World.FindDroneById(drone.Id)?.Native;
            }
            return null; // Remote power has no drone or generator motor.
        }

        // The native gatherer only sets this flag if scrap was visible when
        // the order started. Keep "all" through the pump approach so EndPumpFuel
        // checks the room again, including piles discovered during the trip.
        internal static void KeepGathering(BaseDroneUpgrade item)
        {
            if (item is GathererUpgrade gear && gear.drone != null &&
                (gear.drone.isPumpingFuel || (bool)pumping.GetValue(gear)))
                gear.drone.isGatheringLoot = true;
        }

        // Kill powers down the upgrade but its Update can still drain the pump
        // or keep ordering a disabled drone to approach a pile.
        internal static void CancelGathering(Drone drone)
        {
            drone.isGatheringLoot = false;
            foreach (var item in drone.Upgrades)
            {
                if (!(item is GathererUpgrade gear)) continue;
                pumping.SetValue(gear, false);
                gathering.SetValue(gear, false);
                var access = (FuelAccess)pump.GetValue(gear);
                if (!drone.isPumpingFuel || access == null) continue;
                endFuel.Invoke(gear, new object[] { true });
                if (access.hasFuel && !access.IsDead && !access.IsStunned)
                {
                    access.ActiveColor = pumpColor(gear);
                    access.SetActive();
                }
            }
            if (drone.isPumpingFuel)
            {
                drone.isPumpingFuel = false;
                drone.fuelGatherSound.Stop();
            }
        }

        static void WriteList(BinaryWriter w, List<Room> rooms)
        {
            w.Size(rooms.Count, 256);
            foreach (var room in rooms) w.Write(FrameIndex<Room>.Find(DungeonManager.Instance.rooms, room));
        }

        static int[] ReadList(BinaryReader r)
        {
            var list = new int[r.Size(256)];
            for (int i = 0; i < list.Length; i++) list[i] = r.Range(0, 255);
            return list;
        }

        static void SetList(List<Room> rooms, int[] indices)
        {
            rooms.Clear();
            var ship = DungeonManager.Instance.rooms;
            foreach (int index in indices)
            {
                if (index >= ship.Length) throw new InvalidDataException("Unknown motion sensor room.");
                rooms.Add(ship[index]);
            }
        }

        static void WriteConnection(BinaryWriter w, BaseDroneUpgrade item)
        {
            switch (item.Definition.Type)
            {
                case DroneUpgradeType.Generator:
                    w.Write(DeviceFrame.Index((RoomItem)generator.GetValue(item)));
                    break;
                case DroneUpgradeType.Interface:
                    w.Write(DeviceFrame.Index((RoomItem)terminal.GetValue(item)));
                    w.Write((bool)terminalCue.GetValue(item));
                    w.Write((float)terminalDelay.GetValue(item));
                    break;
                case DroneUpgradeType.Gatherer:
                    w.Write(DeviceFrame.Index((RoomItem)pump.GetValue(item)));
                    DeviceFrame.WriteColor(w, pumpColor((GathererUpgrade)item));
                    w.Write((bool)pumping.GetValue(item));
                    w.Write((bool)gathering.GetValue(item));
                    w.Write((int)propulsion.GetValue(item));
                    w.Write((int)jumps.GetValue(item));
                    var command = (ExecutedCommand)gatherCommand.GetValue(item);
                    w.Write(command?.Command?.CommandNameLower == "pickup");
                    w.Write(command?.Arguments?.Contains("all") == true);
                    break;
                case DroneUpgradeType.AreaSensor:
                    w.Write((bool)undocked.GetValue(item));
                    WriteList(w, (List<Room>)watching.GetValue(item));
                    WriteList(w, (List<Room>)blind.GetValue(item));
                    break;
            }
        }

        void ReadConnection(BinaryReader r)
        {
            switch (DroneType)
            {
                case DroneUpgradeType.Generator:
                    device = r.Range(-1, 4095);
                    break;
                case DroneUpgradeType.Interface:
                    device = r.Range(-1, 4095);
                    pendingCue = r.ReadBoolean();
                    cueDelay = r.Real();
                    break;
                case DroneUpgradeType.Gatherer:
                    device = r.Range(-1, 4095);
                    beforePumping = DeviceFrame.ReadColor(r);
                    approaching = r.ReadBoolean();
                    collecting = r.ReadBoolean();
                    pumped = r.Range(0, 10000);
                    cells = r.Range(0, 10000);
                    pickup = r.ReadBoolean();
                    gatherAll = r.ReadBoolean();
                    break;
                case DroneUpgradeType.AreaSensor:
                    wasActive = r.ReadBoolean();
                    monitored = ReadList(r);
                    failed = ReadList(r);
                    break;
            }
        }

        T Device<T>() where T : RoomItem
        {
            if (device < 0) return null;
            if (DeviceFrame.At(device) is T item) return item;
            throw new InvalidDataException("Unknown upgrade connection.");
        }

        // PowerDown(null) otherwise cancels the last local generator and recursively
        // fires the disconnect tutorial. The incoming crew frame owns that connection.
        internal static void DisconnectInlet(DungeonPowerInlet inlet)
        {
            source.SetValue(inlet, null);
            inlet.PowerDown(null);
        }

        // Restoring routes calls StopPriorNavigation, clearing the gatherer's
        // approach and next pile. Reattach the saved action without activating it.
        internal static void ResumeGathering(Drone drone, DroneFrame state)
        {
            foreach (var entry in state.Gear)
            {
                if (entry.DroneType != DroneUpgradeType.Gatherer || entry.Slot >= drone.Upgrades.Count ||
                    !(drone.Upgrades[entry.Slot] is GathererUpgrade gear) || gear.Id != entry.Id) continue;
                drone.isGatheringLoot = state.Gathering;
                entry.ApplyConnection(gear);
            }
        }

        void ApplyConnection(BaseDroneUpgrade item)
        {
            switch (DroneType)
            {
                case DroneUpgradeType.Generator:
                    var inlet = Device<DungeonPowerInlet>();
                    var prior = (DungeonPowerInlet)generator.GetValue(item);
                    if (prior != null && (prior != inlet || !Active) && (Drone)source.GetValue(prior) == item.drone)
                        source.SetValue(prior, null);
                    generator.SetValue(item, inlet);
                    if (Active && inlet != null) source.SetValue(inlet, item.drone);
                    break;
                case DroneUpgradeType.Interface:
                    terminal.SetValue(item, Device<DungeonTerminal>());
                    // Only the host advances the delayed follow-up sound.
                    // A successor must inherit the pending cue and time left.
                    terminalCue.SetValue(item, pendingCue);
                    terminalDelay.SetValue(item, cueDelay);
                    break;
                case DroneUpgradeType.Gatherer:
                    var access = Device<FuelAccess>();
                    pump.SetValue(item, access);
                    pumpColor((GathererUpgrade)item) = beforePumping;
                    pumping.SetValue(item, approaching);
                    gathering.SetValue(item, collecting);
                    propulsion.SetValue(item, pumped);
                    jumps.SetValue(item, cells);
                    // A running gather can continue after reaching its first pile.
                    // Restore only the native verb and option, without dispatching it.
                    var command = (ExecutedCommand)gatherCommand.GetValue(item);
                    string verb = pickup ? "pickup" : "gather";
                    if (item.drone != null && item.drone.isGatheringLoot &&
                        (command?.Command?.CommandNameLower != verb || (command?.Arguments?.Contains("all") == true) != gatherAll))
                    {
                        var args = new List<string>();
                        if (gatherAll) args.Add("all");
                        gatherCommand.SetValue(item, new ExecutedCommand(new CommandDefinition(verb, ""),
                            args, new List<int>(), verb + (gatherAll ? " all" : "")));
                    }
                    break;
                case DroneUpgradeType.AreaSensor:
                    undocked.SetValue(item, wasActive);
                    SetList((List<Room>)watching.GetValue(item), monitored);
                    SetList((List<Room>)blind.GetValue(item), failed);
                    if (Active && item.drone != null) origin.SetValue(item, item.drone.transform.position);
                    break;
            }
        }

        internal static void SetTow(Drone drone, ITowItem target)
        {
            foreach (var upgrade in drone.Upgrades)
                if (upgrade is TowUpgrade) tow.SetValue(upgrade, upgrade.IsActivated ? target : null);
        }
    }
}
