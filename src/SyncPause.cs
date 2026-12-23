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
        }

        public bool UpdatePause(float now, bool eligible)
        {
            if (!Hosting) return Synchronizing;
            if (Stage != Stage.Mission || Count < 2 || !eligible)
            {
                pauseTick = 0;
                pauseRequested = false;
                return false;
            }

            bool caughtUp = true;
            foreach (var peer in peers)
            {
                if (peer.Name == null) continue;
                var state = states[peer.Slot];
                if (state.Applied < pauseTick) caughtUp = false;
                if (state.Applied == 0 || state.Stalled || now - state.LastProgress < ProgressTimeout) continue;
                state.Stalled = true;
                ResetStream(peer);
                Resyncs++;
            }
            if (Synchronizing)
            {
                float elapsed = now - pausedAt;
                if (elapsed >= MaxPause || elapsed >= MinPause && caughtUp)
                {
                    pauseTick = 0;
                    nextPause = now + PauseCooldown;
                    nextWrite = 0;
                }
            }
            else if (pauseRequested && now >= nextPause)
            {
                pauseTick = TickNumber + 1;
                pausedAt = now;
                SyncPauses++;
                nextWrite = 0;
            }
            // Extra repairs still send snapshots immediately. A stream of
            // requests cannot extend the deadline or schedule back-to-back pauses.
            pauseRequested = false;
            return Synchronizing;
        }
    }
}
