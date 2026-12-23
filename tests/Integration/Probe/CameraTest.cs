using CoopPlay;
using DuskersAPI;
using UnityEngine;

public sealed partial class Probe
{
    int cameraChanges, cameraSeat, cameraStartFrame;
    float cameraStart, switchedAt;

    // Repeat the soak test's camera and console transitions in rapid
    // succession with and without a session.
    void CameraTest(bool online)
    {
        const int turns = 160;
        Check(World.IsLoaded && GlobalSettings.MissionStarted && !GlobalSettings.GameIsOver, "Camera mission interrupted");
        if (online)
            Check(Session != null && Session.Count == count && Session.AllReady && Session.Reconnects == 0 &&
                Session.EventOverflows == 0, "Camera session interrupted");
        else Check(Session == null && !OnlineRun.Active, "Unexpected session in offline camera test");

        float now = Time.realtimeSinceStartup;
        if (cameraChanges == 0)
        {
            if (!Terminal.Available || MissionControl.IsPaused || !Together("camera-start")) return;
            if (online) ListenForResults();
            ConfigureTestRate(false);
            cameraStart = now;
            cameraStartFrame = frames;
        }
        else
        {
            float elapsed = now - switchedAt;
            buttons = online && cameraSeat != 0 && elapsed > 0.15f && elapsed < 0.55f ? 4 : 0;
            if (elapsed < 0.8f) return;
            Check(elapsed < 6, "Camera did not settle after change " + cameraChanges);
            if (MissionControl.IsPaused || !Terminal.Available) return;
            Check(cameraSeat == 0 ? Views.Mode == CameraMode.Schematic :
                Views.Mode == CameraMode.Drone && World.SelectedDrone?.Number == cameraSeat, "Local view changed");
            if (online && !Seen("camera" + cameraChanges, index))
            {
                if (results.Count < cameraChanges) return;
                Check(results.Count == cameraChanges && denied == 0, "Camera command count");
                Check(cameraSeat == 0 || Session.Pilots.Owner(cameraSeat) == Session.Slot, "Seat not acquired");
            }
            if (!Together("camera" + cameraChanges)) return;
            if (cameraChanges % 20 == 0)
                Log("Views " + cameraChanges + ", FPS " + ((frames - cameraStartFrame) / (now - cameraStart)).ToString("0.0") +
                    ", online " + online);
            if (cameraChanges == turns)
            {
                Finish("PASS");
                return;
            }
        }

        if (!online) Ok(Terminal.Execute("close all"));
        else if (Host) Issue("close all");
        cameraSeat = ((online ? Session.Slot : index) + cameraChanges) % 4;
        Focus(cameraSeat);
        switchedAt = now;
        cameraChanges++;
    }
}
