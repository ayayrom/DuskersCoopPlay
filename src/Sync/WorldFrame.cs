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
        public bool Preview, Gate, NurseryComplete;
        public int MapIdle;
        public ResourcesFrame Resources;
        public GalaxyMapState View;
        public MapManifest Locations;
        public Departure Results;
        public MissionLog Log;
        public SalvageFrame Salvage;
        public int Profit;
        public CollectorFrame Collector;
        public LooseEquipment Hardware;
        public DropSync.State[] Drops;
        public bool Started, Paused, ClockHeld, Restoring;
        public float Seconds, Speed;
        public HazardFrame Hazards;
        public SystemsFrame Systems;
        public BoardingFrame BoardingShip;
        public DroneFrame[] Drones;
        public RoomFrame[] Rooms;
        public DoorFrame[] Doors;
        public ApiInventory Equipment;
        public DeviceFrame[] Devices;
        public EnemyFrame[] Enemies;
        public bool HurtEnemy;
        const CheckpointParts Runtime = CheckpointParts.Mods | CheckpointParts.Timers |
            CheckpointParts.Events | CheckpointParts.Random | CheckpointParts.Projectiles;
        const CheckpointParts Recovery = Runtime | CheckpointParts.Routes;
        // Bind once so the same plugin can still run on older API installations.
        delegate int CaptureWriter(BinaryWriter writer, CheckpointParts parts);
        static readonly CaptureWriter captureTo = FindWriter();

        static CaptureWriter FindWriter()
        {
            var method = typeof(MissionCheckpoint).GetMethod("CaptureTo", new[] { typeof(BinaryWriter), typeof(CheckpointParts) });
            return method == null ? null : (CaptureWriter)Delegate.CreateDelegate(typeof(CaptureWriter), method);
        }
        internal MissionCheckpoint Continuation;
        string appliedMission;

        internal Action PrepareContinuation(string mission, bool promote = false)
        {
            if (appliedMission == mission) return null;
            if (Continuation == null || Continuation.Parts != Recovery)
                throw new InvalidDataException("Missing mission continuation.");
            return () =>
            {
                // Newly created drones, probes and enemies now have host IDs.
                // Only a new host should take over native route execution.
                // Guests display the route without interrupting local input prediction.
                Continuation.Prepare(promote ? Recovery : Runtime)();
                appliedMission = mission;
            };
        }

        // During an animated jump the game charges fuel immediately but keeps the
        // old system and dock until arrival. Send the destination once and let the
        // guest finish the same transition before applying the new balances.
        internal static StarSystemInfo Destination(LocalPlayer player) =>
            Travel.InTransit?.IsSystemJump == true ? Travel.InTransit.System : player.CurrentStarSystem;

        internal static int DockedAt(LocalPlayer player) => player.CurrentDockedDungeon?.Parent == Destination(player)
            ? player.CurrentDockedDungeon.InternalId : 0;

        public static void Write(BinaryWriter w, DropSync drops, bool waiting, bool restoring = false, bool departing = false)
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
            Stage stage = mission != null ? (mission.IsExiting && !departing ? Stage.Exiting : Stage.Mission) :
                Boarding.Preparing ? Stage.Boarding : Stage.Map;
            w.Write((byte)stage);
            w.Write(mission == null ? Destination(player).InternalId : player.CurrentStarSystem.InternalId);
            w.Write(mission == null ? DockedAt(player) : ship.InternalId);
            w.Write(GalaxySaveFile.CurrentGalaxyID);
            w.Write(GameSaveFile.Get("NC", false));
            ResourcesFrame.Write(w, player);
            ApiInventory.Write(w, true);
            if (mission == null)
            {
                var map = Maps.Universe;
                // A returning player can miss the entire debrief.
                w.Write(GlobalSettings.MissionTime);
                // Retain the rescued companion's next roll for host transfer.
                // Whole seconds allow unchanged map frames to stay cached.
                w.Write((int)Math.Ceiling(Presentation.MapIdle(GalaxyMapManager.Instance)));
                w.Write(map.IsReadOnlyGalaxy);
                w.Write(map.IsInTravelMode);
                w.Write((map.IsInTravelMode ? map.selectedTravelNode : map.selectedViewNode)?.InternalID ?? 0);
                w.Write((int)Maps.View);
                w.Write(Maps.SelectedShip?.InternalId ?? 0);
                w.Write(Maps.SelectedSystem?.InternalId ?? 0);
                MapManifest.Write(w, Maps.SelectedShip?.Parent ?? Destination(player));
                return;
            }
            if (stage == Stage.Exiting)
            {
                Departure.Write(w);
                return;
            }
            if (stage == Stage.Mission)
            {
                // The location lets other operators generate the same scene.
                // Do not expose the new scene's starting roster or loot.
                w.Write(restoring);
                if (restoring) return;
            }
            var dungeon = DungeonManager.Instance;
            FrameIndex<Room>.Refresh(dungeon.rooms);
            FrameIndex<Corridor>.Refresh(dungeon.corridors);
            FrameIndex<LootItem>.Refresh(dungeon.LootItems);
            var manager = DroneManager.Instance;
            var pending = CollectorFrame.Pending;
            int count = 0;
            foreach (var d in manager.dronesList) if (d != null && !pending.Contains(d)) count++;
            foreach (var d in manager.LootableDronesList) if (d != null && !pending.Contains(d)) count++;
            w.Size(count, 128);
            foreach (var d in manager.dronesList) if (d != null && !pending.Contains(d)) DroneFrame.Write(w, d, false);
            foreach (var d in manager.LootableDronesList) if (d != null && !pending.Contains(d)) DroneFrame.Write(w, d, true);
            CollectorFrame.Write(w);
            w.Write(GameplayManager.Instance.missionProfitLoss);
            SalvageFrame.Write(w);
            LooseEquipment.Write(w);
            drops.Write(w, mission.Id);
            w.Write(mission.HasStarted);
            MissionLog.Write(w, waiting || !mission.HasStarted);
            w.Write(MissionControl.IsPaused);
            // These host windows stop the native timer without setting
            // IsGamePaused. Keep the clock still without importing a manual
            // pause or opening the host's confirmation on another PC.
            var window = GameplayManager.Instance.WindowState;
            w.Write(Dialogs.Visible || AliasUI.Instance?.IsShowing == true ||
                window == GameWindowStates.ShowShipSwap || window == GameWindowStates.ShowHelpManual);
            w.Write(MissionControl.Seconds);
            w.Write(MissionControl.Speed);
            var rooms = World.Rooms;
            SystemsFrame.Write(w);
            BoardingFrame.Write(w, drops);
            var doors = World.Doors;
            HazardFrame.Write(w, player.MyShip, rooms, doors);
            w.Size(rooms.Length, 256);
            foreach (var room in rooms) RoomFrame.Write(w, room);
            w.Size(doors.Length, 512);
            foreach (var door in doors) DoorFrame.Write(w, door, !mission.HasStarted);
            DeviceFrame.WriteAll(w);
            w.Write(EnemyManager.Instance != null && EnemyManager.Instance.DidEverHurtEnemy);
            EnemyFrame.WriteAll(w);
            WriteContinuation(w);
        }

        static void WriteContinuation(BinaryWriter w)
        {
            if (captureTo != null && w.BaseStream is MemoryStream stream && stream.Position == stream.Length)
            {
                long start = stream.Position;
                w.Write(0);
                int length = captureTo(w, Recovery);
                if (length > Protocol.MaxWorld) throw new InvalidDataException("Mission continuation is too large.");
                stream.Position = start;
                w.Write(length);
                stream.Position = stream.Length;
                return;
            }
            var state = MissionCheckpoint.Capture(Recovery).ToBytes();
            if (state.Length > Protocol.MaxWorld) throw new InvalidDataException("Mission continuation is too large.");
            w.Write(state.Length);
            w.Write(state);
        }

        public static WorldFrame Read(BinaryReader r)
        {
            var state = new WorldFrame { Stage = (Stage)r.ReadByte() };
            if (state.Stage > Stage.Exiting) throw new InvalidDataException("Invalid stage.");
            if (state.Stage == Stage.Loading) return state;
            state.SystemId = r.ReadInt32();
            state.Dock = r.ReadInt32();
            state.Galaxy = r.ReadInt32();
            state.NurseryComplete = r.ReadBoolean();
            state.Resources = ResourcesFrame.Read(r);
            state.Equipment = ApiInventory.Read(r, true);
            if (state.Stage == Stage.Mission)
            {
                state.Restoring = r.ReadBoolean();
                if (state.Restoring) return state;
                state.Drones = new DroneFrame[r.Size(128)];
                for (int i = 0; i < state.Drones.Length; i++) state.Drones[i] = DroneFrame.Read(r);
                state.Collector = CollectorFrame.Read(r, state.Drones);
                state.Profit = r.ReadInt32();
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
                state.Seconds = r.Real(0, 10000000);
                state.MapIdle = r.Range(0, 20);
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
            state.ClockHeld = r.ReadBoolean();
            state.Seconds = r.Real(0, 10000000);
            state.Speed = r.Real(0, 100);
            state.Systems = SystemsFrame.Read(r);
            state.BoardingShip = BoardingFrame.Read(r);
            state.Hazards = HazardFrame.Read(r);
            state.Rooms = new RoomFrame[r.Size(256)];
            for (int i = 0; i < state.Rooms.Length; i++) state.Rooms[i] = RoomFrame.Read(r);
            state.Doors = new DoorFrame[r.Size(512)];
            for (int i = 0; i < state.Doors.Length; i++) state.Doors[i] = DoorFrame.Read(r, !state.Started);
            state.Devices = new DeviceFrame[r.Size(4096)];
            for (int i = 0; i < state.Devices.Length; i++) state.Devices[i] = DeviceFrame.Read(r);
            state.HurtEnemy = r.ReadBoolean();
            state.Enemies = new EnemyFrame[r.Size(4096)];
            for (int i = 0; i < state.Enemies.Length; i++) state.Enemies[i] = EnemyFrame.Read(r);
            int size = r.Range(1, Protocol.MaxWorld);
            var bytes = r.ReadBytes(size);
            if (bytes.Length != size) throw new EndOfStreamException();
            state.Continuation = MissionCheckpoint.FromBytes(bytes);
            if (state.Continuation.Parts != Recovery || state.Continuation.SystemId != state.SystemId ||
                state.Continuation.ShipId != state.Dock || state.Continuation.Galaxy != state.Galaxy)
                throw new InvalidDataException("Mission continuation belongs to another location.");
            return state;
        }
    }
}
