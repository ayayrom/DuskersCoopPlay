using System;
using System.IO;
using DuskersAPI;
using UnityEngine;

namespace CoopPlay
{
    // IDs belong to the shared seeded universe. Unity instance IDs are local to each process.
    internal sealed class WorldFrame
    {
        public Stage Stage;
        public int Galaxy, SelectedGalaxy, SystemId, Dock, Selected, SelectedSystem;
        public bool Preview, Gate;
        public ResourcesFrame Resources;
        public GalaxyMapState View;
        public MapManifest Locations;
        public string[] Names;
        public bool Started, Paused;
        public float Seconds;
        public DroneState[] Drones;
        public RoomState[] Rooms;
        public DoorStateInfo[] Doors;
        public EnemyState[] Enemies;

        // During an animated jump the game charges fuel immediately but keeps the
        // old system and dock until arrival. Send the destination once and let the
        // guest finish the same transition before applying the new balances.
        internal static StarSystemInfo Destination(LocalPlayer player) =>
            Travel.InTransit?.IsSystemJump == true ? Travel.InTransit.System : player.CurrentStarSystem;

        internal static int DockedAt(LocalPlayer player) => player.CurrentDockedDungeon?.Parent == Destination(player)
            ? player.CurrentDockedDungeon.InternalId : 0;

        internal struct DroneState
        {
            public int Number;
            public string Name;
            public Vector3 Position;
            public float Angle, Health, Maximum;
        }
        internal struct RoomState
        {
            public Vector3 Center;
            public bool Known, Explored, Powered;
        }
        internal struct DoorStateInfo
        {
            public Vector3 Position;
            public bool Open, Powered;
        }
        internal struct EnemyState
        {
            public Vector3 Position;
            public EnemyKind Kind;
            public bool Dead;
        }

        static void Point(BinaryWriter w, Vector3 p)
        {
            w.Write(p.x);
            w.Write(p.y);
        }

        static float Number(BinaryReader r, float min = -100000, float max = 100000)
        {
            float value = r.ReadSingle();
            if (!(value >= min && value <= max)) throw new InvalidDataException("Invalid world data.");
            return value;
        }

        static Vector3 Point(BinaryReader r) => new Vector3(Number(r), Number(r), 0);

        static void Count(BinaryWriter w, int count, int max)
        {
            if (count > max) throw new InvalidOperationException("Mission exceeds network limits.");
            w.Write((ushort)count);
        }

        static int Count(BinaryReader r, int max)
        {
            int count = r.ReadUInt16();
            if (count > max) throw new InvalidDataException("Invalid object count.");
            return count;
        }

        public static void Write(BinaryWriter w)
        {
            var player = GlobalSettings.GameStateIsLoaded ? GlobalSettings.GameState.ThePlayer : null;
            var ship = player?.CurrentDockedDungeon;
            var mission = Mission.Current;
            if (ship == null || player.CurrentStarSystem == null ||
                (mission == null && (Maps.View == GalaxyMapState.None || Maps.Galaxy == null)))
            {
                w.Write((byte)Stage.Loading);
                return;
            }
            Stage stage = mission != null ? (mission.IsExiting ? Stage.Exiting : Stage.Mission) :
                Boarding.Preparing ? Stage.Boarding : Stage.Map;
            w.Write((byte)stage);
            w.Write(mission == null ? Destination(player).InternalId : player.CurrentStarSystem.InternalId);
            w.Write(mission == null ? DockedAt(player) : ship.InternalId);
            w.Write(GalaxySaveFile.CurrentGalaxyID);
            ResourcesFrame.Write(w, player);
            if (mission == null)
            {
                var map = Maps.Universe;
                w.Write(map.IsReadOnlyGalaxy);
                w.Write(map.IsInTravelMode);
                w.Write((map.IsInTravelMode ? map.selectedTravelNode : map.selectedViewNode)?.InternalID ?? 0);
                w.Write((int)Maps.View);
                w.Write(Maps.SelectedShip?.InternalId ?? 0);
                w.Write(Maps.SelectedSystem?.InternalId ?? 0);
                MapManifest.Write(w, Maps.SelectedShip?.Parent ?? Destination(player));
                var fleet = Fleet.Members;
                Count(w, fleet.Length, 16);
                foreach (var d in fleet)
                {
                    w.Write((byte)d.DroneNumber);
                    w.Text(d.DroneName);
                }
                return;
            }
            if (stage == Stage.Exiting) return;
            w.Write(mission.HasStarted);
            w.Write(MissionControl.IsPaused);
            w.Write(MissionControl.Seconds);
            var drones = World.Drones;
            Count(w, drones.Length, 16);
            foreach (var d in drones)
            {
                w.Write((byte)d.Number);
                w.Text(d.Name);
                Point(w, d.Position);
                w.Write(d.Native.transform.eulerAngles.z);
                w.Write(d.Health);
                w.Write(d.MaxHealth);
            }
            var rooms = World.Rooms;
            Count(w, rooms.Length, 256);
            foreach (var room in rooms)
            {
                Point(w, room.Center);
                w.Write(room.IsDiscovered);
                w.Write(room.IsExplored);
                w.Write(room.IsPowered);
            }
            var doors = World.Doors;
            Count(w, doors.Length, 512);
            foreach (var door in doors)
            {
                Point(w, door.Position);
                w.Write(door.State == DoorState.Open);
                w.Write(door.IsPowered);
            }
            var enemies = DuskersAPI.Enemies.All;
            Count(w, enemies.Length, 1024);
            foreach (var enemy in enemies)
            {
                w.Write((byte)enemy.Kind);
                Point(w, enemy.Position);
                w.Write(enemy.IsDead);
            }
        }

        public static WorldFrame Read(BinaryReader r)
        {
            var state = new WorldFrame { Stage = (Stage)r.ReadByte() };
            if (state.Stage > Stage.Exiting) throw new InvalidDataException("Invalid stage.");
            if (state.Stage == Stage.Loading) return state;
            state.SystemId = r.ReadInt32();
            state.Dock = r.ReadInt32();
            state.Galaxy = r.ReadInt32();
            state.Resources = ResourcesFrame.Read(r);
            if (state.Stage == Stage.Exiting) return state;
            if (state.Stage != Stage.Mission)
            {
                state.Preview = r.ReadBoolean();
                state.Gate = r.ReadBoolean();
                state.SelectedGalaxy = r.ReadInt32();
                state.View = (GalaxyMapState)r.ReadInt32();
                state.Selected = r.ReadInt32();
                state.SelectedSystem = r.ReadInt32();
                state.Locations = MapManifest.Read(r);
                state.Names = new string[17];
                int count = Count(r, 16);
                for (int i = 0; i < count; i++)
                {
                    int slot = r.ReadByte();
                    string name = DroneName(r);
                    if (slot < state.Names.Length) state.Names[slot] = name;
                }
                return state;
            }
            state.Started = r.ReadBoolean();
            state.Paused = r.ReadBoolean();
            state.Seconds = Number(r, 0, 10000000);
            state.Drones = new DroneState[Count(r, 16)];
            for (int i = 0; i < state.Drones.Length; i++)
                state.Drones[i] = new DroneState {
                    Number = r.ReadByte(), Name = DroneName(r), Position = Point(r),
                    Angle = Number(r, -360, 360), Health = Number(r), Maximum = Number(r, 0)
                };
            state.Rooms = new RoomState[Count(r, 256)];
            for (int i = 0; i < state.Rooms.Length; i++)
                state.Rooms[i] = new RoomState {
                    Center = Point(r), Known = r.ReadBoolean(), Explored = r.ReadBoolean(), Powered = r.ReadBoolean()
                };
            state.Doors = new DoorStateInfo[Count(r, 512)];
            for (int i = 0; i < state.Doors.Length; i++)
                state.Doors[i] = new DoorStateInfo { Position = Point(r), Open = r.ReadBoolean(), Powered = r.ReadBoolean() };
            state.Enemies = new EnemyState[Count(r, 1024)];
            for (int i = 0; i < state.Enemies.Length; i++)
                state.Enemies[i] = new EnemyState { Kind = (EnemyKind)r.ReadByte(), Position = Point(r), Dead = r.ReadBoolean() };
            return state;
        }

        static string DroneName(BinaryReader r)
        {
            string name = r.Text();
            if (name.Length > 40 || name.IndexOfAny(new[] { '|', '=', ':', '<', '>', '\n', '\r', '\0' }) >= 0)
                throw new InvalidDataException("Invalid drone name.");
            return name;
        }
    }
}
