using System;
using System.Collections.Generic;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed class CombatSync
    {
        // Enemy IDs are positive. Fleet and salvage numbers, corridor slots and
        // fixed installations and deployed devices occupy disjoint negative ranges.
        const int Doors = 1025, Fixed = Doors + 512, Drops = Fixed + 4096;
        readonly List<WorldEvent> pending = new List<WorldEvent>();
        public int Hits { get; private set; }
        public int Shots { get; private set; }

        internal static int Id(object actor)
        {
            if (actor is BaseEnemy enemy) return MissionEntities.Identify(enemy)?.Number ?? 0;
            if (actor is Drone drone) return -drone.DroneNumber;
            if (actor is Door door)
            {
                int index = (MissionEntities.Identify(door)?.Number ?? 0) - 1;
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
                return MissionEntities.Resolve(new EntityKey(EntityKind.Door, -id - Doors + 1)) as Door;
            }
            if (-id >= Drops) return GameSync.Active.Drops.Find(-id - Drops) as ICombatTarget;
            return DeviceFrame.At(-id - Fixed) as ICombatTarget;
        }

        public static void Install(ModContext mod)
        {
            Combat.ProjectileLaunched.Subscribe(mod, shot =>
            {
                var game = NativePiloting.Game;
                if (game?.Hosting != true || game.Stage != Stage.Mission || GameSync.Rebuilding) return;
                int source = Id(shot.Source), target = Id(shot.Target);
                if (source != 0 && target != 0) game.Broadcast(new WorldEvent(EventKind.Projectile) {
                    Source = source, Target = target, Variant = (int)shot.Type, Amount = Mathf.Clamp(shot.Speed, 0.01f, 100)
                });
            });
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

        public void Clear()
        {
            pending.Clear();
            Hits = Shots = 0;
        }

        public void Enqueue(WorldEvent item) => pending.Add(item);

        // Notices carry one-shot cues. The world snapshot owns the projectile
        // lifetime, including a shot launched before a reconnect.
        public void Render(EnemySync enemies)
        {
            foreach (var effect in pending)
            {
                if (effect.Kind == EventKind.Effect)
                {
                    Presentation.Play(effect, enemies);
                    continue;
                }
                var target = Find(enemies, effect.Target);
                if (target == null) continue;
                if (effect.Kind == EventKind.Projectile)
                {
                    var source = Find(enemies, effect.Source);
                    if (source == null || !Enum.IsDefined(typeof(ProjectileTypeEnum), effect.Variant)) continue;
                    if (source is PatrolBotEnemy patrol && GlobalSettings.cameraMode == CameraMode.Drone &&
                        patrol.TurretFireAudio != null && !patrol.TurretFireAudio.isPlaying)
                    {
                        patrol.TurretFireAudio.volume = GameAudio.RemoteVolume;
                        patrol.TurretFireAudio.Play();
                    }
                    Shots++;
                    continue;
                }
                Hits++;
                if (target is DropableItem item) DropFlash.Hit(item);
                // These actors animate their own flashes in Update. Trigger
                // the visual without running TakeDamage or notifying the AI.
                if (target is SwarmEnemy swarm && !swarm.IsDead) EnemyFrame.Hit(swarm);
                if (!(target is Drone d) || d.DroneNumber < 1 || d.DroneNumber > PilotTable.Drones) continue;
                if (!d.IsDead)
                {
                    DroneFrame.Hit(d);
                    // Small hits add static. Only the host rolls a full glitch.
                    if (DroneManager.Instance.isGeneralGlitchEffectsInUse)
                        HUDCameraController.Instance.FireStaticOnDamage(d.DroneNumber, effect.Amount * 0.01f);
                }
                if (effect.Variant == (int)DamageType.Radiation && DroneManager.Instance.isGeneralGlitchEffectsInUse)
                    HUDCameraController.Instance.FireCompression(d.DroneNumber);
            }
            pending.Clear();
        }
    }
}
