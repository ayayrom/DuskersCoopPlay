using System;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Fixed installations are keyed by room and socket. Loot and deployables move
    // between rooms, so they must never participate in this numbering.
    internal struct DeviceFrame
    {
        enum Kind { None, Inlet, Pump, Terminal, Defense, Receiver, Vent }
        Kind kind;
        int room, socket, propulsion, jump;
        int[] grid;
        GeneratorSound motor;
        TerminalFeatures features;
        bool dead, active, stunned;
        Color fuelColor;
        Discovery discovery;
        float health, stun, angle, elapsed, next;
        int released;
        bool responding, initialSweep;
        int steps;
        float rotationSpeed;
        static readonly System.Reflection.FieldInfo sweep = AccessTools.Field(typeof(DungeonDefense), "firstRot");
        static readonly System.Reflection.FieldInfo turns = AccessTools.Field(typeof(DungeonDefense), "rotCount");
        static readonly System.Reflection.FieldInfo direction = AccessTools.Field(typeof(DungeonDefense), "rotDirection");
        static readonly System.Reflection.FieldInfo flash = AccessTools.Field(typeof(DungeonDefense), "timer");
        TransporterShipUpgrade.ReceiverStrengthEnum strength;

        internal static void WriteColor(BinaryWriter w, Color color)
        {
            w.Write(color.r);
            w.Write(color.g);
            w.Write(color.b);
            w.Write(color.a);
        }

        internal static Color ReadColor(BinaryReader r) => new Color(r.Real(0, 1), r.Real(0, 1), r.Real(0, 1), r.Real(0, 1));
        static readonly System.Reflection.FieldInfo ventTimer = AccessTools.Field(typeof(SwamSpawnVent), "timer");
        static readonly System.Reflection.FieldInfo ventSpawn = AccessTools.Field(typeof(SwamSpawnVent), "timeAtNextSpawn");
        static readonly System.Reflection.FieldInfo ventCount = AccessTools.Field(typeof(SwamSpawnVent), "enemiesReleased");
        static readonly System.Reflection.MethodInfo showDead = AccessTools.Method(typeof(RoomItem), "SetDead");
        static readonly AccessTools.FieldRef<RoomItem, Material> intact =
            AccessTools.FieldRefAccess<RoomItem, Material>("baseMtl");
        static readonly AccessTools.FieldRef<FuelAccess, Material> fuelMaterial =
            AccessTools.FieldRefAccess<FuelAccess, Material>("fuelMat");
        static readonly AccessTools.FieldRef<Room, TransporterShipUpgrade.ReceiverStrengthEnum> outline =
            AccessTools.FieldRefAccess<Room, TransporterShipUpgrade.ReceiverStrengthEnum>("currentTransporterState");

        static Kind TypeOf(RoomItem item)
        {
            if (item is DungeonPowerInlet) return Kind.Inlet;
            if (item is FuelAccess) return Kind.Pump;
            if (item is DungeonTerminal) return Kind.Terminal;
            if (item is DungeonDefense) return Kind.Defense;
            if (item is TransporterReceiver) return Kind.Receiver;
            if (item is SwamSpawnVent) return Kind.Vent;
            return Kind.None;
        }

        // The API indexes fixed sockets separately from loose drops and salvage.
        internal static int Index(RoomItem target)
        {
            var key = MissionEntities.Identify(target);
            return key?.Kind == EntityKind.Device ? key.Number - 1 : -1;
        }

        internal static RoomItem At(int index) => index < 0 || index >= 4096 ? null :
            MissionEntities.Resolve(new EntityKey(EntityKind.Device, index + 1)) as RoomItem;

        public static void WriteAll(BinaryWriter w)
        {
            var rooms = DungeonManager.Instance.rooms;
            int count = 0;
            foreach (var location in rooms)
                if (location != null && location.roomItems != null)
                    foreach (var item in location.roomItems)
                        if (item != null && TypeOf(item) != Kind.None) count++;
            w.Size(count, 4096);
            for (int i = 0; i < rooms.Length; i++)
            {
                if (rooms[i] == null || rooms[i].roomItems == null) continue;
                foreach (var item in rooms[i].roomItems)
                {
                    if (item == null) continue;
                    var type = TypeOf(item);
                    if (type == Kind.None) continue;
                    w.Write((int)type);
                    w.Size(i, 255);
                    w.Size(Index(item), 4095);
                    w.Write(item.IsDead);
                    Discovery.Write(w, item.Found, item.WasScanned);
                    if (item is ICombatTarget target)
                    {
                        w.Write(((IDamagableObject)item).CurrentHitPoints);
                        w.Write(target.IsStunned);
                        w.Write(target.TimeStunned);
                    }
                    if (item is DungeonPowerInlet inlet)
                    {
                        w.Write(inlet.powered);
                        GeneratorSound.Write(w, inlet);
                        w.Size(inlet.rooms.Count, 256);
                        foreach (var connected in inlet.rooms) w.Write(FrameIndex<Room>.Find(rooms, connected));
                    }
                    if (item is FuelAccess pump)
                    {
                        w.Write(pump.hasBeenAccessedAtLeastOnce);
                        w.Write(pump.countPropulsionFuel);
                        w.Write(pump.countJumpFuel);
                        WriteColor(w, pump.ActiveColor);
                    }
                    if (item is DungeonTerminal terminal)
                    {
                        w.Write(terminal.isActivated());
                        w.Write((terminal.supportsSurveyCommand ? 1 : 0) | (terminal.supportsShipScanCommand ? 2 : 0) |
                            (terminal.supportsDefenseCommand ? 4 : 0));
                    }
                    if (item is DungeonDefense defense)
                    {
                        w.Write(defense.armed);
                        w.Write(defense.droneViewModel.transform.eulerAngles.z);
                        w.Write((bool)sweep.GetValue(defense));
                        w.Write((int)turns.GetValue(defense));
                        w.Write((float)direction.GetValue(defense));
                        w.Write((float)flash.GetValue(defense));
                    }
                    if (item is TransporterReceiver receiver)
                    {
                        var signal = SystemsFrame.Signal(receiver);
                        w.Write(!receiver.IsOffline);
                        w.Write(receiver.IsResponding);
                        w.Write((int)(signal?.CurrentStrength ?? TransporterShipUpgrade.ReceiverStrengthEnum.None));
                        w.Write(signal?.delayUntilEventChange ?? 0);
                    }
                    if (item is SwamSpawnVent vent)
                    {
                        w.Write(!vent.benign);
                        w.Write((float)ventTimer.GetValue(vent));
                        w.Write((float)ventSpawn.GetValue(vent));
                        w.Write((int)ventCount.GetValue(vent));
                    }
                }
            }
        }

        public static DeviceFrame Read(BinaryReader r)
        {
            var device = new DeviceFrame {
                kind = r.Kind<Kind>(), room = r.Size(255), socket = r.Size(4095),
                dead = r.ReadBoolean(), discovery = Discovery.Read(r)
            };
            if (device.kind == Kind.None) throw new InvalidDataException("Invalid installation.");
            if (device.kind <= Kind.Defense)
            {
                device.health = r.Real();
                device.stunned = r.ReadBoolean();
                device.stun = r.Real();
            }
            device.active = r.ReadBoolean();
            switch (device.kind)
            {
                case Kind.Receiver:
                    device.responding = r.ReadBoolean();
                    device.strength = r.Kind<TransporterShipUpgrade.ReceiverStrengthEnum>();
                    device.next = r.Real(-10000000, 10000000);
                    break;
                case Kind.Vent:
                    device.elapsed = r.Real(0);
                    device.next = r.Real(0);
                    device.released = r.Range(0, 20);
                    break;
                case Kind.Inlet:
                    device.motor = GeneratorSound.Read(r);
                    device.grid = new int[r.Size(256)];
                    for (int i = 0; i < device.grid.Length; i++) device.grid[i] = r.Range(-1, 255);
                    break;
                case Kind.Pump:
                    device.propulsion = r.Range(0, 100000);
                    device.jump = r.Range(0, 100000);
                    device.fuelColor = ReadColor(r);
                    break;
                case Kind.Terminal: device.features = (TerminalFeatures)r.Range(0, 7); break;
                case Kind.Defense:
                    device.angle = r.Real();
                    device.initialSweep = r.ReadBoolean();
                    device.steps = r.Range(0, 255);
                    device.rotationSpeed = r.Real();
                    device.elapsed = r.Real();
                    break;
            }
            return device;
        }

        RoomItem Find()
        {
            var rooms = DungeonManager.Instance.rooms;
            var item = At(socket);
            if (item != null && TypeOf(item) == kind && room < rooms.Length && rooms[room]?.roomItems?.Contains(item) == true)
                return item;
            throw new InvalidDataException("Device layout differs from host in room " + room + ".");
        }

        void Route(DungeonPowerInlet inlet, DroneFrame[] crew)
        {
            var rooms = DungeonManager.Instance.rooms;
            bool changed = grid.Length != inlet.rooms.Count;
            for (int i = 0; i < grid.Length; i++)
            {
                if (grid[i] >= rooms.Length) throw new InvalidDataException("Invalid power connection.");
                if (!changed && (grid[i] < 0 ? null : rooms[grid[i]]) != inlet.rooms[i]) changed = true;
            }
            if (changed)
            {
                if (inlet.powered) EquipmentState.DisconnectInlet(inlet);
                inlet.rooms.Clear();
                foreach (int i in grid) if (i >= 0) inlet.rooms.Add(rooms[i]);
            }
            if (!active)
            {
                if (inlet.powered) EquipmentState.DisconnectInlet(inlet);
                return;
            }
            // Remote power can give way to a drone between two snapshots
            // without the listener ever seeing an unpowered inlet.
            var supplier = EquipmentState.GeneratorAt(crew, socket);
            if (inlet.powered)
            {
                if (EquipmentState.SuppliedBy(inlet, supplier)) return;
                EquipmentState.DisconnectInlet(inlet);
            }
            // PowerUp creates the spatial audio source and handles its fade.
            // The gear links are restored later, after room power is available.
            inlet.PowerUp(supplier);
        }

        public void Apply(bool powerPass, DroneFrame[] crew)
        {
            if (powerPass != (kind == Kind.Inlet)) return;
            var item = Find();
            discovery.Apply(item);
            bool stunnedNow = false, damagedNow = false;
            if (item is ICombatTarget target)
            {
                var hp = (IDamagableObject)item;
                if (hp.CurrentHitPoints != health)
                {
                    damagedNow = hp.CurrentHitPoints > health;
                    Authority.Set(item, "CurrentHitPoints", health);
                }
                stunnedNow = target.IsStunned != stunned;
                if (stunnedNow) Authority.Set(item, "IsStunned", stunned);
                if (target.TimeStunned != stun) Authority.Set(item, "TimeStunned", stun);
            }
            bool changed = dead != item.IsDead;
            if (changed) Authority.Set(item, "IsDead", dead);
            if (!dead && (changed || stunnedNow && !stunned)) MaterialFor(item, intact(item));
            if (item is DungeonPowerInlet inlet)
            {
                Route(inlet, crew);
                motor.Apply(inlet);
            }
            if (item is FuelAccess pump)
            {
                pump.hasBeenAccessedAtLeastOnce = active;
                pump.countPropulsionFuel = propulsion;
                pump.countJumpFuel = jump;
                // A cancelled pump can be accessed and still have fuel left.
                if (!dead && !stunned && pump.ActiveColor != fuelColor)
                {
                    pump.ActiveColor = fuelColor;
                    pump.SetActive();
                }
            }
            if (item is DungeonTerminal terminal)
            {
                if (terminal.supportsSurveyCommand != ((features & TerminalFeatures.Survey) != 0) ||
                    terminal.supportsShipScanCommand != ((features & TerminalFeatures.ShipScan) != 0) ||
                    terminal.supportsDefenseCommand != ((features & TerminalFeatures.Defense) != 0))
                    Array.Find(Devices.Terminals, t => t.Native == terminal).Configure(features);
                if (terminal.isActivated() != active)
                {
                    if (active) terminal.PowerUp(null);
                    else terminal.PowerDown(null);
                }
            }
            if (item is DungeonDefense defense)
            {
                if (defense.armed != active) defense.toggleArmed();
                sweep.SetValue(defense, initialSweep);
                turns.SetValue(defense, steps);
                direction.SetValue(defense, rotationSpeed);
                flash.SetValue(defense, elapsed);
                if (active && defense.Powered && !defense.IsStunned)
                    defense.GetComponent<Renderer>().material = elapsed > 0 && elapsed < 0.5f ? defense.disarmedMtl : defense.armedMtl;
                var model = defense.droneViewModel.transform;
                var rotation = model.eulerAngles;
                model.eulerAngles = new Vector3(rotation.x, rotation.y, angle);
            }
            if (item is TransporterReceiver receiver)
            {
                // An online receiver can temporarily lose its signal. BringOnline
                // sets IsResponding, so apply the actual signal afterwards.
                bool refresh = active == receiver.IsOffline || responding != receiver.IsResponding;
                if (active == receiver.IsOffline)
                {
                    if (active) receiver.BringOnline();
                    else receiver.TakeOffline();
                }
                if (responding != receiver.IsResponding) receiver.IsResponding = responding;
                var signal = SystemsFrame.Signal(receiver);
                if (signal != null)
                {
                    refresh |= signal.CurrentStrength != strength || outline(receiver.roomLocation) != strength;
                    signal.CurrentStrength = strength;
                    signal.delayUntilEventChange = next;
                    if (refresh)
                    {
                        if (responding && strength == TransporterShipUpgrade.ReceiverStrengthEnum.Weak) receiver.SetDamaged();
                        else if (responding) receiver.SetActive();
                        receiver.roomLocation.UpdateTransporterReceiver(strength);
                    }
                }
                if (refresh) receiver.RefreshIcon();
            }
            if (item is SwamSpawnVent vent)
            {
                vent.benign = !active;
                ventTimer.SetValue(vent, elapsed);
                ventSpawn.SetValue(vent, next);
                ventCount.SetValue(vent, released);
            }
            if (changed)
            {
                if (dead)
                {
                    // Native TakeDamage tints the overlays first, then puts
                    // the original destruction material back on the model.
                    showDead.Invoke(item, null);
                    MaterialFor(item, item.DeathMtl);
                }
                else if (active) item.SetActive();
                item.UpdateCameraView();
            }
            // Direct health and timer writes bypass TakeDamage and Stun.
            // Restore only their appearance, without a second alert or power cut.
            if (!dead && damagedNow)
            {
                MaterialFor(item, item.DamageMtl);
                item.SetDamaged();
            }
            if (!dead && stunnedNow && stunned)
                MaterialFor(item, item.StunMtl != null ? item.StunMtl : intact(item));
        }

        static void MaterialFor(RoomItem item, Material material)
        {
            if (material == null) return;
            if (item is FuelAccess pump) fuelMaterial(pump) = material;
            else item.GetComponent<Renderer>().material = material;
        }
    }
}
