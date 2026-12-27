using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using UnityEngine;

namespace CoopPlay
{
    internal static class CampaignAliases
    {
        // The main menu opens the modded solo profile. A co-op slot then
        // inherits that player's merged shortcuts, including any solo edits.
        public static void Load(ModContext owner)
        {
            string root = ModdedRun.RootDirectory;
            bool solo = SessionProfile.Current == null;
            const string suffix = "-Modded";
            if (solo && !root.EndsWith(suffix, StringComparison.Ordinal)) return;
            string source = solo ? root.Substring(0, root.Length - suffix.Length) : root;
            try
            {
                string path = GameFileHelper.AliasFullPath();
                string from = Path.Combine(source, "alias.txt");
                if (File.Exists(from) && Local(source) && Local(from) && (!File.Exists(path) || Local(path)))
                    Import(owner.Storage(SaveScope.Profile), File.ReadAllLines(from), path);
                else if (solo) return;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                error is InvalidDataException)
            {
                Debug.LogWarning("CoopPlay could not import aliases from " + source + ": " + error.Message);
                if (solo) return;
            }
            // Switching profiles must refresh the native cache even if the
            // destination already existed or there was nothing to import.
            CommandHelper.ReloadAliasFile(false);
        }

        static bool Local(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

        // The editor hides the console before reading the file and truncates
        // it on save. Check both permissions before giving it input focus.
        public static bool CanEdit()
        {
            try
            {
                using (File.Open(GameFileHelper.AliasFullPath(), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    return true;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                return false;
            }
        }

        static string Name(string line)
        {
            int separator = line.IndexOf('=');
            if (separator <= 0 || separator != line.LastIndexOf('=') ||
                line.Substring(separator + 1).Trim().Length == 0) return null;
            string name = line.Substring(0, separator).Trim();
            return name.Length == 0 ? null : name;
        }

        static void Import(ModStorage storage, string[] source, string destination)
        {
            const string key = "inherited-aliases";
            bool exists = File.Exists(destination);
            var lines = exists ? new List<string>(File.ReadAllLines(destination)) : new List<string>();
            var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < lines.Count; i++)
            {
                string name = Name(lines[i]);
                if (name != null && !positions.ContainsKey(name)) positions.Add(name, i);
            }

            // Only replace defaults and unedited imports. Remember the last
            // source so later changes can follow the player across launches.
            string previous = storage.Read(key);
            var inherited = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in (previous ?? "").Split('\n'))
            {
                string name = Name(line);
                if (name != null && !inherited.ContainsKey(name)) inherited.Add(name, line);
            }
            var defaults = Resources.Load("Data/alias") as TextAsset;
            var stock = new HashSet<string>((defaults?.text ?? "").Split('\r', '\n'));
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool changed = false;
            foreach (string line in source)
            {
                string name = Name(line);
                if (name == null || !names.Add(name)) continue;
                inherited.TryGetValue(name, out string prior);
                if (positions.TryGetValue(name, out int index))
                {
                    string local = lines[index];
                    if (local == line || local != prior && !stock.Contains(local)) continue;
                    lines[index] = line;
                }
                else
                {
                    // An entry removed in the editor is also a local edit.
                    if (exists && prior != null) continue;
                    lines.Add(line);
                }
                changed = true;
            }
            if (changed) Save(destination, lines.ToArray(), exists);
            string snapshot = string.Join("\n", source);
            if (snapshot != previous) storage.Write(key, snapshot);
        }

        static void Save(string path, string[] lines, bool exists)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllLines(temp, lines);
                if (exists) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
