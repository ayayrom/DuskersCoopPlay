using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // A guest may inspect a scanned system before the host opens it.
    // Generating a normal visit would reserve ship numbers, roll threats
    // and change the next system the crew visits.
    internal static class SystemPreview
    {
        internal static StarSystemInfo Temporary { get; private set; }
        static int first;
        static SettingsFile gateMap;
        static string privateGate;

        internal static void Install(ModContext mod)
        {
            mod.Patch(typeof(Open));
            mod.Patch(typeof(Number));
            mod.Patch(typeof(Close));
        }

        // Vanilla can add a stargate after the universe's initial ship rolls.
        // The preview needs its native generation fields until the host opens
        // this system or the guest leaves the view.
        internal static bool IsPrivateGate(SettingsFile map, string group) =>
            privateGate == group && ReferenceEquals(map, gateMap);

        internal static void Clear(bool shared = false)
        {
            var map = gateMap;
            var gate = privateGate;
            var system = Temporary;
            Temporary = null;
            gateMap = null;
            privateGate = null;
            if (shared || gate == null || !ReferenceEquals(map, ObjectiveTargets.Active) ||
                map.GetSetting(system.GroupKey, "FIRST_SHIP_ID", 0) != 0 ||
                map.GetSetting(gate, "P", "") != system.GroupKey) return;
            GalaxySaveFile.BeginBatch();
            try { GalaxyHistory.RemoveUnchartedShip(map, gate); }
            finally { GalaxySaveFile.EndBatch(); }
        }

        [HarmonyPatch(typeof(GalaxyMapManager), "ShowStarSystemView")]
        static class Open
        {
            static void Prefix(GalaxyMapManager __instance, StarSystemInfo __0, bool __1, out DungeonInfo __state)
            {
                __state = null;
                var game = NativePiloting.Game;
                if (game == null || __0 == null) return;
                // Switching back from the galaxy map can leave the remote
                // system highlighted. The dock setter writes to that key.
                if (__instance.SelectedStarSystem != __0 && __0.galaxyNode != null)
                    __instance.SetSelectedStarSystem(__0, true);
                if (!__1 || __0 == Maps.CurrentSystem) return;
                var player = GlobalSettings.GameState.ThePlayer;
                __state = player.CurrentDockedDungeon;
                if (game.Hosting || __0.Dungeons != null ||
                    GalaxySaveFile.Get(__0.GroupKey, "FIRST_SHIP_ID", 0) != 0) return;
                int random = Random.seed;
                int next = GlobalSettings.GameState.NextDungeonId;
                try
                {
                    // Use the same seeded objects as universe creation, without
                    // assigning permanent IDs or unlocking infestation types.
                    var map = ObjectiveTargets.Active;
                    var existing = __0.HasStargate ? map.GetGroupsWithSettings("OBJ_", "P", __0.GroupKey) : null;
                    GalaxyProcessor.GenerateDungeonInfo(__0, false, null);
                    first = Mathf.Max(1, UniverseSaveFile.Get("LAST_SHIP_ID", 0));
                    Temporary = __0;
                    if (existing != null)
                    {
                        var gate = __0.Dungeons.Find(d => d.DungeonType == DungeonTypeEnum.Stargate);
                        if (gate != null && !existing.Contains(gate.GroupKey))
                        {
                            gateMap = map;
                            privateGate = gate.GroupKey;
                        }
                    }
                }
                finally
                {
                    GlobalSettings.GameState.NextDungeonId = next;
                    Random.seed = random;
                }
            }

            static void Postfix(GalaxyMapManager __instance, DungeonInfo __state)
            {
                // SetPlayerShipDungeon moves the actual dock even for the
                // native view-only shortcut. Leave the selection where it is.
                if (__state == null) return;
                __instance.StopTransitioning();
                GlobalSettings.GameState.ThePlayer.CurrentDockedDungeon = __state;
            }
        }

        [HarmonyPatch(typeof(DungeonInfo), nameof(DungeonInfo.Id), MethodType.Getter)]
        static class Number
        {
            static void Postfix(DungeonInfo __instance, ref int __result)
            {
                if (__result != 0 || Temporary == null || __instance.Parent != Temporary) return;
                int index = Temporary.Dungeons.IndexOf(__instance);
                if (index >= 0) __result = first + index;
            }
        }

        [HarmonyPatch(typeof(GalaxyMapManager), "SetMapState",
            new[] { typeof(GalaxyMapState), typeof(bool), typeof(bool) })]
        static class Close
        {
            static void Postfix(GalaxyMapManager __instance, ref StarSystemInfo ___lastViewedStarSystem)
            {
                if (Temporary == null || __instance.CurrentMapState == GalaxyMapState.Dungeons) return;
                var system = Temporary;
                Clear();
                if (___lastViewedStarSystem != system) return;
                ___lastViewedStarSystem = null;
                MapManifest.Unload(system);
                GalaxySaveFile.Clear(system.GroupKey, "LAST_SELECTED_ID");
            }
        }
    }
}
