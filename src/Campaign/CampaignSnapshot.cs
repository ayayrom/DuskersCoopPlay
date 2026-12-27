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
        static bool missingDeflate;
        public FleetFrame Fleet;
        public StarChart Chart;
        public GalaxyHistory Galaxies;
        public CampaignJournal Journal;
        public FlightHistory Flights;
        public byte[] ModState;

        public static byte[] Archive(GalaxyHistory.Cache galaxies, BinaryWriter data, byte[] previous)
        {
            var raw = (MemoryStream)data.BaseStream;
            raw.SetLength(0);
            data.Write(0); // Uncompressed length marker.
            StarChart.Write(data);
            GalaxyHistory.Write(data, galaxies);
            CampaignJournal.Write(data);
            FlightHistory.Write(data);
            return EncodeHistory(raw, previous);
        }

        internal static byte[] EncodeHistory(MemoryStream raw, byte[] previous)
        {
            int length = (int)raw.Length - sizeof(int);
            if (length > MaxArchive) throw new InvalidOperationException("Campaign history is too large.");
            if (length >= 128 * 1024 && !missingDeflate)
            {
                try { return CompressHistory(raw, length, previous); }
                catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
                {
                    // Some Unity builds ship without MonoPosixHelper. Keep
                    // the existing zero marker and avoid retrying every second.
                    missingDeflate = true;
                }
            }
            // SetSnapshot also checks the total with fleet and mod data.
            if (raw.Length > Protocol.MaxWorld / 2)
                throw new InvalidOperationException("Campaign history requires compression on this host.");
            return Session.Freeze(raw, previous);
        }

        static byte[] CompressHistory(MemoryStream raw, int length, byte[] previous)
        {
            using (var packed = new MemoryStream())
            using (var writer = new BinaryWriter(packed))
            {
                writer.Write(length);
                using (var zip = new DeflateStream(packed, CompressionMode.Compress, true))
                    zip.Write(raw.GetBuffer(), sizeof(int), length);
                return Session.Freeze(packed, previous);
            }
        }

        // FleetOperations already captured the full fleet after its resource prefix.
        // Publish a standalone immutable array only when a component changes.
        internal static byte[] Capture(byte[] state, int fleetOffset, byte[] mods, byte[] history)
        {
            int size = state.Length - fleetOffset;
            var snapshot = new byte[checked(size + sizeof(int) + mods.Length + history.Length)];
            using (var w = new BinaryWriter(new MemoryStream(snapshot)))
            {
                w.Write(state, fleetOffset, size);
                w.Write(mods.Length);
                w.Write(mods);
                w.Write(history);
            }
            return snapshot;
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
