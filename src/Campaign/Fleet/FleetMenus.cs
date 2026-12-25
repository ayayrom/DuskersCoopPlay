using System;
using System.Collections.Generic;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    internal static class FleetMenus
    {
        static Session Game => NativePiloting.Game;
        static bool Local => Game == null || Game.Hosting || NavigationGuard.Applying;
        static bool Locked => Game?.Finalizing == true || GameSync.Rebuilding && !NavigationGuard.Applying;

        // Native E treats submission as completion and immediately rebuilds
        // every list. Guests must keep the selection until the host commits.
        [HarmonyPatch(typeof(ModificationUI), "Update")]
        internal static class ExecuteKey
        {
            static bool Prefix(ModificationUI __instance)
            {
                if (Game == null || Dialogs.Visible || !UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.E)) return true;
                Execute(__instance);
                UnityEngine.Input.ResetInputAxes();
                return false;
            }

            internal static void Execute(ModificationUI window)
            {
                if (!window.QueueContainer.modList.Execute()) CommonAudioHelper.Instance.PlayErrorSound();
                else
                {
                    GameAudio.Play2DSFX(GameAudio.SoundEnum.UIDialogShow);
                    if (Game.Hosting) FleetFocus.RefreshMods(window, true);
                }
            }
        }

        static bool Send(params FleetEdit[] edits)
        {
            if (Game.Hosting)
            {
                GameSync.Active.TrackHostEdits(edits);
                return true;
            }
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

        internal static void Before(FleetEditRequest request)
        {
            if (request.IsCancelled) return;
            if (request.Operation == FleetOperation.Visibility)
            {
                if (!request.Visible && !Local && !CrewNavigation.Switching && Boarding.Preparing)
                    request.Cancel("Waiting for the host to finish boarding.");
                return;
            }
            if (Locked)
            {
                request.Cancel("Fleet changes are locked.");
                return;
            }
            if (Game == null || NavigationGuard.Applying) return;
            if (request.Operation == FleetOperation.ExecuteQueue)
            {
                bool accepted = Queue(request.Queue);
                if (!Game.Hosting) request.HandleQueue(accepted);
                return;
            }

            if (!Game.Hosting) request.Cancel("Fleet changes go through the host.");
            switch (request.Operation)
            {
                case FleetOperation.Swap:
                    if (Array.Exists(Fleet.Members, d => d.DroneNumber == request.Slot))
                        Send(new FleetEdit(FleetAction.Assign, request.Slot, request.OtherSlot));
                    else Send(new FleetEdit(FleetAction.Assign, request.OtherSlot, request.Slot));
                    break;
                case FleetOperation.Rename:
                    var name = request.Name;
                    if (request.Confirmed && name != null && name.Length <= 20 &&
                        name.IndexOfAny(new[] { '|', '=', ':', '<', '>', '\n', '\r', '\0' }) < 0)
                        Send(new FleetEdit(FleetAction.Rename, request.Slot, 0, name));
                    break;
                case FleetOperation.Equip:
                    if (request.Item != null && request.Slot > 0)
                        Send(new FleetEdit(FleetAction.Equip, FleetOperations.Index(request.Item), request.Slot));
                    break;
                case FleetOperation.Unequip:
                    if (request.Item != null) Send(new FleetEdit(FleetAction.Store, FleetOperations.Index(request.Item)));
                    break;
                case FleetOperation.InstallShipUpgrade:
                case FleetOperation.RemoveShipUpgrade:
                    if (request.Item != null) Send(new FleetEdit(request.Operation == FleetOperation.InstallShipUpgrade ?
                        FleetAction.InstallShip : FleetAction.StoreShip, FleetOperations.Index(request.Item)));
                    break;
            }
        }

        static bool Queue(UIModItem[] rows)
        {
            if (rows == null || rows.Length == 0) return false;
            var batch = new List<FleetEdit>();
            foreach (var row in rows)
            {
                var mod = row.ModificationList[0];
                bool craft = mod is CraftGeneratorMod || mod is CraftGathererMod || mod is CraftTowMod;
                var action = craft ? FleetAction.Craft : mod is ScrapMod ? FleetAction.Scrap : FleetAction.Modify;
                object target = row.InventoryItem;
                // The queue wraps the modification row, which wraps the drone.
                // The UI pools both rows as soon as the selection changes. The
                // copied modification retains the actual target throughout.
                if (target == null && !craft)
                {
                    var field = AccessTools.GetDeclaredFields(mod.GetType()).Find(f =>
                        typeof(IDrone).IsAssignableFrom(f.FieldType));
                    target = field?.GetValue(mod);
                    if (target == null && row.OriginalUIItem is UIDroneItem drone) target = drone.Drone;
                }
                if (target is TempInventoryItem temp) target = temp.OriginalItem;
                if (mod is RepairShipSlotMod || mod is RepairShipVisualMod) target = ShipSystems.Ship;
                int index = craft ? 0 : FleetOperations.Index(target);
                for (int i = 0; i < row.UseCount; i++)
                {
                    if (!Game.Hosting && batch.Count == Session.MaxEdits)
                    {
                        Game.FleetNotice = "Execute up to eight modifications at once.";
                        return false;
                    }
                    batch.Add(new FleetEdit(action, index, 0, mod.GetType().Name));
                }
            }
            return Send(batch.ToArray());
        }
    }
}
