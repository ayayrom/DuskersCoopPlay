using System;
using System.IO;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    internal static class OnlineRun
    {
        static ModContext owner;
        static SessionProfile profile;
        static IDisposable generation;
        static int seed;
        static bool soloInterfaceUsed, soloCompanion;
        static int soloPlays;
        static float soloBark;
        static string directory => profile?.Directory;
        public static bool Active => profile?.IsActive == true;

        public static void Install(ModContext mod)
        {
            owner = mod;
            GameSync.InstallResets(mod);
            mod.Patch(typeof(GenerateUniverse));
            mod.Patch(typeof(NurseryBackup));
            mod.Patch(typeof(ResumeTakeover));
            mod.Patch(typeof(CampaignScores.PlayOrder));
            SessionProfile.Changed.Subscribe(mod, change =>
            {
                if (profile != null && !profile.IsActive) Restore();
            });
            mod.OnDispose(() => { Restore(); owner = null; });
        }

        // Generating the first system reads GameState.NextDungeonId. On a
        // fresh process the getter otherwise creates a dummy player and
        // derelict inside that galaxy and advances its random sequence.
        // Leave the loaded flag off so the map creates the real player.
        [HarmonyPatch(typeof(UniverseProcessor), "StartLoading")]
        static class GenerateUniverse
        {
            static void Prefix()
            {
                if (!Active || GlobalSettings.GameStateIsLoaded) return;
                GlobalSettings.GameState = new GameState();
                GlobalSettings.GameStateIsLoaded = false;
            }
        }

        // The first system still has starter protections on procedural
        // runs. Boarding there must not save regular ships as tutorial
        // ships without early-play indices. A fresh guest skips this copy.
        [HarmonyPatch(typeof(GalaxyMapManager), "SyncNurseryDataBetweenDataFiles")]
        static class NurseryBackup
        {
            static bool Prefix() => !Active || !GameSaveFile.Get("URESET", false);
        }

        // On a scripted opening, startup treats the original player ship
        // on the map as a stale record and deletes the current ship too.
        // A saved exchange explicitly links that berth to the new ship.
        [HarmonyPatch(typeof(UniverseProcessor), "CleanUpData")]
        static class ResumeTakeover
        {
            static bool Prefix()
            {
                if (!Active || !GalaxyMapManager.PreserveData || NativePiloting.Game?.ScriptedOpening != true ||
                    GameSaveFile.Get("NC", false)) return true;
                var ship = UniverseSaveFile.Get("PLAYER", "SHIP_ID", "");
                if (string.IsNullOrEmpty(ship)) return true;
                foreach (var berth in UniverseSaveFile.GetAllGroups("OBJN_", "P", "SYS_NURSERY"))
                    if (UniverseSaveFile.Get(berth, "ORIG_ID", "") == ship) return false;
                return true;
            }
        }

        internal static void ChangeSeed(int value)
        {
            if (value == seed) return;
            if (!Active || World.IsLoaded || value <= 0) throw new IOException("Invalid campaign seed change.");
            generation.Dispose();
            generation = Determinism.Begin(owner, value);
            seed = value;
            if (NativePiloting.Game?.Hosting == true) CampaignSlot.Record(directory, value);
        }

        public static void Launch(int sharedSeed, bool guest, CampaignSlot resume)
        {
            if (Active || GameMenus.Kind != MenuKind.Main) throw new InvalidOperationException("Return to the main menu.");
            seed = sharedSeed;
            if (resume != null && (guest || seed != resume.Seed || !resume.Available()))
                throw new IOException("The selected co-op campaign is unavailable.");
            // Slot paths stay local. Peers share a seed and the opening mode.
            var slot = resume == null ? Guid.NewGuid() : new Guid(Path.GetFileName(resume.Folder));
            try
            {
                soloInterfaceUsed = GlobalSettings.InterfaceUsedOnce;
                soloPlays = GlobalSettings.NumUniversePlays;
                soloCompanion = GlobalSettings.OwnsDronesBestFriend;
                soloBark = Presentation.LastBark;
                profile = SessionProfile.Open(owner, "CoopPlay", slot);
                if (guest) CampaignDifficulty.Apply(NativePiloting.Game.Difficulty);
                if (!guest && resume == null) UpgradeHistory.Inherit();
                // Unlike Motion and Stealth, Interface is cached across profile switches.
                GlobalSettings.InterfaceUsedOnce = GameSaveFile.Get("INTERFACE_USED", false);
                GlobalSettings.OwnsDronesBestFriend = UniverseSaveFile.Get("DBF_HOME", 0) > 0;
                Presentation.LastBark = 0;
                // Pre-0.15 universes were generated without GAME_VER. Changing
                // that also changes galaxy topology and breaks guest joins.
                // Preserve their generator and repair legacy cargo limits separately.
                if (NativePiloting.Game?.ScriptedOpening == true) GameSaveFile.Clear("GAME_VER");
                CampaignAliases.Load(owner);
                generation = Determinism.Begin(owner, seed);
                if (resume != null)
                {
                    if (UniverseSaveFile.Get("UNIVERSE_SEED", -1) != seed ||
                        string.IsNullOrEmpty(UniverseSaveFile.Get("PLAYER", "SHIP_ID", "")))
                        throw new IOException("This save does not contain the selected co-op campaign.");
                    CampaignJournal.Load(directory);
                    GalaxyMapManager.PreserveData = true;
                    MainMenu.LaunchGameFinal();
                    return;
                }
                GameSaveFile.Save("O_RIB", true);
                GameSaveFile.Save("WS_NEVRVWD_TUT", true);
                GameSaveFile.Save("VIEWED_TUT", true);
                // Fresh profiles otherwise replay the fixed training ships even
                // when each campaign has a different universe seed.
                if (NativePiloting.Game?.ScriptedOpening != true)
                {
                    GameSaveFile.Save("NC", true);
                    GameSaveFile.Save("URESET", true);
                    File.WriteAllText(Path.Combine(directory, "procedural.txt"), "1");
                }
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
            var previous = profile;
            profile = null;
            generation?.Dispose();
            generation = null;
            previous?.Dispose();
            if (previous != null && !previous.IsActive)
            {
                GlobalSettings.InterfaceUsedOnce = soloInterfaceUsed;
                GlobalSettings.NumUniversePlays = soloPlays;
                GlobalSettings.OwnsDronesBestFriend = soloCompanion;
                Presentation.LastBark = soloBark;
                CommandHelper.ReloadAliasFile(false);
            }
        }
    }
}
