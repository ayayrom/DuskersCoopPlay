using System;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Some names (including stargates) are rolled on first display. Even with the
    // same seed, independent camera and menu timings can change those rolls.
    internal sealed class MapManifest
    {
        struct Location
        {
            public int Id, Age, Scrap;
            public string Name;
            public bool Visited, Quarantined, Designed;
            public HullIntegrity Hull;
            public Vector3 Coordinates;
            public ShipInfestationType[] Threats;
        }

        int system;
        Location[] ships;

        // Older session profiles let the base game save its pre-release sentinel.
        // Repair only that sentinel and keep every normal roll, including modded capacities.
        internal static int ScrapLimit(DungeonInfo ship)
        {
            int limit = ship.ScrapMax;
            if (limit != 999 || NativePiloting.Game?.Hosting != true || !NativePiloting.Game.ScriptedOpening ||
                ship.DungeonType != DungeonTypeEnum.Derelict && ship.DungeonType != DungeonTypeEnum.Station) return limit;
            var definition = ship.Definition.Value;
            if (definition == null || definition.scrapContainerMax <= 0 || definition.scrapContainerMax >= 999 ||
                definition.scrapContainerMin > definition.scrapContainerMax) return limit;
            var random = new System.Random(NativePiloting.Game.Seed ^ ship.InternalId);
            return ship.ScrapMax = random.Next(definition.scrapContainerMin, definition.scrapContainerMax + 1);
        }

        public static void Write(BinaryWriter w, StarSystemInfo system)
        {
            var list = system.Dungeons;
            w.Write(system.InternalId);
            if (list == null) { w.Write((ushort)0); return; }
            if (list.Count > 256) throw new InvalidOperationException("System exceeds network limits.");
            w.Write((ushort)list.Count);
            foreach (var ship in list)
            {
                w.Write(ship.InternalId);
                w.Text(ship.Name);
                w.Write(ship.HaveVisited);
                w.Write(ship.IsQuarantined);
                w.Write(ship.IsDesignedShip);
                w.Write(ship.Age);
                w.Write(ScrapLimit(ship));
                w.Write((int)ship.HullIntegrity);
                w.Write(ship.Coordinates.x);
                w.Write(ship.Coordinates.y);
                int count = ship.InfestationType?.Count ?? 0;
                if (count > 32) throw new InvalidOperationException("Too many infestations.");
                w.Write((byte)count);
                if (count > 0) foreach (var threat in ship.InfestationType) w.Write((int)threat);
            }
        }

        public static MapManifest Read(BinaryReader r)
        {
            var map = new MapManifest { system = r.ReadInt32() };
            int count = r.ReadUInt16();
            if (count > 256) throw new InvalidDataException("Too many ships.");
            map.ships = new Location[count];
            for (int i = 0; i < count; i++)
            {
                var ship = new Location
                {
                    Id = r.ReadInt32(), Name = r.GameName(), Visited = r.ReadBoolean(), Quarantined = r.ReadBoolean(),
                    Designed = r.ReadBoolean(), Age = r.ReadInt32(), Scrap = r.Range(0), Hull = (HullIntegrity)r.ReadInt32(),
                    Coordinates = new Vector3(r.Real(), r.Real(), 0)
                };
                int threats = r.ReadByte();
                if (threats > 32 || !Enum.IsDefined(typeof(HullIntegrity), ship.Hull))
                    throw new InvalidDataException("Invalid ship condition.");
                ship.Threats = new ShipInfestationType[threats];
                for (int n = 0; n < threats; n++)
                {
                    var kind = (ShipInfestationType)r.ReadInt32();
                    if (!Enum.IsDefined(typeof(ShipInfestationType), kind)) throw new InvalidDataException("Invalid infestation.");
                    ship.Threats[n] = kind;
                }
                map.ships[i] = ship;
            }
            return map;
        }

        public bool Apply()
        {
            if (ships.Length == 0) return true;
            var parent = Array.Find(Maps.Systems, s => s.InternalId == system);
            if (parent?.Dungeons == null || parent.Dungeons.Count == 0) return false;
            if (parent.Dungeons.Count != ships.Length) throw new IOException("Ship counts differ. Check installed mods.");
            bool refresh = false;
            foreach (var location in ships)
            {
                DungeonInfo ship = null;
                foreach (var candidate in parent.Dungeons)
                    if (candidate.InternalId == location.Id) { ship = candidate; break; }
                if (ship == null) throw new IOException("Ship IDs differ. Check installed mods.");
                if (ship.Name != location.Name) { ship.Name = location.Name; refresh = true; }
                if (ship.HaveVisited != location.Visited)
                {
                    ship.HaveVisited = location.Visited;
                    GalaxySaveFile.Save(ship.GroupKey, "VISITED", location.Visited);
                    refresh = true;
                }
                if (ship.Age != location.Age)
                    AccessTools.PropertySetter(typeof(DungeonInfo), "Age").Invoke(ship, new object[] { location.Age });
                if (ship.HullIntegrity != location.Hull) ship.HullIntegrity = location.Hull;
                if (ship.ScrapMax != location.Scrap) ship.ScrapMax = location.Scrap;
                if (ship.IsQuarantined != location.Quarantined) ship.IsQuarantined = location.Quarantined;
                if (ship.IsDesignedShip != location.Designed) ship.IsDesignedShip = location.Designed;
                var position = ship.Coordinates;
                if (position.x != location.Coordinates.x || position.y != location.Coordinates.y)
                    ship.Coordinates = new Vector3(location.Coordinates.x, location.Coordinates.y, position.z);
                int n = 0;
                bool same = (ship.InfestationType?.Count ?? 0) == location.Threats.Length;
                if (same) foreach (var threat in location.Threats) same &= ship.InfestationType[n++] == threat;
                if (same) continue;
                ship.ClearInfestationType();
                GalaxySaveFile.Clear(ship.GroupKey, "ITYPE");
                foreach (var threat in location.Threats) ship.AddInfestationType(threat);
            }
            if (refresh)
            {
                parent.Refresh();
                if (Maps.SelectedShip?.Parent == parent) SystemOverlayUI.Instance?.RefreshSelectedDungeon(Maps.SelectedShip);
            }
            return true;
        }
    }
}
