using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;

namespace CoopPlay
{
    // A Collector holds drones outside the active registry. Their player records
    // and gathered cargo must survive until the game offers transport at exit.
    internal sealed class CollectorFrame
    {
        internal struct Credit
        {
            public int Gear;
            public DropItemType Type;
        }

        sealed class Passenger
        {
            public DroneFrame State;
            public CrewMember Member;
            public bool Listed;
        }

        static FieldInfo Field(string name) => AccessTools.Field(typeof(CollectorPermUpgrade), name);
        static readonly FieldInfo scrap = Field("collectedScrap"), probes = Field("collectedProbes"),
            equipment = Field("collectedDroppableItems");
        static readonly FieldInfo[] totals = Array.ConvertAll(new[] {
            "FleetDrones", "LootableDrones", "Scrap", "Probes", "Lure", "Mine", "Trap", "Stun"
        }, name => Field("countCollected" + name));
        static readonly FieldInfo removing = AccessTools.Field(typeof(DroneManager), "dronesToRemoveList");
        internal static List<Drone> Pending => (List<Drone>)removing.GetValue(DroneManager.Instance);

        // Punctures pass active drones to the wreck collector. This loses
        // their player records and can collide with a real wreck's number.
        [HarmonyPatch(typeof(Room), "VaporizePlayerDrones")]
        internal static class Breach
        {
            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
                Transpilers.MethodReplacer(instructions,
                    AccessTools.Method(typeof(CollectorPermUpgrade), nameof(CollectorPermUpgrade.CollectLootableDrone)),
                    AccessTools.Method(typeof(Breach), nameof(Collect)));

            static bool Collect(CollectorPermUpgrade collector, Drone drone) => NativePiloting.Game == null ?
                collector.CollectLootableDrone(drone) : drone.IsInSpace || collector.CollectFleetDrone(drone);
        }

        // Room.Update can pull a passenger a second time before deferred
        // removal, or after Reclaim restores the roster for exit. Keep
        // recovered crew out of the vacuum until they reach the ship.
        [HarmonyPatch(typeof(Drone), nameof(Drone.Vaporize))]
        internal static class Ejection
        {
            static void Postfix(Drone __instance)
            {
                if (NativePiloting.Game == null || !__instance.IsInSpace ||
                    !DroneManager.Instance.dronesList.Contains(__instance)) return;
                __instance.CurrentRoom = null;
                __instance.CurrentCorridor = null;
            }
        }

        // A direct puncture calls PullOutOfRoom immediately after Vaporize.
        // A moving drone's own Update can also put it back in the breached
        // room that same frame. Neither should simulate a stored passenger.
        [HarmonyPatch]
        internal static class Stowed
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Drone), "Update");
                yield return AccessTools.Method(typeof(Drone), nameof(Drone.PullOutOfRoom));
            }

            static bool Prefix(Drone __instance) => !__instance.IsInSpace || NativePiloting.Game == null;
        }

        // Depressurization and the room's regular update can see the same
        // mine, trap or stun charge until Unity destroys it at frame end.
        [HarmonyPatch(typeof(CollectorPermUpgrade), nameof(CollectorPermUpgrade.CollectDroppableItem))]
        internal static class RecoverDrop
        {
            static bool Prefix(DropableItem __0) => NativePiloting.Game == null || !__0.IsInSpace;
        }

        internal static CollectorPermUpgrade Current =>
            CollectorPermUpgrade.Instance != null && (GlobalSettings.GameState.ThePlayer.HasShipUpgradeInstalled(ShipUpgradeType.PermCollector) ||
                GlobalSettings.CommandeeringShip && (CollectorPermUpgrade.Instance.collectedFleetDrones != null ||
                    CollectorPermUpgrade.Instance.collectedLootableDrones != null)) ? CollectorPermUpgrade.Instance : null;
        Passenger[] passengers;
        int[] counts;
        byte[] stored;
        Credit[] credits;

        static void WriteDrones(BinaryWriter w, CollectorPermUpgrade collector, List<Drone> drones, bool salvage)
        {
            var roster = salvage ? DroneManager.Instance.LootableDronesList : DroneManager.Instance.dronesList;
            if (drones == null) return;
            foreach (var d in drones)
            {
                if (d == null) continue;
                bool listed = roster.Contains(d) && !Pending.Contains(d);
                w.Write(listed);
                if (listed) { w.Write(salvage); w.Write(d.DroneNumber); }
                else DroneFrame.Write(w, d, salvage);
                if (salvage) continue;
                var member = collector.collectedIDrones?.Find(x => x.InternalID == d.InternalID) ??
                    GlobalSettings.GameState.ThePlayer.Drones.Find(x => x.InternalID == d.InternalID);
                w.Write(member != null);
                if (member != null) CrewMember.Write(w, member);
            }
        }

        internal static void Write(BinaryWriter w)
        {
            var collector = Current;
            w.Write(collector != null);
            if (collector == null) return;
            foreach (var field in totals) w.Write((int)field.GetValue(collector));
            int count = 0;
            if (collector.collectedFleetDrones != null)
                foreach (var d in collector.collectedFleetDrones) if (d != null) count++;
            if (collector.collectedLootableDrones != null)
                foreach (var d in collector.collectedLootableDrones) if (d != null) count++;
            w.Size(count, 128);
            WriteDrones(w, collector, collector.collectedFleetDrones, false);
            WriteDrones(w, collector, collector.collectedLootableDrones, true);

            var piles = (List<LootItem>)scrap.GetValue(collector);
            w.Size(piles?.Count ?? 0, 4096);
            if (piles != null) foreach (var item in piles) w.Write((byte)SalvageFrame.Provenance(item));
            var items = new List<Credit>(GameSync.Active.RecoveredItems);
            var scouts = (List<ProbeItem>)probes.GetValue(collector);
            if (scouts != null)
                foreach (var probe in scouts)
                    if (!probe.IsDead && probe.DroppingUpgrade is BaseDroneUpgrade gear)
                        items.Add(new Credit { Gear = gear.Id, Type = DropItemType.Probe });
            var drops = (Dictionary<DropItemType, List<DropableItem>>)equipment.GetValue(collector);
            if (drops != null)
                foreach (var group in drops)
                    foreach (var drop in group.Value)
                        if (drop.DroppingUpgrade is BaseDroneUpgrade gear)
                            items.Add(new Credit { Gear = gear.Id, Type = group.Key });
            w.Size(items.Count, 1024);
            foreach (var item in items) { w.Write(item.Gear); w.Write((int)item.Type); }
        }

        internal static CollectorFrame Read(BinaryReader r, DroneFrame[] roster)
        {
            if (!r.ReadBoolean()) return null;
            var frame = new CollectorFrame { counts = Array.ConvertAll(totals, _ => r.Range(0, 1000000)),
                passengers = new Passenger[r.Size(128)] };
            var seen = new HashSet<int>();
            for (int i = 0; i < frame.passengers.Length; i++)
            {
                var passenger = frame.passengers[i] = new Passenger { Listed = r.ReadBoolean() };
                if (passenger.Listed)
                {
                    bool salvage = r.ReadBoolean();
                    int number = r.Range(1, 1024);
                    passenger.State = Array.Find(roster, d => d.Salvage == salvage && d.Number == number);
                }
                else passenger.State = DroneFrame.Read(r);
                var state = passenger.State;
                if (state == null || !seen.Add(state.Salvage ? -state.Number : state.Number) ||
                    !passenger.Listed && Array.Exists(roster, d => d.Salvage == state.Salvage && d.Number == state.Number))
                    throw new InvalidDataException("Inconsistent Collector roster.");
                if (!state.Salvage && r.ReadBoolean())
                {
                    passenger.Member = CrewMember.Read(r);
                    if (passenger.Member.Id != state.Id || passenger.Member.Number != state.Number)
                        throw new InvalidDataException("Inconsistent recovered drone.");
                }
            }
            frame.stored = new byte[r.Size(4096)];
            for (int i = 0; i < frame.stored.Length; i++)
                if ((frame.stored[i] = r.ReadByte()) > 3) throw new InvalidDataException("Invalid scrap origin.");
            frame.credits = new Credit[r.Size(1024)];
            for (int i = 0; i < frame.credits.Length; i++)
                frame.credits[i] = new Credit { Gear = r.Range(0), Type = r.Kind<DropItemType>() };
            return frame;
        }

        internal void Apply()
        {
            var collector = Current;
            // A newly acquired, empty permanent upgrade may not be mounted
            // locally until the exit loadout is applied after the world.
            if (collector == null && passengers.Length == 0 && stored.Length == 0 && credits.Length == 0 &&
                !Array.Exists(counts, count => count != 0)) return;
            if (collector == null) throw new InvalidDataException("Missing Collector.");
            var player = GlobalSettings.GameState.ThePlayer;
            var manager = DroneManager.Instance;
            var fleet = new List<Drone>();
            var salvage = new List<Drone>();
            var saved = new List<IDrone>();
            foreach (var passenger in passengers)
            {
                var state = passenger.State;
                var held = state.Salvage ? collector.collectedLootableDrones : collector.collectedFleetDrones;
                var roster = state.Salvage ? manager.LootableDronesList : manager.dronesList;
                var drone = held?.Find(d => d != null && d.DroneNumber == state.Number);
                var member = passenger.Member == null ? null : player.Drones.Find(d => d.InternalID == state.Id) ??
                    collector.collectedIDrones?.Find(d => d.InternalID == state.Id) ?? passenger.Member.Restore();
                if (passenger.Listed && member != null && !player.Drones.Contains(member)) player.Drones.Add(member);
                if (drone == null)
                {
                    drone = MotionSync.Resolve(state);
                    if (drone == null) throw new InvalidDataException("Missing recovered drone.");
                    if (!passenger.Listed)
                    {
                        drone.MoveToPosition(state.Position);
                        state.Apply(drone);
                        drone.droneUIObject?.Deactivate();
                    }
                }
                (state.Salvage ? salvage : fleet).Add(drone);
                if (passenger.Listed)
                {
                    if (!roster.Contains(drone)) roster.Add(drone);
                    continue;
                }
                if (drone == manager.CurrentDrone)
                {
                    var other = roster.Find(d => d != null && d != drone && !d.IsDead);
                    if (other != null) manager.SetDroneNumber(other.DroneNumber);
                }
                roster.Remove(drone);
                if (member != null)
                {
                    player.Drones.Remove(member);
                    saved.Add(member);
                }
            }
            Authority.Set(collector, "collectedFleetDrones", fleet.Count == 0 ? null : fleet);
            Authority.Set(collector, "collectedLootableDrones", salvage.Count == 0 ? null : salvage);
            Authority.Set(collector, "collectedIDrones", saved);
            for (int i = 0; i < totals.Length; i++) totals[i].SetValue(collector, counts[i]);
            var piles = new List<LootItem>(stored.Length);
            foreach (byte flags in stored) piles.Add(SalvageFrame.Stored(flags));
            scrap.SetValue(collector, piles.Count == 0 ? null : piles);
            GameSync.Active.RecoveredItems.Clear();
            GameSync.Active.RecoveredItems.AddRange(credits);
        }

        // Native Reclaim is invoked before confirmations, sometimes repeatedly.
        // Leave the passenger lists for GetDronesNotAbleToReturnToMotherShip,
        // but consume the pending credits only once, even after a canceled exit.
        [HarmonyPatch(typeof(CollectorPermUpgrade), "ReclaimCollectedItems")]
        internal static class Reclaim
        {
            static void Postfix(CollectorPermUpgrade __instance)
            {
                if (NativePiloting.Game?.Hosting != true || GameSync.Rebuilding) return;
                var collector = __instance;
                collector.collectedIDrones?.Clear();
                scrap.SetValue(collector, null);
                probes.SetValue(collector, null);
                equipment.SetValue(collector, null);
                var manager = DroneManager.Instance;
                foreach (var item in GameSync.Active.RecoveredItems)
                {
                    int index = item.Type == DropItemType.Probe ? 3 : item.Type == DropItemType.Lure ? 4 :
                        item.Type == DropItemType.ProximityMine ? 5 : item.Type == DropItemType.Trap ? 6 :
                        item.Type == DropItemType.StunBomb ? 7 : -1;
                    if (index < 0) continue;
                    foreach (var drone in manager.dronesList)
                    {
                        var gear = drone?.Upgrades.Find(g => g != null && g.Id == item.Gear);
                        if (!(gear is IDropperUpgrade dropper)) continue;
                        if (gear is ProbeUpgrade probe)
                        {
                            if (index != 3 || probe.Quantity >= probe.Capacity) break;
                            probe.AddItem(1);
                        }
                        else dropper.ExternalAdd();
                        totals[index].SetValue(collector, (int)totals[index].GetValue(collector) + 1);
                        break;
                    }
                }
                GameSync.Active.RecoveredItems.Clear();
            }
        }

        // The vanilla report counts probe references. A guest or promoted
        // host holds credits for destroyed objects and may also collect more
        // probes locally before the next attempt to leave.
        [HarmonyPatch(typeof(CollectorPermUpgrade), "GetMissionStatusString")]
        internal static class Report
        {
            static void Prefix(CollectorPermUpgrade __instance, out List<ProbeItem> __state)
            {
                __state = (List<ProbeItem>)probes.GetValue(__instance);
                var game = GameSync.Active;
                if (game == null || Current != __instance) return;
                int count = (int)totals[3].GetValue(__instance);
                foreach (var credit in game.RecoveredItems)
                    if (credit.Type == DropItemType.Probe) count++;
                if (count != 0)
                    probes.SetValue(__instance, new List<ProbeItem>(new ProbeItem[count + (__state?.Count ?? 0)]));
            }

            static void Finalizer(CollectorPermUpgrade __instance, List<ProbeItem> __state)
            {
                if (GameSync.Active != null && !ReferenceEquals(probes.GetValue(__instance), __state))
                    probes.SetValue(__instance, __state);
            }
        }
    }
}
