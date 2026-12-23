using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace CoopPlay
{
    // Pumped on the game thread. Each tick does bounded, nonblocking socket work.
    internal sealed class Session : IDisposable
    {
        const string Version = "CoopPlay1";
        const int Timeout = 10;
        readonly byte[] ticket;
        readonly byte[] input;
        Socket listener, peer;
        IAsyncResult connecting;
        int received, sent;
        byte[] output;
        float deadline, nextUpdate;
        Request pending;

        public readonly bool Hosting;
        public string Invite { get; private set; }
        public bool Connected { get; private set; }
        public Board Latest { get; private set; }

        Session(bool hosting, byte[] ticket)
        {
            Hosting = hosting;
            this.ticket = ticket;
            input = new byte[hosting ? ticket.Length + 2 : 65537];
        }

        static IPEndPoint Endpoint(string address, int port)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(address, out ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
                ip.Equals(IPAddress.Any) || port < 1 || port > 65535)
                throw new ArgumentException("Choose a specific IPv4 address and port 1-65535.");
            return new IPEndPoint(ip, port);
        }

        public static Session Host(string address, int port)
        {
            var endpoint = Endpoint(address, port);
            var key = new byte[16];
            RandomNumberGenerator.Create().GetBytes(key);
            var session = new Session(true, key);
            session.listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                session.listener.Bind(endpoint);
                session.listener.Listen(1);
                session.listener.Blocking = false;
                session.Invite = Version + " " + endpoint.Address + " " + port + " " + Convert.ToBase64String(key);
                return session;
            }
            catch { session.Dispose(); throw; }
        }

        public static Session Join(string invite, float now)
        {
            var fields = (invite ?? "").Trim().Split(' ');
            int port;
            if (fields.Length != 4 || fields[0] != Version || !int.TryParse(fields[2], out port) ||
                fields[3].Length != 24)
                throw new FormatException("Copy a CoopPlay invite first.");
            byte[] key = Convert.FromBase64String(fields[3]);
            if (key.Length != 16) throw new FormatException("Invalid invite.");
            var endpoint = Endpoint(fields[1], port);
            var session = new Session(false, key);
            session.peer = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                session.deadline = now + Timeout;
                session.connecting = session.peer.BeginConnect(endpoint, null, null);
                return session;
            }
            catch { session.Dispose(); throw; }
        }

        public void Send(Order order, int roomId)
        {
            if (!Hosting && Connected && !Latest.Paused)
                pending = new Request { Order = order, RoomId = roomId };
        }

        public void Tick(float now, Func<Request, Board> update)
        {
            if (listener != null && peer == null)
            {
                if (!listener.Poll(0, SelectMode.SelectRead)) return;
                peer = listener.Accept();
                peer.Blocking = false;
                peer.NoDelay = true;
                deadline = now + 4;
            }

            if (listener != null)
            {
                // Reject failed handshakes without ending the host's invitation.
                try
                {
                    if (now > deadline) throw new IOException();
                    var key = Receive(ticket.Length);
                    if (key == null) return;
                    int diff = 0;
                    for (int i = 0; i < key.Length; i++) diff |= key[i] ^ ticket[i];
                    if (diff != 0) throw new IOException();
                }
                catch (Exception ex) when (ex is SocketException || ex is IOException || ex is InvalidDataException)
                {
                    peer.Close();
                    peer = null;
                    received = 0;
                    return;
                }
                listener.Close();
                listener = null;
                Connected = true;
                deadline = now + Timeout;
                Publish(now, update, new Request());
            }

            if (now > deadline) throw new IOException("Connection timed out.");
            if (connecting != null)
            {
                if (!connecting.IsCompleted) return;
                peer.EndConnect(connecting);
                connecting = null;
                peer.Blocking = false;
                peer.NoDelay = true;
                Queue(ticket);
            }
            if (output != null)
            {
                SocketError error;
                int n = peer.Send(output, sent, output.Length - sent, SocketFlags.None, out error);
                if (error == SocketError.WouldBlock) return;
                if (error != SocketError.Success) throw new SocketException((int)error);
                sent += n;
                if (sent == output.Length) output = null;
                return;
            }

            if (Hosting && now < nextUpdate) return;
            byte[] packet = Receive(Hosting ? 5 : 0);
            if (packet == null) return;
            deadline = now + Timeout;
            if (Hosting) Publish(now, update, Protocol.ReadOrder(packet));
            else
            {
                Latest = Protocol.Decode(packet);
                Connected = true;
                Queue(Protocol.Encode(Latest.Paused ? new Request() : pending));
                pending = new Request();
            }
        }

        void Publish(float now, Func<Request, Board> update, Request order)
        {
            Latest = update(order);
            Queue(Protocol.Encode(Latest));
            nextUpdate = now + 0.2f;
        }

        void Queue(byte[] data)
        {
            if (data.Length > ushort.MaxValue) throw new InvalidDataException("Board exceeds packet limit.");
            output = new byte[data.Length + 2];
            output[0] = (byte)data.Length;
            output[1] = (byte)(data.Length >> 8);
            Buffer.BlockCopy(data, 0, output, 2, data.Length);
            sent = 0;
        }

        // Read exactly one length-prefixed frame, retaining partial TCP reads across ticks.
        byte[] Receive(int required)
        {
            if (received < 2 && !ReadTo(2)) return null;
            int size = input[0] | (input[1] << 8);
            if (size == 0 || (required != 0 && size != required))
                throw new InvalidDataException("Unexpected packet length.");
            if (!ReadTo(size + 2)) return null;
            var data = new byte[size];
            Buffer.BlockCopy(input, 2, data, 0, size);
            received = 0;
            return data;
        }

        bool ReadTo(int end)
        {
            SocketError error;
            int n = peer.Receive(input, received, end - received, SocketFlags.None, out error);
            if (error == SocketError.WouldBlock) return false;
            if (error != SocketError.Success) throw new SocketException((int)error);
            if (n == 0) throw new IOException("Peer disconnected.");
            received += n;
            return received == end;
        }

        public void Dispose()
        {
            if (listener != null) listener.Close();
            if (peer != null) peer.Close();
            Connected = false;
        }
    }
}
