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
                string value = reader.Text();
                if (value.IndexOf('/') < 1) throw new InvalidDataException("Invalid plugin version.");
                result.mods.Add(id, value);
            }
            return result;
        }

        // Only the first separator is unambiguous. Base64 content hashes can contain slashes.
        static string VersionOf(string value) => value.Substring(0, value.IndexOf('/'));

        internal string Rejection(Compatibility guest)
        {
            foreach (var entry in mods)
                if (guest.mods.TryGetValue(entry.Key, out var value) && value != entry.Value &&
                    VersionOf(value) == VersionOf(entry.Value))
                    return "Different content or settings for " + Protocol.Line(entry.Key);
            return null;
        }

        internal string MissingFrom(Compatibility other) => ModList(id => !other.mods.ContainsKey(id));

        internal string DifferentVersions(Compatibility other) => ModList(id =>
            other.mods.TryGetValue(id, out var value) && VersionOf(value) != VersionOf(mods[id]));

        // Keep each warning to one chat line, even for a full manifest.
        string ModList(Func<string, bool> include)
        {
            string list = null;
            int omitted = 0;
            foreach (string id in mods.Keys)
            {
                if (!include(id)) continue;
                string name = Protocol.Line(id);
                if (list == null) list = name;
                else if (list.Length + 2 + name.Length <= 100) list += ", " + name;
                else omitted++;
            }
            return omitted == 0 ? list : list + " and " + omitted + " more";
        }
    }
}
