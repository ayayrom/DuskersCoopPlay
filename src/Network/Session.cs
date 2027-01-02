using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;

namespace CoopPlay
{
    internal sealed partial class Session : IDisposable
    {
        // The slot and event stream outlive a connection. Reconnecting never
        // restores a pilot assignment, and old input numbers cannot be replayed.
        sealed class PlayerState
        {
            public int Transaction, Confirmed, Checkpoint, RecoveryVersion, EditVersion;
            public bool Accepted;
            public string Name, Identity;
            public byte[] Key;
            public int Sequence, LastEvent, Discarded, Applied;
            public float LastProgress;
            public bool Stalled;
            public readonly Queue<Delivery> Pending = new Queue<Delivery>();
            public PilotInput Input;
            public float Received;
            public float Latency, NextChat;

            public void ResetProgress()
            {
                Applied = 0;
                LastProgress = -1;
                Stalled = false;
            }
        }

        struct Delivery
        {
            public int Id, Epoch;
            public WorldEvent Value;
        }

        struct PendingOrder
        {
            public int Slot;
            public PilotInput Input;
        }

        readonly string player, password;
        readonly ITransport transport;
        readonly List<Peer> peers = new List<Peer>();
        readonly PlayerState[] states = new PlayerState[PilotTable.Slots];
        readonly Queue<PendingOrder> orders = new Queue<PendingOrder>();
        readonly float[] sentAt = new float[256];
        readonly MemoryStream worldBuffer = new MemoryStream();
        readonly BinaryWriter worldWriter;
        readonly MemoryStream delta = new MemoryStream();
        readonly BinaryWriter deltaWriter;
        readonly Peer.PacketHandler handlePacket;
        readonly Action<Peer, BinaryWriter, byte[]> publishFrame;
        readonly Action<BinaryWriter> writeInput;
        byte[] roster, lastWorld;
        byte[] key, snapshot;
        float nextWrite, retryUntil, retryAt;
        int sequence, lastEvent, readyMask, snapshotVersion, currentSystem, currentGalaxy;
        bool ready, requested;
        long priorSent, priorReceived, closedSent, closedReceived;
        float sampledAt;
        int frames;
        public bool Hosting { get; private set; }
        public readonly string[] Players = new string[PilotTable.Slots];
        public PilotTable Pilots { get; private set; }
        PilotTable interruptedPilots;
        int resumeTick;
        public event Action<WorldEvent> Notification;
        public event Action<BinaryReader> ReceivedSnapshot;
        internal Func<bool> ReuseMap;
        // Immutable for the lifetime of this revision. Per-peer tracking keeps a
        // busy connection from missing an infrequent update between world frames.
        internal byte[] MissionData { get; set; }
        public int Slot { get; private set; }
        public int Seed { get; private set; }
        internal int ResetEpoch { get; private set; }
        internal int UniverseEpoch { get; private set; }
        internal RunReset LastReset { get; private set; }
        public bool Started => Seed != 0;
        public bool Locked { get; private set; }
        public bool Joined => Players[HostSlot] != null;
        public int Count
        {
            get
            {
                int count = 0;
                foreach (string name in Players) if (name != null) count++;
                return count;
            }
        }
        public int Epoch { get; private set; }
        public Stage Stage { get; private set; }
        public int Ship { get; private set; }
        public int TickNumber { get; private set; }
        public int Resyncs { get; private set; }
        public int Reconnects { get; private set; }
        public int RejectedInputs { get; private set; }
        public int FullUpdates { get; private set; }
        public int EventOverflows { get; private set; }
        public float ReceiveRate { get; private set; }
        public float SendRate { get; private set; }
        public float UpdatesPerSecond { get; private set; }
        public float Latency(int slot) => Hosting ? states[slot]?.Latency ?? 0 : RoundTrip;
        public float RoundTrip { get; private set; }
        public PilotInput LocalInput { get; private set; }
        public bool Reconnecting => retryUntil != 0;
        public int Available { get; set; }
        public bool AllReady => Started && Stage != Stage.Loading && !Reconnecting && ReadyCount == Count && expected == 0 && !Restoring;
        public int ReadyCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < Players.Length; i++)
                    if (Players[i] != null && (readyMask & 1 << i) != 0) count++;
                return count;
            }
        }

        public Session(bool host, string address, int port, string player, string password, float now)
            : this(host, new LanTransport(host, address, port), player, password, now) { }

        public Session(bool host, ITransport transport, string player, string password, float now)
        {
            worldWriter = new BinaryWriter(worldBuffer);
            deltaWriter = new BinaryWriter(delta);
            handlePacket = HandlePacket;
            publishFrame = Publish;
            writeInput = WriteInput;
            Hosting = host;
            sampledAt = now;
            this.transport = transport;
            this.password = password;
            Pilots = new PilotTable(Notify);
            try
            {
                this.player = Protocol.Name(player);
                if (!host) return;
                states[0] = new PlayerState { Name = this.player };
                Players[0] = this.player;
                Locked = password.Length > 0;
            }
            catch { Dispose(); throw; }
        }

        public bool Connected => transport.Ready && Joined;
        void Connect(float now) => peers.Add(new Peer(transport.Connect(), now, true));

        public OpeningMode Opening { get; private set; }
        public bool ScriptedOpening => Opening != OpeningMode.Procedural;
        // The start announcement can precede opening the host's save.
        internal int Difficulty { get; set; } = -1;

        internal static int NewSeed() => Math.Max(1, BitConverter.ToInt32(Guid.NewGuid().ToByteArray(), 0) & int.MaxValue);

        static bool ReplacesUniverse(RunReset reset) => reset == RunReset.Universe || reset == RunReset.NewRun;

        public void Start(int seed, OpeningMode opening = OpeningMode.Nursery)
        {
            if (!Hosting || !Connected || Started || seed <= 0) throw new InvalidOperationException("Only the host can start.");
            Seed = seed;
            Opening = opening;
            nextWrite = 0;
        }

        public void Begin(Stage stage, int ship, int system = 0, int galaxy = 0, bool newAttempt = false,
            RunReset reset = RunReset.None, int seed = 0)
        {
            if (!Hosting || !Started) throw new InvalidOperationException("Only the host can change scenes.");
            if (reset != RunReset.None)
            {
                if (stage != Stage.Map || seed <= 0 || reset > RunReset.NewRun || seed != Seed && !ReplacesUniverse(reset))
                    throw new InvalidOperationException("Invalid campaign reset.");
                Seed = seed;
                LastReset = reset;
                ResetEpoch = Epoch + 1;
                if (ReplacesUniverse(reset)) UniverseEpoch = ResetEpoch;
            }
            else if (!newAttempt && stage == Stage && ship == Ship && system == currentSystem && galaxy == currentGalaxy) return;
            currentGalaxy = galaxy;
            currentSystem = system;
            Stage = stage;
            Ship = ship;
            Epoch++;
            lastWorld = null;
            MissionData = null;
            foreach (var peer in peers) peer.MissionData = peer.World = null;
            Finalizing = Launching = false;
            readyMask = 0;
            ready = false;
            nextWrite = 0;
            Available = 0;
            resumeTick = 0;
            Pilots.Reset();
            LocalInput = new PilotInput();
            orders.Clear();
            ResetPause();
            foreach (var state in states)
                if (state != null)
                {
                    state.Input = new PilotInput();
                    state.ResetProgress();
                }
        }

        public void Ready()
        {
            if (ready || Stage == Stage.Loading || Reconnecting) return;
            ready = true;
            if (Hosting) readyMask |= 1 << Slot;
            nextWrite = 0;
        }

        public void SetSnapshot(byte[] bytes)
        {
            if (!Hosting || bytes.Length > Protocol.MaxWorld / 2) throw new InvalidOperationException("Invalid snapshot.");
            snapshot = bytes;
            snapshotVersion++;
            nextWrite = 0;
        }

        public void RequestResync()
        {
            if (requested) return;
            if (Hosting)
            {
                foreach (var p in peers) if (p.Name != null) ResetStream(p);
            }
            else requested = true;
            Resyncs++;
            nextWrite = 0;
        }

        void ResetStream(Peer p)
        {
            p.Snapshot = 0;
            p.MissionData = p.World = null;
            p.Full = true;
            if (Stage == Stage.Mission)
            {
                pauseRequested = true;
                if (p.Name != null) requestedMask |= 1 << p.Slot;
            }
        }

        public void Notify(int slot, WorldEvent value)
        {
            // Retain mission output for reservations while the socket is down.
            if (!Hosting || states[slot] == null || Players[slot] == null && !value.Native) return;
            if (slot == HostSlot) { Notification?.Invoke(value); return; }
            var state = states[slot];
            // Never silently drop events from a slow reader. Bound memory even
            // for a connection that sends input but never acknowledges a frame.
            // On exhaustion, rebase to an explicit complete authoritative state.
            if (state.Pending.Count >= 8192)
            {
                state.Discarded = state.LastEvent;
                state.Pending.Clear();
                EventOverflows++;
                foreach (var p in peers) if (p.Slot == slot) ResetStream(p);
            }
            state.Pending.Enqueue(new Delivery { Id = ++state.LastEvent, Epoch = Epoch, Value = value });
        }

        public void Broadcast(WorldEvent value)
        {
            for (int i = 0; i < Players.Length; i++) Notify(i, value);
        }

        void Accept(float now)
        {
            if (!Hosting || peers.Count >= 8) return;
            var link = transport.Accept();
            if (link == null) return;
            var peer = new Peer(link, now);
            peers.Add(peer);
            peer.Challenge = Protocol.Nonce();
            peer.Write(Packet.Challenge, w => { w.Write(Protocol.Version); w.Write(peer.Challenge); });
        }

        void Login(Peer p, BinaryReader r)
        {
            string name = Protocol.Name(r.Text());
            bool returning = r.ReadBoolean();
            int slot = returning ? r.ReadByte() : Array.IndexOf(states, null);
            byte[] proof = r.ReadBytes(32);
            var manifest = Compatibility.Read(r);
            string rejection = null;
            string identity = Relay?.Identity(p.Link);
            int reserved = identity == null ? -1 : Array.FindIndex(states, s => s != null && s.Identity == identity);
            if (Relay != null && identity == null) rejection = "Missing EOS membership.";
            else if (removed.Contains(identity)) rejection = "Removed from this session.";
            else if (returning)
            {
                if (!Started || slot < 0 || slot == HostSlot || slot >= states.Length || states[slot]?.Name != name ||
                    states[slot].Identity != identity ||
                    !Protocol.Matches(Protocol.Proof(states[slot].Key, p.Challenge, name), proof))
                    rejection = "Cannot resume this session.";
                else if (Players[slot] != null) rejection = "Still connected.";
            }
            else if (!Protocol.Matches(Protocol.Proof(password, p.Challenge, name), proof))
                rejection = "Incorrect password.";
            else if (reserved >= 0 && Relay?.Owner != null)
            {
                if (!Started || Players[reserved] != null) rejection = "Still connected.";
                else slot = reserved;
            }
            else if (!Open) rejection = "Lobby closed to new players.";
            else if (Started && !Admitting)
                rejection = Stage == Stage.Loading ? "Campaign already started." : "Wait for the crew to return to the campaign map.";
            else if (slot < 0) rejection = "Lobby full.";
            if (rejection == null) rejection = Manifest.Rejection(manifest);
            if (rejection != null)
            {
                p.Rejected = true;
                p.Write(Packet.Rejected, w => w.Display(rejection));
                return;
            }
            if (!returning)
            {
                if (reserved >= 0) Reconnects++;
                states[slot] = new PlayerState { Name = name, Key = Protocol.Nonce(), Identity = identity };
                if (Started) ResetStream(p);
            }
            else
            {
                Reconnects++;
                ResetStream(p);
            }
            expected &= ~(1 << slot);
            p.Slot = slot;
            Players[slot] = p.Name = name;
            p.Write(Packet.Welcome, w => { w.Write((byte)slot); w.Write(states[slot].Key); w.Write((byte)HostSlot); w.Write(Generation); });
            if (!returning)
            {
                if (Manifest.Game != manifest.Game)
                    RecordChat(++chatId, "[Warning] Duskers version mismatch with " + name + ". Host uses " + Protocol.Line(Manifest.Game));
                if (Manifest.Api != manifest.Api)
                    RecordChat(++chatId, "[Warning] DuskersAPI version mismatch with " + name + ". Host uses " + Protocol.Line(Manifest.Api));
                string versions = Manifest.DifferentVersions(manifest);
                if (versions != null) RecordChat(++chatId, "[Warning] " + name + " has different mod versions: " + versions);
                string guestMissing = Manifest.MissingFrom(manifest);
                string hostMissing = manifest.MissingFrom(Manifest);
                if (guestMissing != null) RecordChat(++chatId, "[Warning] " + name + " is missing " + guestMissing);
                if (hostMissing != null) RecordChat(++chatId, "[Warning] Host is missing " + hostMissing + " used by " + name);
            }
            nextWrite = 0;
        }

        void HandlePacket(Peer peer, Packet type, BinaryReader reader, Action<BinaryReader> receive)
        {
            if (Hosting) ReceiveGuest(peer, type, reader, clock);
            else ReceiveHost(peer, type, reader, receive);
        }

        void ReceiveGuest(Peer p, Packet type, BinaryReader r, float now)
        {
            if (type == Packet.Login && p.Name == null && !p.Busy) { Login(p, r); return; }
            if (type != Packet.Input || p.Name == null) throw new InvalidDataException("Expected player input.");
            var input = PilotInput.Read(r);
            if (r.ReadInt32() != Generation) throw new InvalidDataException("Retired authority.");
            int tick = r.ReadInt32(), applied = r.Range(0, tick), ack = r.ReadInt32();
            bool loaded = r.ReadBoolean(), resync = r.ReadBoolean();
            var state = states[p.Slot];
            if (ack < 0 || ack > state.LastEvent || tick < 0 || tick > TickNumber)
                throw new InvalidDataException("Invalid acknowledgement.");
            if (input.Sequence <= state.Sequence)
            {
                RejectedInputs++;
                // Discard the optional fleet request along with the stale input.
                r.BaseStream.Position = r.BaseStream.Length;
                return;
            }
            state.Sequence = input.Sequence;
            if (tick > 0 && TickNumber - tick < sentAt.Length)
                state.Latency = RoundTrip = Math.Max(0, now - sentAt[tick % sentAt.Length]);
            while (state.Pending.Count != 0 && state.Pending.Peek().Id <= ack) state.Pending.Dequeue();
            state.Checkpoint = r.Range(0, snapshotVersion);
            state.RecoveryVersion = r.Range(0, state.Checkpoint);
            if (resync) { ResetStream(p); Resyncs++; }
            float reflected = r.Real(0, float.MaxValue);
            if (!Started && reflected > 0 && reflected <= now) state.Latency = now - reflected;
            if (r.ReadBoolean()) AcceptChat(p, r.Text());
            ReceiveEdit(p.Slot, input.Epoch, r);
            if (!Started || input.Epoch != Epoch) return;
            if (applied > state.Applied)
            {
                state.Applied = applied;
                state.LastProgress = now;
                state.Stalled = false;
            }
            if (loaded && state.Checkpoint == snapshotVersion) readyMask |= 1 << p.Slot;
            // Input sent from the temporary boarding view must not release
            // a recovered seat before its owner sees the restored mission.
            if (applied >= resumeTick) Submit(p.Slot, input, now);
        }

        void ReceiveHost(Peer p, Packet type, BinaryReader r, Action<BinaryReader> receive)
        {
            if (type == Packet.Rejected)
            {
                string error = r.Display();
                if (Started && error != "Still connected.") throw new InvalidDataException(error);
                throw new IOException(error);
            }
            if (type == Packet.Challenge && p.Challenge == null && !p.Busy)
            {
                int version = r.ReadInt32();
                // Only the guest sees the challenge. Keep this notice outside the host's chat sequence.
                if (version != Protocol.Version)
                    ChatReceived?.Invoke("[Warning] CoopPlay protocol mismatch. Host uses " + version +
                        ", you use " + Protocol.Version + ". Play may be out of sync.");
                p.Challenge = r.ReadBytes(32);
                bool returning = Started && key != null;
                byte[] proof = returning ? Protocol.Proof(key, p.Challenge, player) :
                    Protocol.Proof(password, p.Challenge, player);
                p.Write(Packet.Login, w =>
                {
                    w.Text(player);
                    w.Write(returning);
                    if (returning) w.Write((byte)Slot);
                    w.Write(proof);
                    Manifest.Write(w);
                });
                return;
            }
            if (type == Packet.Welcome && p.Challenge != null && !p.Welcomed)
            {
                int slot = r.ReadByte();
                byte[] token = r.ReadBytes(32);
                int host = r.ReadByte(), generation = r.Range(1);
                if (slot == host || slot >= Players.Length || host >= Players.Length || token.Length != 32 ||
                    Started && (Slot != slot || generation != Generation || host != HostSlot ||
                        key != null && !Protocol.Matches(key, token)))
                    throw new InvalidDataException("Invalid player slot.");
                HostSlot = host;
                Generation = generation;
                Slot = slot;
                key = token;
                p.Welcomed = true;
                return;
            }
            if (!p.Welcomed || (type != Packet.Lobby && type != Packet.World))
                throw new InvalidDataException("Unexpected lobby message.");
            Locked = r.ReadBoolean();
            if (r.ReadBoolean())
            {
                for (int i = 0; i < Players.Length; i++)
                {
                    string name = r.Text();
                    Players[i] = name.Length == 0 ? null : Protocol.Name(name);
                }
                ReadMembership(r);
                p.ReceivedRoster = true;
            }
            if (!p.ReceivedRoster || !Joined || Players[Slot] != player) throw new InvalidDataException("Invalid player roster.");
            ReadChat(r);
            if (type == Packet.Lobby)
            {
                if (Started) throw new InvalidDataException("Game already started.");
                return;
            }
            int seed = r.ReadInt32(), tick = r.ReadInt32(), epoch = r.ReadInt32();
            var opening = (OpeningMode)r.ReadByte();
            if (opening > OpeningMode.Nursery || Started && opening != Opening)
                throw new InvalidDataException("Invalid campaign opening.");
            Opening = opening;
            Difficulty = r.ReadDifficulty();
            Stage stage = (Stage)r.ReadByte();
            int resetEpoch = r.ReadInt32();
            var reset = resetEpoch == 0 ? RunReset.None : (RunReset)r.ReadByte();
            // A disconnected player may miss a seed change followed by a
            // narrower reset. Retain the epoch that established the universe.
            int universeEpoch = resetEpoch == 0 ? 0 : r.Range(0, resetEpoch);
            if (resetEpoch < ResetEpoch || resetEpoch > epoch || reset > RunReset.NewRun ||
                resetEpoch != 0 && reset == RunReset.None || resetEpoch == ResetEpoch && reset != LastReset ||
                resetEpoch > ResetEpoch && resetEpoch <= Epoch || universeEpoch < UniverseEpoch ||
                universeEpoch > UniverseEpoch && universeEpoch <= Epoch ||
                resetEpoch != 0 && ReplacesUniverse(reset) != (universeEpoch == resetEpoch))
                throw new InvalidDataException("Invalid campaign reset sequence.");
            // The successor starts a new sequence at its saved checkpoint.
            // Only its first world may replace a stale guest's starting seed.
            if (seed <= 0 || Started && !AwaitingOwner && seed != Seed && universeEpoch == UniverseEpoch ||
                tick <= TickNumber || epoch < Epoch || stage > Stage.Ended)
                throw new InvalidDataException("Invalid world sequence.");
            if (Reconnecting) { Reconnects++; retryUntil = 0; }
            if (epoch != Epoch) { ready = false; ResetPause(); MissionData = p.World = null; }
            Epoch = epoch;
            Seed = seed;
            ResetEpoch = resetEpoch;
            UniverseEpoch = universeEpoch;
            LastReset = reset;
            TickNumber = tick;
            Stage = stage;
            ReadFleet(r);
            Ship = r.ReadInt32();
            readyMask = r.ReadByte();
            waitingMask = r.ReadByte();
            SkipBriefing = r.ReadBoolean();
            int checkpoint = r.Range(0, tick);
            if (checkpoint != 0 && pauseTick != checkpoint) SyncPauses++;
            pauseTick = checkpoint;
            RoundTrip = r.Real(0, 3600);
            if (r.ReadBoolean())
            {
                FullUpdates++;
                MissionData = p.World = null;
            }
            int discarded = r.Range(0);
            if (discarded > lastEvent)
            {
                lastEvent = discarded;
                EventOverflows++;
            }
            frames++;
            Pilots.Read(r);
            int events = r.ReadByte();
            for (int i = 0; i < events; i++)
            {
                int id = r.ReadInt32(), scene = r.ReadInt32();
                var value = WorldEvent.Read(r);
                if (id <= lastEvent) continue;
                if (id != lastEvent + 1) throw new InvalidDataException("World event gap.");
                lastEvent = id;
                // A jump rolls scanner wear before switching destinations. A
                // fleet warning belongs to the crew across that map change.
                bool fleetNotice = value.Kind == EventKind.FleetChange && scene >= resetEpoch && scene < epoch &&
                    (stage == Stage.Map || stage == Stage.Boarding);
                if (scene == epoch || fleetNotice) Notification?.Invoke(value);
            }
            int length = r.ReadInt32();
            if (length < 0 || length > Protocol.MaxWorld / 2) throw new InvalidDataException("Invalid snapshot size.");
            if (length > 0)
            {
                var bytes = r.ReadBytes(length);
                if (bytes.Length != length) throw new EndOfStreamException();
                using (var reader = new BinaryReader(new MemoryStream(bytes, false)))
                {
                    ReceivedSnapshot?.Invoke(reader);
                    if (reader.BaseStream.Position != length) throw new InvalidDataException("Unexpected snapshot data.");
                }
                ReadCheckpoint(r, bytes);
            }
            if (stage == Stage.Mission || stage == Stage.Exiting)
                MissionData = r.ReadRevision(MissionData, stage == Stage.Mission ? Protocol.MaxMissionData : Protocol.MaxExitData);
            var world = r.ReadRevision(p.World, Protocol.MaxWorld);
            if (world == null) throw new InvalidDataException("Missing world frame.");
            if (world == p.World && (stage == Stage.Map || stage == Stage.Boarding) && ReuseMap?.Invoke() == true)
                return;
            using (var frame = new BinaryReader(new MemoryStream(world, false)))
            {
                receive(frame);
                if (frame.BaseStream.Position != world.Length) throw new InvalidDataException("Unexpected world data.");
            }
            p.World = world;
        }

        // Snapshots are immutable once queued. Return the same reference for an
        // unchanged buffer so each peer can independently skip a repeated value.
        internal static byte[] Freeze(MemoryStream buffer, byte[] previous)
        {
            if (previous != null && previous.Length == buffer.Length)
            {
                var bytes = buffer.GetBuffer();
                int i = 0;
                while (i < previous.Length && previous[i] == bytes[i]) i++;
                if (i == previous.Length) return previous;
            }
            return buffer.ToArray();
        }

        void Publish(Peer p, BinaryWriter w, byte[] world)
        {
            w.Write(Locked);
            bool changed = p.Full || p.Roster != roster;
            w.Write(changed);
            if (changed) { w.Write(roster); p.Roster = roster; }
            WriteChat(p, w);
            if (!Started) return;
            w.Write(Seed);
            w.Write(TickNumber);
            w.Write(Epoch);
            w.Write((byte)Opening);
            w.Write(Difficulty);
            w.Write((byte)Stage);
            w.Write(ResetEpoch);
            if (ResetEpoch != 0)
            {
                w.Write((byte)LastReset);
                w.Write(UniverseEpoch);
            }
            PublishFleet(p.Slot, w);
            w.Write(Ship);
            w.Write((byte)readyMask);
            w.Write((byte)WaitingMask());
            w.Write(SkipBriefing);
            w.Write(pauseTick);
            w.Write(states[p.Slot].Latency);
            w.Write(p.Full);
            p.Full = false;
            w.Write(states[p.Slot].Discarded);
            Pilots.Write(w);
            var pending = states[p.Slot].Pending;
            int count = 0;
            // A native response can be much larger than a pilot notification.
            int budget = Protocol.MaxWorld / 8;
            foreach (var delivery in pending)
            {
                if (delivery.Id <= p.SentEvent) continue;
                budget -= 24 + System.Text.Encoding.UTF8.GetByteCount(delivery.Value.Message ?? "");
                if (budget < 0 || count == 64) break;
                count++;
            }
            w.Write((byte)count);
            foreach (var delivery in pending)
            {
                if (delivery.Id <= p.SentEvent) continue;
                if (count-- <= 0) break;
                w.Write(delivery.Id);
                w.Write(delivery.Epoch);
                delivery.Value.Write(w);
                p.SentEvent = delivery.Id;
            }
            if (snapshot != null && p.Snapshot != snapshotVersion)
            {
                w.Write(snapshot.Length);
                w.Write(snapshot);
                WriteCheckpoint(w);
                p.Snapshot = snapshotVersion;
            }
            else w.Write(0);
            if (Stage == Stage.Mission || Stage == Stage.Exiting)
            {
                w.WriteRevision(p.MissionData, MissionData);
                p.MissionData = MissionData;
            }
            // Fast peers usually share a baseline. A new, resyncing or backed-up
            // connection must still encode from its own last queued frame.
            if (p.World == lastWorld && lastWorld != null && world != lastWorld && peers.Count > 1)
            {
                if (delta.Length == 0) deltaWriter.WriteRevision(lastWorld, world);
                w.Write(delta.GetBuffer(), 0, (int)delta.Length);
            }
            else w.WriteRevision(p.World, world);
            p.World = world;
        }

        PilotInput Capture(Func<PilotInput> controls)
        {
            var input = AllReady && Stage == Stage.Mission ? controls() : new PilotInput();
            input.Sequence = ++sequence;
            input.Epoch = Epoch;
            input.Request = input.Drone == 0 ? PilotRequest.Schematic :
                input.Buttons != 0 ? PilotRequest.Drive : PilotRequest.Observe;
            input.Revision = Pilots.Revision(input.Drone);
            if (!input.RevisionCaptured) input.OrderRevision = Pilots.Revision(input.OrderDrone);
            return LocalInput = input;
        }

        void Submit(int slot, PilotInput input, float now)
        {
            if (Stage != Stage.Mission || !AllReady || input.Ship != Ship) return;
            // Validate against the seat revisions seen by the sender before
            // this same packet can change the pilot's view.
            if (input.Command != Order.None) QueueOrders(slot, input);
            var state = states[slot];
            if (input.Drone != 0 && (Available & 1 << input.Drone) == 0) input.Drone = 0;
            bool pilot = Pilots.Request(slot, input.Drone, input.Request, input.Revision, now);
            if (!pilot) input.Buttons = 0;
            state.Received = now;
            state.Input = input;
        }

        void QueueOrders(int slot, PilotInput input)
        {
            var followUps = input.FollowUps;
            if (orders.Count + 1 + (followUps?.Length ?? 0) > 32)
            {
                RejectedInputs++;
                Notify(slot, new WorldEvent(EventKind.CommandResult, slot: slot, position: 1, message: "Too many pending orders."));
                return;
            }
            input.FollowUps = null;
            for (int i = 0; i <= (followUps?.Length ?? 0); i++)
            {
                var next = i == 0 ? input : followUps[i - 1];
                next.Ship = input.Ship;
                next.Epoch = input.Epoch;
                next.Sequence = input.Sequence;
                // A single order can arrive in the same packet as a view
                // switch, just like an alias. Capture permission before Request
                // advances the seat revision. Another pilot still revokes it.
                if (next.NeedsDrone)
                {
                    next.OrderLease = Pilots.CaptureLease(slot, next.OrderDrone, next.OrderRevision);
                    if (next.HasDroneTarget)
                        next.TargetLease = Pilots.CaptureLease(slot, next.Target, next.TargetRevision);
                }
                if (next.Command == Order.Transport && next.PassengerRevisions != null)
                {
                    next.PassengerLeases = new PilotTable.OrderLease[PilotTable.Drones];
                    for (int d = 0; d < PilotTable.Drones; d++)
                        if (next.PassengerRevisions[d] >= 0)
                            next.PassengerLeases[d] = Pilots.CaptureLease(slot, d + 1, next.PassengerRevisions[d]);
                }
                orders.Enqueue(new PendingOrder { Slot = slot, Input = next });
            }
        }

        public int Buttons(int drone, float now)
        {
            if (!Hosting || !AllReady || Synchronizing || drone < 1 || drone > PilotTable.Drones) return 0;
            int owner = Pilots.Owner(drone);
            if (owner < 0) return 0;
            var state = states[owner];
            var input = state.Input;
            if (input.Drone != drone || input.Revision != Pilots.Revision(drone) ||
                input.Epoch != Epoch || now - state.Received > 0.25f) return 0;
            return input.Buttons;
        }

        public void ApplyOrders(Action<int, PilotInput> apply)
        {
            if (Synchronizing) return;
            while (orders.Count > 0)
            {
                var next = orders.Dequeue();
                if (CanApplyOrder(next.Slot, next.Input)) apply(next.Slot, next.Input);
            }
        }

        // A queued follow-up can outlive the pilot who issued it.
        internal bool CanApplyOrder(int slot, PilotInput input)
        {
            if (!Hosting || Players[slot] == null || !AllReady || Synchronizing || input.Epoch != Epoch ||
                input.Ship != Ship || Stage != Stage.Mission) return false;
            bool forbidden = false;
            if (input.Command == Order.Transport && input.PassengerRevisions != null)
                for (int i = 0; i < PilotTable.Drones; i++)
                    if (input.PassengerRevisions[i] >= 0 &&
                        !Pilots.PermitsOrder(slot, i + 1, input.PassengerRevisions[i], input.PassengerLeases?[i]))
                        forbidden = true;
            if (forbidden || input.NeedsDrone && !Pilots.PermitsOrder(slot, input.OrderDrone, input.OrderRevision, input.OrderLease) ||
                input.HasDroneTarget && !Pilots.PermitsOrder(slot, input.Target, input.TargetRevision, input.TargetLease))
            {
                RejectedInputs++;
                Notify(slot, new WorldEvent(EventKind.CommandResult, slot: slot, position: 1,
                    message: "Another pilot controls that drone."));
                return false;
            }
            return true;
        }

        static bool SocketFailure(Exception e) => e is SocketException || e is IOException;
        void Drop(Peer p, float now)
        {
            peers.Remove(p);
            closedSent += p.BytesSent;
            closedReceived += p.BytesReceived;
            p.Dispose();
            if (Hosting)
            {
                if (p.Name == null) return;
                Pilots.Disconnect(p.Slot);
                Players[p.Slot] = null;
                Cursors[p.Slot] = default(CrewCursor);
                readyMask &= ~(1 << p.Slot);
                states[p.Slot].Confirmed = 0;
                states[p.Slot].Input = new PilotInput();
                states[p.Slot].ResetProgress();
                if (!Started) states[p.Slot] = null;
                nextWrite = 0;
            }
            else
            {
                if (!Reconnecting) retryUntil = now + 45;
                ready = false;
                readyMask = 0;
                retryAt = now + 1;
            }
        }

        void WriteInput(BinaryWriter w)
        {
            LocalInput.Write(w);
            w.Write(Generation);
            w.Write(TickNumber);
            w.Write(appliedTick);
            w.Write(lastEvent);
            w.Write(ready);
            w.Write(requested);
            w.Write(Checkpoint);
            w.Write(recoveryVersion);
            w.Write(echo);
            w.Write(sending != null);
            if (sending != null) { w.Text(sending); sending = null; }
            WriteEdit(w);
        }

        public void Tick(float now, Func<PilotInput> controls, Action<BinaryWriter> publish, Action<BinaryReader> receive)
        {
            clock = now;
            transport.Poll(now);
            if (!transport.Ready) return;
            TrackOwner(now);
            if (!Hosting && !Reconnecting && peers.Count == 0) Connect(now);
            if (now - sampledAt >= 1)
            {
                long sent = closedSent, received = closedReceived;
                foreach (var peer in peers)
                {
                    sent += peer.BytesSent;
                    received += peer.BytesReceived;
                }
                float elapsed = now - sampledAt;
                SendRate = (sent - priorSent) / elapsed;
                ReceiveRate = (received - priorReceived) / elapsed;
                UpdatesPerSecond = frames / elapsed;
                frames = 0;
                sampledAt = now;
                priorSent = sent;
                priorReceived = received;
            }
            if (Reconnecting)
            {
                if (now >= retryUntil) throw new IOException("Unable to reconnect to the host.");
                if (peers.Count == 0 && now >= retryAt)
                {
                    try { Connect(now); }
                    catch (Exception e) when (SocketFailure(e)) { retryAt = now + 1; }
                }
            }
            if (Hosting) Pilots.ExpireViews(now);
            Accept(now);
            for (int i = 0; i < peers.Count;)
            {
                var p = peers[i];
                try
                {
                    p.Pump(now, handlePacket, receive);
                    i++;
                }
                catch (Exception e) when (Hosting && (SocketFailure(e) || e is InvalidDataException ||
                    e is System.Text.DecoderFallbackException) || !Hosting && Started && SocketFailure(e) &&
                    !(e is EndOfStreamException))
                {
                    Drop(p, now);
                }
            }
            if (Hosting && Started && Stage == Stage.Mission && AllReady) Submit(Slot, Capture(controls), now);
            if (now < nextWrite || Reconnecting || Restoring) return;
            float interval = !Started ? 0.2f : Hosting ? 1f / 40 :
                Stage == Stage.Map || Stage == Stage.Boarding ? 1f / 20 : 1f / 60;
            nextWrite = nextWrite < now - interval ? now + interval : nextWrite + interval;
            byte[] world = null;
            if (Hosting)
            {
                // Local piloting and pause deadlines still need a ticking clock
                // when every link is busy or there are no connected guests.
                if (Started)
                {
                    TickNumber++;
                    frames++;
                    sentAt[TickNumber % sentAt.Length] = now;
                }
                bool canSend = false;
                foreach (var peer in peers)
                    if (peer.Name != null && !peer.Busy && !peer.Rejected) { canSend = true; break; }
                if (!canSend) return;
                worldBuffer.SetLength(0);
                foreach (string name in Players) worldWriter.Text(name);
                WriteMembership(worldWriter);
                roster = Freeze(worldBuffer, roster);
                delta.SetLength(0);
            }
            if (Hosting && Started)
            {
                worldBuffer.SetLength(0);
                publish(worldWriter);
                if (worldBuffer.Length > Protocol.MaxWorld) throw new InvalidOperationException("World frame too large.");
                // Each peer keeps its own last queued revision, including across skipped ticks.
                world = Stage == Stage.Mission ? worldBuffer.ToArray() : Freeze(worldBuffer, lastWorld);
            }
            for (int i = peers.Count - 1; i >= 0; i--)
            {
                var p = peers[i];
                if (p.Busy || p.Rejected) continue;
                if (Hosting)
                {
                    if (p.Name == null) continue;
                    p.WriteFrame(Started ? Packet.World : Packet.Lobby, publishFrame, world);
                }
                else
                {
                    if (!Joined || !p.Welcomed) continue;
                    Capture(controls);
                    p.Write(Packet.Input, writeInput);
                    requested = false;
                }
                try { p.Flush(); }
                catch (Exception e) when ((Hosting || Started) && SocketFailure(e)) { Drop(p, now); }
            }
            lastWorld = world;
        }

        public void Dispose()
        {
            worldWriter.Close();
            deltaWriter.Close();
            foreach (var peer in peers) peer.Dispose();
            peers.Clear();
            transport.Dispose();
        }
    }
}
