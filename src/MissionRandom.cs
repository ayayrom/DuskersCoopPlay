using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Duskers.EnemyStates;
using HarmonyLib;
using Dice = CoopPlay.MissionMemory.Dice;

namespace CoopPlay
{
    // Restore these streams after the scene and its AI states have entered.
    // Constructing a new patrol, for example, consumes an initial scan roll.
    internal sealed class MissionRandom
    {
        static readonly FieldInfo[] shared = Array.ConvertAll(new[] {
            typeof(EnemyManager), typeof(StatePatrolBotScan), typeof(StatePatrolIdle),
            typeof(StatePatrolChewDoor), typeof(StateFlee), typeof(StateSlimeReplicate),
            typeof(VideoFailManager), typeof(Drone), typeof(BaseDroneUpgrade), typeof(LogManager)
        }, type => AccessTools.Field(type, "_random"));
        static readonly FieldInfo slime = AccessTools.Field(typeof(EnemyManager), "rndSlime"),
            placement = AccessTools.Field(typeof(DroneManager), "rndLootableDrones"),
            mission = AccessTools.Field(typeof(GameplayManager), "_random"),
            ship = AccessTools.Field(typeof(DungeonManager), "_random"),
            scout = AccessTools.Field(typeof(ProbeItem), "_randomGenerator");
        Dice[] decisions;
        Dice independentSlime, loot, gameplay, dungeon;
        bool useManager;
        readonly Dictionary<int, Dice> probes = new Dictionary<int, Dice>();

        internal static void Write(BinaryWriter w)
        {
            foreach (var field in shared) Dice.Write(w, (Random)field.GetValue(null));
            var random = EnemyManager.Instance == null ? null : (Random)slime.GetValue(EnemyManager.Instance);
            bool usesShared = random == null || ReferenceEquals(random, shared[0].GetValue(null));
            w.Write(usesShared);
            if (!usesShared) Dice.Write(w, random);
            Dice.Write(w, (Random)placement.GetValue(DroneManager.Instance));
            Dice.Write(w, (Random)mission.GetValue(GameplayManager.Instance));
            Dice.Write(w, (Random)ship.GetValue(DungeonManager.Instance));
            GameSync.Active.Drops.WriteProbeStreams(w, scout);
        }

        internal static MissionRandom Read(BinaryReader r)
        {
            var state = new MissionRandom {
                decisions = Array.ConvertAll(shared, _ => Dice.Read(r)), useManager = r.ReadBoolean()
            };
            if (!state.useManager) state.independentSlime = Dice.Read(r);
            state.loot = Dice.Read(r);
            state.gameplay = Dice.Read(r);
            state.dungeon = Dice.Read(r);
            int count = r.Size(1024);
            for (int i = 0; i < count; i++)
            {
                int id = r.Range(1);
                if (state.probes.ContainsKey(id)) throw new InvalidDataException("Duplicate probe stream.");
                state.probes.Add(id, Dice.Read(r));
            }
            return state;
        }

        internal void Resume(DropSync drops)
        {
            for (int i = 0; i < shared.Length; i++) decisions[i]?.Apply((Random)shared[i].GetValue(null));
            if (useManager) slime.SetValue(EnemyManager.Instance, shared[0].GetValue(null));
            else if (independentSlime != null)
            {
                var random = new Random(0);
                independentSlime.Apply(random);
                slime.SetValue(EnemyManager.Instance, random);
            }
            loot?.Apply((Random)placement.GetValue(DroneManager.Instance));
            gameplay?.Apply((Random)mission.GetValue(GameplayManager.Instance));
            dungeon?.Apply((Random)ship.GetValue(DungeonManager.Instance));
            foreach (var pair in probes)
                if (drops.Find(pair.Key) is ProbeItem probe) pair.Value?.Apply((Random)scout.GetValue(probe));
        }
    }
}
