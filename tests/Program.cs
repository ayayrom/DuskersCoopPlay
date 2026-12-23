using System.Net;
using System.Net.Sockets;
using CoopPlay;

static void Check(bool pass, string message)
{
    if (!pass) throw new Exception(message);
}

static void Reject<T>(Action test) where T : Exception
{
    try { test(); }
    catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}

static int FreePort()
{
    using var socket = new TcpListener(IPAddress.Loopback, 0);
    socket.Start();
    return ((IPEndPoint)socket.LocalEndpoint).Port;
}

const string ip = "127.0.0.1";
PilotTests.Run();
using (var stream = new MemoryStream())
using (var output = new BinaryWriter(stream))
using (var input = new BinaryReader(stream))
{
    string report = new string('x', 3000) + " + \u03b2";
    output.Display(report);
    Reject<InvalidOperationException>(() => output.Display(new string('x', 32769)));
    output.Display("bad\0input");
    output.Write((ushort)10);
    stream.Position = 0;
    Check(input.Display() == report, "Truncated statistics");
    Reject<InvalidDataException>(() => input.Display());
    Reject<EndOfStreamException>(() => input.Display());
}
int port = FreePort();
float now = 0;
var controls = new PilotInput[PilotTable.Slots];
var events = new List<WorldEvent>[PilotTable.Slots];
for (int i = 0; i < events.Length; i++) events[i] = new List<WorldEvent>();
int snapshots = 0;
var seen = new HashSet<int>();
var guests = new List<Session>();
using var host = new Session(true, ip, port, "Host", "private", now);
Session Join(string name, string password = "private")
{
    var peer = new Session(false, ip, port, name, password, now);
    peer.Notification += e => events[peer.Slot].Add(e);
    peer.ReceivedSnapshot += r =>
    {
        Check(r.ReadInt32() == 77331, "Bad full snapshot");
        snapshots++;
    };
    guests.Add(peer);
    return peer;
}
void Pump(Func<bool> until)
{
    for (int i = 0; i < 600; i++)
    {
        now += 0.01f;
        host.Tick(now, () => controls[0], w => w.Write(7788), null);
        foreach (var guest in guests)
            guest.Tick(now, () => {
                var next = controls[guest.Slot];
                controls[guest.Slot].Command = Order.None;
                return next;
            }, null, r => {
                Check(r.ReadInt32() == 7788, "Bad world frame");
                seen.Add(guest.Slot);
            });
        if (until()) return;
        Thread.Sleep(1);
    }
    throw new Exception("Timed out");
}
void Refused(string password, string expected)
{
    using var visitor = Join("Visitor", password);
    try { Pump(() => false); }
    catch (IOException e) when (e.Message == expected) { }
    Check(!visitor.Joined, "Rejected player admitted");
    guests.Remove(visitor);
}

Reject<ArgumentException>(() => new Session(true, "0.0.0.0", port, "Host", "", now));
Reject<InvalidDataException>(() => Protocol.Name("  "));
using (var stream = new MemoryStream())
{
    new PilotInput { Sequence = 3, Drone = 9 }.Write(new BinaryWriter(stream));
    stream.Position = 0;
    Reject<InvalidDataException>(() => PilotInput.Read(new BinaryReader(stream)));
}
using (var broken = new TcpClient(ip, port))
{
    broken.GetStream().Write([255, 255, 255, 255]);
    Pump(() => now > 0.25f);
}
Refused("wrong", "Incorrect password.");
Check(host.Count == 1, "Rejected guest in roster");
var first = Join("Ada");
var second = Join("Bruno");
var third = Join("Cy");
Pump(() => guests.All(g => g.Count == 4 && g.Locked));
Check(guests.Select(g => g.Slot).Distinct().Count() == 3, "Duplicate slots");
Check(guests.All(g => g.Players.SequenceEqual(host.Players)), "Different rosters");
Refused("private", "Lobby full.");
guests.Remove(second);
second.Dispose();
Pump(() => guests.All(g => g.Count == 3));
using var replacement = Join("Delta");
Pump(() => guests.All(g => g.Count == 4));
Reject<InvalidOperationException>(() => first.Start(1));
host.Start(12345);
Pump(() => seen.Count == 3);
Check(guests.All(g => g.Seed == host.Seed), "Different universe seeds");
Refused("private", "Campaign already started.");
host.Begin(Stage.Mission, 42);
host.Available = 30;
host.Ready();
host.SetSnapshot(BitConverter.GetBytes(77331));
Pump(() => guests.All(g => g.Stage == Stage.Mission && g.Ship == 42) && snapshots == 3);
foreach (var guest in guests.Take(2)) guest.Ready();
Pump(() => host.ReadyCount == 3);
Check(!host.AllReady, "Started without the fourth operator");
guests[2].Ready();
Pump(() => guests.All(g => g.AllReady));
first.RequestResync();
Pump(() => snapshots == 4);
Check(host.Resyncs == 1, "Duplicate snapshot");

for (int eventId = 1; eventId <= 140; eventId++)
    host.Broadcast(new WorldEvent(eventId % 2 == 0 ? EventKind.Damage : EventKind.Projectile)
    {
        Source = eventId, Target = -1, Amount = eventId + 0.5f, Variant = 1
    });
Pump(() => guests.All(g => events[g.Slot].Count(e => e.Source != 0) == 140));
foreach (var guest in guests)
{
    var received = events[guest.Slot].Where(e => e.Source != 0).ToArray();
    for (int i = 0; i < received.Length; i++)
        Check(received[i].Source == i + 1 && received[i].Target == -1 && received[i].Amount == i + 1.5f &&
            received[i].Kind == (i % 2 == 0 ? EventKind.Projectile : EventKind.Damage), "Combat event order");
}

controls[0] = new PilotInput { Ship = 42, Drone = 2 };
Pump(() => guests.All(g => g.Pilots.Owner(2) == 0));
for (int slot = 1; slot <= 3; slot++)
{
    controls[slot] = new PilotInput { Ship = 42, Drone = 2, Buttons = 1 };
    Pump(() => guests.All(g => g.Pilots.Position(2, slot) == slot));
}
Check(host.Buttons(2, now) == 0, "Stationary host displaced");
controls[1].Command = Order.Navigate;
controls[1].OrderDrone = 2;
Pump(() =>
{
    host.ApplyOrders((_, _) => throw new Exception("Spectator navigation accepted"));
    return events[1].Any(e => e.Kind == EventKind.CommandResult);
});
controls[0] = new PilotInput { Ship = 42 };
Pump(() => guests.All(g => g.Pilots.Owner(2) == 1) && host.Buttons(2, now) == 1);
Check(host.Buttons(2, now + 1) == 0 && host.Pilots.Owner(2) == 1, "Stale input or lost pilot");
controls[1].Command = Order.Navigate;
controls[1].OrderDrone = 2;
controls[1].Target = 17;
int orders = 0;
Pump(() => {
    host.ApplyOrders((slot, input) => {
        if (slot == 1 && input.Command == Order.Navigate && input.Target == 17 && input.Ship == 42) orders++;
    });
    return orders == 1;
});
host.ApplyOrders((_, _) => throw new Exception("Replayed order"));
Check(events[1].Count(e => e.Kind == EventKind.Acquired) == 1 &&
    events[1].Count(e => e.Kind == EventKind.Queued) == 1, "Event spam");
var owner = guests.Single(g => g.Slot == 1);
var peers = (List<Peer>)typeof(Session).GetField("peers", System.Reflection.BindingFlags.Instance |
    System.Reflection.BindingFlags.NonPublic)!.GetValue(owner)!;
int rejected = host.RejectedInputs;
Pump(() => !peers[0].Busy);
peers[0].Write(Packet.Input, w =>
{
    new PilotInput {
        Sequence = 1, Epoch = host.Epoch, Ship = 42, Drone = 2, Request = PilotRequest.Observe,
        Revision = host.Pilots.Revision(2), Command = Order.Gather, Option = Option.All,
        OrderDrone = 2, OrderRevision = host.Pilots.Revision(2)
    }.Write(w);
    w.Write(owner.TickNumber);
    w.Write(0);
    w.Write(true);
    w.Write(false);
});
Pump(() => host.RejectedInputs > rejected);
host.ApplyOrders((_, _) => throw new Exception("Repeated command sequence accepted"));
controls[3] = new PilotInput {
    Ship = 42, Drone = 2, Buttons = 1, Command = Order.Swap, OrderDrone = 3, Target = 2,
    TargetRevision = host.Pilots.Revision(2), OrderRevision = host.Pilots.Revision(3),
    RevisionCaptured = true, SourceSlot = 1, TargetSlot = 2
};
Pump(() => {
    host.ApplyOrders((_, _) => throw new Exception("Swap took equipment from another pilot"));
    return events[3].Any(e => e.Kind == EventKind.CommandResult && e.Position == 1);
});
var transport = (Socket)typeof(Peer).GetField("socket", System.Reflection.BindingFlags.Instance |
    System.Reflection.BindingFlags.NonPublic)!.GetValue(peers[0])!;
transport.Shutdown(SocketShutdown.Both);
controls[1] = new PilotInput { Ship = 42 };
Pump(() => host.Count == 3 && host.Pilots.Owner(2) == 2 && owner.Reconnecting);
Pump(() => host.Count == 4 && owner.Reconnects == 1 && snapshots == 5);
Check(!host.AllReady && owner.Slot == 1, "Reconnected guest bypassed loading barrier");
owner.Ready();
Pump(() => guests.All(g => g.AllReady && g.Pilots.Owner(2) == 2));
int ticks = host.TickNumber;
float start = now;
Pump(() => now >= start + 3);
Check(host.TickNumber - ticks is >= 115 and <= 125, "World cadence outside 40 Hz tolerance");
Check(guests.All(g => host.TickNumber - g.TickNumber < 5), "World stream stalled");
Check(guests.All(g => events[g.Slot].Count(e => e.Source != 0) == 140), "Replayed combat event");
host.Begin(Stage.Map, 43);
Pump(() => guests.All(g => g.Stage == Stage.Map && !g.AllReady && g.Pilots.Owner(2) == -1));
foreach (var guest in guests) guest.Dispose();
Console.WriteLine("Password, capacity, roster, host start, barriers, 40 Hz worlds, pilot queues, numbered orders, resync and reconnect passed.");

port = FreePort();
using var open = new Session(true, ip, port, "Host", "", 0);
using var join = new Session(false, ip, port, "Guest", "", 0);
for (int i = 0; i < 300 && !join.Joined; i++)
{
    open.Tick(i / 100f, () => default, null, null);
    join.Tick(i / 100f, () => default, null, null);
    Thread.Sleep(1);
}
Check(join.Joined && !join.Locked && join.Count == 2, "Open lobby failed");
Console.WriteLine("Open lobby passed.");
