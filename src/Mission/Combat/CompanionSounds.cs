using System;
using System.Collections.Generic;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal static partial class Presentation
    {
        static readonly FieldInfo bark = AccessTools.Field(typeof(DungeonManager), "_barkResponseTimeStamp");
        internal static float LastBark
        {
            get => (float)bark.GetValue(null);
            set => bark.SetValue(null, value);
        }
        internal static readonly AccessTools.FieldRef<DungeonManager, float> ShipIdle =
            AccessTools.FieldRefAccess<DungeonManager, float>("_ownedDbfNonBarkTimer");
        internal static readonly AccessTools.FieldRef<GalaxyMapManager, float> MapIdle =
            AccessTools.FieldRefAccess<GalaxyMapManager, float>("_ownedDbfNonBarkTimer");

        [HarmonyPatch]
        static class CompanionVoice
        {
            static readonly Dictionary<MethodBase, MissionEffect> voices = new Dictionary<MethodBase, MissionEffect> {
                { AccessTools.Method(typeof(DronesBestFriend), nameof(DronesBestFriend.PlayBarkSound)), MissionEffect.Bark },
                { AccessTools.Method(typeof(DronesBestFriend), nameof(DronesBestFriend.PlayGrowlSound)), MissionEffect.Growl },
                { AccessTools.Method(typeof(DronesBestFriend), nameof(DronesBestFriend.PlayWhineSound)), MissionEffect.Whine },
                { AccessTools.Method(typeof(DronesBestFriend), nameof(DronesBestFriend.PlayPantSound)), MissionEffect.Pant },
                { AccessTools.Method(typeof(BoardingShip), nameof(BoardingShip.PlayOwnedDbfBarkSound)), MissionEffect.ShipBark },
                { AccessTools.Method(typeof(BoardingShip), nameof(BoardingShip.PlayOwnedDbfWhineSound)), MissionEffect.ShipWhine },
                { AccessTools.Method(typeof(BoardingShip), nameof(BoardingShip.PlayOwnedDbfNonBarkSound)), MissionEffect.ShipIdle },
                { AccessTools.Method(typeof(GalaxyMapManager), nameof(GalaxyMapManager.PlayDbfNonBark)), MissionEffect.MapIdle }
            };

            static IEnumerable<MethodBase> TargetMethods() => voices.Keys;

            internal static AudioSource[] Sources(DronesBestFriend friend, MissionEffect cue)
            {
                switch (cue)
                {
                    case MissionEffect.Bark: return friend.BarkAudio;
                    case MissionEffect.Growl: return friend.GrowlAudio;
                    case MissionEffect.Whine: return friend.WhineAudio;
                    case MissionEffect.Pant: return friend.PantAudio;
                    default: return null;
                }
            }

            static AudioSource[] RescuedSources(MissionEffect cue)
            {
                if (cue == MissionEffect.MapIdle)
                    return GalaxyMapManager.Instance == null ? null : GalaxyMapManager.Instance.OwnedDbfSounds;
                var ship = BoardingShip.Instance;
                if (ship == null) return null;
                switch (cue)
                {
                    case MissionEffect.ShipBark: return ship.OwnedDbfBarkAudio;
                    case MissionEffect.ShipWhine: return ship.OwnedDbfWhineAudio;
                    case MissionEffect.ShipIdle: return ship.OwnedDbfNonBarkAudio;
                    default: return null;
                }
            }

            static void PlayRescued(AudioSource source, MissionEffect cue)
            {
                if (source == null) return;
                source.volume = cue == MissionEffect.MapIdle ? GameAudio.AmbienceVolume : GameAudio.AlertVolume;
                source.Play();
            }

            internal static void PlayRescued(WorldEvent effect)
            {
                var sources = RescuedSources(effect.Effect);
                if (sources != null && effect.Variant < sources.Length) PlayRescued(sources[effect.Variant], effect.Effect);
            }

            // Pick once at the native call site. Several clips can overlap,
            // and the host may be on a schematic with no local enemy audio.
            static bool Prefix(object __instance, MethodBase __originalMethod)
            {
                var game = NativePiloting.Game;
                if (game == null) return true;
                var cue = voices[__originalMethod];
                if (cue == MissionEffect.MapIdle ? game.Stage != Stage.Map && game.Stage != Stage.Boarding :
                    game.Stage != Stage.Mission || !World.IsLoaded) return true;
                if (!game.Hosting || game.Restoring || GameSync.Rebuilding) return false;
                var friend = __instance as DronesBestFriend;
                var clips = friend != null ? Sources(friend, cue) : RescuedSources(cue);
                var selected = CommonMethods.PickRandomItem(clips);
                if (selected == null) return false;
                int index = Array.IndexOf(clips, selected);
                if (friend != null)
                {
                    Actor(friend, cue, index);
                    if (GlobalSettings.cameraMode == CameraMode.Drone) Play(selected);
                }
                else
                {
                    game.Broadcast(new WorldEvent(EventKind.Effect) { Effect = cue, Variant = index });
                    PlayRescued(selected, cue);
                }
                return false;
            }
        }

        static readonly AccessTools.FieldRef<DronesBestFriend, AudioSource> walk =
            AccessTools.FieldRefAccess<DronesBestFriend, AudioSource>("_currentWalkAudio");

        [HarmonyPatch(typeof(DronesBestFriend), nameof(DronesBestFriend.StartWalkSound))]
        static class CompanionWalk
        {
            // Native animation entry chooses a sound only in drone view. Keep
            // the choice while on the schematic for other listeners.
            static void Postfix(DronesBestFriend __instance)
            {
                var clips = __instance.WalkAudio;
                if (NativePiloting.Game?.Hosting == true && clips != null && clips.Length > 0 && walk(__instance) == null)
                    walk(__instance) = clips[Time.frameCount % clips.Length];
            }
        }

        internal static int WalkSound(DronesBestFriend friend) => walk(friend) == null || friend.WalkAudio == null ?
            -1 : Array.IndexOf(friend.WalkAudio, walk(friend));

        internal static void ApplyWalk(DronesBestFriend friend, int index)
        {
            var clips = friend.WalkAudio;
            var selected = GlobalSettings.cameraMode == CameraMode.Drone && index >= 0 && clips != null && index < clips.Length ?
                clips[index] : null;
            if (walk(friend) == selected) return;
            friend.StopWalkAudio();
            if (selected == null) return;
            walk(friend) = selected;
            Play(selected);
        }
    }
}
