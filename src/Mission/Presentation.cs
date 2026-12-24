using DuskersAPI;
using UnityEngine;
using Sound = GameAudio.SoundEnum;

namespace CoopPlay
{
    // Banners play their own warning tones. Only one-shot mission sounds are
    // forwarded here. Engines, camera changes and menu feedback remain local.
    internal static class Presentation
    {
        const int Blast = -1, Impact = -2;
        static bool replay;

        public static void Install(ModContext mod)
        {
            PresentationEvents.Playing.Subscribe(mod, sound =>
            {
                if (!sound.IsCancelled && Shared(sound.Sound) &&
                    !Send((sound.Positional ? 0 : 128) + (int)sound.Sound, sound.Position))
                    sound.Cancel("Waiting for the host effect.");
            });
            PresentationEvents.Exploding.Subscribe(mod, blast =>
            {
                if (!blast.IsCancelled && !Send(Blast, blast.Room.transform.position))
                    blast.Cancel("The host owns explosion damage.");
            });
            Hazards.Impact.Subscribe(mod, room => Send(Impact, room.Center));
        }

        static bool Shared(Sound sound) =>
            sound >= Sound.ShipCreak1 && sound <= Sound.ShipOverload ||
            sound >= Sound.Remote_BruteScream1 && sound <= Sound.Remote_BruteScream4 ||
            sound >= Sound.Remote_ShipCreak1 && sound <= Sound.Remote_ItemDropped2 ||
            sound == Sound.Remote_BotShot || sound == Sound.Remote_Generator;

        static bool Send(int variant, Vector3 point)
        {
            var game = NativePiloting.Game;
            if (replay || game == null || game.Stage != Stage.Mission || !World.IsLoaded) return true;
            if (Authority.Replica) return false;
            game.Broadcast(new WorldEvent(EventKind.Effect) { Variant = variant, X = point.x, Y = point.y, Z = point.z });
            return true;
        }

        internal static void Play(WorldEvent effect)
        {
            Vector3 point = new Vector3(effect.X, effect.Y, effect.Z);
            if (effect.Variant == Blast || effect.Variant == Impact)
            {
                // Never invoke ExplosionInRoom or DestroyByImpact on a replica.
                var drone = World.SelectedDrone;
                if (Views.Mode == CameraMode.Drone && drone?.Room != null &&
                    drone.Room.Bounds.Contains(new Vector2(point.x, point.y))) drone.Native.StartShake();
                return;
            }
            bool flat = effect.Variant >= 128;
            var sound = (Sound)(flat ? effect.Variant - 128 : effect.Variant);
            if (!Shared(sound)) return;
            replay = true;
            try
            {
                if (flat) GameAudio.Play2DSFX(sound);
                else if (Views.Mode == CameraMode.Drone) GameAudio.PlaySFX(sound, point);
            }
            finally { replay = false; }
        }
    }
}
