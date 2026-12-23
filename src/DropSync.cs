using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // A drop is distinct from its upgrade. One sensor upgrade can leave many
    // devices, change hands or disappear while those devices are still in use.
    internal sealed class DropSync
    {
        internal sealed class State
        {
            public int Id, Gear, Owner, Room, Corridor;
            public DropItemType Type;
            public ModificationStorageIdEnum Mods;
            public Vector3 Position;
            public float Angle, Health;
            public bool Connected, Active, Detected, Tripped, Armed;
        }

        readonly Dictionary<DropableItem, int> ids = new Dictionary<DropableItem, int>();
        readonly Dictionary<int, DropableItem> replicas = new Dictionary<int, DropableItem>();
        readonly HashSet<int> present = new HashSet<int>();
        readonly List<int> removed = new List<int>();
        static readonly FieldInfo detected = AccessTools.Field(typeof(SensorItem), "enemiesDetected");
        static readonly FieldInfo active = AccessTools.Field(typeof(DropableItem), "_isActive");
        static readonly MethodInfo killLines = AccessTools.Method(typeof(SensorItem), "KillSensorExtras");
        static readonly FieldInfo overlay = AccessTools.Field(typeof(DropableItem), "droneUIObject");
        int nextId;
        string mission;

        public void Clear()
        {
            ids.Clear();
            replicas.Clear();
            mission = null;
            nextId = 0;
        }

        internal DropableItem Find(int id) => replicas.TryGetValue(id, out var item) ? item : null;

        internal int Identify(DropableItem item)
        {
            if (!ids.TryGetValue(item, out var id)) ids.Add(item, id = ++nextId);
            return id;
        }

        public int Id(DropableItem item)
        {
            if (ids.TryGetValue(item, out var id)) return id;
            foreach (var pair in replicas) if (pair.Value == item) return pair.Key;
            return 0;
        }

        static bool Live(DropableItem item) => item != null && !item.Destroyed && !item.Deactivated &&
            !item.IsInSpace && item.DropType != DropItemType.Loot && item.DropType != DropItemType.None;

        public void Write(BinaryWriter w, string level)
        {
            if (mission != level)
            {
                Clear();
                mission = level;
            }
            var all = Deployables.All;
            int count = 0;
            foreach (var handle in all) if (Live(handle.Native)) count++;
            w.Size(count, 1024);
            var dungeon = DungeonManager.Instance;
            foreach (var handle in all)
            {
                var item = handle.Native;
                if (!Live(item)) continue;
                int id = Identify(item);
                var gear = item.DroppingUpgrade as BaseDroneUpgrade;
                w.Write(id);
                w.Write((int)item.DropType);
                w.Write(gear?.Id ?? -1);
                w.Write(gear?.drone?.DroneNumber ?? 0);
                w.Write((int)item.ParentAppliedModifications);
                w.Write(Array.IndexOf(dungeon.rooms, handle.Room?.Native));
                w.Write(Array.IndexOf(dungeon.corridors, (item as ICombatTarget)?.CurrentCorridor));
                w.Write(handle.Position.x);
                w.Write(handle.Position.y);
                w.Write(handle.Position.z);
                w.Write(item.transform.eulerAngles.z);
                w.Write(handle.Health ?? 0);
                w.Write(handle.Connected);
                w.Write(handle.Active);
                w.Write(item is SensorItem && (bool)detected.GetValue(item));
                w.Write(item is StunItem stun ? stun.IsTripped : item is ProximityMineItem mine && mine.IsTripped);
                w.Write(item is StunItem bomb ? bomb.IsArmed : item is ProximityMineItem charge && charge.IsArmed);
            }
        }

        public static State[] Read(BinaryReader r)
        {
            var items = new State[r.Size(1024)];
            for (int i = 0; i < items.Length; i++)
            {
                var state = new State {
                    Id = r.Range(1), Type = r.Kind<DropItemType>(), Gear = r.Range(-1), Owner = r.Range(0, 1024),
                    Mods = (ModificationStorageIdEnum)r.ReadInt32(), Room = r.Range(-1, 255), Corridor = r.Range(-1, 511),
                    Position = new Vector3(r.Real(), r.Real(), r.Real()), Angle = r.Real(-360, 360), Health = r.Real(),
                    Connected = r.ReadBoolean(), Active = r.ReadBoolean(), Detected = r.ReadBoolean(),
                    Tripped = r.ReadBoolean(), Armed = r.ReadBoolean()
                };
                if (state.Type == DropItemType.None || state.Type == DropItemType.Loot)
                    throw new InvalidDataException("Unsupported deployed device.");
                items[i] = state;
            }
            return items;
        }

        public void Apply(State[] states)
        {
            present.Clear();
            foreach (var state in states)
                if (!present.Add(state.Id)) throw new InvalidDataException("Duplicate deployed device.");
            removed.Clear();
            foreach (var pair in replicas)
            {
                var item = pair.Value;
                if (present.Contains(pair.Key) && Live(item) &&
                    DroneItemDropper.DroppedItemDict.TryGetValue(item.DropType, out var devices) && devices.Contains(item)) continue;
                Remove(item);
                removed.Add(pair.Key);
            }
            foreach (int key in removed) replicas.Remove(key);
            foreach (var state in states) Apply(state);
        }

        void Apply(State state)
        {
            var dungeon = DungeonManager.Instance;
            if (state.Room >= dungeon.rooms.Length || state.Corridor >= dungeon.corridors.Length)
                throw new InvalidDataException("Unknown device location.");
            var room = state.Room < 0 ? null : dungeon.rooms[state.Room];
            var source = state.Owner == 0 ? null : OrderSyntax.Find(state.Owner);
            var gear = source?.Upgrades.Find(u => u != null && u.Id == state.Gear) as IDropperUpgrade;
            if (!replicas.TryGetValue(state.Id, out var item))
            {
                // The original drone may have been lost before a reconnect.
                var drone = source ?? DroneManager.Instance.dronesList.Find(d => d != null);
                if (drone == null || room == null && state.Type == DropItemType.Sensor) return;
                item = drone.Drop(state.Type, gear, state.Position, room);
                if (item == null) throw new InvalidDataException("Cannot restore deployed device.");
                replicas.Add(state.Id, item);
            }
            if (state.Type != item.DropType) throw new InvalidDataException("Device identity changed.");
            item.transform.position = state.Position;
            item.transform.rotation = Quaternion.Euler(0, 0, state.Angle);
            item.DroppingUpgrade = gear;
            item.ParentAppliedModifications = state.Mods;
            if (item is ICombatTarget target)
            {
                target.CurrentRoom = room;
                target.CurrentCorridor = state.Corridor < 0 ? null : dungeon.corridors[state.Corridor];
                if (target.CurrentHitPoints != state.Health)
                    AccessTools.Field(item.GetType(), "_currentHitPoints").SetValue(item, state.Health);
            }
            if (item.IsConnectedToBoardingShip != state.Connected)
            {
                item.IsConnectedToBoardingShip = state.Connected;
                if (item is ProbeItem probe)
                {
                    if (state.Connected) probe.ReconnectSvVisuals();
                    else probe.DisconnectSvVisuals();
                }
                item.UpdateCameraView();
            }
            if (item.IsActive != state.Active) active.SetValue(item, state.Active);
            if (item is SensorItem sensor) detected.SetValue(sensor, state.Detected);
            if (item is ProximityMineItem mine)
            {
                mine.IsTripped = state.Tripped;
                if (mine.IsArmed != state.Armed) Authority.Set(mine, "IsArmed", state.Armed);
            }
            if (item is StunItem stun)
            {
                stun.IsTripped = state.Tripped;
                if (stun.IsArmed != state.Armed) Authority.Set(stun, "IsArmed", state.Armed);
            }
        }

        static void Remove(DropableItem item)
        {
            if (item == null) return;
            if (DroneItemDropper.DroppedItemDict.TryGetValue(item.DropType, out var list) && list.Remove(item))
            {
                string kind = item.DropType == DropItemType.StunBomb ? "Stun" :
                    item.DropType == DropItemType.ProximityMine ? "Mine" : item.DropType.ToString();
                var count = AccessTools.Property(typeof(DroneItemDropper), "Known" + kind + "Count");
                count.SetValue(null, Math.Max(0, (int)count.GetValue(null, null) - 1), null);
            }
            // A short-lived device can disappear before Unity calls Start.
            // Vaporize expects the overlays to exist by then.
            if (item is SensorItem) killLines.Invoke(item, null);
            if (overlay.GetValue(item) is DroneUIObject ui && ui != null) ui.Deactivate();
            item.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(item.gameObject);
        }

        [HarmonyPatch]
        internal static class Simulation
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(ProbeItem), "Update");
                yield return AccessTools.Method(typeof(StunItem), "Detonate");
                yield return AccessTools.Method(typeof(ProximityMineItem), "Detonate");
                yield return AccessTools.Method(typeof(TrapItem), "Detonate");
            }
            static bool Prefix() => Authority.Simulate();
        }
    }
}
