using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;

namespace CoopPlay
{
    // Only indices into local stock resources travel over the wire. In
    // particular, never use a received display string as a log resource key.
    internal sealed class StoryHistory
    {
        static readonly string[] story = {
            "Cosmic Event/CE_A_Log", "Cosmic Event/CE_C_Log", "Cosmic Event/CE_ColorB1_Log",
            "Cosmic Event/CE_ColorB2_Log", "Cosmic Event/CE_ColorB3_Log", "Cosmic Event/CE_ColorB4_Log",
            "Cosmic Event/CE_Intro_Log", "Grey Goo/GG_A_Log", "Grey Goo/GG_C_Log",
            "Grey Goo/GG_ColorB1_Log", "Grey Goo/GG_ColorB2_Log", "Grey Goo/GG_ColorB3_Log",
            "Grey Goo/GG_ColorB4_Log", "Pandemic/Holmes_Confession_log", "Pandemic/Holmes_ISHO_01_log",
            "Pandemic/Holmes_ISHO_02_log", "Pandemic/Holmes_ISHO_03_log", "Pandemic/Holmes_Obsession_log",
            "Pandemic/Holmes_algorithm_log", "Pandemic/Holmes_outro_02_log",
            "Pandemic/ISHO_DB_derelicts_log", "Pandemic/ISHO_DB_ouposts_log",
            "Pandemic/storyDusker_01_Holmes_intro_log", "Singularity/SING_A_Log",
            "Singularity/SING_C_Log", "Singularity/SING_ColorB1_Log", "Singularity/SING_ColorB2_Log",
            "Singularity/SING_ColorB3_Log", "Singularity/SING_ColorD1_Log",
            "Singularity/SING_ColorD2_Log", "Singularity/SING_ColorD3_Log",
            "Singularity/SING_ColorD4_Log", "Singularity/SING_D_Log", "Singularity/SING_E_Log",
            "Super-Predator/SP_03_Log", "Super-Predator/SP_04_Log", "Super-Predator/SP_05_Log",
            "Super-Predator/SP_06_Log", "Super-Predator/SP_Color_Derelict1_Log",
            "Super-Predator/SP_Color_Derelict2_Log", "Super-Predator/SP_Color_Derelict3_Log",
            "Super-Predator/SP_Color_Outposts1_Log", "Super-Predator/SP_Color_Outposts2_Log",
            "Super-Predator/SP_Intro_Log",
        };
        static readonly string[] sam = {
            "010-Hello", "020-Adventures", "030-Celebrations", "040-Dreams", "050-Arguments",
            "060-Hiding", "070-Protests", "080-Control", "090-Threats", "100-Doubt", "110-Void",
            "120-Debate", "130-Bomb", "140-Sorry", "150-Communication", "160-Listening",
        };
        static readonly FieldInfo[] queues = Array.ConvertAll(new[] {
            "MedicalPriorityLogQueue", "MedicalNormalLogQueue", "MilitaryPriorityLogQueue",
            "MilitaryPriorityOutpostLogQueue", "MilitaryNormalDerelictLogQueue",
            "MilitaryNormalOutpostLogQueue", "GreyGooPriorityLogQueue", "GreyGooNormalLogQueue",
            "CosmicEventPriorityLogQueue", "CosmicEventNormalLogQueue", "SingularityPriorityLogQueue",
            "SingularityNormalLogQueue",
        }, name => AccessTools.Field(typeof(LogManager), name));
        static readonly FieldInfo[] initialized = Array.ConvertAll(new[] {
            "isMedicalQueueIntalized", "isMilitaryQueueIntalized", "isGreyGooQueueIntalized",
            "isCosmicEventQueueIntalized", "isSingularityQueueIntalized",
        }, name => AccessTools.Field(typeof(LogManager), name));
        static readonly string[] flags = {
            "OBSAMSTD", "OBSAMFIRST", "OBSAMCMPLTE", "FIRST_CLR_LG",
            "AREASENSOR_USED", "STEALTH_USED", "INTERFACE_USED", "SCAVENGER", "DIED"
        };
        static readonly string[] values = { "OBSAMNXT", "OBSAMLSTENTRY", "LAST_LOG_ID", "LAST_NOTICE_ID" };
        static readonly int[] group = { 0, 0, 1, 1, 1, 1, 2, 2, 3, 3, 4, 4 };
        static readonly Dictionary<string, int> indices = new Dictionary<string, int>(StringComparer.Ordinal);
        static List<string> catalog;
        static List<string> Catalog
        {
            get
            {
                if (catalog != null) return catalog;
                var directory = (List<string>)AccessTools.Method(typeof(LogManager), "GetEntireShipsLogDirectory")
                    .Invoke(null, null);
                catalog = new List<string>(story);
                catalog.AddRange(directory);
                for (int i = 0; i < catalog.Count; i++)
                    if (!indices.ContainsKey(catalog[i])) indices.Add(catalog[i], i);
                return catalog;
            }
        }

        int[] numbers, side;
        bool[] settings, ready;
        byte scans, logs;
        List<string> viewed;
        List<string>[] pending;

        static void WriteList(BinaryWriter w, List<string> list, bool priority)
        {
            if (list == null) { w.Write(false); return; }
            w.Write(true);
            int limit = Catalog.Count;
            if (priority) limit = story.Length;
            int count = 0;
            foreach (string key in list)
                if (key != null && indices.TryGetValue(key, out int found) && found < limit) count++;
            w.Size(count, priority ? 128 : 4096);
            foreach (string key in list)
                if (key != null && indices.TryGetValue(key, out int index) && index < limit) w.Write(index);
        }

        static List<string> ReadList(BinaryReader r, bool priority)
        {
            if (!r.ReadBoolean()) return null;
            int size = r.Size(priority ? 128 : 4096);
            var list = new List<string>(size);
            for (int i = 0; i < size; i++)
                list.Add(priority ? story[r.Range(0, story.Length - 1)] : Catalog[r.Range(0, Catalog.Count - 1)]);
            return list;
        }

        internal static void Write(BinaryWriter w)
        {
            var file = LogManager.LogDataFile;
            foreach (var key in flags) w.Write(GameSaveFile.Get(key, false));
            // Super-Predator tracks three scans outside the story journal.
            // The scavenger log uses the active universe's own objective file.
            var hunt = GalaxyProcessor.ObjectiveFile;
            int scans = 0, logs = hunt?.GetSetting("COMPLETED", false) == true ? 8 : 0;
            for (int i = 0; i < 3; i++)
            {
                if (GameSaveFile.Get("SP", "scn" + (i + 1), false)) scans |= 1 << i;
                if (hunt?.GetSetting("LOG_" + (i + 1), "VIEWED", false) == true) logs |= 1 << i;
            }
            w.Write((byte)scans);
            w.Write((byte)logs);
            w.Write(GameSaveFile.Get(values[0], 0));
            w.Write(GameSaveFile.Get(values[1], -1));
            w.Write(file?.GetValue(values[2], 0) ?? 0);
            w.Write(file?.GetValue(values[3], 0) ?? 0);
            int count = file?.GetGroupsByName("SAM_").Count ?? 0;
            w.Size(count, sam.Length);
            for (int i = 0; i < count; i++) w.Write(Array.IndexOf(sam, file.GetSetting("SAM_" + i, "FILE", "")));
            WriteList(w, GlobalSettings.LogFilesAlreadyViewed, false);
            foreach (var field in initialized) w.Write((bool)field.GetValue(null));
            foreach (var field in queues) WriteList(w, (List<string>)field.GetValue(null), true);
        }

        internal static StoryHistory Read(BinaryReader r)
        {
            var data = new StoryHistory {
                settings = Array.ConvertAll(flags, _ => r.ReadBoolean()),
                scans = r.ReadByte(), logs = r.ReadByte(),
                numbers = new[] { r.Range(0), r.Range(-1, 15), r.Range(0), r.Range(0) },
                side = new int[r.Size(sam.Length)]
            };
            if (data.scans > 7 || data.logs > 15) throw new InvalidDataException("Invalid objective flags.");
            for (int i = 0; i < data.side.Length; i++) data.side[i] = r.Range(-1, sam.Length - 1);
            data.viewed = ReadList(r, false) ?? new List<string>();
            data.ready = Array.ConvertAll(initialized, _ => r.ReadBoolean());
            data.pending = Array.ConvertAll(queues, _ => ReadList(r, true));
            for (int i = 0; i < group.Length; i++)
                if (data.ready[group[i]] && data.pending[i] == null)
                    throw new InvalidDataException("Incomplete story queue.");
            return data;
        }

        static bool Same(List<string> a, List<string> b)
        {
            if (a == b) return true;
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
            return true;
        }

        internal void Apply()
        {
            var file = LogManager.LogDataFile;
            for (int i = 0; i < flags.Length; i++)
                if (GameSaveFile.Get(flags[i], false) != settings[i]) GameSaveFile.Save(flags[i], settings[i]);
            var hunt = GalaxyProcessor.ObjectiveFile;
            for (int i = 0; i < 3; i++)
            {
                string scan = "scn" + (i + 1), log = "LOG_" + (i + 1);
                bool found = (scans & 1 << i) != 0, read = (logs & 1 << i) != 0;
                if (GameSaveFile.Get("SP", scan, false) != found)
                {
                    if (found) GameSaveFile.Save("SP", scan, true);
                    else GameSaveFile.Clear("SP", scan);
                }
                if (hunt != null && hunt.GetSetting(log, "VIEWED", false) != read)
                    hunt.SaveValue(log, "VIEWED", read);
            }
            bool completed = (logs & 8) != 0;
            if (hunt != null && hunt.GetSetting("COMPLETED", false) != completed) hunt.SaveValue("COMPLETED", completed);
            GlobalSettings.InterfaceUsedOnce = GameSaveFile.Get("INTERFACE_USED", false);
            for (int i = 0; i < 2; i++)
                if (GameSaveFile.Get(values[i], -i) != numbers[i]) GameSaveFile.Save(values[i], numbers[i]);
            for (int i = 2; i < values.Length; i++)
                if (file.GetValue(values[i], 0) != numbers[i]) file.SaveValue(values[i], numbers[i]);
            for (int i = 0; i < side.Length; i++)
            {
                if (side[i] < 0) continue;
                string group = "SAM_" + i, name = sam[side[i]];
                if (file.GetSetting(group, "FILE", "") == name) continue;
                file.SaveSetting(group, "FILE", name);
                file.SaveSetting(group, "TITLE", name.Substring(4).ToLowerInvariant());
            }
            if (!Same(GlobalSettings.LogFilesAlreadyViewed, viewed))
            {
                GlobalSettings.LogFilesAlreadyViewed = new List<string>(viewed);
                GameSaveFile.SaveStoryFilesReadList(GlobalSettings.LogFilesAlreadyViewed);
            }
            // Clone each queue. Native selection consumes and reorders it.
            for (int i = 0; i < initialized.Length; i++) initialized[i].SetValue(null, ready[i]);
            for (int i = 0; i < queues.Length; i++)
                queues[i].SetValue(null, pending[i] == null ? null : new List<string>(pending[i]));
        }
    }
}
