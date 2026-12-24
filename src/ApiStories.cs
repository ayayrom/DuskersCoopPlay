using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // Transfer branch numbers and progress, then obtain the actual objective
    // keys and completion conditions from the locally registered story arc.
    internal sealed class ApiStories
    {
        static readonly object records = AccessTools.Field(typeof(Stories), "records").GetValue(null);
        static readonly MethodInfo read = AccessTools.Method(records.GetType(), "Read"),
            save = AccessTools.Method(records.GetType(), "Save"), refresh = AccessTools.Method(typeof(Stories), "Refresh");
        static ContentState cached;
        static Entry[] paths;
        Entry[] entries;

        sealed class Entry
        {
            internal string Id;
            internal byte[] Choices;
            internal int Count;
        }

        internal static void Clear()
        {
            cached = null;
            paths = null;
        }

        static Entry[] Capture()
        {
            var table = (ContentState)read.Invoke(records, null);
            if (cached == table && paths != null) return paths;
            var result = new List<Entry>();
            foreach (var story in Stories.All)
            {
                var arc = story.Arc;
                if (arc == null) continue;
                var history = story.History;
                if (history.Length == 0 || history[0] != arc.First.Key || story.Current == null) continue;
                var choices = new byte[history.Length - 1];
                for (int i = 0; i < choices.Length; i++)
                {
                    var step = arc.Find(history[i]);
                    int branch = step == null ? -1 : Array.IndexOf(step.Next, history[i + 1]);
                    if (branch < 0) throw new InvalidDataException("Incompatible local story history.");
                    choices[i] = checked((byte)branch);
                }
                result.Add(new Entry { Id = story.Id, Choices = choices, Count = story.Count });
            }
            cached = table;
            return paths = result.ToArray();
        }

        internal static void Write(BinaryWriter w)
        {
            var list = Capture();
            w.Size(list.Length, 1024);
            foreach (var entry in list)
            {
                w.WriteId(entry.Id);
                w.Write(checked((byte)entry.Choices.Length));
                w.Write(entry.Choices);
                w.Write(entry.Count);
            }
        }

        internal static ApiStories Read(BinaryReader r)
        {
            var state = new ApiStories { entries = new Entry[r.Size(1024)] };
            var seen = new HashSet<string>();
            for (int i = 0; i < state.entries.Length; i++)
            {
                var entry = state.entries[i] = new Entry { Id = r.ReadId() };
                if (!seen.Add(entry.Id)) throw new InvalidDataException("Duplicate story arc.");
                int length = r.ReadByte();
                entry.Choices = r.ReadBytes(length);
                if (entry.Choices.Length != length) throw new EndOfStreamException();
                entry.Count = r.Range(0);
            }
            return state;
        }

        static string Progress(Entry entry, StoryArc arc)
        {
            var state = new ContentState(entry.Id);
            var step = arc.First;
            string path = step.Key;
            foreach (int branch in entry.Choices)
            {
                var next = step.Next;
                if (branch >= next.Length) throw new InvalidDataException("Unknown story branch.");
                state["done." + step.Key] = "1";
                step = arc.Find(next[branch]);
                path += "," + step.Key;
            }
            if (entry.Count > step.Goal) throw new InvalidDataException("Invalid objective count.");
            state["step"] = step.Key;
            state["path"] = path;
            if (entry.Count > 0) state.Set("count", entry.Count);
            if (entry.Count == step.Goal)
            {
                state["done." + step.Key] = "1";
                state[step.Next.Length == 0 ? "complete" : "choose"] = "1";
            }
            return state.Serialize();
        }

        internal bool Apply()
        {
            var before = (ContentState)read.Invoke(records, null);
            if (before == null)
            {
                if (entries.Length != 0) throw new InvalidDataException("Missing API story record.");
                return false;
            }
            var keys = before.Keys;
            if (entries.Length == 0 && keys.Length == 0) return false;
            var draft = new ContentState(before.Id);
            foreach (string id in keys)
                if (Stories.Arcs.Get(id) == null) draft[id] = before[id];
            foreach (var entry in entries)
            {
                var arc = Stories.Arcs.Get(entry.Id);
                if (arc == null) throw new InvalidDataException("Missing API story definition.");
                draft[entry.Id] = Progress(entry, arc);
            }
            if (keys.Length == draft.Keys.Length && Array.TrueForAll(keys, key => before[key] == draft[key])) return false;
            // No replay of reward callbacks, objective completions or choices.
            if (!OnlineRun.Active || !NavigationGuard.Applying || !(bool)save.Invoke(records, new object[] { before, draft }))
                throw new InvalidDataException("Could not restore shared story progress.");
            refresh.Invoke(null, null);
            return true;
        }
    }
}
