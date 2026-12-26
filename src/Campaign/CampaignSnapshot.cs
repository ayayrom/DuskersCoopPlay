using System;
using System.IO;
using System.IO.Compression;
using DuskersAPI;

namespace CoopPlay
{
    // Campaign changes travel independently of motion frames. Cache the larger
    // chart and history between loadout edits, and bound both wire and raw size.
    internal sealed class CampaignSnapshot
    {
        const int MaxArchive = 8 * Protocol.MaxWorld;
        public FleetFrame Fleet;
        public StarChart Chart;
        public GalaxyHistory Galaxies;
        public CampaignJournal Journal;
        public FlightHistory Flights;
        public byte[] ModState;

        public static byte[] Archive(GalaxyHistory.Cache galaxies)
        {
            using (var raw = new MemoryStream())
            using (var data = new BinaryWriter(raw))
            {
                StarChart.Write(data);
                GalaxyHistory.Write(data, galaxies);
                CampaignJournal.Write(data);
                FlightHistory.Write(data);
                if (raw.Length > MaxArchive) throw new InvalidOperationException("Campaign history is too large.");
                using (var packed = new MemoryStream())
                using (var writer = new BinaryWriter(packed))
                {
                    if (raw.Length < 128 * 1024)
                    {
                        writer.Write(0);
                        writer.Write(raw.GetBuffer(), 0, (int)raw.Length);
                        return packed.ToArray();
                    }
                    writer.Write((int)raw.Length);
                    using (var zip = new DeflateStream(packed, CompressionMode.Compress, true))
                        zip.Write(raw.GetBuffer(), 0, (int)raw.Length);
                    return packed.ToArray();
                }
            }
        }

        public static byte[] Capture(LocalPlayer player, byte[] history)
        {
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream))
            {
                w.Write(FleetFrame.Capture(player));
                var mods = Multiplayer.CaptureState();
                w.Write(mods.Length);
                w.Write(mods);
                w.Write(history);
                return stream.ToArray();
            }
        }

        public static CampaignSnapshot Read(BinaryReader reader)
        {
            var snapshot = new CampaignSnapshot { Fleet = FleetFrame.Read(reader) };
            int size = reader.Range(4, Multiplayer.MaxStateBytes);
            snapshot.ModState = reader.ReadBytes(size);
            if (snapshot.ModState.Length != size) throw new EndOfStreamException();
            int length = reader.Range(0, MaxArchive);
            if (length == 0)
            {
                snapshot.ReadHistory(reader);
                return snapshot;
            }
            var raw = new byte[length];
            using (var zip = new DeflateStream(reader.BaseStream, CompressionMode.Decompress, true))
            {
                for (int read = 0; read < length;)
                {
                    int count = zip.Read(raw, read, length - read);
                    if (count <= 0) throw new EndOfStreamException();
                    read += count;
                }
                if (zip.ReadByte() >= 0) throw new InvalidDataException("Unexpected archive data.");
            }
            using (var r = new BinaryReader(new MemoryStream(raw, false)))
            {
                snapshot.ReadHistory(r);
                if (r.BaseStream.Position != length) throw new InvalidDataException("Unexpected campaign data.");
            }
            return snapshot;
        }

        void ReadHistory(BinaryReader r)
        {
            Chart = StarChart.Read(r);
            Galaxies = GalaxyHistory.Read(r, Chart.Galaxy);
            Journal = CampaignJournal.Read(r);
            Flights = FlightHistory.Read(r);
        }
    }
}
