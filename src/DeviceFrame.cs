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
        int room, ordinal, propulsion, jump;
        int[] grid;
        TerminalFeatures features;
        bool dead, active, stunned;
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
        static readonly System.Reflection.FieldInfo ventTimer = AccessTools.Field(typeof(SwamSpawnVent), "timer");
        static readonly System.Reflection.FieldInfo ventSpawn = AccessTools.Field(typeof(SwamSpawnVent), "timeAtNextSpawn");
        static readonly System.Reflection.FieldInfo ventCount = AccessTools.Field(typeof(SwamSpawnVent), "enemiesReleased");
        static readonly System.Reflection.MethodInfo showDead = AccessTools.Method(typeof(RoomItem), "SetDead");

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

        // Same traversal as WriteAll, ignoring loose pickups and moving drones.
        internal static int Index(RoomItem target) => target == null ? -1 : Find(target, -1, out _);

        internal static RoomItem At(int index)
        {
            if (index < 0) return null;
            Find(null, index, out var item);
            return item;
        }

        static int Find(RoomItem target, int index, out RoomItem found)
        {
            found = null;
            int slot = 0;
            foreach (var room in DungeonManager.Instance.rooms)
            {
                if (room == null || room.roomItems == null) continue;
                foreach (var item in room.roomItems)
                {
                    if (item == null || TypeOf(item) == Kind.None) continue;
                    if (index < 0 ? item == target : slot == index)
                    {
                        found = item;
                        return slot;
                    }
                    slot++;
                }
            }
            return -1;
        }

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
                int socket = 0;
                foreach (var item in rooms[i].roomItems)
                {
                    if (item == null) continue;
                    var type = TypeOf(item);
                    if (type == Kind.None) continue;
                    w.Write((int)type);
                    w.Size(i, 255);
                    w.Size(socket++, 4095);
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
                        w.Size(inlet.rooms.Count, 256);
                        foreach (var connected in inlet.rooms) w.Write(Array.IndexOf(rooms, connected));
                    }
                    if (item is FuelAccess pump)
                    {
                        w.Write(pump.hasBeenAccessedAtLeastOnce);
                        w.Write(pump.countPropulsionFuel);
                        w.Write(pump.countJumpFuel);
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
                kind = r.Kind<Kind>(), room = r.Size(255), ordinal = r.Size(4095),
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
                    device.grid = new int[r.Size(256)];
                    for (int i = 0; i < device.grid.Length; i++) device.grid[i] = r.Range(-1, 255);
                    break;
                case Kind.Pump:
                    device.propulsion = r.Range(0, 100000);
                    device.jump = r.Range(0, 100000);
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
            int socket = 0;
            if (room < rooms.Length && rooms[room] != null && rooms[room].roomItems != null)
                foreach (var item in rooms[room].roomItems)
                    if (item != null && TypeOf(item) != Kind.None && socket++ == ordinal && TypeOf(item) == kind)
                        return item;
            throw new InvalidDataException("Device layout differs from host in room " + room + ".");
        }

        void Route(DungeonPowerInlet inlet)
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
                if (inlet.powered) inlet.PowerDown(null);
                inlet.rooms.Clear();
                foreach (int i in grid) if (i >= 0) inlet.rooms.Add(rooms[i]);
            }
            if (inlet.powered == active) return;
            if (active) inlet.PowerUp(null);
            else inlet.PowerDown(null);
        }

        public void Apply(bool powerPass)
        {
            if (powerPass != (kind == Kind.Inlet)) return;
            var item = Find();
            discovery.Apply(item);
            if (item is ICombatTarget target)
            {
                if (((IDamagableObject)item).CurrentHitPoints != health) Authority.Set(item, "CurrentHitPoints", health);
                if (target.IsStunned != stunned) Authority.Set(item, "IsStunned", stunned);
                if (target.TimeStunned != stun) Authority.Set(item, "TimeStunned", stun);
            }
            bool changed = dead != item.IsDead;
            if (changed) Authority.Set(item, "IsDead", dead);
            if (item is DungeonPowerInlet inlet) Route(inlet);
            if (item is FuelAccess pump)
            {
                pump.hasBeenAccessedAtLeastOnce = active;
                pump.countPropulsionFuel = propulsion;
                pump.countJumpFuel = jump;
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
                    defense.GetComponent<Renderer>().material = elapsed < 0.5f ? defense.disarmedMtl : defense.armedMtl;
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
                    refresh |= signal.CurrentStrength != strength;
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
                if (dead) showDead.Invoke(item, null);
                else if (active) item.SetActive();
                item.UpdateCameraView();
            }
        }
    }
}
