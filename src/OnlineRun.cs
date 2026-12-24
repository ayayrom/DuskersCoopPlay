using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal static class OnlineRun
    {
        static string directory;
        static int seed;
        static readonly System.Reflection.FieldInfo placement = AccessTools.Field(typeof(DungeonGenerator), "sysRand");
        static System.Random originalPlacement;
        static List<DroneUpgradeType> known, exploring;
        static List<string> viewed;
        static int bestDays, universeDays;
        static bool preserve;
        public static bool Active => directory != null;

        public static void Install(ModContext mod)
        {
            mod.Patch(typeof(Profile));
            mod.Patch(typeof(MainProfile));
            mod.Patch(typeof(StartingShips));
            mod.Patch(typeof(MissionSeed));
            mod.Patch(typeof(ReceiverPlacement));
            ShipGeneration.Configuring.Subscribe(mod, rules =>
            {
                if (!Active) return;
                rules.LayoutSeed = seed ^ rules.Ship.InternalId;
                rules.SalvageSeed = ~rules.LayoutSeed.Value;
                // Normal campaigns use a separate, clock-seeded stream to choose
                // terminal rooms, power grids and the tiles occupied by devices.
                var generator = DungeonGenerator.GetInstance();
                if (originalPlacement == null) originalPlacement = (System.Random)placement.GetValue(generator);
                placement.SetValue(generator, new System.Random(rules.LayoutSeed.Value));
            });
        }

        // Never accept file paths, saves or serialized game objects from a peer.
        [HarmonyPatch(typeof(GameFileHelper), nameof(GameFileHelper.GetBaseGameFileLocation))]
        static class Profile
        {
            static void Postfix(ref string __result)
            {
                if (Active) __result = directory;
            }
        }

        // Initialize reads stats and story history before menu items are built.
        [HarmonyPatch(typeof(MainMenu), "Initialize")]
        static class MainProfile
        {
            [HarmonyPriority(Priority.First)]
            static void Prefix() => Restore();
        }

        // The nursery uses the wall clock even when the universe itself is seeded.
        [HarmonyPatch(typeof(GalaxyProcessor), "GenerateNurseryDungeonsForData")]
        static class StartingShips
        {
            static long SharedTicks(long ticks) => Active ? seed : ticks;

            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var ticks = AccessTools.PropertyGetter(typeof(DateTime), "Ticks");
                foreach (var instruction in instructions)
                {
                    yield return instruction;
                    if (instruction.Calls(ticks))
                        yield return CodeInstruction.Call(typeof(StartingShips), nameof(SharedTicks));
                }
            }
        }

        // The native receiver lottery uses scene instance order and the
        // current global RNG after loot generation. Both differ between PCs.
        [HarmonyPatch(typeof(DungeonManager), "PlaceTransporterReceivers")]
        static class ReceiverPlacement
        {
            static System.Random stream;
            static void Prefix()
            {
                stream = Active ? new System.Random(seed ^ GlobalSettings.GameState.ThePlayer.CurrentDockedDungeon.InternalId) : null;
            }

            static int Range(int low, int high) => stream == null ? UnityEngine.Random.Range(low, high) :
                high <= low ? low : stream.Next(low, high);

            static UnityEngine.Object[] Ordered(UnityEngine.Object[] objects)
            {
                if (stream == null) return objects;
                var rooms = DungeonManager.Instance.rooms;
                int Index(UnityEngine.Object item) => Array.IndexOf(rooms,
                    item is RoomItem device ? device.roomLocation : item as Room);
                Array.Sort(objects, (a, b) => Index(a).CompareTo(Index(b)));
                return objects;
            }

            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var range = AccessTools.Method(typeof(UnityEngine.Random), "Range", new[] { typeof(int), typeof(int) });
                var find = AccessTools.Method(typeof(UnityEngine.Object), "FindObjectsOfType", new[] { typeof(Type) });
                foreach (var instruction in instructions)
                {
                    if (instruction.Calls(range))
                        instruction.operand = AccessTools.Method(typeof(ReceiverPlacement), nameof(Range));
                    yield return instruction;
                    if (instruction.Calls(find)) yield return CodeInstruction.Call(typeof(ReceiverPlacement), nameof(Ordered));
                }
            }
        }

        [HarmonyPatch(typeof(DungeonManager), "Awake")]
        static class MissionSeed
        {
            static void Prefix()
            {
                if (!Active) return;
                var target = GlobalSettings.GameState?.ThePlayer?.CurrentDockedDungeon;
                if (target != null) UnityEngine.Random.seed = seed ^ target.InternalId;
            }
        }

        public static void Launch(int sharedSeed, bool guest, CampaignSlot resume)
        {
            if (Active || GameMenus.Kind != MenuKind.Main) throw new InvalidOperationException("Return to the main menu.");
            seed = sharedSeed;
            if (resume != null && (guest || seed != resume.Seed || !resume.Available()))
                throw new IOException("The selected co-op campaign is unavailable.");
            known = GlobalSettings.DiscoveredUpgrades;
            exploring = GlobalSettings.DiscoveredUpgrades_Exploring;
            viewed = GlobalSettings.LogFilesAlreadyViewed;
            bestDays = GlobalSettings.BestDaysSurvived;
            universeDays = GlobalSettings.UniverseDaysSurvived;
            preserve = GalaxyMapManager.PreserveData;
            directory = resume?.Folder ?? Path.Combine(CampaignSlot.Root, Guid.NewGuid().ToString("N"));
            try
            {
                if (GameFileHelper.GetBaseGameFileLocation() != directory)
                    throw new IOException("Online profile unavailable.");
                GameFileHelper.EnsureGameFileDirectoriesExist();
                LogManager.DeInitManager();
                GameSaveFile.ReInitSetting();
                GameSaveFile.Save("UNIVERSE_ID", "DEFAULT");
                UniverseSaveFile.ReInitSetting();
                GalaxySaveFile.ReInitSetting();
                GlobalSettings.ResetDiscoveredUpgrades();
                GlobalSettings.LogFilesAlreadyViewed = new List<string>(GameSaveFile.GetStoryFilesReadList());
                GlobalSettings.BestDaysSurvived = GameSaveFile.GetBestDaysSurvived();
                GlobalSettings.UniverseDaysSurvived = UniverseSaveFile.Get("GSTATE", "UNIVERSE_DAYS", 0);
                UnityEngine.Random.seed = seed;
                if (resume != null)
                {
                    if (UniverseSaveFile.Get("UNIVERSE_SEED", -1) != seed ||
                        string.IsNullOrEmpty(UniverseSaveFile.Get("PLAYER", "SHIP_ID", "")))
                        throw new IOException("This save does not contain the selected co-op campaign.");
                    CampaignJournal.Load(directory);
                    var discoveries = GameSaveFile.GetDiscoveredUpgradesList();
                    var explored = GameSaveFile.GetDiscoveredUpgradesExploringList();
                    if (discoveries.Count > 0) GlobalSettings.DiscoveredUpgrades = discoveries;
                    if (explored.Count > 0) GlobalSettings.DiscoveredUpgrades_Exploring = explored;
                    GalaxyMapManager.PreserveData = true;
                    MainMenu.LaunchGameFinal();
                    return;
                }
                GameSaveFile.Save("O_RIB", true);
                GameSaveFile.Save("WS_NEVRVWD_TUT", true);
                GameSaveFile.Save("VIEWED_TUT", true);
                if (guest)
                {
                    // Only the host should receive the first-trip confirmation and fuel tutorial.
                    GameSaveFile.Save("MSG_DJ", true);
                    GameSaveFile.Save("WS_FUEL_RECHARGE", true);
                }
                var result = Campaign.StartSeeded(seed);
                if (!result.Succeeded) throw new InvalidOperationException(result.Reason);
                if (!guest) CampaignSlot.Record(directory, seed);
            }
            catch { Restore(); throw; }
        }

        internal static void Promote()
        {
            if (!Active || NativePiloting.Game?.Hosting != true) throw new IOException("No recovery profile.");
            CampaignJournal.Promote(directory);
            CampaignSlot.Record(directory, seed);
        }

        public static void Finish()
        {
            if (Active && NativePiloting.Game?.Hosting == true) CampaignSlot.Finish(directory);
        }

        public static void Restore()
        {
            if (!Active) return;
            // A defeat or a disconnect can go straight from a ship to the
            // menu. Discard the previous chart just as a normal map exit does.
            GalaxyMapManager.hasBoardedDungeon = false;
            GlobalSettings.CommandeeringShip = false;
            GalaxyProcessor.universeMapManager?.Clear();
            GalaxyProcessor.universeMapManager = null;
            StarField.ClearOnMapChange();
            directory = null;
            LogManager.DeInitManager();
            GlobalSettings.DiscoveredUpgrades = known;
            GlobalSettings.DiscoveredUpgrades_Exploring = exploring;
            GlobalSettings.LogFilesAlreadyViewed = viewed;
            GlobalSettings.BestDaysSurvived = bestDays;
            GlobalSettings.UniverseDaysSurvived = universeDays;
            GalaxyMapManager.PreserveData = preserve;
            if (originalPlacement != null)
            {
                placement.SetValue(DungeonGenerator.GetInstance(), originalPlacement);
                originalPlacement = null;
            }
            GameSaveFile.ReInitSetting();
            UniverseSaveFile.ReInitSetting();
            GalaxySaveFile.ReInitSetting();
        }
    }
}
