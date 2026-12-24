using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // API content IDs have two validated parts of up to 160 ASCII bytes each.
    internal static class ApiContent
    {
        internal static void WriteId(this BinaryWriter w, string id)
        {
            int colon = id.IndexOf(':');
            w.Text(id.Substring(0, colon));
            w.Text(id.Substring(colon + 1));
        }

        internal static string ReadId(this BinaryReader r)
        {
            string id = r.Text() + ":" + r.Text();
            if (!ContentId.IsValid(id)) throw new InvalidDataException("Invalid content ID.");
            return id;
        }
    }

    // Combat.Fire launches a native projectile, then assigns the API its
    // guidance, collision and damage rules. Restore that association directly
    // without paying the cooldown or firing the launch event again.
    internal sealed class ApiWeapons
    {
        static readonly FieldInfo shots = AccessTools.Field(typeof(Combat), "shots"),
            ready = AccessTools.Field(typeof(Combat), "ready"), clock = AccessTools.Field(typeof(Combat), "clock");
        static readonly ConstructorInfo create = AccessTools.Constructor(typeof(Shot), new[] {
            typeof(string), typeof(WeaponSpec), typeof(ICombatTarget), typeof(ICombatTarget), typeof(Projectile)
        });
        static Dictionary<Projectile, Shot> Shots => (Dictionary<Projectile, Shot>)shots.GetValue(null);
        static Dictionary<ICombatTarget, Dictionary<string, float>> Ready =>
            (Dictionary<ICombatTarget, Dictionary<string, float>>)ready.GetValue(null);

        internal sealed class Payload
        {
            string id;
            float distance;
            bool guided, cancelled;
            Vector2 velocity;

            internal static void Write(BinaryWriter w, Projectile projectile)
            {
                if (!Shots.TryGetValue(projectile, out var shot)) { w.Write(false); return; }
                w.Write(true);
                w.WriteId(shot.WeaponId);
                w.Write(shot.Distance);
                w.Write(shot.Guided);
                w.Write(shot.IsCancelled);
                w.Write(shot.Velocity.x);
                w.Write(shot.Velocity.y);
            }

            internal static Payload Read(BinaryReader r) => !r.ReadBoolean() ? null : new Payload {
                id = r.ReadId(), distance = r.Real(0, float.MaxValue), guided = r.ReadBoolean(), cancelled = r.ReadBoolean(),
                velocity = new Vector2(r.Real(-float.MaxValue, float.MaxValue), r.Real(-float.MaxValue, float.MaxValue))
            };

            internal void Resume(CombatSync.Flight flight, ICombatTarget source, ICombatTarget target, Projectile projectile)
            {
                var spec = Combat.Weapons.Get(id);
                if (spec == null || spec.Model != flight.Model || spec.Type != flight.Type || spec.Damage != flight.Damage ||
                    spec.Accuracy != flight.Accuracy || spec.Speed != flight.Speed || flight.Applied ||
                    spec.DamageId != null && Combat.Types.Get(spec.DamageId) == null)
                    throw new InvalidDataException("Missing or incompatible weapon definition.");
                var shot = (Shot)create.Invoke(new object[] { id, spec, source, target, projectile });
                Authority.Set(shot, "Position", (Vector2)flight.Position);
                Authority.Set(shot, "Distance", distance);
                shot.Guided = guided;
                shot.Velocity = velocity;
                if (cancelled) shot.Cancel("Cancelled before host transfer.");
                Shots[projectile] = shot;
            }
        }

        struct Cooldown
        {
            internal string Name;
            internal int Source;
            internal float Remaining;
        }

        Cooldown[] active;

        internal static void Write(BinaryWriter w)
        {
            var times = Ready;
            if (times.Count == 0) { w.Size(0, 1024); return; }
            float now = (float)clock.GetValue(null);
            var entries = new List<Cooldown>();
            foreach (var source in times)
            {
                if (source.Key is UnityEngine.Object actor && actor == null) continue;
                foreach (var pair in source.Value)
                {
                    if (pair.Value <= now) continue;
                    int id = CombatSync.Id(source.Key);
                    if (id != 0) entries.Add(new Cooldown { Source = id, Name = pair.Key, Remaining = pair.Value - now });
                }
            }
            w.Size(entries.Count, 1024);
            foreach (var entry in entries)
            {
                w.Write(entry.Source);
                w.WriteId(entry.Name);
                w.Write(entry.Remaining);
            }
        }

        internal static ApiWeapons Read(BinaryReader r)
        {
            var frame = new ApiWeapons { active = new Cooldown[r.Size(1024)] };
            for (int i = 0; i < frame.active.Length; i++)
                frame.active[i] = new Cooldown { Source = r.Range(-100000), Name = r.ReadId(), Remaining = r.Real(0, float.MaxValue) };
            return frame;
        }

        internal void Apply(EnemySync enemies)
        {
            var times = Ready;
            if (active.Length == 0 && times.Count == 0) return;
            times.Clear();
            // Only relative times cross the wire. Rebase to the local API clock.
            float now = (float)clock.GetValue(null);
            foreach (var entry in active)
            {
                var source = CombatSync.Find(enemies, entry.Source);
                if (source == null || Combat.Weapons.Get(entry.Name) == null) continue;
                if (!times.TryGetValue(source, out var weapons)) times.Add(source, weapons = new Dictionary<string, float>());
                weapons[entry.Name] = now + entry.Remaining;
            }
        }
    }
}
