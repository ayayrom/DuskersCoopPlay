using System.IO;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // The inlet owns the fade, but its motor is attached to the supplying drone.
    // A rebuilt inlet must start at the current pitch even when the game is paused.
    internal struct GeneratorSound
    {
        enum Phase : byte { Silent, Starting, Running, Stopping }
        Phase phase;
        float ramp;

        internal static readonly AccessTools.FieldRef<DungeonPowerInlet, AudioSource> Motor =
            AccessTools.FieldRefAccess<DungeonPowerInlet, AudioSource>("asRGenerator");
        static readonly AccessTools.FieldRef<DungeonPowerInlet, bool> starting =
            AccessTools.FieldRefAccess<DungeonPowerInlet, bool>("isRampingGeneratorSoundIn");
        static readonly AccessTools.FieldRef<DungeonPowerInlet, bool> stopping =
            AccessTools.FieldRefAccess<DungeonPowerInlet, bool>("isRampingGeneratorSoundOut");
        static readonly AccessTools.FieldRef<DungeonPowerInlet, bool> paused =
            AccessTools.FieldRefAccess<DungeonPowerInlet, bool>("isRGeneratorPaused");
        static readonly AccessTools.FieldRef<DungeonPowerInlet, float> timer =
            AccessTools.FieldRefAccess<DungeonPowerInlet, float>("timerRamp");

        internal static void Write(BinaryWriter w, DungeonPowerInlet inlet)
        {
            var state = inlet.IsDead || Motor(inlet) == null ? Phase.Silent :
                starting(inlet) ? Phase.Starting : stopping(inlet) ? Phase.Stopping : Phase.Running;
            w.Write((byte)state);
            if (state == Phase.Starting || state == Phase.Stopping) w.Write(Mathf.Clamp01(timer(inlet)));
        }

        internal static GeneratorSound Read(BinaryReader r)
        {
            var state = (Phase)r.ReadByte();
            if (state > Phase.Stopping) throw new InvalidDataException("Invalid generator sound.");
            return new GeneratorSound {
                phase = state, ramp = state == Phase.Starting || state == Phase.Stopping ? r.Real(0, 1) : 1
            };
        }

        internal void Apply(DungeonPowerInlet inlet)
        {
            var sound = Motor(inlet);
            if (sound == null) return; // Don't replay a shutdown on a newly arrived guest.
            if (inlet.IsDead || phase == Phase.Silent)
            {
                Clear(inlet);
                return;
            }
            starting(inlet) = phase == Phase.Starting;
            stopping(inlet) = phase == Phase.Stopping;
            timer(inlet) = ramp;
            if (sound.pitch != ramp) sound.pitch = ramp;
        }

        static void Clear(DungeonPowerInlet inlet)
        {
            var sound = Motor(inlet);
            if (sound == null) return;
            sound.Stop();
            Object.Destroy(sound);
            Motor(inlet) = null;
            starting(inlet) = stopping(inlet) = paused(inlet) = false;
        }

        [HarmonyPatch(typeof(DungeonPowerInlet), nameof(DungeonPowerInlet.TakeDamage))]
        internal static class Destroyed
        {
            // A dead inlet no longer ticks the fade started by PowerDown.
            static void Postfix(DungeonPowerInlet __instance)
            {
                if (GameSync.Active != null && __instance.IsDead) Clear(__instance);
            }
        }

        [HarmonyPatch(typeof(DungeonPowerInlet), nameof(DungeonPowerInlet.PowerUp))]
        internal static class Reconnect
        {
            static void Prefix(DungeonPowerInlet __instance, Drone __0)
            {
                if (GameSync.Active == null || __0 == null) return;
                var sound = Motor(__instance);
                if (sound != null && sound.gameObject != __0.gameObject) Clear(__instance);
            }
        }
    }
}
