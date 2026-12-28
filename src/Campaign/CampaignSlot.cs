using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using DuskersAPI;

namespace CoopPlay
{
    // The only resumable saves are campaigns this computer actually hosted.
    internal sealed class CampaignSlot
    {
        const string Marker = "hosted.txt";
        const string Completed = "completed.txt";
        const string Procedural = "procedural.txt";
        const string Nursery = "nursery.txt";
        public static string Root => Path.Combine(ModdedRun.RootDirectory, "CoopPlay");
        public string Folder { get; private set; }
        public int Seed { get; private set; }
        public OpeningMode Opening { get; private set; }
        public DateTime Saved { get; private set; }

        public static void Record(string folder, int seed)
        {
            File.WriteAllText(Path.Combine(folder, Marker), seed.ToString(CultureInfo.InvariantCulture));
        }

        // Pre-0.15 saves have no opening marker and require the old generator.
        public static void RecordOpening(string folder, OpeningMode opening)
        {
            if (opening != OpeningMode.LegacyNursery)
                File.WriteAllText(Path.Combine(folder, opening == OpeningMode.Nursery ? Nursery : Procedural), "1");
        }

        static OpeningMode ReadOpening(string folder) =>
            File.Exists(Path.Combine(folder, Procedural)) ? OpeningMode.Procedural :
            File.Exists(Path.Combine(folder, Nursery)) ? OpeningMode.Nursery : OpeningMode.LegacyNursery;

        public static void Finish(string folder) =>
            File.WriteAllText(Path.Combine(folder, Completed), DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));

        static bool Local(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

        static int HostedSeed(string directory)
        {
            string id = Path.GetFileName(directory);
            if (id.Length != 32 || !Local(directory)) return 0;
            foreach (char c in id) if (!Uri.IsHexDigit(c)) return 0;
            string marker = Path.Combine(directory, Marker);
            if (!File.Exists(marker) || !Local(marker) || new FileInfo(marker).Length > 16 ||
                !int.TryParse(File.ReadAllText(marker), out int seed) || seed <= 0) return 0;
            return seed;
        }

        // Completed campaigns still count towards the host's upgrade history.
        internal static IEnumerable<string[]> HostedSettings()
        {
            if (!Directory.Exists(Root) || !Local(Root)) yield break;
            var folders = Directory.GetDirectories(Root);
            Array.Sort(folders, StringComparer.Ordinal);
            foreach (var folder in folders)
            {
                string[] lines;
                try
                {
                    if (HostedSeed(folder) == 0) continue;
                    string path = Path.Combine(folder, "gamesave.txt");
                    if (!File.Exists(path) || !Local(path) || new FileInfo(path).Length > 1024 * 1024) continue;
                    lines = File.ReadAllLines(path);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { continue; }
                yield return lines;
            }
        }

        static CampaignSlot Open(string directory)
        {
            int seed = HostedSeed(directory);
            if (seed == 0 || File.Exists(Path.Combine(directory, Completed))) return null;
            string path = directory;
            foreach (string child in new[] { "data", "udata", "DEFAULT", "universedata.txt" })
            {
                path = Path.Combine(path, child);
                if (!Local(path)) return null;
            }
            if (new FileInfo(path).Length == 0) return null;
            return new CampaignSlot {
                Folder = directory, Seed = seed, Opening = ReadOpening(directory), Saved = File.GetLastWriteTimeUtc(path)
            };
        }

        public static CampaignSlot[] List()
        {
            var slots = new List<CampaignSlot>();
            if (Directory.Exists(Root) && Local(Root))
            {
                foreach (var directory in Directory.GetDirectories(Root))
                {
                    try
                    {
                        var campaign = Open(directory);
                        if (campaign != null) slots.Add(campaign);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            slots.Sort((a, b) => b.Saved.CompareTo(a.Saved));
            return slots.ToArray();
        }

        public bool Available() => Open(Folder)?.Seed == Seed;
    }
}
