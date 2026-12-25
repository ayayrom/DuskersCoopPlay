using System.IO;

namespace CoopPlay
{
    // Send infrequently changing campaign state as an
    // immutable revision paired with the world that consumed it.
    internal sealed class MissionMemory
    {
        CampaignJournal progress;
        MissionLoadout loadout;
        internal byte[] Data { get; private set; }

        internal static byte[] Capture(byte[] previous, BinaryWriter w)
        {
            var buffer = (MemoryStream)w.BaseStream;
            buffer.SetLength(0);
            CampaignJournal.WriteMission(w);
            w.Write(Departure.HullChanged);
            if (Departure.HullChanged) MissionLoadout.Write(w, true);
            if (buffer.Length > Protocol.MaxMissionData) throw new InvalidDataException("Mission history is too large.");
            return Session.Freeze(buffer, previous);
        }

        internal static MissionMemory Read(byte[] data)
        {
            using (var r = new BinaryReader(new MemoryStream(data, false)))
            {
                var memory = new MissionMemory { Data = data };
                memory.progress = CampaignJournal.ReadMission(r);
                if (r.ReadBoolean())
                {
                    memory.loadout = MissionLoadout.Read(r);
                    if (!memory.loadout.HasTarget) throw new InvalidDataException("Missing derelict loadout.");
                }
                if (r.BaseStream.Position != data.Length) throw new InvalidDataException("Unexpected mission history.");
                return memory;
            }
        }

        internal void Apply()
        {
            if (loadout != null)
            {
                loadout.Apply();
                Departure.HullChanged = true;
            }
            progress.ApplyMission();
        }
    }
}
