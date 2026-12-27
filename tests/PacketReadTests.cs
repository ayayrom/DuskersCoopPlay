using CoopPlay;

static class PacketReadTests
{
    sealed class Link(byte[] bytes, int chunk) : ILink
    {
        int offset;
        public int Reads;
        public bool Connected => true;
        public int Send(byte[] data, int start, int length) => throw new NotSupportedException();
        public int Receive(byte[] data, int start, int length)
        {
            if (length <= 0) throw new Exception("Empty receive request");
            int count = Math.Min(Math.Min(chunk, length), bytes.Length - offset);
            Buffer.BlockCopy(bytes, offset, data, start, count);
            offset += count;
            if (count > 0) Reads++;
            return count;
        }
        public void Dispose() { }
    }

    public static void Run()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var sizes = Enumerable.Repeat(1, 18).Concat(new[] { 0, 507, 512, 65536, 3, 2048 }).ToArray();
        for (int i = 0; i < sizes.Length; i++)
        {
            writer.Write(sizes[i] + 1);
            writer.Write((byte)Packet.World);
            writer.Write(Enumerable.Repeat((byte)i, sizes[i]).ToArray());
        }
        foreach (int chunk in new[] { 1, 3, 5, 7, 511, 1024, int.MaxValue })
        {
            var link = new Link(stream.ToArray(), chunk);
            using var peer = new Peer(link, 0, true);
            int packets = 0;
            void Handle(Peer sender, Packet type, BinaryReader r, Action<BinaryReader> receive)
            {
                int id = packets++;
                if (type != Packet.World || r.BaseStream.Length != sizes[id] + 1 ||
                    !r.ReadBytes(sizes[id]).SequenceEqual(Enumerable.Repeat((byte)id, sizes[id])))
                    throw new Exception("Packet crossed a frame boundary");
            }
            peer.Pump(0, Handle, null);
            if (chunk == int.MaxValue && (packets != 16 || link.Reads != 1))
                throw new Exception("Expected one read and the existing 16-packet dispatch limit");
            for (int i = 0; i < stream.Length && packets < sizes.Length; i++) peer.Pump(0, Handle, null);
            if (packets != sizes.Length || peer.BytesReceived != stream.Length)
                throw new Exception("Lost a buffered packet at chunk " + chunk);
        }

        // A short payload cannot borrow bytes from a following packet.
        using (var peer = new Peer(new Link(stream.ToArray(), 512), 0))
        {
            try
            {
                peer.Pump(0, (_, _, reader, _) => reader.ReadInt32(), null);
                throw new Exception("Overread adjacent packet");
            }
            catch (EndOfStreamException) { }
        }
        // Admission narrows the input limit even for a header already buffered.
        using (var peer = new Peer(new Link([1, 0, 0, 0, (byte)Packet.Login, 1, 8, 0, 0], 512), 0))
        {
            try
            {
                peer.Pump(0, (p, _, _, _) => p.Name = "Ada", null);
                throw new Exception("Oversized input survived admission");
            }
            catch (InvalidDataException) { }
        }
        Console.WriteLine("Fragmented and coalesced reads, packet budgets and frame boundaries passed.");
    }
}
