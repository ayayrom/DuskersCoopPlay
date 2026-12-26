using System;
using System.Collections.Generic;
using System.IO;

namespace CoopPlay
{
    internal sealed partial class FleetFrame
    {
        int upgradeSlots;
        bool pending, shown, temporary;
        float warningTime;
        BrokenStateEnum[] savedConditions;
        bool schematicFailed;

        // RepairShipVisualMod checks the current hull's repair history
        // even after the video has recovered and a new failure is scheduled.
        internal static bool SchematicFailed(DungeonInfo ship) =>
            UniverseSaveFile.Get(ship.GroupKey, "SVVIDVFAIL", false);

        internal static void SchematicFailed(DungeonInfo ship, bool value)
        {
            if (SchematicFailed(ship) == value) return;
            if (value) UniverseSaveFile.Save(ship.GroupKey, "SVVIDVFAIL", true);
            else UniverseSaveFile.Clear(ship.GroupKey, "SVVIDVFAIL");
        }

        // Both the player's hull and potential replacements roll failure
        // schedules at construction, independently of the galaxy seed.
        static void WriteSignal(BinaryWriter w, DungeonInfo ship)
        {
            w.Write(ship.TimeInMission);
            w.Write(ship.TimeOfNextVideoLoss);
            w.Write(ship.TimeOfNextWarningVideoLoss);
            w.Write(ship.TimeOfNextVideoRestore);
            w.Write(ship.TimeTilNextFailMin);
            w.Write(ship.TimeTilNextFailMax);
            w.Write(ship.VideoLossDuration);
            w.Write(ship.VideoSignalLost);
            w.Write(ship.VideoSignalLostWarning);
            w.Write(ship.VideoSignalLostWarningShown);
            w.Write(ship.VideoSignalLostWarningTemp);
            w.Write(ship.TimerVideoSignalLostWarning);
        }

        // Before the first extraction the schedule is live only. On resume
        // Duskers uses the presence of MTIME to decide whether to load one.
        static bool HasSavedSignal => UniverseSaveFile.Get("PLAYER", "MTIME", -1f) != -1f;

        static void ClearSignal()
        {
            foreach (string key in new[] { "MTIME", "FAIL_NXT", "FAIL_NXT_WRN", "RESTORE_NXT", "FAIL_NXT_MIN", "FAIL_NXT_MAX" })
                UniverseSaveFile.Clear("PLAYER", key);
        }

        internal static void SaveSignal(DungeonInfo ship)
        {
            UniverseSaveFile.Save("PLAYER", "MTIME", ship.TimeInMission);
            UniverseSaveFile.Save("PLAYER", "FAIL_NXT", ship.TimeOfNextVideoLoss);
            UniverseSaveFile.Save("PLAYER", "FAIL_NXT_WRN", ship.TimeOfNextWarningVideoLoss);
            UniverseSaveFile.Save("PLAYER", "RESTORE_NXT", ship.TimeOfNextVideoRestore);
            UniverseSaveFile.Save("PLAYER", "FAIL_NXT_MIN", ship.TimeTilNextFailMin);
            UniverseSaveFile.Save("PLAYER", "FAIL_NXT_MAX", ship.TimeTilNextFailMax);
        }

        void ReadSignal(BinaryReader r)
        {
            missionTime = r.Real(0, 100000000);
            failure = r.Real(-1, 100000000);
            warning = r.Real(-1, 100000000);
            restore = r.Real(-1, 100000000);
            minimum = r.Real();
            maximum = r.Real();
            duration = r.Real();
            signalLost = r.ReadBoolean();
            pending = r.ReadBoolean();
            shown = r.ReadBoolean();
            temporary = r.ReadBoolean();
            warningTime = r.Real();
        }

        void ApplySignal(DungeonInfo ship)
        {
            ship.TimeInMission = missionTime;
            ship.TimeOfNextVideoLoss = failure;
            ship.TimeOfNextWarningVideoLoss = warning;
            ship.TimeOfNextVideoRestore = restore;
            ship.TimeTilNextFailMin = minimum;
            ship.TimeTilNextFailMax = maximum;
            ship.VideoLossDuration = duration;
            ship.VideoSignalLost = signalLost;
            ship.VideoSignalLostWarning = pending;
            ship.VideoSignalLostWarningShown = shown;
            ship.VideoSignalLostWarningTemp = temporary;
            ship.TimerVideoSignalLostWarning = warningTime;
        }

        internal static void WriteDerelict(BinaryWriter w, DungeonInfo ship)
        {
            WriteSignal(w, ship);
            w.Write(ship.ShipUpgradeSlots);
            WriteLoadout(w, ship);
            // The builder can break a module just after saving it in its
            // mount. Live takeover and reloading must each see the same
            // condition as the host would at that point.
            foreach (BaseShipUpgrade item in ship.InstalledInventory.Items)
                w.Write((int)StoredMount.Condition(item.GroupKey, item.BrokenState));
        }

        internal static FleetFrame ReadDerelict(BinaryReader r)
        {
            var state = new FleetFrame();
            state.ReadSignal(r);
            state.upgradeSlots = r.Range(0, 32);
            state.ReadLoadout(r);
            state.savedConditions = new BrokenStateEnum[state.installed.Length];
            for (int i = 0; i < state.savedConditions.Length; i++)
                state.savedConditions[i] = r.Kind<BrokenStateEnum>();
            return state;
        }

        // The dungeon builder rolls mounts and their contents on each peer.
        // The room object, slot and inventory must refer to the same upgrade,
        // including after returning to the map or taking over as host.
        internal void ApplyDerelict(DungeonInfo ship, List<ShipUpgradeInGameObject> hardware = null)
        {
            if (ship == null || ship == GlobalSettings.GameState.ThePlayer.MyShip)
                throw new InvalidDataException("Missing derelict.");
            ApplySignal(ship);
            if (ship.ShipUpgradeSlots != upgradeSlots) ship.ShipUpgradeSlots = upgradeSlots;
            var inventory = ship.InstalledInventory;
            if (mounts.Length == 0 && installed.Length == 0 && (ship.slotList?.Count ?? 0) == 0 &&
                inventory.Items.Count == 0) return;

            var gear = new List<BaseShipUpgrade>();
            if (hardware != null)
                foreach (var module in hardware)
                    if (module != null && module.ThisUpgrade != null) gear.Add(module.ThisUpgrade);
            if (!MatchesDerelict(ship))
            {
                // Native removal assumes this is the currently docked ship
                // and shifts the remaining mounts. Detach without reordering.
                while (inventory.Items.Count > 0)
                {
                    var old = (BaseShipUpgrade)inventory.Items[0];
                    gear.Add(old);
                    inventory.RemoveInventoryItemSimple(old);
                    UniverseSaveFile.ClearGroup(old.GroupKey, ship.GroupKey);
                }
                var slots = ship.slotList ?? new List<SlotInfo>();
                ship.slotList = new List<SlotInfo>();
                foreach (var mount in mounts)
                {
                    var slot = slots.Find(s => s.InternalId == mount.Id);
                    if (slot == null) slot = new SlotInfo(ship, mount.Slot, mount.Id);
                    else slots.Remove(slot);
                    if (slot.SlotNumber != mount.Slot) slot.SlotNumber = mount.Slot;
                    slot.InstalledUpgrade = null;
                    slot.InstalledUpgradeGroupKey = string.Empty;
                    slot.SourceInventory = null;
                    ship.slotList.Add(slot);
                }
                foreach (var extra in slots) GalaxySaveFile.ClearGroup(extra.GroupKey);
            }
            Install(ship, gear);
            foreach (BaseShipUpgrade upgrade in inventory.Items)
            {
                upgrade.SaveData(ship.GroupKey, ship.GetSlotByUpgrade(upgrade)?.SlotNumber ?? -1);
                int index = Array.FindIndex(installed, x => x.Id == upgrade.Id);
                if (index >= 0 && savedConditions[index] != upgrade.BrokenState)
                    UniverseSaveFile.Save(upgrade.GroupKey, "STATE", savedConditions[index]);
                if (hardware == null) continue;
                var module = hardware.Find(m => m != null && m.ThisUpgrade?.Id == upgrade.Id &&
                    m.ThisUpgrade.UpgradeType == upgrade.UpgradeType);
                if (module != null) module.ThisUpgrade = upgrade;
            }
        }

        bool MatchesDerelict(DungeonInfo ship)
        {
            if ((ship.slotList?.Count ?? 0) != mounts.Length) return false;
            for (int i = 0; i < mounts.Length; i++)
                if (ship.slotList[i].InternalId != mounts[i].Id ||
                    ship.slotList[i].SlotNumber != mounts[i].Slot) return false;
            var items = ship.InstalledInventory.Items;
            if (items.Count != installed.Length) return false;
            for (int i = 0; i < installed.Length; i++)
            {
                var actual = (BaseShipUpgrade)items[i];
                var expected = installed[i];
                var slot = ship.GetSlotByUpgrade(actual);
                if (actual.Id != expected.Id || actual.UpgradeType != expected.ShipType ||
                    (slot?.SlotNumber ?? -1) != expected.Slot || slot != null && slot.InstalledUpgrade != actual) return false;
            }
            return true;
        }
    }
}
