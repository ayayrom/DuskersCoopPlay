using System;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // Clock and policy for each native random check. Rolling the dice or calling
    // ExecuteEvent on a guest would pick a new victim and duplicate side effects.
    internal struct EventSchedule
    {
        internal static readonly Type[] Types = {
            typeof(AsteroidEvent), typeof(AirlockSealFailEvent), typeof(CloseCommandEvent),
            typeof(DoorFailEvent), typeof(RoomDestroyEvent)
        };
        static readonly FieldInfo clock = AccessTools.Field(typeof(BaseGameEvent), "eventTimerCurrent");
        static readonly FieldInfo cooling = AccessTools.Field(typeof(BaseGameEvent), "isCoolingDown");
        static readonly FieldInfo slimeClock = AccessTools.Field(typeof(EnemyManager), "_slimeSpawnCheckTimer");
        static readonly FieldInfo slimeCount = AccessTools.Field(typeof(EnemyManager), "_slimesSpawnedSoFar");

        struct Check
        {
            internal int Kind;
            internal bool Cooling, Once;
            internal float Elapsed, Chance, Interval, Cooldown;
        }

        Check[] checks;
        float nextSlime;
        int spawned;

        internal static void Write(BinaryWriter w)
        {
            var events = Hazards.NativeEvents;
            int count = 0;
            foreach (var e in events) if (Array.IndexOf(Types, e.GetType()) >= 0) count++;
            w.Size(count, 256);
            foreach (var e in events)
            {
                int kind = Array.IndexOf(Types, e.GetType());
                if (kind < 0) continue;
                w.Write(kind);
                w.Write((bool)cooling.GetValue(e));
                w.Write(e.OneTimeEvent);
                w.Write((float)clock.GetValue(e));
                w.Write(e.Probability);
                w.Write(e.CheckFrequency);
                w.Write(e.Cooldown);
            }
            var manager = EnemyManager.Instance;
            w.Write(manager == null ? 0f : (float)slimeClock.GetValue(manager));
            w.Write(manager == null ? 0 : (int)slimeCount.GetValue(manager));
        }

        internal static EventSchedule Read(BinaryReader r)
        {
            var checks = new Check[r.Size(256)];
            for (int i = 0; i < checks.Length; i++)
                checks[i] = new Check {
                    Kind = r.Range(0, Types.Length - 1), Cooling = r.ReadBoolean(), Once = r.ReadBoolean(),
                    Elapsed = r.Real(0, 10000000), Chance = r.Real(), Interval = r.Real(0, 10000000),
                    Cooldown = r.Real(0, 10000000)
                };
            return new EventSchedule { checks = checks, nextSlime = r.Real(), spawned = r.Range(0) };
        }

        internal void Apply()
        {
            // Match by type and occurrence. Never initialize an event just to
            // copy a timer, since initialization can change room hazard flags.
            var events = Hazards.NativeEvents;
            foreach (var check in checks)
            {
                for (int i = 0; i < events.Length; i++)
                {
                    var e = events[i];
                    if (e == null || e.GetType() != Types[check.Kind]) continue;
                    events[i] = null;
                    cooling.SetValue(e, check.Cooling);
                    clock.SetValue(e, check.Elapsed);
                    if (e.OneTimeEvent != check.Once) Authority.Set(e, "OneTimeEvent", check.Once);
                    if (e.Probability != check.Chance) Authority.Set(e, "Probability", check.Chance);
                    if (e.CheckFrequency != check.Interval) Authority.Set(e, "CheckFrequency", check.Interval);
                    if (e.Cooldown != check.Cooldown) Authority.Set(e, "Cooldown", check.Cooldown);
                    break;
                }
            }
            if (EnemyManager.Instance == null) return;
            slimeClock.SetValue(EnemyManager.Instance, nextSlime);
            slimeCount.SetValue(EnemyManager.Instance, spawned);
        }
    }
}
