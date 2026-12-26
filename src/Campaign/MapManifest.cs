using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Some names (including stargates) are rolled on first display. Even with the
    // same seed, independent camera and menu timings can change those rolls.
    internal sealed partial class MapManifest
    {
        struct Location
        {
            public int Id, Original, Number, Age, Scrap;
            public ShipHull Replacement;
            public GalaxyHistory.FormerBerth Former;
            public string Name;
            public bool Visited, Quarantined, Designed;
            public HullIntegrity Hull;
            public Vector3 Coordinates;
            public ShipInfestationType[] Threats;
            public FleetFrame Derelict;
            public TradeStock Stock;
        }

        int system, firstShip, docked;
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

        public static void Write(BinaryWriter w, StarSystemInfo system, bool archive = false)
        {
            // The guest's map audit must not count a private preview as a
            // newly explored system.
            var list = archive && SystemPreview.Temporary == system ? null : system.Dungeons;
            w.Write(system.InternalId);
            if (archive)
            {
                w.Write(GalaxySaveFile.Get(system.GroupKey, "FIRST_SHIP_ID", 0));
                string dock = GalaxySaveFile.Get(system.GroupKey, "LAST_DOCKED_ID", "");
                w.Write(list?.FindIndex(ship => ship.GroupKey == dock) ?? -1);
            }
            if (list == null) { w.Write((ushort)0); return; }
            if (list.Count > 256) throw new InvalidOperationException("System exceeds network limits.");
            w.Write((ushort)list.Count);
            foreach (var ship in list)
            {
                w.Write(ship.InternalId);
                int original = Origin(ship);
                w.Write(original != ship.InternalId);
                if (original != ship.InternalId)
                {
                    w.Write(original);
                    ShipHull.Write(w, ship);
                }
                w.Text(ship.Name);
                w.Write(ship.HaveVisited);
                w.Write(ship.IsQuarantined);
                w.Write(ship.IsDesignedShip);
                w.Write(ship.Age);
                w.Write(ScrapLimit(ship));
                w.Write((int)ship.HullIntegrity);
                w.Write(ship.Coordinates.x);
                w.Write(ship.Coordinates.y);
                WriteThreats(w, ship);
                if (archive)
                {
                    w.Write(ship.Id);
                    if (original != ship.InternalId) GalaxyHistory.FormerBerth.Write(w, ship, original);
                    FleetFrame.WriteDerelict(w, ship);
                    bool trading = ship is TradingPostInfo && ship.HaveVisited;
                    w.Write(trading);
                    if (trading) TradeStock.Write(w, (TradingPostInfo)ship);
                }
            }
        }

        // A reloaded player hull can have no list at all. Preserve the
        // distinction from a generated ship with an empty threat list.
        internal static void WriteThreats(BinaryWriter w, DungeonInfo ship)
        {
            int count = ship.InfestationType?.Count ?? -1;
            if (count > 32) throw new InvalidOperationException("Too many infestations.");
            w.Write((sbyte)count);
            if (count > 0) foreach (var threat in ship.InfestationType) w.Write((int)threat);
        }

        internal static ShipInfestationType[] ReadThreats(BinaryReader r)
        {
            int count = r.ReadSByte();
            if (count < -1 || count > 32) throw new InvalidDataException("Invalid infestation count.");
            if (count == -1) return null;
            var threats = new ShipInfestationType[count];
            for (int i = 0; i < count; i++) threats[i] = r.Kind<ShipInfestationType>();
            return threats;
        }

        public static MapManifest Read(BinaryReader r, bool archive = false)
        {
            var map = new MapManifest { system = r.ReadInt32() };
            if (archive)
            {
                map.firstShip = r.Range(0);
                map.docked = r.Range(-1, 255);
            }
            int count = r.ReadUInt16();
            if (count > 256 || archive && map.docked >= count) throw new InvalidDataException("Invalid system roster.");
            map.ships = new Location[count];
            for (int i = 0; i < count; i++)
            {
                int id = r.Range(0);
                bool replaced = r.ReadBoolean();
                var ship = new Location
                {
                    Id = id, Original = replaced ? r.Range(0) : id, Replacement = replaced ? ShipHull.Read(r) : null,
                    Name = r.GameName(), Visited = r.ReadBoolean(), Quarantined = r.ReadBoolean(),
                    Designed = r.ReadBoolean(), Age = r.ReadInt32(), Scrap = r.Range(0), Hull = r.Kind<HullIntegrity>(),
                    Coordinates = new Vector3(r.Real(), r.Real(), 0), Threats = ReadThreats(r)
                };
                if (archive)
                {
                    ship.Number = r.Range(0);
                    if (replaced) ship.Former = GalaxyHistory.FormerBerth.Read(r);
                    ship.Derelict = FleetFrame.ReadDerelict(r);
                    if (r.ReadBoolean()) ship.Stock = TradeStock.Read(r);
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
            Apply(parent);
            return true;
        }

        void Apply(StarSystemInfo parent)
        {
            if (parent.Dungeons.Count != ships.Length) throw new IOException("Ship counts differ. Check installed mods.");
            bool refresh = RestoreBerths(parent);
            for (int i = 0; i < ships.Length; i++)
            {
                var location = ships[i];
                var ship = parent.Dungeons[i];
                if (location.Derelict != null)
                {
                    if (ship.Id != location.Number)
                    {
                        if (location.Number == 0) GalaxySaveFile.Clear(ship.GroupKey, "ID");
                        else ship.Id = location.Number;
                    }
                    location.Replacement?.ApplyGeneration(ship);
                    location.Former?.Apply(ship);
                }
                location.Derelict?.ApplyDerelict(ship);
                location.Stock?.Apply(ship as TradingPostInfo);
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
                if (ship.IsQuarantined != location.Quarantined)
                {
                    ship.IsQuarantined = location.Quarantined;
                    refresh = true;
                }
                if (ship.IsDesignedShip != location.Designed) ship.IsDesignedShip = location.Designed;
                var position = ship.Coordinates;
                if (position.x != location.Coordinates.x || position.y != location.Coordinates.y)
                    ship.Coordinates = new Vector3(location.Coordinates.x, location.Coordinates.y, position.z);
                int n = 0;
                bool same = ship.InfestationType?.Count == location.Threats?.Length;
                if (same && location.Threats != null)
                    foreach (var threat in location.Threats) same &= ship.InfestationType[n++] == threat;
                if (same) continue;
                if (location.Replacement != null)
                    Authority.Set(ship, "InfestationType", location.Threats == null ? null :
                        new List<ShipInfestationType>(location.Threats));
                else
                {
                    ship.ClearInfestationType();
                    GalaxySaveFile.Clear(ship.GroupKey, "ITYPE");
                    if (location.Threats == null) Authority.Set(ship, "InfestationType", null);
                    else ship.AddRangeInfestationType(new List<ShipInfestationType>(location.Threats));
                }
                refresh = true;
            }
            if (refresh)
            {
                parent.Refresh();
                if (Maps.SelectedShip?.Parent == parent) MapDisplay.Refresh();
            }
        }
    }
}
