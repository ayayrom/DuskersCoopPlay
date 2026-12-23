using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    internal enum Danger { Asteroid, Seal, Radiation, Flooding, Venting, Pressure, Cleanup, Signal, Vacuum, Breach,
        Contamination, SelfDestruct, CloseDisabled, DoorFailure }

    // Deadlines use the same simulation clock as the enclosing world frame.
    // Records are replaced atomically, so recovery cannot restart a local timer.
    internal struct ActiveHazard
    {
        public Danger Kind;
        public string Location;
        public float Until;
        public float Remaining(float now) => Math.Max(0, Until - now);
        public string Describe(float now) => Kind + "  " + Location +
            (Until == 0 ? "" : "  " + Remaining(now).ToString("0.0") + "s");
    }

    internal sealed class HazardFrame
    {
        static readonly FieldInfo groups = AccessTools.Field(typeof(AsteroidEvent), "asteroidGroupList");
        static readonly FieldInfo seals = AccessTools.Field(typeof(AirlockSealFailEvent), "processingAirlocks");
        static readonly FieldInfo warning = AccessTools.Field(typeof(Room), "preNaturalRadiationTimer");
        static readonly FieldInfo exposure = AccessTools.Field(typeof(Room), "timerExposureEvents");
        static readonly FieldInfo cleanup = AccessTools.Field(typeof(Room), "timerDecontaminateEvents");
        static readonly FieldInfo filling = AccessTools.Field(typeof(Room), "destructionTimer");
        static readonly FieldInfo fillDuration = AccessTools.Field(typeof(Room), "destructionTime");
        EventSchedule schedule;
        static readonly ActiveHazard[] empty = new ActiveHazard[0];
        internal static ActiveHazard[] Active { get; private set; } = empty;
        internal static void Clear() => Active = empty;
        ActiveHazard[] records;
        internal static bool CloseDisabled => GlobalSettings.CrippledCommandList?.Contains("close") == true;
        bool lost, pending, shown, temporary;
        float timer, restore, duration, elapsed, loss, warnAt;

        static T Get<T>(object item, string property) =>
            (T)AccessTools.Property(item.GetType(), property).GetValue(item, null);

        static ActiveHazard[] Capture(DungeonInfo ship, RoomHandle[] rooms)
        {
            var list = new List<ActiveHazard>();
            float now = MissionControl.Seconds;
            void Add(Danger kind, string location, float seconds = 0)
            {
                list.Add(new ActiveHazard { Kind = kind, Location = location,
                    Until = seconds > 0 ? now + seconds : 0 });
            }
            foreach (var hazard in Hazards.NativeEvents)
            {
                if (hazard is AsteroidEvent && groups.GetValue(hazard) is IEnumerable asteroids)
                    foreach (var group in asteroids)
                    {
                        var targets = Get<List<Room>>(group, "potRoomList");
                        var probabilities = Get<List<float>>(group, "potPerList");
                        var names = new List<string>();
                        for (int i = 0; i < targets.Count; i++)
                        {
                            var room = targets[i];
                            if (room == null || room.boardingVessel && BoardingShip.Instance.CurrentAirlock !=
                                Get<Corridor>(group, "dockedCorridor")) continue;
                            names.Add(room.LabelSimple + " " + probabilities[i].ToString("P0"));
                        }
                        Add(Danger.Asteroid, string.Join(", ", names.ToArray()), Get<float>(group, "timerIncomming"));
                    }
                if (hazard is AirlockSealFailEvent && seals.GetValue(hazard) is IEnumerable locks)
                    foreach (var item in locks)
                    {
                        if (!Get<bool>(item, "isBreaking")) continue;
                        var door = Get<Corridor>(item, "airlock")?.door;
                        Add(Danger.Seal, door != null && door.onSchematic ? door.LabelSimple : "unknown",
                            Get<float>(item, "timerToBreak"));
                    }
            }
            foreach (var room in rooms)
            {
                var flags = room.HazardsNow;
                if (flags == RoomHazard.None) continue;
                var d = room.Native;
                var label = room.IsOnSchematic || room.IsDiscovered ? d.LabelSimple : "unknown";
                if (d.IsInPreNaturalRadiationState) Add(Danger.Radiation, label, (float)warning.GetValue(d));
                if (d.IsFillingWithRadiation) Add(Danger.Flooding, label,
                    room.RadiationFactor > 0 ? ((float)fillDuration.GetValue(d) - (float)filling.GetValue(d)) / room.RadiationFactor : 0);
                else if (d.IsRadiated) Add(Danger.Contamination, label);
                if (d.IsVentingRadiation) Add(Danger.Venting, label, (float)exposure.GetValue(d));
                if (d.IsPendingPressurize || d.IsPendingDepressure) Add(Danger.Pressure, label, (float)exposure.GetValue(d));
                if (d.IsDecontaminating || d.IsPendingDecontaminate) Add(Danger.Cleanup, label, (float)cleanup.GetValue(d));
                if (d.IsPunctured) Add(Danger.Breach, label);
                if (d.IsDepressurized) Add(Danger.Vacuum, label);
            }
            if (CloseDisabled) Add(Danger.CloseDisabled, "Derelict");
            foreach (var door in World.Doors)
                if (DoorFrame.Failing(door.Native, out var delay))
                    Add(Danger.DoorFailure, door.Corridor.onSchematic ? door.Label : "unknown", delay);
            foreach (var drone in DroneManager.Instance.dronesList)
            {
                if (drone == null) continue;
                float fuse = DroneFrame.DestructTime(drone);
                if (fuse > 0) Add(Danger.SelfDestruct, "Drone " + drone.DroneNumber, fuse);
                if (drone.VideoSignalLost)
                    Add(Danger.Signal, "Drone " + drone.DroneNumber, drone.TimeOfNextVideoRestore - drone.TimePassed);
            }
            if (ship.VideoSignalLost || ship.VideoSignalLostWarningShown)
                Add(Danger.Signal, "Ship", (ship.VideoSignalLostWarningShown ?
                    ship.TimeOfNextVideoLoss : ship.TimeOfNextVideoRestore) - ship.TimePassed);
            return list.ToArray();
        }

        internal static void Write(BinaryWriter w, DungeonInfo ship, RoomHandle[] rooms)
        {
            EventSchedule.Write(w);
            w.Write(ship.TimeInMission);
            w.Write(ship.TimeOfNextVideoLoss);
            w.Write(ship.TimeOfNextWarningVideoLoss);
            w.Write(ship.VideoSignalLost);
            w.Write(ship.VideoSignalLostWarning);
            w.Write(ship.VideoSignalLostWarningShown);
            w.Write(ship.VideoSignalLostWarningTemp);
            w.Write(ship.TimerVideoSignalLostWarning);
            w.Write(ship.TimeOfNextVideoRestore);
            w.Write(ship.VideoLossDuration);
            Active = Capture(ship, rooms);
            w.Size(Active.Length, 2048);
            foreach (var record in Active)
            {
                w.Write((byte)record.Kind);
                w.Text(record.Location);
                w.Write(record.Until);
            }
        }

        internal static HazardFrame Read(BinaryReader r)
        {
            var frame = new HazardFrame {
                schedule = EventSchedule.Read(r),
                elapsed = r.Real(-1, 100000000), loss = r.Real(-100000, 100000000), warnAt = r.Real(-100000, 100000000),
                lost = r.ReadBoolean(), pending = r.ReadBoolean(), shown = r.ReadBoolean(), temporary = r.ReadBoolean(),
                timer = r.Real(), restore = r.Real(-1, 100000000), duration = r.Real(),
                records = new ActiveHazard[r.Size(2048)]
            };
            for (int i = 0; i < frame.records.Length; i++)
            {
                var kind = (Danger)r.ReadByte();
                if (kind > Danger.DoorFailure) throw new InvalidDataException("Invalid hazard.");
                frame.records[i] = new ActiveHazard { Kind = kind, Location = r.GameName(200), Until = r.Real(0, 100000000) };
            }
            return frame;
        }

        internal void Apply()
        {
            schedule.Apply();
            var ship = GlobalSettings.GameState.ThePlayer.MyShip;
            ship.TimeInMission = elapsed;
            ship.TimeOfNextVideoLoss = loss;
            ship.TimeOfNextWarningVideoLoss = warnAt;
            ship.VideoSignalLostWarning = pending;
            ship.VideoSignalLostWarningShown = shown;
            ship.VideoSignalLostWarningTemp = temporary;
            ship.TimerVideoSignalLostWarning = timer;
            ship.TimeOfNextVideoRestore = restore;
            ship.VideoLossDuration = duration;
            if (ship.VideoSignalLost != lost) ship.VideoSignalLost = lost;
            bool broken = Array.Exists(records, h => h.Kind == Danger.CloseDisabled);
            if (broken && !CloseDisabled)
            {
                if (GlobalSettings.CrippledCommandList == null) GlobalSettings.CrippledCommandList = new List<string>();
                GlobalSettings.CrippledCommandList.Add("close");
            }
            else if (!broken && CloseDisabled) GlobalSettings.CrippledCommandList.RemoveAll(c => c == "close");
            Active = records;
        }
    }
}
