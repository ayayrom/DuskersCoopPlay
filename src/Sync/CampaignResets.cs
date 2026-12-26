using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed partial class GameSync
    {
        GalaxyMapManager resettingMap;
        RunReset requestedReset;
        int appliedReset;

        internal static void InstallResets(ModContext mod)
        {
            mod.Patch(typeof(NativeReset));
            mod.Patch(typeof(RestoreSeeding));
            mod.Patch(typeof(PauseOptions));
            mod.Patch(typeof(ResetRun));
            Campaign.Resetting.Subscribe(mod, request =>
            {
                if (Active != null && request.Seed.HasValue && request.Seed.Value <= 0)
                    request.Cancel("Co-op maps require a positive seed.");
            });
            Campaign.ResetStarted.Subscribe(mod, request =>
            {
                // Player goes through the native PauseMenuReset guard first.
                if (request.Scope != CampaignReset.Player)
                    Active?.RecordReset(request.Scope == CampaignReset.Galaxy ? RunReset.Galaxy : RunReset.Universe);
            });
        }

        [HarmonyPatch(typeof(MenuPanelUI), "PushMenu")]
        static class PauseOptions
        {
            static void Prefix(MenuScreenClass __0, List<MenuPanelUI.UITextWithValue> ___menuItems)
            {
                if (Active?.Guest != true || ___menuItems == null || !(__0 is PauseMenu || __0 is OptionsMenu)) return;
                foreach (var row in ___menuItems)
                {
                    var item = row?.Text?.underlyingMenuItem;
                    if (item == null || item.SelectAction?.Target != __0) continue;
                    if (__0 is OptionsMenu ? item.ShortcutKey != KeyCode.D :
                        item.ShortcutKey != KeyCode.R && item.ShortcutKey != KeyCode.F) continue;
                    item.Disabled = true;
                    item.Description = __0 is OptionsMenu ? "The host sets campaign difficulty." :
                        "The host can reset this campaign.";
                }
            }
        }

        // The normal [R]eset confirmation starts a fresh universe directly
        // from either scene. Seed it after the native wipe and before loading
        // the universe processor, keeping the intro, reset count and logbook.
        [HarmonyPatch(typeof(PauseMenu), nameof(PauseMenu.PerformFullReset))]
        static class ResetRun
        {
            static bool Prefix() => Active == null || OnlineRun.Active && NavigationGuard.HostAction;

            static bool replay;
            internal static void Restart()
            {
                replay = true;
                try { (PauseMenu.Instance ?? new PauseMenu(false, false)).PerformFullReset(); }
                finally { replay = false; }
            }

            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
                Transpilers.MethodReplacer(instructions, AccessTools.Method(typeof(MainMenu), nameof(MainMenu.LaunchGameFinal)),
                    AccessTools.Method(typeof(ResetRun), nameof(Launch)));

            static void Launch()
            {
                if (Active != null)
                {
                    Active.RecordReset(RunReset.NewRun);
                    // The confirmation can run before this frame's map update.
                    // Do not let the outgoing map try to show the new intro
                    // using the universe and log objects the reset just cleared.
                    if (GalaxyMapManager.Instance != null) GalaxyMapManager.Instance.enabled = false;
                    GameplayManager.ResetGameState();
                    int seed = replay || Active.Guest ? Active.game.Seed : Session.NewSeed();
                    UniverseSaveFile.Save("UNIVERSE_SEED", seed);
                    UniverseSaveFile.Save("DUSKERSAPI_SEEDED", true);
                    // Vanilla increments this only if it rolls the seed itself.
                    GameSaveFile.Save("ST_TTL_UN_VISITED", GameSaveFile.Get("ST_TTL_UN_VISITED", 0) + 1);
                }
                MainMenu.LaunchGameFinal();
            }
        }

        // A full reset keeps UNIVERSE_SEED but erases the API flag that
        // makes the next galaxy, system and starting location use it.
        [HarmonyPatch(typeof(UniverseMapManager), nameof(UniverseMapManager.UniverseReset))]
        static class RestoreSeeding
        {
            static void Postfix()
            {
                if (Active != null && OnlineRun.Active && !Campaign.Seeded)
                    UniverseSaveFile.Save("DUSKERSAPI_SEEDED", true);
            }
        }

        // The pause menu also has paths which never go through Campaign.Reset.
        [HarmonyPatch]
        static class NativeReset
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(GalaxyMapManager), "PauseMenuReset");
                yield return AccessTools.Method(typeof(GalaxyMapManager), "PauseMenuFullReset");
                yield return AccessTools.Method(typeof(GameplayManager), "PauseMenuReset");
                yield return AccessTools.Method(typeof(GameplayManager), "PauseMenuFullReset");
                yield return AccessTools.Method(typeof(GameplayManager), "PauseMenuSoftReset");
            }

            static bool Prefix(MethodBase __originalMethod)
            {
                if (Active == null || __originalMethod.DeclaringType != typeof(GameplayManager)) return true;
                if (!OnlineRun.Active || !NavigationGuard.HostAction) return false;
                if (__originalMethod.Name != "PauseMenuFullReset") return true;
                // The mission callback otherwise calls Hide on destroyed map
                // objects. Load the universe processor with the existing seed.
                ResetRun.Restart();
                return false;
            }

            static void Postfix(MethodBase __originalMethod, bool __runOriginal)
            {
                if (!__runOriginal || __originalMethod.Name == "PauseMenuSoftReset") return;
                Active?.RecordReset(__originalMethod.Name == "PauseMenuReset" ? RunReset.Player : RunReset.Full);
            }
        }

        void RecordReset(RunReset kind)
        {
            if (game?.Hosting != true || !OnlineRun.Active) return;
            resettingMap = GalaxyMapManager.Instance;
            requestedReset = kind;
            // Revoke the old map's ready state immediately, even if the new
            // scene takes several frames to initialize its log and seed.
            game.Begin(Stage.Loading, 0);
        }

        bool WaitingForReset()
        {
            if (ReferenceEquals(resettingMap, null) && requestedReset == RunReset.None) return false;
            if (!ReferenceEquals(resettingMap, null) && ReferenceEquals(resettingMap, GalaxyMapManager.Instance)) return true;
            resettingMap = null;
            navigation = new CrewNavigation();
            CampaignJournal.Reset();
            return false;
        }

        // A locally generated map can retain the previous ship lists even
        // when the dock ID has not changed. Rebuild it once, before matching
        // any ships or applying the host's post-reset fleet and history.
        bool FollowReset()
        {
            if (game.ResetEpoch == appliedReset) return false;
            if (!OnlineRun.Active) throw new IOException("Missing co-op profile for campaign reset.");
            if (Boarding.Preparing) { navigation.Cancel(); return true; }
            CrewNavigation.Dismiss();
            if (Maps.View != GalaxyMapState.Dungeons)
            {
                Maps.SwitchTo(Maps.View == GalaxyMapState.Universe ? GalaxyMapState.StarSystems : GalaxyMapState.Dungeons);
                return true;
            }
            var map = GalaxyMapManager.Instance;
            OnlineRun.ChangeSeed(game.Seed);
            bool missedUniverse = appliedReset < game.UniverseEpoch && game.UniverseEpoch < game.ResetEpoch;
            var kind = missedUniverse ? RunReset.Universe : game.LastReset;
            if (kind == RunReset.NewRun)
                ResetRun.Restart();
            else if (kind == RunReset.Full)
                AccessTools.Method(typeof(GalaxyMapManager), "PauseMenuFullReset").Invoke(map, null);
            else
            {
                var scope = kind == RunReset.Player ? CampaignReset.Player :
                    kind == RunReset.Galaxy ? CampaignReset.Galaxy : CampaignReset.Universe;
                var result = Campaign.Reset(scope, scope == CampaignReset.Universe ? game.Seed : (int?)null);
                if (!result.Succeeded) throw new IOException("Could not follow campaign reset. " + result.Reason);
            }
            resettingMap = map;
            appliedReset = missedUniverse ? game.UniverseEpoch : game.ResetEpoch;
            appliedRevision = 0;
            return true;
        }
    }
}
