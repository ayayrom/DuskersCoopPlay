using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace CoopPlay
{
    internal enum Packet : byte { Challenge, Login, Rejected, Welcome, Lobby, World, Input }

    internal static class Protocol
    {
        public const int Version = 8;
        public const int MaxWorld = 1024 * 1024;
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        public static int Range(this BinaryReader reader, int min, int max = int.MaxValue)
        {
            int value = reader.ReadInt32();
            if (value < min || value > max) throw new InvalidDataException("Invalid integer value.");
            return value;
        }

        public static void Size(this BinaryWriter writer, int count, int max)
        {
            if (count < 0 || count > max) throw new InvalidOperationException("World exceeds network limits.");
            writer.Write(checked((ushort)count));
        }

        public static int Size(this BinaryReader reader, int max)
        {
            int count = reader.ReadUInt16();
            if (count > max) throw new InvalidDataException("Invalid object count.");
            return count;
        }

        public static T Kind<T>(this BinaryReader reader) where T : struct
        {
            int n = reader.ReadInt32();
            if (!Enum.IsDefined(typeof(T), n)) throw new InvalidDataException("Invalid " + typeof(T).Name + ".");
            return (T)(object)n;
        }

        public static float Real(this BinaryReader reader, float min = -100000, float max = 100000)
        {
            float value = reader.ReadSingle();
            if (!(value >= min && value <= max)) throw new InvalidDataException("Invalid numeric value.");
            return value;
        }

        public static string GameName(this BinaryReader reader, int max = 100)
        {
            string name = reader.Text();
            if (name.Length > max || name.IndexOfAny(new[] { '|', '=', ':', '<', '>', '\n', '\r', '\0' }) >= 0)
                throw new InvalidDataException("Invalid gameplay name.");
            return name;
        }

        public static string Line(string message)
        {
            var result = new StringBuilder();
            bool tag = false;
            foreach (char c in message ?? "")
            {
                if (c == '\r' || c == '\n') break;
                if (c == '<') tag = true;
                if (!tag && !char.IsControl(c) && !char.IsSurrogate(c)) result.Append(c);
                if (c == '>') tag = false;
                if (result.Length >= 84) break;
            }
            return result.ToString().TrimEnd();
        }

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

        public static void Display(this BinaryWriter writer, string text)
        {
            var bytes = Utf8.GetBytes(text ?? "");
            writer.Size(bytes.Length, 32768);
            writer.Write(bytes);
        }

        // For the native log window only. Never pass these strings to a command parser or save API.
        public static string Display(this BinaryReader reader)
        {
            int length = reader.Size(32768);
            var bytes = reader.ReadBytes(length);
            if (bytes.Length != length) throw new EndOfStreamException();
            string value = Utf8.GetString(bytes);
            if (value.IndexOf('\0') >= 0) throw new InvalidDataException("Invalid display text.");
            return value;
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
            return Proof(Utf8.GetBytes(password), challenge, name);
        }

        public static byte[] Proof(byte[] key, byte[] challenge, string name)
        {
            if (challenge.Length != 32) throw new InvalidDataException("Invalid challenge.");
            byte[] user = Utf8.GetBytes(name);
            byte[] data = new byte[32 + user.Length];
            challenge.CopyTo(data, 0);
            user.CopyTo(data, 32);
            using (var mac = new HMACSHA256(key)) return mac.ComputeHash(data);
        }

        public static byte[] Nonce()
        {
            var key = new byte[32];
            RandomNumberGenerator.Create().GetBytes(key);
            return key;
        }

        public static bool Matches(byte[] expected, byte[] actual)
        {
            if (actual.Length != expected.Length) return false;
            int diff = 0;
            for (int i = 0; i < actual.Length; i++) diff |= expected[i] ^ actual[i];
            return diff == 0;
        }
    }

    // Independent send and receive streams. Never wait on the game thread or let a
    // slow receiver accumulate an unbounded backlog of obsolete world positions.
    internal sealed class Peer : IDisposable
    {
        readonly Socket socket;
        readonly int limit;
        byte[] input = new byte[512];
        IAsyncResult connect;
        int received, sent;
        byte[] output;
        public bool Busy => output != null || connect != null;
        public float Deadline;
        public byte[] Challenge;
        public string Name;
        public bool Rejected, Welcomed, Full;
        public int Slot;
        public int SentEvent, Snapshot;
        public long BytesSent, BytesReceived;

        public Peer(Socket socket, float now, IPEndPoint target = null)
        {
            this.socket = socket;
            limit = target == null ? 508 : Protocol.MaxWorld;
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
                writer.Write(0);
                writer.Write((byte)type);
                payload(writer);
                if (buffer.Length > Protocol.MaxWorld + 4) throw new InvalidOperationException("Session packet too large.");
                buffer.Position = 0;
                writer.Write((int)buffer.Length - 4);
                output = buffer.ToArray();
                sent = 0;
            }
        }

        public void Flush()
        {
            if (output == null) return;
            SocketError error;
            int count = socket.Send(output, sent, output.Length - sent, SocketFlags.None, out error);
            if (error == SocketError.WouldBlock) return;
            if (error != SocketError.Success) throw new SocketException((int)error);
            sent += count;
            BytesSent += count;
            if (sent < output.Length) return;
            output = null;
            if (Rejected) throw new IOException("Login refused.");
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
            Flush();
            for (int i = 0; i < 16 && !Rejected; i++)
            {
                if (received < 4 && !ReadTo(4)) break;
                int size = input[0] | input[1] << 8 | input[2] << 16 | input[3] << 24;
                if (size < 1 || size > limit) throw new InvalidDataException("Invalid packet size.");
                if (size + 4 > input.Length) Array.Resize(ref input, Math.Min(limit + 4, (size + 4) * 2));
                if (!ReadTo(size + 4)) break;
                received = 0;
                using (var reader = new BinaryReader(new MemoryStream(input, 4, size, false)))
                {
                    handle((Packet)reader.ReadByte(), reader);
                    if (reader.BaseStream.Position != reader.BaseStream.Length)
                        throw new InvalidDataException("Unexpected packet data.");
                }
                Deadline = now + 90; // Scene loads can stop the Unity player loop.
                if (Busy) { Flush(); if (Busy) break; }
            }
        }

        bool ReadTo(int end)
        {
            SocketError error;
            int count = socket.Receive(input, received, end - received, SocketFlags.None, out error);
            if (error == SocketError.WouldBlock) return false;
            if (error != SocketError.Success) throw new SocketException((int)error);
            if (count == 0) throw new IOException("Disconnected.");
            received += count;
            BytesReceived += count;
            return received == end;
        }

        public void Dispose() => socket.Close();
    }

    internal struct PilotInput
    {
        public int Sequence, Epoch, Ship, Drone, Revision, Buttons;
        public PilotRequest Request;
        public Order Command;
        public int Target, OrderDrone, OrderRevision, TargetRevision, SourceSlot, TargetSlot;
        public Option Option;
        public bool RevisionCaptured;

        public bool NeedsDrone => Command != Order.None && Command != Order.Open && Command != Order.Close &&
            Command != Order.Dock && Command != Order.Survey && Command != Order.ShipScan && Command != Order.Defense;
        public void Write(BinaryWriter w)
        {
            w.Write(Sequence);
            w.Write(Epoch);
            w.Write(Ship);
            w.Write((byte)Request);
            w.Write((byte)Drone);
            w.Write(Revision);
            w.Write((byte)Buttons);
            w.Write((byte)Command);
            w.Write((byte)OrderDrone);
            w.Write(OrderRevision);
            w.Write(Target);
            w.Write(TargetRevision);
            w.Write((byte)SourceSlot);
            w.Write((byte)TargetSlot);
            w.Write((byte)Option);
        }

        public static PilotInput Read(BinaryReader r)
        {
            var input = new PilotInput
            {
                Sequence = r.ReadInt32(), Epoch = r.ReadInt32(), Ship = r.ReadInt32(),
                Request = (PilotRequest)r.ReadByte(), Drone = r.ReadByte(), Revision = r.ReadInt32(),
                Buttons = r.ReadByte(), Command = (Order)r.ReadByte(), OrderDrone = r.ReadByte(),
                OrderRevision = r.ReadInt32(), Target = r.ReadInt32(), TargetRevision = r.Range(0),
                SourceSlot = r.ReadByte(), TargetSlot = r.ReadByte(), Option = (Option)r.ReadByte()
            };
            if (input.Sequence < 1 || input.Epoch < 0 || input.Revision < 0 || input.OrderRevision < 0 ||
                input.Drone > PilotTable.Drones || input.OrderDrone > PilotTable.Drones ||
                input.Buttons > 15 || input.Command > Order.Defense || input.Request > PilotRequest.Drive ||
                input.Option > Option.Confirm || input.SourceSlot > 4 || input.TargetSlot > 4 ||
                (input.Drone == 0) != (input.Request == PilotRequest.Schematic) ||
                input.Buttons != 0 && input.Request != PilotRequest.Drive)
                throw new InvalidDataException("Invalid controls.");
            return input;
        }
    }

    internal enum Order : byte
    {
        None, Navigate, NavigateDoor, Stop, Open, Close, Dock, Gather, Tow, TowEquipment, Loot, Swap,
        Generator, Scan, Motion, Shield, Stealth, Sonic, Interface, Turret, Pry, Teleport, Repair,
        Sensor, Lure, Trap, Stun, Mine, Probe, Survey, ShipScan, Defense
    }
    internal enum Option : byte { Default, On, Off, All, List, Pickup, Detonate, Safety, Confirm }
    internal enum Stage : byte { Loading, Map, Boarding, Mission, Exiting, Ended }
}
