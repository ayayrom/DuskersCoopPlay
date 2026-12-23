using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace CoopPlay
{
    internal enum Packet : byte { Challenge, Login, Rejected, Lobby, World, Input }

    internal static class Protocol
    {
        public const int Version = 2;
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        public static void Text(this BinaryWriter writer, string value)
        {
            byte[] bytes = Utf8.GetBytes(value ?? "");
            if (bytes.Length > 255) throw new InvalidDataException("Text too long.");
            writer.Write((byte)bytes.Length);
            writer.Write(bytes);
        }

        public static string Text(this BinaryReader reader)
        {
            int size = reader.ReadByte();
            byte[] bytes = reader.ReadBytes(size);
            if (bytes.Length != size) throw new EndOfStreamException();
            return Utf8.GetString(bytes);
        }

        public static string Name(string name)
        {
            name = name.Trim();
            if (name.Length == 0 || name.Length > 20 || name.IndexOfAny(new[] {'<','>','\n','\r','\0'}) >= 0)
                throw new InvalidDataException("Enter a player name (1-20 characters).");
            return name;
        }

        public static byte[] Proof(string password, byte[] challenge, string name)
        {
            if (challenge.Length != 32) throw new InvalidDataException("Invalid challenge.");
            byte[] user = Utf8.GetBytes(name);
            byte[] data = new byte[32 + user.Length];
            challenge.CopyTo(data, 0);
            user.CopyTo(data, 32);
            using (var mac = new HMACSHA256(Utf8.GetBytes(password))) return mac.ComputeHash(data);
        }

        public static bool Matches(byte[] expected, byte[] actual)
        {
            if (actual.Length != expected.Length) return false;
            int diff = 0;
            for (int i = 0; i < actual.Length; i++) diff |= expected[i] ^ actual[i];
            return diff == 0;
        }
    }

    // Bounded nonblocking frames. No socket operation waits for another player's game loop.
    internal sealed class Peer : IDisposable
    {
        readonly Socket socket;
        readonly byte[] input;
        IAsyncResult connect;
        int received, sent;
        byte[] output;
        public bool Busy => output != null || connect != null;
        public float Deadline, NextWrite;
        public byte[] Challenge;
        public string Name;
        public bool Rejected;
        public bool AwaitingReply;
        public int Slot;
        public PilotInput Controls;
        public float LastInput;

        public Peer(Socket socket, float now, IPEndPoint target = null)
        {
            this.socket = socket;
            input = new byte[target == null ? 512 : 65537];
            Deadline = now + 10;
            try
            {
                socket.NoDelay = true;
                if (target != null) connect = socket.BeginConnect(target, null, null);
                else socket.Blocking = false;
            }
            catch { socket.Close(); throw; }
        }

        public void Write(Packet type, Action<BinaryWriter> payload)
        {
            if (Busy) throw new InvalidOperationException("Send already in progress.");
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer))
            {
                writer.Write((ushort)0);
                writer.Write((byte)type);
                payload(writer);
                if (buffer.Length > 65537) throw new InvalidDataException("Session packet too large.");
                buffer.Position = 0;
                writer.Write((ushort)(buffer.Length - 2));
                output = buffer.ToArray();
                sent = 0;
            }
        }

        public void Pump(float now, Action<Packet, BinaryReader> handle)
        {
            if (now > Deadline) throw new IOException("Connection timed out.");
            if (connect != null)
            {
                if (!connect.IsCompleted) return;
                socket.EndConnect(connect);
                socket.Blocking = false;
                connect = null;
            }
            if (output != null)
            {
                SocketError error;
                int count = socket.Send(output, sent, output.Length - sent, SocketFlags.None, out error);
                if (error == SocketError.WouldBlock) return;
                if (error != SocketError.Success) throw new SocketException((int)error);
                sent += count;
                if (sent < output.Length) return;
                output = null;
                if (Rejected) throw new IOException("Login refused.");
            }
            if (received < 2 && !ReadTo(2)) return;
            int end = 2 + (input[0] | input[1] << 8);
            if (end <= 2 || end > input.Length) throw new InvalidDataException("Invalid packet size.");
            if (!ReadTo(end)) return;
            received = 0;
            using (var reader = new BinaryReader(new MemoryStream(input, 2, end - 2, false)))
            {
                handle((Packet)reader.ReadByte(), reader);
                if (reader.BaseStream.Position != reader.BaseStream.Length)
                    throw new InvalidDataException("Unexpected packet data.");
            }
            Deadline = now + 45; // Both games can stop pumping while Unity loads a scene.
        }

        bool ReadTo(int end)
        {
            SocketError error;
            int count = socket.Receive(input, received, end - received, SocketFlags.None, out error);
            if (error == SocketError.WouldBlock) return false;
            if (error != SocketError.Success) throw new SocketException((int)error);
            if (count == 0) throw new IOException("Disconnected.");
            received += count;
            return received == end;
        }

        public void Dispose() => socket.Close();
    }

    internal struct PilotInput
    {
        public int Ship, Drone, Buttons;
        public Order Command;
        public int Target;
        public void Write(BinaryWriter w)
        {
            w.Write(Ship);
            w.Write((byte)Drone);
            w.Write((byte)Buttons);
            w.Write((byte)Command);
            w.Write(Target);
        }
        public static PilotInput Read(BinaryReader r)
        {
            var value = new PilotInput { Ship = r.ReadInt32(), Drone = r.ReadByte(), Buttons = r.ReadByte() };
            value.Command = (Order)r.ReadByte();
            value.Target = r.ReadInt32();
            if (value.Drone > 4 || value.Buttons > 15 || value.Command > Order.Close)
                throw new InvalidDataException("Invalid controls.");
            return value;
        }
    }

    internal enum Order : byte { None, Navigate, Stop, GeneratorOn, GeneratorOff, Open, Close }
}
