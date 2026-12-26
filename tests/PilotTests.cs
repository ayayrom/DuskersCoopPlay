using CoopPlay;

static class PilotTests
{
    public static void Run()
    {
        static void Check(bool ok, string why) { if (!ok) throw new Exception(why); }
        var notices = new List<(int To, WorldEvent Event)>();
        var seats = new PilotTable((slot, msg) => notices.Add((slot, msg)));
        bool View(int slot, int drone, bool drive = false) => seats.Request(slot, drone,
            drone == 0 ? PilotRequest.Schematic : drive ? PilotRequest.Drive : PilotRequest.Observe,
            seats.Revision(drone), 0);

        View(0, 2);
        int lease = seats.Revision(2);
        View(1, 2);
        View(2, 2);
        View(3, 2);
        Check(seats.Owner(2) == 0 && notices.Count == 0, "Uncontested pilot notice or observer takeover");
        foreach (int slot in new[] { 2, 3, 1 })
            for (int i = 0; i < 100; i++) Check(!View(slot, 2, true), "Waiting player moved");
        Check(notices.Count == 6, "Duplicate notification");
        string[] names = { "Sam", "Cy", "Alex", "Bailey" };
        Check(notices[0].To == 0 && notices[0].Event.Describe(names) == "Alex is waiting to pilot Drone 2.", "Pilot notice");
        Check(notices[1].To == 2 && notices[1].Event.Describe(names) ==
            "Drone 2 is currently piloted by Sam.\nWaiting for control... [Queue position: 1]", "Queue notice");
        for (int i = 0; i < 216000; i++)
            Check(View(0, 2), "Stationary pilot lost control");
        Check(!seats.PermitsOrder(1, 2, lease), "Spectator steering order");
        Check(seats.PermitsOrder(1, 3, 0), "Unowned navigation blocked");

        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        seats.Write(w);
        foreach (var item in notices) item.Event.Write(w);
        stream.Position = 0;
        var mirror = new PilotTable(null);
        using var reader = new BinaryReader(stream);
        mirror.Read(reader);
        Check(mirror.Owner(2) == 0 && mirror.Position(2, 1) == 3 && mirror.Position(2, 2) == 1, "Queue state");
        foreach (var item in notices)
            Check(item.Event.Describe(names) == WorldEvent.Read(reader).Describe(names), "Event round trip");

        var recovered = new PilotTable((slot, msg) => notices.Add((slot, msg)));
        recovered.Restore(mirror, names, 1 << 2);
        Check(recovered.Owner(2) == 0 && recovered.Assignment(3) == 2 && recovered.Position(2, 1) == 3 &&
            !recovered.PermitsOrder(0, 2, lease), "Pilot lease or queue after promotion");
        var accepted = new PilotInput { Command = Order.Gather, OrderDrone = 2, OrderRevision = lease, Chained = true };
        var restored = accepted;
        Check(recovered.Reauthorize(0, ref restored, 1 << 2) && restored.OrderLease != null &&
            recovered.PermitsOrder(0, 2, restored.OrderRevision, restored.OrderLease), "Lost accepted order on transfer");
        Check(!recovered.Reauthorize(1, ref accepted, 1 << 2) && !recovered.Reauthorize(0, ref restored, 1 << 2) &&
            !recovered.Reauthorize(0, ref accepted, 0), "Reauthorized spectator, stale or unavailable order");
        var transfer = accepted;
        transfer.Command = Order.Swap;
        transfer.Target = 3;
        transfer.TargetRevision = mirror.Revision(3) + 1;
        Check(!recovered.Reauthorize(0, ref transfer, 1 << 2), "Recovered swap with a stale target");
        transfer.TargetRevision = mirror.Revision(3);
        Check(recovered.Reauthorize(0, ref transfer, 1 << 2) && transfer.TargetLease != null,
            "Dropped a swap with a disabled drone");
        recovered.Restore(mirror, [null, "Cy", "Alex", null], 1 << 2);
        Check(recovered.Owner(2) == 2 && recovered.Position(2, 1) == 1, "Offline pilots retained");
        recovered.Leave(2);
        Check(recovered.Owner(2) == 1, "Recovered handoff");
        recovered.Restore(mirror, names, 0);
        Check(recovered.Owner(2) == -1 && recovered.Assignment(2) == 0, "Missing drone retained a pilot");

        View(0, 0);
        seats.ExpireViews(1.49f);
        Check(seats.Owner(2) == 0 && View(0, 2), "Pilot lost control during brief map visit");
        seats.ExpireViews(2);
        Check(seats.Owner(2) == 0 && seats.Revision(2) == lease, "Return failed to cancel handoff");
        View(0, 0);
        seats.Request(0, 0, PilotRequest.Schematic, 0, 1);
        seats.ExpireViews(1.5f);
        Check(seats.Owner(2) == 2 && notices.Last().Event.Describe(names) == "Drone 2 control acquired.", "Schematic handoff");
        Check(!seats.Request(2, 2, PilotRequest.Drive, lease, 2), "Stale pre-transfer input");
        View(2, 4);
        Check(seats.Owner(2) == 3 && seats.Owner(4) == 2, "Switch handoff");
        seats.Leave(3);
        Check(seats.Owner(2) == 1 && seats.Position(2, 1) == 0, "Disconnect handoff");
        View(0, 2, true);
        View(3, 2, true);
        seats.Leave(0);
        View(3, 4);
        seats.Leave(1);
        Check(seats.Owner(2) == -1, "Departed viewer in queue");
        View(0, 2);
        Check(!seats.PermitsOrder(0, 2, lease), "Old lease valid after re-acquisition");
        seats.Disable(2);
        Check(seats.Owner(2) == -1 && seats.Owner(4) == 2, "Disabled drone retained");
        seats.Reset();
        Check(seats.Owner(4) == -1, "Pilot leaked to next mission");

        var revision = seats.Revision(2);
        var queued = seats.CaptureLease(1, 2, revision);
        View(1, 2);
        Check(!seats.PermitsOrder(1, 2, revision) && seats.PermitsOrder(1, 2, revision, queued),
            "View switch should keep accepted orders only");
        var stale = seats.CaptureLease(1, 2, revision);
        View(1, 0);
        seats.ExpireViews(1.5f);
        Check(seats.PermitsOrder(1, 2, revision, queued) && !seats.PermitsOrder(1, 2, revision, stale),
            "Schematic view lost orders or accepted stale input");
        int released = seats.Revision(2) - 1;
        var inFlight = seats.CaptureLease(1, 2, released);
        Check(!seats.PermitsOrder(1, 2, released) && seats.PermitsOrder(1, 2, released, inFlight) &&
            !seats.PermitsOrder(3, 2, released, seats.CaptureLease(3, 2, released)) &&
            !seats.PermitsOrder(1, 2, revision, seats.CaptureLease(1, 2, revision)),
            "Wrong authority for order in flight during uncontested release");
        View(2, 2);
        View(2, 0);
        seats.ExpireViews(1.5f);
        Check(!seats.PermitsOrder(1, 2, revision, queued) &&
            !seats.PermitsOrder(1, 2, released, seats.CaptureLease(1, 2, released)),
            "Takeover did not cancel queued order");
        released = seats.Revision(2) - 1;
        seats.Disconnect(2);
        Check(!seats.PermitsOrder(2, 2, released, seats.CaptureLease(2, 2, released)),
            "Disconnected player kept previous seat authority");
        queued = seats.CaptureLease(1, 2, seats.Revision(2));
        seats.Disconnect(1);
        Check(!seats.PermitsOrder(1, 2, seats.Revision(2), queued), "Disconnected player kept queued order");
        queued = seats.CaptureLease(1, 2, seats.Revision(2));
        seats.Disable(2);
        Check(!seats.PermitsOrder(1, 2, seats.Revision(2), queued), "Disabled drone kept queued order");
        Console.WriteLine("Pilot assignment, spectator queue, handoff, lease checks and event replication passed.");
    }
}
