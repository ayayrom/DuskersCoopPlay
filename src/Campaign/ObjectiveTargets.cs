using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;

namespace CoopPlay
{
    // UniverseProcessor rolls a small number of story targets after building
    // the maps. They can be assigned to ships with no visit or display ID yet.
    internal sealed class ObjectiveTargets
    {
        static readonly System.Reflection.FieldInfo live =
            AccessTools.Field(typeof(GalaxySaveFile), "_settingFileInstance");
        internal static SettingsFile Active => (SettingsFile)live.GetValue(null);
        internal static readonly string[] Fields = { "AI", "SP", "OBJPAN", "px30", "PD1" };
        readonly Dictionary<string, int[]> values = new Dictionary<string, int[]>();

        static IEnumerable<string> Groups(SettingsFile map)
        {
            foreach (string group in map.GetGroupsByName("SYS_")) yield return group;
            foreach (string group in map.GetGroupsByName("OBJ_")) yield return group;
        }

        internal static void Write(BinaryWriter w, SettingsFile map)
        {
            var groups = new List<string>();
            foreach (string group in Groups(map))
                foreach (string field in Fields)
                    if (map.GetSetting(group, field, 0) > 0) { groups.Add(group); break; }
            w.Size(groups.Count, 4096);
            foreach (string group in groups)
            {
                bool system = group.StartsWith("SYS_", StringComparison.Ordinal);
                w.Write(system);
                w.Write(GalaxyHistory.Id(group, system ? "SYS_" : "OBJ_"));
                foreach (string field in Fields) w.Write(checked((byte)map.GetSetting(group, field, 0)));
            }
        }

        internal static ObjectiveTargets Read(BinaryReader r)
        {
            var targets = new ObjectiveTargets();
            int count = r.Size(4096);
            for (int i = 0; i < count; i++)
            {
                string group = (r.ReadBoolean() ? "SYS_" : "OBJ_") + r.Range(0);
                var fields = Array.ConvertAll(Fields, _ => (int)r.ReadByte());
                if (targets.values.ContainsKey(group) || Array.Exists(fields, n => n > 64))
                    throw new InvalidDataException("Invalid objective target.");
                targets.values.Add(group, fields);
            }
            return targets;
        }

        internal void Apply(SettingsFile map)
        {
            bool editing = false;
            try
            {
                foreach (string group in Groups(map))
                {
                    values.TryGetValue(group, out var record);
                    for (int i = 0; i < Fields.Length; i++)
                    {
                        int target = record?[i] ?? 0;
                        if (map.GetSetting(group, Fields[i], 0) == target) continue;
                        if (!editing) map.BeginBatchEdit();
                        editing = true;
                        if (target == 0) map.RemoveSetting(group, Fields[i]);
                        else map.SaveSetting(group, Fields[i], target.ToString());
                    }
                }
            }
            finally { if (editing) map.EndBatchEdit(); }
        }
    }
}
