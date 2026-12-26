using System.IO;
using System.Reflection;
using HarmonyLib;

namespace CoopPlay
{
    // A scanner can reveal a single object before the room is explored.
    // The game uses the overlay's discovery flag for salvage and takeover.
    internal struct Discovery
    {
        static readonly FieldInfo overlay = AccessTools.Field(typeof(RoomItem), "droneUIObject");
        static readonly FieldInfo hardware = AccessTools.Field(typeof(ShipUpgradeInGameObject), "droneUIObject");
        static readonly MethodInfo scannedItem = AccessTools.PropertySetter(typeof(RoomItem), "WasScanned");
        bool found, scanned;

        internal static void Write(BinaryWriter w, bool visible, bool scanned) =>
            w.Write((byte)((visible ? 1 : 0) | (scanned ? 2 : 0)));

        internal static Discovery Read(BinaryReader r)
        {
            int value = r.ReadByte();
            if (value > 3) throw new InvalidDataException("Invalid scan state.");
            return new Discovery { found = (value & 1) != 0, scanned = (value & 2) != 0 };
        }

        internal static void Show(DroneUIObject ui, bool found)
        {
            if (ui == null || ui.Visible == found) return;
            if (found) ui.MakeVisible();
            else ui.Visible = false;
            ui.UpdateCameraView();
        }

        internal void Apply(RoomItem item)
        {
            if (scanned && !item.WasScanned) item.Scanned();
            if (!scanned && item.WasScanned) scannedItem.Invoke(item, new object[] { false });
            if (item.Found != found) Show((DroneUIObject)overlay.GetValue(item), found);
        }

        internal void Apply(ShipUpgradeInGameObject item)
        {
            if (scanned && !item.WasScanned) item.Scanned();
            if (!scanned && item.WasScanned) Authority.Set(item, "WasScanned", false);
            if (item.Found != found) Show((DroneUIObject)hardware.GetValue(item), found);
        }

        internal void Apply(Drone drone)
        {
            if (scanned && !drone.WasScanned) drone.Scanned();
            if (!scanned && drone.WasScanned) Authority.Set(drone, "WasScanned", false);
            Show(drone.droneUIObject, found);
        }
    }
}
