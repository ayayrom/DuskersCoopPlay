using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal static partial class Presentation
    {
        // Leave unrelated sources in these native methods untouched.
        static IEnumerable<CodeInstruction> ReplacePlay(IEnumerable<CodeInstruction> instructions,
            MethodInfo replacement, params FieldInfo[] sources)
        {
            var play = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.Play), System.Type.EmptyTypes);
            bool selected = false;
            foreach (var op in instructions)
            {
                if (selected && op.Calls(play))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Call, replacement);
                }
                else yield return op;
                selected = op.opcode == OpCodes.Ldfld && System.Array.IndexOf(sources, op.operand as FieldInfo) >= 0;
            }
        }

        // Applying a snapshot can reveal an item before the local proximity
        // check. Only a new discovery on the host should play its alert.
        [HarmonyPatch(typeof(DroneUIObject), "Update")]
        static class Detection
        {
            static readonly List<AudioSource> alerts = new List<AudioSource>();
            static readonly List<AudioSource> positional = new List<AudioSource>();

            internal static void Clear()
            {
                foreach (var source in alerts)
                    if (source != null) Object.Destroy(source);
                foreach (var source in positional)
                    if (source != null) Object.Destroy(source.gameObject);
                alerts.Clear();
                positional.Clear();
            }

            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
                ReplacePlay(instructions, AccessTools.Method(typeof(Detection), nameof(Detected)),
                    AccessTools.Field(typeof(DroneUIObject), "asRItemDetected"),
                    AccessTools.Field(typeof(DroneUIObject), "asSItemDetected"));

            static void Detected(AudioSource source, DroneUIObject item)
            {
                if (Send(MissionEffect.Detection, item.transform.position) && source != null) source.Play();
            }

            internal static void Receive(Vector3 point)
            {
                var clip = GameAudio.GetClip(GameAudio.SoundEnum.ItemDetected);
                if (clip == null) return;
                // Each native item can sound independently. Reuse idle
                // sources in both views. Timed destruction (including
                // PlayClipAtPoint) can cut an alert off on the next frame.
                bool remote = GlobalSettings.cameraMode == CameraMode.Drone;
                var camera = DroneManager.Instance.SchematicCamera;
                if (!remote && camera == null) return;
                var channels = remote ? positional : alerts;
                channels.RemoveAll(s => s == null);
                var source = channels.Find(s => !s.isPlaying && (remote || s.gameObject == camera.gameObject));
                if (source == null)
                {
                    var owner = remote ? new GameObject("Item detection") : camera.gameObject;
                    source = owner.AddComponent<AudioSource>();
                    source.playOnAwake = false;
                    source.spatialBlend = remote ? 1 : 0;
                    channels.Add(source);
                }
                if (remote)
                {
                    source.transform.position = point;
                    source.volume = GameAudio.VolumeMultiplier(GameAudio.SoundEnum.ItemDetected, GameAudio.InterfaceVolume);
                }
                source.clip = clip;
                source.Play();
            }
        }

        internal static void ClearAlerts() => Detection.Clear();

        [HarmonyPatch(typeof(Door), nameof(Door.swichCameraView))]
        static class DoorColors
        {
            static void Postfix(Door __instance, ref bool ___isBlinking)
            {
                // Failed doors skip the native camera refresh, leaving
                // white panels after the discovery blink has expired.
                if (GameSync.Active == null || !__instance.IsDead && !__instance.IsDisconnected) return;
                ___isBlinking = false;
                __instance.ForceSetDoorColorsRegardlessOfView();
            }
        }

        [HarmonyPatch]
        static class DoorLabel
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Door), nameof(Door.ForceSetDoorColorsRegardlessOfView));
                yield return AccessTools.Method(typeof(Corridor), nameof(Corridor.RefreshColors));
            }

            static void Postfix(object __instance)
            {
                if (GameSync.Active == null) return;
                // The door can be powered independently. The corridor still
                // repaints the label when discovery ends or the camera changes.
                var corridor = __instance is Door door ? door.corridor : (Corridor)__instance;
                if (corridor != null && !corridor.isWelded && corridor.labelTextObject != null)
                    DoorFrame.RefreshLabel(corridor);
            }
        }

        // An open and close can both finish between snapshots. Send each
        // transition, and keep calls made to restore the door state silent.
        [HarmonyPatch]
        internal static class DoorSound
        {
            static readonly AccessTools.FieldRef<Door, AudioSource> source =
                AccessTools.FieldRefAccess<Door, AudioSource>("asRDoorOpen");

            static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Door), nameof(Door.open), new[] { typeof(bool), typeof(bool) });
                yield return AccessTools.Method(typeof(Door), "CloseDoor");
            }

            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
                ReplacePlay(instructions, AccessTools.Method(typeof(DoorSound), nameof(Local)),
                    AccessTools.Field(typeof(Door), "asRDoorOpen"));

            static void Local(AudioSource audio, Door door)
            {
                // Layout generation opens a different random subset of doors
                // on each peer, even before World.IsLoaded becomes true.
                if (NativePiloting.Game == null) audio.Play();
                else if (NativePiloting.Game.Hosting && !GameSync.Rebuilding) PlayFromStart(audio);
            }

            static void PlayFromStart(AudioSource audio)
            {
                // Unity keeps the boarding seek position after the clip
                // ends. Later door movements must play the whole sound,
                // including when a former guest takes over hosting.
                if (audio == null || audio.clip == null) return;
                audio.time = 0;
                audio.Play();
            }

            internal static float BoardingTime(Door door)
            {
                var audio = source(door);
                return audio != null && audio.isPlaying ? audio.time : -1;
            }

            internal static void Board(Door door, float time)
            {
                var audio = source(door);
                if (audio == null || audio.clip == null || time < 0 || time >= audio.clip.length) return;
                audio.time = time;
                audio.Play();
            }

            static void Prefix(Door __instance, out DoorState __state) => __state = __instance.state;

            static void Postfix(Door __instance, DoorState __state)
            {
                if (__state == __instance.state || !GlobalSettings.MissionStarted ||
                    NativePiloting.Game?.Hosting != true || Authority.Replica || !World.IsLoaded) return;
                int index = System.Array.FindIndex(World.Doors, d => d.Native == __instance);
                if (index >= 0) Send(MissionEffect.Door, Vector3.zero, source: index + 1);
            }

            internal static void Receive(int index)
            {
                var doors = World.Doors;
                if (index >= 0 && index < doors.Length) PlayFromStart(source(doors[index].Native));
            }
        }

        // Discovery saves both icon colors and restores them at the end of
        // the blink, including on a camera switch. Power, damage or repairs
        // during that blink must change the saved color on each machine.
        [HarmonyPatch]
        static class DiscoveryColors
        {
            static readonly AccessTools.FieldRef<DroneUIObject, Color[]> schematic =
                AccessTools.FieldRefAccess<DroneUIObject, Color[]>("preBlinkColorsSV");
            static readonly AccessTools.FieldRef<DroneUIObject, Color[]> drone =
                AccessTools.FieldRefAccess<DroneUIObject, Color[]>("preBlinkColorsDV");

            static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (var name in new[] { "SetActive", "SetInactive", "SetDamaged", "SetDead" })
                    yield return AccessTools.Method(typeof(RoomItem), name);
            }

            static void Postfix(DroneUIObject ___droneUIObject, Renderer ___svOverlayObjectRenderer,
                Renderer ___dvOverlayObjectRenderer)
            {
                if (GameSync.Active == null || ___droneUIObject == null) return;
                Remember(___droneUIObject.UIObjectsSchematic, schematic(___droneUIObject), ___svOverlayObjectRenderer);
                Remember(___droneUIObject.UIObjects, drone(___droneUIObject), ___dvOverlayObjectRenderer);
            }

            static void Remember(GameObject[] icons, Color[] colors, Renderer overlay)
            {
                if (colors == null || icons == null || overlay == null) return;
                int index = System.Array.IndexOf(icons, overlay.gameObject);
                if (index >= 0 && index < colors.Length) colors[index] = overlay.material.color;
            }
        }

        // Both room discovery and the schematic setter can mark a corridor.
        // DoorFrame restores the host's discovery window after those setters.
        [HarmonyPatch(typeof(Corridor), "MarkAsDiscovered")]
        static class RestoreCorridor
        {
            static bool Prefix() => !NavigationGuard.Applying || !Authority.Replica;
        }

        // The overlay can rediscover a corridor while its first flash is
        // running. Native code samples the current fill as the color to keep,
        // so the timing of the second discovery used to dim it permanently.
        [HarmonyPatch(typeof(Corridor), "BlinkOnSchematic")]
        static class CorridorDiscovery
        {
            static void Prefix(Corridor __instance, ColorBlinkManager ___blinkManager, Color ___corridorOriginalColor)
            {
                if (GameSync.Active == null || ___blinkManager == null || !___blinkManager.IsActive) return;
                __instance.door.fillSVCorridor.GetComponent<Renderer>().material.color = ___corridorOriginalColor;
            }
        }

        // RefreshCameraView can skip FadeOut entirely. Leaving Show set on
        // the contents reveals a previous room on returning to a drone.
        [HarmonyPatch(typeof(Room), nameof(Room.Hide), new[] { typeof(bool) })]
        static class HiddenRoom
        {
            static void Postfix(Room __instance)
            {
                if (GameSync.Active == null || __instance.IsVisible || __instance is BoardingShip ||
                    __instance.roomItems == null) return;
                foreach (var item in __instance.roomItems)
                    if (item != null && item.Show) item.Show = false;
            }
        }
    }
}
