using System;
using System.Collections.Generic;
using System.IO;

namespace CoopPlay
{
    // The adapter only exposes authenticated lobby members and a single
    // EOS reliable-ordered channel. No endpoints or IP addresses cross this API.
    internal interface IRelay : IDisposable
    {
        IntPtr Owner { get; }
        bool Tick();
        bool Send(IntPtr peer, byte[] packet, int length);
        int Receive(out IntPtr peer, byte[] packet);
        void Close(IntPtr peer);
    }

    internal interface ILobbyMembers
    {
        IntPtr Local { get; }
        string Member(IntPtr peer);
        bool Present(string identity);
    }

    internal sealed class RelayTransport : ITransport
    {
        const int Header = 8, PacketSize = 1100;
        internal const int MaxQueuedFragments = 2 * Protocol.MaxPacket / (PacketSize - Header);
        readonly IRelay relay;
        bool host;
        string owner;
        internal string Owner => owner;
        internal bool Present(string identity) => relay is ILobbyMembers lobby && lobby.Present(identity);
        internal string Local => relay is ILobbyMembers lobby ? lobby.Member(lobby.Local) : null;
        internal string Identity(ILink link)
        {
            if (!(link is StreamLink stream)) return null;
            return relay is ILobbyMembers lobby ? lobby.Member(stream.Member) : stream.Member.ToString();
        }
        readonly float deadline;
        readonly byte[] packet = new byte[PacketSize];
        readonly Dictionary<IntPtr, StreamLink> links = new Dictionary<IntPtr, StreamLink>();
        readonly Queue<StreamLink> incoming = new Queue<StreamLink>();
        public bool Ready { get; private set; }

        public RelayTransport(bool host, IRelay relay, float now)
        {
            this.host = host;
            this.relay = relay;
            deadline = now + 45;
        }

        public void Poll(float now)
        {
            Ready = relay.Tick();
            if (!Ready)
            {
                if (now > deadline) throw new IOException("EOS lobby timed out.");
                return;
            }
            if (relay is ILobbyMembers lobby)
            {
                string current = lobby.Member(relay.Owner);
                if (string.IsNullOrEmpty(current) || string.IsNullOrEmpty(Local))
                    throw new IOException("Missing authenticated EOS owner.");
                if (current != owner)
                {
                    foreach (var link in links.Values) link.Failed = true;
                    incoming.Clear();
                    links.Clear();
                    owner = current;
                    host = owner == Local;
                }
            }
            for (int i = 0; i < 512; i++)
            {
                int size = relay.Receive(out var peer, packet);
                if (size == 0) break;
                if (peer == IntPtr.Zero || !host && peer != relay.Owner) continue;
                links.TryGetValue(peer, out var link);
                if (size < Header || size > PacketSize)
                {
                    if (link != null) link.Failed = true;
                    continue;
                }
                int generation = BitConverter.ToInt32(packet, 0);
                int sequence = BitConverter.ToInt32(packet, 4);
                if (host && size == Header && sequence == 0)
                {
                    if (link != null && link.Generation == generation) continue;
                    if (incoming.Count >= 4 || link == null && links.Count >= 3) continue;
                    if (link != null) link.Failed = true;
                    incoming.Enqueue(links[peer] = new StreamLink(this, peer, generation));
                }
                else if (link != null && link.Generation == generation) link.Append(sequence, packet, size);
            }
        }

        public ILink Accept() => incoming.Count == 0 ? null : incoming.Dequeue();

        public ILink Connect()
        {
            if (host || !Ready || relay.Owner == IntPtr.Zero) throw new IOException("No EOS host.");
            int generation = BitConverter.ToInt32(Protocol.Nonce(), 0);
            var hello = new byte[Header];
            BitConverter.GetBytes(generation).CopyTo(hello, 0);
            if (!relay.Send(relay.Owner, hello, Header)) throw new IOException("EOS relay unavailable.");
            return links[relay.Owner] = new StreamLink(this, relay.Owner, generation);
        }

        public void Dispose() => relay.Dispose();

        // One generation per login prevents queued fragments from a previous
        // connection being spliced into a fresh challenge or snapshot.
        sealed class StreamLink : ILink
        {
            readonly RelayTransport transport;
            readonly IntPtr peer;
            internal IntPtr Member => peer;
            readonly byte[] output = new byte[PacketSize];
            struct Fragment
            {
                public byte[] Data;
                public int Length;
            }
            // The receive buffer belongs to Poll. Keep a small pool per link
            // and only recycle a fragment after its final byte is consumed.
            readonly Queue<Fragment> queue = new Queue<Fragment>();
            readonly Stack<byte[]> free = new Stack<byte[]>();
            int sent, received, offset, queued;
            public readonly int Generation;
            public bool Failed;

            public StreamLink(RelayTransport transport, IntPtr peer, int generation)
            {
                this.transport = transport;
                this.peer = peer;
                Generation = generation;
                BitConverter.GetBytes(generation).CopyTo(output, 0);
            }

            public bool Connected => !Failed ? true : throw new IOException("EOS relay disconnected.");

            public void Append(int sequence, byte[] packet, int length)
            {
                if (Failed || sequence != ++received || length <= Header ||
                    queued + length > 2 * Protocol.MaxPacket || queue.Count >= MaxQueuedFragments)
                {
                    Failed = true;
                    return;
                }
                int count = length - Header;
                var copy = free.Count == 0 ? new byte[PacketSize - Header] : free.Pop();
                Buffer.BlockCopy(packet, Header, copy, 0, count);
                queue.Enqueue(new Fragment { Data = copy, Length = count });
                queued += count;
            }

            public int Send(byte[] data, int start, int length)
            {
                int written = 0;
                for (int i = 0; i < 32 && written < length; i++)
                {
                    int count = Math.Min(PacketSize - Header, length - written);
                    int sequence = sent + 1;
                    output[4] = (byte)sequence;
                    output[5] = (byte)(sequence >> 8);
                    output[6] = (byte)(sequence >> 16);
                    output[7] = (byte)(sequence >> 24);
                    Buffer.BlockCopy(data, start + written, output, Header, count);
                    if (!transport.relay.Send(peer, output, Header + count)) break;
                    sent++;
                    written += count;
                }
                return written;
            }

            public int Receive(byte[] data, int start, int length)
            {
                int copied = 0;
                while (queue.Count != 0 && copied < length)
                {
                    var chunk = queue.Peek();
                    int count = Math.Min(length - copied, chunk.Length - offset);
                    Buffer.BlockCopy(chunk.Data, offset, data, start + copied, count);
                    offset += count;
                    copied += count;
                    queued -= count;
                    if (offset == chunk.Length)
                    {
                        queue.Dequeue();
                        offset = 0;
                        if (free.Count < 32) free.Push(chunk.Data);
                    }
                }
                return copied;
            }

            public void Dispose()
            {
                if (!transport.links.TryGetValue(peer, out var existing) || existing != this) return;
                transport.links.Remove(peer);
                transport.relay.Close(peer);
            }
        }
    }
}
