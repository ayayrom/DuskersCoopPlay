using System;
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
        EquipmentState[] installed;
        bool canJump, jumping;
        float remaining, recharge;
        int signals, target, inlet;

        internal static void Write(BinaryWriter w)
        {
            var items = ShipSystems.Installed;
            w.Size(items.Length, 32);
            foreach (var item in items)
            {
                EquipmentState.Write(w, item, -1);
                if (item is TransporterShipUpgrade)
                {
                    w.Write((bool)ready.GetValue(item));
                    w.Write((bool)delayed.GetValue(item));
                    w.Write((float)delay.GetValue(item));
                    w.Write((float)cooldown.GetValue(item));
                    w.Write((int)uses.GetValue(item));
                    w.Write(Array.IndexOf(DungeonManager.Instance.rooms, (Room)destination.GetValue(item)));
                }
                if (item is RemotePowerShipUpgrade)
                {
                    var source = (DungeonPowerInlet)last.GetValue(item);
                    w.Write(source == null ? -1 : Array.IndexOf(DungeonManager.Instance.rooms, source.roomLocation));
                }
            }
        }

        internal static SystemsFrame Read(BinaryReader r)
        {
            var state = new SystemsFrame { installed = new EquipmentState[r.Size(32)] };
            for (int i = 0; i < state.installed.Length; i++)
            {
                var item = state.installed[i] = EquipmentState.Read(r, -1, true);
                if (item.ShipType == ShipUpgradeType.Transporter)
                {
                    state.canJump = r.ReadBoolean();
                    state.jumping = r.ReadBoolean();
                    state.remaining = r.Real();
                    state.recharge = r.Real();
                    state.signals = r.Range(-1);
                    state.target = r.Range(-1, 255);
                }
                if (item.ShipType == ShipUpgradeType.RemotePower) state.inlet = r.Range(-1, 255);
            }
            return state;
        }

        internal void Apply()
        {
            var rooms = DungeonManager.Instance.rooms;
            foreach (var state in installed)
            {
                var item = ShipSystems.Get(state.ShipType);
                if (item == null || item.Id != state.Id) throw new InvalidDataException("Ship upgrade mismatch.");
                state.Apply(item);
                if (item is TransporterShipUpgrade)
                {
                    if (target >= rooms.Length) throw new InvalidDataException("Unknown transporter room.");
                    ready.SetValue(item, canJump);
                    delayed.SetValue(item, jumping);
                    delay.SetValue(item, remaining);
                    cooldown.SetValue(item, recharge);
                    uses.SetValue(item, signals);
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
