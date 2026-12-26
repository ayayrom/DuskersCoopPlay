using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // The first jump gives a group of galaxies a random ID. A guest can
    // arrive by replaying just the last jump, skipping the entire merge.
    internal sealed class Constellations
    {
        static readonly AccessTools.FieldRef<UniverseMapManager, List<UniverseConstelation>> menu =
            AccessTools.FieldRefAccess<UniverseMapManager, List<UniverseConstelation>>("constelationList");
        static readonly AccessTools.FieldRef<UniverseMapManager, UniverseConstelation> highlighted =
            AccessTools.FieldRefAccess<UniverseMapManager, UniverseConstelation>("HighlightedConstelation");
        static readonly MethodInfo refresh = AccessTools.Method(typeof(UniverseMapManager), "RefreshConstelation");

        sealed class Entry
        {
            public int Id, Count;
            public string Name, Last;
            public int[] Members;
        }

        Entry[] entries;

        // A direct jump followed by EndTravelMode can leave the parent key
        // intact while clearing the provisional visit. Native loading only
        // attaches visited galaxies. Keep the saved links without awarding
        // another visit or changing the crew's travel statistics.
        [HarmonyPatch(typeof(UniverseMapManager), nameof(UniverseMapManager.GenerateUniverse))]
        internal static class Load
        {
            static void Postfix(UniverseMapManager __instance)
            {
                if (!OnlineRun.Active || __instance.CountConstelation == 0) return;
                var groups = menu(__instance);
                foreach (var galaxy in __instance.GetPlacedNodes())
                {
                    if (galaxy.constellation != null) continue;
                    string key = UniverseSaveFile.Get(galaxy.GroupKey, "P", "");
                    if (key.Length == 0) continue;
                    var group = groups.Find(g => g.GroupKey == key);
                    if (group != null) galaxy.constellation = group;
                }
            }
        }

        internal static void Write(BinaryWriter w, UniverseNode[] galaxies)
        {
            var groups = menu(Maps.Universe);
            w.Size(groups.Count, 4096);
            foreach (var group in groups)
            {
                w.Write(group.InternalID);
                w.Text(group.name);
                w.Text(UniverseSaveFile.Get(group.GroupKey, "GX_LAST", ""));
                w.Write(UniverseSaveFile.Get(group.GroupKey, "GX_CT", -1));
                var members = Array.FindAll(galaxies, node => node.constellation == group);
                w.Size(members.Length, galaxies.Length);
                foreach (var member in members) w.Write(member.InternalID);
            }
        }

        internal static Constellations Read(BinaryReader r, int galaxies)
        {
            var groups = new HashSet<int>();
            var members = new HashSet<int>();
            var result = new Constellations { entries = new Entry[r.Size(4096)] };
            for (int i = 0; i < result.entries.Length; i++)
            {
                var entry = result.entries[i] = new Entry {
                    Id = r.Range(1), Name = r.GameName(), Last = r.GameName(), Count = r.Range(-1, 4096),
                    Members = new int[r.Size(galaxies - members.Count)]
                };
                if (!groups.Add(entry.Id)) throw new InvalidDataException("Duplicate constellation.");
                for (int j = 0; j < entry.Members.Length; j++)
                    if (!members.Add(entry.Members[j] = r.Range(1)))
                        throw new InvalidDataException("Repeated galaxy in constellation.");
            }
            return result;
        }

        internal void Apply(Dictionary<int, UniverseNode> galaxies)
        {
            var map = Maps.Universe;
            var groups = menu(map);
            if (groups.Count == 0 && entries.Length == 0) return;
            var ordered = new List<UniverseConstelation>();
            var members = new Dictionary<int, UniverseConstelation>();
            foreach (var entry in entries)
            {
                var group = groups.Find(g => g.InternalID == entry.Id) ??
                    new UniverseConstelation { InternalID = entry.Id };
                ordered.Add(group);
                if (group.name != entry.Name) group.name = entry.Name;
                string key = group.GroupKey;
                if (UniverseSaveFile.Get(key, "GX_LAST", "") != entry.Last)
                {
                    if (entry.Last.Length == 0) UniverseSaveFile.Clear(key, "GX_LAST");
                    else UniverseSaveFile.Save(key, "GX_LAST", entry.Last);
                }
                if (UniverseSaveFile.Get(key, "GX_CT", -1) != entry.Count)
                {
                    if (entry.Count < 0) UniverseSaveFile.Clear(key, "GX_CT");
                    else UniverseSaveFile.Save(key, "GX_CT", entry.Count);
                }
                foreach (int id in entry.Members)
                {
                    if (!galaxies.ContainsKey(id)) throw new IOException("Unknown galaxy in constellation.");
                    members.Add(id, group);
                }
            }
            // Keep local browsing and selection when the group still exists.
            // The native setter persists the galaxy's parent in the universe.
            bool changed = false;
            foreach (var galaxy in galaxies.Values)
            {
                members.TryGetValue(galaxy.InternalID, out var group);
                if (galaxy.constellation == group) continue;
                galaxy.constellation = group;
                changed = true;
            }
            foreach (var group in groups)
                if (!ordered.Contains(group)) UniverseSaveFile.ClearGroup(group.GroupKey);
            groups.Clear();
            groups.AddRange(ordered);
            if (!groups.Contains(map.CurrentConstelation)) map.CurrentConstelation = null;
            if (!groups.Contains(highlighted(map))) highlighted(map) = null;
            if (changed && Maps.View == GalaxyMapState.Universe && !map.IsInTravelMode)
            {
                refresh.Invoke(map, null);
                SystemOverlayUI.Instance.RefreshUniverseInfo();
            }
        }

        [HarmonyPatch]
        internal static class Edit
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(UniverseMapManager), "EditConstelationButtonPressed");
                yield return AccessTools.Method(typeof(UniverseMapManager), "SaveConstelationButtonPressed");
            }

            static bool Prefix() => NavigationGuard.HostAction;
        }
    }
}
