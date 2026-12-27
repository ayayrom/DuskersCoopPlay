using System;
using System.IO;

namespace CoopPlay
{
    // Private request/reply stream between Mono and the x64 SDK process.
    // Positive peer numbers are scoped to one process. Empty frames mean close.
    internal readonly struct EosPipe
    {
        public const int Version = 0x43500002, Batch = 128, PacketSize = 1100;
        public readonly int Peer;
        public readonly ArraySegment<byte> Data;

        public EosPipe(int peer, byte[] data) : this(peer, data, data.Length) { }

        public EosPipe(int peer, byte[] data, int size)
        {
            Peer = peer;
            Data = new ArraySegment<byte>(data, 0, size);
        }

        public void Write(BinaryWriter writer)
        {
            writer.Write(Peer);
            writer.Write(Data.Count);
            writer.Write(Data.Array, Data.Offset, Data.Count);
        }

        public static EosPipe Read(BinaryReader reader, byte[] buffer = null)
        {
            int peer = reader.ReadInt32(), size = reader.ReadInt32();
            if (peer <= 0 || size < 0 || size > PacketSize) throw new IOException("Invalid EOS frame.");
            var data = buffer ?? new byte[size];
            for (int read = 0; read < size;)
            {
                int count = reader.Read(data, read, size - read);
                if (count == 0) throw new EndOfStreamException();
                read += count;
            }
            return new EosPipe(peer, data, size);
        }
    }
}
