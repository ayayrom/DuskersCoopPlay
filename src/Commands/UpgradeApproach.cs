using Duskers.DroneStates;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    [HarmonyPatch(typeof(StateMoveToAndExecuteCommand), "Update")]
    internal static class UpgradeApproach
    {
        static void Prefix(DroneBrain ____brain, GameObject ____targetObject, ExecutedCommand ____commandToExecute,
            ref CollisionType ____collisionType)
        {
            if (____collisionType != CollisionType.CenterIntersect || NativePiloting.Game?.Hosting != true ||
                Authority.Replica || ____targetObject == null) return;
            string verb = ____commandToExecute?.Command?.CommandNameLower;
            if (verb != "gather" && verb != "pickup") return;

            // Overlap suppresses the native timeout, even when the drone center
            // cannot reach a tiny pile. Use the gatherer's own pickup range and
            // let the state perform its usual transition and command dispatch.
            if (____targetObject.GetComponent<FuelAccess>() != null ||
                ____targetObject.GetComponent<LootItem>() != null &&
                ____brain.ThisDrone.GetComponent<Collider>().bounds.Contains(____targetObject.transform.position))
                ____collisionType = CollisionType.BoundsIntesect;
        }
    }
}
