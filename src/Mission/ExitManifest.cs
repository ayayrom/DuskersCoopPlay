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
        MissionMemory memory;

        internal static byte[] Capture(bool takeover)
        {
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream))
            {
                WorldFrame.Write(w, GameSync.Active.Drops, false, departing: true);
                // A successor rebuilds the mission from boarding. Restore
                // the derelict behind the room's upgrade objects as well.
                // On takeover MissionLoadout already owns the exchanged hull.
                MissionMemory.Write(w, !takeover);
                MissionLoadout.Write(w, takeover);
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
                    memory = MissionMemory.Read(r, !exit.Results.Takeover), loadout = MissionLoadout.Read(r) };
                if (r.BaseStream.Position != data.Length || exit.Results.Takeover != state.loadout.HasTarget)
                    throw new InvalidDataException("Inconsistent exit manifest.");
                return state;
            }
        }

        internal void Apply()
        {
            loadout.Apply();
            memory.Apply();
            World.Hazards.Apply();
            World.Equipment.Apply();
            Result.Follow(Data);
        }
    }
}
