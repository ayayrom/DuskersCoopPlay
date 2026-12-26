using System.IO;
using DuskersAPI;

namespace CoopPlay
{
    internal sealed partial class GameSync
    {
        // A checkpoint contains only decoded wire data. None of the destroyed
        // scene's Unity objects, callbacks or command instances survive a transfer.
        internal sealed class MissionCheckpoint
        {
            internal int Epoch, Generation;
            internal byte[] Campaign, Boarding;
            internal WorldFrame Frame;
            internal MissionMemory Memory;
            internal string Title, Briefing;
            internal ExitManifest Exit;
            internal bool ManualPause;
        }

        MissionCheckpoint accepted, resuming;
        MissionMemory memory;
        bool primed;
        internal static bool Rebuilding => Active?.resuming != null;

        void RememberMission(WorldFrame frame)
        {
            if (!Guest || !frame.Started || game.Stage != Stage.Mission || game.RestoreFrame == null ||
                game.RestoreCampaign == null || memory == null || memory.Data != game.MissionData) return;
            accepted = new MissionCheckpoint {
                Epoch = game.Epoch, Generation = game.Generation, Campaign = game.RestoreCampaign,
                Boarding = game.RestoreFrame, Frame = frame, Memory = memory,
                ManualPause = frame.Paused && !game.Synchronizing
            };
        }

        void FollowDeparture(WorldFrame frame, MissionSnapshot mission, int slot)
        {
            if (mission.IsExiting)
            {
                if (accepted?.Exit != null) accepted.Exit.Result = frame.Results;
                frame.Results.Follow(Departure.Locked);
                return;
            }
            if (game.MissionData == null || ConsoleWindow3.Instance == null || MissionLog.Reading) return;
            var manifest = ExitManifest.Read(game.MissionData, frame);
            if (!mission.HasStarted && !MissionControl.Start(true).Succeeded) return;
            ApplyState(manifest.World, mission, slot);
            manifest.Apply();
            if (game.RestoreFrame != null && game.RestoreCampaign != null)
                accepted = new MissionCheckpoint {
                    Epoch = game.Epoch - 1, Generation = game.Generation, Campaign = game.RestoreCampaign,
                    Boarding = game.RestoreFrame, Frame = manifest.World, Exit = manifest
                };
        }

        // TrackOwner has already verified the boarding digest, advanced the
        // generation and selected the successor using the lobby membership.
        internal MissionCheckpoint PromotionCheckpoint()
        {
            if (!Guest || !game.Hosting || !game.RestartMission || accepted == null ||
                game.InterruptedMission != accepted.Epoch || game.Generation != accepted.Generation + 1 ||
                !Protocol.Matches(accepted.Campaign, game.RestoreCampaign) ||
                !Protocol.Matches(accepted.Boarding, game.RestoreFrame)) return null;
            accepted.Title = MissionLog.Title;
            accepted.Briefing = MissionLog.Briefing;
            return accepted;
        }

        void FollowPilot()
        {
            int drone = game.Pilots.Assignment(game.Slot);
            if (drone != 0) Views.Switch(CameraMode.Drone, World.FindDrone(drone));
        }

        void ResumeMission(MissionSnapshot mission)
        {
            if (MissionLog.Reading ||
                GameEventManager.Instance == null || EnemyManager.Instance == null) return;
            var frame = resuming.Frame;
            var player = GlobalSettings.GameState.ThePlayer;
            if (frame.Galaxy != GalaxySaveFile.CurrentGalaxyID || frame.Dock != player.CurrentDockedDungeon.InternalId ||
                frame.SystemId != player.CurrentStarSystem.InternalId)
                throw new InvalidDataException("Recovered mission location differs from boarding.");

            following = true;
            try
            {
                // No log is generated when replaying a stored boarding scene.
                if (GlobalSettings.ShowingGameOverlayWindow && !MissionControl.CompleteBriefing().Succeeded) return;
                if (!primed)
                {
                    // Validate layout and create missing drops, drones and enemies.
                    // Let Unity initialize those objects before restoring references.
                    ApplyState(frame, mission, game.Slot);
                    primed = true;
                    return;
                }
                game.Ready();
                if (!game.AllReady) return;
                if (!mission.HasStarted && !MissionControl.Start(true).Succeeded)
                    throw new InvalidDataException("Could not resume the recovered mission.");
                if (!MissionControl.SetTimer(frame.Seconds).Succeeded ||
                    frame.Speed > 0 && frame.Speed != MissionControl.Speed && !MissionControl.SetSpeed(frame.Speed).Succeeded)
                    throw new InvalidDataException("Could not restore the mission clock.");
                ApplyState(frame, mission, game.Slot);
                MissionLog.Restore(resuming.Title, resuming.Briefing);
                if (resuming.Exit != null)
                {
                    frame.PrepareContinuation(mission.Id)?.Invoke();
                    resuming.Exit.Apply();
                    game.Begin(Stage.Exiting, frame.Dock);
                    resuming = null;
                    primed = false;
                    return;
                }
                resuming.Memory.Apply();
                frame.Equipment.Apply();
                frame.Hazards.Apply();
                frame.Systems.Apply();
                Drops.Promote(mission.Id);
                frame.BoardingShip?.ResumePassengers(this);
                Enemies.Promote(frame.Enemies);
                // Bind actors and let native state entry finish consuming its initial
                // rolls before restoring the authority's random streams and shots.
                frame.PrepareContinuation(mission.Id, promote: true)?.Invoke();
                // The API never restores pending commands. Rebuild only the supported
                // approaches after route restoration has discarded stale orders.
                foreach (var state in frame.Drones)
                {
                    bool approach = state.Route?.State == "MoveAndExecuteCommand";
                    if (state.Salvage || !approach && !state.Pumping) continue;
                    var drone = OrderSyntax.Find(state.Number);
                    if (drone == null || drone.IsDead || drone.IsInSpace || drone.isBeingPulledOut) continue;
                    if (approach) state.Route.ResumeCommand(drone);
                    if (state.Pumping && drone.isPumpingFuel ||
                        approach && state.Route.IsGatherApproach && drone.brain?.CurrentState == state.Route.State)
                        EquipmentState.ResumeGathering(drone, state);
                }
                RefreshAvailable();
                game.ResumePilots();
                foreach (var state in frame.Drones) QueuedOrder.Resume(game, state.Pending);
                FollowPilot();
                // The previous authority's network pause has expired. A manual
                // pause belongs to the crew and must survive until they resume.
                if (resuming.ManualPause && !MissionControl.IsPaused && !MissionControl.Pause().Succeeded)
                    throw new InvalidDataException("Could not restore the mission pause.");
                resuming = null;
                primed = false;
            }
            finally { following = false; }
            game.Broadcast(new WorldEvent(EventKind.Console, message: "Mission recovered. Check pending orders before reissuing them.") {
                Severity = (byte)ConsoleMessageType.Healthy
            });
        }
    }
}
