using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Route each drone's native steering loop to its pilot. This preserves native
    // speed, braking, collision checks, auto-navigation and towing for remote pilots
    // without temporarily changing the host's CurrentDrone, camera or terminal.
    [HarmonyPatch(typeof(Drone), "Update")]
    internal static class NativePiloting
    {
        internal static Session Game;
        static bool Online() => Game != null;
        internal static bool Predicting(Drone drone)
        {
            if (Game == null || Game.Hosting || !Game.AllReady || Game.Synchronizing || Game.Stage != Stage.Mission ||
                drone == null || drone.isBeingPulledOut || drone.IsInSpace ||
                !GuestControls.Manual || DroneManager.Instance.CurrentDrone != drone) return false;
            var input = Game.LocalInput;
            return input.Epoch == Game.Epoch && input.Drone == drone.DroneNumber && input.Buttons != 0 &&
                input.Revision == Game.Pilots.Revision(input.Drone) && Game.Pilots.Owner(input.Drone) == Game.Slot;
        }
        static bool Controlled(Drone drone)
        {
            int d = drone.DroneNumber;
            if (GameSync.Rebuilding || !Game.AllReady || Game.Synchronizing || !GlobalSettings.MissionStarted ||
                d < 1 || d > PilotTable.Drones ||
                drone.IsUnderShipControl || drone.IsBeingSwapped || drone.IsDead || drone.IsInSpace ||
                drone.IsDisabledButAlive || drone.IsBeingTowed || drone.isPumpingFuel) return false;
            int owner = Game.Pilots.Owner(d);
            return owner >= 0 && (Game.Hosting || owner == Game.Slot);
        }

        static bool Button(string name, Drone drone)
        {
            if (Game == null) return Input.GetButton(name);
            int bit = name == "Up" ? 1 : name == "Down" ? 2 : name == "Left" ? 4 : 8;
            if (!Game.Hosting) return Predicting(drone) && (Game.LocalInput.Buttons & bit) != 0;
            return (Game.Buttons(drone.DroneNumber, Time.realtimeSinceStartup) & bit) != 0;
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            var button = AccessTools.Method(typeof(Input), "GetButton", new[] { typeof(string) });
            int first = code.FindIndex(i => i.Calls(button));
            int swapped = code.FindLastIndex(first, i => i.Calls(AccessTools.PropertyGetter(typeof(Drone), "IsBeingSwapped")));
            int ship = code.FindLastIndex(swapped, i => i.Calls(AccessTools.PropertyGetter(typeof(Drone), "IsUnderShipControl")));
            int gate = code.FindLastIndex(ship, i => i.LoadsField(AccessTools.Field(typeof(GlobalSettings), "cameraMode")));
            if (gate < 0 || code[swapped + 1].opcode != OpCodes.Brfalse || code[ship + 1].opcode != OpCodes.Brtrue ||
                code.FindAll(i => i.Calls(button)).Count != 6)
                throw new MissingMethodException("Unrecognized Duskers steering loop.");
            var armed = AccessTools.Field(typeof(Drone), "isInSelfDestructMode");
            if (code.FindAll(i => i.LoadsField(armed)).Count != 1)
                throw new MissingMethodException("Unrecognized self-destruct loop.");
            // The second check enters the ejection loop, which applies random
            // damage and rolls Collector recovery. Keep the first steering gate intact.
            var pulled = AccessTools.PropertyGetter(typeof(Drone), "isBeingPulledOut");
            int eject = code.FindLastIndex(i => i.Calls(pulled));
            Label vanilla = generator.DefineLabel();
            for (int i = 0; i < code.Count; i++)
            {
                var instruction = code[i];
                if (i == gate)
                {
                    yield return CodeInstruction.Call(typeof(NativePiloting), nameof(Online)).MoveLabelsFrom(instruction);
                    yield return new CodeInstruction(OpCodes.Brfalse, vanilla);
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return CodeInstruction.Call(typeof(NativePiloting), nameof(Controlled));
                    yield return new CodeInstruction(OpCodes.Brtrue, code[swapped + 1].operand);
                    yield return new CodeInstruction(OpCodes.Br, code[ship + 1].operand);
                    instruction.labels.Add(vanilla);
                }
                if (instruction.Calls(button))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                    yield return CodeInstruction.Call(typeof(NativePiloting), nameof(Button));
                }
                else yield return instruction;
                // Replicas display the host's fuse. Only the host may count down,
                // emit warnings or detonate, even when packets stop arriving.
                if (instruction.LoadsField(armed) || i == eject)
                {
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.PropertyGetter(typeof(Authority), "Replica"));
                    yield return new CodeInstruction(OpCodes.Ldc_I4_0);
                    yield return new CodeInstruction(OpCodes.Ceq);
                    yield return new CodeInstruction(OpCodes.And);
                }
            }
        }
    }

    // A remote drone receives the host's route and collision outcome. Only local
    // prediction should integrate another force on the guest between samples.
    [HarmonyPatch(typeof(DroneBrain), "Update")]
    internal static class RemoteSteering
    {
        static bool Prefix(DroneBrain __instance) => NativePiloting.Game == null ||
            !Authority.Replica || NativePiloting.Predicting(__instance.ThisDrone);
    }
}
