using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;

namespace CoopPlay
{
    // A slot carries its item identity, so moving an item never rerolls charges or wear.
    internal sealed partial class EquipmentState
    {
        public int Id, Slot, Quantity, Missions, Uses, TravelDays, BreakDays;
        public DroneUpgradeType DroneType;
        public ShipUpgradeType ShipType;
        public bool Ship, Active, Powered, Used, Armed, Safety;
        public BrokenStateEnum Condition;
        public ModificationStorageIdEnum Mods;
        public float Power, Health, Maximum, Wear, Cooldown, BreakTime, ErrorTime, ErrorMissions, PostError;
        static readonly System.Reflection.FieldInfo active = AccessTools.Field(typeof(BaseDroneUpgrade), "_isActivated");
        static readonly System.Reflection.FieldInfo powered = AccessTools.Field(typeof(BaseDroneUpgrade), "_poweredUp");

        public static void Write(BinaryWriter w, BaseUpgrade item, int slot)
        {
            w.Write(slot);
            w.Write((int)item.BrokenState);
            w.Write((int)item.AppliedModifications);
            w.Write(item is BaseShipUpgrade);
            if (item is BaseShipUpgrade ship)
            {
                w.Write(ship.Id);
                w.Write((int)ship.UpgradeType);
                w.Write(ship.NumMissions);
                w.Write(ship.BreakProbability);
                w.Write(ship.UsedThisMission);
                w.Write((ship as IStorageUpgrade)?.Quantity ?? 0);
                w.Write(ship.UsedMissionCount);
                w.Write(ship.DaysTraveled);
                w.Write(ship.DaysTraveledUntilBreaks);
                return;
            }
            var d = (BaseDroneUpgrade)item;
            w.Write(d.Id);
            w.Write((int)d.Definition.Type);
            w.Write(d.NumMissions);
            w.Write(d.BreakProbability);
            w.Write(d.UsedThisMission);
            w.Write(d.BreakTime);
            w.Write(d.ErrorTime);
            w.Write(d.ErrorMissions);
            w.Write(d.TimeInMissionPostErrorMision);
            w.Write(d.CooldownTimer);
            w.Write(d.IsActivated);
            w.Write(d.PoweredUp);
            w.Write(d is IWeapon weapon && weapon.isArmed());
            w.Write(d is IWeapon gun && gun.isSaftey());
            w.Write((d as IStorageUpgrade)?.Quantity ?? 0);
            w.Write((d as IPoweredObject)?.CurrentPower ?? 0);
            w.Write((d as IDamagableObject)?.CurrentHitPoints ?? 0);
            w.Write((d as IDamagableObject)?.TotalHitpoints ?? 0);
        }

        public static EquipmentState Read(BinaryReader r, int lastSlot, bool? ship = null)
        {
            var item = new EquipmentState {
                Slot = r.Range(-1, lastSlot), Condition = r.Kind<BrokenStateEnum>(),
                Mods = (ModificationStorageIdEnum)r.ReadInt32(), Ship = r.ReadBoolean(), Id = r.Range(0, int.MaxValue - 1)
            };
            if (ship.HasValue && item.Ship != ship.Value) throw new InvalidDataException("Wrong upgrade category.");
            if (item.Ship) item.ShipType = r.Kind<ShipUpgradeType>();
            else item.DroneType = r.Kind<DroneUpgradeType>();
            item.Missions = r.Range(0);
            item.Wear = r.Real();
            item.Used = r.ReadBoolean();
            if (item.Ship)
            {
                item.Quantity = r.Range(-1, 1000000);
                item.Uses = r.Range(-1);
                item.TravelDays = r.Range(-1);
                item.BreakDays = r.Range(-1);
            }
            else
            {
                item.BreakTime = r.Real();
                item.ErrorTime = r.Real();
                item.ErrorMissions = r.Real();
                item.PostError = r.Real();
                item.Cooldown = r.Real();
                item.Active = r.ReadBoolean();
                item.Powered = r.ReadBoolean();
                item.Armed = r.ReadBoolean();
                item.Safety = r.ReadBoolean();
                item.Quantity = r.Range(-1, 1000000);
                item.Power = r.Real();
                item.Health = r.Real();
                item.Maximum = r.Real();
            }
            return item;
        }

        public BaseUpgrade Create()
        {
            BaseUpgrade item = Ship ? (BaseUpgrade)ShipUpgradeFactory.CreateUpgrade(ShipType, Id) :
                DroneUpgradeFactory.CreateUpgradeInstance(DroneType, Id);
            if (item == null) throw new InvalidDataException("Unsupported equipment type.");
            Apply(item);
            return item;
        }

        // Native swap UI refreshes both panels, but terminal transfers and
        // incoming snapshots use the slot setters directly on each machine.
        [HarmonyPatch]
        internal static class SlotChanges
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Drone), nameof(Drone.AddDroneUpgrade),
                    new[] { typeof(int), typeof(BaseDroneUpgrade) });
                yield return AccessTools.Method(typeof(Drone), nameof(Drone.RemoveDroneUpgrade),
                    new[] { typeof(int), typeof(bool) });
            }

            static void Postfix(Drone __instance)
            {
                if (NativePiloting.Game != null && GlobalSettings.MissionStarted) RefreshPanels(__instance);
            }
        }

        static void RefreshPanels(Drone drone)
        {
            var manager = DroneManager.Instance;
            SchematicViewCanvas.Instance?.RefreshDrone(drone.DroneNumber);
            if (manager != null && manager.CurrentDrone == drone && manager.currentDronePanel != null)
                manager.currentDronePanel.UpgradesChanged = true;
        }

        public void Apply(BaseUpgrade item)
        {
            if (item.BrokenState != Condition) item.OverrideBrokenState(Condition);
            item.AppliedModifications = Mods;
            if (item is BaseShipUpgrade s)
            {
                s.NumMissions = Missions;
                s.BreakProbability = Wear;
                s.UsedThisMission = Used;
                s.UsedMissionCount = Uses;
                if (s.DaysTraveled != TravelDays) Authority.Set(s, "DaysTraveled", TravelDays);
                s.DaysTraveledUntilBreaks = BreakDays;
                if (s is IStorageUpgrade charges && charges.Quantity != Quantity) charges.OverrideQuantity(Quantity);
                return;
            }
            var d = (BaseDroneUpgrade)item;
            d.NumMissions = Missions;
            d.BreakProbability = Wear;
            d.UsedThisMission = Used;
            d.BreakTime = BreakTime;
            d.ErrorTime = ErrorTime;
            d.ErrorMissions = ErrorMissions;
            d.TimeInMissionPostErrorMision = PostError;
            d.CooldownTimer = Cooldown;
            bool refresh = d.IsActivated != Active || d.PoweredUp != Powered;
            if (d.IsActivated != Active) active.SetValue(d, Active);
            if (d.PoweredUp != Powered) powered.SetValue(d, Powered);
            if (d is IWeapon weapon && (weapon.isArmed() != Armed || weapon.isSaftey() != Safety))
            {
                AccessTools.Field(d.GetType(), "state").SetValue(d, Safety ? UpgradeState.SafteyMode :
                    Armed ? UpgradeState.Armed : UpgradeState.Disarmed);
                refresh = true;
            }
            if (refresh && d.drone != null && DroneManager.Instance != null)
            {
                if (d is IUpdateCameraView view) view.UpdateCameraView();
                RefreshPanels(d.drone);
            }
            if (d is IStorageUpgrade storage && storage.Quantity != Quantity) storage.OverrideQuantity(Quantity);
            if (d is IPoweredObject battery && battery.CurrentPower != Power) battery.OverridePower(Power);
            if (d is IDamagableObject hp && d is IOverrideHitpoints change)
            {
                if (hp.TotalHitpoints != Maximum) change.OverrideTotalHitpoints(Maximum);
                if (hp.CurrentHitPoints != Health) change.OverrideCurrentHitpoints(Health);
            }
        }

        static readonly FieldInfo remaining = AccessTools.Field(typeof(BaseDroneUpgrade), "_abilityActivationTimeLeft");
        static readonly FieldInfo teleportReady = AccessTools.Field(typeof(TeleporterUpgrade), "canJump");
        static readonly FieldInfo teleportDelay = AccessTools.Field(typeof(TeleporterUpgrade), "timeTilNextJump");
        static readonly FieldInfo shieldDelay = AccessTools.Field(typeof(ShieldUpgrade), "rechargeDelayTimer");
        static readonly FieldInfo stealthDelay = AccessTools.Field(typeof(StealthUpgrade), "rechargeDelayTimer");
        static readonly FieldInfo stealthWaiting = AccessTools.Field(typeof(StealthUpgrade), "delayRechargeState");
        static readonly FieldInfo sonicWaiting = AccessTools.Field(typeof(SonicUpgrade), "_delayRechargeState");
        static readonly FieldInfo fuelDelay = AccessTools.Field(typeof(GathererUpgrade), "timerTilNextFuel");
        static readonly FieldInfo fuelCount = AccessTools.Field(typeof(GathererUpgrade), "currentFuelObtained");
        static readonly FieldInfo fuelKind = AccessTools.Field(typeof(GathererUpgrade), "currentFuelType");
        static readonly FieldInfo bruteShot = AccessTools.Field(typeof(BruteTurretUpgrade), "lastAttackTime");
        static readonly FieldInfo swarmShot = AccessTools.Field(typeof(SwarmTurretUpgrade), "lastAttackTime");
        float activation, delay;
        bool ready, charging;
        int acquired, fuel;

        // These clocks are meaningful only on a deployed drone. Keep them out
        // of campaign snapshots and never restart the upgrade's Update loop.
        static void WriteTimers(BinaryWriter w, BaseDroneUpgrade item)
        {
            w.Write((float)remaining.GetValue(item));
            WriteConnection(w, item);
            switch (item.Definition.Type)
            {
                case DroneUpgradeType.BruteTurret:
                case DroneUpgradeType.SwarmTurret:
                    var shot = item.Definition.Type == DroneUpgradeType.BruteTurret ? bruteShot : swarmShot;
                    w.Write(UnityEngine.Time.time - (float)shot.GetValue(item));
                    break;
                case DroneUpgradeType.Teleporter:
                    w.Write((bool)teleportReady.GetValue(item));
                    w.Write((float)teleportDelay.GetValue(item));
                    break;
                case DroneUpgradeType.Gatherer:
                    w.Write((float)fuelDelay.GetValue(item));
                    w.Write((int)fuelCount.GetValue(item));
                    w.Write((int)fuelKind.GetValue(item));
                    break;
                case DroneUpgradeType.Shield: w.Write((float)shieldDelay.GetValue(item)); break;
                case DroneUpgradeType.StealthField:
                case DroneUpgradeType.Sonic:
                    bool stealth = item.Definition.Type == DroneUpgradeType.StealthField;
                    if (stealth) w.Write((float)stealthDelay.GetValue(item));
                    w.Write((bool)(stealth ? stealthWaiting : sonicWaiting).GetValue(item));
                    w.Write(((IPoweredObject)item).IsCharging);
                    break;
            }
        }

        void ReadTimers(BinaryReader r)
        {
            activation = r.Real();
            ReadConnection(r);
            switch (DroneType)
            {
                case DroneUpgradeType.BruteTurret:
                case DroneUpgradeType.SwarmTurret: delay = r.Real(-10000000, 10000000); break;
                case DroneUpgradeType.Teleporter: ready = r.ReadBoolean(); delay = r.Real(); break;
                case DroneUpgradeType.Gatherer:
                    delay = r.Real();
                    acquired = r.Range(0);
                    fuel = r.Range(-1, 1);
                    break;
                case DroneUpgradeType.Shield: delay = r.Real(); break;
                case DroneUpgradeType.StealthField:
                case DroneUpgradeType.Sonic:
                    if (DroneType == DroneUpgradeType.StealthField) delay = r.Real();
                    ready = r.ReadBoolean();
                    charging = r.ReadBoolean();
                    break;
            }
        }

        internal bool Matches(BaseDroneUpgrade item)
        {
            if (item == null || item.Id != Id || item.Definition.Type != DroneType ||
                Math.Abs(item.CooldownTimer - Cooldown) > 0.1f) return false;
            switch (DroneType)
            {
                case DroneUpgradeType.Teleporter:
                    return (bool)teleportReady.GetValue(item) == ready &&
                        Math.Abs((float)teleportDelay.GetValue(item) - delay) <= 0.1f;
                case DroneUpgradeType.Shield: return Math.Abs((float)shieldDelay.GetValue(item) - delay) <= 0.1f;
                case DroneUpgradeType.StealthField: return Math.Abs((float)stealthDelay.GetValue(item) - delay) <= 0.1f;
                case DroneUpgradeType.Gatherer: return Math.Abs((float)fuelDelay.GetValue(item) - delay) <= 0.1f;
                default: return true;
            }
        }

        public void ApplyTimers(BaseDroneUpgrade item)
        {
            remaining.SetValue(item, activation);
            ApplyConnection(item);
            switch (DroneType)
            {
                case DroneUpgradeType.BruteTurret:
                case DroneUpgradeType.SwarmTurret:
                    var shot = DroneType == DroneUpgradeType.BruteTurret ? bruteShot : swarmShot;
                    shot.SetValue(item, UnityEngine.Time.time - delay);
                    break;
                case DroneUpgradeType.Teleporter:
                    teleportReady.SetValue(item, ready);
                    teleportDelay.SetValue(item, delay);
                    break;
                case DroneUpgradeType.Gatherer:
                    fuelDelay.SetValue(item, delay);
                    fuelCount.SetValue(item, acquired);
                    fuelKind.SetValue(item, fuel);
                    break;
                case DroneUpgradeType.Shield: shieldDelay.SetValue(item, delay); break;
                case DroneUpgradeType.StealthField:
                case DroneUpgradeType.Sonic:
                    bool stealth = DroneType == DroneUpgradeType.StealthField;
                    if (stealth) stealthDelay.SetValue(item, delay);
                    (stealth ? stealthWaiting : sonicWaiting).SetValue(item, ready);
                    if (((IPoweredObject)item).IsCharging != charging) Authority.Set(item, "IsCharging", charging);
                    break;
            }
        }

        public static void WriteSlots(BinaryWriter w, IDrone drone, bool deployed = false)
        {
            w.Size(drone.Upgrades.FindAll(item => item != null).Count, 4);
            for (int i = 0; i < drone.Upgrades.Count; i++)
            {
                var item = drone.Upgrades[i];
                if (item == null) continue;
                Write(w, item, i);
                if (deployed) WriteTimers(w, item);
            }
        }

        public static EquipmentState[] ReadSlots(BinaryReader r, bool deployed = false)
        {
            var items = new EquipmentState[r.Size(4)];
            int mask = 0;
            for (int i = 0; i < items.Length; i++)
            {
                var item = Read(r, 3, false);
                if (item.Slot < 0 || (mask & 1 << item.Slot) != 0) throw new InvalidDataException("Invalid upgrade slot.");
                if (deployed) item.ReadTimers(r);
                mask |= 1 << item.Slot;
                items[i] = item;
            }
            return items;
        }
    }
}
