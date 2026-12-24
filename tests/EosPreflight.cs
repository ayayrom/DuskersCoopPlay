using System;
using System.IO;
using CoopPlay;

internal static class EosPreflight
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    internal static void Run(string root)
    {
        using (var relay = EosProcess.Preflight(root))
        {
            // Cross the pipe buffer and batch boundaries. Reuse the same array
            // as RelayTransport does and verify that no frame gets overwritten.
            byte[] bytes = new byte[EosPipe.PacketSize];
            var peer = new IntPtr(3);
            int count = EosPipe.Batch * 2 + 1;
            for (int i = 0; i < count; i++)
            {
                BitConverter.GetBytes(i).CopyTo(bytes, 0);
                bytes[bytes.Length - 1] = (byte)i;
                Check(relay.Send(peer, bytes, bytes.Length), "EOS queue full");
            }
            relay.Close(peer);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i <= count;)
            {
                Check(!relay.Tick(), "Offline EOS preflight entered a lobby");
                Check(timer.ElapsedMilliseconds < 35000, "EOS preflight timed out at packet " + i);
                int size = relay.Receive(out var sender, bytes);
                if (size == 0) { System.Threading.Thread.Sleep(5); continue; }
                Check(sender == peer, "EOS peer mismatch");
                if (i == count) Check(size == -1, "EOS close missing");
                else Check(size == bytes.Length && BitConverter.ToInt32(bytes, 0) == i &&
                    bytes[bytes.Length - 1] == (byte)i, "EOS packet mismatch");
                i++;
            }
        }
    }
}
