namespace CoopPlay
{
    internal sealed partial class Session
    {
        // World data continues to flow while the native mission is paused.
        // A receipt alone is insufficient. Wait until peers have applied it.
        const float ProgressTimeout = 1.25f, MinPause = 0.25f, MaxPause = 2, PauseCooldown = 5;
        int appliedTick, pauseTick;
        float pausedAt, nextPause;
        bool pauseRequested;
        int requestedMask, syncingMask, waitingMask;
        public bool Synchronizing => pauseTick > 0;
        public int SyncPauses { get; private set; }

        public void AppliedWorld()
        {
            if (!Hosting && Stage == Stage.Mission) appliedTick = TickNumber;
        }

        void ResetPause()
        {
            appliedTick = pauseTick = 0;
            pausedAt = nextPause = 0;
            pauseRequested = false;
            requestedMask = syncingMask = waitingMask = 0;
        }

        // Publish the host's view of the barrier, including loadout acknowledgements
        // and the peers whose streams caused a repair pause.
        int WaitingMask()
        {
            if (Synchronizing) return syncingMask;
            int mask = 0;
            for (int i = 0; i < Players.Length; i++)
                if (Players[i] != null && ((readyMask & 1 << i) == 0 ||
                    Finalizing && i != HostSlot && (states[i].Confirmed != FleetRevision ||
                    states[i].Checkpoint != snapshotVersion))) mask |= 1 << i;
            return mask;
        }

        internal string WaitReason()
        {
            if (Reconnecting) return "Connection lost. Reconnecting to the host...";
            if (Restoring || expected != 0) return "Host changed. Restoring the session and reconnecting the crew...";
            if (Stage == Stage.Loading) return "Loading the campaign...";
            if (AllReady && !Synchronizing && !Finalizing) return null;
            int mask = Hosting ? WaitingMask() : waitingMask;
            var names = new System.Collections.Generic.List<string>();
            for (int i = 0; i < Players.Length; i++)
                if (Players[i] != null && (mask & 1 << i) != 0) names.Add(Players[i]);
            string who = string.Join(", ", names.ToArray());
            if (Synchronizing) return who.Length == 0 ? "Paused while synchronizing the mission..." :
                "Paused while synchronizing with " + who;
            if (Finalizing) return who.Length == 0 ? "Launching the mission..." : "Waiting for loadout confirmation from " + who;
            return who.Length == 0 ? "Waiting for the host to finish loading..." : "Waiting for " + who + " to finish loading";
        }

        void EndPause(float now)
        {
            pauseTick = 0;
            nextPause = now + PauseCooldown;
            nextWrite = 0;
        }

        public bool UpdatePause(float now, bool eligible)
        {
            if (!Hosting) return Synchronizing;
            if (Stage != Stage.Mission || Count < 2 || !eligible)
            {
                if (Synchronizing) EndPause(now);
                pauseRequested = false;
                requestedMask = 0;
                return false;
            }

            bool caughtUp = true;
            foreach (var peer in peers)
            {
                if (peer.Name == null) continue;
                var state = states[peer.Slot];
                if (state.Applied < pauseTick) caughtUp = false;
                // A ready client can stall before applying even its first
                // live frame. Exclude time spent loading or reading the log.
                if ((readyMask & (1 << peer.Slot)) == 0) continue;
                if (state.LastProgress < 0) state.LastProgress = now;
                if (state.Stalled || now - state.LastProgress < ProgressTimeout) continue;
                state.Stalled = true;
                ResetStream(peer);
                Resyncs++;
            }
            if (Synchronizing)
            {
                float elapsed = now - pausedAt;
                if (elapsed >= MaxPause || elapsed >= MinPause && caughtUp) EndPause(now);
            }
            else if (pauseRequested && now >= nextPause)
            {
                pauseTick = TickNumber + 1;
                syncingMask = requestedMask;
                pausedAt = now;
                SyncPauses++;
                nextWrite = 0;
            }
            // Extra repairs still send snapshots immediately. A stream of
            // requests cannot extend the deadline or schedule back-to-back pauses.
            pauseRequested = false;
            requestedMask = 0;
            return Synchronizing;
        }
    }
}
