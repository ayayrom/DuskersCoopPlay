using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    internal static class Authority
    {
        public static bool Replica => (NativePiloting.Game?.Hosting == false || GameSync.Rebuilding) && World.IsLoaded;
        public static bool Simulate() => !Replica || NavigationGuard.Applying;

        public static void Install(ModContext mod)
        {
            mod.Patch(typeof(Events));
            mod.Patch(typeof(ApiInventory.Clock));
            mod.Patch(typeof(ModHazards.Register));
            mod.Patch(typeof(ModHazards.Unload));
            mod.Patch(typeof(CollectorFrame.Reclaim));
            mod.Patch(typeof(CollectorFrame.Report));
            mod.Patch(typeof(BoardingFrame.Advance));
            mod.Patch(typeof(RoomUpdate));
            mod.Patch(typeof(DoorUpdate));
            mod.Patch(typeof(Defense));
            mod.Patch(typeof(SensorFrame.RoomDetection));
            mod.Patch(typeof(SensorFrame.DropDetection));
            mod.Patch(typeof(DropSync.Arming));
            mod.Patch(typeof(EnemySimulation));
            mod.Patch(typeof(EnemySync.ObservedState));
            mod.Patch(typeof(MotionSync.ObservedState));
            mod.Patch(typeof(SlimeContact));
            mod.Patch(typeof(Vent));
            mod.Patch(typeof(EnemyRemoval));
            mod.Patch(typeof(UpgradeSimulation));
            mod.Patch(typeof(DropSync.Simulation));
            Combat.BeforeDamage.Subscribe(mod, hit =>
            {
                if (Replica) hit.Cancel("Waiting for the host's damage result.");
            });
        }

        public static bool LocalAction(string name) =>
            name == "drone.select" || name == "mission.abort" ||
            name == "dialog.ask" || name.StartsWith("console.", StringComparison.Ordinal) || name.StartsWith("view.", StringComparison.Ordinal) ||
            name.StartsWith("ui.", StringComparison.Ordinal) || name.StartsWith("help.", StringComparison.Ordinal);

        [HarmonyPatch]
        static class Events
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(GameEventManager), "Update");
                yield return AccessTools.Method(typeof(VideoFailManager), "Update");
                yield return AccessTools.Method(typeof(BaseShipUpgrade), "Update");
                yield return AccessTools.Method(typeof(Hazards), "Advance");
                yield return AccessTools.Method(typeof(Combat), "Advance");
                yield return AccessTools.Method(typeof(DuskersAPI.Navigation), "Update", Type.EmptyTypes);
                yield return AccessTools.Method(ApiTimers.Doors, "Update");
                yield return AccessTools.Method(ApiTimers.Microphones, "Update");
            }

            static bool Prefix() => !Replica;
        }

        // Replica upgrades receive charge, active state and cooldown from the
        // host. A second Update would fire turrets or cancel remote generators.
        [HarmonyPatch]
        static class UpgradeSimulation
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(BaseDroneUpgrade), "Update");
                yield return AccessTools.Method(typeof(GathererUpgrade), "Update");
            }
            static bool Prefix(BaseDroneUpgrade __instance)
            {
                if (Simulate()) return true;
                if (__instance.IsBlinking) __instance.StopBlinkForUI();
                return false;
            }
        }

        [HarmonyPatch]
        static class EnemySimulation
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(BaseEnemyBrain), "Update");
                yield return AccessTools.Method(typeof(SlimeBrain), "Update");
                yield return AccessTools.Method(typeof(EnemyManager), "CheckForRandomSlimeSpawn");
                yield return AccessTools.Method(typeof(EnemyManager), "CalcEnemyCurrentRoom");
                yield return AccessTools.Method(typeof(EnemyManager), "CalcEnemyCurrentCorridor");
            }
            static bool Prefix() => Simulate();
        }

        [HarmonyPatch(typeof(SlimeEnemy), "OnUpdate")]
        static class SlimeContact
        {
            // Slime animation and scanning share their loop with contact damage.
            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                bool afterAnimation = false;
                foreach (var instruction in instructions)
                {
                    yield return instruction;
                    if (instruction.Calls(AccessTools.Method(typeof(SlimeEnemy), "GrowShrinkSlime"))) afterAnimation = true;
                    if (afterAnimation && instruction.Calls(AccessTools.PropertyGetter(typeof(SlimeEnemy), "IsHibernating")))
                    {
                        yield return CodeInstruction.Call(typeof(Authority), nameof(Simulate));
                        yield return new CodeInstruction(OpCodes.Ldc_I4_0);
                        yield return new CodeInstruction(OpCodes.Ceq);
                        yield return new CodeInstruction(OpCodes.Or);
                        afterAnimation = false;
                    }
                }
            }
        }

        [HarmonyPatch(typeof(EnemyManager), "VaporizeEnemy")]
        static class EnemyRemoval
        {
            static void Postfix(EnemyManager __instance, BaseEnemy __0)
            {
                if (NativePiloting.Game != null) __instance.CollidingEnemies.Remove(__0);
            }
        }

        // Door.Update performs visual work first, then resolves disconnects,
        // blocked closes and pry attempts. Never run those decisions twice.
        [HarmonyPatch(typeof(Door), "Update")]
        static class DoorUpdate
        {
            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
            {
                var code = new List<CodeInstruction>(instructions);
                int start = code.FindIndex(i => i.LoadsField(DoorFrame.Disconnecting)) - 1;
                if (start < 0 || code[start].opcode != OpCodes.Ldarg_0)
                    throw new MissingMethodException("Unknown door simulation.");
                var run = generator.DefineLabel();
                for (int i = 0; i < code.Count; i++)
                {
                    if (i == start)
                    {
                        yield return new CodeInstruction(OpCodes.Call, AccessTools.PropertyGetter(typeof(Authority), "Replica"))
                            .MoveLabelsFrom(code[i]);
                        yield return new CodeInstruction(OpCodes.Brfalse, run);
                        yield return new CodeInstruction(OpCodes.Ret);
                        code[i].labels.Add(run);
                    }
                    yield return code[i];
                }
            }
        }

        [HarmonyPatch(typeof(SwamSpawnVent), "Update")]
        static class Vent
        {
            static bool Prefix() => Simulate();
        }

        // Room.Update interleaves presentation with random damage, pressure and
        // radiation propagation. Skip just the simulation block on replicas.
        [HarmonyPatch(typeof(Room), "Update")]
        static class RoomUpdate
        {
            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
            {
                var code = new List<CodeInstruction>(instructions);
                int start = code.FindIndex(i => i.Calls(AccessTools.PropertyGetter(typeof(Room), "IsFillingWithRadiation"))) - 1;
                int outline = code.FindIndex(i => i.LoadsField(AccessTools.Field(typeof(Room), "notVisitedOutline")));
                int end = outline < 0 ? -1 : code.FindLastIndex(outline,
                    i => i.LoadsField(AccessTools.Field(typeof(GlobalSettings), "cameraMode")));
                if (start < 0 || end <= start || code[start].opcode != OpCodes.Ldarg_0)
                    throw new MissingMethodException("Unknown room simulation.");
                var next = generator.DefineLabel();
                code[end].labels.Add(next);
                for (int i = 0; i < code.Count; i++)
                {
                    if (i == start)
                    {
                        yield return CodeInstruction.Call(typeof(Authority), nameof(Simulate)).MoveLabelsFrom(code[i]);
                        yield return new CodeInstruction(OpCodes.Brfalse, next);
                    }
                    yield return code[i];
                }
            }
        }

        // Preserve native UI updates while preventing a second targeting loop.
        [HarmonyPatch(typeof(DungeonDefense), "Update")]
        static class Defense
        {
            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var armed = AccessTools.Field(typeof(DungeonDefense), "armed");
                foreach (var instruction in instructions)
                {
                    yield return instruction;
                    if (instruction.LoadsField(armed))
                    {
                        yield return CodeInstruction.Call(typeof(Authority), nameof(Simulate));
                        yield return new CodeInstruction(OpCodes.And);
                    }
                }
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
