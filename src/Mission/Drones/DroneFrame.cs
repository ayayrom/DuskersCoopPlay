using System;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed partial class DroneFrame
    {
        public int Id, Number, Room, Corridor, TowDrone, TowDevice, Slots;
        public string Name;
        public Vector3 Position;
        Vector3 direction;
        float rawSpeed;
        public Vector3 Velocity => direction * rawSpeed;
        public float Restore, Duration, Fuse, Snare, SlimeDamage;
        float nextLoss, nextWarning, minimum, maximum;
        public float Angle, Health, Maximum, MaxSpeed, Stun, Time, Veer, PermanentVeer;
        public bool Dead, Disabled, Salvage, Repairable, Towable, Space, Disconnected, Hidden, LostSignal;
        public bool Pumping, Gathering;
        bool pulled, visible, ignored, microphone, micWaiting, cameraFailed;
        float micTimer, fuelNotice;
        CameraStatic interference;
        static readonly AccessTools.FieldRef<Drone, float> micDelay = AccessTools.FieldRefAccess<Drone, float>("timerDelayUntilNextMicSound");
        static readonly AccessTools.FieldRef<Drone, bool> micWait = AccessTools.FieldRefAccess<Drone, bool>("isDelayUntilNextMicSound");
        Discovery discovery;
        static readonly System.Reflection.FieldInfo visibility = AccessTools.Field(typeof(Drone), "_isVisible");
        Vector3 pullTarget, pullStep;
        int pullDoor;
        float pullDistance;
        static readonly System.Reflection.FieldInfo target = AccessTools.Field(typeof(Drone), "pulledDestPoint");
        static readonly System.Reflection.FieldInfo step = AccessTools.Field(typeof(Drone), "distPerFrame");
        static readonly System.Reflection.FieldInfo distance = AccessTools.Field(typeof(Drone), "remainingDistToDestPoint");
        public RouteFrame Route;
        public bool Automatic => Route != null;
        public EquipmentState[] Gear;
        internal QueuedOrder.Pending[] Pending;

        static readonly AccessTools.FieldRef<Drone, bool> armed = AccessTools.FieldRefAccess<Drone, bool>("isInSelfDestructMode");
        static readonly AccessTools.FieldRef<Drone, float> timer = AccessTools.FieldRefAccess<Drone, float>("_selfDestructTimer");
        static readonly AccessTools.FieldRef<Drone, int> announced = AccessTools.FieldRefAccess<Drone, int>("timerIntPrev");
        int lastCountdown;
        static readonly AccessTools.FieldRef<Drone, float> snare = AccessTools.FieldRefAccess<Drone, float>("_slimeSnareTimer");
        static readonly AccessTools.FieldRef<Drone, float> damageWarning = AccessTools.FieldRefAccess<Drone, float>("damageWarningTimer");
        float damageDelay;
        Vector3 stunnedAt;
        static readonly AccessTools.FieldRef<Drone, Vector3> force = AccessTools.FieldRefAccess<Drone, Vector3>("_directionalForce");
        static readonly AccessTools.FieldRef<Drone, float> coast = AccessTools.FieldRefAccess<Drone, float>("_directionalBrakesDelayTimer");
        Vector3 knockback;
        float brakeDelay;
        internal bool KnockedBack => knockback.sqrMagnitude > 0.000001f;

        internal static float DestructTime(Drone d) => armed(d) ? timer(d) : 0;

        static readonly AccessTools.FieldRef<Drone, Vector3> heading =
            AccessTools.FieldRefAccess<Drone, Vector3>("_heading");
        static readonly System.Reflection.FieldInfo hidden = AccessTools.Field(typeof(Drone), "_isHidden");

        public static void Write(BinaryWriter w, Drone d, bool salvage)
        {
            var dungeon = DungeonManager.Instance;
            w.Write(salvage);
            w.Write(d.InternalID);
            w.Write(d.DroneNumber);
            w.Text(d.DroneName);
            w.Write(d.CurrentRoom == null ? -1 : FrameIndex<Room>.Find(dungeon.rooms, d.CurrentRoom));
            w.Write(d.CurrentCorridor == null ? -1 : FrameIndex<Corridor>.Find(dungeon.corridors, d.CurrentCorridor));
            var position = d.Position;
            w.Write(position.x);
            w.Write(position.y);
            w.Write(d.transform.eulerAngles.z);
            // Heading can differ from the rendered angle during a turn. A
            // parked drone also keeps its heading, even at zero velocity.
            Vector3 axis = heading(d);
            w.Write(axis.x);
            w.Write(axis.y);
            w.Write(axis.z);
            w.Write(d.CurrentRawSpeed);
            w.Write(d.CurrentMaxSpeed);
            w.Write(d.CurrentHitPoints);
            w.Write(d.TotalHitpoints);
            w.Write(d.IsDead);
            w.Write(d.IsDisabledButAlive);
            w.Write(d.CanBeFullyRepaired);
            w.Write(d.CanBeTowed);
            w.Write(d.IsInSpace);
            w.Write(d.IsVisible);
            w.Write(d.ignoreOnExit);
            Discovery.Write(w, d.Found, d.WasScanned);
            w.Write(d.InterfaceDisconnected);
            w.Write(d.isMicGlitching);
            w.Write(micWait(d));
            w.Write(micDelay(d));
            CameraStatic.Write(w, d);
            w.Write(d.VideoSignalLost);
            w.Write(CrewMember.CameraFailed(d));
            w.Write(d.TimeOfNextVideoRestore);
            w.Write(d.TimeOfNextVideoLoss);
            w.Write(d.TimeOfNextWarningVideoLoss);
            w.Write(d.TimeTilNextFailMin);
            w.Write(d.TimeTilNextFailMax);
            w.Write(d.VideoLossDuration);
            w.Write(d.TimeInMission);
            w.Write(d.TraitVeer);
            w.Write(d.TraitPermVeer);
            w.Write(d.IsStunned ? d.TimeStunned : 0);
            if (d.IsStunned && d.TimeStunned > 0)
            {
                w.Write(d.StunPosition.x);
                w.Write(d.StunPosition.y);
                w.Write(d.StunPosition.z);
            }
            WriteStealth(w, d);
            WriteLight(w, d);
            w.Write(damageWarning(d));
            var impulse = force(d);
            bool pushed = impulse.sqrMagnitude > 0.000001f;
            w.Write(pushed);
            if (pushed)
            {
                w.Write(impulse.x);
                w.Write(impulse.y);
                w.Write(impulse.z);
                w.Write(Mathf.Max(0, coast(d)));
            }
            w.Write(DestructTime(d));
            if (DestructTime(d) > 0) w.Write((byte)announced(d));
            w.Write(Mathf.Max(0, snare(d)));
            w.Write(d.SlimeDamageTimer);
            w.Write(d.isPumpingFuel);
            if (d.isPumpingFuel) w.Write(d.timerLastPumpingFuelNotification);
            w.Write(d.isGatheringLoot);
            WriteDrive(w, d);
            RouteFrame.Write(w, d.brain);
            w.Write((d.ItemBeingTowed as Drone)?.DroneNumber ?? 0);
            w.Write((d.ItemBeingTowed as ShipUpgradeInGameObject)?.ThisUpgrade?.Id ?? -1);
            w.Write(d.NumberOfUpgradeSlots);
            EquipmentState.WriteSlots(w, d, true);
            if (salvage) WriteWreck(w, d);
            else QueuedOrder.Write(w, d);
            w.Write(d.isBeingPulledOut);
            if (d.isBeingPulledOut)
            {
                var point = (Vector3)target.GetValue(d);
                var movement = (Vector3)step.GetValue(d);
                w.Write(point.x); w.Write(point.y); w.Write(point.z);
                w.Write(movement.x); w.Write(movement.y); w.Write(movement.z);
                w.Write((float)distance.GetValue(d));
                w.Write(FrameIndex<Corridor>.Find(dungeon.corridors, d.airlockSuckingOut));
            }
        }

        public static DroneFrame Read(BinaryReader r)
        {
            bool salvage = r.ReadBoolean();
            var frame = new DroneFrame {
                Salvage = salvage, Id = r.ReadInt32(), Number = r.Range(1, salvage ? 1024 : 4), Name = r.GameName(40),
                Room = r.Range(-1, 255), Corridor = r.Range(-1, 511),
                Position = new Vector3(r.Real(), r.Real(), 0), Angle = r.Real(-360, 360),
                direction = new Vector3(r.Real(-1.001f, 1.001f), r.Real(-1.001f, 1.001f), r.Real(-1.001f, 1.001f)),
                rawSpeed = r.Real(0, 100000), MaxSpeed = r.Real(),
                Health = r.Real(), Maximum = r.Real(), Dead = r.ReadBoolean(), Disabled = r.ReadBoolean(),
                Repairable = r.ReadBoolean(), Towable = r.ReadBoolean(), Space = r.ReadBoolean(),
                visible = r.ReadBoolean(), ignored = r.ReadBoolean(), discovery = Discovery.Read(r),
                Disconnected = r.ReadBoolean(), microphone = r.ReadBoolean(),
                micWaiting = r.ReadBoolean(), micTimer = r.Real(), interference = CameraStatic.Read(r),
                LostSignal = r.ReadBoolean(), cameraFailed = r.ReadBoolean(),
                Restore = r.Real(-1, 100000000), nextLoss = r.Real(-100000, 100000000),
                nextWarning = r.Real(-100000, 100000000), minimum = r.Real(), maximum = r.Real(), Duration = r.Real(),
                Time = r.Real(-1, 100000000), Veer = r.Real(), PermanentVeer = r.Real(),
                Stun = r.Real()
            };
            if (frame.Stun > 0) frame.stunnedAt = new Vector3(r.Real(), r.Real(), r.Real());
            frame.ReadStealth(r);
            frame.ReadLight(r);
            frame.damageDelay = r.Real();
            if (r.ReadBoolean())
            {
                frame.knockback = new Vector3(r.Real(), r.Real(), r.Real());
                frame.brakeDelay = r.Real(0, 1);
            }
            frame.Fuse = r.Real(0, 60);
            if (frame.Fuse > 0)
            {
                frame.lastCountdown = r.ReadByte();
                if (frame.lastCountdown > 60) throw new InvalidDataException("Invalid self-destruct countdown.");
            }
            frame.Snare = r.Real(0);
            frame.SlimeDamage = r.Real();
            frame.Pumping = r.ReadBoolean();
            if (frame.Pumping) frame.fuelNotice = r.Real(0, 1);
            frame.Gathering = r.ReadBoolean();
            frame.ReadDrive(r);
            frame.Route = RouteFrame.Read(r);
            frame.TowDrone = r.Range(0, 1024);
            frame.TowDevice = r.Range(-1);
            frame.Slots = r.Range(0, 4);
            frame.Gear = EquipmentState.ReadSlots(r, true);
            if (salvage) frame.ReadWreck(r);
            else frame.Pending = QueuedOrder.Read(r, frame.Number);
            frame.pulled = r.ReadBoolean();
            if (frame.pulled)
            {
                frame.pullTarget = new Vector3(r.Real(), r.Real(), r.Real());
                frame.pullStep = new Vector3(r.Real(-1, 1), r.Real(-1, 1), r.Real(-1, 1));
                frame.pullDistance = r.Real(0);
                frame.pullDoor = r.Range(-1, 511);
            }
            if (frame.TowDrone == frame.Number || frame.TowDevice >= 0 && frame.TowDrone != 0)
                throw new InvalidDataException("Invalid tow target.");
            return frame;
        }

        public bool Matches(Drone d)
        {
            if (d == null || d.InternalID != Id || d.DroneNumber != Number || d.IsDead != Dead ||
                Mathf.Abs(d.CurrentHitPoints - Health) > 0.1f || (d.Position - Position).sqrMagnitude > 2.25f) return false;
            foreach (var entry in Gear)
                if (d.Upgrades.Count <= entry.Slot || !entry.Matches(d.Upgrades[entry.Slot])) return false;
            return true;
        }

        public void Apply(Drone d)
        {
            var dungeon = DungeonManager.Instance;
            if (Room >= dungeon.rooms.Length || Corridor >= dungeon.corridors.Length)
                throw new InvalidDataException("Unknown drone location.");
            var room = Room < 0 ? null : dungeon.rooms[Room];
            if (d.CurrentRoom != room) d.CurrentRoom = room;
            d.CurrentCorridor = Corridor < 0 ? null : dungeon.corridors[Corridor];
            if (pulled)
            {
                if (pullDoor >= dungeon.corridors.Length) throw new InvalidDataException("Unknown ejection door.");
                d.airlockSuckingOut = pullDoor < 0 ? null : dungeon.corridors[pullDoor];
                if (!d.isBeingPulledOut) d.PullOutOfRoom(pullTarget, d.airlockSuckingOut);
                target.SetValue(d, pullTarget);
                step.SetValue(d, pullStep);
                distance.SetValue(d, pullDistance);
            }
            else if (d.isBeingPulledOut) d.CancelSuckOutOfRoom();
            if (d.DroneName != Name) d.DroneName = Name;
            if (Salvage) d.InternalID = Id;
            if (Maximum > 0 && d.TotalHitpoints != Maximum) d.OverrideTotalHitpoints(Maximum);
            if (!Salvage && Dead != d.IsDead)
            {
                var drone = World.FindDrone(Number);
                if (Dead)
                {
                    // DroneHandle.Disable always creates a repairable wreck.
                    // Preserve the host's actual outcome, including its visuals.
                    drone?.CancelMovement();
                    d.IsDisabledButAlive = Disabled;
                    d.Kill(Repairable, false);
                }
                else if (Health > 0) drone?.Revive(Health);
            }
            if (d.IsDead != Dead) d.OverrideIsDead(Dead);
            if (d.CurrentHitPoints != Health) d.OverrideCurrentHitpoints(Health);
            d.IsDisabledButAlive = Disabled;
            d.CanBeFullyRepaired = Repairable;
            d.CanBeTowed = Towable;
            if (Space != d.IsInSpace)
                AccessTools.PropertySetter(typeof(Drone), "IsInSpace").Invoke(d, new object[] { Space });
            if (visible != d.IsVisible) visibility.SetValue(d, visible);
            d.ignoreOnExit = ignored;
            discovery.Apply(d);
            damageWarning(d) = damageDelay;
            d.InterfaceDisconnected = Disconnected;
            bool traveling = Has(Drive.Passenger);
            if (traveling != d.IsUnderShipControl)
            {
                if (d.droneUIObject == null) Authority.Set(d, "IsUnderShipControl", traveling);
                else if (traveling) d.BeginMoveWithBoardingVessel();
                else d.EndMoveWithBoardingVessel();
            }
            if (d.isMicGlitching != microphone) Authority.Set(d, "isMicGlitching", microphone);
            micWait(d) = micWaiting;
            micDelay(d) = micTimer;
            d.TimeOfNextVideoRestore = Restore;
            d.TimeOfNextVideoLoss = nextLoss;
            d.TimeOfNextWarningVideoLoss = nextWarning;
            d.TimeTilNextFailMin = minimum;
            d.TimeTilNextFailMax = maximum;
            d.VideoLossDuration = Duration;
            if (d.VideoSignalLost != LostSignal) d.VideoSignalLost = LostSignal;
            CrewMember.CameraFailed(d, cameraFailed);
            interference.Apply(d);
            d.TimeInMission = Time;
            d.TraitVeer = Veer;
            d.TraitPermVeer = PermanentVeer;
            if (!Dead && Stun > 0 && !d.IsStunned) d.Stun(Stun, Stun);
            if (Stun <= 0 && d.IsStunned) d.ClearStun();
            if (Stun > 0 && d.IsStunned && d.TimeStunned != Stun) Authority.Set(d, "TimeStunned", Stun);
            if (Stun > 0 && d.IsStunned && d.StunPosition != stunnedAt) Authority.Set(d, "StunPosition", stunnedAt);
            armed(d) = Fuse > 0;
            timer(d) = Fuse;
            // A transfer on a whole second must neither skip nor repeat the warning.
            announced(d) = lastCountdown;
            if ((snare(d) > 0) != (Snare > 0))
            {
                if (Snare > 0) d.ApplySlimeSnare();
                else d.RemoveSpeedModifier("slime");
            }
            snare(d) = Snare;
            d.SlimeDamageTimer = SlimeDamage;
            d.isPumpingFuel = Pumping;
            d.timerLastPumpingFuelNotification = fuelNotice;
            d.isGatheringLoot = Gathering;
            d.NumberOfUpgradeSlots = Slots;
            ApplyEquipment(d);
            ApplyStealth(d);
            ApplyLight(d);
            // Knockback moves the collider even with steering blocked. Only
            // a promoted host should integrate the remaining force locally.
            if (GameSync.Rebuilding)
            {
                force(d) = knockback;
                coast(d) = brakeDelay;
            }
            // Both native name panels keep the automatic marker after arrival,
            // even when the brain is idle and a player occupies the pilot seat.
            ApplyDrive(d);
            if (!Salvage) EquipmentSounds(d);
        }

        void ApplyVelocity(Drone d)
        {
            d.CurrentMaxSpeed = MaxSpeed;
            d.CurrentRawSpeed = rawSpeed;
            heading(d) = direction;
            if (d.IsBraking != Has(Drive.Braking)) Authority.Set(d, "IsBraking", Has(Drive.Braking));
            ApplyMovement(d);
        }

        internal void ApplyMovement(Drone d)
        {
            d.isMoving = Has(Drive.Moving);
            if (d.HasMoved != Has(Drive.Moved)) Authority.Set(d, "HasMoved", Has(Drive.Moved));
            d.isMovingForwardBack = Has(Drive.Thrust);
            backwards(d) = Has(Drive.Reverse);
            turning(d) = Has(Drive.Turning);
        }

        void ApplyEquipment(Drone d)
        {
            int mask = 0;
            foreach (var entry in Gear) mask |= 1 << entry.Slot;
            for (int i = 0; i < d.Upgrades.Count; i++)
                if (d.Upgrades[i] != null && (mask & 1 << i) == 0) d.RemoveDroneUpgrade(i, false);
            foreach (var entry in Gear)
            {
                while (d.Upgrades.Count <= entry.Slot) d.Upgrades.Add(null);
                var item = d.Upgrades[entry.Slot];
                if (item == null || item.Id != entry.Id || item.Definition.Type != entry.DroneType)
                {
                    if (item != null) d.RemoveDroneUpgrade(entry.Slot, false);
                    item = (BaseDroneUpgrade)entry.Create();
                    d.AddDroneUpgrade(entry.Slot, item);
                }
                entry.Apply(item);
                entry.ApplyTimers(item);
            }
        }

        public void ApplyTow(Drone d)
        {
            var manager = DroneManager.Instance;
            ITowItem item = null;
            if (TowDrone > 0)
                item = manager.dronesList.Find(x => x != null && x.DroneNumber == TowDrone) ??
                    manager.LootableDronesList.Find(x => x != null && x.DroneNumber == TowDrone);
            else if (TowDevice >= 0)
                item = DungeonManager.Instance.ShipUpgrades.Find(x => x != null && x.ThisUpgrade?.Id == TowDevice);
            EquipmentState.SetTow(d, item);
            if (d.ItemBeingTowed == item) return;
            if (d.ItemBeingTowed != null)
            {
                d.ItemBeingTowed.IsBeingTowed = false;
                d.EndTowItem();
            }
            if (item == null) return;
            item.IsBeingTowed = true;
            d.BeginTowItem(item);
        }
    }
}
