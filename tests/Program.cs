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

if (args is ["--benchmark"])
{
    FrameIndexBenchmark.Run();
    return;
}

if (args is ["--eos-benchmark", var root])
{
    EosPipeBenchmark.Run(Path.GetFullPath(root));
    return;
}

if (args is ["--eos-check", var package])
{
    EosPreflight.Run(Path.GetFullPath(package), packaged: true);
    Console.WriteLine("Packaged host and guest loaded the bundled client and passed the offline relay and pipe checks.");
    return;
}

const string ip = "127.0.0.1";
{
    var a = new object();
    var b = new object();
    var values = new[] { a, null, b, a };
    void VerifySlots()
    {
        FrameIndex<object>.Refresh(values);
        foreach (var item in new[] { a, b, null, new object() })
            Check(FrameIndex<object>.Find(values, item) == Array.IndexOf(values, item), "Frame index changed a native slot");
    }
    VerifySlots();
    values[0] = b;
    VerifySlots();
    values = new[] { a, b };
    VerifySlots();
    FrameIndex<object>.Refresh(null);
    Check(FrameIndex<object>.Find(values, b) == 1, "Standalone frame writer requires an index");
}
using (var link = new PartialLink())
using (var peer = new Peer(link, 0))
{
    byte[] payload = new byte[4096];
    new Random(7).NextBytes(payload);
    peer.WriteFrame(Packet.World, (target, w, world) =>
    {
        Check(target == peer && world == payload, "Wrong world or recipient");
        w.Write(world);
    }, payload);
    peer.Flush();
    Check(peer.Busy, "Partial send completed too early");
    Reject<InvalidOperationException>(() => peer.WriteFrame(Packet.World, (_, w, world) => w.Write(world), payload));
    Reject<InvalidOperationException>(() => peer.Write(Packet.Input, w => w.Write(1)));
    while (peer.Busy) peer.Flush();
    peer.Write(Packet.Input, w => w.Write((byte)42));
    peer.Flush();
    link.Data.Position = 0;
    using var reader = new BinaryReader(link.Data);
    Check(reader.ReadInt32() == payload.Length + 1 && reader.ReadByte() == (byte)Packet.World &&
        reader.ReadBytes(payload.Length).SequenceEqual(payload), "Partial send changed payload");
    Check(reader.ReadInt32() == 2 && reader.ReadByte() == (byte)Packet.Input && reader.ReadByte() == 42 &&
        link.Data.Position == link.Data.Length && peer.BytesSent == link.Data.Length && !peer.Busy,
        "Short packet retained previous bytes");
}
PacketReadTests.Run();
PilotTests.Run();
var required = new Compatibility { Game = "1.205", Api = "1" };
required.Add("example", "1", "hash", "setting", false);
foreach (var difference in new[] { "Game", "Api", "Version", "Content", "Settings", "Missing", "None" })
{
    var actual = new Compatibility { Game = difference == "Game" ? "2" : "1.205", Api = difference == "Api" ? "2" : "1" };
    if (difference != "Missing")
        actual.Add("example", difference == "Version" ? "2" : "1", difference == "Content" ? "other" : "hash",
            difference == "Settings" ? "other" : "setting", false);
    actual.Add("hud", "1", "hash", "", true);
    Check((required.Rejection(actual) != null) == (difference is "Content" or "Settings"), "Manifest " + difference);
    Check(required.DifferentVersions(actual) == (difference == "Version" ? "example" : null),
        "Unexpected version warning for " + difference);
    Check(required.MissingFrom(actual) == (difference == "Missing" ? "example" : null) &&
        actual.MissingFrom(required) == null, "Unexpected mod warning for " + difference);
}
using (var effects = new MemoryStream())
{
    new WorldEvent(EventKind.Effect) { Variant = 56, X = -1, Y = 5, Z = 2 }.Write(new BinaryWriter(effects));
    effects.Position = 0;
    var impact = WorldEvent.Read(new BinaryReader(effects));
    Check(impact.Kind == EventKind.Effect && impact.Variant == 56 && impact.X == -1 &&
        impact.Y == 5 && impact.Z == 2, "Effect position changed");
}
foreach (var cue in Enum.GetValues<MissionEffect>())
{
    using var buffer = new MemoryStream();
    var original = new WorldEvent(EventKind.Effect) { Effect = cue };
    if (original.OnDrone) original.Source = -2;
    else if (cue == MissionEffect.Defense) original.Source = -1540;
    else if (cue == MissionEffect.Door) original.Source = 512;
    else if (cue == MissionEffect.Charge || cue == MissionEffect.Ram || original.OnCompanion) original.Source = 33;
    else if (!original.Global) original.X = 42;
    if (cue == MissionEffect.Charge || cue == MissionEffect.Mine || cue == MissionEffect.Drop) original.Variant = 1;
    if (cue == MissionEffect.Collision) original.Variant = 2;
    if (original.OnCompanion || original.Rescued) original.Variant = 3;
    if (cue == MissionEffect.Flat || cue == MissionEffect.Positional) original.Variant = 110;
    original.Write(new BinaryWriter(buffer));
    buffer.Position = 0;
    var copy = WorldEvent.Read(new BinaryReader(buffer));
    Check(copy.Kind == EventKind.Effect && copy.Effect == cue && copy.Source == original.Source &&
        copy.Variant == original.Variant && copy.X == original.X && buffer.Position == buffer.Length, "Effect changed " + cue);
}
foreach (var invalid in new[] {
    new WorldEvent(EventKind.Effect) { Effect = (MissionEffect)999 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Pry, Source = -PilotTable.Drones - 1 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Teleport },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Ram, Source = -3 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Bark, Source = -3 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Pant, Source = 1, Variant = 256 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.ShipBark, Variant = -1 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.MapIdle, Variant = 256 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Detection, Y = float.PositiveInfinity },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Door, Source = 513 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Door, Source = 0 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Charge, Source = 2, Variant = 4 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Defense, Source = -1 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Mine, Variant = -1 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Drop, Source = -1, Variant = 2 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Collision, Source = -1, Variant = 3 },
    new WorldEvent(EventKind.Effect) { Effect = MissionEffect.Positional, X = float.NaN } })
{
    using var buffer = new MemoryStream();
    invalid.Write(new BinaryWriter(buffer));
    buffer.Position = 0;
    Reject<InvalidDataException>(() => WorldEvent.Read(new BinaryReader(buffer)));
}
foreach (var order in Enum.GetValues<Order>())
{
    using var buffer = new MemoryStream();
    var original = new PilotInput { Sequence = 1, Ship = 22, Command = order, Target = 7,
        PassengerRevisions = new[] { -1, 0, 1, 42 },
        Route = new[] { 1, -2, 256 }, RepairId = "d3", Chained = true };
    original.Write(new BinaryWriter(buffer));
    buffer.Position = 0;
    var copy = PilotInput.Read(new BinaryReader(buffer));
    Check(copy.Command == order && copy.Target == 7 && buffer.Position == buffer.Length &&
        copy.Chained == original.NeedsDrone && (order != Order.Reroute || copy.Route.SequenceEqual(original.Route)) &&
        (order != Order.Transport || copy.PassengerRevisions.SequenceEqual(original.PassengerRevisions)) &&
        (order != Order.Repair || copy.RepairId == original.RepairId), "Order wire mismatch " + order);
    buffer.Position = 0;
    buffer.SetLength(buffer.Length - 1);
    Reject<EndOfStreamException>(() => PilotInput.Read(new BinaryReader(buffer)));
}
using (var buffer = new MemoryStream())
{
    var batch = new PilotInput { Sequence = 1, Command = Order.Open, FollowUps =
        Enumerable.Repeat(new PilotInput { Command = Order.Generator, OrderDrone = 2, Chained = true },
            PilotInput.MaxOrders - 1).ToArray() };
    var writer = new BinaryWriter(buffer);
    var reader = new BinaryReader(buffer);
    batch.Write(writer);
    buffer.Position = 0;
    var copy = PilotInput.Read(reader);
    Check(copy.FollowUps.Length == PilotInput.MaxOrders - 1 && buffer.Position == buffer.Length,
        "Full alias did not round-trip");
    buffer.Position = 0;
    buffer.SetLength(buffer.Length - 1);
    Reject<EndOfStreamException>(() => PilotInput.Read(reader));
    buffer.Position = 0;
    batch.FollowUps[0].Chained = false;
    batch.Write(writer);
    buffer.Position = 0;
    Reject<InvalidDataException>(() => PilotInput.Read(reader));
    batch.FollowUps = new PilotInput[PilotInput.MaxOrders];
    Reject<InvalidOperationException>(() => batch.Write(writer));
}
using (var delta = new MemoryStream())
{
    var before = Enumerable.Range(0, 400).Select(n => (byte)n).ToArray();
    var after = before[..133].Concat(new byte[] { 21, 37 }).Concat(before[200..]).ToArray();
    var writer = new BinaryWriter(delta);
    writer.WriteRevision(before, after);
    Check(delta.Length == 14, "Changed range should be two bytes");
    writer.WriteRevision(after, after.ToArray());
    Check(delta.Length == 18, "Identical frames should reuse the last revision");
    var reader = new BinaryReader(delta);
    delta.Position = 0;
    Reject<InvalidDataException>(() => reader.ReadRevision(null, 1024));
    delta.Position = 0;
    Reject<InvalidDataException>(() => reader.ReadRevision(before, 128));
    delta.Position = 0;
    Reject<InvalidDataException>(() => reader.ReadRevision(before[..200], 1024));
    delta.Position = 0;
    var restored = reader.ReadRevision(before, 1024);
    Check(restored.SequenceEqual(after) && ReferenceEquals(restored, reader.ReadRevision(restored, 1024)) &&
        before[133] == 133, "Mission revision damaged existing checkpoint");
    delta.SetLength(13);
    delta.Position = 0;
    Reject<EndOfStreamException>(() => reader.ReadRevision(before, 1024));
}
using (var delta = new MemoryStream())
{
    var before = new byte[16387];
    var after = before.ToArray();
    after[0] = 1;
    after[8191] = 2;
    after[8192] = 3;
    after[^1] = 4;
    var writer = new BinaryWriter(delta);
    var reader = new BinaryReader(delta);
    writer.WriteRevision(before, after);
    Check(delta.Length < 40, "Sparse updates resent unchanged blocks");
    delta.Position = 0;
    Check(reader.ReadRevision(before, before.Length).SequenceEqual(after) && delta.Position == delta.Length,
        "Lost sparse update or partial last run");
    delta.Position = 0;
    Reject<InvalidDataException>(() => reader.ReadRevision(null, before.Length));
    delta.Position = 0;
    Reject<InvalidDataException>(() => reader.ReadRevision(before[..^1], before.Length));
    delta.Position = 0;
    Reject<InvalidDataException>(() => reader.ReadRevision(before, 1024));
    delta.SetLength(delta.Length - 1);
    delta.Position = 0;
    Reject<EndOfStreamException>(() => reader.ReadRevision(before, before.Length));
    delta.Position = 11;
    writer.Write((byte)0); // invalid empty run
    delta.Position = 0;
    Reject<InvalidDataException>(() => reader.ReadRevision(before, before.Length));
    delta.Position = 10;
    writer.Write((byte)255);
    writer.Write(int.MaxValue);
    delta.Position = 0;
    Reject<InvalidDataException>(() => reader.ReadRevision(before, before.Length));
    Check(before.All(b => b == 0), "Failed sparse update damaged the prior checkpoint");
}
using (var delta = new MemoryStream())
{
    var random = new Random(413);
    var writer = new BinaryWriter(delta);
    var reader = new BinaryReader(delta);
    foreach (int length in new[] { 1, 63, 64, 254, 255, 256, 500, 8192, 65536 })
    {
        var before = new byte[length];
        random.NextBytes(before);
        foreach (int spacing in new[] { 1, 2, 3, 4, 15, 254, 255, 256, 4096 })
        {
            var after = before.ToArray();
            for (int pos = 0; pos < length; pos += spacing) after[pos] ^= 63;
            if (length > 4096) Array.Clear(after, 320, 511);
            delta.SetLength(0);
            writer.WriteRevision(before, after);
            Check(delta.Length <= length + 4, "Revision larger than full frame");
            delta.Position = 0;
            Check(reader.ReadRevision(before, length).SequenceEqual(after) && delta.Position == delta.Length,
                "Revision lost data at length " + length + ", spacing " + spacing);
        }
    }
}
RelayTests.Run();
RecoveryTests.Run();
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
using (var alone = new Session(true, ip, port, "Solo", "", 0))
{
    alone.Tick(0, () => default, null, null);
    alone.Start(44);
    alone.Begin(Stage.Mission, 2);
    alone.Ready();
    alone.Tick(1, () => default, _ => throw new Exception("Serialized world without a receiver"), null);
    Check(alone.TickNumber == 1 && alone.LocalInput.Sequence > 0, "Solo host clock or controls stalled");
}
float now = 0;
var controls = new PilotInput[PilotTable.Slots];
var events = new List<WorldEvent>[PilotTable.Slots];
for (int i = 0; i < events.Length; i++) events[i] = new List<WorldEvent>();
int snapshots = 0;
var seen = new HashSet<int>();
var guests = new List<Session>();
var steadyState = new byte[16 * 1024];
new Random(64).NextBytes(steadyState);
int stall = -1;
bool manualPause = false;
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
        host.UpdatePause(now, host.AllReady && !manualPause);
        host.Tick(now, () => controls[0], w =>
        {
            w.Write(7788);
            if (host.Stage == Stage.Loading) { w.Write(steadyState); return; }
            if (host.Stage != Stage.Mission) return;
            w.Write(host.TickNumber);
            w.Write(steadyState);
            w.Write(~host.TickNumber);
        }, null);
        foreach (var guest in guests)
            guest.Tick(now, () => {
                var next = controls[guest.Slot];
                controls[guest.Slot].Command = Order.None;
                return next;
            }, null, r => {
                Check(r.ReadInt32() == 7788, "Bad world frame");
                if (guest.Stage == Stage.Loading)
                    Check(r.ReadBytes(steadyState.Length).SequenceEqual(steadyState), "Missing stable world data");
                if (guest.Stage == Stage.Mission)
                    Check(r.ReadInt32() == guest.TickNumber && r.ReadBytes(steadyState.Length).SequenceEqual(steadyState) &&
                        r.ReadInt32() == ~guest.TickNumber,
                        "Incorrect mission revision");
                if (guest.Slot != stall) guest.AppliedWorld();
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
foreach (int value in new[] { -1, 0, 0xfffea, -2, 3, 3 << 2, 3 << 4, 1 << 20 })
{
    using var reader = new BinaryReader(new MemoryStream(BitConverter.GetBytes(value)));
    if (value is -1 or 0 or 0xfffea)
        Check(reader.ReadDifficulty() == value, "Lost valid campaign settings");
    else Reject<InvalidDataException>(() => reader.ReadDifficulty());
}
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
host.SetOpen(false);
Refused("private", "Lobby closed to new players.");
host.SetOpen(true);
host.Manifest.Add("example.missing", "1", "content", "config", false);
host.Manifest.Add("example.game", "2", "content", "config", false);
using (var incompatible = Join("Incompatible"))
{
    incompatible.Manifest.Add("example.game", "2", "other", "config", false);
    try { Pump(() => false); }
    catch (IOException e) when (e.Message.Contains("example.game")) { }
    Check(!incompatible.Joined && host.Chat.Length == 0, "Missing mod masked a conflict or warned before admission");
    guests.Remove(incompatible);
}
host.Manifest = new Compatibility();
var first = Join("Ada");
first.Manifest.Add("example.hud", "1", "other", "", true);
var second = Join("Bruno");
var third = Join("Cy");
Pump(() => guests.All(g => g.Count == 4 && g.Locked));
Check(guests.Select(g => g.Slot).Distinct().Count() == 3, "Duplicate slots");
Check(guests.All(g => g.Players.SequenceEqual(host.Players)), "Different rosters");
Refused("private", "Lobby full.");
Check(!first.Remove(second.Slot) && !first.SetOpen(false), "Guest administration");
Check(first.Say("hello; exit") && !first.Say("spam") && !host.Say("<color>"), "Chat validation");
Pump(() => guests.All(g => g.Chat.Length == 1));
Check(host.Chat.Single() == "Ada > hello; exit" && host.Remove(second.Slot), "Host removal or chat");
guests.Remove(second);
second.Dispose();
Pump(() => guests.All(g => g.Count == 3));
using var replacement = Join("Delta");
Pump(() => guests.All(g => g.Count == 4));
Reject<InvalidOperationException>(() => first.Start(1));
host.Start(12345);
Pump(() => seen.Count == 3);
int settled = host.TickNumber;
Pump(() => host.TickNumber >= settled + 85);
Check(host.SendRate < steadyState.Length * 2, "Unchanged loading payload sent every tick");
Check(guests.All(g => g.Seed == host.Seed), "Different universe seeds");
Check(guests.All(g => g.Opening == OpeningMode.Nursery), "Different campaign openings");
host.Cursors[0] = new CrewCursor(FocusKind.Map, 7384);
first.Views[first.Slot] = CrewView.Drones;
first.Cursors[first.Slot] = new CrewCursor(FocusKind.Drone, 3, 2);
Pump(() => host.Cursors[first.Slot].Target == 3 && guests.All(g =>
    g.Cursors[0].Target == 7384 && g.Views[first.Slot] == CrewView.Drones &&
    g.Cursors[first.Slot].Kind == FocusKind.Drone && g.Cursors[first.Slot].Detail == 2));
Refused("private", "Campaign already started.");
host.Begin(Stage.Mission, 42);
host.Available = 30;
host.Ready();
host.SetSnapshot(BitConverter.GetBytes(77331));
Pump(() => guests.All(g => g.Stage == Stage.Mission && g.Ship == 42) && snapshots == 3);
Check(host.Cursors.All(c => c.Kind == FocusKind.None) &&
    guests.All(g => g.Cursors.All(c => c.Kind == FocusKind.None)), "Stale crew cursor after transition");
foreach (var guest in guests.Take(2)) guest.Ready();
Pump(() => host.ReadyCount == 3);
Check(!host.AllReady, "Started without the fourth operator");
Pump(() => guests.All(g => g.ReadyCount == 3));
Check(host.WaitReason().Contains(host.Players[guests[2].Slot]) && guests.All(g => g.WaitReason() == host.WaitReason()),
    "Loading wait did not identify the last player");
Check(host.RequestStart("begin") == null, "A loading player can be forced");
guests[2].Views[guests[2].Slot] = CrewView.Briefing;
Pump(() => host.Readers().Length > 0 && guests.All(g => g.Readers() == host.Readers()));
Check(host.RequestStart("begin").Contains("Repeat") && host.RequestStart("status").Contains("Repeat") &&
    !host.SkipBriefing && first.RequestStart("status") == null, "Forced start without repeated host input");
host.RequestStart("status");
Pump(() => guests.All(g => g.SkipBriefing));
Check(!host.AllReady && host.TakeFirstOrder() == null, "Force bypassed readiness");
guests[2].Ready();
Pump(() => guests.All(g => g.AllReady));
Check(host.TakeFirstOrder() == "status" && host.TakeFirstOrder() == null, "First command lost or duplicated");
Check(host.WaitReason() == null && guests.All(g => g.WaitReason() == null), "Loading wait stayed after ready");
first.RequestResync();
Pump(() => snapshots == 4);
Check(host.Resyncs == 1 && first.FullUpdates == 1, "Missing or duplicate snapshot");
Pump(() => host.Synchronizing && guests.All(g => g.Synchronizing));
float heldAt = now;
Pump(() => !host.Synchronizing && guests.All(g => !g.Synchronizing));
Check(now - heldAt is >= 0.19f and < 0.5f && host.SyncPauses == 1, "Missed short repair pause");

string reportText = "Warning\n" + new string('u', 8000);
for (int i = 0; i < 72; i++)
    host.Broadcast(new WorldEvent(i % 2 == 0 ? EventKind.SystemMessage : EventKind.Console, message: reportText + i)
        { Severity = 6, Icon = (byte)(i % 2 == 0 ? 2 : 0) });
Pump(() => guests.All(g => events[g.Slot].Count(e => e.Native) == 72));
foreach (var guest in guests)
{
    var messages = events[guest.Slot].Where(e => e.Native).ToArray();
    for (int i = 0; i < messages.Length; i++)
        Check(messages[i].Message == reportText + i && messages[i].Severity == 6 &&
            messages[i].Icon == (i % 2 == 0 ? 2 : 0), "Multiline output or icon changed");
}
using (var bad = new MemoryStream())
{
    new WorldEvent(EventKind.SystemMessage) { Icon = 3 }.Write(new BinaryWriter(bad));
    bad.Position = 0;
    Reject<InvalidDataException>(() => WorldEvent.Read(new BinaryReader(bad)));
}

const int burst = 1024;
for (int eventId = 1; eventId <= burst; eventId++)
    host.Broadcast(new WorldEvent(eventId % 2 == 0 ? EventKind.Damage : EventKind.Projectile)
    {
        Source = eventId, Target = -1, Amount = eventId + 0.5f, Variant = 1
    });
Pump(() => guests.All(g => events[g.Slot].Count(e => e.Source != 0) == burst));
foreach (var guest in guests)
{
    var received = events[guest.Slot].Where(e => e.Source != 0).ToArray();
    for (int i = 0; i < received.Length; i++)
        Check(received[i].Source == i + 1 && received[i].Target == -1 && received[i].Amount == i + 1.5f &&
            received[i].Kind == (i % 2 == 0 ? EventKind.Projectile : EventKind.Damage), "Combat event order");
}

// The same input switches into drone view and sends an alias. Both drone
// orders use the seat revision from before the switch.
controls[1] = new PilotInput {
    Ship = 42, Drone = 1, Command = Order.Open, FollowUps = [
        new PilotInput { Command = Order.Navigate, OrderDrone = 1, Chained = true, OrderRevision = host.Pilots.Revision(1) },
        new PilotInput { Command = Order.Generator, OrderDrone = 1, Chained = true, OrderRevision = host.Pilots.Revision(1) }
    ]
};
var batchOrders = new List<PilotInput>();
Pump(() => {
    host.ApplyOrders((slot, input) => {
        Check(slot == 1 && input.Ship == 42 && input.Epoch == host.Epoch, "Alias lost sender or mission");
        batchOrders.Add(input);
    });
    return batchOrders.Count > 0;
});
Check(batchOrders.Select(i => i.Command).SequenceEqual(new[] { Order.Open, Order.Navigate, Order.Generator }) &&
    batchOrders.All(i => i.Sequence == batchOrders[0].Sequence) && host.Pilots.Owner(1) == 1,
    "Alias split across ticks or lost order during view switch");
controls[1] = new PilotInput { Ship = 42 };
Pump(() => host.Pilots.Owner(1) == -1);
Check(host.CanApplyOrder(1, batchOrders[2]), "Leaving drone view canceled follow-up");
controls[1] = new PilotInput { Ship = 42, Drone = 3, Command = Order.Pry, OrderDrone = 3, Target = 2 };
var switched = new List<Order>();
Pump(() => {
    host.ApplyOrders((slot, order) => { if (slot == 1) switched.Add(order.Command); });
    return switched.Count != 0;
});
Check(host.Pilots.Owner(3) == 1 && switched.SequenceEqual(new[] { Order.Pry }),
    "View switch rejected its own direct order");
controls[1] = new PilotInput { Ship = 42, Drone = 4, Command = Order.Transport,
    PassengerRevisions = new[] { host.Pilots.Revision(1), -1, -1, host.Pilots.Revision(4) } };
Pump(() => {
    host.ApplyOrders((slot, order) => { if (slot == 1) switched.Add(order.Command); });
    return switched.Count == 2;
});
Check(host.Pilots.Owner(4) == 1 && switched[1] == Order.Transport, "View switch rejected its own transport");
controls[1] = new PilotInput { Ship = 42 };
Pump(() => guests.All(g => g.Pilots.Owner(4) == -1));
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
controls[1].Chained = true;
PilotInput followUp = default;
int orders = 0;
Pump(() => {
    host.ApplyOrders((slot, input) => {
        if (slot == 1 && input.Command == Order.Navigate && input.Target == 17 && input.Ship == 42)
        {
            followUp = input;
            orders++;
        }
    });
    return orders == 1;
});
Check(followUp.Chained && host.CanApplyOrder(1, followUp), "Chained order lost pilot permission");
host.ApplyOrders((_, _) => throw new Exception("Replayed order"));
Check(events[1].Count(e => e.Kind == EventKind.Acquired && e.Drone == 2) == 1 &&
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
    w.Write(owner.Generation);
    w.Write(owner.TickNumber);
    w.Write(owner.TickNumber);
    w.Write(0);
    w.Write(true);
    w.Write(false);
    w.Write((byte)CrewView.System);
    w.Write(0);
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
((LanLink)peers[0].Link).Socket.Shutdown(SocketShutdown.Both);
controls[1] = new PilotInput { Ship = 42 };
Pump(() => host.Count == 3 && host.Pilots.Owner(2) == 2 && owner.Reconnecting);
host.Broadcast(new WorldEvent(EventKind.Console, message: "Delayed result"));
Pump(() => host.Count == 4 && owner.Reconnects == 1 && snapshots == 5);
Check(owner.Chat.Count(line => line == "Ada > hello; exit") == 1, "Chat replay");
Check(!host.AllReady && owner.Slot == 1, "Reconnected guest bypassed loading barrier");
owner.Ready();
Pump(() => guests.All(g => g.AllReady && g.Pilots.Owner(2) == 2));
Check(!host.CanApplyOrder(1, followUp), "Queued order survived a pilot handoff");
var group = new PilotInput { Ship = host.Ship, Epoch = host.Epoch, Command = Order.Transport,
    PassengerRevisions = new[] { -1, host.Pilots.Revision(2), -1, -1 } };
Check(!host.CanApplyOrder(1, group) && host.CanApplyOrder(2, group), "Group jump ignored passenger ownership");
Check(guests.All(g => events[g.Slot].Count(e => e.Message == "Delayed result") == 1),
    "Missing or duplicated delayed response after reconnect");
int ticks = host.TickNumber;
float start = now;
Pump(() => now >= start + 3);
Check(host.TickNumber - ticks is >= 115 and <= 125, "World cadence outside 40 Hz tolerance");
Check(guests.All(g => host.TickNumber - g.TickNumber < 5), "World stream stalled");
Check(guests.All(g => events[g.Slot].Count(e => e.Source != 0) == burst), "Replayed combat event");
Check(host.EventOverflows == 0 && guests.All(g => g.ReceiveRate > 0 && g.SendRate > 0 &&
    g.UpdatesPerSecond >= 30 && g.EventOverflows == 0), "Invalid network measurements");
Check(host.SendRate < steadyState.Length * 10, "Unchanged checkpoint bytes resent every tick");
float clearAt = now;
Pump(() => now > clearAt + 5.2f);
int priorPauses = host.SyncPauses;
stall = 3;
int oldOwner = host.Pilots.Owner(2);
Pump(() => host.Synchronizing && guests.All(g => g.Synchronizing));
Check(host.WaitReason().Contains(host.Players[stall]) && guests.All(g => g.WaitReason() == host.WaitReason()),
    "Repair pause did not identify the stalled player");
heldAt = now;
Check(host.Buttons(2, now) == 0, "Accepted movement during recovery");
Pump(() => {
    first.RequestResync();
    return !host.Synchronizing;
});
Check(now - heldAt is >= 1.9f and < 2.1f, "Stalled player extended the recovery deadline");
Pump(() => now > heldAt + 3);
Check(host.SyncPauses == priorPauses + 1 && host.Pilots.Owner(2) == oldOwner,
    "Repeated pauses or lost ownership during a stall");
stall = -1;
Pump(() => now > heldAt + 7.2f);
manualPause = true;
int refreshes = first.FullUpdates;
first.RequestResync();
Pump(() => first.FullUpdates > refreshes);
Pump(() => now > heldAt + 7.6f);
manualPause = false;
Pump(() => now > heldAt + 7.9f);
Check(host.SyncPauses == priorPauses + 1, "Recovery stole a manual pause");
host.Begin(Stage.Map, 43);
Pump(() => guests.All(g => g.Stage == Stage.Map && !g.AllReady && g.Pilots.Owner(2) == -1));
int reused = 0, initialSequence = first.LocalInput.Sequence;
first.ReuseMap = () => { reused++; return true; };
start = now;
Pump(() => now >= start + 1);
Check(reused >= 35 && first.LocalInput.Sequence - initialSequence is >= 18 and <= 22,
    "Expected unchanged maps to reuse decoded state and send 20 guest updates per second");
refreshes = first.FullUpdates;
first.RequestResync();
Pump(() => first.FullUpdates > refreshes);
first.ReuseMap = null;

// The game can roll scanner wear, charge for a jump and change the
// destination before the network gets a chance to send a single frame.
host.Broadcast(new WorldEvent(EventKind.FleetChange, message: "Scanner deteriorating"));
host.Broadcast(new WorldEvent(EventKind.Console, message: "Old ship result"));
host.Begin(Stage.Map, 44);
Pump(() => guests.All(g => g.Epoch == host.Epoch));
Check(guests.All(g => events[g.Slot].Count(e => e.Message == "Scanner deteriorating") == 1 &&
    !events[g.Slot].Any(e => e.Message == "Old ship result")), "Lost a scanner warning or repeated an old ship result");
host.Begin(Stage.Map, 43);
Pump(() => guests.All(g => g.Epoch == host.Epoch));

// Regenerating a map can land at the same ship. All clients must
// invalidate their old map even if every displayed ID stayed the same.
var priorEpoch = host.Epoch;
Reject<InvalidOperationException>(() => host.Begin(Stage.Map, 43, reset: RunReset.Player, seed: 32711));
Check(host.Seed == 12345 && host.Epoch == priorEpoch, "Player reset changed the universe");
host.Broadcast(new WorldEvent(EventKind.FleetChange, message: "Previous fleet"));
host.Begin(Stage.Map, 43, reset: RunReset.Galaxy, seed: host.Seed);
Pump(() => guests.All(g => g.ResetEpoch == priorEpoch + 1 && g.LastReset == RunReset.Galaxy));
Check(guests.All(g => !events[g.Slot].Any(e => e.Message == "Previous fleet")), "Fleet warning crossed a reset");
host.Begin(Stage.Map, 43, reset: RunReset.Universe, seed: 32711);
Pump(() => guests.All(g => g.Seed == 32711 && g.LastReset == RunReset.Universe &&
    g.ResetEpoch == priorEpoch + 2 && g.Epoch == g.ResetEpoch));
Reject<InvalidOperationException>(() => host.Begin(Stage.Mission, 43, reset: RunReset.NewRun, seed: 12345));
Reject<InvalidOperationException>(() => host.Begin(Stage.Map, 43, reset: (RunReset)255, seed: host.Seed));
host.Begin(Stage.Map, 43, reset: RunReset.NewRun, seed: 12345);
Pump(() => guests.All(g => g.Seed == 12345 && g.LastReset == RunReset.NewRun &&
    g.ResetEpoch == priorEpoch + 3 && g.Epoch == g.ResetEpoch));
refreshes = first.FullUpdates;
first.RequestResync();
Pump(() => first.FullUpdates > refreshes);
Check(first.ResetEpoch == host.Epoch, "Resync repeated a campaign reset");

// Neither reset is published until the player has a new starting location.
host.Begin(Stage.Loading, 0);
host.Begin(Stage.Map, 43, reset: RunReset.Universe, seed: 610260618);
int universeEpoch = host.Epoch;
host.Begin(Stage.Loading, 0);
host.Begin(Stage.Map, 44, reset: RunReset.Player, seed: host.Seed);
Pump(() => guests.All(g => g.LastReset == RunReset.Player && g.Seed == host.Seed &&
    g.UniverseEpoch == universeEpoch && g.ResetEpoch == host.Epoch && g.Ship == 44));

// Wait for the loading barrier, then stall before applying the very first
// world. A manual pause interrupting recovery must still start the cooldown.
stall = 3;
priorPauses = host.SyncPauses;
host.Begin(Stage.Mission, 43);
host.Ready();
Pump(() => guests.All(g => g.Stage == Stage.Mission));
foreach (var guest in guests) if (guest.Slot != stall) guest.Ready();
start = now;
Pump(() => now > start + 1.6f);
Check(!host.AllReady && host.SyncPauses == priorPauses, "Timed out while still loading");
var stalled = guests.Single(g => g.Slot == stall);
refreshes = stalled.FullUpdates;
stalled.Ready();
Pump(() => host.AllReady);
start = now;
Pump(() => stalled.FullUpdates > refreshes && guests.All(g => g.Synchronizing));
Check(now - start is >= 1.2f and < 1.6f && host.SyncPauses == priorPauses + 1, "First world stall missed");
manualPause = true;
Pump(() => guests.All(g => !g.Synchronizing));
stall = -1;
manualPause = false;
refreshes = first.FullUpdates;
first.RequestResync();
Pump(() => first.FullUpdates > refreshes);
Pump(() => now > start + 2);
Check(host.SyncPauses == priorPauses + 1, "Interrupted pause bypassed cooldown");
foreach (var guest in guests) guest.Dispose();
Console.WriteLine("Password, capacity, roster, host start, barriers, 40 Hz worlds, pilot queues, numbered orders, bounded recovery pauses, resync and reconnect passed.");

port = FreePort();
using var open = new Session(true, ip, port, "Host", "", 0);
using var join = new Session(false, ip, port, "Guest", "", 0);
open.Manifest.Add("host.mod", "1", "content", "", false);
open.Manifest.Add("another.mod", "1", "content", "", false);
open.Manifest.Game = "1.205";
join.Manifest.Game = "1.204";
open.Manifest.Api = "2.2.2";
join.Manifest.Api = "2.2.0";
open.Manifest.Add("shared.mod", "2", "a/b", "", false);
join.Manifest.Add("shared.mod", "1", "c/d", "", false);
for (int i = 0; i < 127; i++)
    join.Manifest.Add("guest.mod." + i.ToString("D3") + new string('x', 115), "1", "content", "", false);
for (int i = 0; i < 300 && !join.Joined; i++)
{
    open.Tick(i / 100f, () => default, null, null);
    join.Tick(i / 100f, () => default, null, null);
    Thread.Sleep(1);
}
Check(join.Joined && !join.Locked && join.Count == 2, "Open lobby failed");
Check(open.Chat.SequenceEqual(join.Chat) && join.Chat.Length == 5 &&
    join.Chat[0] == "[Warning] Duskers version mismatch with Guest. Host uses 1.205" &&
    join.Chat[1] == "[Warning] DuskersAPI version mismatch with Guest. Host uses 2.2.2" &&
    join.Chat[2] == "[Warning] Guest has different mod versions: shared.mod" &&
    join.Chat[3] == "[Warning] Guest is missing host.mod, another.mod" &&
    join.Chat[4].StartsWith("[Warning] Host is missing guest.mod.") && join.Chat[4].EndsWith("and 126 more used by Guest"),
    "Compatibility warnings did not reach both players");
Console.WriteLine("Open lobby and compatibility warnings passed.");

foreach (int version in new[] { 9, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, Protocol.Version, Protocol.Version + 1 })
{
    using var legacy = new TcpListener(IPAddress.Loopback, 0);
    legacy.Start();
    using var current = new Session(false, ip, ((IPEndPoint)legacy.LocalEndpoint).Port, "Guest", "", 0);
    current.Tick(0, () => default, null, null);
    using var connection = legacy.AcceptTcpClient();
    using var legacyWriter = new BinaryWriter(connection.GetStream());
    legacyWriter.Write(37);
    legacyWriter.Write((byte)Packet.Challenge);
    legacyWriter.Write(version);
    legacyWriter.Write(new byte[32]);
    legacyWriter.Flush();
    var notices = new List<string>();
    current.ChatReceived += notices.Add;
    for (int i = 1; connection.Available < 5 && i < 200; i++)
    {
        current.Tick(i / 100f, () => default, null, null);
        Thread.Sleep(1);
    }
    using var login = new BinaryReader(connection.GetStream());
    Check(connection.Available >= 5 && login.ReadInt32() > 1 && login.ReadByte() == (byte)Packet.Login,
        "Protocol version blocked login");
    Check(version == Protocol.Version ? notices.Count == 0 :
        notices.Count == 1 && notices[0].StartsWith("[Warning] CoopPlay protocol mismatch") &&
        notices[0].Contains("Host uses " + version + ","), "Incorrect protocol warning");
    Console.WriteLine($"Protocol {version} login passed.");
}

sealed class PartialLink : ILink
{
    public readonly MemoryStream Data = new();
    public bool Connected => true;
    public int Send(byte[] data, int offset, int length)
    {
        int count = Math.Min(length, 101);
        Data.Write(data, offset, count);
        return count;
    }
    public int Receive(byte[] data, int offset, int length) => throw new NotSupportedException();
    public void Dispose() => Data.Dispose();
}
