using System;
using System.IO;
using DuskersAPI;

namespace CoopPlay
{
    internal static class OnlineRun
    {
        static ModContext owner;
        static SessionProfile profile;
        static IDisposable generation;
        static int seed;
        static string directory => profile?.Directory;
        public static bool Active => profile?.IsActive == true;

        public static void Install(ModContext mod)
        {
            owner = mod;
            SessionProfile.Changed.Subscribe(mod, change =>
            {
                if (profile != null && !profile.IsActive) Restore();
            });
            mod.OnDispose(() => { Restore(); owner = null; });
        }

        public static void Launch(int sharedSeed, bool guest, CampaignSlot resume)
        {
            if (Active || GameMenus.Kind != MenuKind.Main) throw new InvalidOperationException("Return to the main menu.");
            seed = sharedSeed;
            if (resume != null && (guest || seed != resume.Seed || !resume.Available()))
                throw new IOException("The selected co-op campaign is unavailable.");
            // Slots are chosen locally. The network supplies only the campaign seed.
            var slot = resume == null ? Guid.NewGuid() : new Guid(Path.GetFileName(resume.Folder));
            try
            {
                profile = SessionProfile.Open(owner, "CoopPlay", slot);
                CampaignAliases.Load();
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
            // CommandHelper caches aliases across profile switches.
            if (previous != null && !previous.IsActive) CommandHelper.ReloadAliasFile(false);
        }
    }
}
