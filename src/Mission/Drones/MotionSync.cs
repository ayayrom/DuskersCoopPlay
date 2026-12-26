using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed class MotionSync
    {
        sealed class Sample
        {
            public Drone Drone;
            public DroneFrame Target;
            public Vector3 From;
            public float Angle, Received, Interval;
            public bool Predicted;
            public int Serial;

            public float Progress(float now) => Interval <= 0 ? 1 : Mathf.Clamp01((now - Received) / Interval);
        }

        readonly Dictionary<Drone, Sample> samples = new Dictionary<Drone, Sample>();
        static readonly System.Reflection.MethodInfo instantiate =
            AccessTools.Method(typeof(DroneManager), "InstantiateFleetDrone");
        int serial;
        public int Corrections { get; private set; }
        public int Predictions { get; private set; }
        public int Interpolations { get; private set; }

        internal bool KnockedBack(Drone drone) =>
            samples.TryGetValue(drone, out var sample) && sample.Target?.KnockedBack == true;

        [HarmonyPatch(typeof(DroneBrain), "get_CurrentState")]
        internal static class ObservedState
        {
            static void Postfix(DroneBrain __instance, ref string __result)
            {
                if (GameSync.Active?.Guest == true && __instance.ThisDrone != null &&
                    GameSync.Active.Motion.samples.TryGetValue(__instance.ThisDrone, out var sample) && sample.Target != null)
                    __result = sample.Target.Route?.State ?? "Idle";
            }
        }

        internal RouteFrame Route(Drone drone)
        {
            if (NativePiloting.Game?.Hosting == true) return RouteFrame.Capture(drone.brain);
            return samples.TryGetValue(drone, out var sample) ? sample.Target?.Route : null;
        }

        // Drone.Update clears these flags even with steering and the brain
        // suspended. Camera changes and the drone manager read them before
        // LateUpdate, often several frames before the next snapshot.
        [HarmonyPatch(typeof(Drone), "Update")]
        internal static class ObservedMovement
        {
            static void Postfix(Drone __instance)
            {
                var sync = GameSync.Active;
                if (sync?.Guest != true || !sync.Motion.samples.TryGetValue(__instance, out var sample) ||
                    sample.Serial != sync.Motion.serial || NativePiloting.Predicting(__instance)) return;
                sample.Target.ApplyMovement(__instance);
            }
        }

        // Simulation suspension normally clears a local slot highlight each
        // frame. Keep it while it belongs to the current snapshot and item.
        [HarmonyPatch(typeof(BaseDroneUpgrade), nameof(BaseDroneUpgrade.StopBlinkForUI))]
        internal static class SlotHighlight
        {
            static bool Prefix(BaseDroneUpgrade __instance)
            {
                var sync = GameSync.Active;
                if (sync?.Guest != true || __instance.drone == null || __instance.Definition == null ||
                    !sync.Motion.samples.TryGetValue(__instance.drone, out var sample) || sample.Target == null) return true;
                foreach (var gear in sample.Target.Gear)
                    if (gear.Id == __instance.Id && gear.DroneType == __instance.Definition.Type) return !gear.Blinking;
                return true;
            }
        }

        public bool IsNavigating(int number)
        {
            var drone = World.FindDrone(number)?.Native;
            return drone != null && Route(drone) != null;
        }

        public void Clear()
        {
            samples.Clear();
            serial = Corrections = Predictions = Interpolations = 0;
        }

        internal static Drone Resolve(DroneFrame state)
        {
            var manager = DroneManager.Instance;
            if (!state.Salvage)
            {
                var drone = World.FindDroneById(state.Id);
                if (drone == null)
                {
                    // Reuse a present slot if only its persistent ID was lost.
                    var current = World.FindDrone(state.Number)?.Native;
                    if (current == null)
                    {
                        current = (Drone)instantiate.Invoke(manager, new object[] { state.Number });
                        var saved = GlobalSettings.GameState.ThePlayer.Drones.Find(d => d.InternalID == state.Id);
                        if (saved != null)
                        {
                            current.DroneVisualIndex = saved.DroneVisualIndex;
                            current.AppliedModifications = saved.AppliedModifications;
                            current.DVPName = saved.DVPName;
                            current.DVPSeed = saved.DVPSeed;
                            current.CSID = saved.CSID;
                            current.OriginalSpeed = saved.OriginalSpeed;
                            current.TraitPitchOffset = saved.TraitPitchOffset;
                            current.engineType = saved.engineType;
                        }
                        current.DroneName = state.Name;
                        current.SetSelectedDroneVisual();
                    }
                    current.InternalID = state.Id;
                    return current;
                }
                if (drone.Number != state.Number && !drone.SwapNumber(state.Number).Succeeded)
                    throw new InvalidDataException("Inconsistent drone roster.");
                return drone.Native;
            }
            return state.ResolveWreck(manager);
        }

        public void Apply(DroneFrame[] drones, bool instant)
        {
            serial++;
            float now = Time.realtimeSinceStartup;
            foreach (var state in drones)
            {
                var d = Resolve(state);
                if (d == null) continue;
                if (!samples.TryGetValue(d, out var s))
                    samples.Add(d, s = new Sample { Drone = d });
                if (s.Serial == serial) throw new InvalidDataException("Duplicate drone.");
                s.Serial = serial;
                Vector3 actual = d.Position;
                actual.z = 0;
                float interval = Mathf.Clamp(now - s.Received, 0.01f, 0.05f);
                float error = Vector3.Distance(actual, state.Position);
                if (error > 0.4f) Corrections++;
                if (s.Target == null || instant || state.Dead || state.Space || error > 1.5f)
                {
                    d.MoveToPosition(state.Position);
                    Rotate(d, state.Angle);
                    s.From = state.Position;
                    s.Angle = state.Angle;
                    interval = 0;
                }
                else if (s.Predicted)
                {
                    // Native steering may have moved the local pilot between samples.
                    s.From = actual;
                    s.Angle = d.transform.eulerAngles.z;
                }
                else
                {
                    // Advance the previous blend to this arrival time. At 30 FPS
                    // a new world can arrive before every LateUpdate. Starting
                    // each blend at the last displayed pose would freeze motion.
                    float t = s.Progress(now);
                    s.From = Vector3.Lerp(s.From, s.Target.Position, t);
                    s.Angle = Mathf.Repeat(Mathf.LerpAngle(s.Angle, s.Target.Angle, t), 360);
                }
                s.Interval = interval;
                s.Received = now;
                s.Target = state;
                state.Apply(d);
            }
            var manager = DroneManager.Instance;
            RemoveAbsent(manager.LootableDronesList, drones, true);
            RemoveAbsent(manager.dronesList, drones, false);
            foreach (var s in samples.Values)
                if (s.Serial == serial && s.Drone != null) s.Target.ApplyTow(s.Drone);
        }

        static void RemoveAbsent(List<Drone> local, DroneFrame[] drones, bool salvage)
        {
            for (int i = local.Count - 1; i >= 0; i--)
            {
                var d = local[i];
                if (d == null) continue;
                bool found = false;
                foreach (var item in drones)
                    if (item.Salvage == salvage && (salvage ? d.DroneNumber == item.Number : d.InternalID == item.Id))
                    { found = true; break; }
                if (found) continue;
                if (!salvage && d == DroneManager.Instance.CurrentDrone)
                {
                    var other = local.Find(x => x != null && x != d && !x.IsDead);
                    if (other != null) DroneManager.Instance.SetDroneNumber(other.DroneNumber);
                }
                d.Vaporize(false);
            }
        }

        // SetRotation alone turns the name with the hull. Native steering
        // detaches the label during turns, including while updates are paused.
        static void Rotate(Drone drone, float angle)
        {
            drone.PreRotation();
            try { drone.SetRotation(Quaternion.Euler(0, 0, angle)); }
            finally { drone.PostRotation(); }
        }

        // Remote frames blend over one sample interval. A local pilot uses native
        // collision-aware steering and is pulled back to the host's observed path.
        public void Render(Session game)
        {
            float now = Time.realtimeSinceStartup;
            bool motor = false;
            foreach (var s in samples.Values)
            {
                var d = s.Drone;
                if (d == null || s.Serial != serial) continue;
                var state = s.Target;
                float age = Mathf.Max(0, now - s.Received);
                s.Predicted = age < 0.15f && NativePiloting.Predicting(d) && !state.Dead && !state.Automatic;
                bool moving = state.MotorSound(d, s.Predicted);
                motor |= moving;
                if (d.IsInSpace) continue;
                Vector3 point;
                float angle;
                if (s.Predicted)
                {
                    float horizon = Mathf.Min(0.075f, age + game.RoundTrip * 0.5f);
                    Vector3 estimate = state.Position + Vector3.ClampMagnitude(state.Velocity * horizon, 0.25f);
                    float weight = 1 - Mathf.Exp(-22 * Time.unscaledDeltaTime);
                    point = Vector3.Lerp(d.Position, estimate, weight);
                    angle = Mathf.LerpAngle(d.transform.eulerAngles.z, state.Angle, weight);
                    Predictions++;
                }
                else
                {
                    float t = s.Progress(now);
                    point = Vector3.Lerp(s.From, state.Position, t);
                    angle = Mathf.LerpAngle(s.Angle, state.Angle, t);
                    if (t < 1 && s.From != state.Position) Interpolations++;
                }
                bool moved = moving && !s.Predicted && (point != d.Position ||
                    Mathf.Abs(Mathf.DeltaAngle(d.transform.eulerAngles.z, angle)) > 0.01f);
                d.MoveToPosition(point);
                Rotate(d, angle);
                if (moved) LeaveLight(d);
            }
            // The schematic uses one non-looping clip for the fleet. Native
            // movement retriggers it while needed and lets the last play finish.
            // StopMovement is for a camera change, not for parking a drone.
            if (motor && !GlobalSettings.IsGamePaused && GlobalSettings.cameraMode == CameraMode.Schematic)
                DroneManager.Instance.PlaySingleSVDroneSound();
        }

        // Interpolation skips PostMoveStep. Leave the same short-lived light
        // at the displayed pose, with the listener's camera and graphics options.
        static void LeaveLight(Drone drone)
        {
            var manager = DroneManager.Instance;
            if (GlobalSettings.IsGamePaused || GlobalSettings.cameraMode != CameraMode.Drone ||
                !manager.EnableStaleData || drone.IsBraking || drone.isPumpingFuel ||
                manager.EnableStaleDataOnCurrentOnly && manager.CurrentDrone != drone) return;
            Transform spot;
            if (manager.DebugUseCameraArraySpotlight) spot = drone.transform.Find("SpotlightTestCameraArray");
            else if (manager.DebugUseTestSpotlight && drone.Swival != null) spot = drone.Swival.transform.Find("SpotlightTest");
            else spot = drone.transform.Find("Spotlight");
            if (spot != null && spot.GetComponent<Light>() is Light light) manager.DropLight(drone, light);
        }
    }
}
