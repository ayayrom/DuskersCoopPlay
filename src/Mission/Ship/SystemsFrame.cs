using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // Fleet snapshots own installation and identity. In a mission, refresh only
    // existing instances so the game's registered command providers stay valid.
    internal sealed class SystemsFrame
    {
        static readonly FieldInfo ready = AccessTools.Field(typeof(TransporterShipUpgrade), "canJump");
        static readonly FieldInfo cooldown = AccessTools.Field(typeof(TransporterShipUpgrade), "timeTilNextJump");
        static readonly FieldInfo delayed = AccessTools.Field(typeof(TransporterShipUpgrade), "isProcessingDelayedJump");
        static readonly FieldInfo delay = AccessTools.Field(typeof(TransporterShipUpgrade), "delayBeforeJump");
        static readonly FieldInfo uses = AccessTools.Field(typeof(TransporterShipUpgrade), "allowedReceiverUses");
        static readonly FieldInfo destination = AccessTools.Field(typeof(TransporterShipUpgrade), "delayedTransportDestinationRoom");
        static readonly FieldInfo last = AccessTools.Field(typeof(RemotePowerShipUpgrade), "previousPowerInlet");
        static readonly FieldInfo receivers = AccessTools.Field(typeof(TransporterShipUpgrade), "receiverDataList");
        static readonly FieldInfo passengers = AccessTools.Field(typeof(TransporterShipUpgrade), "delayedTransportDroneList");
        static readonly FieldInfo outage = AccessTools.Field(typeof(TransporterShipUpgrade), "isDeadAir");
        static readonly FieldInfo restore = AccessTools.Field(typeof(TransporterShipUpgrade), "timerForceReceiverOnline");
        static readonly FieldInfo attempt = AccessTools.Field(typeof(TransporterShipUpgrade), "timerLastAttempt");
        static readonly FieldInfo retry = AccessTools.Field(typeof(TransporterShipUpgrade), "failSafe");
        static readonly FieldInfo stability = AccessTools.Field(typeof(TransporterShipUpgrade), "strengthErraticFactor");
        EquipmentState[] installed;
        bool deadAir, terminalAccessed;
        float idle, barkAge;
        float nextSignal, lastAttempt;
        int[] drones;
        bool canJump, jumping, canSignal, retryPending;
        float remaining, recharge, signalFactor;
        int signals, target, inlet;

        internal static TransporterShipUpgrade.ReceiverData Signal(TransporterReceiver receiver)
        {
            var system = ShipSystems.Get(ShipUpgradeType.Transporter);
            if (system == null) return null;
            foreach (var entry in (List<TransporterShipUpgrade.ReceiverData>)receivers.GetValue(system))
                if (entry.receiver == receiver) return entry;
            return null;
        }

        internal static void Write(BinaryWriter w)
        {
            // The first connection unlocks terminal commands for the rest of
            // the mission, even after the operator or upgrade disconnects.
            w.Write(TerminalManager.Instance != null && TerminalManager.Instance.TerminalAccessed);
            // The next host continues the current cooldown on its own clock.
            w.Write(Presentation.ShipIdle(DungeonManager.Instance));
            w.Write(UnityEngine.Mathf.Clamp(UnityEngine.Time.time - Presentation.LastBark, 0, 7));
            var items = ShipSystems.Installed;
            w.Size(items.Length, 32);
            foreach (var item in items)
            {
                EquipmentState.Write(w, item, -1);
                if (item is TransporterShipUpgrade transport)
                {
                    // Exhaustion stops receiver updates. The jump cooldown
                    // and the retry window are independent of that switch.
                    w.Write(transport.CanTransport);
                    w.Write((bool)retry.GetValue(item));
                    w.Write((float)stability.GetValue(item));
                    w.Write((bool)ready.GetValue(item));
                    w.Write((bool)delayed.GetValue(item));
                    w.Write((float)delay.GetValue(item));
                    w.Write((float)cooldown.GetValue(item));
                    w.Write((int)uses.GetValue(item));
                    w.Write((bool)outage.GetValue(item));
                    w.Write((float)restore.GetValue(item));
                    w.Write((float)attempt.GetValue(item));
                    var list = (List<Drone>)passengers.GetValue(item);
                    w.Size(list.Count, 128);
                    foreach (var drone in list) w.Write(drone == null ? 0 : drone.DroneNumber);
                    w.Write(FrameIndex<Room>.Find(DungeonManager.Instance.rooms, (Room)destination.GetValue(item)));
                }
                if (item is RemotePowerShipUpgrade)
                {
                    var source = (DungeonPowerInlet)last.GetValue(item);
                    w.Write(source == null ? -1 : FrameIndex<Room>.Find(DungeonManager.Instance.rooms, source.roomLocation));
                }
            }
        }

        internal static SystemsFrame Read(BinaryReader r)
        {
            var state = new SystemsFrame {
                terminalAccessed = r.ReadBoolean(), idle = r.Real(0, 420), barkAge = r.Real(0, 7),
                installed = new EquipmentState[r.Size(32)]
            };
            for (int i = 0; i < state.installed.Length; i++)
            {
                var item = state.installed[i] = EquipmentState.Read(r, -1, true);
                if (item.ShipType == ShipUpgradeType.Transporter)
                {
                    state.canSignal = r.ReadBoolean();
                    state.retryPending = r.ReadBoolean();
                    state.signalFactor = r.Real(0, 1);
                    state.canJump = r.ReadBoolean();
                    state.jumping = r.ReadBoolean();
                    state.remaining = r.Real();
                    state.recharge = r.Real();
                    state.signals = r.Range(-1);
                    state.deadAir = r.ReadBoolean();
                    state.nextSignal = r.Real();
                    state.lastAttempt = r.Real(-10000000, 10000000);
                    state.drones = new int[r.Size(128)];
                    for (int d = 0; d < state.drones.Length; d++) state.drones[d] = r.Range(0, 1024);
                    state.target = r.Range(-1, 255);
                }
                if (item.ShipType == ShipUpgradeType.RemotePower) state.inlet = r.Range(-1, 255);
            }
            return state;
        }

        internal void Apply()
        {
            if (TerminalManager.Instance != null) TerminalManager.Instance.TerminalAccessed = terminalAccessed;
            Presentation.ShipIdle(DungeonManager.Instance) = idle;
            Presentation.LastBark = UnityEngine.Time.time - barkAge;
            var rooms = DungeonManager.Instance.rooms;
            foreach (var state in installed)
            {
                var item = ShipSystems.Get(state.ShipType);
                if (item == null || item.Id != state.Id) throw new InvalidDataException("Ship upgrade mismatch.");
                state.Apply(item);
                if (item is TransporterShipUpgrade transport)
                {
                    if (target >= rooms.Length) throw new InvalidDataException("Unknown transporter room.");
                    if (transport.CanTransport != canSignal) Authority.Set(transport, "CanTransport", canSignal);
                    retry.SetValue(item, retryPending);
                    stability.SetValue(item, signalFactor);
                    ready.SetValue(item, canJump);
                    delayed.SetValue(item, jumping);
                    delay.SetValue(item, remaining);
                    cooldown.SetValue(item, recharge);
                    uses.SetValue(item, signals);
                    outage.SetValue(item, deadAir);
                    restore.SetValue(item, nextSignal);
                    attempt.SetValue(item, lastAttempt);
                    var list = (List<Drone>)passengers.GetValue(item);
                    list.Clear();
                    foreach (int number in drones)
                    {
                        var drone = number == 0 ? null : OrderSyntax.Find(number);
                        if (drone != null) list.Add(drone);
                    }
                    destination.SetValue(item, target < 0 ? null : rooms[target]);
                }
                if (item is RemotePowerShipUpgrade)
                {
                    if (inlet >= rooms.Length) throw new InvalidDataException("Unknown remote inlet.");
                    last.SetValue(item, inlet < 0 ? null : rooms[inlet].PowerInlet);
                }
            }
        }
    }
}
