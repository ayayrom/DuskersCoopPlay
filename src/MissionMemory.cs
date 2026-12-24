using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // Send infrequently changing decisions, timers and campaign state as an
    // immutable revision paired with the world that consumed it.
    internal sealed class MissionMemory
    {
        sealed class Entry
        {
            internal int Kind;
            internal Dice Random;
            internal int[] Likely, Possible;
            internal int Chance;
        }

        static readonly FieldInfo events = AccessTools.Field(typeof(GameEventManager), "gameEventList");
        static readonly FieldInfo red = AccessTools.Field(typeof(RoomDestroyEvent), "redRooms");
        static readonly FieldInfo yellow = AccessTools.Field(typeof(RoomDestroyEvent), "yellowRooms");
        static readonly FieldInfo chance = AccessTools.Field(typeof(RoomDestroyEvent), "chanceOfPickingYellowRoom");
        static readonly FieldInfo dungeon = AccessTools.Field(typeof(RoomDestroyEvent), "dungeonManager");

        // The game's Mono runtime stores each System.Random stream as two
        // cursors and a fixed table. Never deserialize a runtime object.
        internal sealed class Dice
        {
            static readonly FieldInfo cursor = AccessTools.Field(typeof(Random), "inext");
            static readonly FieldInfo other = AccessTools.Field(typeof(Random), "inextp");
            static readonly FieldInfo table = AccessTools.Field(typeof(Random), "SeedArray");
            int first, second;
            int[] values;

            internal static void Write(BinaryWriter w, Random random)
            {
                bool available = random != null && cursor != null && other != null && table != null &&
                    ((int[])table.GetValue(random)).Length == 56;
                w.Write(available);
                if (!available) return;
                w.Write((int)cursor.GetValue(random));
                w.Write((int)other.GetValue(random));
                foreach (int n in (int[])table.GetValue(random)) w.Write(n);
            }

            internal static Dice Read(BinaryReader r)
            {
                if (!r.ReadBoolean()) return null;
                var dice = new Dice { first = r.Range(0, 55), second = r.Range(1, 55), values = new int[56] };
                for (int i = 0; i < dice.values.Length; i++) dice.values[i] = r.Range(0, int.MaxValue - 1);
                return dice;
            }

            internal void Apply(Random random)
            {
                if (cursor == null || other == null || table == null || random == null) return;
                var target = (int[])table.GetValue(random);
                if (target.Length != values.Length) return;
                cursor.SetValue(random, first);
                other.SetValue(random, second);
                values.CopyTo(target, 0);
            }
        }

        Entry[] entries;
        internal MissionRandom Streams { get; private set; }
        CampaignJournal progress;
        MissionLoadout loadout;
        internal ModHazards Timers { get; private set; }
        internal byte[] Data { get; private set; }

        static void WriteRooms(BinaryWriter w, List<Room> rooms)
        {
            w.Size(rooms?.Count ?? 0, 256);
            if (rooms != null)
                foreach (var room in rooms) w.Write(Array.IndexOf(DungeonManager.Instance.rooms, room));
        }

        static int[] ReadRooms(BinaryReader r)
        {
            int[] rooms = new int[r.Size(256)];
            for (int i = 0; i < rooms.Length; i++) rooms[i] = r.Range(0, 255);
            return rooms;
        }

        static List<Room> Resolve(int[] indices)
        {
            if (indices.Length == 0) return null;
            var rooms = DungeonManager.Instance.rooms;
            var result = new List<Room>(indices.Length);
            foreach (int index in indices)
            {
                if (index >= rooms.Length || rooms[index].boardingVessel)
                    throw new InvalidDataException("Invalid radiation candidate.");
                result.Add(rooms[index]);
            }
            return result;
        }

        internal static byte[] Capture(byte[] previous)
        {
            using (var buffer = new MemoryStream(previous?.Length ?? 8192))
            using (var w = new BinaryWriter(buffer))
            {
                var native = Hazards.NativeEvents;
                int count = 0;
                foreach (var e in native) if (Array.IndexOf(EventSchedule.Types, e.GetType()) >= 0) count++;
                w.Size(count, 256);
                foreach (var e in native)
                {
                    int kind = Array.IndexOf(EventSchedule.Types, e.GetType());
                    if (kind < 0) continue;
                    w.Write(kind);
                    Dice.Write(w, (Random)EventSchedule.Random.GetValue(e));
                    if (e is RoomDestroyEvent)
                    {
                        WriteRooms(w, (List<Room>)red.GetValue(e));
                        WriteRooms(w, (List<Room>)yellow.GetValue(e));
                        w.Write((int)chance.GetValue(e));
                    }
                }
                MissionRandom.Write(w);
                ModHazards.Write(w);
                CampaignJournal.WriteMission(w);
                w.Write(Departure.HullChanged);
                if (Departure.HullChanged) MissionLoadout.Write(w, true);
                if (buffer.Length > Protocol.MaxMissionData) throw new InvalidDataException("Mission history is too large.");
                if (previous != null && buffer.Length == previous.Length)
                {
                    var data = buffer.GetBuffer();
                    int i = 0;
                    while (i < previous.Length && previous[i] == data[i]) i++;
                    if (i == previous.Length) return previous;
                }
                return buffer.ToArray();
            }
        }

        internal static MissionMemory Read(byte[] data)
        {
            using (var r = new BinaryReader(new MemoryStream(data, false)))
            {
                var memory = new MissionMemory { Data = data, entries = new Entry[r.Size(256)] };
                for (int i = 0; i < memory.entries.Length; i++)
                {
                    var entry = memory.entries[i] = new Entry {
                        Kind = r.Range(0, EventSchedule.Types.Length - 1), Random = Dice.Read(r)
                    };
                    if (EventSchedule.Types[entry.Kind] != typeof(RoomDestroyEvent)) continue;
                    entry.Likely = ReadRooms(r);
                    entry.Possible = ReadRooms(r);
                    entry.Chance = r.Range(0, 100);
                }
                memory.Streams = MissionRandom.Read(r);
                memory.Timers = ModHazards.Read(r);
                memory.progress = CampaignJournal.ReadMission(r);
                if (r.ReadBoolean())
                {
                    memory.loadout = MissionLoadout.Read(r);
                    if (!memory.loadout.HasTarget) throw new InvalidDataException("Missing derelict loadout.");
                }
                if (r.BaseStream.Position != data.Length) throw new InvalidDataException("Unexpected mission history.");
                return memory;
            }
        }

        // Reuse the game's initialized objects. Only rebuild the allowlisted
        // native entries that differ, without rerunning Initalize or ExecuteEvent.
        internal void Apply()
        {
            var manager = GameEventManager.Instance;
            if (manager == null) throw new InvalidDataException("Missing mission event manager.");
            var list = (List<BaseGameEvent>)events.GetValue(manager);
            var available = Hazards.NativeEvents;
            var active = new List<BaseGameEvent>(entries.Length);
            foreach (var entry in entries)
            {
                var type = EventSchedule.Types[entry.Kind];
                int index = Array.FindIndex(available, candidate => candidate != null && candidate.GetType() == type);
                var e = index < 0 ? (BaseGameEvent)Activator.CreateInstance(type, new object[] { 0 }) : available[index];
                if (index >= 0) available[index] = null;
                entry.Random?.Apply((Random)EventSchedule.Random.GetValue(e));
                if (e is RoomDestroyEvent)
                {
                    dungeon.SetValue(e, DungeonManager.Instance);
                    var primary = Resolve(entry.Likely);
                    var secondary = Resolve(entry.Possible);
                    if (primary == null && secondary == null) continue;
                    red.SetValue(e, primary ?? secondary);
                    yellow.SetValue(e, secondary);
                    chance.SetValue(e, entry.Chance);
                }
                active.Add(e);
            }

            // Leave any third-party entries where the local mod registered them.
            int next = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (Array.IndexOf(EventSchedule.Types, list[i].GetType()) < 0) continue;
                if (next < active.Count) list[i] = active[next++];
                else list.RemoveAt(i--);
            }
            while (next < active.Count) list.Add(active[next++]);
            if (loadout != null)
            {
                loadout.Apply();
                Departure.HullChanged = true;
            }
            progress.ApplyMission();
        }
    }
}
