using System.Collections.Generic;
using System.Net.Sockets;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    static int oldRevision = -1;

    [HarmonyPatch(typeof(Session), "Capture")]
    static class DelayedInput
    {
        static void Postfix(ref PilotInput __result)
        {
            if (oldRevision < 0 || __result.Drone != 2) return;
            __result.Revision = oldRevision;
            __result.Buttons = 1;
            __result.Request = PilotRequest.Drive;
        }
    }

    void QueueTest()
    {
        if (step <= 10) { PilotMission(); return; }
        var seats = Session.Pilots;
        int slot = Session.Slot;
        switch (step)
        {
            case 11:
                buttons = 0;
                if (!Together("full")) return;
                if (slot == 2) Focus(0);
                Next();
                break;
            case 12:
                // The last observer to reach a barrier can immediately change
                // the queue. Validate each intermediate state once per game.
                if (!Seen("removed-viewer", index) &&
                    (seats.Position(2, 2) != 0 || seats.Position(2, 3) != 2)) return;
                if (!Together("removed-viewer")) return;
                if (slot == 3)
                {
                    var peers = (List<Peer>)AccessTools.Field(typeof(Session), "peers").GetValue(Session);
                    ((Socket)AccessTools.Field(typeof(Peer), "socket").GetValue(peers[0])).Shutdown(SocketShutdown.Both);
                }
                Next();
                break;
            case 13:
                if (!Seen("removed-disconnect", index))
                {
                    if (Session.Reconnecting || Session.Count != 4 || !Session.AllReady ||
                        slot == 3 && Session.Reconnects == 0 || seats.Position(2, 3) != 0) return;
                    Check(seats.Owner(2) == 0 && seats.Position(2, 1) == 1, "Waiting pilot changed");
                    if (slot == 1) oldRevision = seats.Revision(2);
                    first = World.FindDrone(2).Position;
                }
                if (!Together("removed-disconnect")) return;
                if (Host) Focus(0);
                Next();
                break;
            case 14:
                if (seats.Owner(2) != 1) return;
                initialTick = Session.TickNumber;
                Next();
                break;
            case 15:
                if (Session.TickNumber - initialTick < 35) return;
                if (!Seen("stale", index))
                    Check(seats.Owner(2) == 1 && Vector3.Distance(first, World.FindDrone(2).Position) < 0.01f,
                        "Old pilot revision moved the new pilot");
                if (!Together("stale")) return;
                oldRevision = -1;
                if (slot == 1) buttons = 1;
                Next();
                break;
            case 16:
                if (Vector3.Distance(first, World.FindDrone(2).Position) < 0.04f) return;
                buttons = 0;
                if (!Together("fresh")) return;
                Log("Queue departures, rejoin, rejected stale drive, accepted current drive");
                Finish("PASS");
                break;
        }
    }
}
