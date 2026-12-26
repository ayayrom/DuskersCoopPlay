using System;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // The schematic flashes briefly on discovery. A pilot in drone view
    // still has five seconds to see it when switching back to the schematic.
    internal struct CorridorFlash
    {
        static readonly AccessTools.FieldRef<Corridor, ColorBlinkManager> fill =
            AccessTools.FieldRefAccess<Corridor, ColorBlinkManager>("blinkManager");
        static readonly AccessTools.FieldRef<Corridor, ColorBlinkManager> panel =
            AccessTools.FieldRefAccess<Corridor, ColorBlinkManager>("blinkManagerPanel");
        static readonly System.Reflection.MethodInfo flash = AccessTools.Method(typeof(Corridor), "BlinkOnSchematic");
        const float Cycle = 0.2f;
        const int Count = 3;
        byte remaining;
        bool schematic;
        BlinkFrame phase;

        internal static void Write(BinaryWriter w, Corridor c)
        {
            // The return window uses wall time even when the mission is
            // paused. Send 20 ms steps so the PCs need no shared clock.
            byte time = !c.hasBeenDiscovered || c.timeExpires == DateTime.MinValue ? (byte)0 :
                (byte)Math.Min(250, Math.Max(0, Math.Ceiling((c.timeExpires - DateTime.Now).TotalSeconds * 50)));
            w.Write(time);
            if (time == 0) return;
            bool visible = GlobalSettings.cameraMode == CameraMode.Schematic;
            w.Write(visible);
            if (visible) BlinkFrame.Write(w, fill(c), Cycle);
        }

        internal static CorridorFlash Read(BinaryReader r)
        {
            var state = new CorridorFlash { remaining = r.ReadByte() };
            if (state.remaining > 250) throw new InvalidDataException("Invalid discovery time.");
            state.schematic = state.remaining != 0 && r.ReadBoolean();
            if (state.schematic) state.phase.Read(r, Count);
            return state;
        }

        internal void Apply(Corridor c, bool discovered)
        {
            if (remaining == 0 || !c.hasBeenDiscovered)
            {
                if (c.timeExpires != DateTime.MinValue) Authority.Set(c, "timeExpires", DateTime.MinValue);
                return;
            }
            if (!discovered && c.timeExpires != DateTime.MinValue) return;
            Authority.Set(c, "timeExpires", DateTime.Now.AddMilliseconds(remaining * 20));
            // Mapping and reaching the overlay can arrive in one frame.
            // Count the map discovery first so BlinkOnSchematic consumes the
            // overlay flash, even if both native discoveries were missed.
            if (c.hasOverlayBeenTriggered && !c.hasBlinkedFirstTimeOnSchematic)
                Authority.Set(c, "hasBlinkedFirstTimeOnSchematic", true);
            if (GlobalSettings.cameraMode != CameraMode.Schematic) return;
            // A guest joining after the first fade must not start it again.
            if (schematic && !phase.Active)
            {
                Authority.Set(c, "hasBlinkedFirstTimeOnSchematic", true);
                if (c.hasOverlayBeenTriggered) Authority.Set(c, "hasBlinkedOnSchematic", true);
                return;
            }
            flash.Invoke(c, null);
            if (!schematic || fill(c) == null || panel(c) == null) return;
            phase.Apply(fill(c), fill(c).startColor, Color.black, Cycle, Count);
            phase.Apply(panel(c), panel(c).startColor, Color.black, Cycle, Count);
        }
    }
}
