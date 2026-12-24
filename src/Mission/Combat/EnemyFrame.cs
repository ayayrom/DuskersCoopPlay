using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal struct EnemyFrame
    {
        public int Id, Group;
        public EnemyKind Kind;
        public Vector3 Position;
        public int Room, Corridor;
        public bool Dead, Hibernating;
        Vector3 velocity, swarmPoint;
        bool stunned, traveling, light;
        float angle, health, speed, stun;
        int animation;
        EnemyDecision decision, swarmDecision;
        internal string State => decision?.State ?? "";
        internal string GroupState => swarmDecision?.State ?? "";
        internal int Colony;
        Vector3 stunOrigin;
        float contact;
        static readonly System.Reflection.FieldInfo contactTimer = AccessTools.Field(typeof(SlimeEnemy), "_objectCollideCheckTimer");
        static readonly System.Reflection.FieldInfo swarmBrain = AccessTools.Field(typeof(SwarmManager), "_brain");
        internal static SwarmBrain Brain(SwarmManager swarm) => (SwarmBrain)swarmBrain.GetValue(swarm);
        static readonly System.Reflection.FieldInfo brainField = AccessTools.Field(typeof(BaseEnemy), "_brain");
        internal static BaseEnemyBrain Brain(BaseEnemy enemy) => (BaseEnemyBrain)brainField.GetValue(enemy);
        float animationTime;

        static readonly System.Reflection.FieldInfo hp = AccessTools.Field(typeof(BaseEnemy), "_currentHitpoints");
        static readonly System.Reflection.FieldInfo moveSpeed = AccessTools.Field(typeof(BaseEnemy), "_currentSpeed");
        static readonly System.Reflection.FieldInfo nativeId = AccessTools.Field(typeof(BaseEnemy), "_id");
        static readonly System.Reflection.FieldInfo dead = AccessTools.Field(typeof(BaseEnemy), "_isDead");
        static readonly System.Reflection.FieldInfo remains = AccessTools.Field(typeof(SwarmEnemy), "_simpleSwarmDeadObject");
        static readonly System.Reflection.MethodInfo corpse = AccessTools.Method(typeof(BaseEnemy), "SwitchToDeadModel");

        static bool Animating(BaseEnemy e) => e.animator != null && e.animator.isActiveAndEnabled &&
            e.animator.runtimeAnimatorController != null && e.animator.layerCount > 0;

        public static void WriteAll(BinaryWriter w)
        {
            var list = Enemies.All;
            var dungeon = DungeonManager.Instance;
            w.Size(list.Length, 4096);
            Dictionary<SwarmManager, int> groups = null;
            foreach (var item in list)
            {
                var e = item.Native;
                int id = item.Key.Number;
                w.Write(id);
                w.Write((int)item.Kind);
                w.Write(e.CurrentRoom == null ? -1 : Array.IndexOf(dungeon.rooms, e.CurrentRoom));
                w.Write(e.CurrentCorridor == null ? -1 : Array.IndexOf(dungeon.corridors, e.CurrentCorridor));
                var pos = e.transform.position;
                w.Write(pos.x);
                w.Write(pos.y);
                w.Write(pos.z);
                w.Write(e.transform.eulerAngles.z);
                w.Write(e.CurrentSpeed);
                w.Write(e.LastVelocity.x);
                w.Write(e.LastVelocity.y);
                w.Write(e.CurrentHitPoints);
                w.Write(item.IsDead);
                w.Write(item.IsHibernating);
                w.Write(e.TravelingInShip);
                w.Write(e is PatrolBotEnemy patrol && patrol.LightIsOn);
                w.Write(e.IsStunned);
                w.Write(e.TimeStunned);
                if (e.IsStunned)
                {
                    w.Write(e.StunPosition.x);
                    w.Write(e.StunPosition.y);
                    w.Write(e.StunPosition.z);
                }
                if (e is SlimeEnemy slime)
                {
                    w.Write(slime.SlimeBrainId);
                    w.Write((float)contactTimer.GetValue(slime));
                }
                EnemyDecision.Write(w, item.Brain);
                var anim = Animating(e) ? e.animator.GetCurrentAnimatorStateInfo(0) : default(AnimatorStateInfo);
                w.Write(anim.fullPathHash);
                w.Write(anim.normalizedTime);
                if (e is SwarmEnemy member)
                {
                    if (groups == null) groups = new Dictionary<SwarmManager, int>();
                    if (!groups.TryGetValue(member.swarmManager, out int group))
                        groups.Add(member.swarmManager, group = id);
                    w.Write(group);
                    if (group == id) EnemyDecision.Write(w, Brain(member.swarmManager));
                    w.Write(e.Position.x);
                    w.Write(e.Position.y);
                }
            }
        }

        public static EnemyFrame Read(BinaryReader r)
        {
            var item = new EnemyFrame {
                Id = r.Range(1, 1000000), Kind = r.Kind<EnemyKind>(), Room = r.Range(-1, 255), Corridor = r.Range(-1, 511),
                Position = new Vector3(r.Real(), r.Real(), r.Real()), angle = r.Real(), speed = r.Real(),
                velocity = new Vector3(r.Real(), r.Real(), 0), health = r.Real(),
                Dead = r.ReadBoolean(), Hibernating = r.ReadBoolean(), traveling = r.ReadBoolean(),
                light = r.ReadBoolean(), stunned = r.ReadBoolean(), stun = r.Real()
            };
            if (item.stunned) item.stunOrigin = new Vector3(r.Real(), r.Real(), r.Real());
            if (item.Kind == EnemyKind.Slime)
            {
                item.Colony = r.Range(-1);
                item.contact = r.Real();
            }
            item.decision = EnemyDecision.Read(r);
            item.animation = r.ReadInt32();
            item.animationTime = r.Real(-10000000, 10000000);
            if (item.Kind == EnemyKind.Swarm)
            {
                item.Group = r.Range(1);
                if (item.Group == item.Id) item.swarmDecision = EnemyDecision.Read(r);
                item.swarmPoint = new Vector3(r.Real(), r.Real(), 0);
            }
            if (item.Hibernating && (item.Dead || item.Kind != EnemyKind.Slime))
                throw new InvalidDataException("Invalid enemy state.");
            return item;
        }

        internal bool Matches(EnemySync enemies)
        {
            var enemy = enemies.Find(Id);
            if (enemy == null || enemy.Id != Id || enemy.IsDead != Dead ||
                Mathf.Abs(enemy.CurrentHitPoints - health) > 0.1f) return false;
            if (Group == Id && enemy is SwarmEnemy member && swarmDecision != null &&
                !swarmDecision.MatchesTarget(Brain(member.swarmManager), enemies)) return false;
            return Dead || decision == null || decision.MatchesTarget(Brain(enemy), enemies);
        }

        // Resolve references only after all spawns, removals and drops for this tick.
        public void ApplyTarget(EnemySync enemies, bool resume = false)
        {
            var enemy = enemies.Find(Id);
            if (Group == Id && enemy is SwarmEnemy member)
                swarmDecision?.Apply(Brain(member.swarmManager), enemies, resume);
            var brain = Brain(enemy);
            if (brain == null) return;
            if (Dead) brain.SetCombatTarget(null);
            else decision?.Apply(brain, enemies, resume);
            if (resume && enemy is PatrolBotEnemy patrol && patrol.MainVisibleObject != null && patrol.LightIsOn != light)
                patrol.TurnOnLight(light);
        }

        public void Apply(BaseEnemy e)
        {
            var dungeon = DungeonManager.Instance;
            if (Room >= dungeon.rooms.Length || Corridor >= dungeon.corridors.Length)
                throw new InvalidDataException("Unknown enemy location.");
            var room = Room < 0 ? null : dungeon.rooms[Room];
            var door = Corridor < 0 ? null : dungeon.corridors[Corridor];
            if (e.Id != Id) nativeId.SetValue(e, Id);
            e.SetPosition(Position);
            var angles = e.transform.eulerAngles;
            e.transform.eulerAngles = new Vector3(angles.x, angles.y, angle);
            e.LastVelocity = velocity;
            if (speed != e.CurrentSpeed) moveSpeed.SetValue(e, speed);
            if (e.CurrentRoom != room) e.CurrentRoom = room;
            if (e.CurrentCorridor != door) e.CurrentCorridor = door;
            e.TravelingInShip = traveling;
            if (e is PatrolBotEnemy patrol && patrol.LightIsOn != light && patrol.MainVisibleObject != null)
                patrol.TurnOnLight(light);
            if (e.IsStunned != stunned)
            {
                if (!stunned) e.ClearStun();
                else Authority.Set(e, "IsStunned", true);
            }
            e.TimeStunned = stun;
            if (stunned && e.StunPosition != stunOrigin) Authority.Set(e, "StunPosition", stunOrigin);
            if (e is SlimeEnemy) contactTimer.SetValue(e, contact);
            if (e is SlimeEnemy slime && slime.IsHibernating != Hibernating)
            {
                if (Hibernating) slime.ForceHibernation();
                else slime.UnHibernate();
            }
            if (e.CurrentHitPoints != health) hp.SetValue(e, health);
            if (e is SwarmEnemy swarm)
            {
                if (swarm.MainVisibleObject == null) return; // Created in the prefab's Start method.
                var body = swarm.MainVisibleObject.transform;
                body.position = new Vector3(swarmPoint.x, swarmPoint.y, body.position.z);
                if (Dead && !e.IsDead)
                {
                    var wreck = (GameObject)remains.GetValue(e);
                    wreck.transform.position = body.position;
                    body.gameObject.SetActive(false);
                    wreck.SetActive(true);
                }
            }
            if (Dead && !e.IsDead)
            {
                // Keep native death visuals without rerolling drops or kill statistics.
                dead.SetValue(e, true);
                if (!(e is SwarmEnemy)) corpse.Invoke(e, null);
                e.UpdateCameraView();
            }
            if (animation != 0 && Animating(e) && !Dead && e.animator.HasState(0, animation))
            {
                var state = e.animator.GetCurrentAnimatorStateInfo(0);
                if (state.fullPathHash != animation || Mathf.Abs(state.normalizedTime - animationTime) > 0.25f)
                    e.animator.Play(animation, 0, animationTime);
            }
        }
    }
}
