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
        internal bool SkipBriefing { get; private set; }
        string startRequest;
        internal string FirstOrder { get; private set; }

        internal string Readers()
        {
            if (Stage != Stage.Mission || AllReady) return "";
            var names = new System.Collections.Generic.List<string>();
            for (int i = 0; i < Players.Length; i++)
                if (i != HostSlot && Players[i] != null && Views[i] == CrewView.Briefing &&
                    (readyMask & 1 << i) == 0) names.Add(Players[i]);
            return string.Join(", ", names.ToArray());
        }

        internal string RequestStart(string line)
        {
            if (!Hosting || !ready || Restoring || string.IsNullOrEmpty(line)) return null;
            if (SkipBriefing) return "Starting mission. Waiting for the crew to finish loading.";
            string names = Readers();
            if (names.Length == 0) return null;
            if (!string.Equals(startRequest, line, System.StringComparison.OrdinalIgnoreCase))
            {
                startRequest = line;
                return "Reading briefing / " + names + ". Repeat your command to force start.";
            }
            SkipBriefing = true;
            FirstOrder = line;
            nextWrite = 0;
            return "Closing briefings. Your command will run when everyone is loaded.";
        }

        internal string TakeFirstOrder()
        {
            if (!Hosting || Stage != Stage.Mission || !AllReady) return null;
            var order = FirstOrder;
            FirstOrder = null;
            return order;
        }

        public void AppliedWorld()
        {
            if (!Hosting && Stage == Stage.Mission) appliedTick = TickNumber;
        }

        void ResetPause()
        {
            System.Array.Clear(Cursors, 0, Cursors.Length);
            appliedTick = pauseTick = 0;
            pausedAt = nextPause = 0;
            pauseRequested = false;
            requestedMask = syncingMask = waitingMask = 0;
            SkipBriefing = false;
            startRequest = FirstOrder = null;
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
            string readers = Readers();
            if (readers.Length > 0)
                return SkipBriefing ? "Closing mission briefings..." : "Reading briefing / " + readers +
                    (Hosting && startRequest != null ? "\nRepeat your command to force start." : "");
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
