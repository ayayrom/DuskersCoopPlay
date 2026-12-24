using System;
using System.Collections.Generic;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed partial class CombatSync
    {
        // Enemy IDs are positive. Fleet and salvage numbers, corridor slots and
        // fixed installations and deployed devices occupy disjoint negative ranges.
        const int Doors = 1025, Fixed = Doors + 512, Drops = Fixed + 4096;
        readonly List<WorldEvent> pending = new List<WorldEvent>();
        static readonly System.Reflection.FieldInfo blink = AccessTools.Field(typeof(Drone), "blinkManager");
        static readonly System.Reflection.FieldInfo normal = AccessTools.Field(typeof(Drone), "startColor");
        public int Hits { get; private set; }
        public int Shots { get; private set; }

        internal static int Id(object actor)
        {
            if (actor is BaseEnemy enemy) return enemy.Id;
            if (actor is Drone drone) return -drone.DroneNumber;
            if (actor is Door door)
            {
                int index = Array.IndexOf(DungeonManager.Instance.corridors, door.corridor);
                if (index >= 0) return -Doors - index;
            }
            if (actor is DropableItem drop && drop != null)
                return -Drops - GameSync.Active.Drops.Identify(drop);
            if (actor is RoomItem device && device != null)
            {
                int index = DeviceFrame.Index(device);
                if (index >= 0) return -Fixed - index;
            }
            return 0;
        }

        internal static ICombatTarget Find(EnemySync enemies, int id)
        {
            if (id > 0) return enemies.Find(id);
            if (id == 0) return null;
            if (-id < Doors)
            {
                var drones = DroneManager.Instance;
                return drones.dronesList.Find(d => d != null && d.DroneNumber == -id) ??
                    drones.LootableDronesList.Find(d => d != null && d.DroneNumber == -id);
            }
            if (-id < Fixed)
            {
                var list = DungeonManager.Instance.corridors;
                return -id - Doors < list.Length ? list[-id - Doors]?.door : null;
            }
            if (-id >= Drops) return GameSync.Active.Drops.Find(-id - Drops) as ICombatTarget;
            return DeviceFrame.At(-id - Fixed) as ICombatTarget;
        }

        public static void Install(ModContext mod)
        {
            mod.Patch(typeof(Shoot));
            mod.Patch(typeof(FlightUpdate));
            Presentation.Install(mod);
            Combat.AfterDamage.Subscribe(mod, hit =>
            {
                var game = NativePiloting.Game;
                if (game?.Hosting != true || game.Stage != Stage.Mission || GameSync.Rebuilding ||
                    hit.IsCancelled || hit.HealthBefore <= hit.HealthAfter)
                    return;
                int target = Id(hit.Target);
                if (target != 0) game.Broadcast(new WorldEvent(EventKind.Damage) {
                    Source = Id(hit.Attacker), Target = target, Amount = Mathf.Min(10000000, hit.HealthBefore - hit.HealthAfter),
                    Variant = (int)hit.Type
                });
            });
        }

        [HarmonyPatch(typeof(ProjectileManager), "LaunchProjectile", new[] { typeof(ProjectileTypeEnum),
            typeof(ICombatTarget), typeof(ICombatTarget), typeof(float), typeof(DamageType), typeof(float), typeof(int), typeof(bool) })]
        static class Shoot
        {
            static void Prefix(ProjectileTypeEnum __0, ICombatTarget __1, ICombatTarget __2, float __5)
            {
                var game = NativePiloting.Game;
                if (game?.Hosting != true || game.Stage != Stage.Mission || GameSync.Rebuilding) return;
                int source = Id(__1), target = Id(__2);
                if (source != 0 && target != 0) game.Broadcast(new WorldEvent(EventKind.Projectile) {
                    Source = source, Target = target, Variant = (int)__0, Amount = Mathf.Clamp(__5, 0.01f, 100)
                });
            }

            static void Postfix(Projectile __result, ProjectileTypeEnum __0, ICombatTarget __1, ICombatTarget __2,
                float __3, DamageType __4, float __5, int __6, bool __7)
            {
                var game = NativePiloting.Game;
                if (game?.Hosting != true || game.Stage != Stage.Mission || GameSync.Rebuilding || __result == null) return;
                GameSync.Active.Effects.Track(__result, __0, __1, __2, __3, __4, __5, __6, __7);
            }
        }

        public void Clear()
        {
            pending.Clear();
            ClearFlights();
            Hits = Shots = 0;
        }

        public void Enqueue(WorldEvent item) => pending.Add(item);

        // Notices carry one-shot cues. The world snapshot owns the projectile
        // lifetime, including a shot launched before a reconnect.
        public void Render(EnemySync enemies, Flight[] shots)
        {
            FollowFlights(shots, enemies);
            foreach (var effect in pending)
            {
                if (effect.Kind == EventKind.Effect)
                {
                    Presentation.Play(effect);
                    continue;
                }
                var target = Find(enemies, effect.Target);
                if (target == null) continue;
                if (effect.Kind == EventKind.Projectile)
                {
                    var source = Find(enemies, effect.Source);
                    if (source == null || !Enum.IsDefined(typeof(ProjectileTypeEnum), effect.Variant)) continue;
                    if (source is PatrolBotEnemy patrol && GlobalSettings.cameraMode == CameraMode.Drone &&
                        patrol.TurretFireAudio != null) patrol.TurretFireAudio.Play();
                    Shots++;
                    continue;
                }
                Hits++;
                if (!(target is Drone d) || d.DroneNumber < 1 || d.DroneNumber > PilotTable.Drones) continue;
                if (d == DroneManager.Instance.CurrentDrone && GlobalSettings.cameraMode == CameraMode.Drone &&
                    DroneManager.Instance.isGeneralGlitchEffectsInUse)
                    HUDCameraController.Instance.FireGlitchOnDamage(d.DroneNumber);
                if (!d.IsDead)
                    ((ColorBlinkManager)blink.GetValue(d)).Start((Color)normal.GetValue(d), d.HitColor, 0.2f, 2);
                if (effect.Variant == (int)DamageType.Radiation && DroneManager.Instance.isGeneralGlitchEffectsInUse)
                    HUDCameraController.Instance.FireCompression(d.DroneNumber);
            }
            pending.Clear();
        }
    }
}
