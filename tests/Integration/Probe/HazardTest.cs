using System;
using System.Collections;
using System.Collections.Generic;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    static readonly List<string> output = new List<string>();
    bool droneCreak;
    string shipCreak;
    const string marker = "Probe warning";
    const string detail = "Probe first\nProbe second";
    AsteroidEvent asteroid;
    static AsteroidEvent nurseryAsteroid;

    // Starter systems skip the native event list. Advance only the test event
    // in the same GameplayManager update as the mission clock. Using the
    // probe's own Update can put them a whole frame apart on a slow machine.
    [HarmonyPatch(typeof(GameEventManager), nameof(GameEventManager.Update))]
    static class NurseryClock
    {
        static void Postfix()
        {
            if (nurseryAsteroid != null && !GlobalSettings.IsGamePaused && GlobalSettings.MissionStarted &&
                GlobalSettings.GameState.ThePlayer.CurrentStarSystem.IsNursery)
                nurseryAsteroid.Update();
        }
    }
    AirlockSealFailEvent seal;
    object airlock;
    object group;
    float expiry;

    // Observe the final native sink, including the system manager's console echo.
    [HarmonyPatch(typeof(ConsoleWindow3), "PrivateSendConsoleMessage")]
    static class Printed
    {
        static void Prefix(string __0, ConsoleMessageType __1)
        {
            if (__0 != null && (__0.StartsWith("Probe") || __0.Contains("asteroid") ||
                __0.Contains("Asteroid") || __0.Contains("chance of being hit")))
                output.Add(__1 + "/" + __0);
        }
    }

    void HazardTest()
    {
        Check(Session != null, "Disconnected during warnings");
        if (step >= 8)
        {
            var remote = (AudioSource)AccessTools.Field(typeof(DroneManager), "asRShipCreak").GetValue(DroneManager.Instance);
            var ambient = (AudioSource)AccessTools.Field(typeof(DungeonManager), "asMotherShipShipCreak").GetValue(DungeonManager.Instance);
            if (remote != null && remote.isPlaying) droneCreak = true;
            if (ambient != null && ambient.isPlaying) shipCreak = ambient.clip.name;
        }
        var active = Array.Find(HazardFrame.Active, h => h.Kind == Danger.Asteroid);
        switch (step)
        {
            case 7:
                if (!Terminal.Available || !Session.AllReady) return;
                if (index == 1) Focus(1);
                Session.Notification += item =>
                {
                    if (!item.Native) return;
                    if (item.Message == marker)
                        Check(item.Severity == (byte)ConsoleMessageType.Warning && item.Icon == 2, "Warning metadata");
                    Check(!item.Message.Contains("Resyncs") && !item.Message.Contains("Order queued") &&
                        !item.Message.Contains("Probe private"), "Private notification broadcast");
                };
                Next();
                break;
            case 8:
                if (!Together("hazard-ready")) return;
                foreach (var type in typeof(BaseGameEvent).Assembly.GetTypes())
                    if (!type.IsAbstract && type.IsSubclassOf(typeof(BaseGameEvent)))
                        Check(Hazards.SupportsCheckpoint(type), "Unmapped native event " + type.Name);
                ListenForResults();
                Terminal.Execute("coop net");
                MissionMessages.Local("Probe private " + index, ConsoleMessageType.Info);
                if (Host)
                {
                    Ok(MissionControl.Pause());
                    var failure = Array.Find(Hazards.NativeEvents, h => h is DoorFailEvent);
                    Ok(Hazards.Trigger(failure));
                    Ok(Hazards.Trigger(Array.Find(Hazards.NativeEvents, h => h is CloseCommandEvent)));
                    Ok(Hazards.Tune(failure, 0.25f, 222, 333));
                    var empty = Array.FindAll(World.Rooms, r => !r.IsBoardingVessel && r.Occupants.Length == 0 &&
                        !r.IsContaminated && !r.Native.IsInPreNaturalRadiationState);
                    Check(empty.Length >= 2, "Need two empty rooms");
                    Ok(empty[0].Discover());
                    var radiation = Array.Find(Hazards.NativeEvents, h => h is RoomDestroyEvent);
                    Check(radiation != null, "Missing native radiation event");
                    AccessTools.Field(typeof(RoomDestroyEvent), "redRooms").SetValue(radiation, new List<Room> { empty[0].Native });
                    AccessTools.Field(typeof(RoomDestroyEvent), "yellowRooms").SetValue(radiation, null);
                    Ok(Hazards.Trigger(radiation));
                    Check(empty[0].Native.IsInPreNaturalRadiationState, "Missing radiation warning");
                    Ok(empty[1].Radiate("Probe flood", 0.5f));
                    AccessTools.Field(typeof(Room), "destructionTimer").SetValue(empty[1].Native, 10f);
                    var drone = World.FindDrone(2).Native;
                    drone.ApplySlimeSnare();
                    drone.Stun(5, 5);
                    SystemMessageManager.ShowSystemMessage(marker, ConsoleMessageType.Warning, SystemMessageImageType.SensorNotify);
                    ConsoleWindow3.SendConsoleResponse(detail, ConsoleMessageType.Info);
                    var ship = GlobalSettings.GameState.ThePlayer.MyShip;
                    ship.VideoLossDuration = 7;
                    ship.TimeOfNextVideoRestore = ship.TimePassed + 7;
                    ship.VideoSignalLost = true;
                    seal = new AirlockSealFailEvent(101);
                    GameEventManager.Instance.AddEvent(seal);
                    Ok(Hazards.Trigger(seal));
                    airlock = ((IList)AccessTools.Field(typeof(AirlockSealFailEvent), "processingAirlocks").GetValue(seal))[0];
                    asteroid = new AsteroidEvent(221);
                    GameEventManager.Instance.AddEvent(asteroid);
                    Ok(Hazards.Trigger(asteroid));
                    group = ((IList)AccessTools.Field(typeof(AsteroidEvent), "asteroidGroupList").GetValue(asteroid))[0];
                    AccessTools.Property(group.GetType(), "timerIncomming").SetValue(group, 12f, null);
                }
                else ConsoleWindow3.SendConsoleResponse("Probe simulated", ConsoleMessageType.Error);
                Next();
                break;
            case 9:
                if (active.Location == null || !MissionControl.IsPaused) return;
                foreach (var room in World.Rooms)
                {
                    if (!room.Native.IsInPreNaturalRadiationState && !room.Native.IsFillingWithRadiation) continue;
                    var blink = (ColorBlinkManager)AccessTools.Field(typeof(Room), "_blinkManagerRadiationLayer")
                        .GetValue(room.Native);
                    Check(blink.IsActive == room.Native.IsFillingWithRadiation, "Incorrect radiation flash in " + room.Label);
                }
                Check(Array.Exists(Hazards.NativeEvents, h => h is DoorFailEvent && h.CheckFrequency == 222 &&
                    h.Probability == 0.25f && h.Cooldown == 333), "Missing event tuning");
                Check(Array.Exists(HazardFrame.Active, h => h.Kind == Danger.Radiation && h.Until > 0) &&
                    Array.Exists(HazardFrame.Active, h => h.Kind == Danger.Flooding &&
                        Mathf.Abs(h.Remaining(MissionControl.Seconds) - 100) < 0.1f), "Radiation deadlines");
                Check(HazardFrame.CloseDisabled && Array.Exists(HazardFrame.Active, h => h.Kind == Danger.CloseDisabled),
                    "Close failure absent");
                Check(Array.Exists(World.Doors, d => DoorFrame.Failing(d.Native, out var delay) && delay > 0),
                    "Pending door failure absent");
                Check(World.FindDrone(2).Native.IsStunned && World.FindDrone(2).Native.TimeStunned > 4.9f,
                    "Drone stun absent");
                Check(output.FindAll(x => x == "Warning/" + marker).Count == 1 &&
                    output.FindAll(x => x == "Info/" + detail).Count == 1 &&
                    !output.Exists(x => x.Contains("simulated")), "Duplicate or missing console message");
                Check(output.Remove("Info/Probe private " + index), "Local output lost");
                Check(Array.Exists(HazardFrame.Active, h => h.Kind == Danger.Seal &&
                    Mathf.Abs(h.Remaining(MissionControl.Seconds) - 60) < 0.1f), "Airlock countdown");
                Check(GlobalSettings.GameState.ThePlayer.MyShip.VideoSignalLost &&
                    Array.Exists(HazardFrame.Active, h => h.Kind == Danger.Signal && h.Location == "Ship"), "Ship signal loss");
                expiry = active.Until;
                Check(Mathf.Abs(active.Remaining(MissionControl.Seconds) - 12) < 0.05f, "Pause moved timer");
                Next();
                break;
            case 10:
                if (!Together("warnings", string.Join("|", output.ToArray()) + "/" + active.Location + "/" + expiry)) return;
                if (index == 1)
                {
                    GlobalSettings.CrippledCommandList.Remove("close");
                    Disconnect(Session);
                }
                Next();
                break;
            case 11:
                if (!Session.AllReady || (Host || index == 1) && Session.Reconnects == 0) return;
                Check(MissionControl.IsPaused && active.Until == expiry, "Reconnect changed timer");
                if (!HazardFrame.CloseDisabled) return;
                Check(Array.Exists(World.Rooms, r => r.Native.IsFillingWithRadiation &&
                    (float)AccessTools.Field(typeof(Room), "destructionTimer").GetValue(r.Native) == 10f), "Lost flood timer");
                inner = Array.Find(World.Doors, d => DoorFrame.Failing(d.Native, out _));
                Check(inner != null, "Lost pending door disconnect on reconnect");
                if (!Together("resumed", string.Join("|", output.ToArray()))) return;
                if (Host)
                {
                    Ok(inner.Rooms[0].Discover());
                    GlobalSettings.GameState.ThePlayer.MyShip.VideoSignalLost = false;
                    AccessTools.Property(airlock.GetType(), "timerToBreak").SetValue(airlock, 0f, null);
                    seal.Update();
                    nurseryAsteroid = asteroid;
                    Ok(MissionControl.Resume());
                    Ok(MissionControl.SetSpeed(0.75f));
                }
                Next();
                break;
            case 12:
                if (!Seen("deadline", index))
                {
                    if (MissionControl.IsPaused || active.Location == null || active.Remaining(MissionControl.Seconds) > 11) return;
                    float error = Mathf.Abs(active.Until - expiry);
                    Check(error <= 0.25f, "Countdown drift " + error);
                    Log("Mission deadline drift " + error + "s");
                    Mark("deadline", active.Until.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                }
                // Some starting systems suppress the native random event loop.
                // Trigger a deterministic resolution through its real Update.
                if (!Together("running")) return;
                float hostDeadline = float.Parse(ReadMarker("deadline"), System.Globalization.CultureInfo.InvariantCulture);
                float localDeadline = float.Parse(ReadMarker("deadline", index), System.Globalization.CultureInfo.InvariantCulture);
                Check(Math.Abs(localDeadline - hostDeadline) < 0.01f, "Host and guest disagree on asteroid deadline");
                if (Host)
                {
                    nurseryAsteroid = null;
                    AccessTools.Property(group.GetType(), "timerIncomming").SetValue(group, 0f, null);
                    asteroid.Update();
                    ConsoleWindow3.SendConsoleResponse("Probe resolved", ConsoleMessageType.Healthy);
                }
                Next();
                break;
            case 13:
                if (GlobalSettings.GameState.ThePlayer.MyShip.VideoSignalLost ||
                    Array.Exists(HazardFrame.Active, h => h.Kind == Danger.Seal)) return;
                if (active.Location != null || !output.Contains("Healthy/Probe resolved")) return;
                Check(output.Exists(x => x.Contains("hit by asteroid") || x.Contains("failed to collide")),
                    "Missing asteroid resolution");
                if (!Together("resolution", string.Join("|", output.ToArray()))) return;
                if (!inner.IsDisconnected || DoorFrame.Failing(inner.Native, out _)) return;
                if (!Together("failed-door", inner.Label)) return;
                if (index == 1) Issue("close all");
                Next();
                break;
            case 14:
                Check(results.Count == 0 && denied <= (index == 1 ? 1 : 0), "Corrupted close accepted or leaked");
                if (index == 1 && denied == 0 || !Together("corrupt-close")) return;
                if (shipCreak == null && Time.realtimeSinceStartup - started < 8) return;
                Check(droneCreak == (index == 1) && shipCreak != null,
                    "Missing or duplicated radiation warning cues " + droneCreak + "/" + shipCreak);
                if (!Together("creak", shipCreak)) return;
                Log("Radiation warning used drone audio, then the shared creak " + shipCreak);
                Next();
                break;
            case 15:
                // A late camera switch skips the five-second discovery
                // effect that would otherwise repaint the failed door.
                if (!inner.Corridor.onSchematic || Time.realtimeSinceStartup - started < 5.2f) return;
                if (Views.Mode != CameraMode.Schematic) Focus(0);
                Next();
                break;
            case 16:
                if (Views.Mode != CameraMode.Schematic || !Together("failed-visible")) return;
                var door = inner.Native;
                foreach (var panel in new[] { door.fillSVA, door.fillSVB })
                {
                    var renderer = panel.GetComponent<Renderer>();
                    Check(renderer.enabled && renderer.material.color == door.DisconnectedColor,
                        "Bad disconnected panel on " + door.Label + " visible=" + renderer.enabled +
                        " color=" + renderer.material.color + " expected " + door.DisconnectedColor);
                }
                Check(inner.Corridor.labelTextObject.color == door.DisconnectedColor, "Bad failed door label");
                Log("Warnings, pause, reconnect, asteroid, seal, door failure and corrupted close matched");
                Finish("PASS");
                break;
        }
    }
}
