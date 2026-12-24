using System;
using System.IO;
using DuskersAPI;
using UnityEngine;

namespace CoopPlay
{
    // Compare against what we actually installed last tick. Comparing against
    // the incoming frame would treat every real hit and spawn as local drift.
    internal sealed class Reconciliation
    {
        WorldFrame previous;
        int applied, missedEvents;
        string reportedMapIssue;
        float nextRequest, nextAudit;
        byte[] savedFleet, savedProgress, savedMods;
        public int Divergences { get; private set; }
        public string Reason { get; private set; }

        public void ForgetMission() => previous = null;

        public void Clear()
        {
            previous = null;
            applied = missedEvents = Divergences = 0;
            savedFleet = savedProgress = savedMods = null;
            reportedMapIssue = null;
            nextRequest = nextAudit = 0;
            Reason = null;
        }

        // Audit the chart and objective fields that actually live on a guest.
        // The host's display-only log pages have no corresponding guest files.
        static byte[] Progress()
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                StarChart.Write(writer);
                CampaignJournal.WriteProgress(writer);
                return stream.ToArray();
            }
        }

        public void CaptureMap(LocalPlayer player)
        {
            previous = null;
            reportedMapIssue = null;
            savedFleet = FleetFrame.Capture(player);
            savedProgress = Progress();
            savedMods = Multiplayer.CaptureState();
            nextAudit = Time.realtimeSinceStartup + 1;
        }

        public void CheckMap(Session game, LocalPlayer player, bool replacing = false)
        {
            float now = Time.realtimeSinceStartup;
            if (savedFleet == null || !replacing && now < nextAudit || !game.AllReady || Travel.IsMoving) return;
            nextAudit = now + 1;
            string issue = !Protocol.Matches(FleetFrame.Capture(player), savedFleet) ? "Fleet mismatch" :
                !Protocol.Matches(Progress(), savedProgress) ? "Chart or objective mismatch" :
                !Protocol.Matches(Multiplayer.CaptureState(), savedMods) ? "Shared mod state mismatch" : null;
            if (issue == null) return;
            if (!replacing)
            {
                if (Repair(game, issue)) reportedMapIssue = issue;
                return;
            }
            // A periodic checkpoint may repair drift before the next audit
            // or during the request cooldown. Record it without another fetch.
            if (reportedMapIssue != issue) Divergences++;
            Reason = issue;
        }

        public bool CheckMission(Session game, WorldFrame frame, GameSync sync, RoomHandle[] rooms, DoorHandle[] doors)
        {
            bool full = game.FullUpdates != applied;
            applied = game.FullUpdates;
            savedFleet = savedProgress = savedMods = null;
            reportedMapIssue = null;
            var reference = previous;
            previous = frame;
            if (full || reference == null || reference.Dock != frame.Dock || !reference.Started) return true;
            if (game.Reconnecting || !game.AllReady || !GlobalSettings.MissionStarted) return false;
            foreach (var drone in reference.Drones)
                if (!drone.Matches(OrderSyntax.Find(drone.Number))) return Repair(game, "Drone " + drone.Number);
            foreach (var enemy in reference.Enemies)
                if (!enemy.Matches(sync.Enemies)) return Repair(game, "Enemy " + enemy.Id);
            if (!reference.Salvage.MatchesCargo()) return Repair(game, "Gathered cargo");
            if (Deployables.All.Length < reference.Drops.Length) return Repair(game, "Deployed equipment");
            for (int i = 0; i < rooms.Length; i++)
                if (!reference.Rooms[i].Matches(rooms[i])) return Repair(game, "Room " + rooms[i].Label);
            for (int i = 0; i < doors.Length; i++)
                if (!reference.Doors[i].Matches(doors[i])) return Repair(game, "Door " + doors[i].Label);
            return false;
        }

        public bool Repair(Session game, string reason)
        {
            float now = Time.realtimeSinceStartup;
            if (now < nextRequest) return false;
            Reason = reason;
            Divergences++;
            nextRequest = now + 2;
            game.RequestResync();
            return true;
        }

        public void ReportOverflow(Session game, ModContext mod)
        {
            if (missedEvents == game.EventOverflows) return;
            missedEvents = game.EventOverflows;
            const string line = "A connection fell behind. Refreshing from host state.";
            if (ConsoleWindow3.Instance != null) MissionMessages.Local(line, ConsoleMessageType.Warning);
            else Screens.Notify(mod, line, 4);
        }

        static void Print(string line) => MissionMessages.Local(line, ConsoleMessageType.Healthy);

        public void Command(CommandExecution command, Session game, MotionSync motion)
        {
            string text = command.Text.Trim().ToLowerInvariant();
            if (text == "coop sync")
            {
                game.RequestResync();
                command.Cancel(game.Hosting ? "Refreshing all operators." : "Requested full host state.");
                return;
            }
            if (text == "coop net")
            {
                Print(game.Stage + "  tick " + game.TickNumber + "  " + game.UpdatesPerSecond.ToString("0.0") +
                    " Hz  ready " + game.ReadyCount + "/" + game.Count);
                Print("KiB/s  in " + (game.ReceiveRate / 1024).ToString("0.0") +
                    "  out " + (game.SendRate / 1024).ToString("0.0") + "  reconnects " + game.Reconnects +
                    "  sync pauses " + game.SyncPauses);
                if (game.Hosting)
                {
                    for (int i = 0; i < game.Players.Length; i++)
                        if (i != game.HostSlot && game.Players[i] != null) Print(game.Players[i] + "  " +
                            (game.Latency(i) * 1000).ToString("0") + " ms RTT");
                }
                else Print((game.RoundTrip * 1000).ToString("0") + " ms RTT  corrections " +
                    motion.Corrections + "  full updates " + game.FullUpdates);
                if (Reason != null) Print("Last mismatch  " + Reason);
                command.Cancel("Resyncs " + game.Resyncs + "  event overflows " + game.EventOverflows +
                    (game.Hosting ? "  rejected inputs " + game.RejectedInputs : "  mismatches " + Divergences));
                return;
            }
            if (text == "coop routes")
            {
                var rooms = DungeonManager.Instance.rooms;
                int active = 0;
                foreach (var drone in World.Drones)
                {
                    var route = motion.Route(drone.Native);
                    if (route == null) continue;
                    string target = route.Room >= 0 && route.Room < rooms.Length ? " to " + rooms[route.Room].LabelSimple : "";
                    Print("Drone " + drone.Number + "  " + route.State + target +
                        "  " + (route.Points?.Length ?? 0) + " waypoints remaining");
                    active++;
                }
                command.Cancel(active + " active routes.");
                return;
            }
            if (text == "coop hazards")
            {
                foreach (var hazard in HazardFrame.Active) Print(hazard.Describe(MissionControl.Seconds));
                command.Cancel(HazardFrame.Active.Length + " active hazards.");
                return;
            }
            if (text == "coop pilots")
            {
                for (int d = 1; d <= PilotTable.Drones; d++)
                {
                    var drone = World.FindDrone(d);
                    if (drone == null || drone.Native.IsDead) continue;
                    int slot = game.Pilots.Owner(d);
                    int position = game.Pilots.Position(d, game.Slot);
                    Print("Drone " + d + "  " + (slot < 0 ? "Available" : game.Players[slot]) +
                        (position > 0 ? "  Queue position " + position : ""));
                }
                command.Cancel("Enter schematic view to release control.");
                return;
            }
            Print("nav, stop, open, close, dock, generator, gather, tow, loot, swap and equipped upgrades.");
            Print("swap [drone] [slot] [target] [slot]    loot [drone] [upgrade] [target]");
            command.Cancel("coop pilots    coop net    coop sync    coop hazards    coop routes");
        }
    }
}
