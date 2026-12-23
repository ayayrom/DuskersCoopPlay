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
    const string marker = "Probe warning";
    const string detail = "Probe first\nProbe second";
    AsteroidEvent asteroid;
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
        var active = Array.Find(HazardFrame.Active, h => h.Kind == Danger.Asteroid);
        switch (step)
        {
            case 7:
                if (!Terminal.Available || !Session.AllReady) return;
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
                Terminal.Execute("coop net");
                MissionMessages.Local("Probe private " + index, ConsoleMessageType.Info);
                if (Host)
                {
                    Ok(MissionControl.Pause());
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
                if (index == 1) Disconnect(Session);
                Next();
                break;
            case 11:
                if (!Session.AllReady || (Host || index == 1) && Session.Reconnects == 0) return;
                Check(MissionControl.IsPaused && active.Until == expiry, "Reconnect changed timer");
                if (!Together("resumed", string.Join("|", output.ToArray()))) return;
                if (Host)
                {
                    GlobalSettings.GameState.ThePlayer.MyShip.VideoSignalLost = false;
                    AccessTools.Property(airlock.GetType(), "timerToBreak").SetValue(airlock, 0f, null);
                    seal.Update();
                    Ok(MissionControl.Resume());
                    Ok(MissionControl.SetSpeed(0.75f));
                }
                Next();
                break;
            case 12:
                if (MissionControl.IsPaused) return;
                if (Host && GlobalSettings.GameState.ThePlayer.CurrentStarSystem.IsNursery)
                    asteroid.Update();
                if (active.Remaining(MissionControl.Seconds) > 11) return;
                float error = Mathf.Abs(active.Until - expiry);
                Check(error <= 0.25f, "Countdown drift " + error);
                if (!Seen("running", index)) Log("Mission deadline drift " + error + "s");
                // Some starting systems suppress the native random event loop.
                // Trigger a deterministic resolution through its real Update.
                if (!Together("running")) return;
                if (Host)
                {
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
                Log("Ordered native output, pause, reconnect and asteroid resolution matched");
                Finish("PASS");
                break;
        }
    }
}
