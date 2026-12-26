using System.Collections;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Hud = HUDOnlyCameraController;

namespace CoopPlay
{
    // Duskers rolls intermittent static for each camera, including cameras
    // nobody is watching. Preserve the burst when a player switches views.
    internal struct CameraStatic
    {
        static readonly AccessTools.FieldRef<Drone, float> next =
            AccessTools.FieldRefAccess<Drone, float>("timerTillTestShowNoise");
        static readonly FieldInfo list = AccessTools.Field(typeof(Hud), "dronePropertyList");
        static readonly FieldInfo number = Property("DroneNumber");
        static readonly FieldInfo active = Property("isStaticOnNoise");
        static readonly FieldInfo fading = Property("isStaticOnNoiseIsClearing");
        static readonly FieldInfo strength = Property("staticNoiseStrengthFactor");
        static readonly FieldInfo hold = Property("timerUntilStartClear");
        static readonly FieldInfo fade = Property("timerUntilEndClear");
        float delay, factor, remaining;

        static FieldInfo Property(string name) =>
            AccessTools.Field(AccessTools.Inner(typeof(Hud), "DroneProperties"), name);

        static object Find(Hud hud, int camera)
        {
            if (hud != null && list.GetValue(hud) is IList cameras)
                for (int i = 0; i < cameras.Count; i++)
                    if ((int)number.GetValue(cameras[i]) == camera) return cameras[i];
            return null;
        }

        internal static void Write(BinaryWriter w, Drone drone)
        {
            w.Write(next(drone));
            var effect = Find(Hud.Instance, drone.DroneNumber);
            bool playing = effect != null && (bool)active.GetValue(effect);
            w.Write(playing);
            if (!playing) return;
            w.Write((float)strength.GetValue(effect));
            w.Write((bool)fading.GetValue(effect) ? (float)fade.GetValue(effect) : 0.5f + (float)hold.GetValue(effect));
        }

        internal static CameraStatic Read(BinaryReader r)
        {
            var state = new CameraStatic { delay = r.Real() };
            if (r.ReadBoolean())
            {
                state.factor = r.Real(-1, 1);
                state.remaining = r.Real(0, 3.5f);
            }
            return state;
        }

        internal void Apply(Drone drone)
        {
            next(drone) = delay;
            var hud = Hud.Instance;
            if (hud == null || DroneManager.Instance.CurrentDrone == null) return;
            int camera = drone.DroneNumber;
            var effect = Find(hud, camera);
            bool playing = effect != null && (bool)active.GetValue(effect);
            if (remaining <= 0)
            {
                if (playing) ((bool)fading.GetValue(effect) ? fade : hold).SetValue(effect, 0f);
                return;
            }
            if (!playing || (float)strength.GetValue(effect) != factor)
            {
                hud.FireStaticOnDisabled(camera);
                effect = Find(hud, camera);
                if (effect == null) return;
                strength.SetValue(effect, factor);
                if (DroneManager.Instance.CurrentDrone.DroneNumber == camera)
                    hud.StaticShader.StrengthFactor = factor;
            }
            // Let the game's Update stop the current animation and fade its
            // shader. Correct the timers without restarting it every frame.
            if ((bool)fading.GetValue(effect)) fade.SetValue(effect, System.Math.Min(0.5f, remaining));
            else hold.SetValue(effect, System.Math.Max(0, remaining - 0.5f));
        }

        [HarmonyPatch(typeof(Hud), nameof(Hud.FireStaticOnDisabled))]
        internal static class Trigger
        {
            static bool Prefix() => !Authority.Replica || NavigationGuard.Applying;
        }
    }
}
