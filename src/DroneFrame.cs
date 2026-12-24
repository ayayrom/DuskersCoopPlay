using System;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed class DroneFrame
    {
        public int Id, Number, Room, Corridor, TowDrone, TowDevice, Slots;
        public string Name;
        public Vector3 Position, Velocity;
        public float Restore, Duration, Fuse, Snare, SlimeDamage;
        float nextLoss, nextWarning, minimum, maximum;
        public float Angle, Health, Maximum, MaxSpeed, Stun, Time, Veer, PermanentVeer;
        public bool Dead, Disabled, Salvage, Repairable, Towable, Space, Disconnected, Hidden, LostSignal;
        public bool Pumping, Gathering, Moving;
        bool manual, traveling, pulled, visible, ignored, microphone, micWaiting;
        float micTimer;
        static readonly System.Reflection.FieldInfo micDelay = AccessTools.Field(typeof(Drone), "timerDelayUntilNextMicSound");
        static readonly System.Reflection.FieldInfo micWait = AccessTools.Field(typeof(Drone), "isDelayUntilNextMicSound");
        Discovery discovery;
        static readonly System.Reflection.FieldInfo visibility = AccessTools.Field(typeof(Drone), "_isVisible");
        Vector3 pullTarget, pullStep;
        int pullDoor;
        float pullDistance;
        static readonly System.Reflection.FieldInfo target = AccessTools.Field(typeof(Drone), "pulledDestPoint");
        static readonly System.Reflection.FieldInfo step = AccessTools.Field(typeof(Drone), "distPerFrame");
        static readonly System.Reflection.FieldInfo distance = AccessTools.Field(typeof(Drone), "remainingDistToDestPoint");
        public RouteFrame Route;
        ApiRoute itinerary;
        public bool Automatic => Route != null;
        public EquipmentState[] Gear;

        static readonly System.Reflection.FieldInfo armed = AccessTools.Field(typeof(Drone), "isInSelfDestructMode");
        static readonly System.Reflection.FieldInfo timer = AccessTools.Field(typeof(Drone), "_selfDestructTimer");
        static readonly System.Reflection.FieldInfo blink = AccessTools.Field(typeof(Drone), "blinkManager");
        static readonly System.Reflection.FieldInfo snare = AccessTools.Field(typeof(Drone), "_slimeSnareTimer");

        internal static float DestructTime(Drone d) => (bool)armed.GetValue(d) ? (float)timer.GetValue(d) : 0;

        static readonly System.Reflection.FieldInfo heading = AccessTools.Field(typeof(Drone), "_heading");
        static readonly System.Reflection.FieldInfo hidden = AccessTools.Field(typeof(Drone), "_isHidden");

        public static void Write(BinaryWriter w, Drone d, bool salvage)
        {
            var dungeon = DungeonManager.Instance;
            w.Write(salvage);
            w.Write(d.InternalID);
            w.Write(d.DroneNumber);
            w.Text(d.DroneName);
            w.Write(d.CurrentRoom == null ? -1 : Array.IndexOf(dungeon.rooms, d.CurrentRoom));
            w.Write(d.CurrentCorridor == null ? -1 : Array.IndexOf(dungeon.corridors, d.CurrentCorridor));
            w.Write(d.Position.x);
            w.Write(d.Position.y);
            w.Write(d.transform.eulerAngles.z);
            Vector3 v = d.GetVelocityVectorRawNoDelta(d.CurrentRawSpeed);
            w.Write(v.x);
            w.Write(v.y);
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
            w.Write(d.IsHidden);
            w.Write(d.isMicGlitching);
            w.Write((bool)micWait.GetValue(d));
            w.Write((float)micDelay.GetValue(d));
            w.Write(d.VideoSignalLost);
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
            w.Write(DestructTime(d));
            w.Write(Mathf.Max(0, (float)snare.GetValue(d)));
            w.Write(d.SlimeDamageTimer);
            w.Write(d.isPumpingFuel);
            w.Write(d.isGatheringLoot);
            w.Write(d.isMoving);
            w.Write(d.IsUnderPlayerControl);
            w.Write(d.IsUnderShipControl);
            RouteFrame.Write(w, d.brain);
            ApiRoute.Write(w, d);
            w.Write((d.ItemBeingTowed as Drone)?.DroneNumber ?? 0);
            w.Write((d.ItemBeingTowed as ShipUpgradeInGameObject)?.ThisUpgrade?.Id ?? -1);
            w.Write(d.NumberOfUpgradeSlots);
            EquipmentState.WriteSlots(w, d, true);
            w.Write(d.isBeingPulledOut);
            if (d.isBeingPulledOut)
            {
                var point = (Vector3)target.GetValue(d);
                var movement = (Vector3)step.GetValue(d);
                w.Write(point.x); w.Write(point.y); w.Write(point.z);
                w.Write(movement.x); w.Write(movement.y); w.Write(movement.z);
                w.Write((float)distance.GetValue(d));
                w.Write(Array.IndexOf(dungeon.corridors, d.airlockSuckingOut));
            }
        }

        public static DroneFrame Read(BinaryReader r)
        {
            bool salvage = r.ReadBoolean();
            var frame = new DroneFrame {
                Salvage = salvage, Id = r.ReadInt32(), Number = r.Range(1, salvage ? 1024 : 4), Name = r.GameName(40),
                Room = r.Range(-1, 255), Corridor = r.Range(-1, 511),
                Position = new Vector3(r.Real(), r.Real(), 0), Angle = r.Real(-360, 360),
                Velocity = new Vector3(r.Real(), r.Real(), 0), MaxSpeed = r.Real(),
                Health = r.Real(), Maximum = r.Real(), Dead = r.ReadBoolean(), Disabled = r.ReadBoolean(),
                Repairable = r.ReadBoolean(), Towable = r.ReadBoolean(), Space = r.ReadBoolean(),
                visible = r.ReadBoolean(), ignored = r.ReadBoolean(), discovery = Discovery.Read(r),
                Disconnected = r.ReadBoolean(), Hidden = r.ReadBoolean(), microphone = r.ReadBoolean(),
                micWaiting = r.ReadBoolean(), micTimer = r.Real(), LostSignal = r.ReadBoolean(),
                Restore = r.Real(-1, 100000000), nextLoss = r.Real(-100000, 100000000),
                nextWarning = r.Real(-100000, 100000000), minimum = r.Real(), maximum = r.Real(), Duration = r.Real(),
                Time = r.Real(-1, 100000000), Veer = r.Real(), PermanentVeer = r.Real(),
                Stun = r.Real(), Fuse = r.Real(0, 60), Snare = r.Real(0), SlimeDamage = r.Real(),
                Pumping = r.ReadBoolean(), Gathering = r.ReadBoolean(),
                Moving = r.ReadBoolean(), manual = r.ReadBoolean(), traveling = r.ReadBoolean(),
                Route = RouteFrame.Read(r), itinerary = ApiRoute.Read(r), TowDrone = r.Range(0, 1024),
                TowDevice = r.Range(-1), Slots = r.Range(0, 4), Gear = EquipmentState.ReadSlots(r, true)
            };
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
                if (d.Upgrades.Count <= entry.Slot || d.Upgrades[entry.Slot]?.Id != entry.Id) return false;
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
            if (Hidden != d.IsHidden) hidden.SetValue(d, Hidden);
            d.InterfaceDisconnected = Disconnected;
            if (traveling != d.IsUnderShipControl)
            {
                if (d.droneUIObject == null) Authority.Set(d, "IsUnderShipControl", traveling);
                else if (traveling) d.BeginMoveWithBoardingVessel();
                else d.EndMoveWithBoardingVessel();
            }
            if (d.isMicGlitching != microphone) Authority.Set(d, "isMicGlitching", microphone);
            micWait.SetValue(d, micWaiting);
            micDelay.SetValue(d, micTimer);
            d.TimeOfNextVideoRestore = Restore;
            d.TimeOfNextVideoLoss = nextLoss;
            d.TimeOfNextWarningVideoLoss = nextWarning;
            d.TimeTilNextFailMin = minimum;
            d.TimeTilNextFailMax = maximum;
            d.VideoLossDuration = Duration;
            if (d.VideoSignalLost != LostSignal) d.VideoSignalLost = LostSignal;
            d.TimeInMission = Time;
            d.TraitVeer = Veer;
            d.TraitPermVeer = PermanentVeer;
            if (!Dead && Stun > 0 && !d.IsStunned) d.Stun(Stun, Stun);
            if (Stun <= 0 && d.IsStunned) d.ClearStun();
            if (Stun > 0 && d.IsStunned && d.TimeStunned != Stun) Authority.Set(d, "TimeStunned", Stun);
            if ((bool)armed.GetValue(d) != (Fuse > 0))
            {
                armed.SetValue(d, Fuse > 0);
                if (Fuse > 0) d.StartColorBlink(d.HitColor, 0.2f, Mathf.Max(1, (int)(Fuse / 0.4f)));
                else ((ColorBlinkManager)blink.GetValue(d))?.Stop();
            }
            timer.SetValue(d, Fuse);
            if (((float)snare.GetValue(d) > 0) != (Snare > 0))
            {
                if (Snare > 0) d.ApplySlimeSnare();
                else d.RemoveSpeedModifier("slime");
            }
            snare.SetValue(d, Snare);
            d.SlimeDamageTimer = SlimeDamage;
            d.isPumpingFuel = Pumping;
            d.isGatheringLoot = Gathering;
            d.NumberOfUpgradeSlots = Slots;
            ApplyEquipment(d);
            if (!NativePiloting.Predicting(d)) ApplyVelocity(d);
        }

        internal void Resume(Drone d)
        {
            AccessTools.Field(typeof(Drone), "_underPlayerControl").SetValue(d, manual);
            var marker = itinerary?.Resume(d);
            Route?.Resume(d, marker);
        }

        public void ApplyVelocity(Drone d)
        {
            d.CurrentMaxSpeed = MaxSpeed;
            d.CurrentRawSpeed = Velocity.magnitude;
            if (d.CurrentRawSpeed > 0.0001f) heading.SetValue(d, Velocity.normalized);
            d.isMoving = Moving;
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
