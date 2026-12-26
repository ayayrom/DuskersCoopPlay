using System.Collections.Generic;
using System.Reflection.Emit;
using Duskers.DroneStates;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Keep native steering, collision handling, cancellation and command dispatch.
    // Its generic arrival tests can be stricter than the actual upgrade checks.
    [HarmonyPatch(typeof(StateMoveToAndExecuteCommand), "Update")]
    internal static class UpgradeApproach
    {
        static bool InReach(bool reached, DroneBrain brain, GameObject target, ExecutedCommand command)
        {
            if (reached || NativePiloting.Game?.Hosting != true || Authority.Replica) return reached;
            var drone = brain.ThisDrone;
            switch (command?.Command?.CommandNameLower)
            {
                case "gather":
                case "pickup":
                    // A pile can be inside the drone while its own tiny collider
                    // excludes the drone's center. Overlap also disables timeout.
                    if (target.GetComponent<LootItem>() != null)
                        return drone.GetComponent<Collider>().bounds.Contains(target.transform.position);
                    return target.GetComponent<FuelAccess>() != null &&
                        drone.GetComponent<Collider>().bounds.Intersects(target.GetComponent<Collider>().bounds);
                case "pry":
                    var bounds = target.GetComponent<Collider>().bounds;
                    bounds.Expand(0.3f); // PryUpgrade.ExecuteCommand
                    return bounds.Intersects(drone.GetComponent<Collider>().bounds);
                default: return false;
            }
        }

        // Aim for the room side of the doorway before turning into the corridor.
        // Steering straight at its center can pin the drone against the wall.
        static void Postfix(DroneBrain ____brain, GameObject ____targetObject, ExecutedCommand ____commandToExecute)
        {
            if (____commandToExecute?.Command?.CommandNameLower != "pry" || NativePiloting.Game?.Hosting != true ||
                Authority.Replica || ____targetObject == null || ____brain.SteeringBehaviors.Target != ____targetObject) return;
            var drone = ____brain.ThisDrone;
            var door = ____targetObject.GetComponent<Corridor>()?.door;
            if (door == null || drone.CurrentRoom == null) return;
            foreach (var point in NavigationHelper.GetWaypoints())
            {
                if (point == null || point.Door != door || point.Room != drone.CurrentRoom || point.AuxWaypoint == null) continue;
                var entry = point.AuxWaypoint;
                if (((Vector2)(drone.Position - entry.transform.position)).sqrMagnitude > 0.36f)
                    ____brain.SteeringBehaviors.SetTarget(entry);
                return;
            }
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var contains = AccessTools.Method(typeof(Bounds), nameof(Bounds.Contains));
            var intersects = AccessTools.Method(typeof(Bounds), nameof(Bounds.Intersects));
            var state = typeof(StateMoveToAndExecuteCommand);
            foreach (var op in instructions)
            {
                yield return op;
                if (!op.Calls(contains) && !op.Calls(intersects)) continue;
                foreach (var field in new[] { "_brain", "_targetObject", "_commandToExecute" })
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Ldfld, AccessTools.Field(state, field));
                }
                yield return CodeInstruction.Call(typeof(UpgradeApproach), nameof(InReach));
            }
        }
    }
}
