using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;

namespace CoopPlay
{
    internal sealed partial class GalaxyHistory
    {
        // On reload the generator can recreate a record for the captured
        // hull before applying ORIG_ID. Keep it for future visits without
        // introducing another destination or replacing a later occupant.
        internal sealed class FormerBerth
        {
            bool starting;
            string[] fields;

            internal static void Write(BinaryWriter w, DungeonInfo ship, int original)
            {
                w.Write(GalaxySaveFile.Get(ship.GroupKey, "SD", false));
                string key = "OBJ_" + original;
                bool saved = !ship.Parent.Dungeons.Exists(s => s.InternalId == original) &&
                    GalaxySaveFile.Get(key, "P", "") == ship.Parent.GroupKey &&
                    GalaxySaveFile.Get(key, "ORIG_ID", "") == "";
                w.Write(saved);
                if (saved) WriteFields(w, ObjectiveTargets.Active, key, shipFields);
            }

            internal static FormerBerth Read(BinaryReader r) => new FormerBerth {
                starting = r.ReadBoolean(), fields = r.ReadBoolean() ? ReadFields(r, shipFields) : null
            };

            internal void Apply(DungeonInfo ship)
            {
                if (GalaxySaveFile.Get(ship.GroupKey, "SD", false) != starting)
                {
                    if (starting) GalaxySaveFile.Save(ship.GroupKey, "SD", true);
                    else GalaxySaveFile.Clear(ship.GroupKey, "SD");
                }
                int original = MapManifest.Origin(ship);
                if (ship.Parent.Dungeons.Exists(s => s.InternalId == original)) return;
                string key = "OBJ_" + original;
                if (GalaxySaveFile.Get(key, "ORIG_ID", "") != "") return;
                string parent = GalaxySaveFile.Get(key, "P", "");
                if (fields == null)
                {
                    if (parent == ship.Parent.GroupKey) GalaxySaveFile.ClearGroup(key);
                    return;
                }
                if (parent != ship.Parent.GroupKey) GalaxySaveFile.Save(key, "P", ship.Parent.GroupKey);
                SaveFields(ObjectiveTargets.Active, key, shipFields, fields);
            }
        }
    }

    internal sealed partial class MapManifest
    {
        // Duskers saves the original berth under ORIG_ID after a commandeer.
        // Derive save keys locally. A host can only replace a real derelict
        // in the same system, including when a guest missed the entire exit.
        internal static int Origin(DungeonInfo ship)
        {
            if (MovedToAnotherSystem(ship)) return ship.InternalId;
            string prior = GalaxySaveFile.Get(ship.GroupKey, "ORIG_ID", "");
            return prior.StartsWith("OBJ_", StringComparison.Ordinal) &&
                int.TryParse(prior.Substring(4), out int id) && id >= 0 ? id : ship.InternalId;
        }

        // A fresh guest can populate the current dock before restoring the
        // earlier system. The ship generated at that earlier berth can then
        // share a key with the real hull now left at the current dock.
        static bool MovedToAnotherSystem(DungeonInfo ship) => ship.Parent != null &&
            GalaxySaveFile.Get(ship.GroupKey, "P", ship.Parent.GroupKey) != ship.Parent.GroupKey;

        bool RestoreBerths(StarSystemInfo parent)
        {
            var local = parent.Dungeons;
            int first = 0;
            while (first < ships.Length && local[first].InternalId == ships[first].Id) first++;
            if (first == ships.Length) return false;

            // After two takeovers one ship's current ID can be another's
            // original ID. Resolve every berth before changing any of them.
            var remaining = new Dictionary<int, DungeonInfo>();
            foreach (var ship in local) remaining.Add(Origin(ship), ship);
            var order = new DungeonInfo[ships.Length];
            var ids = new HashSet<int>();
            for (int i = 0; i < ships.Length; i++)
            {
                var location = ships[i];
                if (!remaining.TryGetValue(location.Original, out var ship) || !ids.Add(location.Id) ||
                    ship.InternalId != location.Id && (location.Replacement == null ||
                    ship.DungeonType != DungeonTypeEnum.Derelict || ship.InternalId != location.Original))
                    throw new IOException("Ship IDs differ. Check installed mods.");
                order[i] = ship;
                remaining.Remove(location.Original);
            }
            for (int i = 0; i < ships.Length; i++)
            {
                var ship = order[i];
                if (ship.InternalId == ships[i].Id || MovedToAnotherSystem(ship)) continue;
                foreach (var key in GalaxySaveFile.GetAllGroups("SLOT_", "P", ship.GroupKey))
                    GalaxySaveFile.ClearGroup(key);
                GalaxySaveFile.ClearGroup(ship.GroupKey);
            }
            string selected = GalaxySaveFile.Get(parent.GroupKey, "LAST_SELECTED_ID", "");
            for (int i = 0; i < ships.Length; i++)
            {
                var ship = local[i] = order[i];
                var location = ships[i];
                if (ship.InternalId == location.Id) continue;
                string original = ship.GroupKey;
                ship.SetOverrideInternalID(location.Id);
                ship.DungeonType = DungeonTypeEnum.Derelict;
                location.Replacement.Apply(ship);
                ship.InstalledInventory = new Inventory(10, original, true) { IsInstalledInventory = true };
                ship.slotList = null;
                GalaxySaveFile.Save(ship.GroupKey, "P", parent.GroupKey);
                GalaxySaveFile.Save(ship.GroupKey, "ORIG_ID", original);
                GalaxySaveFile.Save(ship.GroupKey, "VISITED", location.Visited);
                if (parent.IsNursery) GalaxySaveFile.Save(ship.GroupKey, "SD", true);
                if (ship == GlobalSettings.GameState.ThePlayer.CurrentDockedDungeon)
                    GalaxySaveFile.Save(parent.GroupKey, "LAST_DOCKED_ID", ship.GroupKey);
                if (ship == Maps.SelectedShip || selected == original)
                    GalaxySaveFile.Save(parent.GroupKey, "LAST_SELECTED_ID", ship.GroupKey);
            }
            return true;
        }
    }
}
