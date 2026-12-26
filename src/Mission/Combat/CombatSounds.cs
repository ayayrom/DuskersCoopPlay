using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Duskers.EnemyStates;
using HarmonyLib;
using UnityEngine;
using Sound = GameAudio.SoundEnum;

namespace CoopPlay
{
    internal static partial class Presentation
    {
        // Damage plays a shared, throttled burst. The periodic interference
        // for a bad microphone is specific to the selected camera.
        [HarmonyPatch(typeof(Drone), "PlayRandomMicSound")]
        static class Microphone
        {
            internal static bool Damage;
            static void Prefix(bool ___isDelayUntilNextMicSound) => Damage = ___isDelayUntilNextMicSound;
            static void Finalizer() => Damage = false;
        }

        [HarmonyPatch(typeof(HUDCameraController), nameof(HUDCameraController.FireGlitchOnDamage))]
        static class Glitch
        {
            static void Postfix(int __0)
            {
                if (__0 >= 1 && __0 <= PilotTable.Drones && NativePiloting.Game?.Hosting == true)
                    Send(MissionEffect.Glitch, Vector3.zero, source: -__0);
            }
        }

        // The snapshot can remove the device before its one-shot sound arrives.
        // Keep the point and clip choice, never a reference to the spent device.
        [HarmonyPatch]
        static class Detonation
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(ProximityMineItem), nameof(ProximityMineItem.Detonate));
                yield return AccessTools.Method(typeof(StunItem), nameof(StunItem.Detonate));
            }

            static void Prefix(DropableItem __instance, out bool __state) => __state = !__instance.Destroyed;

            static void Postfix(DropableItem __instance, bool __state)
            {
                if (!__state || !__instance.Destroyed) return;
                var point = __instance.transform.position;
                if (__instance is ProximityMineItem mine)
                    Send(MissionEffect.Mine, point, Math.Max(0, Array.IndexOf(mine.explosionSoundArray, mine.explosionSound.clip)));
                else Send(MissionEffect.Stun, point);
            }
        }

        static void Actor(ICombatTarget actor, MissionEffect effect, int variant = 0)
        {
            if (NativePiloting.Game?.Hosting != true || Authority.Replica) return;
            int id = CombatSync.Id(actor);
            if (id != 0) Send(effect, Vector3.zero, variant, id);
        }

        // A short burst can start and end before the next applied frame.
        // Announce the leading edge once. The equipped slot sustains the loop.
        [HarmonyPatch(typeof(BruteTurretUpgrade), "OnUpdate")]
        static class Turret
        {
            static void Prefix(bool ___isFiring, out bool __state) => __state = ___isFiring;

            static void Postfix(BruteTurretUpgrade __instance, bool ___isFiring, bool __state)
            {
                if (!__state && ___isFiring) Cue(__instance.drone, MissionEffect.Turret);
            }
        }

        [HarmonyPatch(typeof(DungeonDefense), "Update")]
        static class Defense
        {
            static void Fired(DungeonDefense gun) => Actor(gun, MissionEffect.Defense);

            // After the native hit test succeeds and before the host camera
            // check, once for the volley even when several targets were hit.
            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var camera = AccessTools.Field(typeof(GlobalSettings), nameof(GlobalSettings.cameraMode));
                foreach (var op in instructions)
                {
                    if (op.LoadsField(camera))
                    {
                        yield return new CodeInstruction(OpCodes.Ldarg_0);
                        yield return CodeInstruction.Call(typeof(Defense), nameof(Fired));
                    }
                    yield return op;
                }
            }
        }

        [HarmonyPatch(typeof(StateCombatAttack), "MoveToAndAttackTarget")]
        static class Charge
        {
            static void Postfix(BaseEnemyBrain ____brain)
            {
                if (!(____brain.ThisEnemy is BruteEnemy brute) || !EnemyDecision.Charging(____brain)) return;
                int variant = 0;
                if (GlobalSettings.cameraMode == CameraMode.Drone)
                    for (int i = 0; i < 4; i++)
                        if (brute.bruteScreamSound.clip == GameAudio.GetClip(Sound.Remote_BruteScream1 + i)) variant = i;
                Actor(brute, MissionEffect.Charge, variant);
            }
        }

        [HarmonyPatch(typeof(StateCombatCharge), nameof(StateCombatCharge.Update))]
        static class Ram
        {
            static void Prefix(BaseEnemyBrain ____brain, out bool __state) => __state = ____brain.ChargeCooldownTimer <= 0;
            static void Postfix(BaseEnemyBrain ____brain, bool __state)
            {
                if (__state && ____brain.ChargeCooldownTimer > 0 && ____brain.ThisEnemy is BruteEnemy brute)
                    Actor(brute, MissionEffect.Ram);
            }
        }

        static void PlayCombat(WorldEvent effect, EnemySync enemies, Vector3 point)
        {
            if (effect.Effect == MissionEffect.Mine || effect.Effect == MissionEffect.Stun)
            {
                var drops = DroneItemDropper.Instance;
                // The static instance is just the last drone to wake. It can
                // have gone out the airlock before an existing mine goes off.
                if (drops == null)
                {
                    var drone = DroneManager.Instance.dronesList.Find(d => d != null);
                    if (drone != null) drops = drone.GetComponent<DroneItemDropper>();
                }
                if (drops == null) return;
                AudioClip clip;
                if (effect.Effect == MissionEffect.Mine)
                {
                    var clips = drops.minePrefab.GetComponent<ProximityMineItem>().explosionSoundArray;
                    if (effect.Variant >= clips.Length) return;
                    clip = clips[effect.Variant];
                }
                else clip = drops.stunPrefab.GetComponent<StunItem>().stunSound.clip;
                if (clip != null) AudioSource.PlayClipAtPoint(clip, point, GameAudio.RemoteVolume);
                return;
            }
            var actor = CombatSync.Find(enemies, effect.Source);
            if (effect.OnCompanion && actor is DronesBestFriend friend)
            {
                var sources = CompanionVoice.Sources(friend, effect.Effect);
                if (sources != null && effect.Variant < sources.Length) Play(sources[effect.Variant]);
                return;
            }
            if (effect.Effect == MissionEffect.Defense && actor is DungeonDefense defense)
                Play(defense.defenseFireSound);
            if (!(actor is BruteEnemy brute)) return;
            if (effect.Effect == MissionEffect.Ram) Play(brute.bruteHitSound);
            if (effect.Effect == MissionEffect.Charge && brute.bruteScreamSound != null)
            {
                brute.bruteScreamSound.clip = GameAudio.GetClip(Sound.Remote_BruteScream1 + effect.Variant);
                Play(brute.bruteScreamSound);
            }
        }
    }
}
