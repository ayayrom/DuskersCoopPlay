using System.IO;

namespace CoopPlay
{
    // Freeze once after native wear and confirmation, before transport and
    // ProcessExit grant any rewards. A delayed report refers to this same state.
    internal sealed class ExitManifest
    {
        internal byte[] Data;
        internal WorldFrame World;
        internal Departure Result;
        MissionLoadout loadout;
        CampaignJournal journal;

        internal static byte[] Capture(bool takeover)
        {
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream))
            {
                WorldFrame.Write(w, GameSync.Active.Drops, false, departing: true);
                CampaignJournal.WriteMission(w);
                MissionLoadout.Write(w, takeover || Departure.HullChanged);
                if (stream.Length > Protocol.MaxExitData) throw new InvalidDataException("Exit manifest too large.");
                return stream.ToArray();
            }
        }

        internal static ExitManifest Read(byte[] data, WorldFrame exit)
        {
            using (var r = new BinaryReader(new MemoryStream(data, false)))
            {
                var world = WorldFrame.Read(r);
                if (world.Stage != Stage.Mission || world.Restoring || !world.Started || world.Dock != exit.Dock ||
                    world.SystemId != exit.SystemId || world.Galaxy != exit.Galaxy)
                    throw new InvalidDataException("Invalid exit location.");
                var state = new ExitManifest { Data = data, World = world, Result = exit.Results,
                    journal = CampaignJournal.ReadMission(r), loadout = MissionLoadout.Read(r) };
                if (r.BaseStream.Position != data.Length || exit.Results.Takeover && !state.loadout.HasTarget)
                    throw new InvalidDataException("Inconsistent exit manifest.");
                return state;
            }
        }

        internal void Apply()
        {
            loadout.Apply();
            journal.ApplyMission();
            World.Equipment.Apply();
            Result.Follow(Data);
        }
    }
}
