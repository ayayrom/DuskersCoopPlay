using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using UnityEngine;
using Object = UnityEngine.Object;
using Status = ShipUpgradeInGameObject.ShipUpgradeStatusEnum;

namespace CoopPlay
{
    // Ship hardware is referenced by both the installed socket and the tow
    // system. Preserve existing native objects when their upgrades move.
    internal sealed class LooseEquipment
    {
        sealed class Item
        {
            public EquipmentState Gear;
            public int Room;
            public Vector3 Position;
            public float Angle;
            public Status Status;
            public bool Towable, Connected, Visible;
            public Discovery Discovery;
        }

        Item[] hardware, pickups;

        static void WriteAt(BinaryWriter w, Transform target, int room, BaseUpgrade upgrade)
        {
            EquipmentState.Write(w, upgrade, -1);
            w.Write(room);
            w.Write(target.position.x);
            w.Write(target.position.y);
            w.Write(target.position.z);
            w.Write(target.eulerAngles.z);
        }

        public static void Write(BinaryWriter w)
        {
            var dungeon = DungeonManager.Instance;
            var list = dungeon.ShipUpgrades;
            w.Size(list.Count, 256);
            foreach (var item in list)
            {
                bool valid = item != null && item.ThisUpgrade != null;
                w.Write(valid);
                if (!valid) continue;
                WriteAt(w, item.transform, Array.IndexOf(dungeon.rooms, item.roomLocation), item.ThisUpgrade);
                w.Write((int)item.ShipUpgradeStatus);
                w.Write(item.CanBeTowed);
                Discovery.Write(w, item.Found, item.WasScanned);
                w.Write(item.IsConnectedToBoardingShip);
                w.Write(item.Show);
            }
            var drops = new List<UpgradePickupItem>();
            foreach (var room in dungeon.rooms)
                foreach (var entry in room.roomItems)
                    if (entry is UpgradePickupItem drop && drop != null && !drop.collected && drop.UpgradeItem != null)
                        drops.Add(drop);
            w.Size(drops.Count, 256);
            foreach (var drop in drops)
            {
                int room = Array.FindIndex(dungeon.rooms, r => r.roomItems.Contains(drop));
                WriteAt(w, drop.transform, room, drop.UpgradeItem);
                Discovery.Write(w, drop.Found, drop.WasScanned);
            }
        }

        static Item ReadAt(BinaryReader r, bool ship) => new Item {
            Gear = EquipmentState.Read(r, -1, ship), Room = r.Range(ship ? -1 : 0, 255),
            Position = new Vector3(r.Real(), r.Real(), r.Real()), Angle = r.Real(-360, 360)
        };

        public static LooseEquipment Read(BinaryReader r)
        {
            var frame = new LooseEquipment { hardware = new Item[r.Size(256)] };
            for (int i = 0; i < frame.hardware.Length; i++)
            {
                if (!r.ReadBoolean()) continue;
                var item = ReadAt(r, true);
                item.Status = r.Kind<Status>();
                item.Towable = r.ReadBoolean();
                item.Discovery = Discovery.Read(r);
                item.Connected = r.ReadBoolean();
                item.Visible = r.ReadBoolean();
                frame.hardware[i] = item;
            }
            frame.pickups = new Item[r.Size(256)];
            for (int i = 0; i < frame.pickups.Length; i++)
            {
                var item = frame.pickups[i] = ReadAt(r, false);
                item.Discovery = Discovery.Read(r);
            }
            return frame;
        }

        static Room Location(Item item)
        {
            var rooms = DungeonManager.Instance.rooms;
            if (item.Room >= rooms.Length) throw new InvalidDataException("Unknown equipment location.");
            return item.Room < 0 ? null : rooms[item.Room];
        }

        public void Apply()
        {
            var dungeon = DungeonManager.Instance;
            var list = dungeon.ShipUpgrades;
            for (int i = 0; i < Math.Max(hardware.Length, list.Count); i++)
            {
                var state = i < hardware.Length ? hardware[i] : null;
                if (i == list.Count) list.Add(null);
                var item = list[i];
                if (state == null)
                {
                    if (item != null)
                    {
                        item.gameObject.SetActive(false);
                        Object.Destroy(item.gameObject);
                        list[i] = null;
                    }
                    continue;
                }
                var gear = state.Gear;
                if (item == null)
                {
                    var upgrade = (BaseShipUpgrade)gear.Create();
                    var prefab = upgrade.IsPermanentUpgrade ? ResourceManager.ShipUpgradePermObjectPrefab :
                        ResourceManager.ShipUpgradeObjectPrefab;
                    list[i] = item = Object.Instantiate(prefab).GetComponent<ShipUpgradeInGameObject>();
                    item.ThisUpgrade = upgrade;
                }
                if (item.ThisUpgrade == null || item.ThisUpgrade.Id != gear.Id || item.ThisUpgrade.UpgradeType != gear.ShipType)
                    item.ThisUpgrade = (BaseShipUpgrade)gear.Create();
                else gear.Apply(item.ThisUpgrade);
                item.roomLocation = Location(state);
                if (item.ShipUpgradeStatus != state.Status) item.ShipUpgradeStatus = state.Status;
                item.CanBeTowed = state.Towable;
                item.MoveToPosition(state.Position);
                item.transform.rotation = Quaternion.Euler(0, 0, state.Angle);
                state.Discovery.Apply(item);
                item.IsConnectedToBoardingShip = state.Connected;
                if (item.Show != state.Visible) item.Show = state.Visible;
            }
            while (list.Count > hardware.Length) list.RemoveAt(list.Count - 1);
            ApplyPickups(dungeon);
        }

        void ApplyPickups(DungeonManager dungeon)
        {
            var found = new HashSet<Item>();
            foreach (var room in dungeon.rooms)
            {
                for (int i = room.roomItems.Count - 1; i >= 0; i--)
                {
                    if (!(room.roomItems[i] is UpgradePickupItem drop) || drop == null ||
                        drop == dungeon.PickupItemTemplate || drop.UpgradeItem == null) continue;
                    var state = Array.Find(pickups, p => p.Gear.Id == drop.UpgradeItem.Id && Location(p) == room &&
                        p.Gear.DroneType == drop.UpgradeItem.Definition.Type);
                    if (state == null || drop.collected || !found.Add(state))
                    {
                        room.roomItems.RemoveAt(i);
                        drop.gameObject.SetActive(false);
                        Object.Destroy(drop.gameObject);
                        continue;
                    }
                    state.Gear.Apply(drop.UpgradeItem);
                    state.Discovery.Apply(drop);
                    drop.transform.position = state.Position;
                    drop.transform.rotation = Quaternion.Euler(0, 0, state.Angle);
                }
            }
            foreach (var state in pickups)
            {
                if (found.Contains(state)) continue;
                var room = Location(state);
                var item = (UpgradePickupItem)Object.Instantiate(dungeon.PickupItemTemplate, state.Position,
                    Quaternion.Euler(0, 0, state.Angle));
                item.SetUpgradeItem((BaseDroneUpgrade)state.Gear.Create());
                item.roomLocation = room;
                room.roomItems.Add(item);
                state.Discovery.Apply(item);
                item.UpdateCameraView();
            }
        }
    }
}
