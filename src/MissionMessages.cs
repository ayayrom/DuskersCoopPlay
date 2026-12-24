using System;
using System.Collections.Generic;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // Session.Delivery supplies the mission epoch, ordered sequence and acknowledgement.
    // Only native display calls cross the wire. Never feed output back into the parser.
    internal static class MissionMessages
    {
        static int local, submission, system, epoch;
        static readonly Queue<WorldEvent> waiting = new Queue<WorldEvent>();
        internal static List<WorldEvent> Order;

        internal static void Install(ModContext mod)
        {
            mod.Patch(typeof(Submission));
            mod.Patch(typeof(SystemNotice));
            mod.Patch(typeof(ConsoleNotice));
        }

        internal static void Clear()
        {
            waiting.Clear();
            epoch = 0;
        }

        [HarmonyPatch]
        static class Submission
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (var method in AccessTools.GetDeclaredMethods(typeof(ConsoleWindow3)))
                    if (method.Name == "AttemptExecuteCommand" || method.Name == "ProcessCommandText")
                        yield return method;
            }

            // Run before DuskersAPI can reject an alias or command in its own prefix.
            [HarmonyPriority(Priority.First)]
            static void Prefix() => submission++;
            static void Finalizer() => submission--;
        }

        [HarmonyPatch(typeof(SystemMessageManager), "ShowSystemMessageInternal")]
        static class SystemNotice
        {
            static bool Prefix(string __0, ConsoleMessageType __1, SystemMessageImageType __2, out bool __state)
            {
                __state = Capture(EventKind.SystemMessage, __0, __1, __2);
                if (__state) system++;
                return __state;
            }

            static void Finalizer(bool __state) { if (__state) system--; }
        }

        [HarmonyPatch(typeof(ConsoleWindow3), "SendConsoleResponse")]
        static class ConsoleNotice
        {
            // The native system banner also prints to the terminal.
            static bool Prefix(string __0, ConsoleMessageType __1) =>
                system > 0 || Capture(EventKind.Console, __0, __1, SystemMessageImageType.None);
        }

        static bool Capture(EventKind kind, string text, ConsoleMessageType severity, SystemMessageImageType icon)
        {
            var game = NativePiloting.Game;
            if (local > 0 || submission > 0 || game == null || game.Stage != Stage.Mission ||
                !World.IsLoaded || string.IsNullOrEmpty(text)) return true;
            if (Authority.Replica) return false;
            if (text.Length > 10922 || text.IndexOf('\0') >= 0 ||
                !Enum.IsDefined(typeof(ConsoleMessageType), severity) || !Enum.IsDefined(typeof(SystemMessageImageType), icon))
                return true;
            var value = new WorldEvent(kind, message: text) { Severity = (byte)severity, Icon = (byte)icon };
            if (Order != null)
            {
                // Buffer native output until the host knows whether the order succeeded.
                Order.Add(value);
                return false;
            }
            for (int i = 0; i < game.Players.Length; i++) if (i != game.HostSlot) game.Notify(i, value);
            return true;
        }

        internal static void Local(string text, ConsoleMessageType type)
        {
            local++;
            try { ConsoleWindow3.SendConsoleResponse(text, type); }
            finally { local--; }
        }

        internal static void Receive(Session game, WorldEvent value)
        {
            if (epoch != game.Epoch) Clear();
            epoch = game.Epoch;
            if (waiting.Count == 8192) waiting.Dequeue();
            waiting.Enqueue(value);
            Flush(game);
        }

        internal static void Flush(Session game)
        {
            if (waiting.Count == 0) return;
            if (game.Stage != Stage.Mission || game.Epoch != epoch) { Clear(); return; }
            if (!World.IsLoaded || ConsoleWindow3.Instance == null || SystemMessageManager.Instance == null) return;
            local++;
            try
            {
                while (waiting.Count > 0)
                {
                    var value = waiting.Dequeue();
                    var type = (ConsoleMessageType)value.Severity;
                    if (value.Kind == EventKind.SystemMessage)
                        SystemMessageManager.ShowSystemMessage(value.Message, type, (SystemMessageImageType)value.Icon);
                    else ConsoleWindow3.SendConsoleResponse(value.Message, type);
                }
            }
            finally { local--; }
        }
    }
}
