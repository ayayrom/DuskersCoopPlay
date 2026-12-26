using System.Collections.Generic;
using System.IO;

namespace CoopPlay
{
    // Only numeric destinations cross the connection. Keep the installed
    // log resource names and the local objective definition.
    internal sealed class ResearchOutposts
    {
        sealed class Location
        {
            public string Ship, System, Galaxy;
        }

        readonly Dictionary<string, Location> locations = new Dictionary<string, Location>();

        internal static void Write(BinaryWriter w)
        {
            var file = GalaxyProcessor.ObjectiveFile;
            var groups = file?.GetGroupsByName("RO_OBJ_");
            w.Size(groups?.Count ?? 0, 4096);
            if (groups == null) return;
            foreach (string group in groups)
            {
                w.Write(GalaxyHistory.Id(group, "RO_OBJ_"));
                w.Write(GalaxyHistory.Id(file.GetSetting(group, "SYS", ""), "SYS_"));
                w.Write(GalaxyHistory.Id(file.GetSetting(group, "GXY", ""), "GX_"));
            }
        }

        internal static ResearchOutposts Read(BinaryReader r)
        {
            var research = new ResearchOutposts();
            int count = r.Size(4096);
            for (int i = 0; i < count; i++)
            {
                var location = new Location {
                    Ship = "OBJ_" + r.Range(0), System = "SYS_" + r.Range(0), Galaxy = "GX_" + r.Range(0)
                };
                string group = "RO_" + location.Ship;
                if (research.locations.ContainsKey(group)) throw new InvalidDataException("Duplicate research outpost.");
                research.locations.Add(group, location);
            }
            return research;
        }

        internal void Apply()
        {
            var file = GalaxyProcessor.ObjectiveFile;
            if (file == null) return;
            bool editing = false;
            try
            {
                foreach (string group in file.GetGroupsByName("RO_OBJ_"))
                {
                    if (locations.ContainsKey(group)) continue;
                    if (!editing) file.BeginBatchEdit();
                    editing = true;
                    file.RemoveGroupSettings(group);
                }
                foreach (var pair in locations)
                {
                    var item = pair.Value;
                    if (file.GetSetting(pair.Key, "KEY", "") == item.Ship &&
                        file.GetSetting(pair.Key, "SYS", "") == item.System &&
                        file.GetSetting(pair.Key, "GXY", "") == item.Galaxy) continue;
                    if (!editing) file.BeginBatchEdit();
                    editing = true;
                    file.SaveSetting(pair.Key, "KEY", item.Ship);
                    file.SaveSetting(pair.Key, "SYS", item.System);
                    file.SaveSetting(pair.Key, "GXY", item.Galaxy);
                }
            }
            finally { if (editing) file.EndBatchEdit(); }
        }
    }
}
