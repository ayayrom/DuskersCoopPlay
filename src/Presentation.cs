using DuskersAPI;
using HarmonyLib;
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
            mod.Patch(typeof(Spatial));
            mod.Patch(typeof(Alert));
            mod.Patch(typeof(Explosion));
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

        [HarmonyPatch(typeof(GameAudio), "PlaySFX", typeof(Sound), typeof(Vector3), typeof(float))]
        static class Spatial
        {
            static bool Prefix(Sound __0, Vector3 __1) =>
                !Shared(__0) || Send((int)__0, __1);
        }

        [HarmonyPatch(typeof(GameAudio), "Play2DSFX", typeof(Sound), typeof(GameObject), typeof(float), typeof(bool))]
        static class Alert
        {
            static bool Prefix(Sound __0) => !Shared(__0) || Send(128 + (int)__0, Vector3.zero);
        }

        [HarmonyPatch(typeof(Room), "ExplosionInRoom", typeof(float), typeof(DamageType), typeof(Vector3))]
        static class Explosion
        {
            static bool Prefix(Room __instance) => Send(Blast, __instance.transform.position);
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
