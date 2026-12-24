using System;
using System.IO;
using DuskersAPI;

namespace CoopPlay
{
    // Campaign revisions carry inventory and story progress. Realtime world
    // updates carry clocks separately so a timer tick never resends the journal.
    internal sealed class ApiInventory
    {
        readonly byte[] data;
        readonly bool clocks;

        ApiInventory(byte[] data, bool clocks)
        {
            this.data = data;
            this.clocks = clocks;
        }

        internal static void Write(BinaryWriter w, bool clocks = false)
        {
            var data = clocks ? CampaignContent.CaptureClocks() : CampaignContent.Capture();
            w.Write(data.Length);
            w.Write(data);
        }

        internal static ApiInventory Read(BinaryReader r, bool clocks = false)
        {
            int size = r.Range(1, CampaignContent.MaxBytes);
            var data = r.ReadBytes(size);
            if (data.Length != size) throw new EndOfStreamException();
            return new ApiInventory(data, clocks);
        }

        internal bool Apply()
        {
            if (!OnlineRun.Active || !NavigationGuard.Applying)
                throw new InvalidOperationException("Equipment update outside the shared campaign.");
            bool promoted = NativePiloting.Game?.Hosting == true;
            if (!clocks) return CampaignContent.Restore(data, promoted);
            CampaignContent.RestoreClocks(data, promoted);
            return false;
        }
    }
}
