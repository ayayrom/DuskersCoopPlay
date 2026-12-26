using System;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    GameSync Sync => (GameSync)AccessTools.Field(typeof(CoopPlay.Plugin), "sync").GetValue(plugin);
    static EnemyHandle guard;
    static bool witnessed;
    EnemyHandle patrol, slime, swarm;
    int shots, hits, enemyId;
    int shells;
    bool heardGun, heardCharge, heardRam;
    int damageSounds;
    GameAudio.SoundEnum damageSound;
    float initialHealth;
    Vector3 startPoint;
    DoorHandle passage;

    // A generated enemy of the same kind can hide the fixture's target.
    // Removing a swarm leader also invalidates its followers in this snapshot.
    static void ClearGeneratedEnemies()
    {
        foreach (var enemy in Enemies.All)
            if (enemy.IsCurrent) Ok(enemy.Remove());
    }

    [HarmonyPatch(typeof(Session), "Ready")]
    static class InitialEncounter
    {
        static void Prefix(Session __instance)
        {
            if (__instance.Stage != Stage.Mission || GlobalSettings.MissionStarted || witnessed) return;
            var room = Array.Find(World.Rooms, r => !r.IsBoardingVessel && Array.Exists(r.Doors, d => !d.IsAirlock));
            if (__instance.Hosting && guard == null)
            {
                // A generated brute in a different room could mask the test
                // brute and cause every ready poll to spawn another enemy.
                ClearGeneratedEnemies();
                Ok(Enemies.Spawn(EnemyKind.Brute, room, out guard));
                Ok(room.SetSensorOutage(true, true));
                room.Native.RadiationPossible = room.Native.RadiationLikely = true;
            }
            var enemy = Array.Find(Enemies.All, e => e.Kind == EnemyKind.Brute);
            witnessed = enemy != null && enemy.Room?.Native == room.Native && room.Native.scannerBroken &&
                room.Native.motionBroken && room.Native.RadiationLikely;
        }
    }

    void CombatTest()
    {
        Check(Session != null, "Combat disconnected");
        var drone = World.FindDrone(1);
        var enemies = Enemies.All;
        var brute = Array.Find(enemies, e => e.Kind == EnemyKind.Brute);
        var bot = Array.Find(enemies, e => e.Kind == EnemyKind.PatrolBot);
        var blob = Array.Find(enemies, e => e.Kind == EnemyKind.Slime);
        var cloud = Array.FindAll(enemies, e => e.Kind == EnemyKind.Swarm);
        var turret = drone.Upgrade(DroneUpgradeType.BruteTurret) as BruteTurretUpgrade;
        if (step >= 15) heardGun |= drone.Native.turretSound.isPlaying;
        var attacker = Array.Find(enemies, e => e.Kind == EnemyKind.Brute && !e.IsDead)?.Native as BruteEnemy;
        if (attacker != null)
        {
            heardCharge |= attacker.bruteScreamSound.isPlaying;
            heardRam |= attacker.bruteHitSound.isPlaying;
        }
        switch (step)
        {
            case 7:
                Check(witnessed && brute != null, "Enemy and hazard absent before ready");
                if ((Host || !Seen("initial-combat", index)) && (Session.Synchronizing || MissionControl.IsPaused)) return;
                if (!Together("initial-combat", enemies.Length.ToString())) return;
                if (Host) Ok(MissionControl.Pause());
                Next();
                break;
            case 8:
                if (!MissionControl.IsPaused) return;
                initialHealth = drone.Health;
                PresentationEvents.Playing.Subscribe(probeMod, sound =>
                {
                    if (sound.IsCancelled || sound.Sound < GameAudio.SoundEnum.Remote_MicGlitchA ||
                        sound.Sound > GameAudio.SoundEnum.Remote_MicStaticE) return;
                    damageSound = sound.Sound;
                    damageSounds++;
                });
                Session.Notification += value =>
                {
                    if (value.Kind == EventKind.Projectile && value.Target == -1) shots++;
                    if (value.Kind == EventKind.Damage && value.Target == -1) hits++;
                };
                if (!Host)
                {
                    Check(!Enemies.Spawn(EnemyKind.Slime, brute.Room, out _).Succeeded, "Guest spawned an enemy");
                    drone.Native.TakeDamage(9, DamageType.Physical, brute.Native);
                    Check(drone.Health == initialHealth, "Guest applied damage");
                }
                Next();
                break;
            case 9:
                if (!Together("baseline", initialHealth.ToString())) return;
                if (Host)
                {
                    var den = Array.Find(World.Rooms, r => !r.IsBoardingVessel && r.Native != brute.Room.Native);
                    Ok(Enemies.Spawn(EnemyKind.PatrolBot, den, out patrol));
                    Ok(Enemies.Spawn(EnemyKind.Swarm, den, out swarm, 3));
                    Ok(Enemies.Spawn(EnemyKind.Slime, den, out slime));
                    Fit(2, DroneUpgradeType.Lure);
                    var carrier = World.FindDrone(2);
                    carrier.Native.Drop(DropItemType.Lure, (IDropperUpgrade)carrier.Upgrade(DroneUpgradeType.Lure),
                        den.Center, den.Native);
                }
                Next();
                break;
            case 10:
                if (bot == null || blob == null || cloud.Length != 3 || bot.Brain == null || blob.Brain == null ||
                    !Array.TrueForAll(cloud, e => e.Native.MainVisibleObject != null)) return;
                Check(Array.FindAll(cloud, e => e.IsAlpha).Length == 1, "Swarm formation");
                if (!Together("spawned", enemies.Length + "/" + bot.Room.Label + "/" + blob.Room.Label)) return;
                if (Host)
                {
                    var bait = AccessTools.Method(typeof(PatrolBotEnemy), "GetLocalLureToAttack").Invoke(patrol.Native, null);
                    Check(bait is LureItem, "Bot did not inspect the lure");
                    EnemyFrame.Brain(((SwarmEnemy)cloud[0].Native).swarmManager).SetCombatTarget(drone.Native);
                    patrol.Brain.SetCombatTarget(drone.Native);
                    patrol.Brain.ChargeCooldownTimer = 2.5f;
                    patrol.Native.AttackTarget(drone.Native, 7, true);
                    Ok(slime.Hibernate());
                    guard.Native.TakeDamage(11, DamageType.Impact, drone.Native);
                }
                initialTick = Session.TickNumber;
                Next();
                break;
            case 11:
                if (Session.TickNumber - initialTick < 15 || !blob.IsHibernating || shots == 0 || hits == 0) return;
                Check(shots == 1 && hits == 1 && drone.Health == initialHealth - 7, "Duplicate or missing hit " +
                    shots + "/" + hits + " health " + drone.Health);
                if (!Host) Check(Sync.Effects.Shots == 1 && Sync.Effects.Hits >= 2, "Guest effects");
                Check(ReferenceEquals(bot.Target, drone.Native) && bot.Brain.ChargeCooldownTimer == 2.5f, "Lost patrol target or cooldown");
                var lure = Array.Find(Deployables.All, d => d.Kind == DropItemType.Lure)?.Native as LureItem;
                Check(lure != null && ((PatrolBotEnemy)bot.Native).RemembersLure(lure), "Patrol forgot a visited lure");
                var scores = (System.Collections.Generic.Dictionary<ICombatTarget, float>)
                    AccessTools.Field(typeof(BaseEnemy), "_attackerThreat").GetValue(brute.Native);
                Check(EnemyManager.Instance.DidEverHurtEnemy && scores.TryGetValue(drone.Native, out float damage) &&
                    damage == 11, "Enemy lost attacker identity or damage");
                var leader = EnemyFrame.Brain(((SwarmEnemy)cloud[0].Native).swarmManager);
                Check(ReferenceEquals(leader.CombatTarget, drone.Native), "Lost swarm target");
                Check(damageSounds == 1, "Missing or duplicate microphone burst " + damageSounds);
                if (!Together("shot", brute.Health + "/" + drone.Health + "/" + bot.State + "/" + leader.CurrentState +
                    "/" + damageSound)) return;
                if (!Host)
                {
                    var prior = (WorldFrame)AccessTools.Field(typeof(Reconciliation), "previous").GetValue(Sync.Checks);
                    var dormant = Array.Find(prior.Enemies, e => e.Id == blob.Native.Id);
                    Check(dormant.Hibernating && !dormant.Dead && dormant.Matches(Sync.Enemies),
                        "Hibernation caused a spurious resync");
                    var state = Array.Find(prior.Enemies, e => e.Id == bot.Native.Id);
                    Check(state.Matches(Sync.Enemies), "False patrol drift");
                    bot.Brain.SetCombatTarget(null);
                    Check(!state.Matches(Sync.Enemies), "Missed patrol target drift");
                    bot.Brain.SetCombatTarget(drone.Native);
                    var health = AccessTools.Field(typeof(BaseEnemy), "_currentHitpoints");
                    var before = bot.Health;
                    health.SetValue(bot.Native, before - 1f);
                    Check(!state.Matches(Sync.Enemies), "Missed patrol health drift");
                    health.SetValue(bot.Native, before);
                }
                Log("Matched visited lure, attacker, one patrol shot and one drone hit, HP " + drone.Health + ", brute HP " + brute.Health);
                if (Host)
                {
                    Ok(slime.Hibernate(false));
                    Ok(patrol.Remove());
                    // The last member supplies the group's continuous audio.
                    // Removing it must leave a usable two-member swarm.
                    Ok(Array.FindLast(cloud, e => !e.IsAlpha).Remove());
                    guard.Native.TakeDamage(9999, DamageType.Impact, drone.Native);
                }
                Next();
                break;
            case 12:
                if (bot != null || blob == null || blob.IsHibernating || brute == null || !brute.IsDead || cloud.Length != 2) return;
                var group = ((SwarmEnemy)cloud[0].Native).swarmManager;
                Check(((System.Collections.IList)AccessTools.Field(typeof(SwarmManager), "_swarmEnemies")
                    .GetValue(group)).Count == 2 && Array.Exists(cloud, member =>
                        ((SwarmEnemy)member.Native).swarmContinuousSound == group.asRSwarmContinuous &&
                        group.asRSwarmContinuous != null), "Lost swarm roster or audio source");
                if (!Together("killed")) return;
                if (Host)
                {
                    Ok(swarm.Remove());
                    Ok(slime.Remove());
                    passage = Array.Find(World.Doors, d => !d.IsAirlock && d.Rooms.Length == 2 && !d.Native.IsDead);
                    Ok(passage.SetPower(true));
                    Ok(passage.Open());
                    Ok(Enemies.Spawn(EnemyKind.PatrolBot, passage.Rooms[0], out patrol));
                }
                Next();
                break;
            case 13:
                if (bot == null || bot.Brain == null || blob != null || cloud.Length != 0 || brute == null || !brute.IsDead) return;
                if (!Together("new-patrol", bot.Position.ToString())) return;
                startPoint = bot.Position;
                if (Host)
                {
                    enemyId = patrol.Native.Id;
                    Mark("sentinel", enemyId.ToString());
                    Ok(MissionControl.Resume());
                    Ok(patrol.MoveTo(passage.Rooms[1]));
                }
                Next();
                break;
            case 14:
                if (bot == null || Vector3.Distance(startPoint, bot.Position) < 0.45f) return;
                if (Host) Ok(MissionControl.Pause());
                if (!MissionControl.IsPaused || !Seen("sentinel")) return;
                enemyId = int.Parse(ReadMarker("sentinel"));
                if (!Host) Check(Sync.Enemies.Find(enemyId) == bot.Native, "Wrong enemy after removal");
                if (!Seen("moving", index))
                    Mark("moving", bot.Position.ToString("F2") + "/" + bot.Health + "/" + bot.State + "/" + StatisticsKey());
                if (!Together("moving", ReadMarker("moving", index))) return;
                Log("Host enemy " + enemyId + " moved " + Vector3.Distance(startPoint, bot.Position) +
                    " with the same final position after deaths and removals");
                if (Host)
                {
                    Ok(patrol.Remove());
                    var arena = Array.Find(World.Rooms, r => !r.IsBoardingVessel && r.Bounds.size.y > 4);
                    Ok(Enemies.Spawn(EnemyKind.Brute, arena, out guard));
                    drone.Native.MoveToPosition(guard.Position - Vector3.up * 1.5f);
                    drone.Native.CurrentRoom = arena.Native;
                    drone.Native.transform.up = Vector3.up;
                    Fit(1, DroneUpgradeType.BruteTurret);
                    turret = (BruteTurretUpgrade)drone.Upgrade(DroneUpgradeType.BruteTurret);
                    turret.Arm();
                    turret.EngageSaftey(true);
                }
                Next();
                break;
            case 15:
                if (!Seen("safety", index))
                {
                    if (attacker == null || turret == null || !turret.isSaftey() ||
                        turret.previousState != UpgradeState.Armed) return;
                    if (Views.Mode != CameraMode.Drone) Focus(1);
                    shells = turret.Quantity;
                    initialHealth = drone.Health;
                    if (simulateRelay && !Host) holdWorld = true;
                }
                // The slot began blinking before the host armed the turret.
                // A guest receives both changes in the same snapshot.
                var highlight = (ColorBlinkManager)AccessTools.Field(typeof(BaseDroneUpgrade), "blinkManager")
                    .GetValue(turret);
                Check(turret.IsBlinking && highlight != null, "Lost turret slot flash while paused");
                if (!Together("safety", shells + "/" + initialHealth + "/" + highlight.endColor)) return;
                if (Host)
                {
                    turret.EngageSaftey(false);
                    guard.Brain.SetCombatTarget(drone.Native);
                    Ok(MissionControl.Resume());
                }
                Next();
                break;
            case 16:
                if (frames == 240) Log("Firing sound " + heardGun + " armed " + turret.isArmed() +
                    " shells " + turret.Quantity + "/" + shells + " previous " + turret.previousState);
                // On the simulated relay skip the whole burst. Its leading
                // edge should still sound once on the next applied update.
                if (simulateRelay)
                {
                    if (Host && turret.isArmed())
                    {
                        if (!heardGun || turret.Quantity >= shells) return;
                        turret.Disarm();
                        initialTick = Session.TickNumber;
                    }
                    if (Host && Session.TickNumber - initialTick >= 6) Mark("burst-over");
                    if (!Seen("burst-over")) return;
                    holdWorld = false;
                }
                if (!AllObserved("firing", heardGun && turret.isArmed() != simulateRelay && turret.Quantity < shells &&
                    turret.previousState == UpgradeState.SafteyMode)) return;
                if (Host && !simulateRelay) turret.Disarm();
                Next();
                break;
            case 17:
                if (!Seen("rammed", index))
                {
                    if (frames == 240) Log("Charge " + heardCharge + ", ram " + heardRam + ", stunned " +
                        attacker?.IsStunned + ", HP " + drone.Health + "/" + initialHealth + ", shells " + turret.Quantity);
                    if (turret.isArmed() || drone.Native.turretSound.isPlaying || !heardCharge || !heardRam ||
                        drone.Health >= initialHealth || attacker == null || !attacker.IsStunned) return;
                    Check(attacker.GetComponent<Renderer>().material.color == attacker.StunColor,
                        "Brute lost the stun indicator");
                    Mark("rammed", turret.Quantity + "/" + drone.Health);
                }
                if (!Together("rammed", ReadMarker("rammed", index))) return;
                Log("Turret safety, gunfire, disarm, brute charge and impact matched");
                Finish("PASS");
                break;
        }
    }
}
