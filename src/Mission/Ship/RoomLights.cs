using System.IO;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal partial struct RoomFrame
    {
        static readonly AccessTools.FieldRef<Room, ColorBlinkManager> scan =
            AccessTools.FieldRefAccess<Room, ColorBlinkManager>("_blinkManager");
        enum Tint : byte { Powered, ScannedOn, ScannedOff }

        // Room.Update advances these lights only on the schematic. A host
        // using a drone camera must not freeze another operator's warnings.
        static void WriteLights(BinaryWriter w, Room room, State bits)
        {
            if ((bits & State.Schematic) == 0) return;
            if ((bits & State.ScanBlink) != 0)
            {
                var light = scan(room);
                w.Write((byte)(light.startColor == room.SchematicViewUnexploredOnMtl.color ? Tint.Powered :
                    light.startColor == room.SchematicViewScannedOnMtl.color ? Tint.ScannedOn : Tint.ScannedOff));
                BlinkFrame.Write(w, light, 0.2f);
            }
            if ((bits & State.PressureBlink) != 0) BlinkFrame.Write(w, pressure(room), 0.2f);
            if ((bits & State.RadiationBlink) != 0) BlinkFrame.Write(w, radiation(room), 0.2f);
        }

        void ReadLights(BinaryReader r)
        {
            if (!Has(State.Schematic)) return;
            if (Has(State.ScanBlink))
            {
                tint = (Tint)r.ReadByte();
                if (tint > Tint.ScannedOff) throw new InvalidDataException("Invalid scan highlight.");
                mapping.Read(r, 3);
            }
            if (Has(State.PressureBlink)) decompression.Read(r, 0, true);
            if (Has(State.RadiationBlink)) contamination.Read(r, 0, null);
        }

        void RenderLights(Room room)
        {
            if (!Has(State.Schematic) || GlobalSettings.cameraMode != CameraMode.Schematic) return;
            if (Has(State.ScanBlink))
            {
                if (!room.isScanning) Authority.Set(room, "isScanning", true);
                var start = tint == Tint.Powered ? room.SchematicViewUnexploredOnMtl :
                    tint == Tint.ScannedOn ? room.SchematicViewScannedOnMtl : room.SchematicViewScannedOffMtl;
                Paint(room.SVRoomStatusLayer, mapping.Apply(scan(room), start.color, Color.black, 0.2f, 3));
            }
            else if (room.isScanning)
            {
                if (scan(room).IsActive) scan(room).Stop();
                Authority.Set(room, "isScanning", false);
                room.SetSchematicViewMaterial();
            }
            if (Has(State.PressureBlink))
                Paint(room.SVEnvPressureStatusLayer, decompression.Apply(pressure(room),
                    room.DecompressedColorOn, room.DecompressedColorOff, 0.2f, 0));
            if (Has(State.RadiationBlink))
                Paint(room.SVEnvRadiationStatusLayer, contamination.Apply(radiation(room),
                    contamination.Discrete ? room.IrradiatedColorOn : (Color)baseColor.Invoke(room, null),
                    contamination.Discrete ? room.IrradiatedColorOff : room.SchematicViewExploredDestroyedMtl.color, 0.2f, 0));
        }

        void Paint(GameObject plane, Color? color)
        {
            if (plane == null || !color.HasValue) return;
            var value = color.Value;
            if (Boarding) value.a = BoardingShip.Instance.ShipAlpha;
            plane.GetComponent<Renderer>().material.color = value;
        }
    }
}
