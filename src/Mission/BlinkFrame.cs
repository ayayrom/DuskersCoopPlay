using System.IO;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Native smooth blinks have a short first fade, then alternate directions.
    // Use the viewer's own colors and leave the completion callbacks in place.
    internal struct BlinkFrame
    {
        enum Phase : byte { Off, First, Down, Up, Finishing, Discrete }

        static readonly AccessTools.FieldRef<ColorBlinkManager, AutoFadeColorManager> down =
            AccessTools.FieldRefAccess<ColorBlinkManager, AutoFadeColorManager>("_fadeColorDown");
        static readonly AccessTools.FieldRef<ColorBlinkManager, AutoFadeColorManager> up =
            AccessTools.FieldRefAccess<ColorBlinkManager, AutoFadeColorManager>("_fadeColorUp");
        static readonly AccessTools.FieldRef<AutoFadeColorManager, float> progress =
            AccessTools.FieldRefAccess<AutoFadeColorManager, float>("_currentFadeProgress");
        static readonly AccessTools.FieldRef<AutoFadeColorManager, float> duration =
            AccessTools.FieldRefAccess<AutoFadeColorManager, float>("_totalFadeTime");
        static readonly AccessTools.FieldRef<ColorBlinkManager, bool> finishing =
            AccessTools.FieldRefAccess<ColorBlinkManager, bool>("_endNextUpdate");
        static readonly AccessTools.FieldRef<ColorBlinkManager, int> completed =
            AccessTools.FieldRefAccess<ColorBlinkManager, int>("_cyclesSoFar");
        static readonly AccessTools.FieldRef<ColorBlinkManager, bool> smooth =
            AccessTools.FieldRefAccess<ColorBlinkManager, bool>("smooth");
        static readonly AccessTools.FieldRef<ColorBlinkManager, bool> alternate =
            AccessTools.FieldRefAccess<ColorBlinkManager, bool>("discreteColorIsOn");
        static readonly AccessTools.FieldRef<ColorBlinkManager, float> remaining =
            AccessTools.FieldRefAccess<ColorBlinkManager, float>("timerDiscrete");
        static readonly AccessTools.FieldRef<ColorBlinkManager, Color> displayed =
            AccessTools.FieldRefAccess<ColorBlinkManager, Color>("currentDiscreteColor");
        internal static readonly AccessTools.FieldRef<ColorBlinkManager, int> Total =
            AccessTools.FieldRefAccess<ColorBlinkManager, int>("_totalCycles");

        Phase phase;
        int cycles;
        float fraction;
        bool on, second;
        internal bool Active => phase != Phase.Off;
        internal bool Discrete => phase == Phase.Discrete;

        internal static void Write(BinaryWriter w, ColorBlinkManager blink, float cycle)
        {
            if (blink == null || !blink.IsActive) { w.Write((byte)Phase.Off); return; }
            if (!smooth(blink))
            {
                // Start resets the visible color, but retains the direction
                // of the next switch when reusing an existing manager.
                w.Write((byte)Phase.Discrete);
                w.Write((byte)completed(blink));
                w.Write(Mathf.Clamp01(remaining(blink) / cycle));
                w.Write(alternate(blink));
                w.Write(displayed(blink) == blink.endColor);
                return;
            }
            bool rising = up(blink).FadeIsInProgress;
            var fade = rising ? up(blink) : down(blink);
            w.Write((byte)(finishing(blink) ? Phase.Finishing : rising ? Phase.Up :
                duration(fade) < cycle ? Phase.First : Phase.Down));
            w.Write((byte)completed(blink));
            w.Write(Mathf.Clamp01(progress(fade)));
        }

        internal void Read(BinaryReader r, int limit, bool? discrete = false)
        {
            phase = (Phase)r.ReadByte();
            if (phase == Phase.Off) return;
            cycles = r.ReadByte();
            if (phase > Phase.Discrete || cycles > limit || discrete.HasValue && Discrete != discrete.Value)
                throw new InvalidDataException("Invalid blink phase.");
            fraction = r.Real(0, 1);
            if (Discrete)
            {
                on = r.ReadBoolean();
                second = r.ReadBoolean();
            }
        }

        internal Color? Apply(ColorBlinkManager blink, Color start, Color end, float cycle, int limit)
        {
            if (phase == Phase.Off)
            {
                if (blink.IsActive) blink.Stop();
                return null;
            }
            if (!blink.IsActive || blink.startColor != start || blink.endColor != end ||
                Total(blink) != limit || smooth(blink) == Discrete)
                blink.Start(start, end, cycle, limit, !Discrete);
            completed(blink) = cycles;
            if (Discrete)
            {
                finishing(blink) = limit > 0 && cycles == limit;
                alternate(blink) = on;
                remaining(blink) = fraction * cycle;
                displayed(blink) = second ? end : start;
                return displayed(blink);
            }
            finishing(blink) = phase == Phase.Finishing;
            bool rising = phase == Phase.Up;
            var fade = rising ? up(blink) : down(blink);
            (rising ? down(blink) : up(blink)).Cancel();
            fade.StartFade(rising ? end : start, rising ? start : end, phase == Phase.First ? cycle * 0.5f : cycle);
            progress(fade) = fraction;
            return Color.Lerp(start, end, rising ? 1 - fraction : fraction);
        }
    }
}
