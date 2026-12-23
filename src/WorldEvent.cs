using System.IO;

namespace CoopPlay
{
    internal enum EventKind : byte { Acquired, Requested, Queued, CommandResult, Damage, Hazard, Extraction, Story }

    internal struct WorldEvent
    {
        public EventKind Kind;
        public int Drone, Slot, Position;
        public string Message;

        public WorldEvent(EventKind kind, int drone = 0, int slot = 0, int position = 0, string message = null)
        {
            Kind = kind;
            Drone = drone;
            Slot = slot;
            Position = position;
            Message = message;
        }

        public void Write(BinaryWriter writer)
        {
            writer.Write((byte)Kind);
            writer.Write((byte)Drone);
            writer.Write((byte)Slot);
            writer.Write((byte)Position);
            writer.Text(Message);
        }

        public static WorldEvent Read(BinaryReader reader)
        {
            var value = new WorldEvent((EventKind)reader.ReadByte(), reader.ReadByte(),
                reader.ReadByte(), reader.ReadByte(), reader.Text());
            if (value.Kind > EventKind.Story || value.Slot >= PilotTable.Slots ||
                value.Position >= PilotTable.Slots || value.Kind <= EventKind.Queued &&
                (value.Drone < 1 || value.Drone > PilotTable.Drones))
                throw new InvalidDataException("Invalid world event.");
            return value;
        }

        public string Describe(string[] players)
        {
            string player = players[Slot] ?? "Another operator";
            switch (Kind)
            {
                case EventKind.Acquired: return "Drone " + Drone + " control acquired.";
                case EventKind.Requested: return player + " is waiting to pilot Drone " + Drone + ".";
                case EventKind.Queued: return "Drone " + Drone + " is currently piloted by " + player +
                    ".\nWaiting for control... [Queue position: " + Position + "]";
                default: return Message;
            }
        }
    }
}
