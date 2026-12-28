using System;
using System.Collections.Generic;
using System.IO;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    readonly List<string> results = new List<string>();
    RoomHandle entry;
    DoorHandle bay;
    int[] pickupIds;
    int denied;
    int detections, doorSounds;
    bool heardPair;
    bool sawRoute;
    float aliasTime;
    Drone swapPartner;
    bool watchedRoute;
    bool heardMovement;
    double motorEnds;
    int movementTick;
    bool moving, thrusting, sawThrust;
    AudioSource replacedGenerator;

    AudioSource GeneratorMotor() =>
        (AudioSource)AccessTools.Field(typeof(DungeonPowerInlet), "asRGenerator").GetValue(entry.Inlet.Native);

    bool GeneratorRestored(bool pilot)
    {
        var source = GeneratorMotor();
        if (!AllObserved("motor-running", source != null && source.pitch >= 0.99f)) return false;
        if (pilot)
        {
            // Recreating this source from a snapshot must not play the startup again.
            if (!Seen("lost-motor", index))
            {
                replacedGenerator = source;
                UnityEngine.Object.Destroy(source);
                Mark("lost-motor");
                return false;
            }
            if (source == null || source == replacedGenerator || !source.isPlaying) return false;
            Check(source.pitch >= 0.99f, "Restored generator restarted its startup sound");
        }
        return Together("motor-restored");
    }

    static bool Playing(object owner, string field)
    {
        var sound = (AudioSource)AccessTools.Field(owner.GetType(), field).GetValue(owner);
        return sound != null && sound.isPlaying;
    }

    static bool AutomaticName(Drone drone, SchematicViewDronePanel panel) =>
        !drone.IsUnderPlayerControl && panel != null && ReferenceEquals(panel.ThisDrone, drone) &&
        panel.droneName.text == "*" + drone.DroneName + "*" && panel.droneName.color == Color.green;

    static bool SchematicMatches(Drone drone)
    {
        var panel = Array.Find(SchematicViewCanvas.Instance.dronePanels, p => p != null && ReferenceEquals(p.ThisDrone, drone));
        if (panel == null || panel.UpgradesChanged) return false;
        for (int i = 0; i < drone.NumberOfUpgradeSlots; i++)
        {
            var item = drone.Upgrades[i];
            string expected = item == null ? "---" : DroneManager.GetDroneUpgradeText(item);
            string actual = panel.upgradeSlots[i].label.text;
            Check(actual == expected, "Schematic drone " + drone.DroneNumber + " slot " + i +
                " shows " + actual + " instead of " + expected);
        }
        return true;
    }

    static int PendingOrders(DroneHandle drone)
    {
        var pending = (List<ExecutedCommand>)AccessTools.Field(typeof(Drone), "queuedCommands").GetValue(drone.Native);
        return pending.FindAll(c => c is QueuedOrder).Count;
    }

    void AliasTest()
    {
        Check(Session != null && !Session.Reconnecting, "Disconnected during alias edit");
        Check(denied == 0, "Alias order rejected at step " + step);
        var one = World.FindDrone(1);
        var two = World.FindDrone(2);
        var three = World.FindDrone(3);
        const string alias = "mycheck=status";
        switch (step)
        {
            case 7:
                // Keep another pilot turning while the host edits.
                if (index == 1 && Views.Mode != CameraMode.Drone) Focus(1);
                var pilot = Session.Pilots.Owner(1);
                if (!AllObserved("piloting", pilot >= 0 && Session.Players[pilot] == "Player 1")) return;
                if (index > 0 && !Seen("aliases", index - 1))
                {
                    if (index == 1) buttons = 4;
                    Check(!AliasUI.Instance.IsShowing, "Another player's editor opened here");
                    return;
                }
                buttons = 0;
                if (!Terminal.Available || Controls.Focus != InputLayer.Mission) return;
                using (File.Open(GameFileHelper.AliasFullPath(), FileMode.Open, FileAccess.Read, FileShare.None))
                    Check(Aliases.OpenEditor().Status == ActionStatus.Cancelled && !AliasUI.Instance.IsShowing &&
                        Terminal.Available, "Locked alias file trapped the terminal");
                Ok(Aliases.OpenEditor());
                aliasTime = MissionControl.Seconds;
                angle = World.FindDrone(1).Native.transform.eulerAngles.z;
                Next();
                break;
            case 8:
                if (Time.realtimeSinceStartup - started < 0.8f) return;
                Check(!MissionControl.IsPaused && MissionControl.Seconds > aliasTime, "Alias editor froze mission time");
                if (Host) Check(Mathf.Abs(Mathf.DeltaAngle(angle, World.FindDrone(1).Native.transform.eulerAngles.z)) > 5,
                    "Host alias editor blocked guest steering");
                var field = AliasUI.Instance.inputField;
                Check(AliasUI.Instance.IsShowing && Controls.Focus == InputLayer.Text && !Terminal.Available,
                    "Alias editor did not capture input");
                Check(field.text.Contains("vanillaplayer" + index + "=info") &&
                    field.text.Contains("moddedplayer" + index + "=status") &&
                    field.text.Contains("sharedcheck=time") && !field.text.Contains("sharedcheck=info") &&
                    field.text.Contains("begin=open a1;navigate 1 2 a1; generator 2; status"), "Local aliases or override precedence missing: " + field.text);
                Check(Array.Exists(Aliases.Player, a => a.CommandName == "vanillaplayer" + index),
                    "Imported alias missing from the command cache");
                Check(!field.text.Contains(alias), "Another player's alias leaked");
                field.text += "\n" + alias;
                AccessTools.Method(typeof(InputFieldFileEditor), "SaveAndClose").Invoke(field, new object[] { false });
                Check(!AliasUI.Instance.IsShowing, "Alias editor did not close after saving");
                Next();
                break;
            case 9:
                if (!Terminal.Available || Controls.Focus != InputLayer.Mission) return;
                Check(!File.ReadAllText(Path.Combine(ModdedRun.RootDirectory, "alias.txt")).Contains(alias),
                    "Co-op edit changed the solo profile");
                Ok(Aliases.OpenEditor());
                Check(AliasUI.Instance.inputField.text.Contains(alias), "Saved alias missing");
                DungeonManager.Instance.CloseAliasWindow();
                Next();
                break;
            case 10:
                if (!Terminal.Available || Controls.Focus != InputLayer.Mission) return;
                if (!Seen("aliases", index))
                {
                    int uses = Terminal.Uses("status");
                    Ok(Terminal.Execute("checkstatus"));
                    Check(Terminal.Uses("status") > uses, "Imported vanilla alias did not execute");
                    Focus(0);
                    ListenForResults();
                }
                if (!Together("aliases")) return;
                bay = World.DockedAirlock;
                entry = Array.Find(bay.Rooms, r => !r.IsBoardingVessel);
                if (Host)
                {
                    Ok(bay.SetPower(true));
                    GameSaveFile.Save("WS_DIS_GEN", true);
                    Fit(1, DroneUpgradeType.Gatherer, DroneUpgradeType.AreaSensor, DroneUpgradeType.StealthField);
                    Fit(3, DroneUpgradeType.Tow, DroneUpgradeType.Scanner);
                }
                Next();
                break;
            case 11:
                if (Session.Pilots.Owner(1) != -1 || World.FindDrone(2).Upgrade(DroneUpgradeType.Generator) == null ||
                    !Together("ready-begin")) return;
                if (index == 1)
                {
                    int uses = Terminal.Uses("status");
                    Issue("begin");
                    Check(Terminal.Uses("status") == uses + 1, "begin lost local status");
                }
                Next();
                break;
            case 12:
                if (Host && results.Count == 3 && !Seen("queued-generator"))
                {
                    Check(PendingOrders(two) == 1 && two.Room.IsBoardingVessel && !entry.Inlet.IsPowered,
                        "Generator was not queued with navigation");
                    Log("Queued generator while drone 2 is in " + two.Room.Label);
                    Mark("queued-generator");
                }
                if (index == 1 && !watchedRoute && Seen("queued-generator"))
                {
                    Focus(2);
                    watchedRoute = true;
                }
                if (results.Count == 4) Check(Seen("queued-generator"), "Generator bypassed drone queue");
                if (!AllObserved("begin", results.Count == 4 && bay.State == DoorState.Open &&
                    World.FindDrone(1).Room?.Native == entry.Native && World.FindDrone(2).Room?.Native == entry.Native &&
                    entry.Inlet.IsPowered && World.FindDrone(2).Upgrade(DroneUpgradeType.Generator).IsActivated)) return;
                if (index == 1) Focus(0);
                if (Host)
                {
                    Issue("roundtrip 1 " + entry.Label);
                    Focus(1);
                }
                Next();
                break;
            case 13:
                if (results.Count < 7 || World.FindDrone(1).Room?.Native != entry.Native) return;
                Check(results.Count == 7 && results[4].Contains("navigate 1  to r1") &&
                    results[5].Contains("navigate 1  to " + entry.Label) && results[6].Contains("gather 1 list"),
                    "Parameterized alias ran out of order");
                if (Host && Views.Mode == CameraMode.Drone) Focus(0);
                if (Session.Pilots.Owner(1) >= 0 || !Together("roundtrip")) return;
                if (index == 1) Issue("end");
                Next();
                break;
            case 14:
                if (!AllObserved("end", results.Count == 10 && one.Room?.IsBoardingVessel == true &&
                    two.Room?.IsBoardingVessel == true && !one.Native.isMoving && !two.Native.isMoving)) return;
                if (Host) Fit(2, DroneUpgradeType.Generator, DroneUpgradeType.Shield);
                if (index == 1) Focus(1);
                Next();
                break;
            case 15:
                if (Session.Pilots.Owner(1) < 0 || !Together("swap-seat")) return;
                if (index == 1)
                {
                    Issue("sw", false);
                    var panel = DroneSwapUi2.Instance;
                    Check(panel.IsVisible, "Guest swap window not visible");
                    swapPartner = ((DroneSwapDroneInfoPanel[])AccessTools.Field(typeof(DroneSwapUi2), "_dronePanels")
                        .GetValue(panel))[1].Drone;
                    AccessTools.Method(typeof(DroneSwapUi2), "SwapSpecifiedSlots").Invoke(panel, new object[] { 1, 1 });
                }
                Next();
                break;
            case 16:
                if (!AllObserved("panel-change", results.Count == 11 && one.Upgrade(DroneUpgradeType.AreaSensor) == null &&
                    (index == 1 || SchematicMatches(one.Native) && SchematicMatches(two.Native) && SchematicMatches(three.Native)))) return;
                if (index == 1)
                {
                    DroneManager.Instance.HideUpgradeSwapUI();
                    Issue("swap " + swapPartner.DroneNumber + " motion " + one.Native.Upgrades[1].CommandValue);
                }
                Next();
                break;
            case 17:
                if (results.Count != 12 || one.Upgrade(DroneUpgradeType.AreaSensor) == null) return;
                if (index == 1) Focus(0);
                Next();
                break;
            case 18:
                if (Session.Pilots.Owner(1) >= 0 || !SchematicMatches(one.Native) || !SchematicMatches(two.Native) ||
                    !SchematicMatches(three.Native) || !Together("unlocked")) return;
                if (index == 1) Issue("st a1");
                Next();
                break;
            case 19:
                if (!AllObserved("stealth", results.Count == 15 && bay.State == DoorState.Closed &&
                    one.Upgrade(DroneUpgradeType.StealthField).IsActivated)) return;
                if (Host) Issue("a1; stealth 1 off");
                Next();
                break;
            case 20:
                if (results.Count != 17 || bay.State != DoorState.Open || !Together("open")) return;
                if (index == 1) Issue("gen " + entry.Label);
                Next();
                break;
            case 21:
                if (!AllObserved("generator", results.Count == 19 && entry.Inlet.IsPowered)) return;
                if (Host) Issue("see 1 " + entry.Label);
                Next();
                break;
            case 22:
                if (!AllObserved("motion", results.Count == 21 && one.Upgrade(DroneUpgradeType.AreaSensor).IsActivated)) return;
                if (index == 1) Issue("navig 1 2 3");
                Next();
                break;
            case 23:
                if (results.Count != 23 || one.Room?.IsBoardingVessel != true || one.Native.isMoving ||
                    two.Room?.IsBoardingVessel != true || two.Native.isMoving ||
                    !Together("rendezvous")) return;
                if (Host)
                {
                    Ok(entry.SetExplored(true));
                    Ok(Loot.Place(entry, NavigationHelper.GetMainRoomWaypoint(entry.Native).transform.position, out _));
                }
                if (index == 1) Issue("ga " + entry.Label);
                Next();
                break;
            case 24:
                if (!AllObserved("gather", results.Count == 25 && one.Scrap > 0 && !one.Native.isGatheringLoot)) return;
                if (Host)
                {
                    one.Native.MoveToPosition(NavigationHelper.GetMainRoomWaypoint(entry.Native).transform.position);
                    Ok(one.Disable());
                }
                Next();
                break;
            case 25:
                if (!one.Native.IsDead || !Together("disabled")) return;
                if (index == 1) Issue("drag 3 " + entry.Label);
                Next();
                break;
            case 26:
                if (results.Count != 29 || one.Room?.IsBoardingVessel != true || three.Room?.IsBoardingVessel != true ||
                    three.TowTarget != null || !Together("rescued")) return;
                Finish("PASS");
                break;
        }
    }

    static void Issue(string line, bool send = true)
    {
        var result = Terminal.Execute(line);
        Log("Console " + line + " -> " + result.Reason);
        if (result.Status == ActionStatus.Unavailable)
            Log("Input " + Controls.Focus + " available " + Terminal.Available + " pending characters " +
                Terminal.InputText.Length + " dialog " + Dialogs.Visible + " overlay " +
                GlobalSettings.ShowingGameOverlayWindow + " paused " + MissionControl.IsPaused);
        Check(result.Status == ActionStatus.Cancelled && (result.Reason == "Order sent to host." ||
            result.Reason == "Order queued.") == send, "Unexpected console result " + result.Status + " " + result.Reason);
    }

    static BaseDroneUpgrade Install(Drone drone, int slot, DroneUpgradeType type)
    {
        var gear = DroneUpgradeFactory.CreateUpgradeInstance(type);
        Check(gear != null && drone.AddDroneUpgrade(slot, gear), "Install " + type);
        return gear;
    }

    void ListenForResults()
    {
        Session.Notification += value =>
        {
            if (value.Kind == EventKind.Effect)
            {
                if (value.Effect == MissionEffect.Detection) detections++;
                if (value.Effect == MissionEffect.Door) doorSounds++;
            }
            if (value.Kind != EventKind.CommandResult) return;
            Log("Reply " + value.Message);
            if (Host && scenario == "aliases" && results.Count == 3 && value.Message.Contains(" > generator 2 "))
            {
                int pilot = Session.Pilots.Owner(2);
                Check(pilot >= 0 && Session.Players[pilot] == "Player 1" &&
                    World.FindDrone(2).Room?.Native == entry.Native, "Generator ran before view switch or arrival");
                Log("Generator started in " + entry.Label + " with Player 1 watching");
            }
            if (value.Position == 1 || value.Message.StartsWith("Another pilot")) denied++;
            else results.Add(value.Message);
        };
    }

    // Native gather picks up every eligible pile touching the drone, including
    // any the ship generated under our two test drops. Compare item identities.
    bool PilesReady(DroneHandle drone)
    {
        var items = DungeonManager.Instance.LootItems;
        if (Host && !Seen("pickup-ids"))
        {
            var bounds = drone.Native.GetComponent<Collider>().bounds;
            var ids = new List<string>();
            foreach (var pile in entry.Native.GetRoomItems<LootItem>(typeof(LootItem), false))
            {
                if (pile.collected || !pile.CanGather() || !bounds.Contains(pile.transform.position)) continue;
                int id = Array.IndexOf(items, pile);
                Check(id >= 0 && !ids.Contains(id.ToString()), "Invalid scrap identity");
                ids.Add(id.ToString());
            }
            if (ids.Count < 2) return false;
            Mark("pickup-ids", string.Join(",", ids.ToArray()));
        }
        if (!Seen("pickup-ids")) return false;
        if (pickupIds == null) pickupIds = Array.ConvertAll(ReadMarker("pickup-ids").Split(','), s => int.Parse(s));
        return drone.Scrap == 0 && items != null && Array.TrueForAll(pickupIds, i =>
            i < items.Length && items[i] != null && items[i].roomLocation == entry.Native && !items[i].collected);
    }

    void CheckUnseenInlet(Drone drone)
    {
        // Model entering the room before the inlet is seen. Keep the drone
        // outside the inlet collider so vanilla must look for an approach.
        Check(entry.Inlet != null, "No generator inlet");
        var marker = Traverse.Create(entry.Inlet.Native).Field("droneUIObject").GetValue<DroneUIObject>();
        Check(marker != null, "No inlet marker");
        var originalRoom = drone.CurrentRoom;
        bool hidden = marker.Deactivated;
        try
        {
            drone.CurrentRoom = entry.Native;
            marker.Deactivated = true;
            OrderExecution.Apply(Session, Session.HostSlot, new PilotInput {
                Command = Order.Generator, Option = Option.On, OrderDrone = drone.DroneNumber, Ship = Session.Ship
            });
            Check(denied == 1 && results.Count == 0 && !entry.Inlet.IsPowered,
                "Unseen generator inlet reported success");
        }
        finally
        {
            marker.Deactivated = hidden;
            drone.CurrentRoom = originalRoom;
        }
    }

    void TerminalTest()
    {
        Check(Session != null, "Terminal disconnected");
        if (Session.Synchronizing || MissionControl.IsPaused || !Terminal.Available) return;
        var one = World.FindDrone(1);
        var two = World.FindDrone(2);
        var three = World.FindDrone(3);
        var pilot = index == 1;
        bool positional = pilot && (PrivateLobby || count > 2);
        if (frames == 360)
            Log("Console step " + step + " drone 1 " + one.MovementState + " room " + one.Room?.Label +
                " position " + one.Position + " generator " + one.Upgrade(DroneUpgradeType.Generator)?.IsActivated +
                " power " + entry?.Inlet?.IsPowered + " scrap " + one.Scrap + " tow " + two.TowTarget?.TowId);
        switch (step)
        {
            case 7:
                if (!Terminal.Available || Controls.Focus != InputLayer.Mission) return;
                var opening = Array.FindAll(World.Doors, d => Playing(d.Native, "asRDoorOpen"));
                if (!Together("boarding-sounds", string.Join(",", Array.ConvertAll(opening, d => d.Label)))) return;
                ListenForResults();
                bay = World.DockedAirlock;
                entry = Array.Find(bay.Rooms, r => !r.IsBoardingVessel);
                Check(entry != null, "No entry room");
                if (Host)
                {
                    GameSaveFile.Save("WS_DIS_GEN", true); // Skip the first-time generator disconnect tip.
                    Ok(entry.Discover());
                    Ok(bay.SetPower(true));
                    Install(two.Native, 1, DroneUpgradeType.BruteTurret);
                    Install(two.Native, 2, DroneUpgradeType.Tow);
                    Install(three.Native, 2, DroneUpgradeType.Scanner);
                    Install(one.Native, 2, DroneUpgradeType.Generator);
                    CheckUnseenInlet(one.Native);
                    Focus(1);
                }
                Next();
                break;
            case 8:
                if (Session.Pilots.Owner(1) != 0 || !entry.IsDiscovered || two.Upgrade(DroneUpgradeType.Tow) == null) return;
                if (!Together("target", entry.Label)) return;
                if (pilot)
                {
                    Issue("damage 1", false);
                    Issue("navigate 1 " + entry.Label);
                }
                Next();
                break;
            case 9:
                if (pilot && denied == 0 || !Together("denied")) return;
                Check(one.Room.IsBoardingVessel && !one.Native.isMoving, "Spectator navigated");
                if (Host) Focus(0);
                Next();
                break;
            case 10:
                if (Session.Pilots.Owner(1) >= 0 || !Together("unlocked")) return;
                if (pilot) Issue("open " + bay.Label);
                Next();
                break;
            case 11:
                if (bay.State != DoorState.Open || results.Count < 1 || !Together("open")) return;
                if (pilot) Issue("navigate 1 " + entry.Label);
                Next();
                break;
            case 12:
                if (results.Count < 2) return;
                var schematicMotor = (AudioSource)AccessTools.Field(typeof(DroneManager), "asSEngineSustain")
                    .GetValue(DroneManager.Instance);
                if (schematicMotor != null && schematicMotor.isPlaying)
                {
                    heardMovement = true;
                    motorEnds = AudioSettings.dspTime + schematicMotor.clip.length - schematicMotor.time;
                }
                else Check(AudioSettings.dspTime + 0.15 >= motorEnds, "Schematic movement sound cut short");
                if (!Host && movementTick == Session.TickNumber)
                    Check(moving == one.Native.isMoving && thrusting == one.Native.isMovingForwardBack,
                        "Movement changed between snapshots");
                movementTick = Session.TickNumber;
                moving = one.Native.isMoving;
                thrusting = one.Native.isMovingForwardBack;
                sawThrust |= moving && thrusting;
                var route = Motion.Route(one.Native);
                if (route?.State == "NavigatingPath" && route.Points?.Length > 0 &&
                    route.Room == Array.IndexOf(DungeonManager.Instance.rooms, entry.Native))
                {
                    Check(one.MovementState == route.State, "Guest navigation state");
                    var end = NavigationHelper.GetMainRoomWaypoint(entry.Native).transform.position;
                    Check(Vector2.Distance(route.Points[route.Points.Length - 1], end) < 0.01f, "Wrong final waypoint");
                    sawRoute = true;
                }
                var panel = Array.Find(SchematicViewCanvas.Instance.dronePanels, p => p != null && ReferenceEquals(p.ThisDrone, one.Native));
                if (one.Room?.Native != entry.Native || one.Native.isMoving || route != null || schematicMotor?.isPlaying == true ||
                    !AutomaticName(one.Native, panel) || !Together("arrived")) return;
                Check(sawRoute && sawThrust && heardMovement, "Missing route, thrust or schematic movement sound");
                if (Host && !entry.Inlet.Native.HasBeenSeen()) entry.Inlet.Native.Scanned();
                if (!Together("inlet-known")) return;
                if (pilot) Issue("generator 1 on");
                Next();
                break;
            case 13:
                if (!AllObserved("power", entry.Inlet.IsPowered && one.Upgrade(DroneUpgradeType.Generator).IsActivated &&
                    results.Count >= 3)) return;
                if (pilot && Views.Mode != CameraMode.Drone) Focus(1);
                int pilotSeat = Session.Pilots.Owner(1);
                if (!AllObserved("generator-audio", pilotSeat >= 0 && Session.Players[pilotSeat] == "Player 1" &&
                    Playing(entry.Inlet.Native, "asRGenerator") == pilot &&
                    (!pilot || AutomaticName(one.Native, DroneManager.Instance.currentDronePanel)))) return;
                if (!GeneratorRestored(pilot)) return;
                if (pilot) Issue("generator 1 off");
                Next();
                break;
            case 14:
                if (entry.Inlet.IsPowered || results.Count < 4 || Playing(entry.Inlet.Native, "asRGenerator") ||
                    Playing(DroneManager.Instance, "asSEngineSustain") ||
                    !Together("unpowered")) return;
                if (pilot && !positional && Views.Mode != CameraMode.Schematic) Focus(0);
                if (!Together("listening-for-piles")) return;
                Log("Automatic names, schematic motor and camera-specific generator audio matched");
                if (Host)
                {
                    Ok(entry.SetExplored(true));
                    Ok(Loot.Place(entry, one.Position, out _));
                    Ok(Loot.Place(entry, one.Position, out _));
                }
                Next();
                break;
            case 15:
                // These two piles appear together. Neither a snapshot nor
                // another alert may suppress one of the two sources.
                if (!heardPair)
                {
                    var clip = GameAudio.GetClip(GameAudio.SoundEnum.ItemDetected);
                    var sources = positional ? UnityEngine.Object.FindObjectsOfType<AudioSource>() :
                        DroneManager.Instance.SchematicCamera.GetComponents<AudioSource>();
                    // A source destroyed on the next frame still reports
                    // isPlaying on the frame that received the packet.
                    heardPair = Array.FindAll(sources, s => s.isPlaying && s.clip == clip &&
                        (s.spatialBlend > 0.9f) == positional &&
                        s.time >= clip.length * 0.5f).Length >= 2;
                }
                if (!Seen("pile", index) && !PilesReady(one)) return;
                if (!heardPair || detections < 2 || !Together("pile", detections.ToString())) return;
                Log("Matched " + detections + " discovery cues including two simultaneous piles in " + Views.Mode);
                if (pilot)
                {
                    if (positional) Focus(0);
                    Check(!Dialogs.Visible && !GameSaveFile.Get("WS_DIS_GEN", false),
                        "Replica replayed the generator disconnect tutorial");
                    Issue("gather 1");
                }
                Next();
                break;
            case 16:
                if (one.Scrap == 0 || results.Count < 5) return;
                var stored = ((GathererUpgrade)one.Upgrade(DroneUpgradeType.Gatherer)).LootItems;
                var items = DungeonManager.Instance.LootItems;
                Check(one.Scrap == pickupIds.Length && stored.Count == pickupIds.Length &&
                    Array.TrueForAll(pickupIds, i => items[i] != null && items[i].collected &&
                        items[i].roomLocation == null && !entry.Native.roomItems.Contains(items[i]) && stored.Contains(items[i])),
                    "Missing or duplicate scrap after gathering");
                if (!Together("scrap", one.Scrap.ToString())) return;
                Log("Collected " + one.Scrap + " distinct piles with one gather command");
                if (Host) Issue("turret 2 on");
                Next();
                break;
            case 17:
                if (!AllObserved("turret", two.TurretArmed && results.Count >= 6)) return;
                if (index == Math.Min(count - 1, 2)) Issue("turret 2 off");
                Next();
                break;
            case 18:
                if (two.TurretArmed || results.Count < 7 || !Together("disarm")) return;
                if (Host)
                {
                    three.Native.MoveToPosition(two.Position + Vector3.up * 0.85f);
                    three.Native.CurrentRoom = two.Native.CurrentRoom;
                    Ok(three.Disable());
                }
                Next();
                break;
            case 19:
                if (!three.Native.IsDead || !Together("victim")) return;
                var namedTow = new List<PilotInput>();
                Check(OrderSyntax.Parse("tow 2 " + three.Native.DroneName, Session, namedTow) == null &&
                    namedTow.Count == 1 && namedTow[0].Command == Order.Tow && namedTow[0].Target == 3,
                    "Cannot target a disabled fleet drone by name");
                if (pilot) Issue("tow 2 3");
                Next();
                break;
            case 20:
                if (!AllObserved("attached", two.TowTarget == (ITowItem)three.Native && three.Native.IsBeingTowed &&
                    results.Count >= 8)) return;
                if (pilot) Issue("tow 2 off");
                Next();
                break;
            case 21:
                if (two.TowTarget != null || three.Native.IsBeingTowed || results.Count < 9 || !Together("released")) return;
                if (Host) two.Native.RemoveDroneUpgrade(1, false);
                Next();
                break;
            case 22:
                if (!AllObserved("freed", two.Native.Upgrades[1] == null)) return;
                if (pilot) Issue("loot 2 sca 3");
                Next();
                break;
            case 23:
                if (!AllObserved("looted", two.Upgrade(DroneUpgradeType.Scanner)?.IsBlinking == true && results.Count >= 10 &&
                    SchematicMatches(two.Native) && SchematicMatches(three.Native))) return;
                if (pilot) Issue("swap 2 2 3 3");
                Next();
                break;
            case 24:
                if (three.Upgrade(DroneUpgradeType.Scanner)?.IsBlinking != true || results.Count < 11 ||
                    !SchematicMatches(two.Native) || !SchematicMatches(three.Native) || !Together("swap")) return;
                if (pilot) Issue("stop 1");
                Next();
                break;
            case 25:
                if (results.Count < 12 || !Together("stopped")) return;
                if (index == count - 1) Issue(bay.Label);
                Next();
                break;
            case 26:
                if (results.Count < 13 || bay.State != DoorState.Closed || !Together("bay-closed")) return;
                inner = Array.Find(entry.Doors, door => !door.IsAirlock && door.State == DoorState.Closed &&
                    !door.IsWelded && !door.Native.IsDead && !door.IsDisconnected);
                if (Host) Ok(inner.SetPower(true));
                Next();
                break;
            case 27:
                if (!inner.IsPowered || !Together("powered-door", inner.Label)) return;
                if (pilot) Issue(inner.Label);
                Next();
                break;
            case 28:
                if (results.Count < 14 || inner.State != DoorState.Open || !Together("door-open")) return;
                if (pilot) Issue("nav 1 " + inner.Label + "; gather 1 list");
                Next();
                break;
            case 29:
                if (!AllObserved("en-route", results.Count >= 15 &&
                    (Host ? one.MovementState != "Idle" : Motion.IsNavigating(1)))) return;
                if (pilot && !Seen("sent-busy", index))
                {
                    Issue("gather 1 list; gather 1 list");
                    Mark("sent-busy");
                }
                if (Host && PendingOrders(one) == 3) Mark("queued-busy");
                if (!Seen("queued-busy")) return;
                if (pilot) Issue("stop 1");
                Next();
                break;
            case 30:
                if (results.Count < 16 || (Host ? one.MovementState != "Idle" : Motion.IsNavigating(1)) ||
                    !Together("results", string.Join("|", results.ToArray()))) return;
                foreach (string upgrade in new[] { "Generator", "Gatherer", "Tow", "BruteTurret" })
                    Check(GameSaveFile.Get("ST_CUR_DUPG_USED_" + upgrade, 0) == 1, "Wrong usage count for " + upgrade);
                if (!Together("statistics", StatisticsKey())) return;
                Check(one.Room?.Native == entry.Native && results.Count == 16 && denied == (pilot || Host ? 1 : 0),
                    "Unexpected stop or result count " + results.Count + "/" + denied);
                if (Host) Check(PendingOrders(one) == 0, "Stop left a queued follow-up");
                Log("16 shared console results, interrupted route and private rejections for host and pilot");
                if (Host) Ok(one.Generator(true));
                Focus(1);
                Next();
                break;
            case 31:
                var original = GeneratorMotor();
                if (!AllObserved("restarted", entry.Inlet.IsPowered && original != null && original.isPlaying &&
                    original.pitch >= 0.99f)) return;
                if (Host)
                {
                    // Change suppliers in a single update, before the first motor can fade out.
                    Ok(one.Generator(false));
                    one.Native.MoveToPosition(entry.Center);
                    if (two.Upgrade(DroneUpgradeType.Generator) == null) Install(two.Native, 1, DroneUpgradeType.Generator);
                    two.Native.MoveToPosition(entry.Inlet.Native.transform.position);
                    two.Native.CurrentRoom = entry.Native;
                    Ok(two.Generator(true));
                }
                Next();
                break;
            case 32:
                var motor = GeneratorMotor();
                if (!AllObserved("handoff", entry.Inlet.IsPowered && motor != null && motor.isPlaying &&
                    motor.gameObject == two.Native.gameObject && motor.pitch >= 0.99f)) return;
                var generatorClip = GameAudio.GetClip(GameAudio.SoundEnum.Remote_Generator);
                foreach (var old in one.Native.GetComponents<AudioSource>())
                    Check(!old.isPlaying || old.clip != generatorClip, "Previous supplier kept its generator sound");
                if (Host) entry.Inlet.Native.Break();
                Next();
                break;
            case 33:
                if (!entry.Inlet.Native.IsDead || entry.Inlet.IsPowered || Time.realtimeSinceStartup - started < 1.2f) return;
                Check(!Playing(entry.Inlet.Native, "asRGenerator"), "Destroyed generator is still audible");
                if (!Together("destroyed-inlet")) return;
                Log("Restored the running generator at full pitch and silenced the destroyed inlet");
                Finish("PASS");
                break;
        }
    }
}
