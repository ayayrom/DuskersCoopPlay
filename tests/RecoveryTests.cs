using CoopPlay;

internal static class RecoveryTests
{
    sealed class Hub
    {
        internal int Owner = 1;
        internal readonly Dictionary<int, Node> Users = new();
    }

    sealed class Node(Hub hub, int id) : IRelay, ILobbyMembers
    {
        readonly Queue<(int, byte[])> queued = new();
        public IntPtr Local => new(id);
        public IntPtr Owner => new(hub.Owner);
        public string Member(IntPtr peer) => hub.Users.ContainsKey((int)peer) ? peer.ToString() : null;
        public bool Present(string identity) => hub.Users.ContainsKey(int.Parse(identity));
        public bool Tick() => true;
        public bool Send(IntPtr peer, byte[] packet, int length)
        {
            if (hub.Users.TryGetValue((int)peer, out var user)) user.queued.Enqueue((id, packet[..length]));
            return true;
        }
        public int Receive(out IntPtr peer, byte[] packet)
        {
            peer = IntPtr.Zero;
            if (!queued.TryDequeue(out var pair)) return 0;
            peer = new(pair.Item1);
            pair.Item2.CopyTo(packet, 0);
            return pair.Item2.Length == 0 ? -1 : pair.Item2.Length;
        }
        public void Close(IntPtr peer) { }
        public void Dispose()
        {
            hub.Users.Remove(id);
            foreach (var node in hub.Users.Values) node.queued.Enqueue((id, []));
        }
    }

    public static void Run()
    {
        Run(false);
        Run(true);
        Run(false, missedReset: true);
    }

    static void Run(bool delayedSuccessor, bool missedReset = false)
    {
        var hub = new Hub();
        float time = 0;
        var games = new List<Session>();
        Session Connect(int member, string password = "key")
        {
            var node = hub.Users[member] = new Node(hub, member);
            bool host = hub.Owner == member;
            var game = new Session(host, new RelayTransport(host, node, time), "Operator" + member, password, time);
            game.ReceivedSnapshot += r => { if (r.ReadByte() is not (55 or 56)) throw new Exception("Snapshot mismatch"); };
            game.OwnershipChanged += () =>
            {
                if (game.RestoreFrame.Single() != 42) throw new Exception("Missing checkpoint");
                if (game.Hosting) game.Restored();
            };
            games.Add(game);
            return game;
        }
        void Exit(Session game) { games.Remove(game); game.Dispose(); }
        void Until(Func<bool> done)
        {
            for (int i = 0; i < 400 && !done(); i++)
            {
                time += .02f;
                foreach (var game in games)
                {
                    game.Tick(time, () => default, w => w.Write(1), r => r.ReadInt32());
                    if (game.Started) game.Ready();
                }
            }
            if (!done()) throw new Exception("Recovery timed out at " + time);
        }
        void Reject(int member, string reason, string password = "key")
        {
            var game = Connect(member, password);
            try { Until(() => false); }
            catch (IOException error) when (error.Message.Contains(reason)) { Exit(game); }
        }
        var host = Connect(1);
        Until(() => host.Connected);
        for (int i = 0; i < 70; i++)
        {
            host.Tick(time += 1, () => default, null, null);
            if (!host.Say("Message " + i)) throw new Exception("Valid chat refused");
        }
        var a = Connect(2);
        var b = Connect(3);
        Until(() => games.All(g => g.Count == 3));
        if (!games.All(g => g.Chat.Length == 64 && g.Chat[0] == "Operator1 > Message 6" &&
            g.Chat[63] == "Operator1 > Message 69")) throw new Exception("Unbounded or missing chat history");
        host.Start(77);
        host.Difficulty = 0x3261;
        host.Begin(Stage.Map, 4);
        host.SetSnapshot([55]);
        host.SetCheckpoint([42]);
        host.StableMap = true;
        Until(() => games.All(g => g.AllReady));
        if (games.Any(g => g.Difficulty != host.Difficulty))
            throw new Exception("Missing initial difficulty settings");
        if (!missedReset && !delayedSuccessor)
        {
            void Drain()
            {
                float end = time + .25f;
                Until(() => time >= end);
            }
            var campaign = host.RestoreCampaign;
            var frame = host.RestoreFrame;
            int version = a.Checkpoint;
            void ExpectRefresh(byte[] bytes, byte[] world, string reason, bool periodic = true)
            {
                host.PublishCampaign(bytes, world, periodic);
                Drain();
                version++;
                if (a.Checkpoint != version || games.Contains(b) && b.Checkpoint != version)
                    throw new Exception("Missing checkpoint for " + reason);
            }
            for (int i = 0; i < 3; i++)
            {
                host.PublishCampaign(campaign, frame, true);
                Drain();
                if (a.Checkpoint != version || b.Checkpoint != version)
                    throw new Exception("Repeated an acknowledged idle checkpoint");
            }
            ExpectRefresh(campaign, frame, "periodic map refresh");
            host.Views[host.HostSlot] = CrewView.Travel;
            ExpectRefresh(campaign, frame, "travel transition");
            host.Views[host.HostSlot] = CrewView.System;
            host.RequestResync();
            ExpectRefresh(campaign, frame, "pending host refresh");
            if (a.FullUpdates != 1 || b.FullUpdates != 1) throw new Exception("Missing full host refresh");

            games.Remove(b);
            ExpectRefresh(campaign, [43], "map-only change");
            if (a.RestoreFrame.Single() != 43 || b.Checkpoint == version)
                throw new Exception("Lost a map-only change");
            ExpectRefresh(campaign, host.RestoreFrame, "unconfirmed checkpoint");
            games.Add(b);
            Drain();
            ExpectRefresh([56], host.RestoreFrame, "campaign-only change");
            if (b.RestoreCampaign.Single() != 56) throw new Exception("Lost a campaign-only change");
            ExpectRefresh(host.RestoreCampaign, host.RestoreFrame, "forced refresh", false);
            a.RequestResync();
            Drain();
            if (a.FullUpdates != 2 || a.RestoreFrame.Single() != 43 || a.Checkpoint != version)
                throw new Exception("Missing manual refresh on an unchanged map");
            host.PublishCampaign(campaign, frame, false);
            Drain();
            Console.WriteLine("Verified idle refreshes, lagging peers, map changes and manual recovery.");
        }
        if (missedReset)
        {
            // A received the new campaign, but B's link stalled before the
            // reset. After a transfer both must use A's restored universe.
            games.Remove(b);
            host.Begin(Stage.Loading, 0);
            host.Difficulty = 0x81242;
            host.Begin(Stage.Map, 5, reset: RunReset.Universe, seed: 88);
            host.SetSnapshot([56]);
            host.SetCheckpoint([42]);
            Until(() => a.Seed == 88 && a.RestoreCampaign.Single() == 56);
            if (b.Seed != 77 || b.Difficulty != 0x3261) throw new Exception("Missing the stalled guest");
            Exit(host);
            hub.Owner = 2;
            games.Add(b);
            Until(() => games.All(g => g.Generation == 2 && g.AllReady));
            if (games.Any(g => g.Seed != 88 || g.Ship != 5 || g.RestoreCampaign.Single() != 56 ||
                    g.Difficulty != 0x81242))
                throw new Exception("A stale guest kept the previous universe");
            foreach (var game in games) game.Dispose();
            Console.WriteLine("A stalled guest followed the successor's reset campaign.");
            return;
        }
        if (delayedSuccessor)
        {
            int edits = 0;
            host.ExecuteFleet = (slot, _) =>
            {
                edits++;
                host.FleetChanged(slot);
                host.SetSnapshot([56]);
                host.SetCheckpoint([42]);
                return true;
            };
            games.Remove(a); // Stop pumping the next owner's link.
            if (!b.RequestFleet(new FleetEdit(FleetAction.Rename, 1, 0, "Scout"))) throw new Exception("Edit blocked");
            Until(() => b.RestoreCampaign.Single() == 56);
            float resume = time + 1;
            Until(() => time >= resume);
            if (!b.Editing || a.RestoreCampaign.Single() != 55 || edits != 1)
                throw new Exception("Edit repeated or confirmed before successor caught up");
            games.Add(a);
            Until(() => !b.Editing);
            if (b.FleetNotice != null || a.RestoreCampaign.Single() != 56 || edits != 1)
                throw new Exception("Missing confirmed edit on successor");
            games.Remove(a);
            if (!host.Say("last old line")) throw new Exception("Chat blocked");
            Until(() => b.Chat.Last().EndsWith("last old line"));
            var notifications = new List<string>();
            b.ChatReceived += notifications.Add;
            Exit(host);
            hub.Owner = 2;
            games.Insert(0, a);
            Until(() => a.Hosting);
            if (!a.Say("first new line")) throw new Exception("New owner chat blocked");
            Until(() => games.All(g => g.AllReady && g.Generation == 2));
            if (games.Any(g => g.RestoreCampaign.Single() != 56)) throw new Exception("Confirmed edit rolled back");
            if (!a.Chat.SequenceEqual(b.Chat) || notifications.Single() != "Operator2 > first new line")
                throw new Exception("New chat was lost or old chat replayed");
            foreach (var game in games) game.Dispose();
            Console.WriteLine("Delayed successor preserved confirmed fleet edit and rebased chat history.");
            return;
        }
        var c = Connect(4);
        Until(() => games.All(g => g.Count == 4 && g.AllReady));
        int slot = c.Slot;
        host.Begin(Stage.Boarding, 4);
        host.SetSnapshot([55]);
        host.SetCheckpoint([42]);
        Until(() => games.All(g => g.AllReady));
        int boarding = a.Checkpoint;
        host.PublishCampaign(host.RestoreCampaign, host.RestoreFrame, true);
        Until(() => games.Skip(1).All(g => g.Checkpoint == boarding + 1));
        host.Begin(Stage.Mission, 4);
        Until(() => games.All(g => g.AllReady));
        Exit(c);
        Until(() => host.Count == 3);
        Reject(5, "return to the campaign map");
        Reject(4, "Incorrect password", "wrong");
        host.SetOpen(false);
        c = Connect(4);
        Until(() => games.All(g => g.AllReady && g.Count == 4));
        if (c.Slot != slot || c.Stage != Stage.Mission) throw new Exception("Lost restart reservation");
        if (!host.Remove(slot)) throw new Exception("Failed removal");
        Exit(c);
        Reject(4, "Removed");
        Until(() => games.All(g => g.Count == 3 && !g.Open));
        Exit(host);
        hub.Owner = 2;
        Until(() => a.Hosting && games.All(g => g.AllReady && g.Generation == 2 && g.HostSlot == a.Slot));
        if (!a.RestartMission || a.Stage != Stage.Boarding || b.Hosting) throw new Exception("Wrong fallback");
        Reject(4, "Removed");
        if (a.Reservation(0) != "Operator1" || b.Reservation(0) != null)
            throw new Exception("Reservation permissions");
        host = Connect(1);
        Until(() => games.All(g => g.Count == 3 && g.AllReady));
        if (host.Slot != 0 || host.Hosting) throw new Exception("Returning former host");
        Exit(a);
        hub.Owner = 3;
        Until(() => b.Hosting && games.All(g => g.Generation == 3 && g.AllReady && g.HostSlot == b.Slot));
        if (!b.Remove(a.Slot) || b.Reservation(a.Slot) != null)
            throw new Exception("Offline reservation retained");
        Exit(b);
        hub.Owner = 1;
        host.RestoreFrame[0] ^= 1;
        try
        {
            host.Tick(time += .02f, () => default, null, null);
            throw new Exception("Promoted from a corrupt checkpoint");
        }
        catch (InvalidDataException e) when (e.Message.Contains("Damaged campaign")) { }
        if (host.Hosting) throw new Exception("Corrupt state accepted");
        foreach (var game in games) game.Dispose();
        Console.WriteLine("Map admission, restart, exclusion, host loss, former host rejoin, second transfer and corrupt checkpoint rejection passed.");
    }
}
