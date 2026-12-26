using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;

namespace CoopPlay
{
    // A new host needs earlier stops and objective assignments across the
    // universe. The route is separate so unvisited galaxies stay hidden.
    internal sealed partial class GalaxyHistory
    {
        sealed class SavedGalaxy
        {
            public int Galaxy;
            public byte[] Progress;
        }

        SavedGalaxy[] maps;
        int[] route;
        ObjectiveTargets targets;
        UnchartedShips uncharted;
        ResearchOutposts research;
        Opening opening;

        internal static int Id(string key, string prefix)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(key.Substring(prefix.Length), out int id) && id >= 0) return id;
            throw new InvalidDataException("Invalid saved " + prefix + " identifier.");
        }

        sealed class SavedMap : SettingsFile
        {
            public SavedMap(string path)
            {
                if (!File.Exists(path) || !LoadSettingFile(path)) throw new IOException("Missing galaxy data.");
            }
        }

        // Field positions are part of the protocol. Never take a path,
        // arbitrary setting key, log file or private map note from a peer.
        static readonly string[] systemFields = {
            "ID", "NAME", "FIRST_SHIP_ID", "LAST_DOCKED_ID", "LAST_SELECTED_ID", "SCNTYPE",
            "VIEWED", "VISITED", "SG_VISITED", "SS"
        };
        static readonly string[] shipFields = {
            "ID", "NAME", "VISITED", "ITYPE", "AGE", "HULL", "QUARANTINE", "ORIG_ID",
            "DTYPE", "DEFNAME", "DEFCLASS", "DMIN", "DMAX", "SHP_FXD_TYPE", "SEED_C", "SEED_D",
            "MAX_PFUEL", "MAX_SCRAP", "SD", "EPIDX", "BKIMGID",
            "SCRAP", "F_PROP_R", "F_JUMP", "SLOTS"
        };

        static void WriteFields(BinaryWriter w, SettingsFile map, string group, string[] fields)
        {
            int mask = 0;
            for (int i = 0; i < fields.Length; i++)
                if (!string.IsNullOrEmpty(map.GetSetting(group, fields[i], ""))) mask |= 1 << i;
            w.Write(mask);
            for (int i = 0; i < fields.Length; i++)
            {
                if ((mask & 1 << i) == 0) continue;
                string key = fields[i];
                switch (key)
                {
                    case "NAME": case "DEFNAME": case "DEFCLASS": case "ITYPE":
                        w.Text(map.GetSetting(group, key, "")); break;
                    case "LAST_DOCKED_ID": case "LAST_SELECTED_ID": case "ORIG_ID":
                        w.Write(Id(map.GetSetting(group, key, ""), "OBJ_")); break;
                    case "DMIN": case "DMAX":
                        w.Write(map.GetSetting(group, key, 0f)); break;
                    case "VIEWED": case "VISITED": case "SG_VISITED": case "SS": case "QUARANTINE": case "SD":
                        w.Write(map.GetSetting(group, key, false)); break;
                    default:
                        w.Write(map.GetSetting(group, key, 0)); break;
                }
            }
        }

        static string Value(BinaryReader r, string key)
        {
            switch (key)
            {
                case "NAME": case "DEFNAME": case "DEFCLASS": return r.GameName();
                case "ITYPE": return ShipHull.ReadThreats(r);
                case "SLOTS": return r.Range(0, 32).ToString();
                case "LAST_DOCKED_ID": case "LAST_SELECTED_ID": case "ORIG_ID": return "OBJ_" + r.Range(0);
                case "DMIN": case "DMAX": return r.Real().ToString();
                case "VIEWED": case "VISITED": case "SG_VISITED": case "SS": case "QUARANTINE": case "SD":
                    return r.ReadBoolean().ToString();
                case "SEED_C": case "SEED_D": case "AGE": return r.ReadInt32().ToString();
                case "DTYPE": return ((int)r.Kind<DungeonTypeEnum>()).ToString();
                case "SHP_FXD_TYPE": return ((int)r.Kind<ShipUpgradeType>()).ToString();
                case "HULL": return ((int)r.Kind<HullIntegrity>()).ToString();
                case "SCNTYPE": return r.Range(0, 1).ToString();
                case "EPIDX": return r.Range(0, 63).ToString();
                case "BKIMGID": case "F_JUMP": return r.Range(-1).ToString();
                default: return r.Range(0).ToString();
            }
        }

        static string[] ReadFields(BinaryReader r, string[] fields)
        {
            int mask = r.Range(0, (1 << fields.Length) - 1);
            var values = new string[fields.Length];
            for (int i = 0; i < fields.Length; i++)
                if ((mask & 1 << i) != 0) values[i] = Value(r, fields[i]);
            return values;
        }

        static void SaveFields(SettingsFile map, string group, string[] fields, string[] values)
        {
            for (int i = 0; i < fields.Length; i++)
            {
                string key = fields[i];
                if (map.GetSetting(group, key, "") == (values[i] ?? "")) continue;
                if (values[i] == null) map.RemoveSetting(group, key);
                else map.SaveSetting(group, key, values[i]);
            }
        }

        static byte[] Capture(SavedMap map)
        {
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream))
            {
                w.Text(map.GetSetting("DATA", ""));
                var path = map.GetSetting("VISITED_STAR_SYSTEMS", "")
                    .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                w.Size(path.Length, 16384);
                foreach (var number in path) w.Write(int.Parse(number));
                var systems = map.GetGroupsByName("SYS_");
                w.Size(systems.Count, 2048);
                foreach (var system in systems)
                {
                    w.Write(Id(system, "SYS_"));
                    WriteFields(w, map, system, systemFields);
                    if (map.GetSetting(system, "FIRST_SHIP_ID", 0) == 0) continue;
                    var ships = map.GetGroupsWithSettings("OBJ_", "P", system);
                    w.Size(ships.Count, 512);
                    foreach (var ship in ships)
                    {
                        w.Write(Id(ship, "OBJ_"));
                        WriteFields(w, map, ship, shipFields);
                        if (Traded(map, ship)) TradeStock.WriteSaved(w, ship);
                    }
                }
                StoredMount.Write(w, map);
                UnchartedShips.Write(w, map);
                ObjectiveTargets.Write(w, map);
                return stream.ToArray();
            }
        }

        static bool Traded(SavedMap map, string ship) =>
            map.GetSetting(ship, "DTYPE", -1) == (int)DungeonTypeEnum.AutoTrade &&
            map.GetSetting(ship, "VISITED", false);

        static void Restore(SavedMap map, byte[] bytes)
        {
            using (var r = new BinaryReader(new MemoryStream(bytes, false)))
            {
                if (r.GameName() != map.GetSetting("DATA", "")) throw new IOException("Different saved galaxy map.");
                var path = new string[r.Size(16384)];
                for (int i = 0; i < path.Length; i++) path[i] = r.Range(0).ToString();
                var seen = new HashSet<string>();
                var stock = new Dictionary<string, TradeStock.SavedItem[]>();
                // This is a detached settings object. Commit the edit only
                // after parsing the entire record against the local map.
                map.BeginBatchEdit();
                if (path.Length == 0) map.RemoveSetting("VISITED_STAR_SYSTEMS");
                else map.SaveSetting("VISITED_STAR_SYSTEMS", string.Join(",", path));
                int systems = r.Size(2048);
                for (int i = 0; i < systems; i++)
                {
                    string system = "SYS_" + r.Range(0);
                    if (!seen.Add(system) || !map.GroupExists(system)) throw new IOException("Unexpected saved system.");
                    SaveFields(map, system, systemFields, ReadFields(r, systemFields));
                    if (map.GetSetting(system, "FIRST_SHIP_ID", 0) == 0) continue;
                    int ships = r.Size(512);
                    for (int j = 0; j < ships; j++)
                    {
                        string ship = "OBJ_" + r.Range(0);
                        if (!seen.Add(ship)) throw new InvalidDataException("Duplicate saved ship.");
                        map.SaveSetting(ship, "P", system);
                        SaveFields(map, ship, shipFields, ReadFields(r, shipFields));
                        if (Traded(map, ship)) stock.Add(ship, TradeStock.ReadSaved(r));
                    }
                }
                var mounts = StoredMount.Read(r);
                UnchartedShips.Read(r).Apply(map);
                ObjectiveTargets.Read(r).Apply(map);
                if (r.BaseStream.Position != bytes.Length) throw new InvalidDataException("Trailing galaxy data.");
                StoredMount.Apply(map, mounts);
                foreach (var entry in stock) TradeStock.Save(entry.Key, entry.Value);
                map.EndBatchEdit();
            }
        }

        // Only the live galaxy normally changes. Invalidate a cached map on
        // entry and whenever a reset or profile switch changes its file.
        internal sealed class Cache
        {
            sealed class Entry
            {
                public string Path;
                public DateTime Time;
                public byte[] Bytes;
            }

            readonly Dictionary<int, Entry> entries = new Dictionary<int, Entry>();

            internal void Enter(int galaxy) => entries.Remove(galaxy);

            internal byte[] Progress(int galaxy, byte[] restore = null)
            {
                var path = Path.Combine(GameFileHelper.GetCurrentDataUniverseLocation(), "gd_" + galaxy + ".txt");
                var time = File.GetLastWriteTimeUtc(path);
                if (entries.TryGetValue(galaxy, out var entry) && entry.Path == path && entry.Time == time &&
                    (restore == null || Protocol.Matches(entry.Bytes, restore))) return entry.Bytes;
                var map = new SavedMap(path);
                var local = Capture(map);
                if (restore == null) restore = local;
                else if (!Protocol.Matches(local, restore))
                {
                    Restore(map, restore);
                    time = File.GetLastWriteTimeUtc(path);
                }
                entries[galaxy] = new Entry { Path = path, Time = time, Bytes = restore };
                return restore;
            }
        }

        internal static void Write(BinaryWriter w, Cache cache)
        {
            var path = UniverseSaveFile.Get("GHOP", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            w.Size(path.Length, 4096);
            foreach (string key in path) w.Write(Id(key, "GX_"));

            int current = GalaxySaveFile.CurrentGalaxyID;
            cache.Enter(current);
            var nodes = Maps.Galaxies;
            w.Size(nodes.Length, 4096);
            foreach (var node in nodes)
            {
                int galaxy = node.InternalID;
                w.Write(galaxy);
                if (galaxy == current) continue;
                byte[] bytes = cache.Progress(galaxy);
                w.Write(bytes.Length);
                w.Write(bytes);
            }
            UnchartedShips.Write(w, ObjectiveTargets.Active);
            ObjectiveTargets.Write(w, ObjectiveTargets.Active);
            ResearchOutposts.Write(w);
            Opening.Write(w);
        }

        internal static GalaxyHistory Read(BinaryReader r, int current)
        {
            var history = new GalaxyHistory { route = new int[r.Size(4096)] };
            for (int i = 0; i < history.route.Length; i++) history.route[i] = r.Range(0);
            history.maps = new SavedGalaxy[r.Size(4096)];
            var seen = new HashSet<int>();
            for (int i = 0; i < history.maps.Length; i++)
            {
                var map = history.maps[i] = new SavedGalaxy { Galaxy = r.Range(0) };
                if (!seen.Add(map.Galaxy)) throw new InvalidDataException("Duplicate galaxy.");
                if (map.Galaxy == current) continue;
                int length = r.Range(1, Protocol.MaxWorld);
                map.Progress = r.ReadBytes(length);
                if (map.Progress.Length != length) throw new EndOfStreamException();
            }
            foreach (int id in history.route)
                if (!seen.Remove(id)) throw new InvalidDataException("Invalid galaxy route.");
            history.uncharted = UnchartedShips.Read(r);
            history.targets = ObjectiveTargets.Read(r);
            history.research = ResearchOutposts.Read(r);
            history.opening = Opening.Read(r);
            return history;
        }

        internal void Apply(Cache cache)
        {
            int current = GalaxySaveFile.CurrentGalaxyID;
            var nodes = new HashSet<int>();
            foreach (var node in Maps.Galaxies) nodes.Add(node.InternalID);
            if (maps.Length != nodes.Count) throw new IOException("Wrong galaxy count.");
            foreach (var map in maps)
                if (!nodes.Contains(map.Galaxy) || (map.Galaxy == current) != (map.Progress == null))
                    throw new IOException("Invalid galaxy in route.");
            cache.Enter(current);
            UniverseSaveFile.BeginBatch();
            try
            {
                var path = string.Join(",", Array.ConvertAll(route, id => "GX_" + id));
                if (UniverseSaveFile.Get("GHOP", "") != path) UniverseSaveFile.Save("GHOP", path);
                foreach (var map in maps)
                    if (map.Progress != null) cache.Progress(map.Galaxy, map.Progress);
                GalaxySaveFile.BeginBatch();
                try
                {
                    uncharted.Apply(ObjectiveTargets.Active);
                    targets.Apply(ObjectiveTargets.Active);
                }
                finally { GalaxySaveFile.EndBatch(); }
                research.Apply();
                opening?.Apply();
            }
            finally { UniverseSaveFile.EndBatch(); }
        }
    }
}
