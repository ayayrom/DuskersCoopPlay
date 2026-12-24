using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;
using Category = MissionState.StateDataTypeEnum;
using Change = MissionState.ChangedDataStruct;

namespace CoopPlay
{
    // BeginExit is the point after all host confirmations, including abandonment and overflow.
    internal sealed class Departure
    {
        static Session Game => NativePiloting.Game;
        static DeploymentResult result;
        static bool replaying;
        internal static bool HullChanged { get; set; }
        internal static byte[] Locked => result?.Data;
        internal static bool Returning => result?.Returning == true;
        internal bool Takeover => takeover;
        static readonly System.Reflection.MethodInfo begin = AccessTools.Method(typeof(DungeonManager), "BeginExit");
        sealed class DeploymentResult
        {
            public Departure Frame;
            public byte[] Data;
            public bool Acknowledged, Returning;
        }

        int[] transported, collected, upgrades, ignored;
        bool takeover;
        float seconds;
        string report;
        Dictionary<Category, List<Change>> changes;
        public static string Summary => result?.Frame.report;

        public static void Install(ModContext mod)
        {
            mod.Patch(typeof(Commandeer));
            mod.Patch(typeof(Committed));
            mod.Patch(typeof(Countdown));
            mod.Patch(typeof(Statistics));
            mod.Patch(typeof(Report));
            mod.Patch(typeof(Continue));
        }

        public static void Clear()
        {
            result = null;
            HullChanged = false;
        }

        [HarmonyPatch(typeof(DungeonManager), "CommandeerCurrentDerelict")]
        static class Commandeer
        {
            static bool Prefix()
            {
                if (!NavigationGuard.HostAction) return false;
                if (Game?.Hosting == true) HullChanged = true;
                return true;
            }
        }

        public static void CatchUp(bool exiting)
        {
            if (Game?.Hosting != false || result?.Returning == true) return;
            if (result != null) result.Returning = true;
            if (exiting)
            {
                GameplayManager.Instance.ReturnToHomeShip();
                return;
            }

            // A reset, or an entire missed exit, has no local payout. Keep
            // the shared campaign loaded and let its new snapshot settle loot.
            if (DroneManager.Instance != null) DroneManager.Instance.CleanUpBeforeClose();
            GlobalSettings.CommandeeringShip = false;
            GlobalSettings.IsGamePaused = false;
            GalaxyMapManager.hasBoardedDungeon = false;
            GameplayManager.ResetPerDungeonState();
            UnityEngine.SceneManagement.SceneManager.LoadScene("GalaxyMapScene");
        }

        static int[] Numbers(List<Drone> drones) => drones == null ? new int[0] :
            drones.ConvertAll(d => d.DroneNumber).ToArray();

        [HarmonyPatch(typeof(DungeonManager), "BeginExit")]
        static class Committed
        {
            static void Prefix(List<Drone> __0, List<ShipUpgradeInGameObject> __1, List<Drone> __2)
            {
                if (replaying || Game?.Hosting != true || !Game.AllReady) return;
                result = new DeploymentResult { Frame = new Departure {
                    transported = Numbers(__0), collected = Numbers(__2),
                    ignored = Numbers(DroneManager.Instance.LootableDronesList.FindAll(d => d != null && d.ignoreOnExit)),
                    upgrades = __1 == null ? new int[0] : __1.ConvertAll(u => u.ThisUpgrade.Id).ToArray(),
                    seconds = MissionControl.Seconds, takeover = GlobalSettings.CommandeeringShip
                }};
            }

            static void Postfix(DungeonManager __instance)
            {
                if (!replaying && Game?.Hosting == true && result != null && result.Data == null && __instance.IsExiting)
                    result.Data = ExitManifest.Capture(result.Frame.takeover);
            }

            // Drone UsedThisMission flags are already cleared in the manifest.
            // Slots roll even if their upgrades were idle, so bypass just this
            // wear branch while playing an already committed extraction.
            static bool SkipWear(bool commandeering) => commandeering || replaying;
            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var flag = AccessTools.Field(typeof(GlobalSettings), "CommandeeringShip");
                foreach (var instruction in instructions)
                {
                    yield return instruction;
                    if (instruction.LoadsField(flag))
                        yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Call,
                            AccessTools.Method(typeof(Committed), nameof(SkipWear)));
                }
            }
        }

        [HarmonyPatch(typeof(DungeonManager), "ProcessExit")]
        static class Countdown
        {
            // Do not open a guest's locally calculated summary while waiting for the host.
            static bool Prefix() => Game == null || Game.Hosting || Summary != null;
        }

        [HarmonyPatch(typeof(DerelictStatisticsWindow), "ShowWindow")]
        static class Statistics
        {
            static void Prefix(ref Dictionary<Category, List<Change>> ___changedDataDict)
            {
                if (Game == null || result == null) return;
                if (Game.Hosting && result.Frame.changes == null) result.Frame.changes = ___changedDataDict;
                else ___changedDataDict = result.Frame.changes;
            }
        }

        [HarmonyPatch(typeof(LogUI), "ShowWindow", typeof(string), typeof(string), typeof(Color), typeof(int), typeof(float))]
        static class Report
        {
            static void Prefix(ref string __1, int __3)
            {
                if (__3 != 2 || result == null || Game == null) return;
                if (Game.Hosting && Summary == null) result.Frame.report = __1;
                else __1 = Summary;
            }
        }

        [HarmonyPatch(typeof(LogUI), "PumpUpdate")]
        static class Continue
        {
            static void Postfix(LogUI __instance, ref bool __result)
            {
                if (Game == null || __instance.Tag != 2 || !__result || Summary == null) return;
                result.Acknowledged = true;
                __result = false;
            }
        }

        public static void Tick(Session session)
        {
            if (result == null || result.Returning || !result.Acknowledged || session.Reconnecting) return;
            if (session.Stage == Stage.Exiting)
            {
                session.Ready();
                if (!session.AllReady) return;
            }
            else if (session.Hosting || session.Stage != Stage.Map) return;
            result.Returning = true;
            GameplayManager.Instance.ReturnToHomeShip();
        }

        static void List(BinaryWriter w, int[] ids)
        {
            w.Size(ids.Length, 256);
            foreach (var id in ids) w.Write(id);
        }

        static int[] List(BinaryReader r)
        {
            var ids = new int[r.Size(256)];
            for (int i = 0; i < ids.Length; i++) ids[i] = r.ReadInt32();
            return ids;
        }

        public static void Write(BinaryWriter w)
        {
            var frame = result?.Frame;
            w.Write(frame != null);
            if (frame == null) return;
            List(w, frame.transported);
            List(w, frame.collected);
            List(w, frame.upgrades);
            List(w, frame.ignored);
            w.Write(frame.takeover);
            w.Write(frame.seconds);
            w.Write(frame.report != null);
            if (frame.report == null) return;
            w.Display(frame.report);
            w.Size(frame.changes?.Count ?? 0, 64);
            if (frame.changes == null) return;
            foreach (var group in frame.changes)
            {
                w.Write((int)group.Key);
                w.Size(group.Value.Count, 256);
                foreach (var line in group.Value)
                {
                    w.Display(line.changeDesc);
                    w.Size(line.additionalInfo?.Count ?? 0, 64);
                    if (line.additionalInfo != null) foreach (string text in line.additionalInfo) w.Display(text);
                }
            }
        }

        public static Departure Read(BinaryReader r)
        {
            if (!r.ReadBoolean()) return null;
            var frame = new Departure {
                transported = List(r), collected = List(r), upgrades = List(r), ignored = List(r),
                takeover = r.ReadBoolean(), seconds = r.Real(0, 10000000)
            };
            if (!r.ReadBoolean()) return frame;
            frame.report = r.Display();
            frame.changes = new Dictionary<Category, List<Change>>();
            int groups = r.Size(64);
            for (int i = 0; i < groups; i++)
            {
                var key = r.Kind<Category>();
                var lines = new List<Change>();
                int count = r.Size(256);
                for (int j = 0; j < count; j++)
                {
                    string description = r.Display();
                    int fields = r.Size(64);
                    var details = fields > 0 ? new List<string>() : null;
                    for (int k = 0; k < fields; k++) details.Add(r.Display());
                    lines.Add(new Change(key, description, details));
                }
                frame.changes.Add(key, lines);
            }
            return frame;
        }

        static List<Drone> Drones(int[] numbers)
        {
            var group = new List<Drone>();
            var manager = DroneManager.Instance;
            foreach (int n in numbers)
            {
                var drone = manager.dronesList.Find(d => d != null && d.DroneNumber == n) ??
                    manager.LootableDronesList.Find(d => d != null && d.DroneNumber == n) ??
                    CollectorPermUpgrade.Instance?.collectedFleetDrones?.Find(d => d != null && d.DroneNumber == n) ??
                    CollectorPermUpgrade.Instance?.collectedLootableDrones?.Find(d => d != null && d.DroneNumber == n);
                if (drone != null) group.Add(drone);
            }
            return group;
        }

        public void Follow(byte[] data)
        {
            if (DungeonManager.Instance.IsExiting)
            {
                if (result != null && report != null) result.Frame = this;
                return;
            }
            if (!GlobalSettings.MissionStarted || result?.Returning == true) return;
            result = new DeploymentResult { Frame = this, Data = data };
            GlobalSettings.CommandeeringShip = takeover;
            GlobalSettings.MissionTime = seconds;
            if (MissionControl.IsPaused) MissionControl.Resume();
            foreach (var d in Drones(ignored)) d.ignoreOnExit = true;
            var items = new List<ShipUpgradeInGameObject>();
            foreach (var device in DungeonManager.Instance.ShipUpgrades)
                if (device?.ThisUpgrade != null && Array.IndexOf(upgrades, device.ThisUpgrade.Id) >= 0) items.Add(device);
            replaying = true;
            try { begin.Invoke(DungeonManager.Instance, new object[] { Drones(transported), items, Drones(collected) }); }
            finally { replaying = false; }
            if (!DungeonManager.Instance.IsExiting) throw new InvalidDataException("Could not resume extraction.");
        }
    }
}
