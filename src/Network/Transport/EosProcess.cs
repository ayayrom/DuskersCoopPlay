using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace CoopPlay
{
    // Unity is x86. Keep the x64 SDK and its callbacks out of the Mono process.
    // Only this worker blocks on the anonymous pipes. Tick runs on the game thread.
    internal sealed class EosProcess : IRelay, ILobbyMembers
    {
        const int Limit = 2048;
        readonly object gate = new object();
        readonly Queue<EosPipe> outbound = new Queue<EosPipe>(), inbound = new Queue<EosPipe>();
        readonly Process child;
        readonly Thread worker;
        volatile bool stopping;
        string failure;
        int owner, lastResponse, local;
        Dictionary<IntPtr, string> members = new Dictionary<IntPtr, string>();
        Dictionary<IntPtr, string> currentMembers;
        public IntPtr Local { get; private set; }
        public bool Present(string identity) => currentMembers.ContainsValue(identity);
        public string Member(IntPtr id) => currentMembers.TryGetValue(id, out var name) ? name : null;
        public IntPtr Owner { get; private set; }

        public EosProcess(string root, bool host, string code, Func<string, string> setting)
            : this(root, host, code, setting, false) { }

        EosProcess(string root, bool host, string code, Func<string, string> setting, bool check)
        {
            code = JoinCode.Require(code);
            var config = EosConfig.Load(root, setting);
            string directory = Path.Combine(root, EosConfig.DirectoryName);
            string path = Path.Combine(directory, "CoopPlay.EosHost.exe");
            if (!File.Exists(path)) throw new IOException("Install the CoopPlayEOS folder beside Duskers.exe.");
            string runtime = Path.Combine(Path.Combine(directory, "runtime"), "dotnet.exe");
            bool bundled = File.Exists(runtime);
            child = Process.Start(new ProcessStartInfo {
                FileName = bundled ? runtime : path, Arguments = bundled ? "CoopPlay.EosHost.dll" : "",
                WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardInput = true, RedirectStandardOutput = true
            });
            worker = new Thread(() => Run(host, code, config, check)) { IsBackground = true };
            worker.Start();
        }

        internal static EosProcess Preflight(string root, bool host, bool packaged) =>
            new EosProcess(root, host, new string('A', 20), _ => packaged
                ? throw new InvalidDataException("Missing packaged EOS game client.") : new string('a', 32), true);

        void Run(bool host, string code, string[] config, bool check)
        {
            try
            {
                // Unity Mono buffers the pipe itself. Flush that stream directly.
                var writer = new BinaryWriter(child.StandardInput.BaseStream);
                var reader = new BinaryReader(child.StandardOutput.BaseStream);
                writer.Write(EosPipe.Version);
                writer.Write(check);
                writer.Write(host);
                writer.Write(code);
                foreach (string value in config) writer.Write(value);

                var batch = new List<EosPipe>();
                while (!stopping)
                {
                    lock (gate)
                    {
                        while (batch.Count < EosPipe.Batch && outbound.Count > 0) batch.Add(outbound.Dequeue());
                    }
                    writer.Write(batch.Count);
                    foreach (var frame in batch) frame.Write(writer);
                    writer.Flush();
                    int accepted = reader.ReadInt32();
                    if (accepted == -1) throw new IOException(reader.ReadString());
                    int current = reader.ReadInt32();
                    Dictionary<IntPtr, string> update = null;
                    int self = 0;
                    if (reader.ReadBoolean())
                    {
                        self = reader.ReadInt32();
                        int total = reader.ReadInt32();
                        if (total < 1 || total > 4) throw new IOException("Invalid EOS roster.");
                        update = new Dictionary<IntPtr, string>();
                        for (int i = 0; i < total; i++)
                            update.Add(new IntPtr(reader.ReadInt32()), reader.ReadString());
                        if (!update.ContainsKey(new IntPtr(current)) || !update.ContainsKey(new IntPtr(self)))
                            throw new IOException("Missing EOS owner or user.");
                    }
                    int count = reader.ReadInt32();
                    if (accepted < 0 || accepted > batch.Count || current < 0 || count < 0 || count > EosPipe.Batch)
                        throw new IOException("Invalid EOS helper response.");
                    batch.RemoveRange(0, accepted);
                    lock (gate)
                    {
                        if (update != null)
                        {
                            local = self;
                            members = update;
                        }
                        owner = current;
                        lastResponse = Environment.TickCount;
                    }
                    for (int i = 0; i < count; i++)
                    {
                        var frame = EosPipe.Read(reader);
                        lock (gate)
                        {
                            if (inbound.Count >= RelayTransport.MaxQueuedFragments) throw new IOException("EOS receive queue overflow.");
                            inbound.Enqueue(frame);
                        }
                    }
                    lock (gate)
                        if (!stopping && (outbound.Count == 0 || batch.Count != 0)) Monitor.Wait(gate, 5);
                }
                writer.Write(-1);
                writer.Close();
                child.WaitForExit(2000);
            }
            catch (Exception e)
            {
                lock (gate) failure = e is EndOfStreamException
                    ? "EOS helper stopped. Check the x64 .NET 10 runtime and SDK files." : e.Message;
            }
        }

        public bool Tick()
        {
            lock (gate)
            {
                if (failure != null) throw new IOException("EOS: " + failure);
                if (owner != 0 && unchecked(Environment.TickCount - lastResponse) > 15000)
                    throw new IOException("EOS helper stopped responding.");
                Local = new IntPtr(local);
                currentMembers = members;
                Owner = new IntPtr(owner);
                return owner != 0;
            }
        }

        public bool Send(IntPtr peer, byte[] packet, int length)
        {
            lock (gate)
            {
                if (outbound.Count >= Limit) return false;
                var copy = new byte[length];
                Buffer.BlockCopy(packet, 0, copy, 0, length);
                outbound.Enqueue(new EosPipe(peer.ToInt32(), copy));
                Monitor.Pulse(gate);
                return true;
            }
        }

        public int Receive(out IntPtr peer, byte[] packet)
        {
            lock (gate)
            {
                peer = IntPtr.Zero;
                if (inbound.Count == 0 || Owner.ToInt32() != owner || currentMembers != members) return 0;
                var frame = inbound.Dequeue();
                peer = new IntPtr(frame.Peer);
                if (frame.Data.Length == 0) return -1;
                frame.Data.CopyTo(packet, 0);
                return frame.Data.Length;
            }
        }

        public void Close(IntPtr peer)
        {
            lock (gate)
            {
                if (outbound.Count >= Limit + 4) failure = "EOS send queue overflow.";
                else outbound.Enqueue(new EosPipe(peer.ToInt32(), new byte[0]));
                Monitor.Pulse(gate);
            }
        }

        public void Dispose()
        {
            if (stopping) return;
            stopping = true;
            lock (gate) Monitor.Pulse(gate);
            worker.Join(2500);
            try { if (!child.HasExited) child.Kill(); }
            catch (InvalidOperationException) { }
            if (worker.Join(250))
            {
                // A failed helper can close its pipe before Mono flushes it.
                try { child.StandardInput.BaseStream.Close(); } catch (IOException) { }
                try { child.StandardOutput.BaseStream.Close(); } catch (IOException) { }
            }
            child.Dispose();
        }
    }
}
