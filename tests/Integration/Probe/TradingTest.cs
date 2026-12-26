using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    // Drive the native confirmation and the API's corresponding input check
    // with the same isolated keystroke. No OS input is sent to other windows.
    [HarmonyPatch]
    static class TradeKeys
    {
        static bool pressed;

        static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(TradeUI), "Update");
            yield return AccessTools.Method(typeof(Trading).Assembly.GetType("DuskersAPI.TradePanelPatch"), "Prefix");
        }

        static bool Pressed(KeyCode key) => pressed && key == KeyCode.Return;
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            Transpilers.MethodReplacer(instructions,
                AccessTools.Method(typeof(Input), "GetKeyDown", new[] { typeof(KeyCode) }),
                AccessTools.Method(typeof(TradeKeys), nameof(Pressed)));

        internal static string TryBuying(TradeUI window)
        {
            new Harmony("test.coopplay.trade").PatchAll(typeof(TradeKeys));
            var ui = Traverse.Create(window);
            var state = ui.Field("currentViewState").GetValue();
            var list = window.DroneUpgradeListTrader;
            ui.Field("selectedList").SetValue(list);
            ui.Method("SetView", Enum.Parse(state.GetType(), "InventoryTrader")).GetValue();
            list.MoveToTop();
            list.MoveDown();
            var row = list.GetHighlightedItem();
            Check(row != null && row.IsActive && row.InventoryItem != null, "Missing purchasable upgrade");
            var item = row.InventoryItem is ExpandedInventoryItem expanded ? expanded.RealItem : row.InventoryItem;
            pressed = true;
            try { window.Update(); }
            finally { pressed = false; }
            return item.GroupKey;
        }
    }

    static void OpenPost() => AccessTools.Method(typeof(GalaxyMapManager), "BoardOrTravelButtonPressed")
        .Invoke(GalaxyMapManager.Instance, null);

    static string SavedStock(string owner)
    {
        var keys = UniverseSaveFile.GetAllGroups("INVITMD_", "P", owner);
        keys.AddRange(UniverseSaveFile.GetAllGroups("INVITMS_", "P", owner));
        return owner + "/" + GalaxySaveFile.Get(owner, "VISITED", false) + "/" +
            GalaxySaveFile.Get(owner, "SCRAP", -1) + "/" + GalaxySaveFile.Get(owner, "F_PROP_R", -1) + "/" +
            GalaxySaveFile.Get(owner, "F_JUMP", -1) + "/" + string.Join(" ", keys.OrderBy(id => id).Select(id =>
                id + "/" + UniverseSaveFile.Get(id, "TYPE", "") + "/" + UniverseSaveFile.Get(id, "INV_MISSIONS", 0) +
                "/" + UniverseSaveFile.Get(id, "INV_BREAK_PROB", 0f)).ToArray());
    }

    string ShopKey()
    {
        var post = Trading.Current;
        var inventory = post.Inventory;
        return post.InternalId + "/" + post.HaveVisited + "/" + inventory.Scrap + "/" +
            inventory.PropulsionFuelReserve + "/" + inventory.JumpFuel + "/" + Balances() + " " +
            string.Join(" ", Trading.Stock.OrderBy(item => item is BaseShipUpgrade).Select(item =>
                item.GroupKey + "/" + item.Name + "/" + item.SellValue + "/" +
                (item as IStorageUpgrade)?.Quantity + "/" + ((BaseUpgrade)item).BrokenState + "/" +
                (item is BaseDroneUpgrade d ? d.NumMissions + "/" + d.BreakProbability :
                    ((BaseShipUpgrade)item).NumMissions + "/" + ((BaseShipUpgrade)item).BreakProbability)).ToArray());
    }

    void TradeAtPost()
    {
        Check(Session != null, "Disconnected during trade");
        if (!Session.Hosting) Session.FollowHost = true;
        if (Session.Restoring || GameSync.Rebuilding || !Session.AllReady || Session.ApplyingSnapshot ||
            Travel.IsMoving || Maps.CurrentSystem == null ||
            Time.realtimeSinceStartup - started < 2) return;
        if (Session.Hosting && Maps.View == GalaxyMapState.StarSystems)
        {
            Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
            return;
        }
        if (Maps.View != GalaxyMapState.Dungeons || Maps.SelectedShip?.Parent != Maps.CurrentSystem) return;
        var post = Trading.Current;
        var ui = TradeUI.Instance;
        var player = GlobalSettings.GameState.ThePlayer;
        if (step == 4)
        {
            if (!Resume)
            {
                var destination = Maps.Locations.OfType<TradingPostInfo>().FirstOrDefault();
                if (destination == null)
                {
                    if (Host && !Seen("seeking"))
                    {
                        GameSaveFile.Save("MSG_DJ", true);
                        GameSaveFile.Save("HNT_DISABLE", true);
                        Ok(Cargo.Set(Supply.Jump, 100));
                        Ok(Cargo.Set(Supply.Reserve, 100));
                        var system = Travel.Routes(true, true).OrderBy(r => r.Days).First(r =>
                            GalaxySaveFile.GetAllGroups("OBJ_", "P", r.System.GroupKey).Any(key =>
                                GalaxySaveFile.Get(key, "DTYPE", -1) == (int)DungeonTypeEnum.AutoTrade)).System;
                        Mark("seeking");
                        Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
                        Ok(Travel.Jump(system));
                    }
                    return;
                }
                if (!Together("destination", destination.GroupKey)) return;
                if (Host)
                {
                    GameSaveFile.Save("MSG_DJ", true);
                    GameSaveFile.Save("HNT_DISABLE", true);
                    Ok(Cargo.Set(Supply.Reserve, 31));
                    Ok(Cargo.Set(Supply.Scrap, 30));
                    if (destination != post) Ok(Travel.Visit(destination));
                }
            }
            else
            {
                if (post == null || !Together("resumed", SaveKey())) return;
                if (Host && simulateRelay) Mark("change");
            }
            Next();
            return;
        }
        if (post == null || Maps.SelectedShip != post || Resume && simulateRelay && Session.Generation != 2) return;
        if (step == 5)
        {
            if (!Together("at-post", Balances())) return;
            if (Session.Hosting) OpenPost();
            Next();
            return;
        }
        if (step == 11)
        {
            if (ui.IsShowing || !SystemOverlayUI.Instance.IsVisible || !Together("closed", ShopKey())) return;
            Check(GalaxySaveFile.GetLastEntryStarSystemPath() == Maps.CurrentSystem.Id,
                "Recorded system " + GalaxySaveFile.GetLastEntryStarSystemPath() + " instead of " + Maps.CurrentSystem.Id);
            Log("Matched trading post after closing " + ShopKey());
            Finish("PASS");
            return;
        }
        if (step == 6 && !Together("generated", ShopKey())) return;
        Check(ui.IsShowing && post.HaveVisited && Trading.Stock.Length > 0, "Missing trading panel or goods");
        Check(ui.RationsLabelTrader.label.text == post.Inventory.Scrap.ToString() &&
            ui.RationsLabelPlayer.label.text.StartsWith(Cargo.Get(Supply.Scrap) + "/"), "Stale trade balance");
        var ships = Traverse.Create(ui.ShipUpgradeListPlayer).Field("sourceInventoryDict")
            .GetValue<System.Collections.IDictionary>().Values.Cast<Inventory>().ToArray();
        Check(ships.Contains(player.Inventory) && ships.Contains(player.MyShip.InstalledInventory) &&
            Traverse.Create(ui.FuelListPlayer).Field("sourceInventory").GetValue() == player.Inventory,
            "Trading lists still use the previous inventory");
        foreach (var item in Trading.Stock)
            Check(UniverseSaveFile.Get(item.GroupKey, "P", "") == post.GroupKey, "Lost stock " + item.GroupKey);
        if (!Together("trade-" + step, ShopKey()) || !Together("fleet-" + step, SaveKey())) return;
        if (Resume)
        {
            var prior = Path.Combine(Path.GetDirectoryName(sync), "trade");
            Check(ShopKey() == File.ReadAllText(Path.Combine(prior, "closed-0")), "Stock changed on reload");
            Log("Reopened the saved merchant with the original stock");
            Finish("PASS");
            return;
        }
        switch (step)
        {
            case 6:
                if (!Host) Check(!Trading.SetStock(Supply.Jump, 50).Succeeded &&
                    !Trading.Sell(new TradeGoods(Supply.Reserve, 1)).Succeeded, "Guest altered the store");
                if (!Together("permissions")) return;
                if (Host)
                {
                    Ok(Trading.SetStock(Supply.Jump, 3));
                    Ok(Trading.StockUpgrade(DroneUpgradeType.Scanner));
                    Ok(Trading.StockUpgrade(ShipUpgradeType.LongRangeScanner));
                    Mark("scanner", Trading.Stock.OfType<BaseDroneUpgrade>().Last().GroupKey);
                }
                break;
            case 7:
                if (!Host && !Seen("denied", index))
                {
                    var key = TradeKeys.TryBuying(ui);
                    Check(Trading.Stock.Any(item => item.GroupKey == key), "Guest bought through the panel");
                    Mark("denied");
                }
                if (!Together("blocked")) return;
                if (Host)
                {
                    Ok(Trading.Buy(new TradeGoods(Trading.Stock.Single(item => item.GroupKey == ReadMarker("scanner")))));
                    Ok(Trading.Buy(new TradeGoods(Supply.Jump, 1)));
                }
                break;
            case 8:
                if (!Host) Check(ui.DroneUpgradeListTrader.CurrentHighlightedIndex == 1 &&
                    ui.DroneUpgradeListTrader.GetHighlightedItem() != null, "Lost the highlighted stock row");
                var scanner = player.Inventory.Items.Single(item => item.GroupKey == ReadMarker("scanner"));
                Check(post.Inventory.JumpFuel == 2, "Missing fuel trade");
                if (Host)
                {
                    Ok(Trading.Sell(new TradeGoods(scanner)));
                    Ok(Trading.Sell(new TradeGoods(Supply.Reserve, 1)));
                }
                break;
            case 9:
                Check(Trading.Stock.Any(item => item.GroupKey == ReadMarker("scanner")), "Missing sale");
                if (Host) Mark("bought", TradeKeys.TryBuying(ui));
                break;
            case 10:
                var bought = ReadMarker("bought");
                Check(Trading.Stock.All(item => item.GroupKey != bought) &&
                    player.Inventory.Items.Count(item => item.GroupKey == bought) == 1,
                    "Native purchase did not transfer the upgrade");
                if (Host) GalaxyMapManager.Instance.CloseTradingPostButtonPressed();
                break;
        }
        Next();
    }
}
