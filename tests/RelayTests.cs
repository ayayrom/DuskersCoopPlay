using CoopPlay;

internal static class RelayTests
{
    sealed class Endpoint(int id) : IRelay
    {
        public readonly Queue<byte[]> Messages = new();
        public readonly IntPtr Id = new(id);
        public Endpoint Other;
        public int Fragments;
        public bool Fail, Block;
        public IntPtr Owner => new(1);
        public bool Tick() => Fail ? throw new IOException("No relay") : true;
        public bool Send(IntPtr peer, byte[] packet, int length)
        {
            Check(peer == Other.Id && length <= 1100);
            if (Block) return false;
            Other.Messages.Enqueue(packet[..length]);
            Fragments++;
            return true;
        }

        public int Receive(out IntPtr peer, byte[] packet)
        {
            peer = Other.Id;
            if (!Messages.TryDequeue(out var bytes)) return 0;
            bytes.CopyTo(packet, 0);
            return bytes.Length == 0 ? -1 : bytes.Length;
        }
        public void Close(IntPtr peer) { }
        public void Dispose() { }
    }

    static void Check(bool condition)
    {
        if (!condition) throw new Exception("Relay assertion failed.");
    }

    static void GameClient()
    {
        var expected = EosConfig.Keys.Select((_, i) => "sample-" + i.ToString("D25")).ToArray();
        var entries = EosConfig.Keys.Select((key, i) => $"{key} = {expected[i]}").Reverse().ToArray();
        string ini = "[EOS]\r\n" + string.Join("\r\n", entries);
        string anotherSection = "[Local]\nProductId = ignored\n";
        Check(EosConfig.Parse(anotherSection + ini).SequenceEqual(expected));
        foreach (var invalid in new[] { "", ini.Replace(expected[2], ""), ini + "\n" + entries[0],
            ini + "\n[EOS]", ini.Replace("[EOS]", "[Local]"), ini.Replace(expected[3], "bad value"),
            ini + "\nOtherSecret = unrelated" })
        {
            try { EosConfig.Parse(invalid); throw new Exception("Invalid game client accepted."); }
            catch (InvalidDataException e) { Check(!e.Message.Contains("sample-") && !e.Message.Contains("unrelated")); }
        }

        var root = Directory.CreateTempSubdirectory("CoopPlay-client-");
        try
        {
            root.CreateSubdirectory(EosConfig.DirectoryName);
            string path = EosConfig.BundledPath(root.FullName);
            Check(EosConfig.Load(root.FullName, key => "old-" + key)[0] == "old-ProductId");
            File.WriteAllText(path, ini);
            Check(EosConfig.Load(root.FullName, _ => throw new Exception("Consulted the player profile.")).SequenceEqual(expected));
            Check(EosConfig.Load(root.FullName, _ => "stale").SequenceEqual(expected));
            Check(!Directory.Exists(Path.Combine(root.FullName, "BepInEx")));
            File.WriteAllText(path, ini.Replace(expected[4], ""));
            try { EosConfig.Load(root.FullName, _ => "stale"); throw new Exception("Mixed two game clients."); }
            catch (IOException e) { Check(e.Message.Contains("CoopPlayEOS") && !e.Message.Contains("ClientSecret")); }
        }
        finally { root.Delete(true); }
    }

    // Force multiple reads of the same pipe frame, including its header.
    sealed class ShortReads(byte[] bytes) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            base.Read(buffer, offset, Math.Min(2, count));
    }

    static void PipeFrames()
    {
        var buffer = Enumerable.Repeat((byte)77, EosPipe.PacketSize).ToArray();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        new EosPipe(2, buffer, 7).Write(writer);
        new EosPipe(3, buffer, 0).Write(writer);
        Check(stream.Length == 2 * 8 + 7);
        Array.Clear(buffer);
        using var reader = new BinaryReader(new ShortReads(stream.ToArray()));
        var frame = EosPipe.Read(reader, buffer);
        Check(frame.Peer == 2 && frame.Data.Array == buffer && frame.Data.Count == 7 &&
            frame.Data.All(value => value == 77) && buffer[7] == 0);
        var close = EosPipe.Read(reader, buffer);
        Check(close.Peer == 3 && close.Data.Count == 0 && reader.BaseStream.Position == stream.Length);

        foreach (int length in new[] { -1, EosPipe.PacketSize + 1, 8 })
        {
            stream.SetLength(0);
            writer.Write(1);
            writer.Write(length);
            writer.Write(buffer, 0, 7);
            stream.Position = 0;
            using var malformed = new BinaryReader(stream, System.Text.Encoding.UTF8, true);
            try { EosPipe.Read(malformed, buffer); throw new Exception("Invalid EOS payload accepted"); }
            catch (IOException) { }
        }
    }

    public static void Run()
    {
        PipeFrames();
        GameClient();
        string code = JoinCode.Generate();
        Check(JoinCode.Parse(" " + code.ToLowerInvariant() + " ") == code);
        Check(JoinCode.Parse("127.0.0.1") == null);
        Check(JoinCode.Parse(code[..19] + "Z") == null);
        Check(JoinCode.Parse(code + "0") == null);
        try { new EosNative(true, code, _ => ""); throw new Exception("Missing EOS configuration accepted."); }
        catch (IOException) { }

        try { new EosProcess(Path.GetRandomFileName(), true, code, _ => ""); throw new Exception("Missing EOS configuration accepted."); }
        catch (IOException e) { Check(e.Message.Contains("CoopPlayEOS")); }
        try { new EosProcess(Path.GetRandomFileName(), true, code, _ => "configured"); throw new Exception("Missing helper accepted."); }
        catch (IOException e) { Check(e.Message.Contains("CoopPlayEOS")); }

        var a = new Endpoint(1);
        var b = new Endpoint(2);
        a.Other = b;
        b.Other = a;
        using var host = new Session(true, new RelayTransport(true, a, 0), "Host", "pw", 0);
        using var guest = new Session(false, new RelayTransport(false, b, 0), "Guest", "pw", 0);
        var snapshot = new byte[Protocol.MaxWorld / 2];
        new Random(8).NextBytes(snapshot);
        int snapshots = 0, edits = 0;
        guest.ReceivedSnapshot += r => {
            Check(snapshot.SequenceEqual(r.ReadBytes(snapshot.Length)));
            snapshots++;
        };
        host.ExecuteFleet = (slot, batch) => {
            Check(slot == 1 && (batch.Single().Target == 2 || batch.Single().Action == FleetAction.Craft));
            host.FleetChanged(slot);
            edits++;
            return true;
        };
        float now = 0;
        void Tick()
        {
            now += .02f;
            host.Tick(now, () => default, w => w.Write(73), null);
            guest.Tick(now, () => default, null, r => Check(r.ReadInt32() == 73));
        }
        void Pump(Func<bool> done)
        {
            for (int i = 0; i < 500 && !done(); i++) Tick();
            Check(done());
        }

        Pump(() => guest.Joined);
        Check(!guest.FollowHost);
        host.Start(10);
        host.Begin(Stage.Map, 4);
        host.SetSnapshot(snapshot);
        host.Ready();
        Pump(() => snapshots == 1);
        Check(a.Fragments > 470);
        guest.Ready();
        guest.Views[1] = CrewView.Ship;
        Pump(() => guest.AllReady && host.Views[1] == CrewView.Ship);
        a.Block = true;
        Check(guest.RequestFleet(new FleetEdit(FleetAction.Assign, 2, 3)));
        Check(!guest.RequestFleet(new FleetEdit(FleetAction.Assign, 2, 4)));
        for (int i = 0; i < 20; i++) Tick();
        Check(edits == 1 && guest.Editing);
        a.Block = false;
        Pump(() => !guest.Editing);
        Check(guest.FleetRevision == 1 && guest.FleetEditor == 1);
        Check(guest.RequestFleet(new FleetEdit(FleetAction.Assign, 2, 4)));
        host.FleetChanged(0);
        Pump(() => !guest.Editing);
        Check(edits == 1 && guest.FleetNotice != null);
        Check(guest.RequestFleet(new FleetEdit(FleetAction.Assign, 2, 4)));
        host.Begin(Stage.Boarding, 4);
        host.Ready();
        Pump(() => guest.Stage == Stage.Boarding && !guest.Editing);
        guest.Ready();
        Pump(() => guest.AllReady);
        Check(guest.RequestFleet(new FleetEdit(FleetAction.Craft, 0, 0, "CraftGeneratorMod")));
        Pump(() => !guest.Editing);
        Check(edits == 2);
        a.Messages.Enqueue([]);
        b.Messages.Enqueue([]);
        Pump(() => guest.Reconnects == 1 && snapshots == 2);
        Check(guest.Stage == Stage.Boarding && !guest.AllReady);
        guest.Ready();
        Pump(() => guest.AllReady);
        host.SealFleet();
        Pump(() => guest.Finalizing);
        Check(host.WaitReason().Contains(host.Players[guest.Slot]) && guest.WaitReason() == host.WaitReason());
        Check(!host.CanLaunch && !guest.RequestFleet(new FleetEdit(FleetAction.Assign, 2, 3)));
        guest.ConfirmFleet(guest.FleetRevision - 1);
        Tick();
        Check(!host.CanLaunch);
        guest.ConfirmFleet(guest.FleetRevision);
        Pump(() => host.CanLaunch);
        // A late full update must fit even when all independent sections are full.
        var world = new byte[Protocol.MaxWorld];
        new Random(37).NextBytes(world);
        host.SetSnapshot(snapshot);
        host.SetCheckpoint(new byte[Protocol.MaxWorld / 8]);
        host.Begin(Stage.Mission, 4);
        host.MissionData = new byte[Protocol.MaxMissionData];
        for (int i = 0; i < 500 && guest.Stage != Stage.Mission; i++)
        {
            now += .02f;
            host.Tick(now, () => default, w => w.Write(world), null);
            guest.Tick(now, () => default, null, r => {
                if (guest.Stage == Stage.Mission) Check(world.SequenceEqual(r.ReadBytes(world.Length)));
                else Check(r.ReadInt32() == 73);
            });
        }
        Check(guest.Stage == Stage.Mission && guest.RestoreCampaign.SequenceEqual(snapshot) &&
            guest.RestoreFrame.Length == Protocol.MaxWorld / 8 && guest.MissionData.SequenceEqual(host.MissionData));
        b.Fail = true;
        try { Tick(); throw new Exception("Relay failure ignored."); }
        catch (IOException ex) when (ex.Message == "No relay") { }
        Console.WriteLine("Relay fragmentation, back pressure, reconnect, fail-closed errors, lobby codes and fleet conflicts passed.");
    }
}
