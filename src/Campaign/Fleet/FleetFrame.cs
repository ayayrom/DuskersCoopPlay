using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;

namespace CoopPlay
{
    // Native fleet and cargo objects are local. Only these bounded fields pass between games.
    internal sealed partial class FleetFrame
    {
        struct Mount
        {
            public int Id, Slot, Missions;
            public BrokenStateEnum Condition;
            public float Wear;
        }

        int hull, capacity, scrapLimit, droneId, shipId;
        string name;
        ShipInfestationType[] threats;
        ShipHull vessel;
        float missionTime, failure, warning, restore, minimum, maximum, duration;
        bool signalLost, savedSignal;
        CrewMember[] crew;
        Mount[] mounts;
        StoredMount[] previousMounts;
        EquipmentState[] installed, cargo;

        public static byte[] Capture(LocalPlayer player)
        {
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream))
            {
                Write(w, player);
                return stream.ToArray();
            }
        }

        internal static void Write(BinaryWriter w, LocalPlayer player)
        {
            var ship = player.MyShip;
            w.Write(ship.InternalId);
            w.Text(ship.Name);
            ShipHull.Write(w, ship);
            MapManifest.WriteThreats(w, ship);
            WriteSignal(w, ship);
            w.Write(HasSavedSignal);
            w.Write(SchematicFailed(ship));
            w.Write(player.Inventory.MaxInventorySpace);
            w.Write(MapManifest.ScrapLimit(ship));
            w.Write(UniverseSaveFile.Get("LAST_DU_ID", 1));
            w.Write(UniverseSaveFile.Get("LAST_SU_ID", 1));
            WriteLoadout(w, ship);
            // Legacy universe files also hold mounts for earlier hulls.
            // The live loadout above only describes the current ship.
            StoredMount.Write(w, UniverseSaveFile.Instance, ship.GroupKey);
            var inventory = player.Inventory.Items;
            w.Size(inventory.Count, 256);
            for (int i = 0; i < inventory.Count; i++)
                EquipmentState.Write(w, (BaseUpgrade)inventory[i], i);
            w.Size(player.Drones.Count, 7);
            foreach (var drone in player.Drones) CrewMember.Write(w, drone);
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

        internal void Install(DungeonInfo ship, List<BaseShipUpgrade> gear, bool commandeered = false)
        {
            foreach (var m in mounts)
            {
                // Both hulls keep their mount identities across a takeover.
                // Once the records are cleared every old number reads as zero.
                var slot = ship.slotList?.Find(s => s.InternalId == m.Id);
                if (slot == null || slot.SlotNumber != m.Slot)
                    throw new InvalidDataException("Unknown exit slot.");
                if (slot.BrokenState != m.Condition) slot.BrokenState = m.Condition;
                if (slot.NumMissions != m.Missions) slot.NumMissions = m.Missions;
                if (slot.BreakProbability != m.Wear) slot.BreakProbability = m.Wear;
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
                if (commandeered || ship == GlobalSettings.GameState.ThePlayer.MyShip)
                    item.SaveData("SHIP", state.Slot < 0 ? inventory.GetSlotIndex(item) : state.Slot);
            }
        }

        public static FleetFrame Read(BinaryReader r)
        {
            var frame = new FleetFrame {
                hull = r.Range(1), name = r.GameName(), vessel = ShipHull.Read(r),
                threats = MapManifest.ReadThreats(r)
            };
            frame.ReadSignal(r);
            frame.savedSignal = r.ReadBoolean();
            frame.schematicFailed = r.ReadBoolean();
            frame.capacity = r.Range(0, 256);
            frame.scrapLimit = r.Range(0);
            frame.droneId = r.Range(1);
            frame.shipId = r.Range(1);
            frame.ReadLoadout(r);
            frame.previousMounts = StoredMount.Read(r);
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
            if (!NavigationGuard.Applying)
                throw new InvalidOperationException("Fleet updates require a guest map.");
            Restore(player);
        }

        internal void Restore(LocalPlayer player)
        {
            // Guest updates and host rollbacks both replace native save groups.
            // Reject an expired session before touching the previous fleet.
            if (!OnlineRun.Active || World.IsLoaded || !Cargo.Available ||
                !ReferenceEquals(player, GlobalSettings.GameState.ThePlayer))
                throw new InvalidOperationException("Fleet restoration requires the current session map.");
            UniverseSaveFile.BeginBatch();
            try
            {
                // Remove obsolete associations first, including drones left behind and dismantled items.
                foreach (var key in UniverseSaveFile.GetAllGroups("DRONE_"))
                    UniverseSaveFile.ClearGroup(key);
                StoredMount.Apply(UniverseSaveFile.Instance, previousMounts);
                // The chart was applied first. Trading posts own drone and
                // ship upgrades, and derelict slots also point into INVITMS.
                foreach (var key in UniverseSaveFile.GetAllGroups("INVITMD_"))
                    if (!UniverseSaveFile.Get(key, "P", "").StartsWith("OBJ_", StringComparison.Ordinal))
                        UniverseSaveFile.ClearGroup(key);
                foreach (var owner in new[] { "SHIP", "PLAYER" })
                    foreach (var key in UniverseSaveFile.GetAllGroups("INVITMS_", "P", owner))
                        UniverseSaveFile.ClearGroup(key);

                var ship = player.MyShip;
                if (ship.InternalId != hull)
                {
                    UniverseSaveFile.ClearGroup(ship.GroupKey);
                    player.MyShip = ship = new DungeonInfo(null, 0, hull) {
                        DungeonType = DungeonTypeEnum.Derelict, WasPlayerOwned = true, HaveVisited = true
                    };
                }
                ship.Name = name;
                vessel.Apply(ship);
                // The current ship's live list can be empty while its save
                // retains the original threats for the next hull exchange.
                Authority.Set(ship, "InfestationType", threats == null ? null : new List<ShipInfestationType>(threats));
                if (ship.ScrapMax != scrapLimit) ship.ScrapMax = scrapLimit;
                ApplySignal(ship);
                SchematicFailed(ship, schematicFailed);
                if (savedSignal) SaveSignal(ship);
                else if (HasSavedSignal) ClearSignal();
                UniverseSaveFile.Save("PLAYER", "SHIP_ID", ship.GroupKey);
                UniverseSaveFile.Save("PLAYER", "DEFINITION", vessel.Model);
                UniverseSaveFile.Save("PLAYER", "CLASS", vessel.Variant);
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
                if (mounts.Length == 0 && !vessel.HasSlotList) ship.slotList = null;
                player.Inventory = new Inventory(capacity, "PLAYER", false);
                // InsertItem runs the full native SaveData path, including
                // remaining charges, modifications, condition and hit points.
                for (int i = 0; i < cargo.Length; i++)
                    player.Inventory.InsertItem(cargo[i].Create(), i);
                player.Drones.Clear();
                foreach (var member in crew) player.Drones.Add(member.Restore());
                CampaignContent.RefreshCargo();
                FleetFocus.RebindTrade();
            }
            finally { UniverseSaveFile.EndBatch(); }
            SystemOverlayUI.Instance?.RefreshDroneInfo();
            SystemOverlayUI.Instance?.RefreshPlayerShipInfo();
        }
    }
}
