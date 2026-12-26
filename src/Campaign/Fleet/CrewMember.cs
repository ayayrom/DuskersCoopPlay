using System;
using System.IO;

namespace CoopPlay
{
    internal sealed class CrewMember
    {
        public int Id, Number;
        int seed, color, visual, slots, days;
        EngineTypeEnum engine;
        ModificationStorageIdEnum mods;
        string name, view;
        float speed, veer, drift, pitch, health, maximum, time;
        float nextFailure, warning, duration, restore, min, max;
        bool repaired, dead, signal, failed;
        EquipmentState[] upgrades;

        public static void Write(BinaryWriter w, IDrone d)
        {
            w.Write(d.InternalID);
            w.Write(d.DroneNumber);
            w.Text(d.DroneName);
            w.Write(d.DVPSeed);
            w.Text(d.DVPName);
            w.Write(d.CSID);
            w.Write(d.DroneVisualIndex);
            w.Write((int)d.engineType);
            w.Write(d.OriginalSpeed);
            w.Write(d.TraitVeer);
            w.Write(d.TraitPermVeer);
            w.Write(d.TraitPitchOffset);
            w.Write(d.TotalHitpoints);
            w.Write(d.CurrentHitPoints);
            w.Write(d.CanBeFullyRepaired);
            w.Write(d.IsDead);
            w.Write(d.DaysTraveledWhileDead);
            w.Write(d.TimeInMission);
            w.Write(d.VideoSignalLost);
            w.Write(CameraFailed(d));
            w.Write(d.TimeOfNextVideoLoss);
            w.Write(d.TimeOfNextWarningVideoLoss);
            w.Write(d.VideoLossDuration);
            w.Write(d.TimeOfNextVideoRestore);
            w.Write(d.TimeTilNextFailMin);
            w.Write(d.TimeTilNextFailMax);
            w.Write((int)d.AppliedModifications);
            w.Write(d.NumberOfUpgradeSlots);
            EquipmentState.WriteSlots(w, d);
        }

        public static CrewMember Read(BinaryReader r) => new CrewMember
        {
            Id = r.Range(1), Number = r.Range(1, 7), name = r.GameName(40),
            seed = r.ReadInt32(), view = r.GameName(), color = r.Range(-1, 64), visual = r.Range(-1, 64),
            engine = r.Kind<EngineTypeEnum>(), speed = r.Real(0), veer = r.Real(), drift = r.Real(), pitch = r.Real(),
            maximum = r.Real(0), health = r.Real(), repaired = r.ReadBoolean(), dead = r.ReadBoolean(),
            days = r.Range(0), time = r.Real(0, 100000000), signal = r.ReadBoolean(), failed = r.ReadBoolean(),
            nextFailure = r.Real(-1, 100000000), warning = r.Real(-1, 100000000), duration = r.Real(),
            restore = r.Real(-1, 100000000), min = r.Real(), max = r.Real(),
            mods = (ModificationStorageIdEnum)r.ReadInt32(), slots = r.Range(0, 4), upgrades = EquipmentState.ReadSlots(r)
        };

        // A recovered camera remains eligible for RepairDroneVideoMod until
        // the crew pays for it. The live signal can be healthy by then.
        internal static bool CameraFailed(IDrone drone) => drone.InternalID > 0 &&
            UniverseSaveFile.Get("DRONE_" + drone.InternalID, "HASFAILED", false);

        internal static void CameraFailed(IDrone drone, bool value)
        {
            if (drone.InternalID > 0 && CameraFailed(drone) != value)
                UniverseSaveFile.Save("DRONE_" + drone.InternalID, "HASFAILED", value);
        }

        internal static void SaveAppearance(IDrone drone)
        {
            string key = "DRONE_" + drone.InternalID;
            UniverseSaveFile.Save(key, "DRONE_VIS_IDX", drone.DroneVisualIndex);
            UniverseSaveFile.Save(key, "ENG", drone.engineType.ToString());
        }

        public IDrone Restore()
        {
            var drone = new NonVisualDrone {
                InternalID = Id, DroneNumber = Number, DroneName = name, IsVisible = true, DVPSeed = seed, DVPName = view,
                CSID = color, DroneVisualIndex = visual, engineType = engine, OriginalSpeed = speed,
                TraitVeer = veer, TraitPermVeer = drift, TraitPitchOffset = pitch, NumberOfUpgradeSlots = slots,
                CurrentHitPoints = health, CanBeFullyRepaired = repaired, IsDead = dead, AppliedModifications = mods,
                TimeInMission = time, VideoSignalLost = signal, TimeOfNextVideoLoss = nextFailure,
                TimeOfNextWarningVideoLoss = warning, VideoLossDuration = duration, TimeOfNextVideoRestore = restore,
                TimeTilNextFailMin = min, TimeTilNextFailMax = max
            };
            drone.OverrideTotalHitpoints(maximum);
            // Some native properties only save on the second assignment.
            string key = drone.GroupKey;
            UniverseSaveFile.Save(key, "ID", Id);
            UniverseSaveFile.Save(key, "NUM", Number);
            UniverseSaveFile.Save(key, "SPD", speed);
            UniverseSaveFile.Save(key, "HP", health);
            UniverseSaveFile.Save(key, "THP", maximum);
            SaveAppearance(drone);
            CameraFailed(drone, failed);
            UniverseSaveFile.Save(key, "DRONE_APPLIED_MODS", (int)mods);
            drone.Initalize(true);
            drone.DaysTraveledWhileDead = days;
            foreach (var item in upgrades) drone.AddDroneUpgrade(item.Slot, (BaseDroneUpgrade)item.Create());
            return drone;
        }
    }
}
