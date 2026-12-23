using CoopPlay;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

static void Check(bool condition, string description)
{
    if (!condition) throw new Exception(description);
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}

static int LocalPort()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
}

var board = new Board {
    Status = "Ready", Activity = "r1 / Idle",
    Drones = [new DroneView { Name = "Zoë", Assigned = true, Number = 3, Health = 42, MaxHealth = 50 }],
    Rooms = [new RoomView { Id = -42, Label = "r2", X = 105, Y = -10, Width = 8, Height = 6, Powered = true }]
};

byte[] encoded = Protocol.Encode(board);
var snapshot = Protocol.Decode(encoded);
Check(snapshot.Drones[0].Name == "Zoë" && snapshot.Drones[0].Assigned &&
    snapshot.Rooms[0].Powered && snapshot.Rooms[0].Y == -10, "Board round trip");
Reject<EndOfStreamException>(() => Protocol.Decode(encoded[..^1]));
Reject<InvalidDataException>(() => Protocol.Decode([..encoded, 1]));
Reject<InvalidDataException>(() => Protocol.ReadOrder([255, 0, 0, 0, 0]));
Reject<InvalidDataException>(() => Protocol.ReadOrder([1, 42]));
board.Rooms[0].X = float.NaN;
Reject<InvalidDataException>(() => Protocol.Decode(Protocol.Encode(board)));
board.Rooms[0].X = 105;
Reject<FormatException>(() => Session.Join("bad invite", 0));
Reject<ArgumentException>(() => Session.Host("0.0.0.0", 27835));
Console.WriteLine("Protocol checks passed.");

int port = LocalPort();
using var host = Session.Host("127.0.0.1", port);
int updates = 0;
var requests = new List<Request>();
Board Publish(Request request)
{
    updates++;
    if (request.Order != Order.Idle)
    {
        requests.Add(request);
        board.Status = request.Order.ToString();
    }
    return board;
}

// A truncated or incorrect ticket cannot consume the invitation or request a snapshot.
using (var bad = new TcpClient("127.0.0.1", port))
{
    bad.GetStream().Write([16, 0, 1]);
    host.Tick(0, Publish);
    host.Tick(5, Publish);
    Check(!host.Connected && updates == 0, "Partial handshake timeout");
}
using (var bad = new TcpClient("127.0.0.1", port))
{
    byte[] key = Convert.FromBase64String(host.Invite.Split(' ')[3]);
    key[0] ^= 1;
    bad.GetStream().Write([16, 0, ..key]);
    host.Tick(6, Publish);
    host.Tick(7, Publish);
    Check(!host.Connected && updates == 0, "Wrong ticket rejected");
}

float now = 8;
using var guest = Session.Join(host.Invite, now);
void PumpUntil(Func<bool> done)
{
    var clock = Stopwatch.StartNew();
    while (!done())
    {
        Check(clock.Elapsed.TotalSeconds < 4, "Session stalled");
        host.Tick(now, Publish);
        guest.Tick(now, null);
        now += 0.01f;
        Thread.Sleep(1);
    }
}
PumpUntil(() => guest.Connected);
Check(host.Connected && guest.Latest.Activity == board.Activity, "Initial snapshot");
guest.Send(Order.Navigate, guest.Latest.Rooms[0].Id);
PumpUntil(() => guest.Latest.Status == "Navigate");
Check(requests.Single().RoomId == -42, "Room target");
board.Paused = true;
PumpUntil(() => guest.Latest.Paused);
guest.Send(Order.Stop, 0);
board.Paused = false;
PumpUntil(() => !guest.Latest.Paused);
Check(requests.Count == 1, "No delayed order after unpausing");
guest.Send(Order.Stop, 0);
PumpUntil(() => guest.Latest.Status == "Stop");
Check(requests.Count == 2, "No duplicate orders");
Reject<IOException>(() => guest.Tick(now + 11, null));
guest.Dispose();
Reject<IOException>(() => { for (int i = 0; i < 5; i++) host.Tick(now += 0.3f, Publish); });
host.Dispose();
using var next = Session.Host("127.0.0.1", port);
Check(host.Invite != next.Invite, "A new session needs a new ticket");
Console.WriteLine("Loopback checks passed.");
