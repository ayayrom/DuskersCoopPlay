using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // The API permits several timers with the same content ID. Number them at
    // registration, before a one-shot can expire. Never send or invoke a callback.
    internal sealed class ModHazards
    {
        const int Limit = 256;
        static FieldInfo Field(string name) => AccessTools.Field(typeof(HazardTimer), name);
        static readonly FieldInfo interval = Field("interval"), chance = Field("chance"),
            cooldown = Field("cooldown"), stream = Field("random");

        sealed class Registration
        {
            internal int Number;
            internal HazardTimer Timer;
        }

        sealed class Group
        {
            internal int Last;
            internal readonly List<Registration> Pending = new List<Registration>();
        }

        static readonly Dictionary<string, Group> local = new Dictionary<string, Group>();

        [HarmonyPatch(typeof(Hazards), "Schedule")]
        internal static class Register
        {
            static void Postfix(HazardTimer __result)
            {
                if (NativePiloting.Game == null || __result == null) return;
                if (!local.TryGetValue(__result.Id, out var group)) local.Add(__result.Id, group = new Group());
                group.Pending.Add(new Registration { Number = ++group.Last, Timer = __result });
            }
        }

        [HarmonyPatch(typeof(Hazards), "ClearTimers")]
        internal static class Unload
        {
            static void Postfix() => Clear();
        }

        internal static void Clear() => local.Clear();

        // The remaining seconds travel in every frame. The timer definitions
        // and random state use the same order in the less frequent appendix.
        internal static void WriteClocks(BinaryWriter w)
        {
            int count = 0;
            foreach (var group in local.Values)
            {
                group.Pending.RemoveAll(item => item.Timer.IsCancelled);
                count += group.Pending.Count;
            }
            w.Size(count, Limit);
            foreach (var group in local.Values)
                foreach (var item in group.Pending) w.Write(item.Timer.Remaining);
        }

        internal static float[] ReadClocks(BinaryReader r)
        {
            var clocks = new float[r.Size(Limit)];
            for (int i = 0; i < clocks.Length; i++) clocks[i] = r.Real(0, float.MaxValue);
            return clocks;
        }

        internal static void Write(BinaryWriter w)
        {
            w.Size(local.Count, Limit);
            foreach (var pair in local)
            {
                w.WriteId(pair.Key);
                w.Write(pair.Value.Last);
                w.Size(pair.Value.Pending.Count, Limit);
                foreach (var item in pair.Value.Pending)
                {
                    var timer = item.Timer;
                    w.Write(item.Number);
                    w.Write((float)interval.GetValue(timer));
                    w.Write((float)cooldown.GetValue(timer));
                    w.Write((float)chance.GetValue(timer));
                    w.Write(timer.Checks);
                    w.Write(timer.Occurrences);
                    MissionMemory.Dice.Write(w, (Random)stream.GetValue(timer));
                }
            }
        }

        sealed class Entry
        {
            internal int Clock, Checks, Occurrences;
            internal float Interval, Cooldown, Chance;
            internal MissionMemory.Dice Random;
        }

        sealed class History
        {
            internal int Last;
            internal readonly Dictionary<int, Entry> Active = new Dictionary<int, Entry>();
        }

        readonly Dictionary<string, History> entries = new Dictionary<string, History>();
        int count;

        internal static ModHazards Read(BinaryReader r)
        {
            var result = new ModHazards();
            int groups = r.Size(Limit);
            for (int i = 0; i < groups; i++)
            {
                string id = r.ReadId();
                if (result.entries.ContainsKey(id))
                    throw new InvalidDataException("Invalid scheduled hazard ID.");
                var history = new History { Last = r.Range(1) };
                result.entries.Add(id, history);
                int length = r.Size(Limit - result.count);
                for (int j = 0; j < length; j++)
                {
                    int number = r.Range(1, history.Last);
                    if (history.Active.ContainsKey(number)) throw new InvalidDataException("Duplicate scheduled hazard.");
                    var entry = new Entry {
                        Clock = result.count++, Interval = r.Real(0, float.MaxValue),
                        Cooldown = r.Real(0, float.MaxValue), Chance = r.Real(0, 1), Checks = r.Range(0)
                    };
                    entry.Occurrences = r.Range(0, entry.Checks);
                    entry.Random = MissionMemory.Dice.Read(r);
                    history.Active.Add(number, entry);
                }
            }
            return result;
        }

        internal void Apply(float[] clocks, bool promote)
        {
            if (clocks.Length != count) throw new InvalidDataException("Inconsistent scheduled hazard clocks.");
            int matched = 0;
            foreach (var pair in local)
            {
                entries.TryGetValue(pair.Key, out var history);
                if (promote && history != null) pair.Value.Last = Math.Max(pair.Value.Last, history.Last);
                foreach (var item in pair.Value.Pending)
                {
                    var timer = item.Timer;
                    if (timer.IsCancelled) continue;
                    if (history == null || !history.Active.TryGetValue(item.Number, out var state) ||
                        state.Interval != (float)interval.GetValue(timer) ||
                        state.Cooldown != (float)cooldown.GetValue(timer) || state.Chance != (float)chance.GetValue(timer))
                    {
                        // A timer already spent on the old host must never
                        // start over on the freshly generated ship.
                        if (promote || history != null && item.Number <= history.Last) timer.Dispose();
                        continue;
                    }
                    matched++;
                    if (timer.Remaining != clocks[state.Clock]) Authority.Set(timer, "Remaining", clocks[state.Clock]);
                    if (timer.Checks != state.Checks) Authority.Set(timer, "Checks", state.Checks);
                    if (timer.Occurrences != state.Occurrences) Authority.Set(timer, "Occurrences", state.Occurrences);
                    if (promote) state.Random?.Apply((Random)stream.GetValue(timer));
                }
            }
            if (promote && matched != count)
                UnityEngine.Debug.LogWarning("CoopPlay could not resume every mod hazard. A matching local timer is missing.");
        }
    }
}
