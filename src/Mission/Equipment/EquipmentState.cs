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
        public int Id, Slot, Quantity, Missions, Uses, BreakMissions, TravelDays, BreakDays;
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
                w.Write(ship.MissionCountBeforeCanBreak);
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
            if (d is ShieldUpgrade shield) w.Write(shield.IsDead);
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
                item.BreakMissions = r.Range(-1);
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
                if (item.DroneType == DroneUpgradeType.Shield) item.depleted = r.ReadBoolean();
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
            bool conditionChanged = item.BrokenState != Condition;
            if (conditionChanged) item.OverrideBrokenState(Condition);
            item.AppliedModifications = Mods;
            if (item is BaseShipUpgrade s)
            {
                s.NumMissions = Missions;
                s.BreakProbability = Wear;
                s.UsedThisMission = Used;
                s.UsedMissionCount = Uses;
                s.MissionCountBeforeCanBreak = BreakMissions;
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
            bool refresh = conditionChanged || d.IsActivated != Active || d.PoweredUp != Powered;
            if (d.IsActivated != Active) active.SetValue(d, Active);
            if (d.PoweredUp != Powered) powered.SetValue(d, Powered);
            if (d is IWeapon weapon && (weapon.isArmed() != Armed || weapon.isSaftey() != Safety))
            {
                AccessTools.Field(d.GetType(), "state").SetValue(d, Safety ? UpgradeState.SafteyMode :
                    Armed ? UpgradeState.Armed : UpgradeState.Disarmed);
                refresh = true;
            }
            if (refresh && d.drone != null && DroneManager.Instance != null && d is IUpdateCameraView view)
                view.UpdateCameraView();
            if (d is IStorageUpgrade storage && storage.Quantity != Quantity)
            {
                storage.OverrideQuantity(Quantity);
                refresh = true;
            }
            if (d is IPoweredObject battery && battery.CurrentPower != Power)
            {
                refresh |= Math.Round(battery.CurrentPower) != Math.Round(Power);
                battery.OverridePower(Power);
            }
            if (d is IDamagableObject hp && d is IOverrideHitpoints change)
            {
                refresh |= hp.TotalHitpoints != Maximum || Math.Round(hp.CurrentHitPoints) != Math.Round(Health);
                if (hp.TotalHitpoints != Maximum) change.OverrideTotalHitpoints(Maximum);
                if (hp.CurrentHitPoints != Health) change.OverrideCurrentHitpoints(Health);
                // OverrideCurrentHitpoints alone leaves a depleted shield live.
                if (d is ShieldUpgrade shield && shield.IsDead != depleted) shield.OverrideIsDead(depleted);
            }
            if (refresh && d.drone != null && DroneManager.Instance != null) RefreshPanels(d.drone);
        }

        static readonly FieldInfo remaining = AccessTools.Field(typeof(BaseDroneUpgrade), "_abilityActivationTimeLeft");
        static readonly FieldInfo teleportReady = AccessTools.Field(typeof(TeleporterUpgrade), "canJump");
        static readonly FieldInfo teleportDelay = AccessTools.Field(typeof(TeleporterUpgrade), "timeTilNextJump");
        static readonly FieldInfo shieldDelay = AccessTools.Field(typeof(ShieldUpgrade), "rechargeDelayTimer");
        ShieldFrame shieldView;
        bool depleted;
        static readonly FieldInfo stealthDelay = AccessTools.Field(typeof(StealthUpgrade), "rechargeDelayTimer");
        static readonly FieldInfo stealthWaiting = AccessTools.Field(typeof(StealthUpgrade), "delayRechargeState");
        static readonly FieldInfo stealthRate = AccessTools.Field(typeof(StealthUpgrade), "rechargeRate");
        static readonly FieldInfo stealthLow = AccessTools.Field(typeof(StealthUpgrade), "firedLowState");
        static readonly FieldInfo sonicWaiting = AccessTools.Field(typeof(SonicUpgrade), "_delayRechargeState");
        static readonly FieldInfo sonicPulse = AccessTools.Field(typeof(SonicUpgrade), "_visualToggleTimer");
        static readonly FieldInfo towPulse = AccessTools.Field(typeof(TowUpgrade), "_visualToggleTimer");
        static readonly FieldInfo fuelDelay = AccessTools.Field(typeof(GathererUpgrade), "timerTilNextFuel");
        static readonly FieldInfo fuelCount = AccessTools.Field(typeof(GathererUpgrade), "currentFuelObtained");
        static readonly FieldInfo fuelKind = AccessTools.Field(typeof(GathererUpgrade), "currentFuelType");
        static readonly FieldInfo bruteShot = AccessTools.Field(typeof(BruteTurretUpgrade), "lastAttackTime");
        static readonly FieldInfo swarmShot = AccessTools.Field(typeof(SwarmTurretUpgrade), "lastAttackTime");
        static readonly AccessTools.FieldRef<BruteTurretUpgrade, bool> firing =
            AccessTools.FieldRefAccess<BruteTurretUpgrade, bool>("isFiring");
        internal bool Firing { get; private set; }
        UpgradeState beforeSafety;
        float activation, delay, rate;
        bool ready, charging, warned;
        internal bool Blinking { get; private set; }
        static readonly AccessTools.FieldRef<BaseDroneUpgrade, ColorBlinkManager> highlight =
            AccessTools.FieldRefAccess<BaseDroneUpgrade, ColorBlinkManager>("blinkManager");
        BlinkFrame slot;
        UnityEngine.Color blinkColor, blinkEnd;
        int acquired, fuel;

        // These clocks are meaningful only on a deployed drone. Keep them out
        // of campaign snapshots and never restart the upgrade's Update loop.
        static void WriteTimers(BinaryWriter w, BaseDroneUpgrade item)
        {
            w.Write((float)remaining.GetValue(item));
            w.Write(item.IsBlinking);
            if (item.IsBlinking)
            {
                var light = highlight(item);
                // The native flash remembers the status at installation. The
                // upgrade may already be armed when the guest receives it.
                DeviceFrame.WriteColor(w, item.BlinkingColor);
                DeviceFrame.WriteColor(w, light.endColor);
                BlinkFrame.Write(w, light, 0.1f);
            }
            WriteConnection(w, item);
            switch (item.Definition.Type)
            {
                case DroneUpgradeType.BruteTurret:
                    var turret = (BruteTurretUpgrade)item;
                    w.Write(firing(turret));
                    w.Write((int)turret.previousState);
                    w.Write(UnityEngine.Time.time - (float)bruteShot.GetValue(item));
                    break;
                case DroneUpgradeType.SwarmTurret:
                    w.Write((int)((SwarmTurretUpgrade)item).previousState);
                    w.Write(UnityEngine.Time.time - (float)swarmShot.GetValue(item));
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
                case DroneUpgradeType.Shield:
                    w.Write((float)shieldDelay.GetValue(item));
                    ShieldFrame.Write(w, (ShieldUpgrade)item);
                    break;
                case DroneUpgradeType.Tow: w.Write((float)towPulse.GetValue(item)); break;
                case DroneUpgradeType.StealthField:
                case DroneUpgradeType.Sonic:
                    bool stealth = item.Definition.Type == DroneUpgradeType.StealthField;
                    if (stealth)
                    {
                        w.Write((float)stealthDelay.GetValue(item));
                        w.Write((float)stealthRate.GetValue(item));
                        w.Write((bool)stealthLow.GetValue(item));
                    }
                    else w.Write((float)sonicPulse.GetValue(item));
                    w.Write((bool)(stealth ? stealthWaiting : sonicWaiting).GetValue(item));
                    w.Write(((IPoweredObject)item).IsCharging);
                    break;
            }
        }

        void ReadTimers(BinaryReader r)
        {
            activation = r.Real();
            Blinking = r.ReadBoolean();
            if (Blinking)
            {
                blinkColor = DeviceFrame.ReadColor(r);
                blinkEnd = DeviceFrame.ReadColor(r);
                slot.Read(r, 12, true);
            }
            ReadConnection(r);
            switch (DroneType)
            {
                case DroneUpgradeType.BruteTurret:
                case DroneUpgradeType.SwarmTurret:
                    Firing = DroneType == DroneUpgradeType.BruteTurret && r.ReadBoolean();
                    beforeSafety = r.Kind<UpgradeState>();
                    delay = r.Real(-10000000, 10000000);
                    break;
                case DroneUpgradeType.Teleporter: ready = r.ReadBoolean(); delay = r.Real(); break;
                case DroneUpgradeType.Gatherer:
                    delay = r.Real();
                    acquired = r.Range(0);
                    fuel = r.Range(-1, 1);
                    break;
                case DroneUpgradeType.Shield:
                    delay = r.Real();
                    shieldView.Read(r);
                    break;
                case DroneUpgradeType.Tow: delay = r.Real(); break;
                case DroneUpgradeType.StealthField:
                case DroneUpgradeType.Sonic:
                    delay = r.Real();
                    if (DroneType == DroneUpgradeType.StealthField)
                    {
                        rate = r.Real(0);
                        warned = r.ReadBoolean();
                    }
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
                case DroneUpgradeType.BruteTurret:
                    var turret = (BruteTurretUpgrade)item;
                    return turret.previousState == beforeSafety && firing(turret) == Firing;
                case DroneUpgradeType.SwarmTurret: return ((SwarmTurretUpgrade)item).previousState == beforeSafety;
                case DroneUpgradeType.Teleporter:
                    return (bool)teleportReady.GetValue(item) == ready &&
                        Math.Abs((float)teleportDelay.GetValue(item) - delay) <= 0.1f;
                case DroneUpgradeType.Shield: return ((ShieldUpgrade)item).IsDead == depleted &&
                    Math.Abs((float)shieldDelay.GetValue(item) - delay) <= 0.1f;
                case DroneUpgradeType.StealthField:
                    return Math.Abs((float)stealthDelay.GetValue(item) - delay) <= 0.1f &&
                        (float)stealthRate.GetValue(item) == rate;
                case DroneUpgradeType.Gatherer: return Math.Abs((float)fuelDelay.GetValue(item) - delay) <= 0.1f;
                default: return true;
            }
        }

        public void ApplyTimers(BaseDroneUpgrade item)
        {
            remaining.SetValue(item, activation);
            // Replica upgrades don't run BaseDroneUpgrade.Update. Mirror the
            // slot highlight without starting or consuming the ability.
            if (item.drone != null && (Blinking != item.IsBlinking ||
                Blinking && item.BlinkingColor != blinkColor))
            {
                if (Blinking)
                {
                    if (!item.IsBlinking) item.StartBlinkForUI();
                    Authority.Set(item, "BlinkingColor", blinkColor);
                }
                else item.StopBlinkForUI();
                RefreshPanels(item.drone);
            }
            if (Blinking && highlight(item) is ColorBlinkManager active)
                slot.Apply(active, active.startColor, blinkEnd, 0.1f, 12);
            ApplyConnection(item);
            switch (DroneType)
            {
                case DroneUpgradeType.BruteTurret:
                    var turret = (BruteTurretUpgrade)item;
                    firing(turret) = Firing;
                    turret.previousState = beforeSafety;
                    bruteShot.SetValue(item, UnityEngine.Time.time - delay);
                    break;
                case DroneUpgradeType.SwarmTurret:
                    ((SwarmTurretUpgrade)item).previousState = beforeSafety;
                    swarmShot.SetValue(item, UnityEngine.Time.time - delay);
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
                case DroneUpgradeType.Shield:
                    shieldDelay.SetValue(item, delay);
                    shieldView.Apply((ShieldUpgrade)item);
                    break;
                case DroneUpgradeType.Tow:
                    towPulse.SetValue(item, delay);
                    break;
                case DroneUpgradeType.StealthField:
                case DroneUpgradeType.Sonic:
                    bool stealth = DroneType == DroneUpgradeType.StealthField;
                    if (stealth)
                    {
                        stealthDelay.SetValue(item, delay);
                        stealthRate.SetValue(item, rate);
                        stealthLow.SetValue(item, warned);
                    }
                    else sonicPulse.SetValue(item, delay);
                    (stealth ? stealthWaiting : sonicWaiting).SetValue(item, ready);
                    if (((IPoweredObject)item).IsCharging != charging)
                    {
                        Authority.Set(item, "IsCharging", charging);
                        if (item.drone != null) RefreshPanels(item.drone);
                    }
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
