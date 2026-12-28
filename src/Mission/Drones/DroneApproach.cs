using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Duskers.DroneStates;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed partial class RouteFrame
    {
        // Only the five native upgrades that approach objects are eligible.
        // Reconstruct one pending action from local targets and fixed verbs.
        // Never accept a command line, alias or delegate from the network.
        enum Task { None, Gather, Pump, Generator, Interface, Pry, TowDrone, TowShipUpgrade }
        static readonly FieldInfo command = AccessTools.Field(typeof(StateMoveToAndExecuteCommand), "_commandToExecute");
        Task task;
        int target;
        bool pickup, all;
        // The previous enable byte used 0 for the bare command and 1 for on.
        // A restored list or off request must never activate the terminal.
        enum InterfaceMode : byte { Default, On, Off, List }
        InterfaceMode terminal;

        internal static ExecutedCommand PendingCommand(DroneBrain brain) =>
            brain == null ? null : (ExecutedCommand)command.GetValue(brain.StateMoveToAndExecuteCommand);

        internal bool IsGatherApproach => task == Task.Gather || task == Task.Pump;

        void CaptureApproach(DroneBrain brain, GameObject obj)
        {
            var pending = PendingCommand(brain);
            var dungeon = DungeonManager.Instance;
            int id = -1;
            switch (pending?.Command?.CommandNameLower)
            {
                case "gather":
                case "pickup":
                    pickup = pending.Command.CommandNameLower == "pickup";
                    all = pending.Arguments?.Contains("all") == true;
                    if (obj.GetComponent<LootItem>() is LootItem item && item != null)
                    {
                        task = Task.Gather;
                        id = dungeon.LootItems == null ? -1 : FrameIndex<LootItem>.Find(dungeon.LootItems, item);
                    }
                    else
                    {
                        task = Task.Pump;
                        id = DeviceFrame.Index(obj.GetComponent<FuelAccess>());
                    }
                    break;
                case "generator":
                    task = Task.Generator;
                    id = DeviceFrame.Index(obj.GetComponent<DungeonPowerInlet>());
                    break;
                case "interface":
                    task = Task.Interface;
                    if (pending.Arguments?.Contains("on") == true) terminal = InterfaceMode.On;
                    else if (pending.Arguments?.Contains("off") == true) terminal = InterfaceMode.Off;
                    else if (pending.Arguments?.Contains("list") == true) terminal = InterfaceMode.List;
                    id = DeviceFrame.Index(obj.GetComponent<DungeonTerminal>());
                    break;
                case "pry":
                    task = Task.Pry;
                    id = FrameIndex<Corridor>.Find(dungeon.corridors, obj.GetComponent<Corridor>());
                    break;
                case "tow":
                    var drone = obj.GetComponent<Drone>();
                    if (drone != null) { task = Task.TowDrone; id = drone.DroneNumber; }
                    else
                    {
                        task = Task.TowShipUpgrade;
                        id = dungeon.ShipUpgrades.IndexOf(obj.GetComponent<ShipUpgradeInGameObject>());
                    }
                    break;
            }
            if (id < 0) task = Task.None;
            else target = id;
        }

        void WriteApproach(BinaryWriter w)
        {
            w.Write((int)task);
            w.Write(target);
            w.Write(pickup);
            w.Write(all);
            w.Write((byte)(task == Task.Interface ? terminal : InterfaceMode.Default));
        }

        void ReadApproach(BinaryReader r)
        {
            task = r.Kind<Task>();
            target = r.Range(0, 4095);
            pickup = r.ReadBoolean();
            all = r.ReadBoolean();
            terminal = (InterfaceMode)r.ReadByte();
            if (terminal > InterfaceMode.List || task != Task.Interface && terminal != InterfaceMode.Default)
                throw new InvalidDataException("Invalid interface action.");
        }

        bool ResumeApproach(Drone drone)
        {
            var dungeon = DungeonManager.Instance;
            var collision = CollisionType.BoundsIntesect;
            GameObject obj;
            string name;
            var args = new List<string>();
            switch (task)
            {
                case Task.Gather:
                case Task.Pump:
                    name = pickup ? "pickup" : "gather";
                    if (all) args.Add("all");
                    if (task == Task.Gather)
                    {
                        if (dungeon.LootItems == null || target >= dungeon.LootItems.Length || dungeon.LootItems[target] == null ||
                            dungeon.LootItems[target].collected) return false;
                        obj = dungeon.LootItems[target].gameObject;
                    }
                    else obj = (DeviceFrame.At(target) as FuelAccess)?.gameObject;
                    collision = CollisionType.CenterIntersect;
                    break;
                case Task.Generator:
                    name = "generator";
                    obj = (DeviceFrame.At(target) as DungeonPowerInlet)?.gameObject;
                    break;
                case Task.Interface:
                    name = "interface";
                    if (terminal != InterfaceMode.Default) args.Add(terminal.ToString().ToLowerInvariant());
                    obj = (DeviceFrame.At(target) as DungeonTerminal)?.gameObject;
                    break;
                case Task.Pry:
                    if (target >= dungeon.corridors.Length) return false;
                    var corridor = dungeon.corridors[target];
                    if (corridor == null || corridor.door == null) return false;
                    name = "pry";
                    obj = corridor.gameObject;
                    args.Add(corridor.door.LabelSimple);
                    break;
                case Task.TowDrone:
                case Task.TowShipUpgrade:
                    ITowItem tow = task == Task.TowDrone ? (ITowItem)OrderSyntax.Find(target) :
                        target < dungeon.ShipUpgrades.Count ? dungeon.ShipUpgrades[target] : null;
                    if (tow == null || ReferenceEquals(tow, drone) || !tow.CanBeTowed || tow.IsBeingTowed) return false;
                    name = "tow";
                    obj = tow.UnderlyingGameObject;
                    args.Add(tow.TowId.ToLower());
                    collision = CollisionType.Proximity;
                    break;
                default: return false;
            }
            if (obj == null || obj.GetComponent<Collider>() == null || drone.isPumpingFuel) return false;
            var pending = new ExecutedCommand(new CommandDefinition(name, ""), args, new List<int>(), name);
            var brain = drone.brain;
            brain.SetProximity(collision == CollisionType.Proximity ? 1.2f : 0f);
            DroneFrame.ManualControl(drone) = false;
            busy.SetValue(drone, true);
            brain.NavigateToObjectAndExecuteCommand(obj, pending, collision);
            RestoreTimer(brain.StateMoveToAndExecuteCommand);
            return true;
        }
    }
}
