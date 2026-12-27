using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Vanilla stops the mission clock and every drone while editing aliases.
    // In co-op the editor owns local input, but the simulation must keep running.
    [HarmonyPatch]
    internal static class AliasInput
    {
        // The editor hides the console before reading the file and truncates
        // it on save. Check both permissions before giving it input focus.
        public static bool CanEdit()
        {
            try
            {
                using (File.Open(GameFileHelper.AliasFullPath(), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    return true;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                return false;
            }
        }

        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(GameplayManager), "Update");
            yield return AccessTools.Method(typeof(DroneManager), "Update");
            yield return AccessTools.Method(typeof(Drone), "Update");
        }

        static bool Suspend(AliasUI editor) => NativePiloting.Game == null && editor.IsShowing;
        static bool LocalInput(bool pressed) => pressed && (NativePiloting.Game == null || !AliasUI.Instance.IsShowing);

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var showing = AccessTools.PropertyGetter(typeof(AliasUI), nameof(AliasUI.IsShowing));
            // GameplayManager checks once to keep the console hidden and again
            // to skip the rest of Update. Leave the first check intact.
            var gate = code.FindLast(i => i.Calls(showing));
            foreach (var op in code)
            {
                if (op == gate)
                    yield return CodeInstruction.Call(typeof(AliasInput), nameof(Suspend)).MoveLabelsFrom(op);
                else yield return op;

                // DuskersAPI routes GetButton through the pilot's network input.
                // GuestControls.Manual already suppresses the editor's own steering.
                if (op.operand is MethodInfo method && method.DeclaringType == typeof(Input) &&
                    method.ReturnType == typeof(bool) && method.Name != nameof(Input.GetButton))
                    yield return CodeInstruction.Call(typeof(AliasInput), nameof(LocalInput));
            }
        }
    }
}
