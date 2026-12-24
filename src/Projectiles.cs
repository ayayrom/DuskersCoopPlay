using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed partial class CombatSync
    {
        internal struct Flight
        {
            internal int Id, Source, Target, Accuracy;
            internal bool Applied;
            internal ProjectileTypeEnum Model;
            internal DamageType Type;
            internal float Damage, Speed;
            internal Vector3 Position;
            internal ApiWeapons.Payload Weapon;
        }

        static readonly FieldInfo instant = AccessTools.Field(typeof(Projectile), "_instantDamage");
        static readonly FieldInfo status = AccessTools.Field(typeof(Projectile), "_state");
        readonly Dictionary<Projectile, Flight> launched = new Dictionary<Projectile, Flight>();
        readonly Dictionary<int, Projectile> visuals = new Dictionary<int, Projectile>();
        readonly List<Projectile> expired = new List<Projectile>();
        readonly List<int> finished = new List<int>();
        readonly HashSet<int> visible = new HashSet<int>();
        int sequence;

        // Native projectiles roll accuracy and call TakeDamage even with a zero
        // payload. Replicas only display the last observed position.
        [HarmonyPatch(typeof(Projectile), "Update")]
        static class FlightUpdate
        {
            [HarmonyPriority(Priority.First)]
            static bool Prefix() => !Authority.Replica;
        }

        void Track(Projectile shot, ProjectileTypeEnum model, ICombatTarget source, ICombatTarget destination,
            float damage, DamageType type, float speed, int accuracy, bool applied)
        {
            int from = Id(source), to = Id(destination);
            if (from == 0 || to == 0) { launched.Remove(shot); return; }
            // The pool reuses a Unity instance and its native id. Assign an id
            // per launch so two successive shots never share a guest visual.
            launched[shot] = new Flight {
                Id = ++sequence, Source = from, Target = to, Model = model, Type = type,
                Damage = damage, Speed = speed, Accuracy = accuracy, Applied = applied
            };
        }

        static bool InFlight(Projectile projectile) => projectile != null && projectile.gameObject.activeSelf &&
            projectile.State == ProjectileStateEnum.InFlight;

        void ClearFlights()
        {
            launched.Clear();
            visuals.Clear();
            expired.Clear();
            finished.Clear();
            visible.Clear();
            sequence = 0;
        }

        internal void WriteFlights(BinaryWriter w)
        {
            expired.Clear();
            foreach (var pair in launched) if (!InFlight(pair.Key)) expired.Add(pair.Key);
            foreach (var projectile in expired) launched.Remove(projectile);
            w.Size(launched.Count, 2048);
            foreach (var pair in launched)
            {
                var shot = pair.Value;
                w.Write(shot.Id);
                w.Write(shot.Source);
                w.Write(shot.Target);
                w.Write((int)shot.Model);
                w.Write((int)shot.Type);
                w.Write(shot.Damage);
                w.Write(shot.Speed);
                w.Write(shot.Accuracy);
                w.Write(shot.Applied);
                var point = pair.Key.transform.position;
                w.Write(point.x);
                w.Write(point.y);
                w.Write(point.z);
                ApiWeapons.Payload.Write(w, pair.Key);
            }
        }

        internal static Flight[] ReadFlights(BinaryReader r)
        {
            var shots = new Flight[r.Size(2048)];
            for (int i = 0; i < shots.Length; i++)
            {
                var shot = shots[i] = new Flight {
                    Id = r.Range(1), Source = r.Range(-100000), Target = r.Range(-100000),
                    Model = r.Kind<ProjectileTypeEnum>(), Type = r.Kind<DamageType>(),
                    Damage = r.Real(0, 10000000), Speed = r.Real(0, 10000),
                    Accuracy = r.Range(0, 100), Applied = r.ReadBoolean(),
                    Position = new Vector3(r.Real(), r.Real(), r.Real()), Weapon = ApiWeapons.Payload.Read(r)
                };
                if (shot.Source == 0 || shot.Target == 0 || shot.Model == ProjectileTypeEnum.None)
                    throw new InvalidDataException("Invalid projectile.");
            }
            return shots;
        }

        void FollowFlights(Flight[] shots, EnemySync enemies)
        {
            visible.Clear();
            foreach (var shot in shots)
            {
                if (!visible.Add(shot.Id)) throw new InvalidDataException("Duplicate projectile.");
                var target = Find(enemies, shot.Target);
                if (target == null) continue;
                if (!visuals.TryGetValue(shot.Id, out var projectile) || !InFlight(projectile))
                {
                    var source = Find(enemies, shot.Source);
                    if (source == null) continue;
                    visuals[shot.Id] = projectile = ProjectileManager.Instance().LaunchProjectile(shot.Model,
                        source, target, 0, shot.Type, shot.Speed, 100, false);
                }
                projectile.transform.position = shot.Position;
                if (target.Position != shot.Position) projectile.transform.LookAt(target.Position);
            }
            finished.Clear();
            foreach (var pair in visuals)
            {
                if (visible.Contains(pair.Key)) continue;
                if (InFlight(pair.Value))
                {
                    status.SetValue(pair.Value, ProjectileStateEnum.Discard);
                    pair.Value.gameObject.SetActive(false);
                }
                finished.Add(pair.Key);
            }
            foreach (int id in finished) visuals.Remove(id);
        }

        internal void ResumeFlights(Flight[] shots, EnemySync enemies)
        {
            foreach (var shot in shots)
            {
                var source = Find(enemies, shot.Source);
                var target = Find(enemies, shot.Target);
                if (source == null || target == null) continue;
                // Starting an instant-damage projectile would deliver a second
                // hit. Mark it already applied only after the native launch.
                var projectile = ProjectileManager.Instance().LaunchProjectile(shot.Model, source, target,
                    shot.Damage, shot.Type, shot.Speed, shot.Accuracy, false);
                projectile.transform.position = shot.Position;
                if (shot.Applied) instant.SetValue(projectile, true);
                shot.Weapon?.Resume(shot, source, target, projectile);
                Track(projectile, shot.Model, source, target, shot.Damage, shot.Type, shot.Speed, shot.Accuracy, shot.Applied);
            }
        }
    }
}
