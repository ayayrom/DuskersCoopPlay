using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // The API loadout lives outside the native fleet. Replicate the standard
    // item fields only. Private mod payloads and storage keys never travel.
    internal sealed class ApiInventory
    {
        static readonly FieldInfo items = AccessTools.Field(typeof(Loadout), "items"),
            dirty = AccessTools.Field(typeof(Loadout), "dirty"), row = AccessTools.Field(typeof(ModItem), "Row");
        static readonly ConstructorInfo create = AccessTools.Constructor(typeof(ModItem), new[] { row.FieldType });
        static readonly MethodInfo flush = AccessTools.Method(typeof(Loadout), "Flush");
        // Cache field metadata so modifying an item never scans the API type
        // again on every snapshot.
        static readonly Dictionary<string, FieldInfo> fields = new Dictionary<string, FieldInfo>();
        static FieldInfo Field(string name)
        {
            if (!fields.TryGetValue(name, out var result)) fields.Add(name, result = AccessTools.Field(row.FieldType, name));
            return result;
        }
        static readonly FieldInfo active = Field("Active"), cooldown = Field("Cooldown");

        [HarmonyPatch(typeof(Loadout), "Tick")]
        internal static class Clock
        {
            static bool Prefix()
            {
                var game = NativePiloting.Game;
                return game == null || game.Hosting && !game.Restoring && !GameSync.Rebuilding;
            }
        }

        sealed class Entry
        {
            internal string Key, Id, LastMission;
            internal ItemKind Kind;
            internal int Count, Host, Slot, Uses, Charges, Days;
            internal float Wear;
            internal bool Armed, Powered;
            internal string[] Mods, History;
        }

        Entry[] entries;
        string attempt;

        static List<ModItem> Items(Loadout bag) => (List<ModItem>)items.GetValue(bag);

        static string Key(BinaryReader r)
        {
            string key = r.Text();
            if (!ContentId.IsValid("item:" + key)) throw new InvalidDataException("Invalid API item key.");
            return key;
        }

        // Loadout usage history contains a mission attempt ID and the result.
        // Preserve that format without putting arbitrary display text in saves.
        static string Attempt(BinaryReader r)
        {
            string id = r.Text();
            if (id.Length == 0) return null;
            if (id.Length != 32 || !Array.TrueForAll(id.ToCharArray(), Uri.IsHexDigit))
                throw new InvalidDataException("Invalid equipment mission ID.");
            return id;
        }

        internal static void Write(BinaryWriter w)
        {
            var bag = Equipment.Current;
            var all = bag == null ? null : Items(bag);
            w.Size(all?.Count ?? 0, 4096);
            if (all == null || all.Count == 0) return;
            w.Text(Mission.Id);
            foreach (var item in all)
            {
                w.Text(item.Key);
                w.WriteId(item.Id);
                w.Write((int)item.Kind);
                w.Write(item.Count);
                w.Write(item.HostId);
                w.Write(item.Slot);
                w.Write(item.Uses);
                w.Write(item.Charges);
                w.Write(item.TravelDays);
                w.Write(item.Wear);
                w.Write(item.IsArmed);
                w.Write(item.IsPowered);
                var mods = item.Modifications;
                w.Size(mods.Length, 1024);
                foreach (string id in mods) w.WriteId(id);
                w.Text(item.LastMission);
                var history = item.UsageHistory;
                w.Size(history.Length, 32);
                foreach (string record in history)
                {
                    int end = record.IndexOf(' ');
                    w.Text(end == 32 ? record.Substring(0, end) : "");
                    w.Write(record.EndsWith(" failed", StringComparison.Ordinal));
                }
            }
        }

        internal static ApiInventory Read(BinaryReader r)
        {
            var frame = new ApiInventory { entries = new Entry[r.Size(4096)] };
            if (frame.entries.Length != 0) frame.attempt = Attempt(r);
            var seen = new HashSet<string>();
            for (int i = 0; i < frame.entries.Length; i++)
            {
                var item = frame.entries[i] = new Entry {
                    Key = Key(r), Id = r.ReadId(), Kind = r.Kind<ItemKind>(), Count = r.Range(1),
                    Host = r.ReadInt32(), Slot = r.Range(-1, 31), Uses = r.Range(0), Charges = r.Range(0),
                    Days = r.Range(0), Wear = r.Real(0, 1), Armed = r.ReadBoolean(), Powered = r.ReadBoolean(),
                    Mods = new string[r.Size(1024)]
                };
                if (!seen.Add(item.Key) || (item.Kind == ItemKind.Material ? item.Slot != -1 : item.Count != 1))
                    throw new InvalidDataException("Invalid API item.");
                for (int j = 0; j < item.Mods.Length; j++) item.Mods[j] = r.ReadId();
                item.LastMission = Attempt(r);
                item.History = new string[r.Size(32)];
                for (int j = 0; j < item.History.Length; j++)
                    item.History[j] = (Attempt(r) ?? "map") + (r.ReadBoolean() ? " failed" : " activated");
            }
            return frame;
        }

        internal void Apply()
        {
            var bag = Equipment.Current;
            if (bag == null)
            {
                if (entries.Length != 0) throw new InvalidDataException("No API equipment loadout.");
                return;
            }
            var previous = Items(bag);
            if (previous.Count == 0 && entries.Length == 0) return;
            if (!OnlineRun.Active || !NavigationGuard.Applying || !bag.IsCurrent)
                throw new InvalidOperationException("Equipment update outside the shared campaign.");
            var lookup = new Dictionary<string, ModItem>();
            foreach (var item in previous) lookup[item.Key] = item;
            // Attempt IDs are generated independently by each game. Preserve
            // older history, but make "used on this mission" work locally too.
            string local = Mission.Id;
            bool remap = attempt != null && local != null && local != attempt;
            var next = new List<ModItem>(entries.Length);
            foreach (var entry in entries)
            {
                var spec = Equipment.Items.Get(entry.Id);
                if (spec != null && spec.Kind != entry.Kind) throw new InvalidDataException("Different API item definition.");
                if (!lookup.TryGetValue(entry.Key, out var item) || item.Id != entry.Id || item.Kind != entry.Kind)
                {
                    var data = Activator.CreateInstance(row.FieldType, true);
                    Field("Id").SetValue(data, entry.Id);
                    Field("Name").SetValue(data, spec?.Name ?? entry.Id);
                    Field("Key").SetValue(data, entry.Key);
                    Field("Kind").SetValue(data, entry.Kind);
                    item = (ModItem)create.Invoke(new[] { data });
                }
                var value = row.GetValue(item);
                Field("Count").SetValue(value, entry.Count);
                Field("Host").SetValue(value, entry.Host);
                Field("Slot").SetValue(value, entry.Slot);
                Field("Uses").SetValue(value, entry.Uses);
                Field("Charges").SetValue(value, entry.Charges);
                Field("Days").SetValue(value, entry.Days);
                Field("Wear").SetValue(value, entry.Wear);
                Field("Armed").SetValue(value, entry.Armed);
                Field("Powered").SetValue(value, entry.Powered);
                Field("Mods").SetValue(value, new List<string>(entry.Mods));
                Field("LastMission").SetValue(value, remap && entry.LastMission == attempt ? local : entry.LastMission);
                var history = new List<string>(entry.History);
                if (remap)
                    for (int i = 0; i < history.Count; i++)
                        if (history[i].StartsWith(attempt, StringComparison.Ordinal))
                            history[i] = local + history[i].Substring(attempt.Length);
                Field("History").SetValue(value, history);
                next.Add(item);
            }
            items.SetValue(bag, next);
            if (NativePiloting.Game?.Hosting == true) dirty.SetValue(bag, true);
        }

        internal sealed class Timers
        {
            struct Pair
            {
                internal float Active, Cooldown;
            }

            readonly Dictionary<string, Pair> times = new Dictionary<string, Pair>();

            internal static void Write(BinaryWriter w)
            {
                var bag = Equipment.Current;
                var all = bag == null ? null : Items(bag);
                int count = 0;
                if (all != null)
                    foreach (var item in all) if (item.IsActive || item.Cooldown > 0) count++;
                w.Size(count, 4096);
                if (count == 0) return;
                foreach (var item in all)
                {
                    if (!item.IsActive && item.Cooldown <= 0) continue;
                    w.Text(item.Key);
                    w.Write(item.Remaining);
                    w.Write(item.Cooldown);
                }
            }

            internal static Timers Read(BinaryReader r)
            {
                var state = new Timers();
                int count = r.Size(4096);
                for (int i = 0; i < count; i++)
                {
                    string key = Key(r);
                    if (state.times.ContainsKey(key)) throw new InvalidDataException("Duplicate equipment clock.");
                    state.times.Add(key, new Pair { Active = r.Real(0, float.MaxValue), Cooldown = r.Real(0, float.MaxValue) });
                }
                return state;
            }

            internal void Apply()
            {
                var bag = Equipment.Current;
                if (bag == null) return;
                foreach (var item in Items(bag))
                {
                    times.TryGetValue(item.Key, out var value);
                    if (item.Remaining != value.Active) active.SetValue(row.GetValue(item), value.Active);
                    if (item.Cooldown != value.Cooldown) cooldown.SetValue(row.GetValue(item), value.Cooldown);
                }
                var game = NativePiloting.Game;
                if (game?.Hosting == true && (game.Restoring || GameSync.Rebuilding) && (bool)dirty.GetValue(bag))
                    flush.Invoke(bag, null);
            }
        }
    }
}
