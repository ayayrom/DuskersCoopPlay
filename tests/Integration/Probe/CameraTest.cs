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
            // Observers only join the queue when they try to move. A delayed
            // frame can skip the normal input window, so hold the request
            // until the host reports the handoff or the deadline expires.
            bool waiting = online && cameraSeat != 0 && Session.Pilots.Owner(cameraSeat) != Session.Slot;
            buttons = online && cameraSeat != 0 && elapsed > 0.15f && (elapsed < 0.55f || waiting) ? 4 : 0;
            if (elapsed < 0.8f) return;
            Check(elapsed < 6, (waiting ? "Seat not acquired" : "Camera did not settle") + " after change " + cameraChanges);
            if (MissionControl.IsPaused || !Terminal.Available) return;
            Check(cameraSeat == 0 ? Views.Mode == CameraMode.Schematic :
                Views.Mode == CameraMode.Drone && World.SelectedDrone?.Number == cameraSeat, "Local view changed");
            if (online && !Seen("camera" + cameraChanges, index))
            {
                if (results.Count < cameraChanges || waiting) return;
                Check(results.Count == cameraChanges && denied == 0, "Camera command count");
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
        switchedAt = Time.realtimeSinceStartup;
        cameraChanges++;
    }
}
