using System;
using System.Net;
using System.Net.Sockets;

namespace CoopPlay
{
    // Non-blocking byte streams. Zero bytes means back pressure, EOF is an error.
    internal interface ILink : IDisposable
    {
        bool Connected { get; }
        int Send(byte[] data, int offset, int length);
        int Receive(byte[] data, int offset, int length);
    }

    internal interface ITransport : IDisposable
    {
        bool Ready { get; }
        void Poll(float now);
        ILink Accept();
        ILink Connect();
    }

    internal sealed class LanTransport : ITransport
    {
        readonly IPEndPoint target;
        readonly Socket listener;
        static Socket NewSocket() => new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        public LanTransport(bool host, string address, int port)
        {
            if (!IPAddress.TryParse(address.Trim(), out var ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
                ip.Equals(IPAddress.Any) || port < 1 || port > 65535)
                throw new ArgumentException("Use a specific IPv4 address and port 1-65535.");
            target = new IPEndPoint(ip, port);
            if (!host) return;
            listener = NewSocket();
            try
            {
                listener.Bind(target);
                listener.Listen(4);
                listener.Blocking = false;
            }
            catch { Dispose(); throw; }
        }

        public bool Ready => true;
        public void Poll(float now) { }
        public ILink Connect() => new LanLink(NewSocket(), target);
        public ILink Accept() => listener.Poll(0, SelectMode.SelectRead) ? new LanLink(listener.Accept(), null) : null;
        public void Dispose() => listener?.Close();
    }

    internal sealed class LanLink : ILink
    {
        internal readonly Socket Socket;
        IAsyncResult connecting;

        public LanLink(Socket socket, IPEndPoint target)
        {
            Socket = socket;
            try
            {
                socket.NoDelay = true;
                if (target != null) connecting = socket.BeginConnect(target, null, null);
                else socket.Blocking = false;
            }
            catch { Dispose(); throw; }
        }

        public bool Connected
        {
            get
            {
                if (connecting == null) return true;
                if (!connecting.IsCompleted) return false;
                Socket.EndConnect(connecting);
                Socket.Blocking = false;
                connecting = null;
                return true;
            }
        }

        static int Check(int count, SocketError error)
        {
            if (error == SocketError.WouldBlock) return 0;
            if (error != SocketError.Success) throw new SocketException((int)error);
            if (count == 0) throw new System.IO.IOException("Disconnected.");
            return count;
        }

        public int Send(byte[] data, int offset, int length) =>
            Check(Socket.Send(data, offset, length, SocketFlags.None, out var error), error);
        public int Receive(byte[] data, int offset, int length) =>
            Check(Socket.Receive(data, offset, length, SocketFlags.None, out var error), error);
        public void Dispose() => Socket.Close();
    }
}
