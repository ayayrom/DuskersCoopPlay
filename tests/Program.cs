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
int port = FreePort();
float now = 0;
var controls = new PilotInput();
var seen = new HashSet<int>();
var guests = new List<Session>();
using var host = new Session(true, ip, port, "Host", "private", now);
Session Join(string name, string password = "private")
{
    var peer = new Session(false, ip, port, name, password, now);
    guests.Add(peer);
    return peer;
}
void Pump(Func<bool> until)
{
    for (int i = 0; i < 600; i++)
    {
        now += 0.01f;
        host.Tick(now, () => default, w => w.Write(7788), null);
        foreach (var guest in guests)
            guest.Tick(now, () => {
                if (guest.Slot != 1) return default;
                var next = controls;
                controls.Command = Order.None;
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
Reject<InvalidDataException>(() => PilotInput.Read(new BinaryReader(new MemoryStream(new byte[] {0,0,0,0,9,0,0,0,0,0,0}))));
using (var broken = new TcpClient(ip, port))
{
    broken.GetStream().Write([255, 255]);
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
controls = new PilotInput { Ship = 42, Drone = 2, Buttons = 1, Command = Order.Navigate, Target = 17 };
int orders = 0;
Pump(() => {
    host.ApplyInputs(now, input => {
        if (input.Command == Order.Navigate && input.Target == 17 && input.Ship == 42) orders++;
    });
    return orders == 1;
});
host.ApplyInputs(now, input => Check(input.Command == Order.None, "Replayed order"));
host.ApplyInputs(now + 1, _ => throw new Exception("Stale movement"));
foreach (var guest in guests) guest.Dispose();
Console.WriteLine("Password, capacity, roster, host start, world frames, input and disconnect passed.");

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
