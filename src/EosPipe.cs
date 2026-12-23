using System;
using System.IO;

namespace CoopPlay
{
    // Private request/reply stream between Mono and the x64 SDK process.
    // Positive peer numbers are scoped to one process. Empty frames mean close.
    internal sealed class EosPipe
    {
        public const int Version = 0x43500002, Batch = 128, PacketSize = 1100;
        public readonly int Peer;
        public readonly byte[] Data;

        public EosPipe(int peer, byte[] data)
        {
            Peer = peer;
            Data = data;
        }

        public void Write(BinaryWriter writer)
        {
            writer.Write(Peer);
            writer.Write(Data.Length);
            writer.Write(Data);
        }

        public static EosPipe Read(BinaryReader reader)
        {
            int peer = reader.ReadInt32(), size = reader.ReadInt32();
            if (peer <= 0 || size < 0 || size > PacketSize) throw new IOException("Invalid EOS frame.");
            byte[] data = reader.ReadBytes(size);
            if (data.Length != size) throw new EndOfStreamException();
            return new EosPipe(peer, data);
        }
    }
}
