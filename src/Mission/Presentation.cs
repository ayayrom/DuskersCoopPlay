using DuskersAPI;
using HarmonyLib;
using UnityEngine;
using Sound = GameAudio.SoundEnum;

namespace CoopPlay
{
    // Banners play their own warning tones. Only one-shot mission sounds are
    // forwarded here. Continuous sources follow the current world snapshot.
    internal static partial class Presentation
    {
        static bool replay;

        public static void Install(ModContext mod)
        {
            mod.Patch(typeof(Activation));
            mod.Patch(typeof(Pry));
            mod.Patch(typeof(Deploy));
            mod.Patch(typeof(Retrieve));
            mod.Patch(typeof(Transport));
            mod.Patch(typeof(Destruct));
            mod.Patch(typeof(Approach));
            mod.Patch(typeof(Collision));
            mod.Patch(typeof(RadiationWarning));
            mod.Patch(typeof(ShipCreak));
            mod.Patch(typeof(Detonation));
            mod.Patch(typeof(Turret));
            mod.Patch(typeof(Defense));
            mod.Patch(typeof(Charge));
            mod.Patch(typeof(Ram));
            mod.Patch(typeof(Microphone));
            mod.Patch(typeof(Glitch));
            mod.Patch(typeof(CameraStatic.Trigger));
            mod.Patch(typeof(CompanionVoice));
            mod.Patch(typeof(CompanionWalk));
            mod.Patch(typeof(Detection));
            mod.Patch(typeof(DoorSound));
            mod.Patch(typeof(DoorColors));
            mod.Patch(typeof(DoorLabel));
            mod.Patch(typeof(DiscoveryColors));
            mod.Patch(typeof(CorridorDiscovery));
            mod.Patch(typeof(RestoreCorridor));
            mod.Patch(typeof(GeneratorSound.Destroyed));
            mod.Patch(typeof(GeneratorSound.Reconnect));
            mod.Patch(typeof(HiddenRoom));
            PresentationEvents.Playing.Subscribe(mod, sound =>
            {
                if (!sound.IsCancelled && !sound.Positional && Docking(sound.Sound) && !GlobalSettings.MissionStarted)
                {
                    Arrival(sound);
                    return;
                }
                if (Mic(sound.Sound) && !Microphone.Damage) return;
                if (!sound.IsCancelled && Shared(sound.Sound) &&
                    !Send(sound.Positional ? MissionEffect.Positional : MissionEffect.Flat, sound.Position, (int)sound.Sound))
                    sound.Cancel("Waiting for the host effect.");
            });
            PresentationEvents.Exploding.Subscribe(mod, blast =>
            {
                if (!blast.IsCancelled && !Send(MissionEffect.Blast, blast.Room.transform.position))
                    blast.Cancel("The host owns explosion damage.");
            });
            Hazards.Impact.Subscribe(mod, room => Send(MissionEffect.Impact, room.Center));
        }

        static bool Docking(Sound sound) => sound == Sound.Docking1 || sound == Sound.Docking2;
        // The first docking sound precedes the shared mission epoch, while
        // each game loads its briefing. Later redocking comes from the host.
        static void Arrival(SoundRequest sound)
        {
            var game = NativePiloting.Game;
            if (game?.Started != true) return;
            if (game.Restoring || GameSync.Rebuilding)
            {
                sound.Cancel("Restoring the existing mission.");
                return;
            }
            var target = GlobalSettings.GameState?.ThePlayer?.CurrentDockedDungeon;
            if (target == null || sound.Source == null) return;
            var cue = ((game.Seed ^ target.InternalId) & 1) == 0 ? Sound.Docking1 : Sound.Docking2;
            if (cue == sound.Sound) return;
            sound.Cancel("Using the crew's docking sound.");
            GameAudio.Play2DSFX(cue, sound.Source, sound.Volume, sound.SingleInstance);
        }

        static bool Mic(Sound sound) => sound >= Sound.Remote_MicGlitchA && sound <= Sound.Remote_MicStaticE;

        static bool Shared(Sound sound) =>
            sound == Sound.TerminalOn || sound == Sound.TerminalOff || sound == Sound.Schematic_Interface ||
            sound == Sound.FlagPlaced || sound == Sound.FlagRemoved || sound == Sound.WeaponTriggered ||
            Mic(sound) || Docking(sound) && GlobalSettings.MissionStarted ||
            sound >= Sound.ShipCreak1 && sound <= Sound.ShipOverload ||
            sound >= Sound.Remote_BruteScream1 && sound <= Sound.Remote_BruteScream4 ||
            sound >= Sound.Remote_ShipCreak1 && sound <= Sound.Remote_ItemDropped2 ||
            sound == Sound.Remote_BotShot || sound == Sound.Remote_Generator;

        // These actions play AudioSources directly and can happen between two
        // snapshots. Send the successful action even if the host is on the map.
        [HarmonyPatch(typeof(BaseDroneUpgrade), nameof(BaseDroneUpgrade.ActivateAbility))]
        static class Activation
        {
            static void Postfix(BaseDroneUpgrade __instance, bool __result)
            {
                if (!__result) return;
                if (__instance is GathererUpgrade) Cue(__instance.drone, MissionEffect.Pickup);
                if (__instance is TeleporterUpgrade) Cue(__instance.drone, MissionEffect.Teleport);
            }
        }

        [HarmonyPatch(typeof(BaseDroneUpgrade), nameof(BaseDroneUpgrade.UpgradeUsed))]
        static class Pry
        {
            static void Postfix(BaseDroneUpgrade __instance, bool __result)
            {
                if (__result && __instance is PryUpgrade) Cue(__instance.drone, MissionEffect.Pry);
            }
        }

        [HarmonyPatch]
        static class Deploy
        {
            static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                foreach (var method in AccessTools.GetDeclaredMethods(typeof(Drone)))
                    if (method.Name == nameof(Drone.Drop)) yield return method;
            }

            static void Postfix(Drone __instance, DropableItem __result)
            {
                if (__result == null || NativePiloting.Game?.Hosting != true) return;
                int choice = Views.Mode == CameraMode.Drone && __instance.dropSound != null &&
                    __instance.dropSound.clip == GameAudio.GetClip(Sound.Remote_ItemDropped2) ? 1 : 0;
                Cue(__instance, MissionEffect.Drop, choice);
            }
        }

        [HarmonyPatch]
        static class Retrieve
        {
            static System.Reflection.MethodBase TargetMethod() => AccessTools.FirstMethod(typeof(DroneItemDropper),
                m => m.Name == nameof(DroneItemDropper.Pickup) && m.GetParameters().Length == 5);

            static void Postfix(Drone ___drone, int __result)
            {
                if (__result > 0) Cue(___drone, MissionEffect.Pickup);
            }
        }

        [HarmonyPatch(typeof(TransporterShipUpgrade), "JumpDroneToRoom")]
        static class Transport
        {
            static void Prefix(Drone __0, out Room __state) => __state = __0.CurrentRoom;
            static void Postfix(Drone __0, Room __1, Room __state)
            {
                if (__state != __1 && __0.CurrentRoom == __1) Cue(__0, MissionEffect.Transport);
            }
        }

        [HarmonyPatch(typeof(Drone), nameof(Drone.SelfDestruct))]
        static class Destruct
        {
            static void Postfix(Drone __instance) => Cue(__instance, MissionEffect.SelfDestruct);
        }

        // Selecting a drone also plays its call sign, only for the local player.
        [HarmonyPatch(typeof(DroneBrain), nameof(DroneBrain.NavigateToObjectAndExecuteCommand))]
        static class Approach
        {
            static void Postfix(DroneBrain __instance) => Cue(__instance.ThisDrone, MissionEffect.CallSign);
        }

        internal static void Cue(Drone drone, MissionEffect cue, int variant = 0)
        {
            if (drone != null && drone.DroneNumber >= 1 && drone.DroneNumber <= PilotTable.Drones)
                Send(cue, Vector3.zero, variant, -drone.DroneNumber);
        }

        static bool Send(MissionEffect effect, Vector3 point, int variant = 0, int source = 0)
        {
            var game = NativePiloting.Game;
            if (replay || game == null || game.Stage != Stage.Mission || !World.IsLoaded) return true;
            if (Authority.Replica) return false;
            game.Broadcast(new WorldEvent(EventKind.Effect) {
                Effect = effect, Source = source, Variant = variant, X = point.x, Y = point.y, Z = point.z
            });
            return true;
        }

        // Collision checks also run during steering prediction. Keep the
        // correction local, and play a single impact chosen by the host.
        [HarmonyPatch(typeof(Drone), "EnforceNonPenetrationConstraint")]
        static class Collision
        {
            internal static readonly AccessTools.FieldRef<Drone, AudioSource> Source =
                AccessTools.FieldRefAccess<Drone, AudioSource>("asRCollision");

            static void Prefix(ref bool ___canPlayCollisionSound, out bool __state)
            {
                __state = ___canPlayCollisionSound && NativePiloting.Game?.Stage == Stage.Mission && World.IsLoaded;
                if (__state && Authority.Replica) ___canPlayCollisionSound = false;
            }

            static void Postfix(Drone __instance, bool __state, bool __result,
                ref bool ___canPlayCollisionSound, ref float ___timerDelayUntilNextCollisionPlay)
            {
                if (!__state) return;
                if (Authority.Replica)
                {
                    ___canPlayCollisionSound = true;
                    return;
                }
                if (!__result || __instance.CurrentRawSpeed < __instance.FixedMaxRawSpeed * 0.95f) return;
                var source = Source(__instance);
                if (source == null) return;
                int variant;
                if (!___canPlayCollisionSound)
                    variant = source.clip == GameAudio.GetClip(Sound.Remote_DroneCollide2) ? 1 :
                        source.clip == GameAudio.GetClip(Sound.Remote_DroneCollide3) ? 2 : 0;
                else
                {
                    // The native schematic path skips the sound and cooldown.
                    if (Views.Mode != CameraMode.Schematic || source.isPlaying) return;
                    ___canPlayCollisionSound = false;
                    ___timerDelayUntilNextCollisionPlay = 1f;
                    variant = Time.frameCount % 3;
                }
                Cue(__instance, MissionEffect.Collision, variant);
            }
        }

        static void Play(AudioSource source, Sound sound, float volume)
        {
            if (source == null) return;
            source.clip = GameAudio.GetClip(sound);
            source.volume = GameAudio.VolumeMultiplier(sound, volume);
            source.Play();
        }

        static void Play(AudioSource source)
        {
            if (source == null) return;
            source.volume = GameAudio.RemoteVolume;
            source.Play();
        }

        static void Play(Drone drone, MissionEffect cue, int variant)
        {
            if (cue == MissionEffect.Pickup && Views.Mode == CameraMode.Schematic)
                DungeonManager.Instance.PlayPickupSound();
            else if (drone != null)
            {
                if (cue == MissionEffect.SelfDestruct) Play(drone.explosionSound);
                else if (cue == MissionEffect.CallSign) drone.PlayCallSign();
                else if (cue == MissionEffect.Glitch && DroneManager.Instance.isGeneralGlitchEffectsInUse)
                    HUDCameraController.Instance.FireGlitchOnDamage(drone.DroneNumber);
                else if (Views.Mode == CameraMode.Drone)
                {
                    if (cue == MissionEffect.Pickup) drone.PlayPickupSound();
                    if (cue == MissionEffect.Collision)
                        Play(Collision.Source(drone), Sound.Remote_DroneCollide1 + variant, GameAudio.RemoteVolume);
                    if (cue == MissionEffect.Drop)
                        Play(drone.dropSound, Sound.Remote_ItemDropped1 + variant, GameAudio.RemoteVolume);
                    if (cue == MissionEffect.Pry) Play(drone.prySound);
                    if (cue == MissionEffect.Turret && !drone.IsDead && drone.turretSound != null &&
                        !drone.turretSound.isPlaying) Play(drone.turretSound);
                    if (cue == MissionEffect.Transport) Play(drone.transportSound);
                    if (cue == MissionEffect.Teleport) Play(drone.teleportSound);
                }
            }
        }

        internal static void Play(WorldEvent effect, EnemySync enemies)
        {
            if (effect.Rescued)
            {
                CompanionVoice.PlayRescued(effect);
                return;
            }
            Vector3 point = new Vector3(effect.X, effect.Y, effect.Z);
            if (effect.Effect == MissionEffect.Detection)
            {
                Detection.Receive(point);
                return;
            }
            if (effect.Effect == MissionEffect.Door)
            {
                if (Views.Mode == CameraMode.Drone) DoorSound.Receive(effect.Source - 1);
                return;
            }
            if (effect.Effect == MissionEffect.Blast || effect.Effect == MissionEffect.Impact)
            {
                // Never invoke ExplosionInRoom or DestroyByImpact on a replica.
                var drone = NativePiloting.Selected;
                if (Views.Mode == CameraMode.Drone && drone?.Room != null &&
                    drone.Room.Bounds.Contains(new Vector2(point.x, point.y))) drone.Native.StartShake();
                return;
            }
            if (effect.OnDrone)
            {
                Play(World.FindDrone(-effect.Source)?.Native, effect.Effect, effect.Variant);
                return;
            }
            if (effect.Effect != MissionEffect.Flat && effect.Effect != MissionEffect.Positional)
            {
                if (Views.Mode == CameraMode.Drone) PlayCombat(effect, enemies, point);
                return;
            }
            var sound = (Sound)effect.Variant;
            if (!Shared(sound)) return;
            replay = true;
            try
            {
                if (sound >= Sound.Remote_ShipCreak1 && sound <= Sound.Remote_ShipCreak3)
                    RadiationWarning.PlayRemote(sound);
                else if (sound >= Sound.ShipCreak1 && sound <= Sound.ShipCreak3)
                    ShipCreak.PlayAmbient(sound);
                else if (sound == Sound.Schematic_Interface) GameAudio.Play2DSFX(sound, GameAudio.InterfaceVolume);
                else if (Mic(sound)) GameAudio.Play2DSFX(sound, GameAudio.RemoteVolume);
                else if (effect.Effect == MissionEffect.Flat) GameAudio.Play2DSFX(sound);
                else if (Views.Mode == CameraMode.Drone) GameAudio.PlaySFX(sound, point);
            }
            finally { replay = false; }
        }
    }
}
