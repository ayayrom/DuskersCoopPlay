using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;

namespace CoopPlay
{
    // GameOverWindow ranks the current run against up to five prior ships
    // and marks new records relative to the start of this run.
    internal sealed class CampaignScores
    {
        // Both the Top Campaigns display and the five-run archive break
        // ties in enumeration order. A guest can receive an older entry
        // after a newer one. Feed the game the runs in play order.
        [HarmonyPatch(typeof(GameSaveFile), nameof(GameSaveFile.GetAllGroups), new[] { typeof(string) })]
        internal static class PlayOrder
        {
            static void Postfix(string __0, List<string> __result)
            {
                if (__0 != "STAT_" || !OnlineRun.Active || __result.Count < 2) return;
                __result.Sort((a, b) => GalaxyHistory.Id(a, "STAT_").CompareTo(GalaxyHistory.Id(b, "STAT_")));
            }
        }

        sealed class Run
        {
            internal string Key, Ship;
            internal int[] Scores;
        }

        static readonly string[] current = CampaignJournal.ScoreKeys("ST_CUR_");
        static readonly string[] best = CampaignJournal.ScoreKeys("ST_BST_");
        int[] baseline;
        Run[] runs;

        internal static void Write(BinaryWriter w)
        {
            foreach (string key in best) w.Write(GameSaveFile.Get("PREPLAY", key, -1));
            var groups = GameSaveFile.GetAllGroups("STAT_");
            w.Size(groups.Count, 5);
            foreach (string group in groups)
            {
                w.Write(GalaxyHistory.Id(group, "STAT_"));
                w.Text(GameSaveFile.Get(group, "NAME", ""));
                foreach (string key in current) w.Write(GameSaveFile.Get(group, key, -1));
            }
        }

        internal static CampaignScores Read(BinaryReader r)
        {
            var result = new CampaignScores {
                baseline = Array.ConvertAll(best, _ => r.Range(-1)), runs = new Run[r.Size(5)]
            };
            var seen = new HashSet<string>();
            for (int i = 0; i < result.runs.Length; i++)
            {
                var run = result.runs[i] = new Run {
                    Key = "STAT_" + r.Range(0), Ship = r.GameName(),
                    Scores = Array.ConvertAll(current, _ => r.Range(-1))
                };
                if (!seen.Add(run.Key)) throw new InvalidDataException("Duplicate campaign result.");
            }
            return result;
        }

        static void Restore(string group, string[] keys, int[] values)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                if (GameSaveFile.Get(group, keys[i], -1) == values[i]) continue;
                if (values[i] < 0) GameSaveFile.Clear(group, keys[i]);
                else GameSaveFile.Save(group, keys[i], values[i]);
            }
        }

        static bool Matches(string group, string[] keys, int[] values)
        {
            for (int i = 0; i < keys.Length; i++)
                if (GameSaveFile.Get(group, keys[i], -1) != values[i]) return false;
            return true;
        }

        internal void Apply()
        {
            var existing = GameSaveFile.GetAllGroups("STAT_");
            if (existing.Count == runs.Length && Matches("PREPLAY", best, baseline) &&
                Array.TrueForAll(runs, run => existing.Contains(run.Key) && GameSaveFile.Get(run.Key, "NAME", "") == run.Ship &&
                    Matches(run.Key, current, run.Scores))) return;
            GameSaveFile.BeginBatch();
            try
            {
                Restore("PREPLAY", best, baseline);
                foreach (string key in existing)
                    if (!Array.Exists(runs, run => run.Key == key)) GameSaveFile.ClearGroup(key);
                foreach (var run in runs)
                {
                    Restore(run.Key, current, run.Scores);
                    if (GameSaveFile.Get(run.Key, "NAME", "") != run.Ship)
                        GameSaveFile.Save(run.Key, "NAME", run.Ship);
                }
            }
            finally { GameSaveFile.EndBatch(); }
        }
    }
}
