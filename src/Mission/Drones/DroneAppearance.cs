using System.IO;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed partial class DroneFrame
    {
        static readonly AccessTools.FieldRef<Drone, Renderer> body = AccessTools.FieldRefAccess<Drone, Renderer>("_imagePlaneRenderer");
        static readonly AccessTools.FieldRef<Drone, Renderer> icon = AccessTools.FieldRefAccess<Drone, Renderer>("_imagePlaneSVRenderer");
        static readonly AccessTools.FieldRef<Drone, Color> normal = AccessTools.FieldRefAccess<Drone, Color>("startColor");
        static readonly AccessTools.FieldRef<Drone, ColorBlinkManager> blink =
            AccessTools.FieldRefAccess<Drone, ColorBlinkManager>("blinkManager");
        enum Pulse : byte { None, Damage, Sonic, Tow }
        Pulse pulse;
        int count;
        BlinkFrame light;
        static readonly AccessTools.FieldRef<Drone, bool> low = AccessTools.FieldRefAccess<Drone, bool>("inLowUpgradeMode");
        static readonly AccessTools.FieldRef<Drone, bool> flash = AccessTools.FieldRefAccess<Drone, bool>("flashingStealth");
        static readonly AccessTools.FieldRef<Drone, float> nextFlash = AccessTools.FieldRefAccess<Drone, float>("delayUntilNextFlash");
        static readonly AccessTools.FieldRef<Drone, float> flashTime = AccessTools.FieldRefAccess<Drone, float>("delayForFlash");
        bool warning, flashing;
        float nextBlink, remainingBlink;

        // Damage (including the destruct countdown), sonic and towing share
        // a single light. A later hit can interrupt the other two mid-cycle.
        static float Cycle(Pulse kind) => kind == Pulse.Sonic ? 0.3f : kind == Pulse.Tow ? 0.6f : 0.2f;

        static void WriteLight(BinaryWriter w, Drone drone)
        {
            var current = blink(drone);
            if (current == null || !current.IsActive) { w.Write((byte)Pulse.None); return; }
            var kind = current.endColor == drone.TowColor ? Pulse.Tow :
                current.endColor == Color.yellow ? Pulse.Sonic : Pulse.Damage;
            w.Write((byte)kind);
            w.Write((byte)BlinkFrame.Total(current));
            BlinkFrame.Write(w, current, Cycle(kind));
        }

        void ReadLight(BinaryReader r)
        {
            pulse = (Pulse)r.ReadByte();
            if (pulse == Pulse.None) return;
            count = r.ReadByte();
            if (pulse > Pulse.Tow || count > 150) throw new InvalidDataException("Invalid drone blink.");
            light.Read(r, count);
        }

        void ApplyLight(Drone drone)
        {
            var current = blink(drone);
            if (current == null || !current.IsActive && pulse == Pulse.None) return;
            var end = pulse == Pulse.Sonic ? Color.yellow : pulse == Pulse.Tow ? drone.TowColor : drone.HitColor;
            var color = light.Apply(current, normal(drone), end, Cycle(pulse), count);
            var renderer = GlobalSettings.cameraMode == CameraMode.Drone ? body(drone) : icon(drone);
            if (renderer == null) return;
            if (color.HasValue) renderer.material.color = color.Value;
            else if (!Hidden && !Dead && !drone.IsStunned) renderer.material.color = drone.AliveColor;
        }

        internal static void Hit(Drone drone)
        {
            var current = blink(drone);
            if (current != null && !current.IsActive) current.Start(normal(drone), drone.HitColor, 0.2f, 2);
        }

        static void WriteStealth(BinaryWriter w, Drone drone)
        {
            w.Write(drone.IsHidden);
            if (!drone.IsHidden) return;
            w.Write(low(drone));
            w.Write(flash(drone));
            w.Write(nextFlash(drone));
            w.Write(flashTime(drone));
        }

        void ReadStealth(BinaryReader r)
        {
            Hidden = r.ReadBoolean();
            if (!Hidden) return;
            warning = r.ReadBoolean();
            flashing = r.ReadBoolean();
            nextBlink = r.Real();
            remainingBlink = r.Real();
        }

        // Native activation also cancels other abilities. Only restore the
        // concealment and low-power presentation on the two drone models.
        void ApplyStealth(Drone drone)
        {
            bool changed = Hidden != drone.IsHidden || flashing != flash(drone);
            if (!changed && !Hidden) return;
            if (Hidden != drone.IsHidden) hidden.SetValue(drone, Hidden);
            low(drone) = warning;
            flash(drone) = flashing;
            nextFlash(drone) = nextBlink;
            flashTime(drone) = remainingBlink;
            if (!changed || Dead) return;
            Color color = normal(drone);
            if (flashing) color = drone.LowStealthColor;
            else if (Hidden) color.a = 0.5f;
            if (body(drone) != null) body(drone).material.color = color;
            if (icon(drone) != null) icon(drone).material.color = color;
        }
    }
}
