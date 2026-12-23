using System;
using System.IO;
using System.Text;

namespace CoopPlay
{
    internal enum Order : byte { Idle, Navigate, Stop, GeneratorOn, GeneratorOff }

    internal struct Request
    {
        public Order Order;
        public int RoomId;
    }

    internal sealed class RoomView
    {
        public int Id;
        public string Label;
        public float X, Y, Width, Height;
        public bool Powered;
    }

    internal sealed class DroneView
    {
        public string Name;
        public int Number;
        public float X, Y, Health, MaxHealth;
        public bool Assigned;
    }

    internal sealed class Board
    {
        public bool Paused;
        public string Status, Activity;
        public DroneView[] Drones;
        public RoomView[] Rooms;
    }

    // One board per exchange. The guest can return only one fixed-size order.
    internal static class Protocol
    {
        const int MaxDrones = 32, MaxRooms = 256;
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        static void WriteText(BinaryWriter writer, string text)
        {
            text = text ?? "";
            if (text.Length > 80) text = text.Substring(0, 80);
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            writer.Write((byte)bytes.Length);
            writer.Write(bytes);
        }

        static string ReadText(BinaryReader reader)
        {
            int count = reader.ReadByte();
            byte[] bytes = reader.ReadBytes(count);
            if (bytes.Length != count) throw new EndOfStreamException();
            return Utf8.GetString(bytes).Replace('\n', ' ').Replace('\r', ' ');
        }

        static float Coordinate(BinaryReader reader)
        {
            float value = reader.ReadSingle();
            if (!(Math.Abs(value) <= 1000000)) throw new InvalidDataException("Invalid map coordinate.");
            return value;
        }

        public static byte[] Encode(Board board)
        {
            if (board.Drones.Length > MaxDrones || board.Rooms.Length > MaxRooms)
                throw new InvalidDataException("Mission too large for CoopPlay.");
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer))
            {
                writer.Write(board.Paused);
                WriteText(writer, board.Status);
                WriteText(writer, board.Activity);
                writer.Write((byte)board.Drones.Length);
                foreach (var d in board.Drones)
                {
                    writer.Write(d.Number);
                    WriteText(writer, d.Name);
                    writer.Write(d.X);
                    writer.Write(d.Y);
                    writer.Write(d.Health);
                    writer.Write(d.MaxHealth);
                    writer.Write(d.Assigned);
                }
                writer.Write((ushort)board.Rooms.Length);
                foreach (var room in board.Rooms)
                {
                    writer.Write(room.Id);
                    WriteText(writer, room.Label);
                    writer.Write(room.X);
                    writer.Write(room.Y);
                    writer.Write(room.Width);
                    writer.Write(room.Height);
                    writer.Write(room.Powered);
                }
                return buffer.ToArray();
            }
        }

        public static Board Decode(byte[] data)
        {
            using (var reader = new BinaryReader(new MemoryStream(data)))
            {
                var board = new Board {
                    Paused = reader.ReadBoolean(), Status = ReadText(reader), Activity = ReadText(reader)
                };
                int count = reader.ReadByte();
                if (count > MaxDrones) throw new InvalidDataException("Invalid fleet size.");
                board.Drones = new DroneView[count];
                for (int i = 0; i < count; i++)
                    board.Drones[i] = new DroneView {
                        Number = reader.ReadInt32(), Name = ReadText(reader),
                        X = Coordinate(reader), Y = Coordinate(reader),
                        Health = Coordinate(reader), MaxHealth = Coordinate(reader), Assigned = reader.ReadBoolean()
                    };
                count = reader.ReadUInt16();
                if (count > MaxRooms) throw new InvalidDataException("Invalid room count.");
                board.Rooms = new RoomView[count];
                for (int i = 0; i < count; i++)
                {
                    var room = new RoomView {
                        Id = reader.ReadInt32(), Label = ReadText(reader),
                        X = Coordinate(reader), Y = Coordinate(reader),
                        Width = Coordinate(reader), Height = Coordinate(reader), Powered = reader.ReadBoolean()
                    };
                    if (room.Width <= 0 || room.Height <= 0) throw new InvalidDataException("Invalid room size.");
                    board.Rooms[i] = room;
                }
                if (reader.BaseStream.Position != data.Length) throw new InvalidDataException("Unexpected map data.");
                return board;
            }
        }

        public static byte[] Encode(Request request)
        {
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer))
            {
                writer.Write((byte)request.Order);
                writer.Write(request.RoomId);
                return buffer.ToArray();
            }
        }

        public static Request ReadOrder(byte[] data)
        {
            if (data.Length != 5 || data[0] > (byte)Order.GeneratorOff)
                throw new InvalidDataException("Invalid order.");
            using (var reader = new BinaryReader(new MemoryStream(data)))
                return new Request { Order = (Order)reader.ReadByte(), RoomId = reader.ReadInt32() };
        }
    }
}
