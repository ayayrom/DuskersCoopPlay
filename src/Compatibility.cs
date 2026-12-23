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

        internal string Difference(Compatibility guest)
        {
            if (Game != guest.Game) return "Duskers version mismatch. Host uses " + Protocol.Line(Game);
            if (Api != guest.Api) return "DuskersAPI version mismatch. Host uses " + Protocol.Line(Api);
            foreach (var entry in mods)
            {
                if (!guest.mods.TryGetValue(entry.Key, out var value)) return "Missing gameplay mod " + Protocol.Line(entry.Key);
                if (value != entry.Value) return "Different version, content or settings for " + Protocol.Line(entry.Key);
            }
            foreach (var entry in guest.mods)
                if (!mods.ContainsKey(entry.Key)) return "Host lacks gameplay mod " + Protocol.Line(entry.Key);
            return null;
        }
    }
}
