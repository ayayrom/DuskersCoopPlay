using System.Collections.Generic;
using System.IO;
using HarmonyLib;

namespace CoopPlay
{
    internal struct EnemyMemory
    {
        // A current target alone does not preserve the next targeting decision.
        // Remember relative damage and which deployed lures the bot has visited.
        static readonly AccessTools.FieldRef<BaseEnemy, Dictionary<ICombatTarget, float>> threat =
            AccessTools.FieldRefAccess<BaseEnemy, Dictionary<ICombatTarget, float>>("_attackerThreat");
        static readonly AccessTools.FieldRef<PatrolBotEnemy, List<ICombatTarget>> ignored =
            AccessTools.FieldRefAccess<PatrolBotEnemy, List<ICombatTarget>>("_luresToIgnore");
        static readonly AccessTools.FieldRef<PatrolBotEnemy, float> forget =
            AccessTools.FieldRefAccess<PatrolBotEnemy, float>("_lureMemoryResetTimer");
        static readonly AccessTools.FieldRef<DronesBestFriend, Dictionary<ICombatTarget, float>> avoided =
            AccessTools.FieldRefAccess<DronesBestFriend, Dictionary<ICombatTarget, float>>("_ignoreTargetMemory");
        static readonly AccessTools.FieldRef<DronesBestFriend, float> wagTimer =
            AccessTools.FieldRefAccess<DronesBestFriend, float>("_wagTimer");

        struct Entry
        {
            internal int Id;
            internal float Value;
        }

        Entry[] attackers, distractions;
        int[] lures;
        float forgetAfter, remaining;
        bool wag;
        int steps;

        static int LiveTarget(ICombatTarget target)
        {
            if (target is UnityEngine.Object obj && obj == null) return 0;
            if (target is DropableItem item && (item.Destroyed || item.Deactivated || item.IsInSpace)) return 0;
            return CombatSync.Id(target);
        }

        static void WriteEntries(BinaryWriter w, Dictionary<ICombatTarget, float> scores)
        {
            w.Size(scores.Count, 1024);
            foreach (var pair in scores)
            {
                w.Write(LiveTarget(pair.Key));
                w.Write(pair.Value);
            }
        }

        internal static void Write(BinaryWriter w, BaseEnemy enemy)
        {
            WriteEntries(w, threat(enemy));
            if (enemy is DronesBestFriend friend)
            {
                WriteEntries(w, avoided(friend));
                w.Write(friend.IsWagging);
                w.Write(UnityEngine.Mathf.Max(0, wagTimer(friend)));
                w.Write(Presentation.WalkSound(friend));
            }
            if (!(enemy is PatrolBotEnemy bot)) return;
            var seen = ignored(bot);
            w.Size(seen.Count, 1024);
            if (seen.Count == 0) return;
            w.Write(forget(bot));
            foreach (var lure in seen) w.Write(LiveTarget(lure));
        }

        static Entry[] ReadEntries(BinaryReader r)
        {
            int count = r.Size(1024);
            if (count == 0) return null;
            var entries = new Entry[count];
            for (int i = 0; i < count; i++)
                entries[i] = new Entry { Id = r.Range(-100000, 1000000), Value = r.Real(0, 10000000) };
            return entries;
        }

        internal void Read(BinaryReader r, DuskersAPI.EnemyKind kind)
        {
            attackers = ReadEntries(r);
            if (kind == DuskersAPI.EnemyKind.Companion)
            {
                distractions = ReadEntries(r);
                wag = r.ReadBoolean();
                remaining = r.Real(0, 10000000);
                steps = r.Range(-1, 255);
            }
            if (kind != DuskersAPI.EnemyKind.PatrolBot) return;
            int count = r.Size(1024);
            if (count == 0) return;
            forgetAfter = r.Real(0, 60);
            lures = new int[count];
            for (int i = 0; i < count; i++) lures[i] = r.Range(-100000, 0);
        }

        static void ApplyEntries(EnemySync enemies, Dictionary<ICombatTarget, float> scores, Entry[] entries)
        {
            scores.Clear();
            if (entries == null) return;
            foreach (var entry in entries)
            {
                var actor = CombatSync.Find(enemies, entry.Id);
                if (actor != null) scores[actor] = entry.Value;
            }
        }

        internal void Apply(EnemySync enemies, BaseEnemy enemy)
        {
            ApplyEntries(enemies, threat(enemy), attackers);
            if (enemy is DronesBestFriend friend)
            {
                ApplyEntries(enemies, avoided(friend), distractions);
                if (wag && !friend.IsWagging) friend.StartWagging();
                if (!wag && friend.IsWagging) friend.StopWagging();
                wagTimer(friend) = remaining;
                Presentation.ApplyWalk(friend, steps);
            }
            if (!(enemy is PatrolBotEnemy bot)) return;
            var seen = ignored(bot);
            seen.Clear();
            forget(bot) = forgetAfter;
            if (lures == null) return;
            foreach (int id in lures)
                if (CombatSync.Find(enemies, id) is LureItem lure) seen.Add(lure);
        }
    }
}
