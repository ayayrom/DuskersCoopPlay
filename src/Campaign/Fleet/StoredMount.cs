using System;
using System.Collections.Generic;
using System.IO;

namespace CoopPlay
{
    // A takeover copies the new hull's mounts to the universe save. The
    // originals stay in the galaxy, even though the ship has no berth there.
    // If it is left behind later, its live slots read those originals again.
    internal sealed class StoredMount
    {
        int number, missions, item, uses, quantity, mods, slotId, owner;
        float wear, probability;
        BrokenStateEnum condition, state;
        ShipUpgradeType type = ShipUpgradeType.Unknown;

        internal static BrokenStateEnum Condition(string id, BrokenStateEnum fallback)
        {
            switch (UniverseSaveFile.Get(id, "STATE", ""))
            {
                case "OK": return BrokenStateEnum.OK;
                case "ErrorsDetected": return BrokenStateEnum.ErrorsDetected;
                case "Broken": return BrokenStateEnum.Broken;
                case "None": return BrokenStateEnum.None;
                default: return fallback;
            }
        }

        static bool IsModule(ShipUpgradeType type) =>
            type != ShipUpgradeType.Unknown && type != ShipUpgradeType.NumberOfShipUpgradeTypes;

        static List<string> Slots(SettingsFile file)
        {
            var keys = file.GetGroupsByName("SLOT_");
            keys.RemoveAll(k => !int.TryParse(k.Substring(5), out int id) || id < 0);
            return keys;
        }

        internal static void Write(BinaryWriter w, SettingsFile file, string activeShip = null)
        {
            var keys = Slots(file);
            if (activeShip != null)
                keys.RemoveAll(key => file.GetSetting(key, "P", "") == activeShip);
            keys.Sort(StringComparer.Ordinal);
            w.Size(keys.Count, 16384);
            foreach (string key in keys)
            {
                string ship = file.GetSetting(key, "P", "");
                w.Write(GalaxyHistory.Id(key, "SLOT_"));
                w.Write(ship.Length == 0 ? -1 : GalaxyHistory.Id(ship, "OBJ_"));
                int slot = file.GetSetting(key, "SLOTNUM", -1);
                w.Write(slot);
                w.Write(file.GetSetting(key, "STATE", (int)BrokenStateEnum.OK));
                w.Write(file.GetSetting(key, "MCOUNT", 0));
                w.Write(file.GetSetting(key, "BREAK_PROB", 0f));
                const string prefix = "INVITMS_";
                string id = file.GetSetting(key, "SLOT_INSTKEY", "");
                if (!id.StartsWith(prefix, StringComparison.Ordinal) || !int.TryParse(id.Substring(prefix.Length), out int n) ||
                    n < 0 || n == int.MaxValue)
                {
                    w.Write(-1);
                    continue;
                }
                w.Write(n);
                // A saved link may now refer to equipment on a different
                // ship. Only its current owner can restore the item itself.
                string name = UniverseSaveFile.Get(id, "TYPE", "");
                var type = Enum.IsDefined(typeof(ShipUpgradeType), name)
                    ? (ShipUpgradeType)Enum.Parse(typeof(ShipUpgradeType), name) : ShipUpgradeType.Unknown;
                bool owned = ship.Length != 0 && slot >= 0 && IsModule(type) && UniverseSaveFile.Get(id, "P", "") == ship;
                w.Write(owned);
                if (!owned) continue;
                w.Write((int)type);
                w.Write((int)Condition(id, BrokenStateEnum.None));
                w.Write(UniverseSaveFile.Get(id, "INV_MISSIONS", 0));
                w.Write(UniverseSaveFile.Get(id, "INV_BREAK_PROB", 0f));
                w.Write(UniverseSaveFile.Get(id, "INV_MODS", 0));
                w.Write(UniverseSaveFile.Get(id, "QTY", -1));
            }
        }

        internal static StoredMount[] Read(BinaryReader r)
        {
            int count = r.Size(16384);
            var ids = new HashSet<int>();
            var mounts = new StoredMount[count];
            for (int i = 0; i < count; i++)
            {
                var mount = mounts[i] = new StoredMount {
                    slotId = r.Range(0), owner = r.Range(-1),
                    number = r.Range(-1, 31), condition = r.Kind<BrokenStateEnum>(), missions = r.Range(0),
                    wear = r.Real(), item = r.Range(-1, int.MaxValue - 1)
                };
                if (!ids.Add(mount.slotId)) throw new InvalidDataException("Duplicate stored mount.");
                if (mount.item < 0 || !r.ReadBoolean()) continue;
                mount.type = r.Kind<ShipUpgradeType>();
                if (!IsModule(mount.type) || mount.owner < 0 || mount.number < 0)
                    throw new InvalidDataException("Invalid stored module.");
                mount.state = r.Kind<BrokenStateEnum>();
                mount.uses = r.Range(0);
                mount.probability = r.Real();
                mount.mods = r.ReadInt32();
                mount.quantity = r.Range(-1, 1000000);
            }
            return mounts;
        }

        internal static void Apply(SettingsFile file, StoredMount[] mounts)
        {
            var local = new HashSet<string>(Slots(file));
            foreach (var mount in mounts)
            {
                string key = "SLOT_" + mount.slotId;
                local.Remove(key);
                mount.Save(file, key);
            }
            foreach (var extra in local) file.RemoveGroupSettings(extra);
        }

        void Save(SettingsFile file, string key)
        {
            void Set(string field, string value)
            {
                if (file.GetSetting(key, field, "") == value) return;
                if (value.Length == 0) file.RemoveSetting(key, field);
                else file.SaveSetting(key, field, value);
            }
            string ship = owner < 0 ? "" : "OBJ_" + owner;
            string id = item < 0 ? "" : "INVITMS_" + item;
            Set("P", ship);
            Set("SLOTNUM", number < 0 ? "" : number.ToString());
            Set("STATE", ((int)condition).ToString());
            Set("MCOUNT", missions.ToString());
            Set("BREAK_PROB", wear.ToString());
            Set("SLOT_INSTKEY", id);
            if (IsModule(type)) SaveItem(ship, id);
        }

        void SaveItem(string ship, string id)
        {
            UniverseSaveFile.Save(id, ship, "TYPE", type);
            UniverseSaveFile.Save(id, "SLOT", number);
            UniverseSaveFile.Save(id, "STATE", state);
            UniverseSaveFile.Save(id, "INV_MISSIONS", uses);
            UniverseSaveFile.Save(id, "INV_BREAK_PROB", probability);
            UniverseSaveFile.Save(id, "INV_MODS", mods);
            if (quantity >= 0) UniverseSaveFile.Save(id, "QTY", quantity);
        }
    }
}
