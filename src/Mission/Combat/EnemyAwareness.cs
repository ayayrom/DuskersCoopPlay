using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Duskers.EnemyStates;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Scan history outlives the patrol substate. A target that disappeared
    // behind a door has a remembered location independent of its current one.
    internal sealed class EnemyAwareness
    {
        static readonly FieldInfo rotating = AccessTools.Field(typeof(BaseEnemyBrain), "_isRotating");
        static readonly FieldInfo[] turnFields = Array.ConvertAll(new[] {
            "_startAngleRads", "_desiredAngleRads", "_rotateStep", "_rotateSpeed"
        }, name => AccessTools.Field(typeof(BaseEnemyBrain), name));
        static readonly FieldInfo looking = AccessTools.Field(typeof(StateCurious), "_finishedInitialLookRotation"),
            rotated = AccessTools.Field(typeof(StateCurious), "_lastRotationTimestamp"),
            curious = AccessTools.Field(typeof(StateCurious), "_lastKnownTargetPosition"),
            shooting = AccessTools.Field(typeof(StatePatrolBotCombat), "_lastKnownTargetPosition"),
            position = AccessTools.Field(typeof(TargetLocationPlaceholder), "_position"),
            flee = AccessTools.Field(typeof(StateFlee), "_currentRoomWaypoint");
        static FieldInfo Scan(string name) => AccessTools.Field(typeof(StatePatrolBotScan), name);
        static readonly FieldInfo visited = Scan("_roomVisitHistory"), last = Scan("_lastRoom"),
            opened = Scan("_doorJustOpened"), scanned = Scan("_doneWithInitialRotation");

        float[] turn;
        bool finished, scanComplete;
        float age;
        Vector3? remembered;
        int room, corridor, lastRoom, door, retries;
        Vector2? destination, retreat;
        Dictionary<int, float> visits;

        static void WritePoint(BinaryWriter w, Waypoint point)
        {
            w.Write(point != null);
            if (point == null) return;
            w.Write(point.transform.position.x);
            w.Write(point.transform.position.y);
        }

        static Vector2? ReadPoint(BinaryReader r) => r.ReadBoolean() ? new Vector2(r.Real(), r.Real()) : (Vector2?)null;

        static Waypoint Resolve(Vector2? point) => point.HasValue ?
            NavigationHelper.GetWaypoints().Find(node => node != null &&
                ((Vector2)node.transform.position - point.Value).sqrMagnitude < 0.0001f) : null;

        static FieldInfo Sight(IState state) =>
            state is StateCurious ? curious : state is StatePatrolBotCombat ? shooting : null;

        internal static void Write(BinaryWriter w, BaseEnemyBrain brain, IState state)
        {
            bool turning = (bool)rotating.GetValue(brain);
            w.Write(turning);
            if (turning) foreach (var field in turnFields) w.Write((float)field.GetValue(brain));
            var rooms = DungeonManager.Instance.rooms;
            var memory = Sight(state)?.GetValue(state) as TargetLocationPlaceholder;
            w.Write(memory != null);
            if (memory != null)
            {
                w.Write(memory.Position.x);
                w.Write(memory.Position.y);
                w.Write(memory.Position.z);
                w.Write(FrameIndex<Room>.Find(rooms, memory.CurrentRoom));
                w.Write(FrameIndex<Corridor>.Find(DungeonManager.Instance.corridors, memory.CurrentCorridor));
            }
            if (state is StateCurious)
            {
                w.Write((bool)looking.GetValue(state));
                w.Write(Time.time - (float)rotated.GetValue(state));
            }
            WritePoint(w, brain.StateFlee == null ? null : (Waypoint)flee.GetValue(brain.StateFlee));
            var bot = brain as PatrolBotBrain;
            var scan = bot?.StatePatrolBotScan;
            w.Write(scan != null);
            if (scan == null) return;
            WritePoint(w, bot.CurrentDestination);
            w.Write(bot.ContinuePathRetryCount);
            w.Write((bool)scanned.GetValue(scan));
            w.Write(FrameIndex<Room>.Find(rooms, (Room)last.GetValue(scan)));
            w.Write(CombatSync.Id(opened.GetValue(scan)));
            var history = (Dictionary<Room, float>)visited.GetValue(scan);
            w.Size(history.Count, 256);
            foreach (var item in history)
            {
                w.Write(FrameIndex<Room>.Find(rooms, item.Key));
                w.Write(Time.time - item.Value);
            }
        }

        internal static EnemyAwareness Read(BinaryReader r, string state)
        {
            var result = new EnemyAwareness();
            if (r.ReadBoolean()) result.turn = new[] { r.Real(), r.Real(), r.Real(0, 1), r.Real(0, float.MaxValue) };
            if (r.ReadBoolean())
            {
                if (state != "Curious" && state != "PatrolBotCombat") throw new InvalidDataException("Invalid target memory.");
                result.remembered = new Vector3(r.Real(), r.Real(), r.Real());
                result.room = r.Range(-1, 255);
                result.corridor = r.Range(-1, 511);
            }
            if (state == "Curious")
            {
                result.finished = r.ReadBoolean();
                result.age = r.Real(0, 10000000);
            }
            result.retreat = ReadPoint(r);
            if (!r.ReadBoolean()) return result;
            result.destination = ReadPoint(r);
            result.retries = r.Range(0);
            result.scanComplete = r.ReadBoolean();
            result.lastRoom = r.Range(-1, 255);
            result.door = r.Range(-1536, 0);
            int count = r.Size(256);
            result.visits = new Dictionary<int, float>();
            for (int i = 0; i < count; i++) result.visits[r.Range(-1, 255)] = r.Real(0, 10000000);
            return result;
        }

        static T At<T>(T[] list, int index) where T : class
        {
            if (index >= list.Length) throw new InvalidDataException("Unknown location in patrol history.");
            return index < 0 ? null : list[index];
        }

        internal void Apply(BaseEnemyBrain brain, IState state, EnemySync enemies)
        {
            rotating.SetValue(brain, turn != null);
            if (turn != null)
                for (int i = 0; i < turn.Length; i++) turnFields[i].SetValue(brain, turn[i]);
            var rooms = DungeonManager.Instance.rooms;
            if (remembered.HasValue && Sight(state) is FieldInfo field)
            {
                var memory = new TargetLocationPlaceholder(null) {
                    CurrentRoom = At(rooms, room),
                    CurrentCorridor = At(DungeonManager.Instance.corridors, corridor)
                };
                position.SetValue(memory, remembered.Value);
                field.SetValue(state, memory);
            }
            if (state is StateCurious)
            {
                looking.SetValue(state, finished);
                rotated.SetValue(state, Time.time - age);
            }
            if (brain.StateFlee != null) flee.SetValue(brain.StateFlee, Resolve(retreat));
            if (visits == null || !(brain is PatrolBotBrain bot) || bot.StatePatrolBotScan == null) return;
            var scan = bot.StatePatrolBotScan;
            bot.CurrentDestination = Resolve(destination);
            bot.ContinuePathRetryCount = retries;
            scanned.SetValue(scan, scanComplete);
            last.SetValue(scan, At(rooms, lastRoom));
            opened.SetValue(scan, CombatSync.Find(enemies, door) as Door);
            var history = (Dictionary<Room, float>)visited.GetValue(scan);
            history.Clear();
            foreach (var item in visits)
                if (At(rooms, item.Key) is Room seen) history[seen] = Time.time - item.Value;
        }
    }
}
