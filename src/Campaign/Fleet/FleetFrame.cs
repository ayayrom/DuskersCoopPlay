using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;

namespace CoopPlay
{
    // Native fleet and cargo objects are local. Only these bounded fields pass between games.
    internal sealed class FleetFrame
    {
        struct Mount
        {
            public int Id, Slot, Missions;
            public BrokenStateEnum Condition;
            public float Wear;
        }

        int hull, capacity, scrapLimit, droneId, shipId;
        string name, model, variant;
        float difficulty, missionTime, failure, warning, restore, minimum, maximum, duration;
        bool signalLost;
        CrewMember[] crew;
        Mount[] mounts;
        EquipmentState[] installed, cargo;

        public static byte[] Capture(LocalPlayer player)
        {
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream))
            {
                var ship = player.MyShip;
                w.Write(ship.InternalId);
                w.Text(ship.Name);
                w.Text(ship.Definition.Key.name);
                w.Text(ship.Definition.Value?.name);
                w.Write(UniverseSaveFile.Get(ship.GroupKey, "DMIN", 0f));
                w.Write(ship.TimeInMission);
                w.Write(ship.TimeOfNextVideoLoss);
                w.Write(ship.TimeOfNextWarningVideoLoss);
                w.Write(ship.TimeOfNextVideoRestore);
                w.Write(ship.TimeTilNextFailMin);
                w.Write(ship.TimeTilNextFailMax);
                w.Write(ship.VideoLossDuration);
                w.Write(ship.VideoSignalLost);
                w.Write(player.Inventory.MaxInventorySpace);
                w.Write(MapManifest.ScrapLimit(ship));
                w.Write(UniverseSaveFile.Get("LAST_DU_ID", 1));
                w.Write(UniverseSaveFile.Get("LAST_SU_ID", 1));
                WriteLoadout(w, ship);
                var inventory = player.Inventory.Items;
                w.Size(inventory.Count, 256);
                for (int i = 0; i < inventory.Count; i++)
                    EquipmentState.Write(w, (BaseUpgrade)inventory[i], i);
                w.Size(player.Drones.Count, 7);
                foreach (var drone in player.Drones) CrewMember.Write(w, drone);
                return stream.ToArray();
            }
        }

        internal static void WriteLoadout(BinaryWriter w, DungeonInfo ship)
        {
            w.Size(ship.slotList?.Count ?? 0, 32);
            if (ship.slotList != null) foreach (var mount in ship.slotList)
            {
                w.Write(mount.InternalId);
                w.Write(mount.SlotNumber);
                w.Write((int)mount.BrokenState);
                w.Write(mount.NumMissions);
                w.Write(mount.BreakProbability);
            }
            var devices = ship.InstalledInventory.Items;
            w.Size(devices.Count, 32);
            foreach (BaseShipUpgrade item in devices)
                EquipmentState.Write(w, item, ship.GetSlotByUpgrade(item)?.SlotNumber ?? -1);
        }

        internal void ReadLoadout(BinaryReader r)
        {
            mounts = new Mount[r.Size(32)];
            for (int i = 0; i < mounts.Length; i++)
                mounts[i] = new Mount {
                    Id = r.Range(0), Slot = r.Range(0, 31), Condition = r.Kind<BrokenStateEnum>(),
                    Missions = r.Range(0), Wear = r.Real()
                };
            installed = new EquipmentState[r.Size(32)];
            for (int i = 0; i < installed.Length; i++)
                installed[i] = EquipmentState.Read(r, 31, true);
        }

        // Native removal can shift all higher upgrades one slot left. When the
        // layout changed, detach from the end and reattach the same instances
        // to the recorded slots after applying breakage. Ordinary wear stays in place.
        internal void Detach(DungeonInfo ship, List<BaseShipUpgrade> gear)
        {
            var inventory = ship.InstalledInventory;
            bool changed = inventory.Items.Count != installed.Length;
            foreach (BaseShipUpgrade item in inventory.Items)
            {
                int slot = ship.GetSlotByUpgrade(item)?.SlotNumber ?? -1;
                if (!Array.Exists(installed, m => m.Id == item.Id && m.ShipType == item.UpgradeType && m.Slot == slot))
                    changed = true;
            }
            if (!changed) return;
            for (int i = inventory.Items.Count - 1; i >= 0; i--)
            {
                var item = (BaseShipUpgrade)inventory.Items[i];
                gear.Add(item);
                inventory.RemoveInventoryItem(item);
            }
        }

        internal static BaseShipUpgrade RecoverItem(EquipmentState state, List<BaseShipUpgrade> gear)
        {
            var item = gear.Find(g => g.Id == state.Id && g.UpgradeType == state.ShipType);
            if (item == null) return (BaseShipUpgrade)state.Create();
            gear.Remove(item);
            state.Apply(item);
            return item;
        }

        internal void Install(DungeonInfo ship, List<BaseShipUpgrade> gear)
        {
            foreach (var m in mounts)
            {
                var slot = ship.slotList?.Find(s => s.SlotNumber == m.Slot);
                // The unclaimed derelict generates local slot IDs. Slot numbers
                // describe the shared layout before the hull becomes player-owned.
                if (slot == null || ship == GlobalSettings.GameState.ThePlayer.MyShip && slot.InternalId != m.Id)
                    throw new InvalidDataException("Unknown exit slot.");
                slot.BrokenState = m.Condition;
                slot.NumMissions = m.Missions;
                slot.BreakProbability = m.Wear;
            }
            var inventory = ship.InstalledInventory;
            foreach (var state in installed)
            {
                var item = inventory.Items.Find(x => x is BaseShipUpgrade s && s.Id == state.Id &&
                    s.UpgradeType == state.ShipType) as BaseShipUpgrade;
                if (item != null) state.Apply(item);
                else
                {
                    item = RecoverItem(state, gear);
                    var slot = ship.slotList?.Find(s => s.SlotNumber == state.Slot);
                    if (slot != null && slot.InstalledUpgrade == null) slot.InstallUpgrade(item, inventory);
                    else if (item.IsPermanentUpgrade && state.Slot == -1) inventory.AddInventoryItem(item);
                    else throw new InvalidDataException("Invalid exit slot assignment.");
                }
                if (ship == GlobalSettings.GameState.ThePlayer.MyShip)
                    item.SaveData("SHIP", state.Slot < 0 ? inventory.GetSlotIndex(item) : state.Slot);
            }
        }

        public static FleetFrame Read(BinaryReader r)
        {
            var frame = new FleetFrame {
                hull = r.Range(1), name = r.GameName(), model = r.GameName(), variant = r.GameName(),
                difficulty = r.Real(), missionTime = r.Real(0, 100000000), failure = r.Real(-1, 100000000),
                warning = r.Real(-1, 100000000), restore = r.Real(-1, 100000000), minimum = r.Real(),
                maximum = r.Real(), duration = r.Real(), signalLost = r.ReadBoolean(),
                capacity = r.Range(1, 256), scrapLimit = r.Range(0), droneId = r.Range(1), shipId = r.Range(1)
            };
            frame.ReadLoadout(r);
            frame.cargo = new EquipmentState[r.Size(256)];
            for (int i = 0; i < frame.cargo.Length; i++) frame.cargo[i] = EquipmentState.Read(r, 255);
            frame.crew = new CrewMember[r.Size(7)];
            for (int i = 0; i < frame.crew.Length; i++)
            {
                var d = CrewMember.Read(r);
                for (int j = 0; j < i; j++)
                    if (frame.crew[j].Id == d.Id || frame.crew[j].Number == d.Number)
                        throw new InvalidDataException("Duplicate fleet member.");
                frame.crew[i] = d;
            }
            return frame;
        }

        public void Apply(LocalPlayer player)
        {
            if (!OnlineRun.Active || !NavigationGuard.Applying || World.IsLoaded)
                throw new InvalidOperationException("Fleet updates require a guest map.");
            Restore(player);
        }

        internal void Restore(LocalPlayer player)
        {
            var definition = DungeonConfigurationManager.DungeonHelper.GetDungeonDefinition(
                DungeonTypeEnum.Derelict, model, variant);
            if (definition.Key == null) throw new InvalidDataException("Unknown player ship.");
            UniverseSaveFile.BeginBatch();
            try
            {
                // Remove obsolete associations first, including drones left behind and dismantled items.
                foreach (var kind in new[] { "DRONE", "INVITMD", "INVITMS", "SLOT" })
                    foreach (var key in UniverseSaveFile.GetAllGroups(kind))
                        if (key.StartsWith(kind + "_", StringComparison.Ordinal)) UniverseSaveFile.ClearGroup(key);

                var ship = player.MyShip;
                if (ship.InternalId != hull)
                {
                    UniverseSaveFile.ClearGroup(ship.GroupKey);
                    player.MyShip = ship = new DungeonInfo(null, 0, hull) {
                        DungeonType = DungeonTypeEnum.Derelict, WasPlayerOwned = true, HaveVisited = true
                    };
                }
                ship.Name = name;
                ship.Definition = definition;
                if (ship.ScrapMax != scrapLimit) ship.ScrapMax = scrapLimit;
                ship.UpdateCommonDifficultyValues(difficulty);
                ship.TimeInMission = missionTime;
                ship.TimeOfNextVideoLoss = failure;
                ship.TimeOfNextWarningVideoLoss = warning;
                ship.TimeOfNextVideoRestore = restore;
                ship.TimeTilNextFailMin = minimum;
                ship.TimeTilNextFailMax = maximum;
                ship.VideoLossDuration = duration;
                ship.VideoSignalLost = signalLost;
                UniverseSaveFile.Save("PLAYER", "MTIME", missionTime);
                UniverseSaveFile.Save("PLAYER", "FAIL_NXT", failure);
                UniverseSaveFile.Save("PLAYER", "FAIL_NXT_WRN", warning);
                UniverseSaveFile.Save("PLAYER", "RESTORE_NXT", restore);
                UniverseSaveFile.Save("PLAYER", "FAIL_NXT_MIN", minimum);
                UniverseSaveFile.Save("PLAYER", "FAIL_NXT_MAX", maximum);
                UniverseSaveFile.Save("PLAYER", "SHIP_ID", ship.GroupKey);
                UniverseSaveFile.Save("PLAYER", "DEFINITION", model);
                UniverseSaveFile.Save("PLAYER", "CLASS", variant);
                UniverseSaveFile.Save(ship.GroupKey, "P", "PLAYER");
                UniverseSaveFile.Save(ship.GroupKey, "VISITED", true);
                UniverseSaveFile.Save("LAST_DU_ID", droneId);
                UniverseSaveFile.Save("LAST_SU_ID", shipId);
                ship.InstalledInventory = new Inventory(10, "PLAYER", false) { IsInstalledInventory = true };
                ship.slotList = new List<SlotInfo>();
                foreach (var m in mounts)
                    ship.slotList.Add(new SlotInfo(ship, m.Slot, m.Id) {
                        BrokenState = m.Condition, NumMissions = m.Missions, BreakProbability = m.Wear
                    });
                foreach (var item in installed)
                {
                    var equipment = (BaseShipUpgrade)item.Create();
                    var slot = ship.slotList.Find(s => s.SlotNumber == item.Slot);
                    if (slot != null) slot.InstallUpgrade(equipment, ship.InstalledInventory);
                    else if (equipment.IsPermanentUpgrade) ship.InstalledInventory.AddInventoryItem(equipment);
                    else throw new InvalidDataException("Missing ship upgrade slot.");
                    equipment.SaveData("SHIP", slot?.SlotNumber ?? ship.InstalledInventory.InventoryCount - 1);
                }
                player.Inventory = new Inventory(capacity, "PLAYER", false);
                foreach (var item in cargo) player.Inventory.AddInventoryItem(item.Create());
                player.Drones.Clear();
                foreach (var member in crew) player.Drones.Add(member.Restore());
            }
            finally { UniverseSaveFile.EndBatch(); }
            SystemOverlayUI.Instance?.RefreshDroneInfo();
            SystemOverlayUI.Instance?.RefreshPlayerShipInfo();
        }
    }
}
