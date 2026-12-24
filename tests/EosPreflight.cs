using System;
using System.IO;
using CoopPlay;

internal static class EosPreflight
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    internal static void Run(string root, bool packaged = false)
    {
        // Only the isolated Unity fixture may use a placeholder game client.
        string code = JoinCode.Generate();
        CheckEndpoint(root, true, packaged, code);
        if (packaged) CheckEndpoint(root, false, true, code);
    }

    static void CheckDuplicate(string root, bool packaged, string code)
    {
        using (var guest = EosProcess.Preflight(root, false, packaged, code.ToLowerInvariant()))
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 10000)
            {
                try { guest.Tick(); }
                catch (IOException error)
                {
                    Check(error.Message.Contains("already in this lobby") && error.Message.Contains("LAN / Direct"),
                        "Unexpected duplicate lobby error: " + error.Message);
                    return;
                }
                System.Threading.Thread.Sleep(5);
            }
            throw new InvalidDataException("A second helper could use the same lobby and Windows account.");
        }
    }

    static void CheckEndpoint(string root, bool host, bool packaged, string code)
    {
        using (var relay = EosProcess.Preflight(root, host, packaged, code))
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
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i <= count;)
            {
                Check(!relay.Tick(), "Offline EOS preflight entered a lobby");
                Check(timer.ElapsedMilliseconds < 35000, "EOS preflight timed out at packet " + i);
                int size = relay.Receive(out var sender, bytes);
                if (size == 0) { System.Threading.Thread.Sleep(5); continue; }
                if (i == 0)
                {
                    // Require a fresh reply from the host after the duplicate join.
                    if (host) CheckDuplicate(root, packaged, code);
                    relay.Close(peer);
                }
                Check(sender == peer, "EOS peer mismatch");
                if (i == count) Check(size == -1, "EOS close missing");
                else Check(size == bytes.Length && BitConverter.ToInt32(bytes, 0) == i &&
                    bytes[bytes.Length - 1] == (byte)i, "EOS packet mismatch");
                i++;
            }
        }
    }
}
