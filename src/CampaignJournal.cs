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
        static ObjectivesUI displayed;
        static bool Guest => NativePiloting.Game?.Hosting == false;
        int missions, threat;
        Step[] progress;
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
            displayed = null;
            baked.Clear();
        }

        static IEnumerable<string> Keys(Storyline arc)
        {
            for (int i = 0; i < arc.StepsCount; i++) yield return "step" + (char)('A' + i);
            for (int i = 0; i < arc.NotesCount; i++) yield return Storyline.GetNoteName(i);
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
                foreach (string key in Keys(arc)) w.Write((int)(file?.GetValue(arc.StringId, key, 0) ?? 0));
        }

        public static void Write(BinaryWriter w)
        {
            WriteProgress(w);
            var file = LogManager.LogDataFile;
            var pages = new List<Page>();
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
            w.Size(pages.Count, 2048);
            foreach (var entry in pages)
            {
                w.Write(entry.Number);
                w.Display(entry.Body);
            }

            var category = ObjectivesUI.Instance?.GetCategoryObject("sam");
            w.Size(category?.EntryItemList.Count ?? 0, 16);
            if (category != null)
                foreach (var entry in category.EntryItemList)
                {
                    w.Text(file?.GetSetting("SAM_" + entry.Key, "TITLE", "") ?? "");
                    w.Display(entry.EntryUIItem.EntryKey);
                }
        }

        public static CampaignJournal Read(BinaryReader r)
        {
            var journal = new CampaignJournal {
                missions = r.Range(0), threat = r.Range(0, 4), known = Types(r), exploring = Types(r)
            };
            var steps = new List<Step>();
            foreach (var arc in StorylineManager.Instance.AllStorylines)
                foreach (string key in Keys(arc)) steps.Add(r.Kind<Step>());
            journal.progress = steps.ToArray();
            journal.logs = new Page[r.Size(2048)];
            for (int i = 0; i < journal.logs.Length; i++)
                journal.logs[i] = new Page { Number = r.Range(0), Body = r.Display() };
            journal.notes = new Page[r.Size(16)];
            for (int i = 0; i < journal.notes.Length; i++)
                journal.notes[i] = new Page { Title = r.GameName(), Body = r.Display() };
            return journal;
        }

        public void Apply()
        {
            if (GameSaveFile.Get("MISSIONS", 0) != missions) GameSaveFile.Save("MISSIONS", missions);
            for (int i = Campaign.ThreatLevel; i < threat; i++) GalaxyProcessor.UnlockNextInfestationType();
            GlobalSettings.DiscoveredUpgrades = new List<DroneUpgradeType>(known);
            GlobalSettings.DiscoveredUpgrades_Exploring = new List<DroneUpgradeType>(exploring);
            var file = LogManager.LogDataFile;
            var ui = ObjectivesUI.Instance;
            if (file == null || ui == null || GalaxyProcessor.ObjectiveProgressFile == null) return;
            bool changed = displayed != ui || current == null || current.notes.Length != notes.Length;
            int position = 0;
            foreach (var arc in StorylineManager.Instance.AllStorylines)
                foreach (string key in Keys(arc))
                {
                    var value = progress[position++];
                    if (file.GetValue(arc.StringId, key, 0) == (int)value) continue;
                    file.SaveValue(arc.StringId, key, (int)value);
                    changed = true;
                }
            current = this;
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
                if (!Guest || current == null) return;
                __instance.Reset(EntryTypeEnum.Log, true);
                if (!__instance.CategoryExists("log")) __instance.AddCategory("log", "Unfiled", EntryTypeEnum.Log);
                int index = 0;
                foreach (var page in current.logs)
                    __instance.AddEntryListing("log", "shared" + index++, "Log " + page.Number, page.Body, false);
            }
        }

        [HarmonyPatch(typeof(ObjectivesUI), "ShowEntryData")]
        static class ShowEntry
        {
            static bool Prefix(ObjectivesUI __instance, ObjectivesUI.EntryItem __0)
            {
                if (!Guest || __0 == null || __0.Parent.EntryType != EntryTypeEnum.Log ||
                    !__0.Key.StartsWith("shared", StringComparison.Ordinal)) return true;
                // The normal log reader treats the entry as a file key.
                __instance.reader.entryTextLabel.text = __0.EntryUIItem.EntryKey;
                return false;
            }
        }
    }
}
