using DuskersAPI;
using HarmonyLib;
using UnityEngine;
using Sound = GameAudio.SoundEnum;

namespace CoopPlay
{
    internal static partial class Presentation
    {
        // A possible rupture warns drone listeners immediately. The second
        // creak uses the ship's ambient channel several seconds later.
        [HarmonyPatch(typeof(Room), nameof(Room.NaturalRadiateEvent))]
        static class RadiationWarning
        {
            static readonly AccessTools.FieldRef<DroneManager, AudioSource> source =
                AccessTools.FieldRefAccess<DroneManager, AudioSource>("asRShipCreak");
            static readonly AccessTools.FieldRef<DroneManager, Sound> choice =
                AccessTools.FieldRefAccess<DroneManager, Sound>("soundRShipCreak");

            static void Prefix(Room __instance, out bool __state) => __state = __instance.IsInPreNaturalRadiationState;

            static void Postfix(Room __instance, bool __state)
            {
                if (__state || !__instance.IsInPreNaturalRadiationState || NativePiloting.Game?.Hosting != true) return;
                var sound = Views.Mode == CameraMode.Drone ? choice(DroneManager.Instance) :
                    Sound.Remote_ShipCreak1 + Time.frameCount % 3;
                Send(MissionEffect.Flat, Vector3.zero, (int)sound);
            }

            internal static void PlayRemote(Sound sound)
            {
                if (Views.Mode != CameraMode.Drone) return;
                choice(DroneManager.Instance) = sound;
                Play(source(DroneManager.Instance), sound, GameAudio.RemoteVolume);
            }
        }

        [HarmonyPatch(typeof(DungeonManager), nameof(DungeonManager.PlayMothershipCreak))]
        static class ShipCreak
        {
            static readonly AccessTools.FieldRef<DungeonManager, AudioSource> source =
                AccessTools.FieldRefAccess<DungeonManager, AudioSource>("asMotherShipShipCreak");
            static readonly AccessTools.FieldRef<DungeonManager, Sound> choice =
                AccessTools.FieldRefAccess<DungeonManager, Sound>("soundShipCreak");

            static void Postfix(Sound ___soundShipCreak) => Send(MissionEffect.Flat, Vector3.zero, (int)___soundShipCreak);

            internal static void PlayAmbient(Sound sound)
            {
                var dungeon = DungeonManager.Instance;
                choice(dungeon) = sound;
                Play(source(dungeon), sound, GameAudio.AmbienceVolume);
                dungeon.RefreshAfterDroneChange();
            }
        }
    }
}
