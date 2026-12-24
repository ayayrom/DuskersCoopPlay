using System;
using System.Collections.Generic;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    internal static class FleetMenus
    {
        static Session Game => NativePiloting.Game;
        static bool Local => Game == null || Game.Hosting || NavigationGuard.Applying;
        static bool Locked => Game?.Finalizing == true || GameSync.Rebuilding && !NavigationGuard.Applying;
        static readonly FieldInfo categories = AccessTools.Field(typeof(UIModListSimple), "categoryDict");
        static readonly FieldInfo entries = AccessTools.Field(typeof(UIModCategory), "itemList");

        public static void Install(ModContext mod)
        {
            mod.Patch(typeof(Swap));
            mod.Patch(typeof(Equipment));
            mod.Patch(typeof(Queue));
            mod.Patch(typeof(Rename));
            mod.Patch(typeof(KeepBoarding));
        }

        static bool Send(params FleetEdit[] edits)
        {
            foreach (var edit in edits)
                if (edit.Target < 0)
                {
                    Game.FleetNotice = "Selection changed. Select the item again.";
                    return false;
                }
            if (Game.RequestFleet(edits)) return true;
            Game.FleetNotice = "Wait for the current fleet update.";
            return false;
        }

        [HarmonyPatch(typeof(BoardingConfigUi), "set_IsVisible")]
        static class KeepBoarding
        {
            static bool Prefix(bool value) => value || Local || CrewNavigation.Switching || !Boarding.Preparing;
        }

        [HarmonyPatch(typeof(BoardingConfigUi), "SwapDroneSlots")]
        static class Swap
        {
            static bool Prefix(int slot1, int slot2)
            {
                if (Locked) return false;
                if (Local) return true;
                if (Array.Exists(Fleet.Members, d => d.DroneNumber == slot1 + 1))
                    Send(new FleetEdit(FleetAction.Assign, slot1 + 1, slot2 + 1));
                else Send(new FleetEdit(FleetAction.Assign, slot2 + 1, slot1 + 1));
                return false;
            }
        }

        [HarmonyPatch]
        static class Rename
        {
            static MethodBase TargetMethod() => AccessTools.GetDeclaredMethods(typeof(BoardingConfigUi))
                .Find(m => m.Name.StartsWith("<Update>", StringComparison.Ordinal) &&
                    m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(ModalWindowResult));

            static bool Prefix(ModalWindowResult result, string inputString, int ____currentDroneSlot)
            {
                if (Locked) return false;
                if (Local) return true;
                if (result == ModalWindowResult.OK && inputString.Length <= 20 &&
                    inputString.IndexOfAny(new[] { '|', '=', ':', '<', '>', '\n', '\r', '\0' }) < 0)
                    Send(new FleetEdit(FleetAction.Rename, ____currentDroneSlot + 1, 0, inputString));
                DialogUI.Instance.CloseDialog();
                return false;
            }
        }

        [HarmonyPatch]
        static class Equipment
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (var type in new[] { typeof(BoardingConfigUi), typeof(BoardingConfigShipUpgradeUi) })
                {
                    yield return AccessTools.Method(type, "RemoveCurrentItemFromInventoryAndInstall");
                    yield return AccessTools.Method(type, "RemoveCurrentUpgradeAndMoveToInventory");
                }
            }

            static bool Prefix(object __instance, MethodBase __originalMethod)
            {
                if (Locked) return false;
                if (Local) return true;
                bool install = __originalMethod.Name == "RemoveCurrentItemFromInventoryAndInstall";
                var ui = Traverse.Create(__instance);
                var item = install ? ui.Method("CurInvSlot").GetValue<BoardingConfigInventorySlot>()?.InventoryItem : null;
                if (__instance is BoardingConfigUi)
                {
                    var selected = ui.Field("_selectedDrone").GetValue<BoardingConfigSelectedDrone>();
                    if (install && item != null && selected.ThisDrone != null)
                        Send(new FleetEdit(FleetAction.Equip, FleetOperations.Index(item), selected.ThisDrone.DroneNumber));
                    else if (!install) Send(new FleetEdit(FleetAction.Store, FleetOperations.Index(selected.SelectedUpgrade)));
                }
                else
                {
                    if (!install) item = ui.Field("_shipPanel").GetValue<BoardingConfigShipPanel>().SelectedUpgrade;
                    if (item != null) Send(new FleetEdit(install ? FleetAction.InstallShip : FleetAction.StoreShip,
                        FleetOperations.Index(item)));
                }
                return false;
            }
        }

        [HarmonyPatch(typeof(UIModListSimple), "Execute", typeof(bool))]
        static class Queue
        {
            static bool Prefix(UIModListSimple __instance, ref bool __result)
            {
                if (Locked) return false;
                if (Local) return true;
                if (__instance != ModificationUI.Instance.QueueContainer.modList) return false;
                var batch = new List<FleetEdit>();
                var groups = (Dictionary<string, UIModCategory>)categories.GetValue(__instance);
                if (groups == null || groups.Count == 0) return false;
                foreach (var group in groups.Values)
                foreach (var row in (List<UIModItem>)entries.GetValue(group))
                {
                    var mod = row.ModificationList[0];
                    bool craft = mod is CraftGeneratorMod || mod is CraftGathererMod || mod is CraftTowMod;
                    var action = craft ? FleetAction.Craft : mod is ScrapMod ? FleetAction.Scrap : FleetAction.Modify;
                    object target = row.InventoryItem;
                    if (row.OriginalUIItem is UIDroneItem drone) target = drone.Drone;
                    if (target is TempInventoryItem temp) target = temp.OriginalItem;
                    if (mod is RepairShipSlotMod || mod is RepairShipVisualMod) target = ShipSystems.Ship;
                    int index = craft ? 0 : FleetOperations.Index(target);
                    for (int i = 0; i < row.UseCount; i++)
                    {
                        if (batch.Count == Session.MaxEdits)
                        {
                            Game.FleetNotice = "Execute up to eight modifications at once.";
                            return false;
                        }
                        batch.Add(new FleetEdit(action, index, 0, mod.GetType().Name));
                    }
                }
                __result = Send(batch.ToArray());
                return false;
            }
        }
    }
}
