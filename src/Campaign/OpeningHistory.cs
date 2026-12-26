using System;
using System.Collections.Generic;
using System.IO;

namespace CoopPlay
{
    internal sealed partial class GalaxyHistory
    {
        // The scripted opening keeps two separate fleets. Reopening the
        // galaxy regenerates the displayed models from the current roster.
        // Resetting the player can instead revert to the original copy.
        sealed class Opening
        {
            const string SystemKey = "SYS_NURSERY";
            static readonly string[] prefixes = { "OBJN_", "COPY_OBJN_" };
            readonly Dictionary<string, string[]> records = new Dictionary<string, string[]>();
            int? seed;

            internal static void Write(BinaryWriter w)
            {
                bool scripted = NativePiloting.Game?.ScriptedOpening == true;
                w.Write(scripted);
                if (!scripted) return;
                var data = UniverseSaveFile.Instance;
                bool hasSeed = data.GetSetting(SystemKey, "SEED", "").Length != 0;
                w.Write(hasSeed);
                if (hasSeed) w.Write(data.GetSetting(SystemKey, "SEED", 0));
                foreach (string prefix in prefixes)
                {
                    var keys = data.GetGroupsWithSettings(prefix, "P", SystemKey);
                    keys.Sort(StringComparer.Ordinal);
                    w.Size(keys.Count, 64);
                    foreach (string key in keys)
                    {
                        w.Write(Id(key, prefix));
                        WriteFields(w, data, key, shipFields);
                    }
                }
            }

            internal static Opening Read(BinaryReader r)
            {
                if (!r.ReadBoolean()) return null;
                var opening = new Opening();
                if (r.ReadBoolean()) opening.seed = r.ReadInt32();
                int index = Array.IndexOf(shipFields, "EPIDX");
                foreach (string prefix in prefixes)
                {
                    var indices = new HashSet<string>();
                    int count = r.Size(64);
                    for (int i = 0; i < count; i++)
                    {
                        string key = prefix + r.Range(0);
                        var values = ReadFields(r, shipFields);
                        if (values[index] == null || !indices.Add(values[index]) || opening.records.ContainsKey(key))
                            throw new InvalidDataException("Invalid scripted opening roster.");
                        opening.records.Add(key, values);
                    }
                }
                return opening;
            }

            internal void Apply()
            {
                if (NativePiloting.Game?.ScriptedOpening != true)
                    throw new InvalidDataException("Unexpected scripted opening.");
                var data = UniverseSaveFile.Instance;
                if (!seed.HasValue) data.RemoveSetting(SystemKey, "SEED");
                else if (data.GetSetting(SystemKey, "SEED", "") != seed.Value.ToString())
                    data.SaveSetting(SystemKey, "SEED", seed.Value.ToString());
                foreach (string prefix in prefixes)
                    foreach (var key in data.GetGroupsWithSettings(prefix, "P", SystemKey))
                        if (!records.ContainsKey(key)) data.RemoveGroupSettings(key);
                foreach (var record in records)
                {
                    if (data.GetSetting(record.Key, "P", "") != SystemKey) data.SaveSetting(record.Key, "P", SystemKey);
                    SaveFields(data, record.Key, shipFields, record.Value);
                }
            }
        }
    }
}
