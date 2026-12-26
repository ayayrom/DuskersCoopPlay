using System.IO;

namespace CoopPlay
{
    // Send infrequently changing campaign state as an
    // immutable revision paired with the world that consumed it.
    internal sealed class MissionMemory
    {
        CampaignJournal progress;
        FleetFrame derelict;
        int nextDroneUpgrade, nextShipUpgrade;
        internal byte[] Data { get; private set; }

        internal static byte[] Capture(byte[] previous, BinaryWriter w)
        {
            var buffer = (MemoryStream)w.BaseStream;
            buffer.SetLength(0);
            Write(w, true);
            if (buffer.Length > Protocol.MaxMissionData) throw new InvalidDataException("Mission history is too large.");
            return Session.Freeze(buffer, previous);
        }

        internal static void Write(BinaryWriter w, bool includeDerelict)
        {
            CampaignJournal.WriteMission(w);
            // Creating an upgrade with an explicit ID on the guest bypasses
            // the factory allocator. A successor must not reuse a live ID.
            w.Write(UniverseSaveFile.Get("LAST_DU_ID", 1));
            w.Write(UniverseSaveFile.Get("LAST_SU_ID", 1));
            if (includeDerelict)
                FleetFrame.WriteDerelict(w, GlobalSettings.GameState.ThePlayer.CurrentDockedDungeon);
        }

        internal static MissionMemory Read(byte[] data)
        {
            using (var r = new BinaryReader(new MemoryStream(data, false)))
            {
                var memory = Read(r, true);
                memory.Data = data;
                if (r.BaseStream.Position != data.Length) throw new InvalidDataException("Unexpected mission history.");
                return memory;
            }
        }

        internal static MissionMemory Read(BinaryReader r, bool includeDerelict) => new MissionMemory {
            progress = CampaignJournal.ReadMission(r),
            nextDroneUpgrade = r.Range(1),
            nextShipUpgrade = r.Range(1),
            derelict = includeDerelict ? FleetFrame.ReadDerelict(r) : null
        };

        internal void Apply()
        {
            if (derelict != null)
            {
                UniverseSaveFile.BeginBatch();
                GalaxySaveFile.BeginBatch();
                try
                {
                    derelict.ApplyDerelict(GlobalSettings.GameState.ThePlayer.CurrentDockedDungeon,
                        DungeonManager.Instance.ShipUpgrades);
                }
                finally
                {
                    GalaxySaveFile.EndBatch();
                    UniverseSaveFile.EndBatch();
                }
            }
            if (UniverseSaveFile.Get("LAST_DU_ID", 1) != nextDroneUpgrade)
                UniverseSaveFile.Save("LAST_DU_ID", nextDroneUpgrade);
            if (UniverseSaveFile.Get("LAST_SU_ID", 1) != nextShipUpgrade)
                UniverseSaveFile.Save("LAST_SU_ID", nextShipUpgrade);
            progress.ApplyMission();
        }
    }
}
