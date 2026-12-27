using System;
using System.Collections.Generic;
using System.IO;

namespace CoopPlay
{
    internal sealed class Compatibility
    {
        internal string Game = "", Api = "";
        readonly Dictionary<string, string> mods = new Dictionary<string, string>(StringComparer.Ordinal);

        internal void Add(string id, string version, string content, string config, bool cosmetic)
        {
            if (!cosmetic) mods.Add(id, version + "/" + content + "/" + config);
        }

        internal void Write(BinaryWriter writer)
        {
            writer.Text(Game);
            writer.Text(Api);
            writer.Size(mods.Count, 128);
            foreach (var pair in mods)
            {
                writer.Text(pair.Key);
                writer.Text(pair.Value);
            }
        }

        internal static Compatibility Read(BinaryReader reader)
        {
            var result = new Compatibility { Game = reader.Text(), Api = reader.Text() };
            int count = reader.Size(128);
            for (int i = 0; i < count; i++)
            {
                string id = reader.GameName(128);
                if (id.Length == 0 || result.mods.ContainsKey(id)) throw new InvalidDataException("Invalid plugin identifier.");
                result.mods.Add(id, reader.Text());
            }
            return result;
        }

        internal string Rejection(Compatibility guest)
        {
            if (Game != guest.Game) return "Duskers version mismatch. Host uses " + Protocol.Line(Game);
            if (Api != guest.Api) return "DuskersAPI version mismatch. Host uses " + Protocol.Line(Api);
            foreach (var entry in mods)
                if (guest.mods.TryGetValue(entry.Key, out var value) && value != entry.Value)
                    return "Different version, content or settings for " + Protocol.Line(entry.Key);
            return null;
        }

        // Keep each side's warning to one chat line, even for a full manifest.
        internal string MissingFrom(Compatibility other)
        {
            string list = null;
            int omitted = 0;
            foreach (string id in mods.Keys)
            {
                if (other.mods.ContainsKey(id)) continue;
                string name = Protocol.Line(id);
                if (list == null) list = name;
                else if (list.Length + 2 + name.Length <= 100) list += ", " + name;
                else omitted++;
            }
            return omitted == 0 ? list : list + " and " + omitted + " more";
        }
    }
}
