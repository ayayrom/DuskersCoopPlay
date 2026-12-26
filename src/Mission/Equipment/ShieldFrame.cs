using System.IO;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal struct ShieldFrame
    {
        static readonly AccessTools.FieldRef<ShieldUpgrade, ColorBlinkManager> hit =
            AccessTools.FieldRefAccess<ShieldUpgrade, ColorBlinkManager>("blinkManager");
        static readonly AccessTools.FieldRef<ShieldUpgrade, ColorBlinkManager> pulse =
            AccessTools.FieldRefAccess<ShieldUpgrade, ColorBlinkManager>("flashManager");
        static readonly AccessTools.FieldRef<ShieldUpgrade, bool> damage =
            AccessTools.FieldRefAccess<ShieldUpgrade, bool>("firstDamage");
        static readonly AccessTools.FieldRef<ShieldUpgrade, bool> recharge =
            AccessTools.FieldRefAccess<ShieldUpgrade, bool>("firstRecharge");

        BlinkFrame warning, glow;
        bool damaged, charging;

        internal static void Write(BinaryWriter w, ShieldUpgrade shield)
        {
            w.Write(damage(shield));
            w.Write(recharge(shield));
            BlinkFrame.Write(w, hit(shield), recharge(shield) ? 0.2f : 0.1f);
            BlinkFrame.Write(w, pulse(shield), 1);
        }

        internal void Read(BinaryReader r)
        {
            damaged = r.ReadBoolean();
            charging = r.ReadBoolean();
            warning.Read(r, 2);
            glow.Read(r, 0);
        }

        internal void Apply(ShieldUpgrade shield)
        {
            var drone = shield.drone;
            if (drone == null || drone.ShieldUIObject == null) return;
            damage(shield) = damaged;
            recharge(shield) = charging;
            var flash = warning.Apply(hit(shield), Color.white, charging ? Color.green : Color.red,
                charging ? 0.2f : 0.1f, 2);
            // ShieldUpgrade.UpdateCameraView uses the local HUD setting. Its
            // slow pulse pauses while the damage or recharge light is active.
            bool remote = GlobalSettings.cameraMode == CameraMode.Drone;
            var color = (remote ? drone.DroneViewShieldOnMtl : drone.SchematicViewShieldOnMtl).color;
            if (remote) color.a = (GraphicalOptions.HudStatic ? 199f : 149f) / 255;
            var dim = color;
            dim.a *= 0.5f;
            var light = glow.Apply(pulse(shield), color, dim, 1, 0);
            var visible = shield.CurrentHitPoints < shield.TotalHitpoints && flash.HasValue ? flash : light;
            if (visible.HasValue && shield.IsActivated)
                drone.ShieldUIObject.GetComponent<Renderer>().material.color = visible.Value;
        }
    }
}
