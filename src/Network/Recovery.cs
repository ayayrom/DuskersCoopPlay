using System;
using System.IO;

namespace CoopPlay
{
    internal sealed partial class Session
    {
        RelayTransport Relay => transport as RelayTransport;
        public int HostSlot { get; private set; }
        public int Generation { get; private set; } = 1;
        public bool StableMap { get; set; }
        bool Admitting => StableMap && Stage == Stage.Map && AllReady && snapshot != null &&
            !Finalizing && !Launching && Views[HostSlot] != CrewView.Travel;
        internal bool LocalReady => ready;
        internal bool Restoring { get; private set; }
        internal bool AwaitingOwner => !Hosting && Generation > 1 && TickNumber == 0;
        internal bool RestartMission { get; set; }
        internal int InterruptedMission { get; private set; }
        internal byte[] RestoreFrame { get; private set; }
        internal byte[] RestoreCampaign { get; private set; }
        byte[] digest;
        internal int Checkpoint { get; private set; }
        int recoveryVersion, skippedRefreshes;
        internal event Action OwnershipChanged;
        string authority;
        int expected;
        float waitUntil;
        Stage restoreStage;
        int restoreShip, restoreSeed;

        // Only the local helper can identify the current owner or a connecting
        // peer. The replicated roster maps those IDs to existing reservations.
        void TrackOwner(float now)
        {
            string owner = Relay?.Owner;
            if (owner == null) return;
            if (authority == null)
            {
                if (Hosting != (owner == Relay.Local)) throw new IOException("EOS lobby ownership changed during login.");
                authority = owner;
                if (Hosting) states[Slot].Identity = owner;
            }
            if (owner == authority)
            {
                if (Hosting && now >= waitUntil)
                {
                    if (Restoring) throw new InvalidDataException("Recovery timed out. Resume the last hosted save.");
                    expected = 0;
                }
                return;
            }
            int successor = Array.FindIndex(states, state => state != null && state.Identity == owner);
            if (!Started || Stage == Stage.Ended || successor < 0 || states[Slot]?.Identity != Relay.Local ||
                RestoreCampaign == null || RestoreFrame == null || Restoring)
                throw new InvalidDataException("No usable host checkpoint. Resume the last hosted save.");
            VerifyCheckpoint(RestoreCampaign, RestoreFrame, digest);
            foreach (var peer in peers) peer.Dispose();
            peers.Clear();
            authority = owner;
            Generation++;
            HostSlot = successor;
            Hosting = successor == Slot;
            inheritedChat = chatId;
            replaceHistory = !Hosting;
            expected = 0;
            for (int i = 0; i < Players.Length; i++)
            {
                var state = states[i];
                if (state == null) continue;
                if (Hosting && i != Slot && Players[i] != null && Relay.Present(state.Identity)) expected |= 1 << i;
                Players[i] = i == Slot ? player : null;
                states[i] = new PlayerState { Name = state.Name, Identity = state.Identity, Key = Protocol.Nonce() };
            }
            waitUntil = now + 45;
            retryUntil = Hosting ? 0 : waitUntil;
            retryAt = now;
            key = null;
            bool restartLaunch = Finalizing;
            MissionData = null;
            Checkpoint = recoveryVersion = 0;
            if (pending != null) FleetNotice = "Host changed before your fleet edit was confirmed. Check the loadout.";
            readyMask = appliedTick = lastEvent = sequence = transaction = confirmedRevision = 0;
            Finalizing = Launching = ready = requested = StableMap = ApplyingSnapshot = false;
            pending = null;
            sending = null;
            orders.Clear();
            ResetPause();
            interruptedPilots = Hosting && Stage == Stage.Mission ? Pilots : null;
            Pilots = new PilotTable(Notify);
            resumeTick = 0;
            Array.Clear(Views, 0, Views.Length);
            InterruptedMission = Stage == Stage.Mission ? Epoch : Stage == Stage.Exiting ? Epoch - 1 : -1;
            RestartMission = Stage == Stage.Mission || Stage == Stage.Exiting || Stage == Stage.Boarding && restartLaunch;
            if (RestartMission && restoreStage != Stage.Boarding)
                throw new InvalidDataException("Missing boarding checkpoint. Resume the last hosted save.");
            Stage = restoreStage;
            Ship = restoreShip;
            Seed = restoreSeed;
            TickNumber = Epoch = FleetRevision = 0;
            ResetEpoch = 0;
            UniverseEpoch = 0;
            LastReset = RunReset.None;
            nextWrite = 0;
            Restoring = Hosting;
            if (Hosting)
            {
                snapshot = RestoreCampaign;
                Epoch = FleetRevision = snapshotVersion = 1;
                Views[Slot] = Stage == Stage.Boarding ? CrewView.Boarding : CrewView.System;
            }
            OwnershipChanged?.Invoke();
        }

        internal void ResumePilots()
        {
            if (interruptedPilots == null) return;
            Pilots.Restore(interruptedPilots, Players, Available);
            interruptedPilots = null;
            resumeTick = TickNumber + 1;
        }

        internal void Restored()
        {
            if (!Restoring || !Hosting) throw new InvalidOperationException();
            Restoring = false;
            nextWrite = 0;
        }

        void WriteMembership(BinaryWriter w)
        {
            w.Write(Generation);
            w.Write(expected != 0);
            w.Write(Relay?.Owner != null);
            if (Relay?.Owner == null) return;
            foreach (var state in states)
            {
                w.Text(state?.Identity);
                if (state == null) continue;
                w.Text(state.Name);
                WriteEditResult(w, state);
            }
            w.Size(removed.Count, 1024);
            foreach (string id in removed) w.Text(id);
        }

        void ReadMembership(BinaryReader r)
        {
            if (r.ReadInt32() != Generation) throw new InvalidDataException("Invalid authority generation.");
            expected = r.ReadBoolean() ? 1 : 0;
            if (r.ReadBoolean() != (Relay?.Owner != null))
                throw new InvalidDataException("Use matching EOS helpers for private play.");
            if (Relay?.Owner == null) return;
            for (int i = 0; i < states.Length; i++)
            {
                string id = r.Text();
                if (id.Length == 0) { states[i] = null; continue; }
                var state = states[i] ?? (states[i] = new PlayerState());
                state.Identity = id;
                state.Name = Protocol.Name(r.Text());
                state.Transaction = r.Range(0);
                state.Accepted = r.ReadBoolean();
            }
            if (states[Slot]?.Identity != Relay.Local || states[HostSlot]?.Identity != authority)
                throw new InvalidDataException("EOS reservation mismatch.");
            removed.Clear();
            int count = r.Size(1024);
            for (int i = 0; i < count; i++) removed.Add(r.Text());
        }

        // Both arrays are immutable. A repeated reference means the host
        // compared every byte with the previous capture, including mod state.
        bool ConfirmedMap(byte[] campaign, byte[] frame)
        {
            if (!Hosting || !Admitting || frame == null || frame != RestoreFrame ||
                campaign != snapshot || campaign != RestoreCampaign || restoreStage != Stage ||
                restoreShip != Ship || restoreSeed != Seed) return false;
            foreach (var peer in peers)
                if (peer.Name != null && (peer.Full || peer.Snapshot != snapshotVersion ||
                    states[peer.Slot].RecoveryVersion != snapshotVersion)) return false;
            return true;
        }

        internal void PublishCampaign(byte[] campaign, byte[] frame, bool periodic)
        {
            // Keep checking every three seconds. Even on a completely idle map
            // send every fourth refresh to repair state outside the guest audit.
            if (periodic && skippedRefreshes < 3 && ConfirmedMap(campaign, frame))
            {
                skippedRefreshes++;
                return;
            }
            skippedRefreshes = 0;
            SetSnapshot(campaign);
            if (frame != null) SetCheckpoint(frame);
        }

        internal void SetCheckpoint(byte[] frame)
        {
            if (!Hosting || frame.Length == 0 || frame.Length > Protocol.MaxWorld / 8 ||
                Stage != Stage.Map && Stage != Stage.Boarding) throw new InvalidOperationException("Invalid map checkpoint.");
            RestoreCampaign = snapshot ?? throw new InvalidOperationException("Missing campaign.");
            RestoreFrame = frame;
            digest = Fingerprint(snapshot, frame);
            restoreStage = Stage;
            restoreShip = Ship;
            restoreSeed = Seed;
        }

        static byte[] Fingerprint(byte[] campaign, byte[] frame)
        {
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                hash.TransformBlock(campaign, 0, campaign.Length, campaign, 0);
                hash.TransformFinalBlock(frame, 0, frame.Length);
                return hash.Hash;
            }
        }

        static void VerifyCheckpoint(byte[] campaign, byte[] frame, byte[] expectedDigest)
        {
            if (!Protocol.Matches(Fingerprint(campaign, frame), expectedDigest))
                throw new InvalidDataException("Damaged campaign checkpoint.");
        }

        void WriteCheckpoint(BinaryWriter w)
        {
            w.Write(snapshotVersion);
            if (snapshot != RestoreCampaign || RestoreFrame == null) { w.Write(0); return; }
            w.Write(RestoreFrame.Length);
            w.Write((byte)restoreStage);
            w.Write(restoreShip);
            w.Write(RestoreFrame);
            w.Write(digest);
        }

        void ReadCheckpoint(BinaryReader r, byte[] campaign)
        {
            Checkpoint = r.Range(1);
            int size = r.Range(0, Protocol.MaxWorld / 8);
            if (size == 0) return;
            restoreStage = (Stage)r.ReadByte();
            restoreShip = r.ReadInt32();
            RestoreFrame = r.ReadBytes(size);
            if (RestoreFrame.Length != size || restoreStage != Stage.Map && restoreStage != Stage.Boarding)
                throw new InvalidDataException("Invalid recovery checkpoint.");
            digest = r.ReadBytes(32);
            VerifyCheckpoint(campaign, RestoreFrame, digest);
            RestoreCampaign = campaign;
            restoreSeed = Seed;
            recoveryVersion = Checkpoint;
        }
    }
}
