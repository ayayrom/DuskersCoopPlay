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
        public static bool Replica => NativePiloting.Game?.Hosting == false && World.IsLoaded;
        public static bool Simulate() => !Replica || NavigationGuard.Applying;

        public static void Install(ModContext mod)
        {
            mod.Patch(typeof(Events));
            mod.Patch(typeof(RoomUpdate));
            mod.Patch(typeof(Defense));
            Combat.BeforeDamage.Subscribe(mod, hit =>
            {
                if (Replica) hit.Cancel("Waiting for the host's damage result.");
            });
        }

        public static bool LocalAction(string name) =>
            name == "drone.select" || name == "mission.abort" ||
            name.StartsWith("console.", StringComparison.Ordinal) || name.StartsWith("view.", StringComparison.Ordinal) ||
            name.StartsWith("ui.", StringComparison.Ordinal) || name.StartsWith("help.", StringComparison.Ordinal);

        [HarmonyPatch(typeof(GameEventManager), "Update")]
        static class Events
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
                setters.Add(key, setter = AccessTools.PropertySetter(type, name));
            setter.Invoke(instance, new[] { value });
        }
    }
}
