using System;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Read the native keyboard cursor without invoking any selection methods.
    // Positions in a loadout refer to the shared slot, including an empty slot.
    internal static class FleetCursors
    {
        static readonly CrewCursor none = default(CrewCursor);
        static readonly System.Reflection.FieldInfo droneSlot = AccessTools.Field(typeof(BoardingConfigUi), "_currentDroneSlot");
        static readonly System.Reflection.FieldInfo drones = AccessTools.Field(typeof(BoardingConfigUi), "_droneSlots");
        static readonly System.Reflection.FieldInfo upper = AccessTools.Field(typeof(BoardingConfigUi), "_upperSectionHasFocus");
        static readonly System.Reflection.FieldInfo selected = AccessTools.Field(typeof(BoardingConfigUi), "_selectedDrone");
        static readonly System.Reflection.FieldInfo ship = AccessTools.Field(typeof(BoardingConfigShipUpgradeUi), "_shipPanel");
        static readonly System.Reflection.FieldInfo upgrades = AccessTools.Field(typeof(BoardingConfigShipPanel), "_upgradeSlots");
        static readonly System.Reflection.FieldInfo list = AccessTools.Field(typeof(ModificationUI), "selectedList");
        static readonly System.Reflection.FieldInfo visible = AccessTools.Field(typeof(ModificationUI), "visibleList");
        static readonly System.Reflection.FieldInfo swapCursor = AccessTools.Field(typeof(DroneSwapUi2), "_cursorPos");
        static readonly System.Reflection.FieldInfo swapPanels = AccessTools.Field(typeof(DroneSwapUi2), "_dronePanels");
        static readonly System.Reflection.FieldInfo swapSlots = AccessTools.Field(typeof(DroneSwapUi2), "_slots");

        sealed class Inventory
        {
            readonly System.Reflection.FieldInfo focused, row, column, items;

            internal Inventory(Type window)
            {
                focused = AccessTools.Field(window, "_cursorIsAtInventory");
                row = AccessTools.Field(window, "_currentRowInventory");
                column = AccessTools.Field(window, "_currentColInventory");
                items = AccessTools.Field(window, "_inventory");
            }

            internal int Index(Component window)
            {
                if (!(bool)focused.GetValue(window)) return -1;
                return (int)row.GetValue(window) + 9 * (int)column.GetValue(window);
            }

            internal Component Slot(Component window, int index)
            {
                var grid = (BoardingConfigInventorySlot[,])items.GetValue(window);
                return grid != null && index >= 0 && index / 9 < grid.GetLength(1) && index % 9 < grid.GetLength(0)
                    ? grid[index % 9, index / 9] : null;
            }
        }

        static readonly Inventory cargo = new Inventory(typeof(BoardingConfigUi));
        static readonly Inventory stores = new Inventory(typeof(BoardingConfigShipUpgradeUi));

        static T At<T>(T[] items, int index) where T : class =>
            items != null && index >= 0 && index < items.Length ? items[index] : null;

        internal static int Hover(BoardingConfigUi ui, Vector2 point)
        {
            var slots = (BoardingConfigDronePanel[])drones.GetValue(ui);
            if (slots == null) return -1;
            var canvas = ui.GetComponentInParent<Canvas>();
            var camera = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            for (int i = 0; i < slots.Length; i++)
            {
                var frame = slots[i] == null ? null : slots[i].borderImage;
                if (frame != null && frame.gameObject.activeInHierarchy &&
                    RectTransformUtility.RectangleContainsScreenPoint(frame.rectTransform, point, camera)) return i;
            }
            return -1;
        }

        static CrewCursor Loadout(BoardingConfigUi ui, Vector2? pointer)
        {
            if (ui == null || !ui.IsVisible) return none;
            if (pointer.HasValue)
            {
                int hovered = Hover(ui, pointer.Value);
                if (hovered >= 0) return new CrewCursor(FocusKind.Drone, hovered);
            }
            int index = (int)droneSlot.GetValue(ui);
            if (index < 0) return new CrewCursor(FocusKind.Board, 0);
            if ((bool)upper.GetValue(ui)) return new CrewCursor(FocusKind.Drone, index);
            int item = cargo.Index(ui);
            if (item >= 0) return new CrewCursor(FocusKind.Inventory, item, index);
            var drone = (BoardingConfigSelectedDrone)selected.GetValue(ui);
            return new CrewCursor(FocusKind.Drone, index, drone == null ? 0 : drone.CurrentSlotIndex + 1);
        }

        static CrewCursor Ship(BoardingConfigShipUpgradeUi ui)
        {
            if (ui == null || !ui.IsVisible) return none;
            int item = stores.Index(ui);
            if (item >= 0) return new CrewCursor(FocusKind.Stores, item);
            var panel = (BoardingConfigShipPanel)ship.GetValue(ui);
            return panel == null ? none : new CrewCursor(FocusKind.Ship, panel.CurrentSlotIndex);
        }

        static CrewCursor Mods(ModificationUI ui)
        {
            if (ui == null || !ui.IsShowing) return none;
            var focus = (IUIList)list.GetValue(ui);
            int category = ui.CategoryList.CurrentHighlightedIndex;
            if (focus == null || category < 0) return none;
            if (ReferenceEquals(focus, ui.CategoryList)) return new CrewCursor(FocusKind.Category, category);
            if (ReferenceEquals(focus, ui.QueueContainer.modList)) return new CrewCursor(FocusKind.Queue, 0);
            var items = (IUIList)visible.GetValue(ui);
            if (items == null || items.CurrentHighlightedIndex < 0) return none;
            int action = 0;
            if (ReferenceEquals(focus, ui.ModificationContainer.modList) && focus.GetHighlightedItem() is UIModItem choice)
                action = Array.IndexOf(ui.ModificationContainer.GetComponentsInChildren<UIModItem>(), choice) + 1;
            return new CrewCursor(FocusKind.Item, items.CurrentHighlightedIndex, category, items.CurrentPageIndex, action);
        }

        static CrewCursor Swap(DroneSwapUi2 ui)
        {
            if (ui == null || !ui.IsVisible) return none;
            var pos = (Vector2)swapCursor.GetValue(ui);
            var panel = At((DroneSwapDroneInfoPanel[])swapPanels.GetValue(ui), (int)pos.y);
            return panel == null || panel.Drone == null ? none :
                new CrewCursor(FocusKind.Swap, panel.Drone.DroneNumber, (int)pos.x);
        }

        internal static CrewCursor Read(CrewView view, Vector2? pointer)
        {
            switch (view)
            {
                case CrewView.Drones:
                case CrewView.Boarding: return Loadout(BoardingConfigUi.Instance, pointer);
                case CrewView.Ship: return Ship(BoardingConfigShipUpgradeUi.Instance);
                case CrewView.Modifications: return Mods(ModificationUI.Instance);
                case CrewView.Swap: return Swap(DroneSwapUi2.Instance);
                default: return none;
            }
        }

        static Component ModItem(ModificationUI ui, CrewCursor cursor, ref Component detail)
        {
            if (cursor.Kind == FocusKind.Queue) return ui.QueueContainer;
            if (cursor.Kind == FocusKind.Category) return At(ui.CategoryList.listItems, cursor.Target);
            if (cursor.Kind != FocusKind.Item) return null;
            if (ui.CategoryList.CurrentHighlightedIndex != cursor.Detail)
                return At(ui.CategoryList.listItems, cursor.Detail);
            var items = (IUIList)visible.GetValue(ui);
            if (items == null || items.CurrentPageIndex != cursor.Page) return null;
            if (cursor.Action > 0 && items.CurrentHighlightedIndex == cursor.Target)
                detail = At(ui.ModificationContainer.GetComponentsInChildren<UIModItem>(), cursor.Action - 1);
            if (ReferenceEquals(items, ui.CraftingList)) return At(ui.CraftingList.craftingItems, cursor.Target);
            var rows = Traverse.Create(items).Field("itemList").GetValue<Component[]>();
            return At(rows, cursor.Target);
        }

        internal static Component Resolve(CrewView view, CrewCursor cursor, out Component detail)
        {
            detail = null;
            if (view == CrewView.Boarding || view == CrewView.Drones)
            {
                var ui = BoardingConfigUi.Instance;
                if (ui == null || !ui.IsVisible) return null;
                if (cursor.Kind == FocusKind.Board) return ui.transform.FindChild("PanelPlayerShip/PanelCTA");
                if (cursor.Kind != FocusKind.Drone && cursor.Kind != FocusKind.Inventory) return null;
                int index = cursor.Kind == FocusKind.Drone ? cursor.Target : cursor.Detail;
                var panel = At((BoardingConfigDronePanel[])drones.GetValue(ui), index);
                if (panel == null) return null;
                if (cursor.Kind == FocusKind.Inventory) detail = cargo.Slot(ui, cursor.Target);
                else if (cursor.Detail > 0 && selected.GetValue(ui) is BoardingConfigSelectedDrone shown &&
                    shown.ThisDrone != null && shown.ThisDrone == panel.ThisDrone)
                    detail = At(shown.upgradeSlots, cursor.Detail - 1);
                return panel.borderImage;
            }
            if (view == CrewView.Ship)
            {
                var ui = BoardingConfigShipUpgradeUi.Instance;
                if (ui == null || !ui.IsVisible) return null;
                if (cursor.Kind == FocusKind.Stores) return stores.Slot(ui, cursor.Target);
                var panel = (BoardingConfigShipPanel)ship.GetValue(ui);
                return cursor.Kind == FocusKind.Ship && panel != null ?
                    At((BoardingConfigShipUpgradeSlot[])upgrades.GetValue(panel), cursor.Target) : null;
            }
            if (view == CrewView.Modifications && ModificationUI.Instance != null && ModificationUI.Instance.IsShowing)
                return ModItem(ModificationUI.Instance, cursor, ref detail);
            if (view == CrewView.Swap && cursor.Kind == FocusKind.Swap && DroneSwapUi2.Instance != null)
            {
                var panels = (DroneSwapDroneInfoPanel[])swapPanels.GetValue(DroneSwapUi2.Instance);
                var slots = (DroneSwapUpgradeSlot[,])swapSlots.GetValue(DroneSwapUi2.Instance);
                if (slots == null || panels == null || cursor.Detail >= slots.GetLength(0)) return null;
                for (int i = 0; i < panels.Length && i < slots.GetLength(1); i++)
                    if (panels[i]?.Drone?.DroneNumber == cursor.Target) return slots[cursor.Detail, i];
            }
            return null;
        }
    }
}
