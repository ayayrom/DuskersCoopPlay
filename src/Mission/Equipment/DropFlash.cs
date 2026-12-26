using System.IO;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Probe logic is suspended on guests. Sensors and lures still animate
    // locally. All three need the current phase when a peer catches up.
    internal static class DropFlash
    {
        static readonly AccessTools.FieldRef<ProbeItem, ColorBlinkManager> probeLight =
            AccessTools.FieldRefAccess<ProbeItem, ColorBlinkManager>("_blinkManager");
        static readonly AccessTools.FieldRef<SensorItem, ColorBlinkManager> sensorLight =
            AccessTools.FieldRefAccess<SensorItem, ColorBlinkManager>("_blinkManager");
        static readonly AccessTools.FieldRef<LureItem, ColorBlinkManager> lureLight =
            AccessTools.FieldRefAccess<LureItem, ColorBlinkManager>("_blinkManager");
        static readonly AccessTools.FieldRef<ProbeItem, Color> normal =
            AccessTools.FieldRefAccess<ProbeItem, Color>("_startColor");
        static readonly AccessTools.FieldRef<DropableItem, GameObject> droneIcon =
            AccessTools.FieldRefAccess<DropableItem, GameObject>("dvOverlayObject");
        static readonly AccessTools.FieldRef<DropableItem, GameObject> mapIcon =
            AccessTools.FieldRefAccess<DropableItem, GameObject>("svOverlayObject");

        static ColorBlinkManager Light(DropableItem item) => item is ProbeItem probe ? probeLight(probe) :
            item is SensorItem sensor ? sensorLight(sensor) : item is LureItem lure ? lureLight(lure) : null;
        static Color Start(DropableItem item) => item is ProbeItem probe ? normal(probe) : item.ActiveColor;
        static float Cycle(DropableItem item) => item is ProbeItem ? 0.5f : 0.2f;
        static int Count(DropableItem item) => item is ProbeItem ? 4 : 2;

        internal static void Write(BinaryWriter w, DropableItem item)
        {
            if (item is ProbeItem || item is SensorItem || item is LureItem)
                BlinkFrame.Write(w, Light(item), Cycle(item));
        }

        internal static void Apply(BlinkFrame frame, DropableItem item)
        {
            var light = Light(item);
            if (light == null) return;
            bool lit = light.IsActive;
            var color = frame.Apply(light, Start(item), item.DamageColor, Cycle(item), Count(item));
            if (lit || color.HasValue) Paint(item, color ?? Start(item));
        }

        internal static void Hit(DropableItem item)
        {
            var light = Light(item);
            if (light != null && !light.IsActive) light.Start(Start(item), item.DamageColor, Cycle(item), Count(item));
        }

        internal static void Render(ProbeItem probe)
        {
            var light = probeLight(probe);
            if (light.IsActive) Paint(probe, light.Update(Time.deltaTime));
        }

        static void Paint(DropableItem item, Color color)
        {
            item.GetComponent<Renderer>().material.color = color;
            if (droneIcon(item) != null) droneIcon(item).GetComponent<Renderer>().material.color = color;
            if (mapIcon(item) != null) mapIcon(item).GetComponent<Renderer>().material.color = color;
        }
    }
}
