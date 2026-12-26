using System;
using System.IO;
using HarmonyLib;
using UnityEngine;
using Sound = GameAudio.SoundEnum;

namespace CoopPlay
{
    internal sealed partial class DroneFrame
    {
        [Flags]
        enum Drive : ushort
        {
            Moving = 1, Manual = 2, Passenger = 4, Thrust = 8,
            Reverse = 16, Turning = 32, Aligning = 64, Braking = 128,
            Moved = 256, Warned = 512, AutomaticMotor = 1024, BlockedFront = 2048,
            BlockedRear = 4096, Quiet = 8192
        }

        Drive drive;
        bool Has(Drive flag) => (drive & flag) != 0;
        internal static readonly AccessTools.FieldRef<Drone, bool> ManualControl =
            AccessTools.FieldRefAccess<Drone, bool>("_underPlayerControl");
        static readonly AccessTools.FieldRef<Drone, bool> backwards = AccessTools.FieldRefAccess<Drone, bool>("isMovingBackwards");
        static readonly AccessTools.FieldRef<Drone, bool> turning = AccessTools.FieldRefAccess<Drone, bool>("isRotating");
        static readonly AccessTools.FieldRef<Drone, AudioSource> engine = AccessTools.FieldRefAccess<Drone, AudioSource>("asREngineSustain");
        static readonly AccessTools.FieldRef<Drone, float> pitch = AccessTools.FieldRefAccess<Drone, float>("engineNormalPitch");
        static readonly AccessTools.FieldRef<Drone, Sound> motor = AccessTools.FieldRefAccess<Drone, Sound>("soundREngineSustain");
        static readonly AccessTools.FieldRef<DroneBrain, bool> automatic =
            AccessTools.FieldRefAccess<DroneBrain, bool>("_playSound");
        static readonly AccessTools.FieldRef<Drone, bool> front =
            AccessTools.FieldRefAccess<Drone, bool>("_sharpCollisionForward");
        static readonly AccessTools.FieldRef<Drone, bool> rear =
            AccessTools.FieldRefAccess<Drone, bool>("_sharpCollisionReverse");
        static readonly AccessTools.FieldRef<Drone, bool> impact =
            AccessTools.FieldRefAccess<Drone, bool>("canPlayCollisionSound");
        static readonly AccessTools.FieldRef<Drone, float> delay =
            AccessTools.FieldRefAccess<Drone, float>("timerDelayUntilNextCollisionPlay");
        float impactDelay;

        static Drive DriveState(Drone d) =>
            (d.isMoving ? Drive.Moving : 0) | (d.IsUnderPlayerControl ? Drive.Manual : 0) |
            (d.IsUnderShipControl ? Drive.Passenger : 0) | (d.isMovingForwardBack ? Drive.Thrust : 0) |
            (backwards(d) ? Drive.Reverse : 0) | (turning(d) ? Drive.Turning : 0) |
            (d.brain?.IsRotating == true ? Drive.Aligning : 0) | (d.IsBraking ? Drive.Braking : 0) |
            (d.HasMoved ? Drive.Moved : 0) | (d.brain?.WarnedAboutDoors == true ? Drive.Warned : 0) |
            (d.brain?.PlayingSound == true ? Drive.AutomaticMotor : 0) | (front(d) ? Drive.BlockedFront : 0) |
            (rear(d) ? Drive.BlockedRear : 0) | (!impact(d) ? Drive.Quiet : 0);

        static void WriteDrive(BinaryWriter w, Drone d)
        {
            w.Write((ushort)DriveState(d));
            if (!impact(d)) w.Write(delay(d));
        }

        void ReadDrive(BinaryReader r)
        {
            drive = (Drive)r.ReadUInt16();
            if ((int)drive >= 1 << 14) throw new InvalidDataException("Invalid drive state.");
            if (Has(Drive.Quiet)) impactDelay = r.Real(0, 1);
        }

        void ApplyDrive(Drone d)
        {
            ManualControl(d) = Has(Drive.Manual);
            if (d.brain != null)
            {
                d.brain.WarnedAboutDoors = Has(Drive.Warned);
                automatic(d.brain) = Has(Drive.AutomaticMotor);
                if (d.brain.IsRotating != Has(Drive.Aligning))
                    Authority.Set(d.brain, "IsRotating", Has(Drive.Aligning));
            }
            // A transfer during a collision must not sound a second impact.
            // Keep local contact normals while predicting steering.
            impact(d) = !Has(Drive.Quiet);
            delay(d) = impactDelay;
            if (NativePiloting.Predicting(d)) return;
            front(d) = Has(Drive.BlockedFront);
            rear(d) = Has(Drive.BlockedRear);
            ApplyVelocity(d);
        }

        static void Sustain(AudioSource source, bool active)
        {
            if (source == null || source.isPlaying == active) return;
            if (!active) source.Stop();
            else if (!GlobalSettings.IsGamePaused && source.isActiveAndEnabled)
            {
                source.volume = GameAudio.RemoteVolume;
                source.Play();
            }
        }

        // Applying a slot never runs CancelAbility. Check all sources
        // after the last slot so removal and transfer also silence the old drone.
        void EquipmentSounds(Drone d)
        {
            bool remote = !Dead && !Space && GlobalSettings.cameraMode == CameraMode.Drone;
            bool motion = false, shield = false, stealth = false, sonic = false, turret = false;
            foreach (var gear in Gear)
            {
                if (gear.Firing && gear.Armed && gear.Quantity > 0) turret = true;
                if (!gear.Active) continue;
                switch (gear.DroneType)
                {
                    case DroneUpgradeType.AreaSensor: motion = true; break;
                    case DroneUpgradeType.Shield: shield = true; break;
                    case DroneUpgradeType.StealthField: stealth = true; break;
                    case DroneUpgradeType.Sonic: sonic = true; break;
                }
            }
            Sustain(d.motionSensorSound, remote && motion);
            Sustain(d.shieldSound, remote && shield);
            Sustain(d.stealthSound, remote && stealth);
            Sustain(d.sonicSound, remote && sonic);
            Sustain(d.fuelGatherSound, remote && Pumping);
            Sustain(d.turretSound, remote && turret);
        }

        // PostMoveStep would test room edges and drop lights on a replica.
        // Use only its audio behavior, with the listener's camera and volume.
        internal bool MotorSound(Drone d, bool predicting)
        {
            if (Salvage) return false;
            bool moving = !Dead && !Space && !Has(Drive.Passenger) &&
                (Has(Drive.Aligning) || Has(Drive.Moving) && !Has(Drive.Braking));
            if (predicting) return moving; // Local steering already plays its own motor.
            bool remote = moving && GlobalSettings.cameraMode == CameraMode.Drone;
            Sustain(d.towMoveSound, remote && Has(Drive.Thrust) && d.ItemBeingTowed != null);
            var source = engine(d);
            Sustain(source, remote);
            if (remote && source != null)
            {
                float rate = Has(Drive.Manual) ? 0.75f : 1;
                if (Has(Drive.Thrust) && d.FixedMaxRawSpeed > 0)
                {
                    rate = (Has(Drive.Reverse) ? d.CurrentMaxRawSpeed : rawSpeed) / d.FixedMaxRawSpeed;
                    if (Has(Drive.Manual) && Has(Drive.Turning) && !Has(Drive.Reverse)) rate *= 0.9f;
                }
                source.pitch = pitch(d) * rate;
                source.volume = GameAudio.VolumeMultiplier(motor(d), GameAudio.RemoteVolume);
            }
            return moving;
        }
    }
}
