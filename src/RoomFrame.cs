using System;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal struct RoomFrame
    {
        [Flags]
        enum State
        {
            Known = 1, Explored = 2, Visible = 4, Scanned = 8, OnMap = 16, Powered = 32,
            NoScanner = 64, NoMotion = 128, Vacuum = 256, Puncture = 512, LosingAir = 1024, RestoringAir = 2048,
            Warning = 4096, Filling = 8192, Radiation = 16384, Venting = 32768, Pending = 65536,
            Decontaminating = 131072, Possible = 262144, Likely = 524288, Boarding = 1048576
        }
        public Vector3 Center;
        public bool Boarding => Has(State.Boarding);
        State state;
        string label;
        MotionReading motion;
        int airlock;
        float factor;
        static readonly System.Reflection.FieldInfo[] clocks = Array.ConvertAll(new[] {
            "preNaturalRadiationTimer", "destructionTimer", "destructionTime", "destructionAttackTimer",
            "destructionComtaminationTimer", "timerExposureEvents", "timerDecontaminateEvents"
        }, name => AccessTools.Field(typeof(Room), name));
        static readonly System.Reflection.FieldInfo falseAlarm = AccessTools.Field(typeof(Room), "willNaturalRadiationFail");
        float[] timers;
        bool warningFails;
        static readonly System.Reflection.FieldInfo pressure = AccessTools.Field(typeof(Room), "_blinkManagerPressureLayer");
        static readonly System.Reflection.FieldInfo radiation = AccessTools.Field(typeof(Room), "_blinkManagerRadiationLayer");
        static readonly System.Reflection.FieldInfo source = AccessTools.Field(typeof(Room), "radiationSourceFactor");
        static readonly System.Reflection.FieldInfo detected = AccessTools.Field(typeof(AreaSensorVisual), "_enemiesDetected");

        bool flagged;
        bool Has(State flag) => (state & flag) != 0;

        public static void Write(BinaryWriter w, RoomHandle room)
        {
            var d = room.Native;
            var bits = (room.IsDiscovered ? State.Known : 0) | (room.IsExplored ? State.Explored : 0) |
                (room.IsVisible ? State.Visible : 0) | (room.IsScanned ? State.Scanned : 0) |
                (room.IsOnSchematic ? State.OnMap : 0) | (room.IsPowered ? State.Powered : 0) |
                (d.scannerBroken ? State.NoScanner : 0) | (d.motionBroken ? State.NoMotion : 0) |
                (room.IsVacuum ? State.Vacuum : 0) | (room.IsPunctured ? State.Puncture : 0) |
                (d.IsPendingDepressure ? State.LosingAir : 0) | (d.IsPendingPressurize ? State.RestoringAir : 0) |
                (d.IsInPreNaturalRadiationState ? State.Warning : 0) | (d.IsFillingWithRadiation ? State.Filling : 0) |
                (d.IsRadiated ? State.Radiation : 0) | (d.IsVentingRadiation ? State.Venting : 0) |
                (d.IsPendingDecontaminate ? State.Pending : 0) | (d.IsDecontaminating ? State.Decontaminating : 0) |
                (d.RadiationPossible ? State.Possible : 0) | (d.RadiationLikely ? State.Likely : 0) |
                (room.IsBoardingVessel ? State.Boarding : 0);
            w.Write(room.Center.x);
            w.Write(room.Center.y);
            w.Text(d.LabelSimple);
            w.Write((int)bits);
            w.Write((int)room.Motion);
            w.Write(d.openAirlock == null ? -1 : Array.IndexOf(DungeonManager.Instance.corridors, d.openAirlock));
            w.Write(room.RadiationFactor);
            w.Write(d.isFlagged);
            w.Write((bool)falseAlarm.GetValue(d));
            foreach (var field in clocks) w.Write((float)field.GetValue(d));
        }

        public static RoomFrame Read(BinaryReader r) => new RoomFrame {
            Center = new Vector3(r.Real(), r.Real(), 0), label = r.GameName(24),
            state = (State)r.Range(0, (1 << 21) - 1), motion = r.Kind<MotionReading>(),
            airlock = r.Range(-1, 511), factor = r.Real(), flagged = r.ReadBoolean(),
            warningFails = r.ReadBoolean(), timers = Array.ConvertAll(clocks, field => r.Real(-10000000, 10000000))
        };

        public bool Matches(RoomHandle room) => room.IsPunctured == Has(State.Puncture) &&
            room.IsVacuum == Has(State.Vacuum) && room.Native.IsRadiated == Has(State.Radiation) &&
            room.Native.scannerBroken == Has(State.NoScanner) && room.Native.motionBroken == Has(State.NoMotion);

        public void Apply(RoomHandle room)
        {
            var d = room.Native;
            if (Has(State.Known) && !room.IsDiscovered) room.Discover();
            if (room.IsExplored != Has(State.Explored)) room.SetExplored(Has(State.Explored));
            if (room.IsPowered != Has(State.Powered)) room.SetPower(Has(State.Powered));
            if (room.IsOnSchematic != Has(State.OnMap))
            {
                if (Has(State.OnMap)) d.ExternallyMarkAsOnSchematic();
                else Authority.Set(d, "onSchematic", false);
            }
            if (!Has(State.Known) && room.IsDiscovered) Authority.Set(d, "hasBeenDiscovered", false);
            if (d.isScanned != Has(State.Scanned))
            {
                if (Has(State.Scanned)) d.scan(false);
                if (d.isScanned != Has(State.Scanned)) Authority.Set(d, "isScanned", Has(State.Scanned));
                d.RefreshCameraView();
            }
            // A local drone camera must keep the geometry around its own pilot visible.
            if (GlobalSettings.cameraMode == CameraMode.Schematic && room.IsVisible != Has(State.Visible))
                room.SetVisible(Has(State.Visible));
            if (!string.IsNullOrEmpty(label) && d.LabelSimple != label)
            {
                d.Label = d.LabelSimple = label;
                if (d.labelTextObject != null) d.labelTextObject.text = label;
            }
            d.scannerBroken = Has(State.NoScanner);
            d.motionBroken = Has(State.NoMotion);
            if (room.Motion != motion && d.AreaSensorVisual != null)
            {
                var sensor = d.AreaSensorVisual;
                if (sensor.IsEnabled) sensor.ForceDisableRegardlessOfReferenceCount();
                if (motion != MotionReading.Inactive)
                {
                    sensor.Enable(motion == MotionReading.Inconclusive);
                    detected.SetValue(sensor, motion == MotionReading.Detected);
                }
            }
            if (d.isFlagged != flagged) d.ToggleRoomFlag();
            ApplyEnvironment(room);
        }

        void ApplyEnvironment(RoomHandle room)
        {
            var d = room.Native;
            var doors = DungeonManager.Instance.corridors;
            if (airlock >= doors.Length) throw new InvalidDataException("Unknown pressure source.");
            var opening = airlock < 0 ? null : doors[airlock];
            if (opening != d.openAirlock) Authority.Set(d, "openAirlock", opening);
            d.RadiationLikely = Has(State.Likely);
            d.RadiationPossible = Has(State.Possible);
            d.IsPendingDecontaminate = Has(State.Pending);
            d.IsDecontaminating = Has(State.Decontaminating);
            bool refresh = false;
            if (d.IsPunctured != Has(State.Puncture))
            {
                Authority.Set(d, "IsPunctured", Has(State.Puncture));
                refresh = true;
            }
            if (d.IsDepressurized != Has(State.Vacuum) || d.IsPendingDepressure != Has(State.LosingAir) ||
                d.IsPendingPressurize != Has(State.RestoringAir))
            {
                Authority.Set(d, "IsDepressurized", Has(State.Vacuum));
                d.IsPendingDepressure = Has(State.LosingAir);
                d.IsPendingPressurize = Has(State.RestoringAir);
                var blink = (ColorBlinkManager)pressure.GetValue(d);
                if (d.IsDepressurized || d.IsPendingDepressure)
                    blink.Start(d.DecompressedColorOn, d.DecompressedColorOff, 0.2f, false);
                else blink.Stop();
                refresh = true;
            }
            if (room.RadiationFactor != factor) source.SetValue(d, factor);
            if (d.IsInPreNaturalRadiationState != Has(State.Warning) || d.IsRadiated != Has(State.Radiation) ||
                d.IsFillingWithRadiation != Has(State.Filling) || d.IsVentingRadiation != Has(State.Venting))
            {
                Authority.Set(d, "IsInPreNaturalRadiationState", Has(State.Warning));
                Authority.Set(d, "IsRadiated", Has(State.Radiation));
                Authority.Set(d, "IsFillingWithRadiation", Has(State.Filling));
                Authority.Set(d, "IsVentingRadiation", Has(State.Venting));
                var blink = (ColorBlinkManager)radiation.GetValue(d);
                if (d.IsFillingWithRadiation || d.IsVentingRadiation || d.IsInPreNaturalRadiationState)
                    blink.Start(d.IrradiatedColorOn, d.IrradiatedColorOff, 0.2f, false);
                else blink.Stop();
                refresh = true;
            }
            falseAlarm.SetValue(d, warningFails);
            for (int i = 0; i < clocks.Length; i++) clocks[i].SetValue(d, timers[i]);
            if (refresh)
            {
                d.SetSchematicViewMaterial();
                d.RefreshCameraView();
            }
        }
    }
}
