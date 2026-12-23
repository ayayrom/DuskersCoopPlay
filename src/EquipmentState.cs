using System;
using System.IO;
using HarmonyLib;

namespace CoopPlay
{
    // A slot carries its item identity, so moving an item never rerolls charges or wear.
    internal sealed class EquipmentState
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
                SchematicViewCanvas.Instance?.RefreshDrone(d.drone.DroneNumber);
                if (DroneManager.Instance.CurrentDrone == d.drone && DroneManager.Instance.currentDronePanel != null)
                    DroneManager.Instance.currentDronePanel.UpgradesChanged = true;
            }
            if (d is IStorageUpgrade storage && storage.Quantity != Quantity) storage.OverrideQuantity(Quantity);
            if (d is IPoweredObject battery && battery.CurrentPower != Power) battery.OverridePower(Power);
            if (d is IDamagableObject hp && d is IOverrideHitpoints change)
            {
                if (hp.TotalHitpoints != Maximum) change.OverrideTotalHitpoints(Maximum);
                if (hp.CurrentHitPoints != Health) change.OverrideCurrentHitpoints(Health);
            }
        }

        public static void WriteSlots(BinaryWriter w, IDrone drone)
        {
            w.Size(drone.Upgrades.FindAll(item => item != null).Count, 4);
            for (int i = 0; i < drone.Upgrades.Count; i++)
                if (drone.Upgrades[i] != null) Write(w, drone.Upgrades[i], i);
        }

        public static EquipmentState[] ReadSlots(BinaryReader r)
        {
            var items = new EquipmentState[r.Size(4)];
            int mask = 0;
            for (int i = 0; i < items.Length; i++)
            {
                var item = Read(r, 3, false);
                if (item.Slot < 0 || (mask & 1 << item.Slot) != 0) throw new InvalidDataException("Invalid upgrade slot.");
                mask |= 1 << item.Slot;
                items[i] = item;
            }
            return items;
        }
    }
}
