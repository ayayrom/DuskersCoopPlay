using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed partial class MapManifest
    {
        // On reload the game builds just the current system. Load previously
        // opened systems from their saved rolls too, so a guest can inherit
        // their visited ships and equipment without retracing the route.
        internal static void LoadHistory(StarSystemInfo parent)
        {
            if (parent.Dungeons != null || GalaxySaveFile.Get(parent.GroupKey, "FIRST_SHIP_ID", 0) == 0 ||
                GalaxySaveFile.GetSystemSeed(parent.GroupKey, -1) == -1) return;
            int previous = Random.seed;
            int next = GlobalSettings.GameState.NextDungeonId;
            try { GalaxyProcessor.GenerateDungeonInfo(parent, true, null); }
            finally
            {
                GlobalSettings.GameState.NextDungeonId = next;
                Random.seed = previous;
            }
        }

        internal void ApplyArchive(StarSystemInfo parent)
        {
            if (system != parent.InternalId) throw new IOException("Unexpected system in chart.");
            string key = parent.GroupKey;
            int first = GalaxySaveFile.Get(key, "FIRST_SHIP_ID", 0);
            if (ships.Length == 0)
            {
                // A new profile can start at a gate the host has never
                // opened. Native travel counted it as a visit on the way
                // to the real dock. Keep the underlying seeded objects.
                if (firstShip == 0 && first > 0 && parent != Maps.CurrentSystem &&
                    (Maps.View != GalaxyMapState.Dungeons || Maps.SelectedShip?.Parent != parent))
                    ForgetArrival(parent);
                return;
            }
            // The host can open the system while a guest is still looking
            // at it. Reuse the displayed nodes and apply the real numbers.
            if (SystemPreview.Temporary == parent) SystemPreview.Clear(shared: true);
            if (first != firstShip) GalaxySaveFile.Save(key, "FIRST_SHIP_ID", firstShip);
            LoadHistory(parent);
            if (parent.Dungeons == null) throw new IOException("Missing saved system.");
            Apply(parent);
            string dock = docked < 0 ? "" : parent.Dungeons[docked].GroupKey;
            if (GalaxySaveFile.Get(key, "LAST_DOCKED_ID", "") == dock) return;
            if (docked < 0) GalaxySaveFile.Clear(key, "LAST_DOCKED_ID");
            else GalaxySaveFile.Save(key, "LAST_DOCKED_ID", dock);
        }

        internal static void Unload(StarSystemInfo parent)
        {
            var node = parent.galaxyNode;
            if (node?.DungeonNodes != null)
            {
                AccessTools.Method(typeof(GalaxyMapManager), "DestroyDungeonNodes")
                    .Invoke(GalaxyMapManager.Instance, new object[] { node });
                node.DungeonNodes = null;
            }
            parent.Dungeons = null;
            parent.OrbitLineRotation = 0;
        }

        static void ForgetArrival(StarSystemInfo parent)
        {
            Unload(parent);
            foreach (var ship in GalaxySaveFile.GetAllGroups("OBJ_", "P", parent.GroupKey))
            {
                GalaxySaveFile.Clear(ship, "ID");
                GalaxySaveFile.Clear(ship, "VISITED");
                GalaxySaveFile.Clear(ship, "ITYPE");
            }
            GalaxySaveFile.Clear(parent.GroupKey, "FIRST_SHIP_ID");
            GalaxySaveFile.Clear(parent.GroupKey, "LAST_SELECTED_ID");
            GalaxySaveFile.Clear(parent.GroupKey, "LAST_DOCKED_ID");
            parent.Refresh();
        }
    }
}
