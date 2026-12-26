using System.IO;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal partial struct DoorFrame
    {
        // Door.Update advances the light in the viewer's current camera.
        // Transfer the active warning to that camera using its own palette.
        // The short blink on first sight belongs to the local viewer.
        struct Warning
        {
            enum Kind : byte { None, Damage, Seal, Disconnect }
            Kind kind;
            BlinkFrame phase;
            static readonly AccessTools.FieldRef<Door, Renderer> overlayA = RendererField("overlayARenderer");
            static readonly AccessTools.FieldRef<Door, Renderer> overlayB = RendererField("overlayBRenderer");
            static readonly AccessTools.FieldRef<Door, Renderer> fillA = RendererField("fillSVARenderer");
            static readonly AccessTools.FieldRef<Door, Renderer> fillB = RendererField("fillSVBRenderer");
            static AccessTools.FieldRef<Door, Renderer> RendererField(string name) =>
                AccessTools.FieldRefAccess<Door, Renderer>(name);
            static bool Remote => GlobalSettings.cameraMode == CameraMode.Drone;
            static ColorBlinkManager Current(Door door) => Remote ? cameraBlink(door) : blink(door);
            static float Cycle(Kind mode) => mode == Kind.Disconnect ? 0.1f : 0.2f;
            static int Count(Kind mode) => mode == Kind.Damage ? 2 : 0;
            static bool Hit(ColorBlinkManager light) =>
                light.IsActive && light.endColor == Color.red && BlinkFrame.Total(light) == 2;

            internal static void Write(BinaryWriter w, Door door)
            {
                var native = Current(door);
                var mode = !native.IsActive || door.IsDead || door.IsDisconnected ? Kind.None :
                    Hit(native) ? Kind.Damage : seal(door) ? Kind.Seal : Disconnecting(door) ? Kind.Disconnect : Kind.None;
                w.Write((byte)mode);
                if (mode != Kind.None) BlinkFrame.Write(w, native, Cycle(mode));
            }

            internal static Warning Read(BinaryReader r)
            {
                var value = new Warning { kind = (Kind)r.ReadByte() };
                if (value.kind > Kind.Disconnect) throw new InvalidDataException("Invalid door warning.");
                if (value.kind != Kind.None) value.phase.Read(r, Count(value.kind));
                return value;
            }

            internal void Apply(Door door)
            {
                var native = Current(door);
                if (kind == Kind.None)
                {
                    if (Hit(native))
                    {
                        native.Stop();
                        door.ForceSetDoorColorsRegardlessOfView();
                    }
                    return;
                }
                var manager = DungeonManager.Instance;
                var normal = !Remote ? door.SchematicViewColor : door.corridor.IsAirlock ?
                    (door.powered ? manager.DVPoweredAirlock : manager.DVUnPoweredAirlock) :
                    (door.powered ? manager.DVPoweredDoor : manager.DVUnPoweredDoor);
                bool losingPower = kind == Kind.Disconnect;
                var color = phase.Apply(native, losingPower ? door.DisconnectedColor : normal,
                    losingPower ? normal : Color.red, Cycle(kind), Count(kind));
                if (!color.HasValue) return;
                if (!Remote)
                {
                    door.sliderA.GetComponent<Renderer>().material.color = color.Value;
                    door.sliderB.GetComponent<Renderer>().material.color = color.Value;
                    if (fillA(door) != null) fillA(door).material.color = color.Value;
                    if (fillB(door) != null) fillB(door).material.color = color.Value;
                    if (door.corridor.labelTextObject != null) door.corridor.labelTextObject.color = color.Value;
                }
                if (overlayA(door) != null) overlayA(door).material.color = color.Value;
                if (overlayB(door) != null) overlayB(door).material.color = color.Value;
            }
        }
    }
}
