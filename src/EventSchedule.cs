using System;
using System.Collections.Generic;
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
        internal static readonly FieldInfo Random = AccessTools.Field(typeof(BaseGameEvent), "rnd");
        static readonly FieldInfo clock = AccessTools.Field(typeof(BaseGameEvent), "eventTimerCurrent");
        static readonly FieldInfo cooling = AccessTools.Field(typeof(BaseGameEvent), "isCoolingDown");
        static readonly FieldInfo nextEnemy = AccessTools.Field(typeof(EnemyManager), "_nextUniqueEnemyId");
        static readonly FieldInfo slimeClock = AccessTools.Field(typeof(EnemyManager), "_slimeSpawnCheckTimer");
        static readonly FieldInfo slimeCount = AccessTools.Field(typeof(EnemyManager), "_slimesSpawnedSoFar");

        struct Check
        {
            internal int Kind;
            internal PendingHazards Pending;
            internal bool Cooling, Once;
            internal float Elapsed, Chance, Interval, Cooldown;
        }

        Check[] checks;
        float nextSlime;
        int spawned, nextId;

        internal static void Write(BinaryWriter w, List<ActiveHazard> warnings)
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
                PendingHazards.Write(w, e, warnings, MissionControl.Seconds);
            }
            var manager = EnemyManager.Instance;
            w.Write(manager == null ? 0f : (float)slimeClock.GetValue(manager));
            w.Write(manager == null ? 0 : (int)slimeCount.GetValue(manager));
            w.Write(manager == null ? 1 : (int)nextEnemy.GetValue(manager));
        }

        internal static EventSchedule Read(BinaryReader r)
        {
            var checks = new Check[r.Size(256)];
            for (int i = 0; i < checks.Length; i++)
            {
                int kind = r.Range(0, Types.Length - 1);
                checks[i] = new Check {
                    Kind = kind, Cooling = r.ReadBoolean(), Once = r.ReadBoolean(),
                    Elapsed = r.Real(0, 10000000), Chance = r.Real(), Interval = r.Real(0, 10000000),
                    Cooldown = r.Real(0, 10000000), Pending = PendingHazards.Read(r, Types[kind])
                };
            }
            return new EventSchedule { checks = checks, nextSlime = r.Real(), spawned = r.Range(0),
                nextId = r.Range(1, 1000001) };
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
                    check.Pending?.Apply(e);
                    break;
                }
            }
            if (EnemyManager.Instance == null) return;
            slimeClock.SetValue(EnemyManager.Instance, nextSlime);
            slimeCount.SetValue(EnemyManager.Instance, spawned);
            // Never reuse an identity held by a delayed hit or a ship passenger,
            // even when the corresponding enemy was already removed at handoff.
            int next = nextId;
            foreach (var enemy in EnemyManager.Instance.Enemies)
                if (enemy != null && enemy.Id >= next) next = enemy.Id + 1;
            nextEnemy.SetValue(EnemyManager.Instance, next);
        }
    }
}
