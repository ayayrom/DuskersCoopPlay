using System.IO;

namespace CoopPlay
{
    internal enum EventKind : byte { Acquired, Requested, Queued, CommandResult, Damage, Hazard, Extraction, Story, Projectile, Console, SystemMessage, Effect, FleetChange }
    internal enum MissionEffect
    {
        Positional, Flat, Blast, Impact, Stun, Mine,
        Pickup, Drop, Teleport, Transport, Pry, SelfDestruct, CallSign, Collision, Turret, Glitch, Defense, Charge, Ram,
        Bark, Growl, Whine, Pant, ShipBark, ShipWhine, ShipIdle, MapIdle, Detection, Door
    }

    internal struct WorldEvent
    {
        public EventKind Kind;
        public int Drone, Slot, Position;
        public int Source, Target, Variant;
        public MissionEffect Effect;
        public bool OnDrone => Effect >= MissionEffect.Pickup && Effect <= MissionEffect.Glitch;
        internal bool OnCompanion => Effect >= MissionEffect.Bark && Effect <= MissionEffect.Pant;
        internal bool Rescued => Effect >= MissionEffect.ShipBark && Effect <= MissionEffect.MapIdle;
        internal bool Global => Effect == MissionEffect.Flat || Rescued;
        bool HasSource => OnDrone || OnCompanion || Effect == MissionEffect.Door ||
            Effect == MissionEffect.Defense || Effect == MissionEffect.Charge || Effect == MissionEffect.Ram;
        bool HasVariant => Effect == MissionEffect.Positional || Global ||
            Effect == MissionEffect.Mine || Effect == MissionEffect.Charge || Effect == MissionEffect.Drop ||
            Effect == MissionEffect.Collision || OnCompanion;
        public float Amount, X, Y, Z;
        public string Message;
        public byte Severity, Icon;
        public bool Native => Kind == EventKind.Console || Kind == EventKind.SystemMessage;

        public WorldEvent(EventKind kind, int drone = 0, int slot = 0, int position = 0, string message = null)
        {
            Kind = kind;
            Effect = default;
            Drone = drone;
            Slot = slot;
            Position = position;
            Message = message;
            Severity = Icon = 0;
            Source = Target = Variant = 0;
            X = Y = Z = Amount = 0;
        }

        public void Write(BinaryWriter writer)
        {
            writer.Write((byte)Kind);
            writer.Write((byte)Drone);
            writer.Write((byte)Slot);
            writer.Write((byte)Position);
            if (Native)
            {
                writer.Write(Severity);
                writer.Write(Icon);
                writer.Display(Message);
            }
            else writer.Text(Message);
            if (Kind == EventKind.Effect)
            {
                writer.Write((int)Effect);
                if (HasVariant) writer.Write(Variant);
                if (HasSource) writer.Write(Source);
                else if (!Global)
                {
                    writer.Write(X);
                    writer.Write(Y);
                    writer.Write(Z);
                }
            }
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
                reader.ReadByte(), reader.ReadByte());
            if (value.Native)
            {
                value.Severity = reader.ReadByte();
                value.Icon = reader.ReadByte();
                if (value.Severity > 16 || value.Icon > 2 || value.Kind == EventKind.Console && value.Icon != 0)
                    throw new InvalidDataException("Invalid native notification.");
                value.Message = reader.Display();
            }
            else value.Message = reader.Text();
            if (value.Kind > EventKind.FleetChange || value.Slot >= PilotTable.Slots ||
                value.Position >= PilotTable.Slots || value.Kind <= EventKind.Queued &&
                (value.Drone < 1 || value.Drone > PilotTable.Drones))
                throw new InvalidDataException("Invalid world event.");
            if (value.Kind == EventKind.Effect)
            {
                value.Effect = reader.Kind<MissionEffect>();
                if (value.HasVariant)
                    value.Variant = reader.Range(0, value.Effect == MissionEffect.Drop ? 1 :
                        value.Effect == MissionEffect.Collision ? 2 :
                        value.Effect == MissionEffect.Charge ? 3 : 255);
                if (value.HasSource)
                {
                    value.Source = reader.Range(-100000);
                    bool valid = value.OnDrone ? value.Source < 0 && value.Source >= -PilotTable.Drones :
                        value.Effect == MissionEffect.Door ? value.Source > 0 && value.Source <= 512 :
                        value.Effect == MissionEffect.Defense ? value.Source < -PilotTable.Drones : value.Source > 0;
                    if (!valid) throw new InvalidDataException("Invalid effect source.");
                }
                else if (!value.Global)
                {
                    value.X = reader.Real();
                    value.Y = reader.Real();
                    value.Z = reader.Real();
                }
            }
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
