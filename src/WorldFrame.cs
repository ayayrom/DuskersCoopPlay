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
        public Departure Results;
        public SalvageFrame Salvage;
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

        static Vector3 Point(BinaryReader r) => new Vector3(r.Real(), r.Real(), 0);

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
                return;
            }
            SalvageFrame.Write(w);
            if (stage == Stage.Exiting)
            {
                Departure.Write(w);
                return;
            }
            w.Write(mission.HasStarted);
            w.Write(MissionControl.IsPaused);
            w.Write(MissionControl.Seconds);
            var drones = World.Drones;
            w.Size(drones.Length, 16);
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
            w.Size(rooms.Length, 256);
            foreach (var room in rooms)
            {
                Point(w, room.Center);
                w.Write(room.IsDiscovered);
                w.Write(room.IsExplored);
                w.Write(room.IsPowered);
            }
            var doors = World.Doors;
            w.Size(doors.Length, 512);
            foreach (var door in doors)
            {
                Point(w, door.Position);
                w.Write(door.State == DoorState.Open);
                w.Write(door.IsPowered);
            }
            var enemies = DuskersAPI.Enemies.All;
            w.Size(enemies.Length, 1024);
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
            if (state.Stage == Stage.Mission || state.Stage == Stage.Exiting) state.Salvage = SalvageFrame.Read(r);
            if (state.Stage == Stage.Exiting)
            {
                state.Results = Departure.Read(r);
                return state;
            }
            if (state.Stage != Stage.Mission)
            {
                state.Preview = r.ReadBoolean();
                state.Gate = r.ReadBoolean();
                state.SelectedGalaxy = r.ReadInt32();
                state.View = (GalaxyMapState)r.ReadInt32();
                state.Selected = r.ReadInt32();
                state.SelectedSystem = r.ReadInt32();
                state.Locations = MapManifest.Read(r);
                return state;
            }
            state.Started = r.ReadBoolean();
            state.Paused = r.ReadBoolean();
            state.Seconds = r.Real(0, 10000000);
            state.Drones = new DroneState[r.Size(16)];
            for (int i = 0; i < state.Drones.Length; i++)
                state.Drones[i] = new DroneState {
                    Number = r.ReadByte(), Name = r.GameName(40), Position = Point(r),
                    Angle = r.Real(-360, 360), Health = r.Real(), Maximum = r.Real(0)
                };
            state.Rooms = new RoomState[r.Size(256)];
            for (int i = 0; i < state.Rooms.Length; i++)
                state.Rooms[i] = new RoomState {
                    Center = Point(r), Known = r.ReadBoolean(), Explored = r.ReadBoolean(), Powered = r.ReadBoolean()
                };
            state.Doors = new DoorStateInfo[r.Size(512)];
            for (int i = 0; i < state.Doors.Length; i++)
                state.Doors[i] = new DoorStateInfo { Position = Point(r), Open = r.ReadBoolean(), Powered = r.ReadBoolean() };
            state.Enemies = new EnemyState[r.Size(1024)];
            for (int i = 0; i < state.Enemies.Length; i++)
                state.Enemies[i] = new EnemyState { Kind = (EnemyKind)r.ReadByte(), Position = Point(r), Dead = r.ReadBoolean() };
            return state;
        }
    }
}
