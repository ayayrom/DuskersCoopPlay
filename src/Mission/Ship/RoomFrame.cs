using System;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal partial struct RoomFrame
    {
        [Flags]
        enum State
        {
            Known = 1, Explored = 2, ScanBlink = 4, Scanned = 8, OnMap = 16, Powered = 32,
            NoScanner = 64, NoMotion = 128, Vacuum = 256, Puncture = 512, LosingAir = 1024, RestoringAir = 2048,
            Warning = 4096, Filling = 8192, Radiation = 16384, Venting = 32768, Pending = 65536,
            Decontaminating = 131072, Possible = 262144, Likely = 524288, Boarding = 1048576,
            InitialExposure = 2097152, PendingVent = 4194304, ExposedRadiation = 8388608, Creak = 16777216,
            Entered = 1 << 25, PressureOverlay = 1 << 26, RadiationOverlay = 1 << 27,
            PressureBlink = 1 << 28, RadiationBlink = 1 << 29, Schematic = 1 << 30
        }
        public Vector3 Center;
        public bool Boarding => Has(State.Boarding);
        State state;
        string label;
        SensorFrame motion;
        BlinkFrame mapping, decompression, contamination;
        Tint tint;
        int airlock;
        float factor;
        // The same timer fields are read or restored for every room on every tick.
        static readonly AccessTools.FieldRef<Room, float>[] clocks = Array.ConvertAll(new[] {
            "preNaturalRadiationTimer", "mothershipCreakTimer", "destructionTimer", "destructionTime", "destructionAttackTimer",
            "destructionComtaminationTimer", "timerExposureEvents", "timerDecontaminateEvents"
        }, name => AccessTools.FieldRefAccess<Room, float>(name));
        static readonly AccessTools.FieldRef<Room, bool> falseAlarm = AccessTools.FieldRefAccess<Room, bool>("willNaturalRadiationFail");
        static readonly AccessTools.FieldRef<Room, bool> initial = AccessTools.FieldRefAccess<Room, bool>("isInInitialExposure");
        static readonly AccessTools.FieldRef<Room, bool> vent = AccessTools.FieldRefAccess<Room, bool>("isPendingRadiationVenting");
        static readonly AccessTools.FieldRef<Room, bool> exposed = AccessTools.FieldRefAccess<Room, bool>("isRadiatedDueToExposure");
        static readonly AccessTools.FieldRef<Room, bool> creak = AccessTools.FieldRefAccess<Room, bool>("isPendingMothershipCreak");
        float[] timers;
        bool warningFails;
        static readonly AccessTools.FieldRef<Room, ColorBlinkManager> pressure =
            AccessTools.FieldRefAccess<Room, ColorBlinkManager>("_blinkManagerPressureLayer");
        static readonly AccessTools.FieldRef<Room, ColorBlinkManager> radiation =
            AccessTools.FieldRefAccess<Room, ColorBlinkManager>("_blinkManagerRadiationLayer");
        static readonly System.Reflection.MethodInfo baseColor = AccessTools.Method(typeof(Room), "GetBaseColor");
        static readonly AccessTools.FieldRef<Room, bool> pressureLayer = AccessTools.FieldRefAccess<Room, bool>("isEnvPressureStatusPlaneActive");
        static readonly AccessTools.FieldRef<Room, bool> radiationLayer = AccessTools.FieldRefAccess<Room, bool>("isEnvRadiationStatusPlaneActive");
        static readonly AccessTools.FieldRef<Room, float> source = AccessTools.FieldRefAccess<Room, float>("radiationSourceFactor");
        bool flagged;
        int edgeCount;
        byte[] edges;
        bool Has(State flag) => (state & flag) != 0;

        public static void Write(BinaryWriter w, RoomHandle room)
        {
            var d = room.Native;
            // Native validates membership in the current mission. Read the flags from
            // that room for this frame instead of repeating the scene lookup for each flag.
            var bits = (d.hasBeenDiscovered ? State.Known : 0) | (d.isExplored ? State.Explored : 0) |
                (d.isScanned ? State.Scanned : 0) |
                (d.onSchematic ? State.OnMap : 0) | (d.isPowered ? State.Powered : 0) |
                (d.scannerBroken ? State.NoScanner : 0) | (d.motionBroken ? State.NoMotion : 0) |
                (d.IsDepressurized ? State.Vacuum : 0) | (d.IsPunctured ? State.Puncture : 0) |
                (d.IsPendingDepressure ? State.LosingAir : 0) | (d.IsPendingPressurize ? State.RestoringAir : 0) |
                (d.IsInPreNaturalRadiationState ? State.Warning : 0) | (d.IsFillingWithRadiation ? State.Filling : 0) |
                (d.IsRadiated ? State.Radiation : 0) | (d.IsVentingRadiation ? State.Venting : 0) |
                (d.IsPendingDecontaminate ? State.Pending : 0) | (d.IsDecontaminating ? State.Decontaminating : 0) |
                (d.RadiationPossible ? State.Possible : 0) | (d.RadiationLikely ? State.Likely : 0) |
                (initial(d) ? State.InitialExposure : 0) | (vent(d) ? State.PendingVent : 0) |
                (exposed(d) ? State.ExposedRadiation : 0) | (creak(d) ? State.Creak : 0) |
                (d.hasDroneEverEnteredRoom ? State.Entered : 0) |
                (pressureLayer(d) ? State.PressureOverlay : 0) | (radiationLayer(d) ? State.RadiationOverlay : 0) |
                (pressure(d).IsActive ? State.PressureBlink : 0) | (radiation(d).IsActive ? State.RadiationBlink : 0) |
                (GlobalSettings.cameraMode == CameraMode.Schematic ? State.Schematic : 0) |
                (d.isScanning && scan(d).IsActive ? State.ScanBlink : 0) |
                (d.boardingVessel ? State.Boarding : 0);
            var center = room.Center;
            w.Write(center.x);
            w.Write(center.y);
            w.Text(d.LabelSimple);
            w.Write((int)bits);
            SensorFrame.Write(w, room);
            w.Write(d.openAirlock == null ? -1 : FrameIndex<Corridor>.Find(DungeonManager.Instance.corridors, d.openAirlock));
            w.Write(source(d));
            w.Write(d.isFlagged);
            w.Write(falseAlarm(d));
            foreach (var field in clocks) w.Write(field(d));
            WriteLights(w, d, bits);
            RoomEdges.Write(w, d);
        }

        public static RoomFrame Read(BinaryReader r)
        {
            var frame = new RoomFrame {
                Center = new Vector3(r.Real(), r.Real(), 0), label = r.GameName(24),
                state = (State)r.Range(0), motion = SensorFrame.Read(r),
                airlock = r.Range(-1, 511), factor = r.Real(), flagged = r.ReadBoolean(),
                warningFails = r.ReadBoolean(), timers = Array.ConvertAll(clocks, field => r.Real(-10000000, 10000000))
            };
            frame.ReadLights(r);
            frame.edges = RoomEdges.Read(r, out frame.edgeCount);
            return frame;
        }

        public bool Matches(RoomHandle room)
        {
            var d = room.Native;
            return d.IsPunctured == Has(State.Puncture) && d.IsDepressurized == Has(State.Vacuum) &&
                d.IsRadiated == Has(State.Radiation) && d.scannerBroken == Has(State.NoScanner) &&
                d.motionBroken == Has(State.NoMotion);
        }

        public void Apply(RoomHandle room)
        {
            var d = room.Native;
            if (Has(State.Known) && !d.hasBeenDiscovered) room.Discover();
            if (d.isExplored != Has(State.Explored)) room.SetExplored(Has(State.Explored));
            if (d.isPowered != Has(State.Powered)) room.SetPower(Has(State.Powered));
            RoomEdges.Apply(d, edgeCount, edges);
            if (d.onSchematic != Has(State.OnMap))
            {
                if (Has(State.OnMap)) d.ExternallyMarkAsOnSchematic();
                else Authority.Set(d, "onSchematic", false);
            }
            if (!Has(State.Known) && d.hasBeenDiscovered) Authority.Set(d, "hasBeenDiscovered", false);
            if (d.hasDroneEverEnteredRoom != Has(State.Entered)) Authority.Set(d, "hasDroneEverEnteredRoom", Has(State.Entered));
            if (d.isScanned != Has(State.Scanned))
            {
                if (Has(State.Scanned)) d.scan(false);
                if (d.isScanned != Has(State.Scanned)) Authority.Set(d, "isScanned", Has(State.Scanned));
                d.RefreshCameraView();
            }
            if (!string.IsNullOrEmpty(label) && d.LabelSimple != label)
            {
                d.Label = d.LabelSimple = label;
                if (d.labelTextObject != null) d.labelTextObject.text = label;
            }
            d.scannerBroken = Has(State.NoScanner);
            d.motionBroken = Has(State.NoMotion);
            motion.Apply(room);
            if (d.isFlagged != flagged) d.ToggleRoomFlag();
            ApplyEnvironment(d);
        }

        void ApplyEnvironment(Room d)
        {
            var doors = DungeonManager.Instance.corridors;
            if (airlock >= doors.Length) throw new InvalidDataException("Unknown pressure source.");
            initial(d) = Has(State.InitialExposure);
            vent(d) = Has(State.PendingVent);
            exposed(d) = Has(State.ExposedRadiation);
            creak(d) = Has(State.Creak);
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
                refresh = true;
            }
            // Initial exposure flashes only briefly even if the vacuum lasts.
            // A radiation warning can also precede a leak or be a false alarm.
            if (pressure(d).IsActive != Has(State.PressureBlink))
            {
                if (Has(State.PressureBlink)) pressure(d).Start(d.DecompressedColorOn, d.DecompressedColorOff, 0.2f, false);
                else pressure(d).Stop();
                refresh = true;
            }
            source(d) = factor;
            if (d.IsInPreNaturalRadiationState != Has(State.Warning) || d.IsRadiated != Has(State.Radiation) ||
                d.IsFillingWithRadiation != Has(State.Filling) || d.IsVentingRadiation != Has(State.Venting) ||
                radiation(d).IsActive != Has(State.RadiationBlink))
            {
                Authority.Set(d, "IsInPreNaturalRadiationState", Has(State.Warning));
                Authority.Set(d, "IsRadiated", Has(State.Radiation));
                Authority.Set(d, "IsFillingWithRadiation", Has(State.Filling));
                Authority.Set(d, "IsVentingRadiation", Has(State.Venting));
                if (!Has(State.RadiationBlink)) radiation(d).Stop();
                else if (d.IsVentingRadiation)
                    radiation(d).Start((Color)baseColor.Invoke(d, null), d.SchematicViewExploredDestroyedMtl.color, 0.2f);
                else radiation(d).Start(d.IrradiatedColorOn, d.IrradiatedColorOff, 0.2f, false);
                refresh = true;
            }
            falseAlarm(d) = warningFails;
            for (int i = 0; i < clocks.Length; i++) clocks[i](d) = timers[i];
            if (refresh)
            {
                d.SetSchematicViewMaterial();
                d.RefreshCameraView();
            }
            RenderLights(d);
            // Native hazard completion clears the planes separately. In a
            // scanned room SetSchematicViewMaterial can leave the old ones on.
            SetOverlay(d.SVEnvPressureStatusLayer, ref pressureLayer(d), Has(State.PressureOverlay));
            SetOverlay(d.SVEnvRadiationStatusLayer, ref radiationLayer(d), Has(State.RadiationOverlay));
        }

        static void SetOverlay(GameObject layer, ref bool active, bool show)
        {
            if (active == show) return;
            active = show;
            if (layer != null) layer.GetComponent<Renderer>().enabled = show && GlobalSettings.cameraMode == CameraMode.Schematic;
        }
    }
}
