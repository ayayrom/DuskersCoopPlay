using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace CoopPlay
{
    internal enum Packet : byte { Challenge, Login, Rejected, Welcome, Lobby, World, Input }
    internal enum OpeningMode : byte { Procedural, LegacyNursery, Nursery }

    internal static class Protocol
    {
        public const int Version = 31;
        public const int MaxMissionData = 128 * 1024;
        public const int MaxExitData = 256 * 1024;
        public const int MaxWorld = 1024 * 1024;
        // A full update can carry a world, campaign, boarding checkpoint,
        // mission history or exit manifest, events, roster and chat together.
        public const int MaxPacket = MaxWorld + MaxWorld / 2 + MaxWorld / 8 +
            MaxExitData + MaxWorld / 8 + 512 * 1024;
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly char[] invalidGameName = { '|', '=', ':', '<', '>', '\n', '\r', '\0' };
        static readonly char[] invalidName = { '<', '>', '\n', '\r', '\0' };
        [ThreadStatic] static byte[] textBuffer;

        public static int Range(this BinaryReader reader, int min, int max = int.MaxValue)
        {
            int value = reader.ReadInt32();
            if (value < min || value > max) throw new InvalidDataException("Invalid integer value.");
            return value;
        }

        // Three two-bit selections (scrap, wear and slime), then fourteen
        // switches. -1 means the host hasn't loaded the campaign profile yet.
        public static int ReadDifficulty(this BinaryReader reader)
        {
            int value = reader.Range(-1, (1 << 20) - 1);
            if (value != -1 && ((value & 3) == 3 || (value >> 2 & 3) == 3 || (value >> 4 & 3) == 3))
                throw new InvalidDataException("Invalid difficulty selection.");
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
            if (name.Length > max || name.IndexOfAny(invalidGameName) >= 0)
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
            if (string.IsNullOrEmpty(value)) { writer.Write((byte)0); return; }
            if (value.Length > 255) throw new InvalidDataException("Text too long.");
            var bytes = textBuffer ?? (textBuffer = new byte[Utf8.GetMaxByteCount(255)]);
            int size = Utf8.GetBytes(value, 0, value.Length, bytes, 0);
            if (size > 255) throw new InvalidDataException("Text too long.");
            writer.Write((byte)size);
            writer.Write(bytes, 0, size);
        }

        public static string Text(this BinaryReader reader)
        {
            int size = reader.ReadByte();
            if (size == 0) return "";
            var bytes = textBuffer ?? (textBuffer = new byte[Utf8.GetMaxByteCount(255)]);
            for (int read = 0; read < size;)
            {
                int n = reader.Read(bytes, read, size - read);
                if (n == 0) throw new EndOfStreamException();
                read += n;
            }
            return Utf8.GetString(bytes, 0, size);
        }

        public static void Display(this BinaryWriter writer, string text)
        {
            var bytes = Utf8.GetBytes(text ?? "");
            writer.Size(bytes.Length, 32768);
            writer.Write(bytes);
        }

        // For native displays only. Never pass these strings to a command parser or save API.
        public static string Display(this BinaryReader reader)
        {
            int length = reader.Size(32768);
            var bytes = reader.ReadBytes(length);
            if (bytes.Length != length) throw new EndOfStreamException();
            string value = Utf8.GetString(bytes);
            if (value.IndexOf('\0') >= 0) throw new InvalidDataException("Invalid display text.");
            return value;
        }

        // The clock, moving actors and timers often change only a few bytes
        // each. Describe changed runs by the gap from the prior run and length.
        const int SparseRevision = int.MinValue, MaxRuns = 1024;
        [ThreadStatic] static int[] runs;

        static void WriteDistance(BinaryWriter w, int value)
        {
            if (value < 255) w.Write((byte)value);
            else { w.Write((byte)255); w.Write(value); }
        }

        static int ReadDistance(BinaryReader r, int maximum)
        {
            int value = r.ReadByte();
            if (value == 255) return r.Range(255, maximum);
            if (value > maximum) throw new InvalidDataException("Invalid revision distance.");
            return value;
        }

        static bool WriteChanges(BinaryWriter w, byte[] previous, byte[] data, int prefix, int suffix)
        {
            int end = data.Length - suffix;
            if (data.Length != previous.Length || end - prefix < 64) return false;
            int budget = Math.Min(data.Length + 4, end - prefix + 12);
            var spans = runs ?? (runs = new int[MaxRuns * 2]);
            int size = 10, count = 0, offset = 0;
            for (int i = prefix; i < end;)
            {
                if (count == MaxRuns) return false;
                int start = i, gap = start - offset;
                // Two separator bytes cost as much as sending a short gap.
                do { i++; } while (i < end && (previous[i] != data[i] ||
                    i + 1 < end && previous[i + 1] != data[i + 1] ||
                    i + 2 < end && previous[i + 2] != data[i + 2]));
                int length = i - start;
                size += length + (gap < 255 ? 1 : 5) + (length < 255 ? 1 : 5);
                if (size >= budget) return false;
                spans[count * 2] = gap;
                spans[count * 2 + 1] = length;
                count++;
                offset = i;
                while (i < end && previous[i] == data[i]) i++;
            }
            w.Write(SparseRevision);
            w.Write(data.Length);
            w.Write((ushort)count);
            offset = 0;
            for (int i = 0; i < count; i++)
            {
                int gap = spans[i * 2], length = spans[i * 2 + 1];
                WriteDistance(w, gap);
                WriteDistance(w, length);
                offset += gap;
                w.Write(data, offset, length);
                offset += length;
            }
            return true;
        }

        static byte[] ReadChanges(BinaryReader r, byte[] previous, int maximum)
        {
            int length = r.Range(1, maximum);
            if (previous == null || length != previous.Length)
                throw new InvalidDataException("Missing matching world revision.");
            int count = r.Size(MaxRuns);
            if (count == 0) throw new InvalidDataException("Empty revision.");
            var data = (byte[])previous.Clone();
            int offset = 0;
            for (int i = 0; i < count; i++)
            {
                offset += ReadDistance(r, length - offset);
                int bytes = ReadDistance(r, length - offset);
                if (bytes == 0) throw new InvalidDataException("Empty revision run.");
                if (r.Read(data, offset, bytes) != bytes) throw new EndOfStreamException();
                offset += bytes;
            }
            return data;
        }

        // This transport delivers ordered, reliable messages. A positive
        // length replaces the entire revision, zero retains it, and a negative
        // length keeps an unchanged prefix and suffix from this peer's copy.
        internal static void WriteRevision(this BinaryWriter w, byte[] previous, byte[] data)
        {
            if (data == null || ReferenceEquals(previous, data)) { w.Write(0); return; }
            if (previous != null)
            {
                int prefix = 0, suffix = 0, limit = Math.Min(previous.Length, data.Length);
                while (prefix < limit && previous[prefix] == data[prefix]) prefix++;
                if (prefix == data.Length && prefix == previous.Length) { w.Write(0); return; }
                while (suffix < limit - prefix &&
                    previous[previous.Length - 1 - suffix] == data[data.Length - 1 - suffix]) suffix++;
                if (WriteChanges(w, previous, data, prefix, suffix)) return;
                if (prefix + suffix > 8)
                {
                    w.Write(-data.Length);
                    w.Write(prefix);
                    w.Write(suffix);
                    w.Write(data, prefix, data.Length - prefix - suffix);
                    return;
                }
            }
            w.Write(data.Length);
            w.Write(data);
        }

        internal static byte[] ReadRevision(this BinaryReader r, byte[] previous, int maximum)
        {
            int length = r.ReadInt32();
            if (length == SparseRevision) return ReadChanges(r, previous, maximum);
            if (length < -maximum || length > maximum) throw new InvalidDataException("Invalid revision size.");
            if (length == 0) return previous;
            int prefix = 0, suffix = 0;
            if (length < 0)
            {
                if (previous == null) throw new InvalidDataException("Missing mission revision.");
                length = -length;
                int limit = Math.Min(length, previous.Length);
                prefix = r.Range(0, limit);
                suffix = r.Range(0, limit - prefix);
            }
            // Never overwrite the last completely applied checkpoint.
            var data = new byte[length];
            if (prefix > 0) Buffer.BlockCopy(previous, 0, data, 0, prefix);
            if (suffix > 0) Buffer.BlockCopy(previous, previous.Length - suffix, data, length - suffix, suffix);
            int count = length - prefix - suffix;
            if (count > 0 && r.Read(data, prefix, count) != count) throw new EndOfStreamException();
            return data;
        }

        public static string Name(string name)
        {
            name = name.Trim();
            if (name.Length == 0 || name.Length > 20 || name.IndexOfAny(invalidName) >= 0)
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
        internal readonly ILink Link;
        readonly int limit;
        byte[] input = new byte[512];
        int consumed, received, sent, length;
        readonly MemoryStream output = new MemoryStream();
        readonly BinaryWriter writer;
        public bool Busy => length != 0;
        public float Deadline;
        public byte[] Challenge;
        public string Name;
        public bool Rejected, Welcomed, Full;
        public int Slot;
        public int SentEvent, Snapshot, ChatId;
        public byte[] MissionData, World, Roster;
        public bool ReceivedRoster;
        public long BytesSent, BytesReceived;

        public Peer(ILink link, float now, bool guest = false)
        {
            Link = link;
            writer = new BinaryWriter(output);
            limit = guest ? Protocol.MaxPacket : 2048;
            Deadline = now + 20;
        }

        public void Write(Packet type, Action<BinaryWriter> payload)
        {
            Begin(type);
            payload(writer);
            Finish();
        }

        // Reuse the session's callback for every connection and tick.
        public void WriteFrame(Packet type, Action<Peer, BinaryWriter, byte[]> publish, byte[] world)
        {
            Begin(type);
            publish(this, writer, world);
            Finish();
        }

        void Begin(Packet type)
        {
            if (Busy) throw new InvalidOperationException("Send already in progress.");
            // A partial send owns this buffer until Flush has delivered its last byte.
            output.SetLength(0);
            writer.Write(0);
            writer.Write((byte)type);
        }

        void Finish()
        {
            if (output.Length > Protocol.MaxPacket + 4) throw new InvalidOperationException("Session packet too large.");
            output.Position = 0;
            writer.Write((int)output.Length - 4);
            length = (int)output.Length;
            sent = 0;
        }

        public void Flush()
        {
            if (!Busy) return;
            int count = Link.Send(output.GetBuffer(), sent, length - sent);
            sent += count;
            BytesSent += count;
            if (sent < length) return;
            length = 0;
            if (Rejected) throw new IOException("Login refused.");
        }

        internal delegate void PacketHandler(Peer peer, Packet type, BinaryReader reader, Action<BinaryReader> receive);

        public void Pump(float now, PacketHandler handle, Action<BinaryReader> receive)
        {
            if (now > Deadline) throw new IOException("Connection timed out.");
            if (!Link.Connected) return;
            Flush();
            for (int i = 0; i < 16 && !Rejected; i++)
            {
                if (!ReadTo(4)) break;
                int size = input[consumed] | input[consumed + 1] << 8 |
                    input[consumed + 2] << 16 | input[consumed + 3] << 24;
                int maximum = Name == null ? Math.Max(limit, 65536) : limit;
                if (size < 1 || size > maximum) throw new InvalidDataException("Invalid packet size.");
                if (size + 4 > input.Length) Array.Resize(ref input, Math.Min(maximum + 4, (size + 4) * 2));
                if (!ReadTo(size + 4)) break;
                int start = consumed + 4;
                consumed = start + size;
                using (var reader = new BinaryReader(new MemoryStream(input, start, size, false)))
                {
                    handle(this, (Packet)reader.ReadByte(), reader, receive);
                    if (reader.BaseStream.Position != reader.BaseStream.Length)
                        throw new InvalidDataException("Unexpected packet data.");
                }
                Deadline = now + 90; // Scene loads can stop the Unity player loop.
                if (Busy) { Flush(); if (Busy) break; }
            }
        }

        bool ReadTo(int needed)
        {
            // Read the header and any available payload together. Keep complete
            // packets in place and move only the tail that needs another read.
            if (received - consumed >= needed) return true;
            if (consumed != 0)
            {
                received -= consumed;
                if (received != 0) Buffer.BlockCopy(input, consumed, input, 0, received);
                consumed = 0;
            }
            // A large checkpoint can grow the buffer. Bound read-ahead on
            // later small packets without limiting the current payload.
            int end = Math.Min(input.Length, Math.Max(needed, 4096));
            int count = Link.Receive(input, received, end - received);
            received += count;
            BytesReceived += count;
            return received >= needed;
        }

        public void Dispose()
        {
            writer.Close();
            Link.Dispose();
        }
    }

    internal struct PilotInput
    {
        internal const int MaxOrders = 16;
        public PilotInput[] FollowUps;
        public int Sequence, Epoch, Ship, Drone, Revision, Buttons;
        public PilotRequest Request;
        public Order Command;
        public int Target, OrderDrone, OrderRevision, TargetRevision, SourceSlot, TargetSlot;
        public Option Option;
        public int[] Route;
        // A transporter fires once for the entire group. -1 means the slot stays behind.
        public int[] PassengerRevisions;
        public string RepairId;
        public bool RevisionCaptured, Chained;
        // Host-only, never accepted from the network.
        internal PilotTable.OrderLease OrderLease, TargetLease;
        internal PilotTable.OrderLease[] PassengerLeases;
        internal bool HasDroneTarget => (Command == Order.Swap || Command == Order.Loot) &&
            Target >= 1 && Target <= PilotTable.Drones;

        public bool NeedsDrone => Command != Order.None && Command != Order.Open && Command != Order.Close &&
            Command != Order.Transport && Command != Order.Toggle && Command != Order.Dock && Command != Order.Survey &&
            Command != Order.ShipScan && Command != Order.Defense && Command < Order.Remote;
        public void Write(BinaryWriter w)
        {
            w.Write(Sequence);
            w.Write(Epoch);
            w.Write(Ship);
            w.Write((byte)Request);
            w.Write((byte)Drone);
            w.Write(Revision);
            w.Write((byte)Buttons);
            WriteOrder(w);
            if (Command == Order.None) return;
            w.Size(FollowUps?.Length ?? 0, MaxOrders - 1);
            if (FollowUps != null)
                foreach (var next in FollowUps) next.WriteOrder(w);
        }

        internal void WriteOrder(BinaryWriter w)
        {
            w.Write((byte)Command);
            w.Write((byte)OrderDrone);
            w.Write(OrderRevision);
            w.Write(Target);
            w.Write(TargetRevision);
            w.Write((byte)SourceSlot);
            w.Write((byte)TargetSlot);
            w.Write((byte)Option);
            if (NeedsDrone) w.Write(Chained);
            if (Command == Order.Transport && Option != Option.List)
                for (int i = 0; i < PilotTable.Drones; i++) w.Write(PassengerRevisions?[i] ?? -1);
            if (Command == Order.Repair) w.Text(RepairId);
            if (Command == Order.Reroute)
            {
                w.Size(Route.Length, 32);
                foreach (int room in Route) w.Write(checked((short)room));
            }
        }

        public static PilotInput Read(BinaryReader r)
        {
            var input = new PilotInput
            {
                Sequence = r.ReadInt32(), Epoch = r.ReadInt32(), Ship = r.ReadInt32(),
                Request = (PilotRequest)r.ReadByte(), Drone = r.ReadByte(), Revision = r.ReadInt32(),
                Buttons = r.ReadByte()
            };
            if (input.Sequence < 1 || input.Epoch < 0 || input.Revision < 0 ||
                input.Drone > PilotTable.Drones || input.Buttons > 15 || input.Request > PilotRequest.Drive ||
                (input.Drone == 0) != (input.Request == PilotRequest.Schematic) ||
                input.Buttons != 0 && input.Request != PilotRequest.Drive)
                throw new InvalidDataException("Invalid controls.");
            input = ReadOrder(r, input);
            if (input.Command == Order.None) return input;
            int count = r.Size(MaxOrders - 1);
            if (count == 0) return input;
            input.FollowUps = new PilotInput[count];
            for (int i = 0; i < count; i++)
            {
                var next = ReadOrder(r, default);
                if (next.Command == Order.None || next.NeedsDrone && !next.Chained)
                    throw new InvalidDataException("Invalid sequence.");
                input.FollowUps[i] = next;
            }
            return input;
        }

        internal static PilotInput ReadOrder(BinaryReader r, PilotInput input)
        {
            input.Command = (Order)r.ReadByte();
            input.OrderDrone = r.ReadByte();
            input.OrderRevision = r.Range(0);
            input.Target = r.ReadInt32();
            input.TargetRevision = r.Range(0);
            input.SourceSlot = r.ReadByte();
            input.TargetSlot = r.ReadByte();
            input.Option = (Option)r.ReadByte();
            if (input.OrderDrone > PilotTable.Drones || input.Command > Order.Flag ||
                input.Option > Option.Confirm || input.SourceSlot > 4 || input.TargetSlot > 4)
                throw new InvalidDataException("Invalid order.");
            if (input.NeedsDrone) input.Chained = r.ReadBoolean();
            if (input.Command == Order.Transport && input.Option != Option.List)
            {
                input.PassengerRevisions = new int[PilotTable.Drones];
                for (int i = 0; i < PilotTable.Drones; i++) input.PassengerRevisions[i] = r.Range(-1);
            }
            if (input.Command == Order.Repair) input.RepairId = r.GameName(32);
            if (input.Command == Order.Reroute)
            {
                input.Route = new int[r.Size(32)];
                for (int i = 0; i < input.Route.Length; i++)
                {
                    int room = r.ReadInt16();
                    if (room == 0 || room < -256 || room > 256) throw new InvalidDataException("Invalid grid room.");
                    input.Route[i] = room;
                }
            }
            return input;
        }
    }

    internal enum Order : byte
    {
        None, Navigate, NavigateDoor, Stop, Open, Close, Toggle, Dock, Gather, Tow, TowEquipment, Loot, Swap,
        Generator, Scan, Motion, Shield, Stealth, Sonic, Interface, Turret, Pry, Teleport, Repair,
        Sensor, Lure, Trap, Stun, Mine, Probe, Survey, ShipScan, Defense, Transport, Destruct, Pickup,
        Remote, Reroute, Cannon, Decontaminate, Overload, Solder, Flag
    }
    internal enum Option : byte { Default, On, Off, All, List, Pickup, Detonate, Safety, Confirm }
    internal enum Stage : byte { Loading, Map, Boarding, Mission, Exiting, Ended }
    internal enum RunReset : byte { None, Player, Galaxy, Universe, Full, NewRun }
}
