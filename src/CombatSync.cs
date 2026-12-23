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
        // fixed defense emplacements occupy disjoint negative ranges.
        const int Doors = 1025, Guns = Doors + 512;
        readonly List<WorldEvent> pending = new List<WorldEvent>();
        readonly float[] nextWarning = new float[PilotTable.Drones + 1];
        static readonly System.Reflection.FieldInfo blink = AccessTools.Field(typeof(Drone), "blinkManager");
        static readonly System.Reflection.FieldInfo normal = AccessTools.Field(typeof(Drone), "startColor");
        public int Hits { get; private set; }
        public int Shots { get; private set; }

        static int Id(object actor)
        {
            if (actor is BaseEnemy enemy) return enemy.Id;
            if (actor is Drone drone) return -drone.DroneNumber;
            if (actor is Door door)
            {
                int index = Array.IndexOf(DungeonManager.Instance.corridors, door.corridor);
                if (index >= 0) return -Doors - index;
            }
            if (actor is DungeonDefense gun)
            {
                int index = Array.FindIndex(Devices.Defenses, d => d.Native == gun);
                if (index >= 0) return -Guns - index;
            }
            return 0;
        }

        static ICombatTarget Find(EnemySync enemies, int id)
        {
            if (id > 0) return enemies.Find(id);
            if (id == 0) return null;
            if (-id < Doors)
            {
                var drones = DroneManager.Instance;
                return drones.dronesList.Find(d => d != null && d.DroneNumber == -id) ??
                    drones.LootableDronesList.Find(d => d != null && d.DroneNumber == -id);
            }
            if (-id < Guns)
            {
                var list = DungeonManager.Instance.corridors;
                return -id - Doors < list.Length ? list[-id - Doors]?.door : null;
            }
            var guns = Devices.Defenses;
            return -id - Guns < guns.Length ? guns[-id - Guns].Native as ICombatTarget : null;
        }

        public static void Install(ModContext mod)
        {
            mod.Patch(typeof(Shoot));
            Combat.AfterDamage.Subscribe(mod, hit =>
            {
                var game = NativePiloting.Game;
                if (game?.Hosting != true || game.Stage != Stage.Mission || hit.IsCancelled || hit.HealthBefore <= hit.HealthAfter)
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
                if (game?.Hosting != true || game.Stage != Stage.Mission) return;
                int source = Id(__1), target = Id(__2);
                if (source != 0 && target != 0) game.Broadcast(new WorldEvent(EventKind.Projectile) {
                    Source = source, Target = target, Variant = (int)__0, Amount = Mathf.Clamp(__5, 0.01f, 100)
                });
            }
        }

        public void Clear()
        {
            pending.Clear();
            Array.Clear(nextWarning, 0, nextWarning.Length);
            Hits = Shots = 0;
        }

        public void Enqueue(WorldEvent item) => pending.Add(item);

        // Effects are delivered once in tick order. The snapshot already contains
        // the actual hit points and casualties. The projectiles carry zero damage.
        public void Render(EnemySync enemies)
        {
            foreach (var effect in pending)
            {
                var target = Find(enemies, effect.Target);
                if (target == null) continue;
                if (effect.Kind == EventKind.Projectile)
                {
                    var source = Find(enemies, effect.Source);
                    if (source == null || !Enum.IsDefined(typeof(ProjectileTypeEnum), effect.Variant)) continue;
                    ProjectileManager.Instance().LaunchProjectile((ProjectileTypeEnum)effect.Variant, source,
                        target, 0, DamageType.Physical, effect.Amount, 100, false);
                    if (source is PatrolBotEnemy patrol && GlobalSettings.cameraMode == CameraMode.Drone &&
                        patrol.TurretFireAudio != null) patrol.TurretFireAudio.Play();
                    Shots++;
                    continue;
                }
                Hits++;
                if (!(target is Drone d) || d.DroneNumber < 1 || d.DroneNumber > PilotTable.Drones) continue;
                if (!d.IsDead)
                    ((ColorBlinkManager)blink.GetValue(d)).Start((Color)normal.GetValue(d), d.HitColor, 0.2f, 2);
                if (effect.Variant == (int)DamageType.Radiation && DroneManager.Instance.isGeneralGlitchEffectsInUse)
                    HUDCameraController.Instance.FireCompression(d.DroneNumber);
                if (MissionControl.Seconds < nextWarning[d.DroneNumber] && !d.IsDead) continue;
                nextWarning[d.DroneNumber] = MissionControl.Seconds + 10;
                var result = !d.IsDead ? " taking damage" : d.CanBeFullyRepaired ? " was Disabled" : " was Destroyed";
                SystemMessageManager.ShowSystemMessage("Drone " + d.DroneNumber + result, ConsoleMessageType.Error);
            }
            pending.Clear();
        }
    }
}
