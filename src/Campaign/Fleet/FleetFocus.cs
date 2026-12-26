using System;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Native SetLatestData opens a new editor. A network update only replaces
    // its data. Rebind the panels without changing the player's input focus.
    internal static class FleetFocus
    {
        static void Inventory(Traverse ui)
        {
            ui.Method("RefreshInventoryItems").GetValue();
            if (ui.Field("_cursorIsAtInventory").GetValue<bool>())
                ui.Method("CurInvSlot").GetValue<BoardingConfigInventorySlot>().SetCursorHere(true);
        }

        internal static void RefreshShip(BoardingConfigShipUpgradeUi window)
        {
            var ui = Traverse.Create(window);
            var panel = ui.Field("_shipPanel").GetValue<BoardingConfigShipPanel>();
            int slot = panel.CurrentSlotIndex;
            panel.UpdateData();
            panel.SetCursorAtSlot(Mathf.Clamp(slot, 0, Math.Max(0, ShipSystems.Ship.ShipUpgradeSlots - 1)));
            panel.ShowCursor(!ui.Field("_cursorIsAtInventory").GetValue<bool>());
            Inventory(ui);
        }

        internal static void RefreshDrones(BoardingConfigUi window)
        {
            var ui = Traverse.Create(window);
            var slots = ui.Field("_droneSlots").GetValue<BoardingConfigDronePanel[]>();
            var selected = ui.Field("_selectedDrone").GetValue<BoardingConfigSelectedDrone>();
            int index = ui.Field("_currentDroneSlot").GetValue<int>();
            if (index < 0 || index >= slots.Length || ui.Field("_needsInitialData").GetValue<bool>())
            {
                window.SetLatestData(Boarding.Preparing);
                return;
            }
            var drones = Fleet.Members;
            var numbers = ui.Field("_miniIndicatorDroneNumbers").GetValue<UnityEngine.UI.Text[]>();
            for (int i = 0; i < slots.Length; i++)
            {
                var drone = Array.Find(drones, d => d.DroneNumber == i + 1);
                slots[i].SetDrone(drone);
                if (i < numbers.Length)
                    numbers[i].color = drone == null ? window.unSelectedDroneNumberColor : window.selectedDroneNumberColor;
            }
            Inventory(ui);
            var current = slots[index].ThisDrone;
            bool lower = !ui.Field("_upperSectionHasFocus").GetValue<bool>() && current != null;
            int upgrade = selected.CurrentSlotIndex;
            selected.SetDrone(lower ? current : null);
            slots[index].SetCursorHere(!lower);
            slots[index].SetDownArrow(!lower && current != null);
            if (!lower)
            {
                ui.Method("SetFocusOnUpperPanel").GetValue();
                return;
            }
            selected.SetCursorAtSlot(Mathf.Clamp(upgrade, 0, current.NumberOfUpgradeSlots - 1));
            selected.ShowCursor(!ui.Field("_cursorIsAtInventory").GetValue<bool>());
            ui.Method("SetFocusOnLowerPanel").GetValue();
        }

        static void Move(IUIList list, int index, int page)
        {
            if (list.ItemCount == 0) return;
            if (list is IUIMultiPageList pages)
                for (int i = 0; i < page && i + 1 < pages.NumberOfPages(); i++) pages.PageForward();
            list.MoveToTop();
            for (int i = list.CurrentHighlightedIndex; i < Math.Min(index, list.ItemCount - 1); i++) list.MoveDown();
        }

        // Both lists cache their first source, even across Hide and Show.
        // Discard those references whenever a checkpoint replaced the fleet.
        internal static void RebindTrade()
        {
            var window = TradeUI.Instance;
            if (window == null) return;
            AccessTools.Field(typeof(UIFuelList), "sourceInventory").SetValue(window.FuelListPlayer, null);
            AccessTools.Field(typeof(UIShipUpgradeSellableList), "sourceInventoryDict")
                .SetValue(window.ShipUpgradeListPlayer, null);
        }

        internal static void RefreshTrade()
        {
            var window = TradeUI.Instance;
            if (window == null || !window.IsShowing || !(Maps.SelectedShip is TradingPostInfo)) return;
            var ui = Traverse.Create(window);
            var list = ui.Field("selectedList").GetValue<IUIList>() ?? window.CategoryList;
            int category = window.CategoryList.CurrentHighlightedIndex;
            int index = list.CurrentHighlightedIndex, page = list.CurrentPageIndex;
            var state = ui.Field("currentViewState").GetValue();
            window.Refresh();
            window.RefreshScrap();
            Move(window.CategoryList, category, 0);
            ui.Field("selectedCategoryItem").SetValue(window.CategoryList.SelectHighlightedItem());
            if (list.ItemCount == 0)
            {
                state = Enum.Parse(state.GetType(), "CategoryList");
                list = window.CategoryList;
            }
            bool browsing = !ReferenceEquals(list, window.CategoryList);
            if (browsing) Move(list, index, page);
            ui.Field("selectedItem").SetValue(browsing ? list.SelectHighlightedItem() : null);
            ui.Field("selectedList").SetValue(list);
            ui.Method("SetView", state).GetValue();
            list.GetHighlightedItem()?.Highlight();
        }

        internal static void RefreshMods(ModificationUI window, bool ownEdit)
        {
            var ui = Traverse.Create(window);
            var list = ui.Field("visibleList").GetValue<IUIList>();
            int category = window.CategoryList.CurrentHighlightedIndex;
            int index = list.CurrentHighlightedIndex, page = list.CurrentPageIndex;
            var state = ui.Field("currentViewState").GetValue();
            var mods = window.ModificationContainer;
            var queue = window.QueueContainer.modList;
            var highlighted = mods.modList.GetHighlightedItem() as UIModItem;
            var operation = highlighted?.ModificationList?.Count > 0 ? highlighted.ModificationList[0].GetType() : null;
            if (ownEdit) queue.Clear(false);
            mods.modList.Clear(false);
            window.Refresh();
            window.RefreshScrap();
            Move(window.CategoryList, category, 0);
            ui.Field("selectedCategoryItem").SetValue(window.CategoryList.SelectHighlightedItem());
            Move(list, index, page);
            var item = list.ItemCount > 0 ? list.SelectHighlightedItem() : null;
            ui.Field("selectedItem").SetValue(item);
            window.selectedInventoryItem = item;
            if (item == null) mods.Hide();
            else
            {
                mods.Show();
                mods.SetItem(item, false);
            }
            IUIList focus = window.CategoryList;
            if (state.ToString() == "QueuePanel" && queue.ItemCount > 0) focus = queue;
            else if (item != null && state.ToString() == "ModificationPanel" && mods.modList.ItemCount > 0)
            {
                focus = mods.modList;
                focus.MoveToTopOrSelected();
                // ItemCount counts categories. Walk the actual choices until
                // the list wraps, including later actions in the same category.
                int rows = operation == null ? 0 : mods.GetComponentsInChildren<UIModItem>().Length;
                for (int i = 0; i < rows && focus.GetHighlightedItem() is UIModItem choice; i++)
                {
                    if (choice.ModificationList.Count > 0 && choice.ModificationList[0].GetType() == operation) break;
                    focus.MoveDown();
                }
            }
            else if (item != null && state.ToString() != "CategoryList")
            {
                state = Enum.Parse(state.GetType(), "Inventory");
                focus = list;
            }
            else state = Enum.Parse(state.GetType(), "CategoryList");
            if (focus != list) list.LoseFocus();
            if (!ReferenceEquals(focus, window.CategoryList)) window.CategoryList.LoseFocus();
            ui.Field("selectedList").SetValue(focus);
            ui.Method("SetView", state).GetValue();
            // Both the queue and action list throw from GotFocus in 1.205.
            // Native right-arrow navigation highlights a row instead.
            if (focus is UIModListSimple)
            {
                if (focus.GetHighlightedItem() == null) focus.MoveToTopOrSelected();
            }
            else focus.GotFocus();
        }
    }
}
