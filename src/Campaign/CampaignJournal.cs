using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using Step = ObjectiveManual.StepStateEnum;

namespace CoopPlay
{
    // Save keys and resource identifiers come from local game definitions.
    // Only bounded numbers, enum values and display text cross the connection.
    internal sealed class CampaignJournal
    {
        sealed class Page
        {
            public int Number;
            public string Title, Body;
        }

        static readonly System.Reflection.MethodInfo refresh =
            AccessTools.Method(typeof(StorylineObjectivesRefresher), "RefreshStoryline");
        static readonly Dictionary<string, string> baked = new Dictionary<string, string>();
        static CampaignJournal current;
        static readonly List<Page> inherited = new List<Page>();
        static string displayCache;
        static int archived, latestPage;
        static byte[] recent;
        static readonly ShipInfestationType[] threats = {
            ShipInfestationType.PatrolBot, ShipInfestationType.Brute, ShipInfestationType.Swarm, ShipInfestationType.Slime
        };
        static readonly Dictionary<string, string[]> keys = new Dictionary<string, string[]>();
        const string CacheName = "coopplay-journal.bin";
        static ObjectivesUI displayed;
        static bool Guest => NativePiloting.Game?.Hosting == false;
        int threat, bestDays, plays;
        Step[] progress;
        bool[] completed;
        StoryHistory history;
        CampaignScores scores;
        ApiInventory equipment;
        DroneUpgradeType[] known, exploring;
        Page[] logs, notes;
        public static int LogCount => current?.logs.Length ?? 0;

        public static void Install(ModContext mod)
        {
            mod.Patch(typeof(SideStory));
            mod.Patch(typeof(ShowLogs));
            mod.Patch(typeof(ShowEntry));
        }

        public static void Clear()
        {
            Reset();
            displayCache = null;
            inherited.Clear();
        }

        // A campaign reset keeps the pilot's log archive, including pages
        // inherited when this player took over as host.
        internal static void Reset()
        {
            current = null;
            archived = latestPage = 0;
            recent = null;
            keys.Clear();
            displayed = null;
            baked.Clear();
        }

        static string[] Keys(Storyline arc)
        {
            if (keys.TryGetValue(arc.StringId, out var result)) return result;
            result = new string[arc.StepsCount + arc.NotesCount];
            for (int i = 0; i < arc.StepsCount; i++) result[i] = "step" + (char)('A' + i);
            for (int i = 0; i < arc.NotesCount; i++) result[i + arc.StepsCount] = Storyline.GetNoteName(i);
            return keys[arc.StringId] = result;
        }

        static void Types(BinaryWriter w, List<DroneUpgradeType> types)
        {
            w.Size(types?.Count ?? 0, 256);
            if (types != null) foreach (var type in types) w.Write((int)type);
        }

        static DroneUpgradeType[] Types(BinaryReader r)
        {
            var types = new DroneUpgradeType[r.Size(256)];
            for (int i = 0; i < types.Length; i++) types[i] = r.Kind<DroneUpgradeType>();
            return types;
        }

        // Boarding can repeat during recovery. Visit counts govern companion
        // spawns, and rescues are kept in the universe rather than the fleet.
        static readonly string[] counters = {
            "UNIVERSE_PLAYS", "STAT_VDUN", "STAT_VSYS", "DBF_SPAWN", "DBF_DIED", "DBF_HOME"
        };
        static readonly string[] statistics = StatisticKeys();
        int[] counts, totals;

        // Only the authority executes upgrades, records kills and spends fuel.
        // All three columns of the statistics screen belong to the active
        // co-op slot. Reapplying a checkpoint must replace, never add, them.
        static string[] StatisticKeys()
        {
            var fields = new List<string> {
                "DAYS", "SYS_VISITED", "GAL_VISITED", "SCRAP_COL", "JFUEL_COL", "PFUEL_COL", "DRN_DEAD"
            };
            for (int i = 1; i < (int)ShipInfestationType.NumberOfInfestationTypes; i++)
                fields.Add("ENKILL_" + (ShipInfestationType)i);
            for (int i = 0; i < (int)DungeonTypeEnum.NumberOfDungeonTypes; i++)
                fields.Add("VISITED_" + (DungeonTypeEnum)i);
            for (int i = 0; i < (int)DroneUpgradeType.NumberOfUpgrades; i++)
                fields.Add("DUPG_USED_" + (DroneUpgradeType)i);
            for (int i = 1; i < (int)ShipUpgradeType.NumberOfShipUpgradeTypes; i++)
                fields.Add("SUPG_USED_" + (ShipUpgradeType)i);
            // The first-run checks for starting equipment, system details
            // and ship logs use the campaign's play count after a reset.
            var result = new List<string> {
                "PLAYS", "PLAYS_SINCE_TUT", "MISSIONS", "RESETS", "ST_TTL_PLAYER_DEATH", "ST_TTL_UN_VISITED"
            };
            foreach (string prefix in new[] { "ST_CUR_", "ST_BST_", "ST_TTL_" })
                foreach (string field in fields) result.Add(prefix + field);
            return result.ToArray();
        }

        internal static string[] ScoreKeys(string prefix) =>
            Array.FindAll(statistics, key => key.StartsWith(prefix, StringComparison.Ordinal));

        void ApplyStatistics()
        {
            bool writing = false;
            try
            {
                for (int i = 0; i < statistics.Length; i++)
                {
                    if (GameSaveFile.Get(statistics[i], -1) == totals[i]) continue;
                    if (!writing) GameSaveFile.BeginBatch();
                    writing = true;
                    if (totals[i] < 0) GameSaveFile.Clear(statistics[i]);
                    else GameSaveFile.Save(statistics[i], totals[i]);
                }
            }
            finally { if (writing) GameSaveFile.EndBatch(); }
        }

        public static void WriteProgress(BinaryWriter w)
        {
            w.Write(Campaign.ThreatLevel);
            w.Write(Campaign.BestDays);
            // Soft reset increments the save counter without reloading the
            // player's cached value. Preserve both until the next full load.
            w.Write(GlobalSettings.NumUniversePlays);
            foreach (string key in counters) w.Write(UniverseSaveFile.Get(key, 0));
            // A takeover can record a zero payout. Keep that entry distinct
            // from a counter which this campaign has never written.
            foreach (string key in statistics) w.Write(GameSaveFile.Get(key, -1));
            Types(w, GlobalSettings.DiscoveredUpgrades);
            Types(w, GlobalSettings.DiscoveredUpgrades_Exploring);
            var file = LogManager.LogDataFile;
            foreach (var arc in StorylineManager.Instance.AllStorylines)
            {
                w.Write(file?.GetValue(arc.StringId, "COMPLETED", false) ?? false);
                foreach (string key in Keys(arc)) w.Write(file?.GetValue(arc.StringId, key, 0) ?? 0);
            }
            StoryHistory.Write(w);
            ApiInventory.Write(w);
        }

        static List<Page> Pages()
        {
            var file = LogManager.LogDataFile;
            var pages = new List<Page>(inherited);
            if (file != null)
            {
                foreach (var group in file.GetGroupsByName("LOG_"))
                {
                    string name = file.GetSetting(group, "FILE", "");
                    if (string.IsNullOrEmpty(name) || Path.GetFileName(name) != name) continue;
                    int id = file.GetValue(group, "LOGID", 0);
                    if (!baked.TryGetValue(name, out string body))
                    {
                        string path = Path.Combine(GameFileHelper.GetDataUniverseLogLocation(), name + ".bkd");
                        if (!File.Exists(path)) continue;
                        baked[name] = body = LogManager.GetLogFromFile(path);
                    }
                    pages.Add(new Page { Number = id, Body = body });
                }
            }
            pages.Sort((a, b) => a.Number.CompareTo(b.Number));
            return pages;
        }

        static void WritePages(BinaryWriter w, List<Page> pages)
        {
            w.Size(pages.Count, 2048);
            foreach (var entry in pages)
            {
                w.Write(entry.Number);
                w.Display(entry.Body);
            }
        }

        static Page[] ReadPages(BinaryReader r)
        {
            var pages = new Page[r.Size(2048)];
            for (int i = 0; i < pages.Length; i++)
                pages[i] = new Page { Number = r.Range(0), Body = r.Display() };
            return pages;
        }

        // Keep inherited pages as display-only data in the new hosted profile.
        // Neither a game save key nor a filename comes from the network.
        internal static void Promote(string folder)
        {
            displayCache = Path.Combine(folder, CacheName);
            if (current?.logs != null) Inherit(current.logs);
        }

        static void Inherit(Page[] pages)
        {
            if (displayCache == null || pages.Length == 0) return;
            recent = null;
            foreach (var page in pages)
            {
                int id = inherited.FindIndex(p => p.Number == page.Number && (p.Number != 0 || p.Body == page.Body));
                if (id < 0) inherited.Add(page);
                else inherited[id] = page;
            }
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream))
            {
                WritePages(w, inherited);
                if (stream.Length > 8 * Protocol.MaxWorld) throw new InvalidDataException("Journal is too large.");
                try { File.WriteAllBytes(displayCache, stream.ToArray()); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    UnityEngine.Debug.LogWarning("CoopPlay could not save the inherited journal display cache.");
                }
            }
        }

        internal static void Load(string folder)
        {
            string path = Path.Combine(folder, CacheName);
            if (!File.Exists(path)) return;
            try
            {
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (r.BaseStream.Length > 8 * Protocol.MaxWorld) throw new InvalidDataException("Journal is too large.");
                    var pages = ReadPages(r);
                    if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("Unexpected journal data.");
                    inherited.AddRange(pages);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                e is InvalidDataException || e is System.Text.DecoderFallbackException)
            {
                UnityEngine.Debug.LogWarning("CoopPlay could not read the inherited journal display cache.");
            }
        }

        // The boarding checkpoint already contains the archive. Include only
        // entries earned after that snapshot in the mission and exit updates.
        internal static void WriteMission(BinaryWriter w)
        {
            WriteProgress(w);
            int latest = LogManager.LogDataFile?.GetValue("LAST_LOG_ID", 0) ?? 0;
            if (latest <= archived) { w.Size(0, 2048); return; }
            if (recent == null || latest != latestPage)
            {
                // The same immutable pages can appear in every mission update.
                using (var buffer = new MemoryStream())
                using (var pages = new BinaryWriter(buffer))
                {
                    WritePages(pages, Pages().FindAll(p => p.Number > archived));
                    recent = buffer.ToArray();
                    latestPage = latest;
                }
            }
            w.Write(recent);
        }

        internal static CampaignJournal ReadMission(BinaryReader r)
        {
            var journal = ReadProgress(r);
            journal.logs = ReadPages(r);
            return journal;
        }

        internal void ApplyMission()
        {
            ApplyProgress();
            if (GameSync.Rebuilding) Inherit(logs);
        }

        public static void Write(BinaryWriter w)
        {
            WriteProgress(w);
            CampaignScores.Write(w);
            var file = LogManager.LogDataFile;
            archived = file?.GetValue("LAST_LOG_ID", 0) ?? 0;
            recent = null;
            WritePages(w, Pages());

            var category = ObjectivesUI.Instance?.GetCategoryObject("sam");
            w.Size(category?.EntryItemList.Count ?? 0, 16);
            if (category != null)
                foreach (var entry in category.EntryItemList)
                {
                    w.Text(file?.GetSetting("SAM_" + entry.Key, "TITLE", "") ?? "");
                    w.Display(entry.EntryUIItem.EntryKey);
                }
        }

        internal static CampaignJournal ReadProgress(BinaryReader r)
        {
            var journal = new CampaignJournal {
                threat = r.Range(0, 4), bestDays = r.Range(0), plays = r.Range(0),
                counts = Array.ConvertAll(counters, key => r.Range(0)),
                totals = Array.ConvertAll(statistics, key => r.Range(-1)), known = Types(r), exploring = Types(r)
            };
            var steps = new List<Step>();
            var finished = new List<bool>();
            foreach (var arc in StorylineManager.Instance.AllStorylines)
            {
                finished.Add(r.ReadBoolean());
                foreach (string key in Keys(arc)) steps.Add(r.Kind<Step>());
            }
            journal.progress = steps.ToArray();
            journal.completed = finished.ToArray();
            journal.history = StoryHistory.Read(r);
            journal.equipment = ApiInventory.Read(r);
            return journal;
        }

        public static CampaignJournal Read(BinaryReader r)
        {
            var journal = ReadProgress(r);
            journal.scores = CampaignScores.Read(r);
            journal.logs = ReadPages(r);
            journal.notes = new Page[r.Size(16)];
            for (int i = 0; i < journal.notes.Length; i++)
                journal.notes[i] = new Page { Title = r.GameName(), Body = r.Display() };
            return journal;
        }

        static bool SameTypes(List<DroneUpgradeType> current, DroneUpgradeType[] expected)
        {
            if (current == null || current.Count != expected.Length) return false;
            for (int i = 0; i < expected.Length; i++) if (current[i] != expected[i]) return false;
            return true;
        }

        // An active mission can change objectives and discoveries before the
        // next map snapshot. Keep the existing log archive and UI intact.
        internal bool ApplyProgress()
        {
            bool changed = equipment.Apply();
            ApplyStatistics();
            if (GlobalSettings.BestDaysSurvived != bestDays)
            {
                GlobalSettings.BestDaysSurvived = bestDays;
                GameSaveFile.SaveBestDaysSurvived(bestDays);
            }
            for (int i = 0; i < counters.Length; i++)
                if (UniverseSaveFile.Get(counters[i], 0) != counts[i]) UniverseSaveFile.Save(counters[i], counts[i]);
            GlobalSettings.NumUniversePlays = plays;
            GlobalSettings.OwnsDronesBestFriend = UniverseSaveFile.Get("DBF_HOME", 0) > 0;
            // A replayed trip or a discarded attempt can leave a guest ahead
            // of the shared progression. Rebuild the stock unlock order.
            if (Campaign.ThreatLevel > threat)
            {
                for (int i = threat; i < threats.Length; i++) GameSaveFile.Save("EN_" + threats[i], "STATE", 0);
                GalaxyProcessor.ClearUnloackedInfectionTypeList();
                GalaxyProcessor.LoadUnlockedInfestationTypeList();
            }
            for (int i = Campaign.ThreatLevel; i < threat; i++) GalaxyProcessor.UnlockNextInfestationType();
            if (!SameTypes(GlobalSettings.DiscoveredUpgrades, known))
            {
                GlobalSettings.DiscoveredUpgrades = new List<DroneUpgradeType>(known);
                GameSaveFile.SaveDiscoveredUpgradesList(GlobalSettings.DiscoveredUpgrades);
            }
            if (!SameTypes(GlobalSettings.DiscoveredUpgrades_Exploring, exploring))
            {
                GlobalSettings.DiscoveredUpgrades_Exploring = new List<DroneUpgradeType>(exploring);
                GameSaveFile.SaveDiscoveredUpgradesExploringList(GlobalSettings.DiscoveredUpgrades_Exploring);
            }
            var file = LogManager.LogDataFile;
            if (file == null) return changed;
            int position = 0, index = 0;
            history.Apply();
            foreach (var arc in StorylineManager.Instance.AllStorylines)
            {
                bool done = completed[index++];
                if (file.GetValue(arc.StringId, "COMPLETED", false) != done)
                {
                    file.SaveValue(arc.StringId, "COMPLETED", done);
                    changed = true;
                }
                foreach (string key in Keys(arc))
                {
                    var value = progress[position++];
                    if (file.GetValue(arc.StringId, key, 0) == (int)value) continue;
                    file.SaveValue(arc.StringId, key, (int)value);
                    changed = true;
                }
            }
            return changed;
        }

        public void Apply()
        {
            bool changed = ApplyProgress();
            scores.Apply();
            var ui = ObjectivesUI.Instance;
            changed |= displayed != ui || current == null || current.notes.Length != notes.Length;
            current = this;
            if (LogManager.LogDataFile == null || ui == null || GalaxyProcessor.ObjectiveProgressFile == null) return;
            if (!changed) return;
            displayed = ui;
            // Use native objective definitions without rerolling log queues or
            // advancing achievements merely because a remote client joined.
            ObjectiveManual.Reset();
            foreach (var arc in StorylineManager.Instance.AllStorylines)
                refresh.Invoke(null, new object[] { arc });
            if (notes.Length != 0)
            {
                ui.AddCategory("sam", "hey you", EntryTypeEnum.Objective);
                for (int i = 0; i < notes.Length; i++)
                    ui.AddEntryListing("sam", i.ToString(), notes[i].Title, notes[i].Body + "\n", false);
                ui.SetCategoryDim("sam", notes.Length == 16);
            }
            if (ObjectiveManual.AnyChangedItems()) SystemOverlayUI.Instance?.BeginBlinkObjectiveButton();
        }

        [HarmonyPatch(typeof(SamLogs), "Refresh")]
        static class SideStory
        {
            static bool Prefix() => !Guest;
        }

        [HarmonyPatch(typeof(ObjectivesUI), "SetVisibility", new Type[0])]
        static class ShowLogs
        {
            static void Prefix(ObjectivesUI __instance)
            {
                if (NativePiloting.Game == null || (Guest ? current == null : inherited.Count == 0)) return;
                __instance.Reset(EntryTypeEnum.Log, true);
                if (!__instance.CategoryExists("log")) __instance.AddCategory("log", "Unfiled", EntryTypeEnum.Log);
                int index = 0;
                IEnumerable<Page> pages = Guest ? (IEnumerable<Page>)current.logs : Pages();
                foreach (var page in pages)
                    __instance.AddEntryListing("log", "shared" + index++, "Log " + page.Number, page.Body, false);
            }
        }

        [HarmonyPatch(typeof(ObjectivesUI), "ShowEntryData")]
        static class ShowEntry
        {
            static bool Prefix(ObjectivesUI __instance, ObjectivesUI.EntryItem __0)
            {
                if (NativePiloting.Game == null || __0 == null || __0.Parent.EntryType != EntryTypeEnum.Log ||
                    !__0.Key.StartsWith("shared", StringComparison.Ordinal)) return true;
                // The normal log reader treats the entry as a file key.
                __instance.reader.entryTextLabel.text = __0.EntryUIItem.EntryKey;
                return false;
            }
        }
    }
}
