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
        bool dead, scanned, active, stunned;
        float health, stun, angle;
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
                    w.Write(item.WasScanned);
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
                    }
                    if (item is TransporterReceiver receiver) w.Write(!receiver.IsOffline);
                    if (item is SwamSpawnVent vent) w.Write(!vent.benign);
                }
            }
        }

        public static DeviceFrame Read(BinaryReader r)
        {
            var device = new DeviceFrame {
                kind = r.Kind<Kind>(), room = r.Size(255), ordinal = r.Size(4095),
                dead = r.ReadBoolean(), scanned = r.ReadBoolean()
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
                case Kind.Inlet:
                    device.grid = new int[r.Size(256)];
                    for (int i = 0; i < device.grid.Length; i++) device.grid[i] = r.Range(-1, 255);
                    break;
                case Kind.Pump:
                    device.propulsion = r.Range(0, 100000);
                    device.jump = r.Range(0, 100000);
                    break;
                case Kind.Terminal: device.features = (TerminalFeatures)r.Range(0, 7); break;
                case Kind.Defense: device.angle = r.Real(); break;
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
            if (item.WasScanned != scanned)
            {
                if (scanned) item.Scanned();
                else Authority.Set(item, "WasScanned", false);
            }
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
                var model = defense.droneViewModel.transform;
                var rotation = model.eulerAngles;
                model.eulerAngles = new Vector3(rotation.x, rotation.y, angle);
            }
            if (item is TransporterReceiver receiver && active == receiver.IsOffline)
            {
                if (active) receiver.BringOnline();
                else receiver.TakeOffline();
                receiver.RefreshIcon();
            }
            if (item is SwamSpawnVent vent) vent.benign = !active;
            if (changed)
            {
                if (dead) showDead.Invoke(item, null);
                else if (active) item.SetActive();
                item.UpdateCameraView();
            }
        }
    }
}
