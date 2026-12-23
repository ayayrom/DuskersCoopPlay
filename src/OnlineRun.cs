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
        public static bool Active => directory != null;

        public static void Install(ModContext mod)
        {
            mod.Patch(typeof(Profile));
            mod.Patch(typeof(StartingShips));
            mod.Patch(typeof(MissionSeed));
            ShipGeneration.Configuring.Subscribe(mod, rules =>
            {
                if (!Active) return;
                rules.LayoutSeed = seed ^ rules.Ship.InternalId;
                rules.SalvageSeed = ~rules.LayoutSeed.Value;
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

        public static void Launch(int sharedSeed, bool guest)
        {
            if (Active || GameMenus.Kind != MenuKind.Main) throw new InvalidOperationException("Return to the main menu.");
            seed = sharedSeed;
            directory = Path.Combine(Path.Combine(ModdedRun.ProfileDirectory, "CoopPlay"), Guid.NewGuid().ToString("N"));
            try
            {
                if (GameFileHelper.GetBaseGameFileLocation() != directory)
                    throw new IOException("Online profile unavailable.");
                GameFileHelper.EnsureGameFileDirectoriesExist();
                GameSaveFile.ReInitSetting();
                UniverseSaveFile.ReInitSetting();
                GameSaveFile.Save("O_RIB", true);
                GameSaveFile.Save("WS_NEVRVWD_TUT", true);
                GameSaveFile.Save("VIEWED_TUT", true);
                if (guest)
                {
                    // Only the host should receive the first-trip confirmation and fuel tutorial.
                    GameSaveFile.Save("MSG_DJ", true);
                    GameSaveFile.Save("WS_FUEL_RECHARGE", true);
                }
                UnityEngine.Random.seed = seed;
                var result = Campaign.StartSeeded(seed);
                if (!result.Succeeded) throw new InvalidOperationException(result.Reason);
            }
            catch { Restore(); throw; }
        }

        public static void Restore()
        {
            if (!Active) return;
            directory = null;
            GameSaveFile.ReInitSetting();
            UniverseSaveFile.ReInitSetting();
        }
    }
}
