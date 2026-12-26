using HarmonyLib;

namespace CoopPlay
{
    // The difficulty menu writes to the current profile even during a mission.
    // The next-universe preference and the current universe's generator flag
    // are distinct. Only the latter selects the galaxy layouts on a reload.
    internal static class CampaignDifficulty
    {
        static readonly string[] toggles = {
            "D_RAD", "D_VENT", "D_BLKDRONE", "D_BLKOBJ_O", "D_ENMYREC",
            "D_BLKOBJ_F", "DIFF_GLXY", "DIFF_W_AR", "D_ENMYRST", "D_SFTRST", "D_ABN_RVT",
            "MSG_SUP_DISDRONEWARN", "HARD"
        };
        const int EasyUniverse = 1 << 19;

        internal static int Capture()
        {
            int value = GameSaveFile.Get("DIFF_SCRAP", 0) | GameSaveFile.Get("DIFF_UPG", 0) << 2 |
                (int)DifficultyOptions.SlimeDifficulty << 4;
            for (int i = 0; i < toggles.Length; i++)
                if (GameSaveFile.Get(toggles[i], i < 5)) value |= 1 << (i + 6);
            if (UniverseSaveFile.Get("ESY_GLXY", false)) value |= EasyUniverse;
            return value;
        }

        internal static void Apply(int value)
        {
            if (!OnlineRun.Active || value < 0) return;
            int scrap = value & 3, wear = value >> 2 & 3, slime = value >> 4 & 3;
            int changed = Capture() ^ value;
            if (changed == 0) return;
            if ((changed & EasyUniverse) != 0) UniverseSaveFile.Save("ESY_GLXY", (value & EasyUniverse) != 0);
            GameSaveFile.BeginBatch();
            try
            {
                if ((changed & 3) != 0) GameSaveFile.Save("DIFF_SCRAP", scrap);
                if ((changed & 12) != 0) GameSaveFile.Save("DIFF_UPG", wear);
                for (int i = 0; i < toggles.Length; i++)
                {
                    int bit = 1 << (i + 6);
                    if ((changed & bit) != 0) GameSaveFile.Save(toggles[i], (value & bit) != 0);
                }
                // The native setter also updates already spawned slime.
                if ((changed & 48) != 0)
                    AccessTools.PropertySetter(typeof(DifficultyOptions), nameof(DifficultyOptions.SlimeDifficulty))
                        .Invoke(null, new object[] { (SlimeDifficulty)slime });
            }
            finally { GameSaveFile.EndBatch(); }
        }
    }
}
