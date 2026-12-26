using System.Collections.Generic;
using System.IO;
using HarmonyLib;

namespace CoopPlay
{
    internal sealed partial class DroneFrame
    {
        // PlaceLootableDrone mixes the room generator with Unity's random
        // stream. A missed spawn can change the model, voice and video feed
        // of every later wreck, including those recovered by the Collector.
        int model, cameraSeed, callSign;
        string cameraPreset;
        EngineTypeEnum engineType;
        float originalSpeed, pitchOffset;

        static void WriteWreck(BinaryWriter w, Drone d)
        {
            w.Write(d.DroneVisualIndex);
            w.Text(d.DVPName);
            w.Write(d.DVPSeed);
            w.Write(d.CSID);
            w.Write((int)d.engineType);
            w.Write(d.OriginalSpeed);
            w.Write(d.TraitPitchOffset);
        }

        void ReadWreck(BinaryReader r)
        {
            model = r.Range(0, 5);
            cameraPreset = r.GameName();
            cameraSeed = r.ReadInt32();
            callSign = r.Range(-1, 64);
            engineType = r.Kind<EngineTypeEnum>();
            originalSpeed = r.Real(0);
            pitchOffset = r.Real();
        }

        static DroneFrame placing;

        // Apply the host's choice before the game instantiates the model,
        // death materials and camera. Replacing just the index is too late.
        [HarmonyPatch(typeof(Drone), nameof(Drone.SetSelectedDroneVisual))]
        internal static class WreckVisual
        {
            static void Prefix(Drone __instance)
            {
                var state = placing;
                if (state == null) return;
                __instance.DroneName = state.Name;
                __instance.DroneVisualIndex = state.model;
                __instance.DVPName = state.cameraPreset;
                __instance.DVPSeed = state.cameraSeed;
            }

            // Native initialization reads a fresh seed for nonpositive values,
            // after a random preset roll for model 4. Negative seeds sent by
            // the host are valid and must reach the camera unchanged.
            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
                Transpilers.MethodReplacer(instructions, AccessTools.PropertyGetter(typeof(UnityEngine.Random), "seed"),
                    AccessTools.Method(typeof(WreckVisual), nameof(CameraSeed)));

            static int CameraSeed() => placing?.cameraSeed ?? UnityEngine.Random.seed;
        }

        internal Drone ResolveWreck(DroneManager manager)
        {
            var list = manager.LootableDronesList;
            var current = list.Find(d => d != null && d.DroneNumber == Number);
            if (current != null && current.DroneVisualIndex == model && current.DVPName == cameraPreset &&
                current.DVPSeed == cameraSeed &&
                current.CanBeFullyRepaired == Repairable &&
                current.CSID == callSign && current.engineType == engineType &&
                current.OriginalSpeed == originalSpeed && current.TraitPitchOffset == pitchOffset) return current;

            var rooms = DungeonManager.Instance.rooms;
            if (Room < 0 || Room >= rooms.Length) return current;
            int count = list.Count;
            placing = this;
            try { manager.PlaceLootableDrone(Number, rooms[Room], Position, true, Repairable); }
            finally { placing = null; }
            if (list.Count <= count) throw new InvalidDataException("Could not restore salvage drone.");
            var wreck = list[count];
            wreck.CSID = callSign;
            wreck.engineType = engineType;
            wreck.OriginalSpeed = originalSpeed;
            wreck.TraitPitchOffset = pitchOffset;
            if (current != null)
            {
                list.Remove(current);
                current.Vaporize(false);
            }
            return wreck;
        }
    }
}
