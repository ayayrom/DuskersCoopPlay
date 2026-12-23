using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using UnityEngine;

namespace CoopPlay
{
    internal sealed class SalvageFrame
    {
        struct Pile
        {
            public int Room;
            public Vector3 Position;
            public bool Visible, Collected, Sentry;
        }

        struct Gatherer
        {
            public int Drone, Slot, Propulsion, Jump;
            public int[] Scrap;
        }

        Pile[] piles;
        Gatherer[] cargo;

        // Duskers appends drops to the level's LootItems array. Collected items keep
        // their index for the rest of the mission, even while they are in a gatherer.
        public static void Write(BinaryWriter w)
        {
            var dungeon = DungeonManager.Instance;
            var loot = dungeon.LootItems;
            w.Size(loot?.Length ?? 0, 4096);
            if (loot != null)
                foreach (var item in loot)
                {
                    int room = item == null ? -1 : Array.IndexOf(dungeon.rooms, item.roomLocation);
                    w.Write(room);
                    if (room < 0) continue;
                    w.Write(item.transform.position.x);
                    w.Write(item.transform.position.y);
                    w.Write(item.DefaultVisible);
                    w.Write(item.collected);
                    w.Write(item.FromSentry);
                }
            var manifest = new List<Gatherer>();
            foreach (var drone in DroneManager.Instance.dronesList)
            {
                if (drone == null) continue;
                for (int i = 0; i < drone.Upgrades.Count; i++)
                {
                    if (!(drone.Upgrades[i] is GathererUpgrade gatherer)) continue;
                    manifest.Add(new Gatherer {
                        Drone = drone.DroneNumber, Slot = i, Propulsion = gatherer.propulsionFuel, Jump = gatherer.jumpFuel,
                        Scrap = gatherer.LootItems.ConvertAll(item => Array.IndexOf(loot, item)).ToArray()
                    });
                }
            }
            w.Size(manifest.Count, 64);
            foreach (var item in manifest)
            {
                w.Write(item.Drone);
                w.Write(item.Slot);
                w.Write(item.Propulsion);
                w.Write(item.Jump);
                w.Size(item.Scrap.Length, 4096);
                foreach (int index in item.Scrap) w.Write(index);
            }
        }

        public static SalvageFrame Read(BinaryReader r)
        {
            var state = new SalvageFrame { piles = new Pile[r.Size(4096)] };
            for (int i = 0; i < state.piles.Length; i++)
            {
                int room = r.Range(-1, 255);
                state.piles[i] = room < 0 ? new Pile { Room = -1 } : new Pile {
                    Room = room, Position = new Vector3(r.Real(), r.Real(), 0),
                    Visible = r.ReadBoolean(), Collected = r.ReadBoolean(), Sentry = r.ReadBoolean()
                };
            }
            state.cargo = new Gatherer[r.Size(64)];
            for (int i = 0; i < state.cargo.Length; i++)
            {
                var item = new Gatherer {
                    Drone = r.Range(1, 16), Slot = r.Range(0, 3), Propulsion = r.Range(0, 10000),
                    Jump = r.Range(0, 10000), Scrap = new int[r.Size(4096)]
                };
                for (int j = 0; j < item.Scrap.Length; j++) item.Scrap[j] = r.Range(-1, state.piles.Length - 1);
                state.cargo[i] = item;
            }
            return state;
        }

        public void Apply()
        {
            var dungeon = DungeonManager.Instance;
            var items = dungeon.LootItems ?? new LootItem[0];
            if (items.Length < piles.Length)
            {
                Array.Resize(ref items, piles.Length);
                dungeon.LootItems = items;
            }
            for (int i = 0; i < items.Length; i++)
            {
                var item = items[i];
                if (i >= piles.Length || piles[i].Room == -1)
                {
                    if (item != null && !item.collected) Collect(item);
                    continue;
                }
                var pile = piles[i];
                if (pile.Room >= dungeon.rooms.Length) throw new InvalidDataException("Unknown scrap location.");
                var room = dungeon.rooms[pile.Room];
                if (item == null)
                {
                    dungeon.PlaceLootInRoom(room, !pile.Visible, pile.Position, pile.Sentry, new System.Random(i));
                    items = dungeon.LootItems;
                    int last = items.Length - 1;
                    items[i] = item = items[last];
                    Array.Resize(ref items, last);
                    dungeon.LootItems = items;
                }
                if (item.roomLocation != room)
                {
                    item.roomLocation?.roomItems.Remove(item);
                    item.roomLocation = room;
                    room.roomItems.Add(item);
                }
                item.transform.position = new Vector3(pile.Position.x, pile.Position.y, item.transform.position.z);
                item.FromSentry = pile.Sentry;
                if (pile.Collected && !item.collected) Collect(item);
                if (!pile.Collected && (item.collected || item.DefaultVisible != pile.Visible))
                {
                    item.collected = false;
                    item.DefaultVisible = pile.Visible;
                    if (pile.Visible) item.EnableUI();
                    else item.DisableUI();
                    item.UpdateCameraView();
                }
            }
            foreach (var entry in cargo)
            {
                var list = World.FindDrone(entry.Drone)?.Native.Upgrades;
                if (list == null || list.Count <= entry.Slot || !(list[entry.Slot] is GathererUpgrade g)) continue;
                g.propulsionFuel = entry.Propulsion;
                g.jumpFuel = entry.Jump;
                var stored = g.LootItems;
                stored.Clear();
                foreach (int index in entry.Scrap)
                    if (index >= 0 && index < items.Length && items[index] != null) stored.Add(items[index]);
            }
        }

        static void Collect(LootItem item)
        {
            item.Collect();
            item.GetComponent<Renderer>().enabled = false;
        }
    }
}
