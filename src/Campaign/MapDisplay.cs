using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal static class MapDisplay
    {
        static readonly MethodInfo shipRange = AccessTools.Method(typeof(GalaxyMapManager),
            "UpdateAllDungeonVisualDistanceIndications", new[] { typeof(StarSystemInfo) });
        static readonly MethodInfo systemRange = AccessTools.Method(typeof(GalaxyMapManager),
            "UpdateAllStarSystemVisualDistanceIndications");
        static readonly MethodInfo clearImage = AccessTools.Method(typeof(StarField), "ClearImage");

        internal static void Install(ModContext mod)
        {
            mod.Patch(typeof(ShipKeys));
            mod.Patch(typeof(SystemKeys));
            mod.Patch(typeof(GalaxyKeys));
        }

        // Native map setup can run before the fleet snapshot arrives. Reuse
        // the game's range and equipment checks with the restored inventory,
        // including the quarantine bypass, transporter and visited markers.
        internal static void Refresh()
        {
            var map = GalaxyMapManager.Instance;
            if (map == null || SystemOverlayUI.Instance == null || Travel.IsMoving || Boarding.Preparing) return;
            if (Maps.View == GalaxyMapState.Dungeons)
            {
                var selected = Maps.SelectedShip;
                var system = selected?.Parent;
                if (system?.galaxyNode?.DungeonNodes == null || map.GetNodeFromDungeonInfo(selected) == null) return;
                shipRange.Invoke(map, new object[] { system });
            }
            else if (Maps.View == GalaxyMapState.StarSystems && Maps.SelectedSystem?.galaxyNode != null)
            {
                systemRange.Invoke(map, null);
                var ship = Mothership.Instance;
                if (ship == null || Maps.Universe.IsReadOnlyGalaxy) return;
                ship.HideScanObjects();
                ship.ShowNearScanObject();
                if (GlobalSettings.GameState.ThePlayer.HasShipUpgradeInstalled(ShipUpgradeType.LongRangeScanner))
                    ship.ShowFarScanObject();
            }
        }

        // A scan enables the node's keyboard shortcut even when its graphics
        // are hidden. Keep each player's current map level independent.
        internal static void Scan(GalaxyNode node, bool scanned)
        {
            if (node == null || node.IsScanned == scanned) return;
            if (!scanned)
            {
                node.Hide();
                node.Refresh();
                return;
            }
            node.Scan();
            if (Maps.View != GalaxyMapState.StarSystems) node.IsVisible = false;
        }

        internal static void Reveal(StarSystemInfo system)
        {
            if (!GlobalSettings.GenerateGalaxyMapFromImage || StarField.Instance == null ||
                system.ScannedBackground == StarSystemBackgroundScanEnum.NotScanned) return;
            StarField.Instance.RevealBackground(system.TrueImageCoords,
                system.ScannedBackground == StarSystemBackgroundScanEnum.LongRangeScanDone);
        }

        // RevealBackground only uncovers pixels. When a guest's starting
        // scan was outside the route, clear the mask and replay saved scans.
        internal static void Redraw(IEnumerable<StarSystemInfo> systems)
        {
            var field = StarField.Instance;
            if (!GlobalSettings.GenerateGalaxyMapFromImage || field == null || field.cutoutWorkspaceTexture == null) return;
            clearImage.Invoke(field, new object[] { field.cutoutWorkspaceTexture, Color.black });
            foreach (var system in systems) Reveal(system);
        }

        // Duskers rolls these letters again every time it creates the map
        // objects. Order by stable IDs, then assign the labels and the keys
        // together without changing the random stream used by the simulation.
        sealed class Letters
        {
            readonly List<KeyCode> keys = new List<KeyCode>();
            readonly System.Random random;

            internal Letters(int scope)
            {
                random = new System.Random(Campaign.UniverseSeed ^ scope);
                var reserved = GalaxyMapManager.Instance.invalidDungeonKeys;
                for (var key = KeyCode.A; key <= KeyCode.Z; key++)
                    if (Array.IndexOf(reserved, key) < 0) keys.Add(key);
            }

            internal KeyCode Next()
            {
                if (keys.Count == 0) return KeyCode.None;
                int i = random.Next(keys.Count);
                var key = keys[i];
                keys.RemoveAt(i);
                return key;
            }
        }

        [HarmonyPatch(typeof(GalaxyMapManager), "CreateDungeonNodes")]
        static class ShipKeys
        {
            static void Postfix(GalaxyNode __0)
            {
                if (NativePiloting.Game == null || __0?.DungeonNodes == null) return;
                var letters = new Letters(__0.Info.InternalId);
                foreach (var node in __0.DungeonNodes.OrderBy(n => MapManifest.Origin(n.Info)))
                    node.SetShortcutKey(letters.Next());
            }
        }

        [HarmonyPatch(typeof(GalaxyMapManager), "CreateGalaxyNodes")]
        static class SystemKeys
        {
            static void Postfix()
            {
                if (NativePiloting.Game == null) return;
                var letters = new Letters(Campaign.GalaxySeed);
                foreach (var system in Maps.Systems.OrderBy(s => s.InternalId))
                {
                    if (NativePiloting.Game.Hosting) MapManifest.LoadHistory(system);
                    if (system.galaxyNode != null) system.galaxyNode.SetShortcutKey(letters.Next());
                }
                // Regenerating the first system writes the original parent
                // before applying ORIG_ID. A second takeover may have left
                // that hull in another system. Restore its actual location.
                if (!NativePiloting.Game.Hosting) return;
                foreach (var system in Maps.Systems)
                    if (system.Dungeons != null)
                        foreach (var ship in system.Dungeons)
                            if (GalaxySaveFile.Get(ship.GroupKey, "ORIG_ID", "") != "" &&
                                GalaxySaveFile.Get(ship.GroupKey, "P", "") != system.GroupKey)
                                GalaxySaveFile.Save(ship.GroupKey, "P", system.GroupKey);
            }
        }

        [HarmonyPatch]
        static class GalaxyKeys
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (var name in new[] { "ShowAllActiveConstelations", "RefreshConstelation", "EnableAllEdges" })
                    yield return AccessTools.Method(typeof(UniverseMapManager), name);
            }

            static void Postfix()
            {
                if (NativePiloting.Game == null || GalaxyMapManager.Instance == null) return;
                var letters = new Letters(0);
                foreach (var galaxy in Maps.Galaxies.Where(g => g.IsVisible).OrderBy(g => g.InternalID))
                {
                    var key = letters.Next();
                    galaxy.nodeObject.SetShortcutKey(key);
                    if (key == KeyCode.None) galaxy.nodeObject.HideShortcut();
                }
            }
        }
    }
}
