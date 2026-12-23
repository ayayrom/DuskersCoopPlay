using System;
using System.IO;
using DuskersAPI;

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
        public MissionLog Log;
        public SalvageFrame Salvage;
        public LooseEquipment Hardware;
        public DropSync.State[] Drops;
        public bool Started, Paused;
        public float Seconds, Speed;
        public HazardFrame Hazards;
        public SystemsFrame Systems;
        public DroneFrame[] Drones;
        public RoomFrame[] Rooms;
        public DoorFrame[] Doors;
        public DeviceFrame[] Devices;
        public EnemyFrame[] Enemies;

        // During an animated jump the game charges fuel immediately but keeps the
        // old system and dock until arrival. Send the destination once and let the
        // guest finish the same transition before applying the new balances.
        internal static StarSystemInfo Destination(LocalPlayer player) =>
            Travel.InTransit?.IsSystemJump == true ? Travel.InTransit.System : player.CurrentStarSystem;

        internal static int DockedAt(LocalPlayer player) => player.CurrentDockedDungeon?.Parent == Destination(player)
            ? player.CurrentDockedDungeon.InternalId : 0;

        public static void Write(BinaryWriter w, DropSync drops, bool waiting)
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
            var manager = DroneManager.Instance;
            int count = 0;
            foreach (var d in manager.dronesList) if (d != null) count++;
            foreach (var d in manager.LootableDronesList) if (d != null) count++;
            w.Size(count, 128);
            foreach (var d in manager.dronesList) if (d != null) DroneFrame.Write(w, d, false);
            foreach (var d in manager.LootableDronesList) if (d != null) DroneFrame.Write(w, d, true);
            SalvageFrame.Write(w);
            LooseEquipment.Write(w);
            drops.Write(w, mission.Id);
            if (stage == Stage.Exiting)
            {
                Departure.Write(w);
                return;
            }
            w.Write(mission.HasStarted);
            MissionLog.Write(w, waiting || !mission.HasStarted);
            w.Write(MissionControl.IsPaused);
            w.Write(MissionControl.Seconds);
            w.Write(MissionControl.Speed);
            var rooms = World.Rooms;
            SystemsFrame.Write(w);
            HazardFrame.Write(w, player.MyShip, rooms);
            w.Size(rooms.Length, 256);
            foreach (var room in rooms) RoomFrame.Write(w, room);
            var doors = World.Doors;
            w.Size(doors.Length, 512);
            foreach (var door in doors) DoorFrame.Write(w, door);
            DeviceFrame.WriteAll(w);
            EnemyFrame.WriteAll(w);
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
            if (state.Stage == Stage.Mission || state.Stage == Stage.Exiting)
            {
                state.Drones = new DroneFrame[r.Size(128)];
                for (int i = 0; i < state.Drones.Length; i++) state.Drones[i] = DroneFrame.Read(r);
                state.Salvage = SalvageFrame.Read(r);
                state.Hardware = LooseEquipment.Read(r);
                state.Drops = DropSync.Read(r);
            }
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
            state.Log = MissionLog.Read(r);
            state.Paused = r.ReadBoolean();
            state.Seconds = r.Real(0, 10000000);
            state.Speed = r.Real(0, 100);
            state.Systems = SystemsFrame.Read(r);
            state.Hazards = HazardFrame.Read(r);
            state.Rooms = new RoomFrame[r.Size(256)];
            for (int i = 0; i < state.Rooms.Length; i++) state.Rooms[i] = RoomFrame.Read(r);
            state.Doors = new DoorFrame[r.Size(512)];
            for (int i = 0; i < state.Doors.Length; i++) state.Doors[i] = DoorFrame.Read(r);
            state.Devices = new DeviceFrame[r.Size(4096)];
            for (int i = 0; i < state.Devices.Length; i++) state.Devices[i] = DeviceFrame.Read(r);
            state.Enemies = new EnemyFrame[r.Size(4096)];
            for (int i = 0; i < state.Enemies.Length; i++) state.Enemies[i] = EnemyFrame.Read(r);
            return state;
        }
    }
}
