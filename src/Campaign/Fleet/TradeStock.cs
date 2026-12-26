using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // A post's cash and fuel belong to the galaxy. Its upgrades live in the
    // universe save and only become native inventory objects on first open.
    internal sealed class TradeStock
    {
        int scrap, reserve, jump;
        EquipmentState[] items;
        SavedItem[] stored;

        static List<string> Keys(string owner)
        {
            var ids = UniverseSaveFile.GetAllGroups("INVITMD_", "P", owner);
            ids.AddRange(UniverseSaveFile.GetAllGroups("INVITMS_", "P", owner));
            return ids;
        }

        static int CompareSlots(string a, string b)
        {
            int order = UniverseSaveFile.Get(a, "SLOT", 0).CompareTo(UniverseSaveFile.Get(b, "SLOT", 0));
            return order != 0 ? order : string.CompareOrdinal(a, b);
        }

        // Native reload enumerates a dictionary twice, first drone and then
        // ship gear. Reusing free entries can reverse one player's shop rows.
        [HarmonyPatch(typeof(GalaxyMapManager), "FillTradingPostInventory")]
        internal static class StoredOrder
        {
            static List<string> Ordered(string type, string field, string owner)
            {
                var keys = UniverseSaveFile.GetAllGroups(type, field, owner);
                if (NativePiloting.Game != null) keys.Sort(CompareSlots);
                return keys;
            }

            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                Func<string, string, string, List<string>> query = UniverseSaveFile.GetAllGroups<string>;
                return Transpilers.MethodReplacer(instructions, query.Method,
                    AccessTools.Method(typeof(StoredOrder), nameof(Ordered)));
            }
        }

        internal static void Write(BinaryWriter w, TradingPostInfo post)
        {
            var inventory = post.Inventory;
            w.Write(inventory.Scrap);
            w.Write(inventory.PropulsionFuelReserve);
            w.Write(inventory.JumpFuel);
            w.Size(inventory.Items.Count, 100);
            if (inventory.Items.Count == 0) WriteSaved(w, post.GroupKey);
            else for (int i = 0; i < inventory.Items.Count; i++)
                EquipmentState.Write(w, (BaseUpgrade)inventory.Items[i], i);
        }

        internal static TradeStock Read(BinaryReader r)
        {
            var stock = new TradeStock {
                scrap = r.Range(0), reserve = r.Range(0), jump = r.Range(-1),
                items = new EquipmentState[r.Size(100)]
            };
            if (stock.items.Length == 0) stock.stored = ReadSaved(r);
            var ids = new HashSet<string>();
            for (int i = 0; i < stock.items.Length; i++)
            {
                var item = stock.items[i] = EquipmentState.Read(r, 99);
                if (item.Slot != i || !ids.Add(Key(item))) throw new InvalidDataException("Invalid trading stock.");
            }
            return stock;
        }

        static string Key(EquipmentState item) => (item.Ship ? "INVITMS_" : "INVITMD_") + item.Id;

        internal void Apply(TradingPostInfo post)
        {
            if (post == null) throw new InvalidDataException("Expected a trading post.");
            var inventory = post.Inventory;
            var owner = post.GroupKey;
            // Native getters default missing balances to zero. Preserve an
            // explicit zero when this is the first copy of a visited store.
            if (inventory.Scrap != scrap || GalaxySaveFile.Get(owner, "SCRAP", -1) != scrap)
                inventory.Scrap = scrap;
            if (GalaxySaveFile.Get(owner, "F_PROP_R", -1) != reserve) inventory.PropulsionFuelReserve = reserve;
            if (inventory.JumpFuel != jump) inventory.JumpFuel = jump;

            // Never remove a sold item through the stale inventory. It may
            // already have moved to a different owner in the same checkpoint.
            var list = inventory.Items;
            if (stored != null)
            {
                list.Clear();
                inventory.ItemsCopy.Clear();
                Save(owner, stored);
                return;
            }
            var keys = Keys(owner);
            bool rebuild = list.Count != items.Length || keys.Count != items.Length;
            for (int i = 0; i < items.Length && !rebuild; i++)
            {
                var expected = items[i];
                rebuild = list[i].GroupKey != Key(expected) || !keys.Contains(list[i].GroupKey) ||
                    (expected.Ship ? (list[i] as BaseShipUpgrade)?.UpgradeType != expected.ShipType :
                        (list[i] as BaseDroneUpgrade)?.Definition.Type != expected.DroneType);
            }
            if (rebuild)
            {
                foreach (string key in keys) UniverseSaveFile.ClearGroup(key);
                list.Clear();
                inventory.ItemsCopy.Clear();
            }
            for (int i = 0; i < items.Length; i++)
            {
                if (rebuild) inventory.AddInventoryItem(items[i].Create());
                else items[i].Apply((BaseUpgrade)list[i]);
                if (list[i] is BaseDroneUpgrade drone) drone.SaveData(owner, i);
                else ((BaseShipUpgrade)list[i]).SaveData(owner, i);
            }
        }

        // Dormant posts have no live objects. Preserve the optional fields
        // the native loader uses, including the difference between absent
        // quantity (factory default) and an empty storage upgrade.
        internal sealed class SavedItem
        {
            internal string Key, Type;
            internal string[] Values;
        }

        static readonly string[] fields = {
            "SLOT", "STATE", "INV_MODS", "INV_MISSIONS", "INV_BREAK_PROB", "INV_BREAK_TIME",
            "INV_ERROR_TIME", "INV_ERROR_MISSIONS", "INV_TIME_POST_ERROR_MISSION", "QTY", "INV_HP", "INV_HP_TOTAL"
        };

        internal static void WriteSaved(BinaryWriter w, string owner)
        {
            var keys = Keys(owner);
            keys.Sort(CompareSlots);
            w.Size(keys.Count, 100);
            foreach (string id in keys)
            {
                bool ship = id.StartsWith("INVITMS_", StringComparison.Ordinal);
                w.Write(ship);
                w.Write(GalaxyHistory.Id(id, ship ? "INVITMS_" : "INVITMD_"));
                w.Write((int)Enum.Parse(ship ? typeof(ShipUpgradeType) : typeof(DroneUpgradeType),
                    UniverseSaveFile.Get(id, "TYPE", "")));
                foreach (string field in fields)
                {
                    bool present = UniverseSaveFile.Get(id, field, "") != "";
                    w.Write(present);
                    if (!present) continue;
                    if (field == "STATE") w.Write((int)StoredMount.Condition(id, BrokenStateEnum.None));
                    else if (field == "INV_MODS" || field == "SLOT" || field == "INV_MISSIONS")
                        w.Write(UniverseSaveFile.Get(id, field, 0));
                    else w.Write(UniverseSaveFile.Get(id, field, 0f));
                }
            }
        }

        internal static SavedItem[] ReadSaved(BinaryReader r)
        {
            var items = new SavedItem[r.Size(100)];
            var ids = new HashSet<string>();
            for (int i = 0; i < items.Length; i++)
            {
                bool ship = r.ReadBoolean();
                var item = items[i] = new SavedItem {
                    Key = (ship ? "INVITMS_" : "INVITMD_") + r.Range(0, int.MaxValue - 1),
                    Type = ship ? r.Kind<ShipUpgradeType>().ToString() : r.Kind<DroneUpgradeType>().ToString(),
                    Values = new string[fields.Length]
                };
                if (!ids.Add(item.Key)) throw new InvalidDataException("Duplicate stock item.");
                for (int j = 0; j < fields.Length; j++)
                {
                    if (!r.ReadBoolean()) continue;
                    switch (fields[j])
                    {
                        case "SLOT": item.Values[j] = r.Range(0, 99).ToString(); break;
                        case "STATE": item.Values[j] = r.Kind<BrokenStateEnum>().ToString(); break;
                        case "INV_MODS": item.Values[j] = r.ReadInt32().ToString(); break;
                        case "INV_MISSIONS": item.Values[j] = r.Range(0).ToString(); break;
                        default: item.Values[j] = r.Real().ToString(); break;
                    }
                }
            }
            return items;
        }

        internal static void Save(string owner, SavedItem[] items)
        {
            foreach (string key in Keys(owner))
                if (!Array.Exists(items, item => item.Key == key)) UniverseSaveFile.ClearGroup(key);
            foreach (var item in items)
            {
                UniverseSaveFile.Save(item.Key, owner, "TYPE", item.Type);
                for (int i = 0; i < fields.Length; i++)
                {
                    if (item.Values[i] != null) UniverseSaveFile.Save(item.Key, fields[i], item.Values[i]);
                    else UniverseSaveFile.Clear(item.Key, fields[i]);
                }
            }
        }
    }
}
