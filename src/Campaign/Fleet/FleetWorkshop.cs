using System;
using DuskersAPI;

namespace CoopPlay
{
    // Only the host runs these operations. Recompute costs and eligibility
    // from the resolved native targets inside the fleet transaction.
    internal static class FleetWorkshop
    {
        static LocalPlayer Player => GlobalSettings.GameState.ThePlayer;

        internal static bool Accepts(FleetAction action) =>
            action == FleetAction.Modify || action == FleetAction.Craft || action == FleetAction.Scrap;

        internal static bool Execute(FleetEdit edit, object target)
        {
            switch (edit.Action)
            {
                case FleetAction.Scrap:
                    return Scrap(target);
                case FleetAction.Craft:
                    if (edit.Target != 0) return false;
                    if (edit.Detail == nameof(CraftGeneratorMod)) return Craft(new CraftGeneratorMod(), DroneUpgradeType.Generator);
                    if (edit.Detail == nameof(CraftGathererMod)) return Craft(new CraftGathererMod(), DroneUpgradeType.Gatherer);
                    if (edit.Detail == nameof(CraftTowMod)) return Craft(new CraftTowMod(), DroneUpgradeType.Tow);
                    return false;
                case FleetAction.Modify:
                    var type = edit.Detail == nameof(RepairShipSlotMod) && target == Player.MyShip ?
                        typeof(SlotInfo) : target.GetType();
                    foreach (var template in ModificationsHelper.GetModificationsForType(type))
                    {
                        if (template.GetType().Name != edit.Detail) continue;
                        var mod = template.CopyModification();
                        if (mod == null || ReferenceEquals(mod, template) || mod.GetType() != template.GetType()) return false;
                        mod.SetTarget(target);
                        if (!mod.CanApplyModToTarget() || !Pay(mod)) return false;
                        mod.ApplyModToTarget();
                        return true;
                    }
                    return false;
                default: return false;
            }
        }

        static bool Pay(IModification mod) => mod.ScrapCost <= 0 && Cargo.Add(Supply.Scrap, mod.ScrapCost).Succeeded;

        static bool Craft(IModification mod, DroneUpgradeType type) =>
            Cargo.Count(InventoryTypeEnum.DroneUpgrade) < Cargo.Capacity && Pay(mod) &&
            DroneAbilities.Grant(type, out _).Succeeded;

        static bool Scrap(object target)
        {
            if (!(target is IInventoryItem item)) return false;
            int value = ModificationsHelper.CalculateScrapValue(item);
            if (value <= 0) return false;
            if (target is NonVisualDrone drone)
            {
                if (!Player.Drones.Exists(d => d != drone && !d.IsDead && d.CurrentHitPoints > 0) ||
                    Cargo.Count(InventoryTypeEnum.DroneUpgrade) + drone.NumberOfUpgradesInstalled() > Cargo.Capacity)
                    return false;
                foreach (var upgrade in drone.Upgrades)
                    if (upgrade != null && !Player.AddToInventory(upgrade)) return false;
                drone.RemoveAllUpgrades();
                Player.Drones.Remove(drone);
                UniverseSaveFile.ClearGroup(drone.GroupKey);
            }
            else if (!ScrapUpgrade(item)) return false;
            int space = Math.Max(0, Cargo.Limit(Supply.Scrap) - Cargo.Get(Supply.Scrap));
            return Cargo.Add(Supply.Scrap, Math.Min(value, space)).Succeeded;
        }

        // Native scrapping removes installed gear in place. Storing it first
        // would require a spare cargo slot and trigger a separate fleet edit.
        static bool ScrapUpgrade(IInventoryItem item)
        {
            if (!(item is BaseUpgrade) || item is BaseShipUpgrade fixedSystem && fixedSystem.IsPermanentUpgrade)
                return false;
            if (Player.Inventory.Items.Contains(item)) return Cargo.Discard(item).Succeeded;
            if (item is BaseDroneUpgrade gear)
            {
                var owner = Player.Drones.Find(member => member.Upgrades.Contains(gear));
                if (owner == null) return false;
                owner.RemoveDroneUpgrade(gear);
                return !owner.Upgrades.Contains(gear);
            }
            if (!(item is BaseShipUpgrade system) || !Player.MyShip.InstalledInventory.Items.Contains(item))
                return false;
            var slot = Player.MyShip.GetSlotByUpgrade(system);
            if (slot == null) return false;
            slot.UnInstallUpgrade();
            if (Player.MyShip.InstalledInventory.Items.Contains(item)) return false;
            UniverseSaveFile.ClearGroup(item.GroupKey);
            return true;
        }
    }
}
