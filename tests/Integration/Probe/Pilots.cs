using System;
using BepInEx;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    static int buttons;
    readonly System.Collections.Generic.List<string> briefingSteps = new System.Collections.Generic.List<string>();

    ScreenMarker[] CrewMarkers()
    {
        var overlays = Traverse.Create(GameSync.Active).Field("highlights").GetValue<CrewHighlights>();
        return Traverse.Create(overlays).Field("markers").GetValue<ScreenMarker[]>();
    }

    bool PilotMarker(int seat)
    {
        var tags = CrewMarkers();
        var tag = tags[seat];
        if (tag == null || !tag.Visible) return false;
        Check(tag.Icon.color == CrewHud.Player(seat) && tag.Label.text == Session.Players[seat],
            "Wrong pilot color or name");
        // Separate the detached schematic icon from the live transform. The
        // name must project from the former, even between native refreshes.
        var drone = World.FindDrone(2).Native;
        var icon = Traverse.Create(drone).Field("_imagePlaneSV").GetValue<GameObject>().transform;
        var original = icon.position;
        try
        {
            icon.position += Vector3.right * 2;
            Traverse.Create(typeof(ScreenMarker)).Method("Update").GetValue();
            Check(Views.Project(icon.position, out var point) && (tag.Position - point - tag.Offset).sqrMagnitude < 0.01f,
                "Pilot name drifted away from the stepped schematic icon");
        }
        finally { icon.position = original; }
        for (int i = 0; i < tags.Length; i++)
            if (i != seat) Check(tags[i] == null, "Spectator marked as a pilot");
        return true;
    }
    int acquired, queued, requested;
    Vector3 first, second;
    float angle;
    int initialTick;
    static int delayedEpoch;
    static float delayUntil;

    [HarmonyPatch(typeof(Session), "Ready")]
    static class SlowLoad
    {
        static bool Prefix(Session __instance)
        {
            if (__instance.Hosting || __instance.Slot != 1 ||
                (__instance.Stage != Stage.Map && __instance.Stage != Stage.Mission)) return true;
            if (delayedEpoch != __instance.Epoch)
            {
                delayedEpoch = __instance.Epoch;
                delayUntil = Time.realtimeSinceStartup + 1;
                Log("Delaying " + __instance.Stage + " acknowledgement");
            }
            if (Time.realtimeSinceStartup >= delayUntil) return true;
            Check(!__instance.AllReady && (__instance.Stage != Stage.Mission || !GlobalSettings.MissionStarted),
                "Game started before a slow player loaded");
            return false;
        }
    }

    [HarmonyPatch(typeof(GuestControls), "Read")]
    static class Steering
    {
        static void Postfix(ref PilotInput __result)
        {
            if (__result.Drone != 0 && GuestControls.Manual) __result.Buttons = buttons;
        }
    }

    [HarmonyPatch(typeof(LogUI), "PumpUpdate")]
    static class ReadLog
    {
        static LogUI delayed;
        static float until;
        static bool Prefix(LogUI __instance, ref bool __result)
        {
            if (__instance.Tag == 1 && World.IsLoaded && NativePiloting.Game?.Slot == 1 &&
                Environment.GetEnvironmentVariable("COOP_SCENARIO") == "mission")
            {
                __result = false;
                return false;
            }
            if (__instance.Tag == 3 && GlobalSettings.GameIsOver && MissionLog.Report != null)
            {
                finalReport = MissionLog.Report;
                finalStatistics = StatisticsKey();
                finalDays = Campaign.DaysAlive;
                nativeDefeat = Campaign.Outcome == CampaignOutcome.Defeat && MissionControl.Last?.Outcome == MissionOutcome.Defeated;
            }
            if (__instance.Tag == 2 && NativePiloting.Game?.Slot == 1)
            {
                if (delayed != __instance)
                {
                    delayed = __instance;
                    until = Time.realtimeSinceStartup + 0.75f;
                }
                if (Time.realtimeSinceStartup < until)
                {
                    Check(!NativePiloting.Game.AllReady, "Left before slow reader");
                    __result = false;
                    return false;
                }
            }
            __instance.CloseWindow();
            __result = true;
            return false;
        }
    }

    void OnMessage(WorldEvent item)
    {
        if (item.Drone != 2) return;
        if (item.Kind == EventKind.Acquired) acquired++;
        if (item.Kind == EventKind.Queued) queued++;
        if (item.Kind == EventKind.Requested) requested++;
        Log(item.Describe(Session.Players).Replace("\n", " "));
    }

    static void Ok(ActionResult result)
    {
        Check(result.Succeeded, result.Reason);
    }

    static void Focus(int drone)
    {
        if (drone == 0) Ok(Views.Switch(CameraMode.Schematic));
        else Ok(Views.Switch(CameraMode.Drone, World.FindDrone(drone)));
    }

    bool SharedEdges(bool schematic)
    {
        var room = Array.Find(World.Rooms, r => !r.IsBoardingVessel).Native;
        var ui = Traverse.Create(room);
        var shown = ui.Field("outlineLineListVisible").GetValue<System.Collections.Generic.List<GameObject>>();
        var unseen = ui.Field("outlineLineListNotVisible").GetValue<System.Collections.Generic.List<GameObject>>();
        if (Host && !Seen("edge-contact"))
        {
            var drone = World.FindDrone(2).Native;
            var start = drone.transform.position;
            try
            {
                drone.transform.position = unseen[unseen.Count / 3].transform.position;
                room.TestEdge(drone);
            }
            finally { drone.transform.position = start; }
            Check(shown.Count > 0 && unseen.Count > 0, "Missing partial wall exploration");
            Mark("edge-contact");
        }
        if (shown.Count == 0) return false;
        var locations = new System.Collections.Generic.List<string>();
        foreach (var edge in shown)
        {
            if (edge.transform.FindChild("SVEdgeLine").GetComponent<Renderer>().enabled != schematic ||
                edge.transform.FindChild("DVEdgeLine").GetComponent<Renderer>().enabled == schematic) return false;
            locations.Add(edge.transform.position.ToString());
        }
        locations.Sort();
        return Together(schematic ? "edges-map" : "edges-camera", string.Join("/", locations.ToArray()));
    }

    void PilotMission()
    {
        Check(Session != null, "Multiplayer session ended");
        var seats = Session.Pilots;
        int slot = Session.Slot;
        switch (step)
        {
            case 4:
                // The random opening derelict can require an unavailable bypass.
                // Keep the isolated command and network fixtures boardable.
                if (Host && (scenario == "mission" || scenario == "aliases" || scenario == "world" ||
                    scenario == "terminal" || scenario == "equipment" || UpgradeScenario ||
                    scenario == "impaired" || scenario == "recovery" || scenario == "soak") &&
                    Maps.SelectedShip.IsQuarantined)
                    Ok(Derelicts.Configure(Maps.SelectedShip, quarantined: false));
                if (scenario == "equipment" && !PrepareSharedItem()) return;
                if (scenario == "video-repair" && Host) Ok(Cargo.Set(Supply.Scrap, 34));
                if (TakingOver && !PrepareBridge()) return;
                if (UpgradeScenario && !InstallShipSystems()) return;
                if (TakingOver && !MissTakeover)
                {
                    var module = CheckCapacity ? ShipUpgradeType.RemotePower : ShipUpgradeType.Quarantine;
                    if (Host && !ShipSystems.Working(module)) Ok(ShipSystems.Grant(module, true));
                    if (!ShipSystems.Working(module)) return;
                }
                if (Collecting || scenario == "systems")
                {
                    var upgrade = Collecting ? ShipUpgradeType.PermCollector : ShipUpgradeType.PermCannon;
                    if (Host && !ShipSystems.Working(upgrade)) Ok(ShipSystems.Grant(upgrade, true));
                    if (!ShipSystems.Working(upgrade)) return;
                }
                if (scenario == "world" || scenario == "hazards" || scenario == "systems" || UpgradeScenario)
                {
                    if (Host && Maps.SelectedShip.IsDesignedShip) Ok(ShipGeneration.Generate(Maps.SelectedShip));
                    if (Maps.SelectedShip.IsDesignedShip) return;
                }
                if (!Together("enter")) return;
                if (Host) Ok(Boarding.Open());
                Next();
                break;
            case 5:
                if (!Boarding.Preparing || !Session.AllReady || Session.Stage != Stage.Boarding) return;
                if (!Host) Check(!Boarding.Ready().Succeeded, "Guest initiated boarding");
                if (scenario == "chat")
                {
                    if (index == 1 && !Seen("loadout-chat", index)) { Edit(KeyCode.F4, "ready"); Mark("loadout-chat"); }
                    if (Session.Chat.Length < 3) return;
                }
                if (!Together("boarding")) return;
                if (Host) Ok(Boarding.Ready(true));
                Log("Boarding from native loadout");
                Next();
                break;
            case 6:
                if (scenario == "mission" && Host && World.IsLoaded && Session.LocalReady &&
                    Session.Readers().Length > 0 && !Session.SkipBriefing && !MissionLog.Reading)
                {
                    // Use a real player alias with two different steps. Comparing
                    // expanded commands alternates between them forever.
                    System.IO.File.WriteAllText(GameFileHelper.AliasFullPath(), "begin=status;time\n");
                    CommandHelper.ReloadAliasFile(false);
                    Terminal.Executing.Subscribe(probeMod, item =>
                    {
                        if (item.Text == "status" || item.Text == "time") briefingSteps.Add(item.Text);
                    });
                    var firstTry = Terminal.Execute("begin");
                    Check(firstTry.Reason?.Contains("Repeat your command") == true && !Session.SkipBriefing,
                        "No warning before forcing start " + firstTry.Reason);
                    Terminal.Execute("begin");
                    Check(Session.SkipBriefing && Session.FirstOrder == "begin" && briefingSteps.Count == 0,
                        "Repeated alias did not force start as one submission");
                    Log("Confirmed force start after warning");
                }
                if (!World.IsLoaded || !GlobalSettings.MissionStarted || !Session.AllReady || frames < 120 ||
                    MissionControl.IsPaused || Controls.Focus != InputLayer.Mission) return;
                Check(!Session.Reconnecting, "Disconnected while loading mission");
                if (scenario == "mission" && Host) Check(Session.SkipBriefing && Session.FirstOrder == null &&
                    string.Join(",", briefingSteps.ToArray()) == "status,time", "Alias did not execute exactly once: " +
                    string.Join(",", briefingSteps.ToArray()));
                Check(!Simulation.Faulted && (Host ? Simulation.Suspended == SimulationSystem.None :
                    Simulation.Suspended == SimulationSystem.All && sharedMarker == 93), "Mission authority or mod state");
                Check(MissionEntities.Resolve(World.Drones[0].Key) == World.Drones[0].Native, "Missing shared drone identity");
                Check(loadingSeen, "Native loading progress not displayed");
                Check(!string.IsNullOrEmpty(MissionLog.Briefing), "Ship briefing missing");
                if (!Together("briefing", MissionLog.Briefing)) return;
                if (!Host) Check(!MissionControl.Extract().Succeeded, "Guest extracted");
                Focus(0);
                Log("Mission started " + World.Rooms.Length + " rooms " + World.Doors.Length + " doors");
                Next();
                break;
            case 7:
                if (seats.Owner(2) != -1 && !Seen("focused")) return;
                if (!Together("schematic", World.Rooms.Length + "/" + World.Doors.Length)) return;
                if (scenario == "mission" && !SharedEdges(true)) return;
                acquired = queued = requested = 0;
                if (Host) { Focus(2); Mark("focused"); }
                Next();
                break;
            case 8:
                if (seats.Owner(2) != 0) return;
                if (!Host && !PilotMarker(0)) return;
                if (!Host) Focus(2);
                initialTick = Session.TickNumber;
                Next();
                break;
            case 9:
                if (Session.TickNumber - initialTick < 20) return;
                Check(seats.Owner(2) == 0 && seats.Position(2, slot) == 0, "Observer claimed control");
                if (scenario == "mission" && !SharedEdges(false)) return;
                if (!Together("viewing")) return;
                Next();
                break;
            case 10:
                if (!Host && (slot == 1 || seats.Position(2, slot - 1) == slot - 1)) buttons = 1;
                if (seats.Position(2, count - 1) != count - 1) return;
                for (int i = 1; i < count; i++) Check(seats.Position(2, i) == i, "Queue order");
                Check(seats.Owner(2) == 0, "Stationary pilot lost control");
                initialTick = Session.TickNumber;
                Next();
                break;
            case 11:
                if (Session.TickNumber - initialTick < 45) return;
                if (!Seen("handoff"))
                {
                    Check(seats.Owner(2) == 0, "Idle handoff");
                    Check(Host ? requested == count - 1 : queued == 1, "Missing or repeated queue messages");
                }
                buttons = 0;
                if (!Together("queued")) return;
                if (Host) { Mark("handoff"); Focus(0); }
                Next();
                break;
            case 12:
                // Once every game has recorded the handoff, the departing
                // pilot can disconnect before another game polls this barrier.
                if (!Seen("transferred", index))
                {
                    if (seats.Owner(2) != 1) return;
                    if (Host && !PilotMarker(1)) return;
                    if (slot == 1) Check(acquired == 1, "Missing handoff message");
                    Check(Host ? Views.Mode == CameraMode.Schematic : Views.Mode == CameraMode.Drone,
                        "Cameras not independent");
                }
                if (!Together("transferred")) return;
                if (count == 4 && slot == 1)
                {
                    // Discard local exploration so reconnect has to restore the
                    // segments from the host, even though no drone is there.
                    var room = Array.Find(World.Rooms, r => !r.IsBoardingVessel).Native;
                    var edges = Traverse.Create(room);
                    var visible = edges.Field("outlineLineListVisible").GetValue<System.Collections.Generic.List<GameObject>>();
                    int total = visible.Count + edges.Field("outlineLineListNotVisible").GetValue<System.Collections.Generic.List<GameObject>>().Count;
                    RoomEdges.Apply(room, total, new byte[(total + 7) / 8]);
                    Check(visible.Count == 0, "Local wall reset failed");
                    Disconnect(Session);
                }
                Next();
                break;
            case 13:
                if (count == 4)
                {
                    if (!Seen("reconnected", index) && (seats.Owner(2) != 2 || Session.Count != 4 || !Session.AllReady ||
                        slot == 1 && Session.Reconnects == 0)) return;
                    if (slot == 1 && !SharedEdges(Views.Mode == CameraMode.Schematic)) return;
                    if (!Together("reconnected")) return;
                    if (slot == 2) Focus(3);
                }
                Next();
                break;
            case 14:
                if (count == 4 && (seats.Owner(2) != 3 || seats.Owner(3) != 2)) return;
                if (Host) Focus(1);
                first = World.FindDrone(1).Position;
                second = World.FindDrone(2).Position;
                angle = World.FindDrone(2).Native.transform.eulerAngles.z;
                Next();
                break;
            case 15:
                if (seats.Owner(1) != 0 || seats.Owner(2) != count - 1 || MissionControl.IsPaused || !Together("drive")) return;
                if (Host || slot == count - 1)
                {
                    AccessTools.Field(typeof(ConsoleWindow3), "_commandText").SetValue(ConsoleWindow3.Instance, "nav");
                    Check(Controls.Focus == InputLayer.Text && GuestControls.Manual,
                        $"Console blocked steering {Controls.Focus} {Views.Mode} paused={MissionControl.IsPaused}");
                }
                if (Host) buttons = 1;
                if (slot == count - 1) buttons = 9;
                initialTick = Session.TickNumber;
                Next();
                break;
            case 16:
                if (Session.TickNumber - initialTick < 18) return;
                AccessTools.Field(typeof(ConsoleWindow3), "_commandText").SetValue(ConsoleWindow3.Instance, "");
                buttons = 0;
                Next();
                break;
            case 17:
                // A retransmitted key release can leave either drone coasting
                // at 600 ms. Compare a stopped host pose on every peer.
                if (Time.realtimeSinceStartup - started < 0.6f ||
                    World.FindDrone(1).Velocity.magnitude >= Drone.MinimumUsefulMoveSpeed ||
                    World.FindDrone(2).Velocity.magnitude >= Drone.MinimumUsefulMoveSpeed) return;
                float moved1 = Vector3.Distance(first, World.FindDrone(1).Position);
                float moved2 = Vector3.Distance(second, World.FindDrone(2).Position);
                float turned = Mathf.Abs(Mathf.DeltaAngle(angle, World.FindDrone(2).Native.transform.eulerAngles.z));
                Log("Simultaneous travel " + moved1 + " / " + moved2 + " turn " + turned);
                Check(moved1 > 0.02f && moved2 > 0.02f && turned > 1f, "Pilot motion missing");
                if (Host) Mark("parked", Session.TickNumber.ToString());
                Next();
                break;
            case 18:
                if (!Seen("parked") || Session.TickNumber < int.Parse(ReadMarker("parked")) + 4) return;
                if (!Seen("finish", index) && (!CheckPose("pilot-1", World.FindDrone(1).Native) ||
                    !CheckPose("pilot-2", World.FindDrone(2).Native))) return;
                if (Together("finish")) Finish("PASS");
                break;
        }
    }
}
