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
        static List<Page> recent;
        static readonly ShipInfestationType[] threats = {
            ShipInfestationType.PatrolBot, ShipInfestationType.Brute, ShipInfestationType.Swarm, ShipInfestationType.Slime
        };
        static readonly Dictionary<string, string[]> keys = new Dictionary<string, string[]>();
        const string CacheName = "coopplay-journal.bin";
        static ObjectivesUI displayed;
        static bool Guest => NativePiloting.Game?.Hosting == false;
        int missions, threat;
        Step[] progress;
        bool[] completed;
        StoryHistory history;
        ApiInventory equipment;
        ApiStories stories;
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
            current = null;
            archived = latestPage = 0;
            recent = null;
            keys.Clear();
            ApiStories.Clear();
            displayCache = null;
            inherited.Clear();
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

        public static void WriteProgress(BinaryWriter w)
        {
            w.Write(GameSaveFile.Get("MISSIONS", 0));
            w.Write(Campaign.ThreatLevel);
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
            ApiStories.Write(w);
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
                latestPage = latest;
                recent = Pages().FindAll(p => p.Number > archived);
            }
            WritePages(w, recent);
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
                missions = r.Range(0), threat = r.Range(0, 4), known = Types(r), exploring = Types(r)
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
            journal.stories = ApiStories.Read(r);
            return journal;
        }

        public static CampaignJournal Read(BinaryReader r)
        {
            var journal = ReadProgress(r);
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
            equipment.Apply();
            bool changed = stories.Apply();
            if (GameSaveFile.Get("MISSIONS", 0) != missions) GameSaveFile.Save("MISSIONS", missions);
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
