using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Duskers.EnemyStates;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Patrol and combat each own a second state machine. Entering only the
    // outer state would forget a door attack, charge, scan or destination.
    internal sealed class EnemyDecision
    {
        static readonly FieldInfo machine = AccessTools.Field(typeof(BaseEnemyBrain), "_stateMachine");
        static readonly FieldInfo current = AccessTools.Field(typeof(StateMachine), "_currentState");
        static readonly FieldInfo patrol = AccessTools.Field(typeof(StatePatrol), "_subStateMachine");
        static readonly FieldInfo combat = AccessTools.Field(typeof(StateCombat), "_subStateMachine");
        static readonly FieldInfo companion = AccessTools.Field(typeof(StateDbfCombat), "_subStateMachine");
        static readonly FieldInfo waypoint = AccessTools.Field(typeof(StateNavigatePath), "_targetWaypoint");
        static readonly FieldInfo previous = AccessTools.Field(typeof(StateNavigatePath), "_returnState");
        static readonly FieldInfo route = AccessTools.Field(typeof(StateNavigatePath), "_currentPath");
        static readonly FieldInfo rotating = AccessTools.Field(typeof(StateNavigatePath), "_firstNodeForRotating");
        static readonly FieldInfo botTarget = AccessTools.Field(typeof(StatePatrolBotCombat), "_combatTarget");
        static readonly FieldInfo slimeTarget = AccessTools.Field(typeof(StateSlimeCombat), "_combatTarget");
        static readonly FieldInfo curiousTarget = AccessTools.Field(typeof(StateCurious), "_combatTarget");
        static readonly FieldInfo chewing = AccessTools.Field(typeof(StatePatrolChewDoor), "_doorToChew");
        static readonly FieldInfo navigating = AccessTools.Field(typeof(StateCombatNavigate), "_combatTarget");
        static readonly FieldInfo split = AccessTools.Field(typeof(SlimeBrain), "generalReplicateTimer");
        static readonly FieldInfo splitCombat = AccessTools.Field(typeof(SlimeBrain), "combatReplicateTimer");

        // The wire can only select one of these fixed layouts. A mod's private
        // state name is display text and is never resolved to a class or field.
        static FieldInfo[] Fields<T>(params string[] names) =>
            Array.ConvertAll(names, name => AccessTools.Field(typeof(T), name));

        static readonly FieldInfo[] patrolClocks = Fields<StatePatrol>("_localTargetSelectionTimer", "_fleeCheckTimer", "_stealthCheckTimer");
        static readonly FieldInfo[] combatClocks = Fields<StateCombat>("_targetSwapTimer");
        static readonly FieldInfo[] shooting = Fields<StatePatrolBotCombat>("_initialPauseTimer", "_postCombatTimer", "_lureStareTimer");
        static readonly FieldInfo[] scan = Fields<StatePatrolBotScan>("_sitStillTimer", "_degreesLeft", "_direction", "_idleTimer");
        static readonly FieldInfo[] damage = Fields<StatePatrolChewDoor>("_doorAttackTimer");
        static readonly FieldInfo[] curious = Fields<StateCurious>("_sitAndStareTimer", "_totalMoveToLastKnownTimer", "_overallCuriousSeekTimer");
        static readonly FieldInfo[] flee = Fields<StateFlee>("_fleeCheckTimer", "_overrideSpeed");
        static readonly FieldInfo[] sleeping = Fields<StateSlimeHibernate>("_hibernatingTimer");
        static readonly FieldInfo[] checking = Fields<StateSlimeReplicate>("_droneCheckTimer");
        static readonly FieldInfo[] path = Fields<StateNavigatePath>("_overrideSpeed");

        static FieldInfo[] Clocks(string name)
        {
            switch (name)
            {
                case "Patrol": return patrolClocks;
                case "Combat": return combatClocks;
                case "PatrolBotCombat": return shooting;
                case "PatrolBotScan": return scan;
                case "PatrolChewDoor": return damage;
                case "Curious": return curious;
                case "Flee": return flee;
                case "SlimeHibernate": return sleeping;
                case "SlimeReplicate": return checking;
                case "NavigatePath":
                case "CombatNavigate": return path;
                default: return CompanionDecision.Clocks(name);
            }
        }

        static StateMachine Child(IState state)
        {
            if (state is StatePatrol) return (StateMachine)patrol.GetValue(state);
            if (state is StateCombat) return (StateMachine)combat.GetValue(state);
            if (state is StateDbfCombat) return (StateMachine)companion.GetValue(state);
            return null;
        }

        static IState Current(StateMachine states) => states == null ? null : (IState)current.GetValue(states);

        // Pursuit and investigation keep a private target. The public brain
        // can be targeting something else (often nothing) at the same time.
        static FieldInfo Pursuit(string name)
        {
            switch (name)
            {
                case "PatrolBotCombat": return botTarget;
                case "SlimeCombat": return slimeTarget;
                case "Curious": return curiousTarget;
                case "PatrolChewDoor": return chewing;
                case "CombatNavigate": return navigating;
                default: return null;
            }
        }

        internal static bool Charging(BaseEnemyBrain brain) => Current(Child(brain.StateCombat)) is StateCombatCharge;

        internal string State;
        EnemyAwareness awareness;
        CompanionDecision behavior;
        string sub;
        int target, pursuit, collision, lastDoor, lastRoom, destination;
        bool ignoreCombat, fleeAfter, slime, checkSplit;
        float attack, charge, stealth, doorChew, wander, moving, idle, lure, chewed, remember;
        float replication, combatReplication;
        float[] outer, inner;
        bool turning;
        Vector2[] points;

        static void WriteClocks(BinaryWriter w, IState state)
        {
            var fields = Clocks(state?.StateId);
            if (fields == null) return;
            foreach (var field in fields)
                w.Write(field.DeclaringType.IsInstanceOfType(state) ? (float)field.GetValue(state) : 0f);
        }

        static float[] ReadClocks(BinaryReader r, string state)
        {
            var fields = Clocks(state);
            return fields == null ? null : Array.ConvertAll(fields, field => r.Real(-10000000, 10000000));
        }

        static void ApplyClocks(IState state, string name, float[] values)
        {
            if (values == null || state == null || state.StateId != name) return;
            var fields = Clocks(name);
            for (int i = 0; i < fields.Length; i++)
                if (fields[i].DeclaringType.IsInstanceOfType(state)) fields[i].SetValue(state, values[i]);
        }

        internal static void Write(BinaryWriter w, BaseEnemyBrain brain)
        {
            var root = brain == null ? null : Current((StateMachine)machine.GetValue(brain));
            w.Text(root?.StateId);
            if (root == null || string.IsNullOrEmpty(root.StateId)) return;
            var child = Current(Child(root));
            w.Text(child?.StateId);
            var active = child ?? root;
            w.Write(CombatSync.Id(brain.CombatTarget));
            var focus = Pursuit(active.StateId);
            if (focus != null)
                w.Write(focus.DeclaringType.IsInstanceOfType(active) ? CombatSync.Id(focus.GetValue(active)) : 0);
            w.Write(Time.time - brain.LastAttackTimestamp);
            w.Write(brain.ChargeCooldownTimer);
            w.Write(brain.SeeStealthedDronesTimer);
            w.Write(brain.GeneralDoorChewTimer);
            w.Write(brain.WanderCheckTimer);
            w.Write(brain.DroneMovingDoorChewTimer);
            w.Write(brain.DroneIdleDoorChewTimer);
            w.Write(brain.LureDoorChewTimer);
            w.Write(brain.LastChewedDoorTimer);
            w.Write(CombatSync.Id(brain.LastChewedDoor));
            w.Write(FrameIndex<Room>.Find(DungeonManager.Instance.rooms, brain.LastChewedDoorInRoom));
            w.Write(CombatSync.Id(brain.CollisionTarget));
            w.Write(brain.CollisionMemoryTimer);
            w.Write(brain.IgnoreCombatWhileNavigating);
            WriteClocks(w, root);
            WriteClocks(w, child);
            CompanionDecision.Write(w, active);
            if (active.StateId == "NavigatePath" || active.StateId == "CombatNavigate")
            {
                var end = active is StateNavigatePath ? (Waypoint)waypoint.GetValue(active) : null;
                w.Write(end == null ? -1 : FrameIndex<Room>.Find(DungeonManager.Instance.rooms, end.Room));
                w.Write(active is StateNavigatePath && previous.GetValue(active) is StateFlee);
                w.Write(active is StateNavigatePath && (bool)rotating.GetValue(active));
                var nodes = active is StateNavigatePath ? (List<Waypoint>)route.GetValue(active) : null;
                w.Size(nodes?.Count ?? 0, 2048);
                if (nodes != null)
                    foreach (var node in nodes)
                    {
                        w.Write(node.transform.position.x);
                        w.Write(node.transform.position.y);
                    }
            }
            EnemyAwareness.Write(w, brain, active);
            w.Write(brain is SlimeBrain);
            if (brain is SlimeBrain colony)
            {
                w.Write(colony.CheckForSplit);
                w.Write((float)split.GetValue(brain));
                w.Write((float)splitCombat.GetValue(brain));
            }
        }

        internal static EnemyDecision Read(BinaryReader r)
        {
            string name = r.GameName(64);
            if (name.Length == 0) return null;
            string child = r.GameName(64);
            string active = child.Length == 0 ? name : child;
            int target = r.Range(-100000);
            var frame = new EnemyDecision {
                State = name, sub = child, target = target,
                pursuit = Pursuit(active) == null ? target : r.Range(-100000),
                attack = r.Real(-10000000, 10000000), charge = r.Real(), stealth = r.Real(),
                doorChew = r.Real(), wander = r.Real(), moving = r.Real(), idle = r.Real(), lure = r.Real(),
                chewed = r.Real(), lastDoor = r.Range(-1536, 0), lastRoom = r.Range(-1, 255),
                collision = r.Range(-100000), remember = r.Real(), ignoreCombat = r.ReadBoolean(),
                destination = -1
            };
            frame.outer = ReadClocks(r, name);
            frame.inner = ReadClocks(r, frame.sub);
            frame.behavior.Read(r, active);
            if (active == "NavigatePath" || active == "CombatNavigate")
            {
                frame.destination = r.Range(-1, 255);
                frame.fleeAfter = r.ReadBoolean();
                frame.turning = r.ReadBoolean();
                frame.points = new Vector2[r.Size(2048)];
                for (int i = 0; i < frame.points.Length; i++) frame.points[i] = new Vector2(r.Real(), r.Real());
            }
            frame.awareness = EnemyAwareness.Read(r, active);
            frame.slime = r.ReadBoolean();
            if (frame.slime)
            {
                frame.checkSplit = r.ReadBoolean();
                frame.replication = r.Real();
                frame.combatReplication = r.Real();
            }
            return frame;
        }

        internal bool MatchesTarget(BaseEnemyBrain brain, EnemySync enemies) =>
            brain != null && ReferenceEquals(brain.CombatTarget, CombatSync.Find(enemies, target));

        internal void Apply(BaseEnemyBrain brain, EnemySync enemies, bool resume)
        {
            if (brain == null) return;
            var rooms = DungeonManager.Instance.rooms;
            if (lastRoom >= rooms.Length || destination >= rooms.Length) throw new InvalidDataException("Unknown AI room.");
            var actor = CombatSync.Find(enemies, target);
            if (resume && brain.ThisEnemy != null)
            {
                Enter(brain, actor, pursuit == target ? actor : CombatSync.Find(enemies, pursuit));
                var root = Current((StateMachine)machine.GetValue(brain));
                var active = Current(Child(root)) ?? root;
                behavior.Apply(active);
                awareness.Apply(brain, active, enemies);
            }
            brain.SetCombatTarget(actor);
            brain.LastAttackTimestamp = Time.time - attack;
            brain.ChargeCooldownTimer = charge;
            brain.SeeStealthedDronesTimer = stealth;
            brain.GeneralDoorChewTimer = doorChew;
            brain.WanderCheckTimer = wander;
            brain.DroneMovingDoorChewTimer = moving;
            brain.DroneIdleDoorChewTimer = idle;
            brain.LureDoorChewTimer = lure;
            brain.LastChewedDoorTimer = chewed;
            brain.LastChewedDoor = CombatSync.Find(enemies, lastDoor) as Door;
            brain.LastChewedDoorInRoom = lastRoom < 0 ? null : rooms[lastRoom];
            var bump = CombatSync.Find(enemies, collision);
            if (!ReferenceEquals(brain.CollisionTarget, bump)) Authority.Set(brain, "CollisionTarget", bump);
            brain.CollisionMemoryTimer = remember;
            brain.IgnoreCombatWhileNavigating = ignoreCombat;
            if (slime && brain is SlimeBrain colony)
            {
                colony.CheckForSplit = checkSplit;
                split.SetValue(brain, replication);
                splitCombat.SetValue(brain, combatReplication);
            }
        }

        void Enter(BaseEnemyBrain brain, ICombatTarget actor, ICombatTarget focus)
        {
            var main = (StateMachine)machine.GetValue(brain);
            EnterState(brain, main, State, sub.Length == 0 ? focus : actor, false);
            var root = Current(main);
            if (root == null || root.StateId != State) return;
            ApplyClocks(root, State, outer);
            var child = Child(root);
            if (child == null || sub.Length == 0) return;
            EnterState(brain, child, sub, focus, true);
            ApplyClocks(Current(child), sub, inner);
        }

        void EnterState(BaseEnemyBrain brain, StateMachine states, string name, ICombatTarget actor, bool nested)
        {
            if (states.CurrentState == name) return;
            var bot = brain as PatrolBotBrain;
            var colony = brain as SlimeBrain;
            var friend = brain as DbfBrain;
            BaseEnemyState idleState = bot != null ? (BaseEnemyState)bot.StatePatrolBotScan : brain.StatePatrolIdle;
            if (friend != null) idleState = friend.StateDbfPatrolIdle;
            if (nested && State == "Patrol" && name != "NavigatePath" && name != "PatrolChewDoor" &&
                name != "Curious" && name != idleState?.StateId && !(friend != null && name == "DbfSniffAround")) return;
            if (nested && State == "Combat" && name != "CombatCharge" && name != "CombatNavigate" && name != "CombatAttack") return;
            if (nested && State == "DbfCombat" && name != "CombatNavigate" && !CompanionDecision.IsAction(name)) return;
            IState next = null;
            List<Waypoint> nodes = null;
            switch (name)
            {
                case "Patrol": next = brain.StatePatrol; break;
                case "SwarmDumbAttack": next = (brain as SwarmDumbBrain)?.StateSwarmDumbAttack; break;
                case "Combat":
                    if (actor == null || brain.StateCombat == null) return;
                    brain.StateCombat.Initialize(actor);
                    next = brain.StateCombat;
                    break;
                case "CombatAttack":
                case "CombatCharge":
                    if (actor == null || actor.ObjectCollider == null) return;
                    brain.SetCombatTarget(actor);
                    next = name == "CombatCharge" ? (IState)brain.StateCombatCharge : brain.StateCombatAttack;
                    break;
                case "PatrolBotCombat":
                    if (bot == null || actor == null) return;
                    bot.StatePatrolBotCombat.Initialize(actor);
                    next = bot.StatePatrolBotCombat;
                    break;
                case "PatrolBotScan": next = bot?.StatePatrolBotScan; break;
                case "PatrolIdle": next = brain.StatePatrolIdle; break;
                case "PatrolChewDoor":
                    if (!(actor is Door door) || brain.StatePatrolChewDoor == null) return;
                    brain.StatePatrolChewDoor.Initialize(door);
                    next = brain.StatePatrolChewDoor;
                    break;
                case "Curious":
                    var fallback = nested ? idleState : brain.StatePatrol;
                    if (actor == null || fallback == null || brain.StatePatrolCurious == null) return;
                    brain.StatePatrolCurious.Initialize(actor, fallback);
                    next = brain.StatePatrolCurious;
                    break;
                case "Flee": next = brain.StateFlee; break;
                case "Stunned":
                    IState after = brain is SwarmDumbBrain member ? (IState)member.StateSwarmDumbAttack : brain.StatePatrol;
                    if (brain.StateStunned == null || after == null) return;
                    brain.StateStunned.Initialize(after);
                    next = brain.StateStunned;
                    break;
                case "NavigatePath":
                case "CombatNavigate":
                    nodes = RouteFrame.ResolvePath(points);
                    if (destination < 0 && nodes == null) return;
                    var end = nodes == null ? NavigationHelper.GetMainRoomWaypoint(DungeonManager.Instance.rooms[destination]) :
                        nodes[nodes.Count - 1];
                    if (end == null) return;
                    var values = nested ? inner : outer;
                    if (name == "CombatNavigate")
                    {
                        if (actor == null || brain.StateCombatNavigate == null) return;
                        if (friend != null) brain.StateCombatNavigate.Initialize(end, actor, friend.StateDbfCombatIdle);
                        else brain.StateCombatNavigate.Initialize(end, actor);
                        next = brain.StateCombatNavigate;
                        break;
                    }
                    var navigate = nested ? brain.StatePatrolNavigatePath : brain.StateNavigatePath;
                    var then = nested ? idleState : fleeAfter ? (BaseEnemyState)brain.StateFlee : brain.StatePatrol;
                    if (navigate == null || then == null) return;
                    navigate.Initialize(end, then, values[0]);
                    if (bot != null) bot.CurrentDestination = end;
                    next = navigate;
                    break;
                case "SlimeHibernate": next = colony?.StateSlimeHibernate; break;
                case "SlimeReplicate": next = colony?.StateSlimeReplicate; break;
                case "SlimeCombat":
                    if (colony == null || actor == null) return;
                    colony.StateSlimeCombat.Initialize(actor);
                    next = colony.StateSlimeCombat;
                    break;
                case "Nil": next = brain.StateNil; break;
                default: next = behavior.Restore(friend, name, actor, nested); break;
            }
            if (next == null) return;
            states.ChangeState(next);
            if (nodes != null && next is StateNavigatePath && Current(states) == next)
            {
                route.SetValue(next, nodes);
                rotating.SetValue(next, turning);
                if (turning) brain.InitializeRotation(nodes[0].transform.position);
            }
        }
    }
}
