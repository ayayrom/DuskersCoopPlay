using System;
using CoopPlay;
using DuskersAPI;

public sealed partial class Probe
{
    bool GatherTransfer => scenario == "gather-approach" || scenario == "gather-pump";

    // Transfer a paused gather-all on either side of the pump approach.
    // On approach, restore a second drone's named tow order at the same time.
    void TransferGather()
    {
        bool approaching = scenario == "gather-approach";
        if (step == 7)
        {
            if (!Together("loaded-pump")) return;
            if (Host)
            {
                ClearGeneratedEnemies();
                if (approaching)
                {
                    Fit(3, DroneUpgradeType.Tow);
                    Mark("tow-target", PlaceHardware(World.FindDrone(3).Native, 1.8f).TowId);
                }
                var room = Array.Find(World.Rooms, r => r.ItemsOfType<FuelAccess>().Length > 0);
                Check(room != null, "Missing fuel access");
                pump = room.ItemsOfType<FuelAccess>()[0];
                Ok(room.Discover());
                Ok(room.SetExplored(true));
                pump.Scanned();
                pump.countPropulsionFuel = 3;
                pump.countJumpFuel = 0;
                pump.hasBeenAccessedAtLeastOnce = true;
                var center = NavigationHelper.GetMainRoomWaypoint(room.Native).transform.position;
                var drone = World.FindDrone(1);
                drone.Native.MoveToPosition(approaching ? center : pump.transform.position);
                drone.Native.CurrentRoom = room.Native;
                Ok(Loot.Place(room, center, out firstPile));
                Ok(MissionControl.SetSpeed(0.1f));
            }
            Next();
            return;
        }
        if (step == 8)
        {
            if (Host)
            {
                firstPile.Native.Scanned();
                Check(firstPile.CanGather, "Expected visible scrap");
                Issue("gather 1 all");
                if (approaching) Issue("tow 3 " + ReadMarker("tow-target"));
            }
            Next();
            return;
        }
        if (step == 9)
        {
            var drone = World.FindDrone(1);
            if (approaching ? drone.MovementState != "MoveAndExecuteCommand" : !drone.Native.isPumpingFuel) return;
            if (approaching && World.FindDrone(3).MovementState != "MoveAndExecuteCommand") return;
            if (!drone.Native.isGatheringLoot || Session.Synchronizing) return;
            if (Host && !MissionControl.IsPaused) Ok(MissionControl.Pause());
            if (!MissionControl.IsPaused || !Together("paused-pump", drone.Scrap.ToString())) return;
            if (Host) Mark("change");
            Next();
            return;
        }
        if (Session == null || Session.Generation < 2 || !Session.AllReady || Session.Count != count ||
            !World.IsLoaded || !GlobalSettings.MissionStarted) return;
        var worker = World.FindDrone(1);
        if (step == 10)
        {
            Check(Session.Hosting == (index == 1), "Wrong successor");
            if (Session.Hosting)
            {
                Check(MissionControl.IsPaused && worker.Native.isGatheringLoot, "Lost gather-all during transfer");
                Check(approaching ? worker.MovementState == "MoveAndExecuteCommand" : worker.Native.isPumpingFuel,
                    "Lost active gather stage");
                if (approaching)
                    Check(World.FindDrone(3).MovementState == "MoveAndExecuteCommand", "Lost the tow approach");
                Ok(MissionControl.Resume());
                Ok(MissionControl.SetSpeed(1));
                Mark("continued");
            }
            Next();
            return;
        }
        if (!Seen("continued", 1) || worker.Native.isPumpingFuel || worker.Native.isGatheringLoot ||
            worker.PropulsionFuel != 3) return;
        Check(worker.Scrap > int.Parse(ReadMarker("paused-pump")), "Skipped scrap after pumping");
        if (approaching && World.FindDrone(3).TowTarget?.TowId != ReadMarker("tow-target")) return;
        if (Together("gathered", worker.Scrap.ToString())) Finish("PASS");
    }
}
