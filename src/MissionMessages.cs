using System;
using System.Collections.Generic;
using DuskersAPI;

namespace CoopPlay
{
    // Session.Delivery supplies the mission epoch, ordered sequence and acknowledgement.
    // Only native display calls cross the wire. Never feed output back into the parser.
    internal static class MissionMessages
    {
        static int local, epoch;
        static readonly Queue<WorldEvent> waiting = new Queue<WorldEvent>();
        internal static List<WorldEvent> Order;

        internal static void Install(ModContext mod)
        {
            Terminal.Output.Subscribe(mod, message =>
            {
                if (message.IsCancelled || message.DuringCommand) return;
                var kind = message.IsBanner ? EventKind.SystemMessage : EventKind.Console;
                if (!Capture(kind, message.Text, message.Severity, message.Icon))
                    message.Cancel("Waiting for the authoritative message.");
            });
        }

        internal static void Clear()
        {
            waiting.Clear();
            epoch = 0;
        }

        static bool Capture(EventKind kind, string text, ConsoleMessageType severity, SystemMessageImageType icon)
        {
            var game = NativePiloting.Game;
            if (local > 0 || game == null || game.Stage != Stage.Mission ||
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
