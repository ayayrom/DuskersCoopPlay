using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

// A private loopback link between two real TCP endpoints. Split the byte
// stream into UDP datagrams, discard some at the receiver and retransmit
// from the saved bytes after a timeout. TCP consumers see in-order bytes.
// No machine-wide network settings or game code are changed.
sealed class ImpairedLink : IDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource quit = new();
    readonly Task accept;
    long attempts, lost, retries;
    int connections;
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public ImpairedLink(int host)
    {
        listener.Start();
        accept = Accept(host, quit.Token);
    }

    async Task Accept(int host, CancellationToken token)
    {
        var sessions = new List<Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token);
                sessions.Add(Relay(host, client, ++connections, token));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { await Task.WhenAll(sessions); }
    }

    async Task Relay(int host, TcpClient guest, int sequence, CancellationToken token)
    {
        using (guest)
        using (var server = new TcpClient(AddressFamily.InterNetwork))
        using (var closed = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            guest.NoDelay = server.NoDelay = true;
            try
            {
                await server.ConnectAsync(IPAddress.Loopback, host, closed.Token);
                var up = Forward(guest.GetStream(), server.GetStream(), sequence * 2, closed.Token);
                var down = Forward(server.GetStream(), guest.GetStream(), sequence * 2 + 1, closed.Token);
                await Task.WhenAny(up, down);
                closed.Cancel();
                await Task.WhenAll(up, down);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or SocketException) { }
        }
    }

    async Task Forward(NetworkStream source, NetworkStream destination, int seed, CancellationToken token)
    {
        var rand = new Random(seed);
        var stream = Channel.CreateBounded<Task<byte[]>>(1024);
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var sender = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        sender.Connect((IPEndPoint)receiver.Client.LocalEndPoint!);
        receiver.Connect((IPEndPoint)sender.Client.LocalEndPoint!);
        var pending = new ConcurrentDictionary<int, TaskCompletionSource<byte[]>>();

        async Task Receive()
        {
            try
            {
                while (!closed.IsCancellationRequested)
                {
                    var packet = (await receiver.ReceiveAsync(closed.Token)).Buffer;
                    if (packet[4] != 0)
                    {
                        Interlocked.Increment(ref lost);
                        continue;
                    }
                    if (pending.TryGetValue(BitConverter.ToInt32(packet), out var ack))
                        ack.TrySetResult(packet[5..]);
                }
            }
            catch (OperationCanceledException) when (closed.IsCancellationRequested) { }
        }

        async Task<byte[]> Deliver(int id, byte[] segment, int latency, bool drop)
        {
            var ack = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[id] = ack;
            var datagram = new byte[segment.Length + 5];
            BitConverter.GetBytes(id).CopyTo(datagram, 0);
            datagram[4] = drop ? (byte)1 : (byte)0;
            segment.CopyTo(datagram, 5);
            Interlocked.Increment(ref attempts);
            try
            {
                await Task.Delay(latency, closed.Token);
                while (true)
                {
                    await sender.SendAsync(datagram, closed.Token);
                    try { return await ack.Task.WaitAsync(TimeSpan.FromMilliseconds(160), closed.Token); }
                    catch (TimeoutException)
                    {
                        Interlocked.Increment(ref retries);
                        datagram[4] = 0;
                    }
                }
            }
            finally { pending.TryRemove(id, out _); }
        }

        async Task Read()
        {
            try
            {
                var buffer = new byte[1200];
                int id = 0;
                while (true)
                {
                    int length = await source.ReadAsync(buffer, closed.Token);
                    if (length == 0) return;
                    var packet = Deliver(++id, buffer[..length], rand.Next(65, 136), rand.Next(100) < 5);
                    await stream.Writer.WriteAsync(packet, closed.Token);
                }
            }
            finally { stream.Writer.TryComplete(); }
        }

        var receive = Receive();
        var input = Read();
        try
        {
            await foreach (var segment in stream.Reader.ReadAllAsync(closed.Token))
                await destination.WriteAsync(await segment, closed.Token);
        }
        finally
        {
            closed.Cancel();
            await Task.WhenAll(input, receive);
        }
    }

    public void Check()
    {
        Console.WriteLine($"Link 65–135 ms each way, {lost}/{attempts} simulated segment losses, " +
            $"{retries} retransmissions after 160 ms, {connections} connections");
        if (lost < 10 || retries < 10 || connections < 2) throw new Exception("Insufficient link impairment");
    }

    public void Dispose()
    {
        quit.Cancel();
        listener.Stop();
        try { accept.GetAwaiter().GetResult(); }
        finally { quit.Dispose(); }
    }
}
