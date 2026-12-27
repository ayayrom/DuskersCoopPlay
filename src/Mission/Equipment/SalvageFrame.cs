using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using UnityEngine;

namespace CoopPlay
{
    internal sealed class SalvageFrame
    {
        // Gathered scrap and piles between rooms retain their world index.
        const int Detached = -2;

        struct Pile
        {
            public int Room;
            public Vector3 Position;
            public bool Visible, Collected, Sentry;
            public Discovery Discovery;
        }

        struct Gatherer
        {
            public int Drone, Slot, Propulsion, Jump;
            public int[] Scrap;
        }

        Pile[] piles;
        Gatherer[] cargo;

        // Decompression compacts LootItems. Collected or reclaimed scrap can
        // outlive its world pile. Only provenance is read from those entries.
        static readonly LootItem[] external = new LootItem[4];
        internal static int Provenance(LootItem item) =>
            (item.DefaultVisible ? 1 : 0) | (item.FromSentry ? 2 : 0);

        internal static LootItem Stored(int flags)
        {
            if (external[flags] != null) return external[flags];
            // Inactive records have no renderer, location, collider or gather prompt.
            var record = new GameObject("Collected scrap");
            record.SetActive(false);
            var item = record.AddComponent<LootItem>();
            item.DefaultVisible = (flags & 1) != 0;
            item.FromSentry = (flags & 2) != 0;
            item.collected = true;
            return external[flags] = item;
        }

        static int ScrapIndex(LootItem[] loot, LootItem item)
        {
            int index = loot == null ? -1 : FrameIndex<LootItem>.Find(loot, item);
            if (index >= 0 && item != null && (item.roomLocation != null || item.collected)) return index;
            return -1 - (ReferenceEquals(item, null) ? 1 : Provenance(item));
        }

        static int WriteGatherers(BinaryWriter w, List<Drone> drones, List<Drone> skip, LootItem[] loot)
        {
            if (drones == null) return 0;
            int count = 0;
            foreach (var drone in drones)
            {
                if (drone == null || skip?.Contains(drone) == true) continue;
                for (int i = 0; i < drone.Upgrades.Count; i++)
                {
                    if (!(drone.Upgrades[i] is GathererUpgrade gatherer)) continue;
                    count++;
                    w.Write(drone.DroneNumber);
                    w.Write(i);
                    w.Write(gatherer.propulsionFuel);
                    w.Write(gatherer.jumpFuel);
                    var items = gatherer.LootItems;
                    w.Size(items.Count, 4096);
                    foreach (var item in items) w.Write(ScrapIndex(loot, item));
                }
            }
            return count;
        }

        public static void Write(BinaryWriter w)
        {
            var dungeon = DungeonManager.Instance;
            var loot = dungeon.LootItems;
            w.Size(loot?.Length ?? 0, 4096);
            if (loot != null)
                foreach (var item in loot)
                {
                    int room = item == null ? -1 : item.roomLocation != null ?
                        FrameIndex<Room>.Find(dungeon.rooms, item.roomLocation) :
                        item.collected || item.gameObject.activeInHierarchy ? Detached : -1;
                    w.Write(room);
                    if (room == -1) continue;
                    w.Write(item.transform.position.x);
                    w.Write(item.transform.position.y);
                    w.Write(item.DefaultVisible);
                    w.Write(item.collected);
                    w.Write(item.FromSentry);
                    Discovery.Write(w, item.Found, item.WasScanned);
                }
            // Stream the manifest in roster order, then fill in its count.
            var stream = w.BaseStream;
            long countAt = stream.Position;
            w.Size(0, 64);
            var active = DroneManager.Instance.dronesList;
            int count = WriteGatherers(w, active, null, loot);
            count += WriteGatherers(w, CollectorFrame.Current?.collectedFleetDrones, active, loot);
            long end = stream.Position;
            stream.Position = countAt;
            w.Size(count, 64);
            stream.Position = end;
        }

        public static SalvageFrame Read(BinaryReader r)
        {
            var state = new SalvageFrame { piles = new Pile[r.Size(4096)] };
            for (int i = 0; i < state.piles.Length; i++)
            {
                int room = r.Range(Detached, 255);
                state.piles[i] = room == -1 ? new Pile { Room = -1 } : new Pile {
                    Room = room, Position = new Vector3(r.Real(), r.Real(), 0),
                    Visible = r.ReadBoolean(), Collected = r.ReadBoolean(), Sentry = r.ReadBoolean(),
                    Discovery = Discovery.Read(r)
                };
            }
            state.cargo = new Gatherer[r.Size(64)];
            for (int i = 0; i < state.cargo.Length; i++)
            {
                var item = new Gatherer {
                    Drone = r.Range(1, 16), Slot = r.Range(0, 3), Propulsion = r.Range(0, 10000),
                    Jump = r.Range(0, 10000), Scrap = new int[r.Size(4096)]
                };
                for (int j = 0; j < item.Scrap.Length; j++) item.Scrap[j] = r.Range(-4, state.piles.Length - 1);
                state.cargo[i] = item;
            }
            return state;
        }

        static GathererUpgrade FindGatherer(Gatherer entry)
        {
            var drone = World.FindDrone(entry.Drone)?.Native ??
                CollectorFrame.Current?.collectedFleetDrones?.Find(d => d != null && d.DroneNumber == entry.Drone);
            var list = drone?.Upgrades;
            return list != null && list.Count > entry.Slot ? list[entry.Slot] as GathererUpgrade : null;
        }

        internal bool MatchesCargo()
        {
            var piles = DungeonManager.Instance.LootItems;
            foreach (var entry in cargo)
            {
                var g = FindGatherer(entry);
                if (g == null || g.propulsionFuel != entry.Propulsion || g.jumpFuel != entry.Jump ||
                    g.LootItems.Count != entry.Scrap.Length) return false;
                for (int i = 0; i < entry.Scrap.Length; i++)
                {
                    int index = entry.Scrap[i];
                    var item = g.LootItems[i];
                    if (item == null || (index < 0 ? Provenance(item) != -1 - index :
                        piles == null || index >= piles.Length || piles[index] != item)) return false;
                }
            }
            return true;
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
                    if (item != null)
                    {
                        item.roomLocation?.roomItems.Remove(item);
                        item.Collect();
                        item.gameObject.SetActive(false);
                        UnityEngine.Object.Destroy(item.gameObject);
                        items[i] = null;
                    }
                    continue;
                }
                var pile = piles[i];
                if (pile.Room >= dungeon.rooms.Length) throw new InvalidDataException("Unknown scrap location.");
                var room = pile.Room == Detached ? null : dungeon.rooms[pile.Room];
                if (item == null)
                {
                    // Late joiners may never have seen the pile before it was gathered.
                    dungeon.PlaceLootInRoom(room ?? dungeon.rooms[0], !pile.Visible, pile.Position, pile.Sentry, new System.Random(i));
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
                    room?.roomItems.Add(item);
                }
                item.transform.position = new Vector3(pile.Position.x, pile.Position.y, item.transform.position.z);
                item.FromSentry = pile.Sentry;
                pile.Discovery.Apply(item);
                if (pile.Collected)
                {
                    item.DefaultVisible = pile.Visible;
                    if (!item.collected) Collect(item);
                }
                if (!pile.Collected && (item.collected || item.DefaultVisible != pile.Visible))
                {
                    item.collected = false;
                    item.DefaultVisible = pile.Visible;
                    if (pile.Visible) item.EnableUI();
                    else item.DisableUI();
                    item.UpdateCameraView();
                }
            }
            if (items.Length != piles.Length)
            {
                Array.Resize(ref items, piles.Length);
                dungeon.LootItems = items;
            }
            foreach (var entry in cargo)
            {
                var g = FindGatherer(entry);
                if (g == null) continue;
                g.propulsionFuel = entry.Propulsion;
                g.jumpFuel = entry.Jump;
                var stored = g.LootItems;
                stored.Clear();
                foreach (int index in entry.Scrap)
                {
                    var item = index < 0 ? Stored(-1 - index) : items[index];
                    if (item == null) throw new InvalidDataException("Missing gathered scrap.");
                    stored.Add(item);
                }
            }
        }

        static void Collect(LootItem item)
        {
            item.Collect();
            item.GetComponent<Renderer>().enabled = false;
        }
    }
}
