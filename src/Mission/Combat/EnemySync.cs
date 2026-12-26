using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // The host ID is independent of the local spawn order. A guest may have a
    // different set of initially generated enemies, or have missed a whole fight.
    internal sealed class EnemySync
    {
        readonly Dictionary<int, BaseEnemy> replicas = new Dictionary<int, BaseEnemy>();
        readonly Dictionary<BaseEnemy, string> observed = new Dictionary<BaseEnemy, string>();
        readonly Dictionary<SwarmManager, string> swarmStates = new Dictionary<SwarmManager, string>();
        static readonly AccessTools.FieldRef<EnemyManager, List<SwarmManager>> groups =
            AccessTools.FieldRefAccess<EnemyManager, List<SwarmManager>>("_swarmManagers");
        static readonly AccessTools.FieldRef<EnemyManager, List<SwarmManager>> pendingKills =
            AccessTools.FieldRefAccess<EnemyManager, List<SwarmManager>>("swarmManagersToRemoveList");
        static readonly AccessTools.FieldRef<SwarmManager, List<SwarmEnemy>> members =
            AccessTools.FieldRefAccess<SwarmManager, List<SwarmEnemy>>("_swarmEnemies");
        static readonly AccessTools.FieldRef<EnemyManager, List<BaseEnemy>> pendingRemovals =
            AccessTools.FieldRefAccess<EnemyManager, List<BaseEnemy>>("enemiesToVaporizeList");
        static readonly System.Reflection.MethodInfo removeEnemy = AccessTools.Method(typeof(EnemyManager), "RemoveEnemy");

        // Reading the replicated decision must never enter the native AI state.
        [HarmonyLib.HarmonyPatch(typeof(BaseEnemyBrain), "get_CurrentState")]
        internal static class ObservedState
        {
            static void Postfix(BaseEnemyBrain __instance, ref string __result)
            {
                if (GameSync.Active?.Guest != true) return;
                var sync = GameSync.Active.Enemies;
                if (__instance is SwarmBrain group)
                {
                    if (group.TheSwarmManager != null && sync.swarmStates.TryGetValue(group.TheSwarmManager, out var decision))
                        __result = decision;
                }
                else if (__instance.ThisEnemy != null && sync.observed.TryGetValue(__instance.ThisEnemy, out var state))
                    __result = state;
            }
        }
        readonly HashSet<BaseEnemy> used = new HashSet<BaseEnemy>();
        readonly HashSet<int> ids = new HashSet<int>();
        readonly List<int> removed = new List<int>();
        readonly Dictionary<int, SwarmManager> swarms = new Dictionary<int, SwarmManager>();
        readonly Dictionary<int, SlimeBrain> colonies = new Dictionary<int, SlimeBrain>();

        public void Clear()
        {
            replicas.Clear();
            observed.Clear();
            swarmStates.Clear();
            used.Clear();
            ids.Clear();
            removed.Clear();
            swarms.Clear();
            colonies.Clear();
        }

        public BaseEnemy Find(int id) => replicas.TryGetValue(id, out var e) ? e : null;

        static Room SpawnRoom(EnemyFrame item)
        {
            var rooms = DungeonManager.Instance.rooms;
            if (item.Room >= rooms.Length) throw new InvalidDataException("Invalid enemy room.");
            if (item.Room >= 0) return rooms[item.Room];
            foreach (var room in rooms)
                if (room != null && !room.boardingVessel && NavigationHelper.GetMainRoomWaypoint(room) != null)
                    return room;
            throw new InvalidDataException("No spawn waypoint.");
        }

        static BaseEnemy Spawn(EnemyFrame item)
        {
            var room = SpawnRoom(item);
            var manager = EnemyManager.Instance;
            if (item.Kind == EnemyKind.Slime) return manager.CreateSlime(item.Position, room, item.State.Length != 0);
            var waypoint = NavigationHelper.GetMainRoomWaypoint(room);
            if (waypoint == null) throw new InvalidDataException("No waypoint in enemy room.");
            switch (item.Kind)
            {
                case EnemyKind.Brute: return manager.CreateBrute(waypoint);
                case EnemyKind.PatrolBot: return manager.CreatePatrolBot(waypoint);
                case EnemyKind.Companion: return manager.CreateDronesBestFriend(waypoint);
                default: throw new InvalidDataException("Unknown enemy prefab.");
            }
        }

        void CreateSwarm(EnemyFrame[] states, EnemyFrame item)
        {
            int group = item.Group;
            var manager = EnemyManager.Instance;
            int count = 0;
            foreach (var s in states) if (s.Group == group) count++;
            if (count > 128) throw new InvalidDataException("Too many swarm members.");
            int index = manager.Enemies.Count;
            swarms[group] = manager.SpawnSwarm(item.Position, count, SpawnRoom(item));
            foreach (var s in states)
                if (s.Group == group) replicas[s.Id] = manager.Enemies[index++];
        }

        // Native slime passes its brain to the new growth. An independent
        // brain on every old segment would multiply the colony's spawn rate.
        void BindColonies(EnemyFrame[] states)
        {
            colonies.Clear();
            foreach (var state in states)
            {
                if (state.Kind != EnemyKind.Slime) continue;
                var slime = (SlimeEnemy)Find(state.Id);
                var brain = EnemyFrame.Brain(slime) as SlimeBrain;
                if (state.State.Length == 0)
                {
                    if (brain != null) slime.SetBrain(null);
                    continue;
                }
                if (brain == null)
                {
                    slime.InitializeBrain();
                    brain = (SlimeBrain)EnemyFrame.Brain(slime);
                }
                colonies[state.Colony] = brain;
            }
            foreach (var state in states)
                if (state.Kind == EnemyKind.Slime && colonies.TryGetValue(state.Colony, out var leader))
                    ((SlimeEnemy)Find(state.Id)).SlimeBrainId = leader.Id;
            foreach (var brain in colonies.Values) brain.UpdateOtherSlimesList();
        }

        internal void Promote(EnemyFrame[] states)
        {
            foreach (var state in states) state.ApplyTarget(this, true);
        }

        public void Apply(EnemyFrame[] states)
        {
            if (EnemyManager.Instance == null) return;
            var local = Enemies.All;
            used.Clear();
            ids.Clear();
            swarms.Clear();
            foreach (var state in states)
            {
                if (!ids.Add(state.Id)) throw new InvalidDataException("Duplicate enemy ID.");
                var enemy = Find(state.Id);
                if (enemy != null && enemy.gameObject.activeSelf &&
                    (!enemy.IsDead || state.Dead || enemy is SlimeEnemy slime && slime.IsHibernating)) continue;
                replicas.Remove(state.Id);
                foreach (var candidate in local)
                {
                    var native = candidate.Native;
                    if (native.Id != state.Id || candidate.Kind != state.Kind ||
                        !native.gameObject.activeSelf || candidate.IsDead && !state.Dead || replicas.ContainsValue(native)) continue;
                    replicas.Add(state.Id, native);
                    break;
                }
            }
            // A swarm's movement and alpha depend on a shared native manager.
            // Recreate the group as a unit when any member is missing.
            foreach (var state in states)
            {
                if (state.Kind != EnemyKind.Swarm) continue;
                var member = Find(state.Id) as SwarmEnemy;
                bool known = swarms.TryGetValue(state.Group, out var previous);
                if (member == null || (known ? previous != member.swarmManager : swarms.ContainsValue(member.swarmManager)))
                    CreateSwarm(states, state);
                else swarms[state.Group] = member.swarmManager;
            }
            foreach (var state in states)
            {
                var enemy = Find(state.Id);
                if (enemy == null) replicas[state.Id] = enemy = Spawn(state);
                if (!used.Add(enemy)) throw new InvalidDataException("Conflicting enemy identity.");
                MissionEntities.Bind(new EntityKey(EntityKind.Enemy, state.Id), enemy);
                state.Apply(enemy);
            }
            RetireExtras(local);
            removed.Clear();
            foreach (var pair in replicas) if (!ids.Contains(pair.Key)) removed.Add(pair.Key);
            foreach (int id in removed) replicas.Remove(id);
            BindColonies(states);
            observed.Clear();
            swarmStates.Clear();
            foreach (var state in states)
            {
                observed[Find(state.Id)] = state.State;
                state.ApplyTarget(this);
                if (state.Group == state.Id) swarmStates[swarms[state.Id]] = state.GroupState;
            }
        }

        void RetireExtras(EnemyHandle[] local)
        {
            var manager = EnemyManager.Instance;
            var queue = pendingRemovals(manager);
            int start = queue.Count;
            foreach (var candidate in local)
            {
                // Removing one swarm manager invalidates its other handles in this snapshot.
                if (!candidate.IsCurrent) continue;
                var enemy = candidate.Native;
                if (!enemy.gameObject.activeSelf || used.Contains(enemy)) continue;
                if (enemy is SwarmEnemy swarm)
                {
                    if (swarm.MainVisibleObject == null) continue;
                    var group = swarm.swarmManager;
                    var roster = members(group);
                    if (!swarms.ContainsValue(group))
                    {
                        // The next native update counts every queued group as
                        // a kill. Retire this replica now so the host's tally
                        // is not incremented again after the journal applies.
                        if (roster.Exists(e => e.MainVisibleObject == null)) continue;
                        group.Vaporize();
                        if (pendingKills(manager).Remove(group)) groups(manager).Remove(group);
                        continue;
                    }
                    // A follower can be removed independently of its leader.
                    // The manager keeps its own references for AI and audio.
                    roster.Remove(swarm);
                    if (group.asRSwarmContinuous == swarm.swarmContinuousSound)
                        group.asRSwarmContinuous = group.GetAlphaEnemy()?.swarmContinuousSound;
                }
                enemy.Vaporize();
            }
            // Vaporize detaches models immediately, but EnemyManager waits for
            // an unpaused frame and then reports a death. Unsubscribe only
            // these extra copies now, leaving earlier native removals alone.
            for (int i = start; i < queue.Count; i++) removeEnemy.Invoke(manager, new object[] { queue[i] });
            if (queue.Count > start) queue.RemoveRange(start, queue.Count - start);
        }
    }
}
