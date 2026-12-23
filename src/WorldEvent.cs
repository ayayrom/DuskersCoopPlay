using System.IO;

namespace CoopPlay
{
    internal enum EventKind : byte { Acquired, Requested, Queued, CommandResult, Damage, Hazard, Extraction, Story, Projectile }

    internal struct WorldEvent
    {
        public EventKind Kind;
        public int Drone, Slot, Position;
        public int Source, Target, Variant;
        public float Amount;
        public string Message;

        public WorldEvent(EventKind kind, int drone = 0, int slot = 0, int position = 0, string message = null)
        {
            Kind = kind;
            Drone = drone;
            Slot = slot;
            Position = position;
            Message = message;
            Source = Target = Variant = 0;
            Amount = 0;
        }

        public void Write(BinaryWriter writer)
        {
            writer.Write((byte)Kind);
            writer.Write((byte)Drone);
            writer.Write((byte)Slot);
            writer.Write((byte)Position);
            writer.Text(Message);
            if (Kind == EventKind.Damage || Kind == EventKind.Projectile)
            {
                writer.Write(Source);
                writer.Write(Target);
                writer.Write(Variant);
                writer.Write(Amount);
            }
        }

        public static WorldEvent Read(BinaryReader reader)
        {
            var value = new WorldEvent((EventKind)reader.ReadByte(), reader.ReadByte(),
                reader.ReadByte(), reader.ReadByte(), reader.Text());
            if (value.Kind > EventKind.Projectile || value.Slot >= PilotTable.Slots ||
                value.Position >= PilotTable.Slots || value.Kind <= EventKind.Queued &&
                (value.Drone < 1 || value.Drone > PilotTable.Drones))
                throw new InvalidDataException("Invalid world event.");
            if (value.Kind == EventKind.Damage || value.Kind == EventKind.Projectile)
            {
                value.Source = reader.Range(-100000);
                value.Target = reader.Range(-100000);
                value.Variant = reader.Range(0, 1024);
                value.Amount = reader.Real(0, 10000000);
                if (value.Target == 0 || value.Kind == EventKind.Projectile && value.Source == 0)
                    throw new InvalidDataException("Invalid combat participants.");
            }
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
                default: return Message ?? "";
            }
        }
    }
}
