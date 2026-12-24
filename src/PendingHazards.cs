using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;

namespace CoopPlay
{
    // A warning is a view of a pending native event. Its labels alone cannot
    // identify the affected doors, especially when they are still undiscovered.
    internal sealed class PendingHazards
    {
        static readonly FieldInfo groups = AccessTools.Field(typeof(AsteroidEvent), "asteroidGroupList");
        static readonly FieldInfo seals = AccessTools.Field(typeof(AirlockSealFailEvent), "processingAirlocks");
        static readonly Type asteroid = groups.FieldType.GetGenericArguments()[0];
        static readonly Type seal = seals.FieldType.GetGenericArguments()[0];
        static readonly FieldInfo warned = AccessTools.Field(asteroid, "warningFired");

        struct Pending
        {
            internal int Corridor;
            internal bool Breaking, Restart, Warned;
            internal float Remaining, Delay;
            internal int[] Rooms;
            internal float[] Odds;
        }
        Pending[] entries;

        static T Get<T>(object item, string property) =>
            (T)AccessTools.Property(item.GetType(), property).GetValue(item, null);

        internal static void Write(BinaryWriter w, BaseGameEvent e, List<ActiveHazard> warnings, float now)
        {
            if (!(e is AsteroidEvent || e is AirlockSealFailEvent)) return;
            bool impact = e is AsteroidEvent;
            var list = (IList)(impact ? groups : seals).GetValue(e);
            w.Size(list?.Count ?? 0, 1024);
            if (list == null) return;
            var dungeon = DungeonManager.Instance;
            foreach (var entry in list)
            {
                var corridor = Get<Corridor>(entry, impact ? "dockedCorridor" : "airlock");
                float remaining = Get<float>(entry, impact ? "timerIncomming" : "timerToBreak");
                w.Write(corridor == null ? -1 : Array.IndexOf(dungeon.corridors, corridor));
                w.Write(remaining);
                if (impact)
                {
                    w.Write((bool)warned.GetValue(entry));
                    var rooms = Get<List<Room>>(entry, "potRoomList");
                    var odds = Get<List<float>>(entry, "potPerList");
                    var names = new List<string>();
                    w.Size(rooms.Count, 256);
                    for (int i = 0; i < rooms.Count; i++)
                    {
                        var room = rooms[i];
                        w.Write(Array.IndexOf(dungeon.rooms, room));
                        w.Write(odds[i]);
                        if (room == null || room.boardingVessel && BoardingShip.Instance.CurrentAirlock != corridor) continue;
                        names.Add(room.LabelSimple + " " + odds[i].ToString("P0"));
                    }
                    warnings.Add(new ActiveHazard { Kind = Danger.Asteroid,
                        Location = string.Join(", ", names.ToArray()), Until = now + remaining });
                }
                else
                {
                    bool breaking = Get<bool>(entry, "isBreaking");
                    w.Write(Get<bool>(entry, "hasShownSecondWarning"));
                    w.Write(breaking);
                    w.Write(Get<bool>(entry, "isPendingRestartEvent"));
                    w.Write(Get<float>(entry, "timerToRestartEvent"));
                    if (!breaking) continue;
                    var door = corridor?.door;
                    warnings.Add(new ActiveHazard { Kind = Danger.Seal,
                        Location = door != null && door.onSchematic ? door.LabelSimple : "unknown", Until = now + remaining });
                }
            }
        }

        internal static PendingHazards Read(BinaryReader r, Type type)
        {
            bool impact = type == typeof(AsteroidEvent);
            if (!impact && type != typeof(AirlockSealFailEvent)) return null;
            var entries = new Pending[r.Size(1024)];
            for (int i = 0; i < entries.Length; i++)
            {
                var pending = new Pending {
                    Corridor = r.Range(impact ? -1 : 0, 511), Remaining = r.Real(0), Warned = r.ReadBoolean()
                };
                if (impact)
                {
                    pending.Rooms = new int[r.Size(256)];
                    pending.Odds = new float[pending.Rooms.Length];
                    for (int j = 0; j < pending.Rooms.Length; j++)
                    {
                        pending.Rooms[j] = r.Range(-1, 255);
                        pending.Odds[j] = r.Real(0, 1);
                    }
                }
                else
                {
                    pending.Breaking = r.ReadBoolean();
                    pending.Restart = r.ReadBoolean();
                    pending.Delay = r.Real();
                    if (pending.Breaking && pending.Restart) throw new InvalidDataException("Invalid seal state.");
                }
                entries[i] = pending;
            }
            return new PendingHazards { entries = entries };
        }

        internal void Apply(BaseGameEvent e)
        {
            bool impact = e is AsteroidEvent;
            var field = impact ? groups : seals;
            var list = (IList)field.GetValue(e);
            if (entries.Length == 0)
            {
                if (list != null) field.SetValue(e, null);
                return;
            }
            if (list == null) field.SetValue(e, list = (IList)Activator.CreateInstance(field.FieldType));
            while (list.Count > entries.Length) list.RemoveAt(list.Count - 1);
            var dungeon = DungeonManager.Instance;
            for (int i = 0; i < entries.Length; i++)
            {
                var pending = entries[i];
                if (pending.Corridor >= dungeon.corridors.Length) throw new InvalidDataException("Unknown hazard airlock.");
                var door = pending.Corridor < 0 ? null : dungeon.corridors[pending.Corridor];
                if (door != null && !door.IsAirlock) throw new InvalidDataException("Invalid hazard airlock.");
                if (!impact)
                {
                    if (i == list.Count) list.Add(Activator.CreateInstance(seal, true));
                    object entry = list[i];
                    Authority.Set(entry, "airlock", door);
                    Authority.Set(entry, "timerToBreak", pending.Remaining);
                    Authority.Set(entry, "hasShownSecondWarning", pending.Warned);
                    Authority.Set(entry, "isBreaking", pending.Breaking);
                    Authority.Set(entry, "isPendingRestartEvent", pending.Restart);
                    Authority.Set(entry, "timerToRestartEvent", pending.Delay);
                    continue;
                }
                if (i == list.Count)
                {
                    var group = Activator.CreateInstance(asteroid, new[] { EventSchedule.Random.GetValue(e) });
                    Authority.Set(group, "potRoomList", new List<Room>());
                    Authority.Set(group, "potPerList", new List<float>());
                    list.Add(group);
                }
                var current = list[i];
                Authority.Set(current, "timerIncomming", pending.Remaining);
                Authority.Set(current, "dockedCorridor", door);
                warned.SetValue(current, pending.Warned);
                var rooms = Get<List<Room>>(current, "potRoomList");
                var odds = Get<List<float>>(current, "potPerList");
                rooms.Clear();
                odds.Clear();
                for (int j = 0; j < pending.Rooms.Length; j++)
                {
                    int room = pending.Rooms[j];
                    if (room >= dungeon.rooms.Length) throw new InvalidDataException("Unknown asteroid target.");
                    rooms.Add(room < 0 ? null : dungeon.rooms[room]);
                    odds.Add(pending.Odds[j]);
                }
            }
        }
    }
}
