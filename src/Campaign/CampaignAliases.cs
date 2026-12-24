using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using UnityEngine;

namespace CoopPlay
{
    internal static class CampaignAliases
    {
        public static void Load()
        {
            string path = GameFileHelper.AliasFullPath();
            if (!File.Exists(path)) Import(path);
            // This also creates the game's defaults if neither profile had aliases.
            CommandHelper.ReloadAliasFile(false);
        }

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

        static void Import(string destination)
        {
            string root = ModdedRun.RootDirectory;
            const string suffix = "-Modded";
            var modded = Read(root);
            // DuskersAPI appends "-Modded" to the original game profile path.
            var vanilla = root.EndsWith(suffix, StringComparison.Ordinal)
                ? Read(root.Substring(0, root.Length - suffix.Length)) : new string[0];
            if (modded.Length == 0 && vanilla.Length == 0) return;

            // A fresh modded profile already contains stock commands. Let a
            // player's vanilla overrides win over those, but prefer modded edits.
            var defaults = Resources.Load("Data/alias") as TextAsset;
            var stock = new HashSet<string>((defaults?.text ?? "").Split('\r', '\n'));
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lines = new List<string>();
            void Add(string line)
            {
                int separator = line.IndexOf('=');
                if (separator <= 0 || separator == line.Length - 1 || separator != line.LastIndexOf('=')) return;
                if (names.Add(line.Substring(0, separator).Trim())) lines.Add(line);
            }
            foreach (string line in modded) if (!stock.Contains(line)) Add(line);
            foreach (string line in vanilla) Add(line);
            foreach (string line in modded) if (stock.Contains(line)) Add(line);
            File.WriteAllLines(destination, lines.ToArray());
        }

        static string[] Read(string directory)
        {
            string path = Path.Combine(directory, "alias.txt");
            try
            {
                if (File.Exists(path) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0 &&
                    (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                    return File.ReadAllLines(path);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                Debug.LogWarning("CoopPlay could not import aliases from " + directory);
            }
            return new string[0];
        }
    }
}
