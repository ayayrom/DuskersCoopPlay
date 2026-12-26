using System;
using System.Collections.Generic;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    internal static class Authority
    {
        public static bool Replica => (NativePiloting.Game?.Hosting == false || GameSync.Rebuilding) && World.IsLoaded;
        static SimulationSystem Suspended()
        {
            var game = NativePiloting.Game;
            if (game == null || game.Hosting && !game.Restoring && !GameSync.Rebuilding) return SimulationSystem.None;
            if (!World.IsLoaded) return SimulationSystem.Equipment;
            var mask = SimulationSystem.All;
            if (NavigationGuard.Applying)
                mask &= ~(SimulationSystem.Enemies | SimulationSystem.Equipment | SimulationSystem.Devices);
            return mask;
        }

        public static void Install(ModContext mod, Func<bool> reloading)
        {
            // Ownership can change before Unity runs the old rooms' final
            // Update. The session and console have already detached then.
            // Don't let a puncture eject a recovered passenger a second time.
            Simulation.Control(mod, () => reloading() ? SimulationSystem.All : Suspended(), NativePiloting.Read);
            mod.Patch(typeof(AliasInput));
            mod.Patch(typeof(QueuedOrder));
            mod.Patch(typeof(QueuedOrder.GatherFinished));
            mod.Patch(typeof(QueuedOrder.Disabled));
            mod.Patch(typeof(UpgradeApproach));
            mod.Patch(typeof(SwapOrders.Submit));
            mod.Patch(typeof(SwapOrders.Refresh));
            mod.Patch(typeof(EquipmentState.SlotChanges));
            mod.Patch(typeof(CollectorFrame.Breach));
            mod.Patch(typeof(CollectorFrame.Ejection));
            mod.Patch(typeof(CollectorFrame.Stowed));
            mod.Patch(typeof(CollectorFrame.RecoverDrop));
            mod.Patch(typeof(CollectorFrame.Reclaim));
            mod.Patch(typeof(CollectorFrame.Report));
            mod.Patch(typeof(EnemySync.ObservedState));
            mod.Patch(typeof(MotionSync.ObservedState));
            mod.Patch(typeof(MotionSync.ObservedMovement));
            mod.Patch(typeof(MotionSync.SlotHighlight));
            mod.Patch(typeof(DroneFrame.WreckVisual));
            mod.Patch(typeof(EnemyRemoval));
        }

        public static bool LocalAction(string name) =>
            name == "drone.select" || name == "mission.abort" ||
            name == "dialog.ask" || name == "dialog.prompt" || name.StartsWith("console.", StringComparison.Ordinal) || name.StartsWith("view.", StringComparison.Ordinal) ||
            name.StartsWith("ui.", StringComparison.Ordinal) || name.StartsWith("help.", StringComparison.Ordinal);

        [HarmonyPatch(typeof(EnemyManager), "VaporizeEnemy")]
        static class EnemyRemoval
        {
            static void Postfix(EnemyManager __instance, BaseEnemy __0)
            {
                if (NativePiloting.Game != null) __instance.CollidingEnemies.Remove(__0);
            }
        }

        // Use registered native setters for presentation and transition side effects
        // when they exist. Only assign private state when the host and guest differ.
        static readonly Dictionary<string, MethodInfo> setters = new Dictionary<string, MethodInfo>();
        public static void Set(object instance, string name, object value)
        {
            Type type = instance.GetType();
            string key = type.FullName + "." + name;
            if (!setters.TryGetValue(key, out var setter))
            {
                // Inherited properties such as BaseEnemyBrain.CollisionTarget
                // expose their private setter only on the declaring type.
                for (var owner = type; owner != null && setter == null; owner = owner.BaseType)
                    setter = owner.GetProperty(name, BindingFlags.Instance | BindingFlags.DeclaredOnly |
                        BindingFlags.Public | BindingFlags.NonPublic)?.GetSetMethod(true);
                if (setter == null) throw new MissingMethodException(type.FullName, "set_" + name);
                setters.Add(key, setter);
            }
            setter.Invoke(instance, new[] { value });
        }
    }
}
