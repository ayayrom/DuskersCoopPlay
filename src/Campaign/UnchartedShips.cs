using System;
using System.Collections.Generic;
using System.IO;

namespace CoopPlay
{
    internal sealed partial class GalaxyHistory
    {
        internal static void RemoveUnchartedShip(SettingsFile map, string key)
        {
            // Leave any private notes or other mods' fields intact.
            foreach (string field in shipFields) map.RemoveSetting(key, field);
            foreach (string field in ObjectiveTargets.Fields) map.RemoveSetting(key, field);
            map.RemoveSetting(key, "P");
            if (map.GetGroupData(key)?.Count == 0) map.RemoveGroupSettings(key);
        }

        // Universe creation saves the fleet of each system before it has any
        // display numbers. Older campaigns can have a different roster even
        // with the same seed. Restore those rolls without revealing the map.
        sealed class UnchartedShips
        {
            readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();

            struct Entry
            {
                public string Parent;
                public string[] Fields;
            }

            static List<string> Groups(SettingsFile map)
            {
                var list = new List<string>();
                foreach (string key in map.GetGroupsByName("OBJ_"))
                {
                    if (SystemPreview.IsPrivateGate(map, key)) continue;
                    string parent = map.GetSetting(key, "P", "");
                    if (parent.StartsWith("SYS_", StringComparison.Ordinal) &&
                        map.GetSetting(parent, "FIRST_SHIP_ID", 0) == 0) list.Add(key);
                }
                list.Sort(StringComparer.Ordinal);
                return list;
            }

            internal static void Write(BinaryWriter w, SettingsFile map)
            {
                var groups = Groups(map);
                w.Size(groups.Count, 16384);
                foreach (string key in groups)
                {
                    w.Write(Id(key, "OBJ_"));
                    w.Write(Id(map.GetSetting(key, "P", ""), "SYS_"));
                    WriteFields(w, map, key, shipFields);
                }
            }

            internal static UnchartedShips Read(BinaryReader r)
            {
                var ships = new UnchartedShips();
                int count = r.Size(16384);
                for (int i = 0; i < count; i++)
                {
                    string key = "OBJ_" + r.Range(0);
                    if (ships.entries.ContainsKey(key)) throw new InvalidDataException("Duplicate uncharted ship.");
                    ships.entries.Add(key, new Entry {
                        Parent = "SYS_" + r.Range(0), Fields = ReadFields(r, shipFields)
                    });
                }
                return ships;
            }

            internal void Apply(SettingsFile map)
            {
                var local = Groups(map);
                foreach (var pair in entries)
                {
                    var entry = pair.Value;
                    string current = map.GetSetting(pair.Key, "P", "");
                    if (map.GetSetting(entry.Parent, "FIRST_SHIP_ID", 0) != 0 ||
                        current.Length != 0 && map.GetSetting(current, "FIRST_SHIP_ID", 0) != 0)
                        throw new InvalidDataException("Uncharted ship overlaps an explored system.");
                    if (current != entry.Parent) map.SaveSetting(pair.Key, "P", entry.Parent);
                    SaveFields(map, pair.Key, shipFields, entry.Fields);
                }
                foreach (string extra in local)
                    if (!entries.ContainsKey(extra)) RemoveUnchartedShip(map, extra);
            }
        }
    }
}
