using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace CoopPlay
{
    internal sealed class Session : IDisposable
    {
        readonly string player, password;
        readonly List<Peer> peers = new List<Peer>();
        Socket listener;
        public readonly bool Hosting;
        public readonly string[] Players = new string[4];
        public int Slot { get; private set; }
        public int Seed { get; private set; }
        public bool Started => Seed != 0;
        public bool Locked { get; private set; }
        public bool Joined => Players[0] != null;
        public int Count => Array.FindAll(Players, name => name != null).Length;

        public Session(bool host, string address, int port, string player, string password, float now)
        {
            Hosting = host;
            this.player = Protocol.Name(player);
            this.password = password;
            IPAddress ip;
            if (!IPAddress.TryParse(address.Trim(), out ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
                ip.Equals(IPAddress.Any) || port < 1 || port > 65535)
                throw new ArgumentException("Use a specific IPv4 address and port 1-65535.");
            var target = new IPEndPoint(ip, port);
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            if (!host)
            {
                peers.Add(new Peer(socket, now, target));
                return;
            }
            try
            {
                listener = socket;
                listener.Bind(target);
                listener.Listen(4);
                listener.Blocking = false;
                Players[0] = this.player;
                Locked = password.Length > 0;
            }
            catch { Dispose(); throw; }
        }

        public void Start(int seed)
        {
            if (!Hosting || Started || seed <= 0) throw new InvalidOperationException("Only the host can start.");
            listener.Close();
            listener = null;
            Seed = seed;
            foreach (var peer in peers) peer.NextWrite = 0;
        }

        void Accept(float now)
        {
            if (listener == null || peers.Count >= 8 || !listener.Poll(0, SelectMode.SelectRead)) return;
            var peer = new Peer(listener.Accept(), now);
            peers.Add(peer);
            peer.Challenge = new byte[32];
            RandomNumberGenerator.Create().GetBytes(peer.Challenge);
            peer.Write(Packet.Challenge, w => { w.Write(Protocol.Version); w.Write(peer.Challenge); });
        }

        void ReceiveGuest(Peer p, Packet type, BinaryReader r, float now)
        {
            if (type == Packet.Login && p.Name == null && !Started)
            {
                string name = Protocol.Name(r.Text());
                byte[] expected = Protocol.Proof(password, p.Challenge, name);
                bool matches = Protocol.Matches(expected, r.ReadBytes(32));
                int free = Array.IndexOf(Players, null);
                if (!matches || free < 0)
                {
                    p.Rejected = true;
                    p.Write(Packet.Rejected, w => w.Text(matches ? "Lobby full." : "Incorrect password."));
                    return;
                }
                p.Slot = free;
                Players[free] = p.Name = name;
                return;
            }
            if (type != Packet.Input || p.Name == null) throw new InvalidDataException("Expected player input.");
            p.Controls = PilotInput.Read(r);
            p.AwaitingReply = false;
            p.LastInput = now;
        }

        void ReceiveHost(Peer p, Packet type, BinaryReader r, Action<BinaryReader> receive)
        {
            if (type == Packet.Rejected) throw new IOException(r.Text());
            if (type == Packet.Challenge && p.Challenge == null)
            {
                if (r.ReadInt32() != Protocol.Version) throw new IOException("Different CoopPlay versions.");
                p.Challenge = r.ReadBytes(32);
                byte[] proof = Protocol.Proof(password, p.Challenge, player);
                p.Write(Packet.Login, w => { w.Text(player); w.Write(proof); });
                return;
            }
            if (p.Challenge == null || (type != Packet.Lobby && type != Packet.World))
                throw new InvalidDataException("Unexpected lobby message.");
            Slot = r.ReadByte();
            Locked = r.ReadBoolean();
            for (int i = 0; i < Players.Length; i++)
            {
                string name = r.Text();
                Players[i] = name.Length == 0 ? null : Protocol.Name(name);
            }
            if (!Joined || Slot < 1 || Slot >= Players.Length || Players[Slot] != player)
                throw new InvalidDataException("Invalid player slot.");
            if (type == Packet.World)
            {
                int seed = r.ReadInt32();
                if (seed <= 0 || (Started && seed != Seed)) throw new InvalidDataException("Invalid game seed.");
                Seed = seed;
                receive(r);
            }
            else if (Started) throw new InvalidDataException("Game already started.");
        }

        public void Tick(float now, Func<PilotInput> controls, Action<BinaryWriter> publish, Action<BinaryReader> receive)
        {
            Accept(now);
            for (int i = peers.Count - 1; i >= 0; i--)
            {
                var p = peers[i];
                try
                {
                    p.Pump(now, (type, r) =>
                    {
                        if (Hosting) ReceiveGuest(p, type, r, now);
                        else
                        {
                            ReceiveHost(p, type, r, receive);
                            if (Joined) p.Write(Packet.Input, controls().Write);
                        }
                    });
                    if (p.Busy || now < p.NextWrite) continue;
                    if (Hosting && p.Name != null && !p.AwaitingReply)
                    {
                        p.Write(Started ? Packet.World : Packet.Lobby, w =>
                        {
                            w.Write((byte)p.Slot);
                            w.Write(Locked);
                            foreach (string name in Players) w.Text(name);
                            if (Started) { w.Write(Seed); publish(w); }
                        });
                        p.AwaitingReply = true;
                    }
                    p.NextWrite = now + (Started ? 0.05f : 0.25f);
                }
                catch (Exception e) when (Hosting && (e is IOException || e is SocketException ||
                    e is InvalidDataException || e is System.Text.DecoderFallbackException))
                {
                    if (p.Name != null) Players[p.Slot] = null;
                    peers.RemoveAt(i);
                    p.Dispose();
                }
            }
        }

        public void ApplyInputs(float now, Action<PilotInput> apply)
        {
            int taken = 0;
            foreach (var p in peers)
            {
                var input = p.Controls;
                p.Controls.Command = Order.None;
                if (p.Name == null || (input.Buttons == 0 && input.Command == Order.None) || now - p.LastInput > 0.25f) continue;
                int bit = 1 << input.Drone;
                if (input.Command != Order.None || (taken & bit) == 0) apply(input);
                taken |= bit;
            }
        }

        public void Dispose()
        {
            listener?.Close();
            foreach (var peer in peers) peer.Dispose();
            peers.Clear();
        }
    }
}
