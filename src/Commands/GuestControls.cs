using System.Collections.Generic;
using DuskersAPI;
using UnityEngine;

namespace CoopPlay
{
    internal sealed class GuestControls
    {
        readonly Queue<PilotInput> orders = new Queue<PilotInput>();
        static int Ship => GlobalSettings.GameState?.ThePlayer?.CurrentDockedDungeon?.InternalId ?? 0;
        int cleared;
        public void Clear()
        {
            orders.Clear();
            cleared++;
        }

        internal static bool Manual
        {
            get
            {
                if (Views.Mode != CameraMode.Drone || CommonMethods.AnyModifierKeysPressed() || MissionControl.IsPaused)
                    return false;
                var focus = Controls.Focus;
                if (focus == InputLayer.Mission) return true;
                // The native console stores its line separately from Unity text fields.
                // It accepts commands and arrow-key piloting at the same time.
                return focus == InputLayer.Text && ConsoleWindow3.Instance?.CommandBeingEntered == true &&
                    AliasUI.Instance?.IsShowing != true &&
                    UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject?
                        .GetComponent<UnityEngine.UI.InputField>()?.isFocused != true;
            }
        }

        public PilotInput Read()
        {
            if (!World.IsLoaded || !GlobalSettings.MissionStarted || Mission.Current?.IsExiting != false || GameSync.Rebuilding)
            {
                Clear();
                return new PilotInput { Ship = Ship };
            }
            var input = orders.Count > 0 && !MissionControl.IsPaused ? orders.Dequeue() : new PilotInput { Ship = Ship };
            // Submit the expansion in one input. No simulation tick or later
            // steering input can slip between navigation and its follow-ups.
            if (input.Chained && orders.Count > 0 && orders.Peek().Chained)
            {
                var followUps = new List<PilotInput>();
                while (orders.Count > 0 && orders.Peek().Chained && orders.Peek().Ship == input.Ship)
                    followUps.Add(orders.Dequeue());
                input.FollowUps = followUps.ToArray();
            }
            var drone = NativePiloting.Selected;
            if (Views.Mode == CameraMode.Drone && drone != null && drone.Number >= 1 &&
                drone.Number <= PilotTable.Drones && !drone.Native.IsDead)
            {
                input.Drone = drone.Number;
                if (Manual)
                    input.Buttons = (Input.GetButton("Up") ? 1 : 0) | (Input.GetButton("Down") ? 2 : 0) |
                        (Input.GetButton("Left") ? 4 : 0) | (Input.GetButton("Right") ? 8 : 0);
            }
            return input;
        }

        public void Command(CommandExecution command, Session game, ModContext mod)
        {
            var requests = new List<PilotInput>();
            string issue = OrderSyntax.Parse(command.Text, game, requests);
            if (issue == null && requests.Count == 0) return; // A local UI command.
            if (issue != null) { command.Cancel(issue); return; }
            if (MissionControl.IsPaused) { command.Cancel("The mission is paused."); return; }
            if (orders.Count + requests.Count > PilotInput.MaxOrders) { command.Cancel("Wait for pending orders."); return; }
            var first = requests[0];
            if (first.Command == Order.Swap && first.SourceSlot == 0)
            {
                command.Cancel(SwapOrders.Open(game, first));
                return;
            }
            if (first.Option == Option.Default && (first.Command == Order.Cannon || first.Command == Order.Overload ||
                first.Command == Order.Solder || first.Command == Order.Destruct))
            {
                int epoch = game.Epoch, generation = game.Generation, original = cleared;
                first.Ship = Ship;
                first.Chained = command.IsPartOfSequence;
                first.OrderRevision = game.Pilots.Revision(first.OrderDrone);
                first.RevisionCaptured = true;
                first.Option = Option.Confirm;
                var prompt = Dialogs.Ask(mod, "Confirm order", "Execute " + Protocol.Line(command.Text) + "?", answer =>
                {
                    if (answer.Button == ModalWindowResult.Yes && NativePiloting.Game == game && game.Epoch == epoch &&
                        game.Generation == generation && original == cleared && game.Stage == Stage.Mission &&
                        !game.Reconnecting && !GameSync.Rebuilding && game.AllReady && orders.Count < PilotInput.MaxOrders)
                        orders.Enqueue(first);
                });
                command.Cancel(prompt.Succeeded ? "Awaiting confirmation." : prompt.Reason);
                return;
            }
            foreach (var request in requests)
                Enqueue(game, request, command.IsPartOfSequence);
            command.Cancel(game.Hosting ? "Order queued." : "Order sent to host.");
        }

        internal bool Enqueue(Session game, PilotInput input, bool chained = false)
        {
            if (orders.Count >= PilotInput.MaxOrders) return false;
            input.Ship = Ship;
            input.Chained = chained;
            input.RevisionCaptured = true;
            input.OrderRevision = game.Pilots.Revision(input.OrderDrone);
            if (input.Target > 0 && input.Target <= PilotTable.Drones)
                input.TargetRevision = game.Pilots.Revision(input.Target);
            orders.Enqueue(input);
            return true;
        }
    }
}
