using CoopPlay;

// Measure the caller separately from the worker, SDK and helper process.
static class EosPipeBenchmark
{
    public static void Run(string root)
    {
        using var relay = EosProcess.Preflight(root, true, false, JoinCode.Generate());
        var peer = new IntPtr(3);
        byte[] sent = new byte[EosPipe.PacketSize], received = new byte[EosPipe.PacketSize];
        int[] sizes = [82, 125, 417, EosPipe.PacketSize, 8, 433, 100, 554];
        const int batch = 32;
        int sequence = 0;
        void Echo()
        {
            for (int i = 0; i < batch; i++)
            {
                int size = sizes[i % sizes.Length];
                BitConverter.TryWriteBytes(sent, sequence + i);
                sent[size - 1] = (byte)((sequence + i) * 31);
                if (!relay.Send(peer, sent, size)) throw new Exception("EOS send queue full");
            }
            long start = Environment.TickCount64;
            for (int i = 0; i < batch;)
            {
                if (Environment.TickCount64 - start > 10000) throw new TimeoutException("EOS pipe echo");
                relay.Tick();
                int size = relay.Receive(out var sender, received);
                if (size == 0) { Thread.Yield(); continue; }
                if (sender != peer || size != sizes[i % sizes.Length] ||
                    BitConverter.ToInt32(received) != sequence || received[size - 1] != (byte)(sequence * 31))
                    throw new Exception("Wrong EOS echo at " + sequence);
                sequence++;
                i++;
            }
        }

        for (int i = 0; i < 20; i++) Echo();
        for (int run = 0; run < 2; run++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 256; i++) Echo();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Console.WriteLine($"{batch * 256} offline EOS packets, {bytes} caller bytes allocated");
        }
    }
}
