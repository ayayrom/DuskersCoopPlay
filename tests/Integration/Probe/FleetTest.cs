using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using CoopPlay;
using HarmonyLib;
using DuskersAPI;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class Probe
{
    static void FocusMods(ModificationUI window, string state, IUIList list)
    {
        var ui = Traverse.Create(window);
        var type = ui.Field("currentViewState").GetValue().GetType();
        ui.Method("SetView", Enum.Parse(type, state)).GetValue();
        ui.Field("selectedList").SetValue(list);
        list.MoveToTopOrSelected();
    }

    [HarmonyPatch]
    static class BoardingKeys
    {
        static KeyCode pressed;

        static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(BoardingConfigUi), "Update");
            yield return AccessTools.Method(typeof(BoardingConfigUi), "ProcessKeyPressesForBoardSection");
            yield return AccessTools.Method(typeof(BoardingConfigUi), "ProcessKeyPressesForUpperSection");
            yield return AccessTools.Method(typeof(BoardingConfigUi), "CheckForKeyPressForNumericIndexSelect");
            yield return AccessTools.Method(typeof(BoardingConfigShipUpgradeUi), "Update");
        }

        static bool Pressed(KeyCode key) => key == pressed;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            Transpilers.MethodReplacer(instructions,
                AccessTools.Method(typeof(Input), "GetKeyDown", new[] { typeof(KeyCode) }),
                AccessTools.Method(typeof(BoardingKeys), nameof(Pressed)));

        internal static void Press(KeyCode key)
        {
            object panel = BoardingConfigShipUpgradeUi.Instance.IsVisible ?
                (object)BoardingConfigShipUpgradeUi.Instance : BoardingConfigUi.Instance;
            pressed = key;
            try { AccessTools.Method(panel.GetType(), "Update").Invoke(panel, null); }
            finally { pressed = KeyCode.None; }
        }
    }

    static string FleetKey()
    {
        var player = GlobalSettings.GameState.ThePlayer;
        return player.DaysAlive + "/" + player.Inventory.Scrap + "/" + player.Inventory.TotalPropulsionFuel + "/" +
            player.Inventory.JumpFuel + "/" + Convert.ToBase64String(FleetFrame.Capture(player));
    }

    static IDrone Member(int n) => Array.Find(Fleet.Members, d => d.DroneNumber == n);

    static void CheckFleetBytes(LocalPlayer player)
    {
        using (var buffer = new MemoryStream())
        using (var w = new BinaryWriter(buffer))
        {
            var state = FleetOperations.State(player, w, null, out int offset);
            Check(state == FleetOperations.State(player, w, state, out _), "Unchanged fleet was copied");
            var mods = Multiplayer.CaptureState();
            var history = new byte[] { 0, 0, 0, 0, 19, 24 };
            var snapshot = CampaignSnapshot.Capture(state, offset, mods, history);
            buffer.SetLength(0);
            w.Write(FleetFrame.Capture(player));
            w.Write(mods.Length);
            w.Write(mods);
            w.Write(history);
            Check(Protocol.Matches(snapshot, buffer.ToArray()), "Campaign snapshot changed wire format");

            // Cross the compression threshold on the game's own Mono runtime.
            var data = new byte[128 * 1024];
            for (int i = 0; i < data.Length; i++) data[i] = (byte)(i % 251);
            buffer.SetLength(0);
            w.Write(0);
            w.Write(data);
            var encoded = CampaignSnapshot.EncodeHistory(buffer, null);
            Check(encoded == CampaignSnapshot.EncodeHistory(buffer, encoded), "Unchanged history was copied");
            int marker = BitConverter.ToInt32(encoded, 0);
            if (marker == 0)
            {
                Check(Protocol.Matches(encoded, buffer.ToArray()), "Uncompressed history changed");
                buffer.SetLength(Protocol.MaxWorld / 2 + 1);
                try { CampaignSnapshot.EncodeHistory(buffer, null); }
                catch (InvalidOperationException)
                {
                    Log("Large campaign history kept uncompressed within the snapshot limit");
                    return;
                }
                throw new Exception("Oversized uncompressed history accepted");
            }
            Check(marker == data.Length, "Wrong history length");
            using (var source = new MemoryStream(encoded, sizeof(int), encoded.Length - sizeof(int)))
            using (var zip = new DeflateStream(source, CompressionMode.Decompress))
            using (var reader = new BinaryReader(zip))
                Check(Protocol.Matches(data, reader.ReadBytes(marker)), "Compressed history changed");
        }
    }

    void Refit()
    {
        Ok(Cargo.Set(Supply.Scrap, 31));
        Ok(ShipSystems.Grant(ShipUpgradeType.RemotePower, true));
        Ok(DroneAbilities.Grant(DroneUpgradeType.Sensor, out var sensor));
        Ok(DroneAbilities.Grant(DroneUpgradeType.Scanner, out var spare));
        ((IStorageUpgrade)sensor).OverrideQuantity(2);
        sensor.NumMissions = 3;
        sensor.BreakProbability = 0.125f;
        Ok(Cargo.Equip(Member(2), 1, sensor));
        Member(2).DroneName = "Pioneer";
        Member(2).OverrideCurrentHitpoints(45);
        Member(2).CanBeFullyRepaired = true;
        Ok(Boarding.Assign(Member(2), 1));
        Ok(Boarding.Assign(Member(3), 5));
    }

    CrewView Panel => Host ? CrewView.System : index == 1 ? CrewView.Modifications :
        index == 2 ? CrewView.Ship : CrewView.Drones;

    // Guests can join in a different order from the test processes.
    int PlayerSlot(int player) => Array.IndexOf(Session.Players, "Player " + player);

    bool HasPanel(int player, CrewView expected)
    {
        int slot = PlayerSlot(player);
        return slot >= 0 && Session.Views[slot] == expected;
    }
    readonly List<string> fleetChanges = new List<string>();

    // A relay guest can already see the new loadout while the host is
    // waiting for another successor to verify the recovery checkpoint.
    bool FleetEditConfirmed => !Session.Editing && !Session.ApplyingSnapshot;

    static Transform CrewPanel => SystemOverlayUI.Instance == null ? null :
        SystemOverlayUI.Instance.transform.FindChild("panelMap/CoopCrew");

    void CheckCrew(bool visible, bool boarding = false)
    {
        var panel = CrewPanel;
        Check((panel != null && panel.gameObject.activeInHierarchy) == visible,
            "Wrong crew visibility on " + Session.Stage + " / " + Controls.Focus);
        Check(CrewNavigation.OnMap(Session) == visible, "Map shortcuts active on wrong screen");
        var loadout = BoardingConfigUi.Instance;
        var specs = loadout == null ? null : loadout.transform.FindChild("PanelPlayerShip/PanelShipInfo");
        var boardPanel = specs == null ? null : specs.FindChild("CoopCrew") as RectTransform;
        Check((boardPanel != null && boardPanel.gameObject.activeInHierarchy) == boarding,
            "Wrong boarding roster visibility on " + Session.Stage + " / " + Controls.Focus);
        if (!visible && !boarding) return;
        if (boarding)
        {
            panel = boardPanel;
            var screen = (RectTransform)loadout.transform;
            var corners = new Vector3[4];
            boardPanel.GetWorldCorners(corners);
            Check(screen.InverseTransformPoint(corners[0]).y > screen.rect.yMin &&
                specs.InverseTransformPoint(corners[1]).y < ((RectTransform)specs).rect.yMin,
                "Boarding roster clipped or covering the specs");
        }
        var native = boarding ? specs : SystemOverlayUI.Instance.transform.FindChild("PanelRightMask/PanelTargetInfo");
        Check(panel.FindChild("Frame").GetComponent<Image>().sprite == native.GetComponent<Image>().sprite,
            "Crew frame does not match the map");
        var title = panel.FindChild("Caption/Title").GetComponent<Text>();
        var heading = boarding ? loadout.transform.FindChild("PanelTitle/Text") : native.FindChild("TextName");
        Check(title.font == heading.GetComponent<Text>().font && title.text == "Crew  " + count + "/4",
            "Wrong crew heading");
        foreach (var graphic in panel.GetComponentsInChildren<Graphic>())
        {
            Check(!graphic.raycastTarget, "Crew blocks the map");
            if (graphic is Text label) Check(!label.text.Contains("[M]") && !label.text.Contains("[S]") &&
                !label.text.Contains("[D]"), "Unexpected configuration shortcuts");
        }
        Check(panel.FindChild("Operator" + Session.Slot).GetComponent<Text>().text.StartsWith("> "),
            "Missing local player marker");
        var palette = new HashSet<Color>();
        for (int i = 0; i < count; i++)
        {
            var color = panel.FindChild("Operator" + i).GetComponent<Text>().color;
            Check(color == CrewHud.Player(i) && palette.Add(color), "Missing or duplicated seat color");
        }
    }

    bool SharedDroneCursor()
    {
        var ui = Traverse.Create(BoardingConfigUi.Instance);
        if (!Seen("focus-drone", index))
        {
            var hovered = ui.Field("_droneSlots").GetValue<BoardingConfigDronePanel[]>()[1].borderImage.rectTransform;
            var canvas = hovered.GetComponentInParent<Canvas>();
            var point = RectTransformUtility.WorldToScreenPoint(canvas.worldCamera, hovered.TransformPoint(hovered.rect.center));
            Check(FleetCursors.Read(CrewView.Boarding, point).Target == 1, "Mouse hover missed drone 2");
            ui.Field("_currentDroneSlot").SetValue(0);
            ui.Method("SetFocusOnUpperPanel").GetValue();
            Mark("focus-drone");
            return false;
        }
        var panel = ui.Field("_droneSlots").GetValue<BoardingConfigDronePanel[]>()[0].borderImage;
        for (int i = 0; i < count; i++)
        {
            var stripe = panel.transform.FindChild("CrewSeat" + i);
            if (stripe == null || !stripe.gameObject.activeInHierarchy) return false;
            var mark = stripe.GetComponent<Image>();
            Check(!mark.raycastTarget && mark.color == CrewHud.Player(i) &&
                mark.rectTransform.anchorMin.x == i / 4f && mark.rectTransform.anchorMax.x == (i + 1) / 4f,
                "Overlapping or incorrect color on drone 1");
        }
        return true;
    }

    void CheckMountedScrap(LocalPlayer player)
    {
        var original = FleetOperations.State(player);
        var drone = player.Drones.Find(member => member.NumberOfUpgradesInstalled() > 0);
        var gear = drone.Upgrades.Find(item => item != null);
        int value = ModificationsHelper.CalculateScrapValue(gear);
        int count = Cargo.Count(InventoryTypeEnum.DroneUpgrade);
        Ok(Cargo.Resize(count));
        var full = FleetOperations.State(player);
        using (var reader = new BinaryReader(new MemoryStream(full, false)))
        {
            ResourcesFrame.Read(reader);
            FleetFrame.Read(reader);
        }
        var edit = new FleetEdit(FleetAction.Scrap, FleetOperations.Index(gear));
        Check(FleetOperations.Apply(new[] { edit }, full) &&
            !drone.Upgrades.Contains(gear) && Cargo.Count(InventoryTypeEnum.DroneUpgrade) == count &&
            Cargo.Get(Supply.Scrap) == 8 + value, "Mounted scrap required a spare cargo slot");
        int resizes = 0;
        using (GameActions.Before.Subscribe(probeMod, action =>
        {
            if (action.Name == "cargo.resize") resizes++;
        }))
        using (var reader = new BinaryReader(new MemoryStream(original, false)))
        {
            var resources = ResourcesFrame.Read(reader);
            FleetFrame.Read(reader).Restore(player);
            resources.Apply(player);
            player.Inventory.InitialRefresh();
        }
        Check(resizes == 0 && Protocol.Matches(original, FleetOperations.State(player)),
            "Fleet restore issued a resize or lost the original capacity");
    }

    void FleetTest()
    {
        Check(Session != null, "Session ended");
        switch (step)
        {
            case 4:
                // Cargo can change as soon as the other players see our pin.
                if (!Seen("map-pins", index) && !Together("starting", FleetKey())) return;
                bool pins = true;
                for (int i = 0; i < count; i++)
                {
                    var pin = CrewMarkers()[i];
                    pins &= pin != null && pin.Visible && pin.Icon.color == CrewHud.Player(i);
                }
                if (!AllObserved("map-pins", pins)) return;
                CheckCrew(true);
                Check(!Session.FollowHost, "Follow should be opt-in");
                Session.Notification += item =>
                {
                    if (item.Kind != EventKind.FleetChange) return;
                    Check(item.Message.StartsWith(Session.Players[item.Slot] + " "), "Missing fleet editor");
                    Log("Fleet change " + item.Message);
                    fleetChanges.Add(item.Message);
                };
                if (Host)
                {
                    if (Maps.SelectedShip.IsQuarantined) Ok(Derelicts.Configure(Maps.SelectedShip, quarantined: false));
                    Ok(Cargo.Set(Supply.Scrap, 8));
                    CheckMountedScrap(GlobalSettings.GameState.ThePlayer);
                    CheckFleetBytes(GlobalSettings.GameState.ThePlayer);
                    var before = FleetOperations.State(GlobalSettings.GameState.ThePlayer);
                    var buy = new FleetEdit(FleetAction.Craft, 0, 0, nameof(CraftGeneratorMod));
                    Check(!FleetOperations.Apply(new[] { buy, buy }, before), "Accepted an unaffordable batch");
                    Check(Protocol.Matches(before, FleetOperations.State(GlobalSettings.GameState.ThePlayer)),
                        "Failed purchase left a partial change");
                }
                else
                {
                    int limit = Cargo.Capacity;
                    Check(Cargo.Resize(limit + 1).Status == ActionStatus.Cancelled && Cargo.Capacity == limit,
                        "Guest could resize the host's cargo");
                    Session.FollowHost = true;
                    CrewNavigation.Toggle(Panel);
                    Check(!Session.FollowHost, "Follow locked the guest out of " + Panel);
                }
                Next();
                break;
            case 5:
                if (!AllObserved("panels", Cargo.Get(Supply.Scrap) == 8)) return;
                Check(CrewNavigation.Current == Panel, "Wrong independent view");
                if (count == 4 && !AllObserved("panel-roster", HasPanel(0, CrewView.System) &&
                    HasPanel(1, CrewView.Modifications) && HasPanel(2, CrewView.Ship) &&
                    HasPanel(3, CrewView.Drones))) return;
                CheckCrew(Host);
                if (Host && count == 4)
                {
                    var screens = new[] { "System Map", "Modifications", "Ship Config", "Drone Config  D1" };
                    for (int i = 0; i < count; i++)
                    {
                        int slot = PlayerSlot(i);
                        Check(CrewPanel.FindChild("Operator" + slot).GetComponent<Text>().text.EndsWith("Player " + i),
                            "Wrong crew member " + i);
                        Check(CrewPanel.FindChild("Screen" + slot).GetComponent<Text>().text == screens[i],
                            "Wrong screen for player " + i);
                    }
                }
                if (Host)
                {
                    int before = Cargo.Items.Length;
                    Mark("items", before.ToString());
                }
                // A guest can finish the panel check before the host does.
                // Record the inventory before anyone sends a purchase.
                else if (!Seen("items")) return;
                else if (index == 1)
                {
                    var ui = ModificationUI.Instance;
                    ui.CraftingList.Refresh();
                    var rows = Traverse.Create(ui.CraftingList).Field("craftingItems").GetValue<UIUpgradeItem[]>();
                    var generator = Array.Find(rows, row => row.ModificationList.Exists(m => m is CraftGeneratorMod));
                    Check(generator != null, "Native generator recipe missing");
                    var queue = ui.QueueContainer.modList;
                    Check(queue.AddBackendItem("craft", new CraftGeneratorMod(), false, generator), "Native recipe queue");
                    FocusMods(ui, "QueuePanel", queue);
                    FleetFocus.RefreshMods(ui, false);
                    Check(queue.GetHighlightedItem() != null, "Another edit cleared the guest queue highlight");
                    GameSaveFile.Save("HNT_DISABLE", false);
                    GameSaveFile.Save("WS_FP_SCRAP", false);
                    GameSaveFile.Save("MISSIONS", 0);
                    Check(!queue.Execute() && Dialogs.Visible && !Session.Editing, "Guest skipped workshop confirmation");
                    AccessTools.Method(typeof(DialogUI), "CloseDialogWithResult")
                        .Invoke(DialogUI.Instance, new object[] { ModalWindowResult.Yes });
                    Check(Session.Editing, "Confirmed guest execution bypassed host");
                }
                else Check(Session.RequestFleet(new FleetEdit(FleetAction.Craft, 0, 0, nameof(CraftGeneratorMod))),
                    "Purchase request");
                Next();
                break;
            case 6:
                if (!Seen("purchase", index))
                {
                    if (Session.Editing || !Seen("items") || Cargo.Get(Supply.Scrap) != 0) return;
                    Check(Cargo.Items.Length == int.Parse(ReadMarker("items")) + 1, "Duplicate purchase");
                    Check(fleetChanges.Count == 1 && fleetChanges[0].EndsWith("crafted Generator"), "Missing craft notice");
                    Check(CrewNavigation.Current == Panel, "Edit moved another player");
                    Mark("purchase", FleetKey());
                }
                if (!Together("purchase", ReadMarker("purchase", index))) return;
                new Harmony("test.coopplay.boarding").PatchAll(typeof(BoardingKeys));
                if (Host) Ok(Boarding.Open());
                Next();
                break;
            case 7:
                var panel = index % 2 == 0 ? CrewView.Ship : CrewView.Modifications;
                if (!Seen("opened", index))
                {
                    if (!Boarding.Preparing || Session.Stage != Stage.Boarding || !Session.AllReady) return;
                    CheckCrew(false, true);
                    if (!Host)
                    {
                        AccessTools.Method(typeof(GalaxyMapManager), "CancelButtonPressed").Invoke(GalaxyMapManager.Instance, null);
                        BoardingKeys.Press(KeyCode.Escape);
                        CrewNavigation.BoardingPanels(Session);
                        Check(Boarding.Preparing && BoardingConfigUi.Instance.IsVisible && !SystemOverlayUI.Instance.IsVisible,
                            "Guest dismissed boarding or exposed the map");
                    }
                    CrewNavigation.Toggle(panel);
                    Mark("opened");
                    frames = 0;
                    return;
                }
                if (!Seen("boarding-panels", index))
                {
                    Check(CrewNavigation.Current == panel && Boarding.Preparing, "Boarding panel " + panel);
                    CheckCrew(false);
                    if (panel == CrewView.Ship) BoardingKeys.Press(KeyCode.Escape);
                    else CrewNavigation.Toggle(panel);
                    Mark("boarding-panels");
                    frames = 0;
                    return;
                }
                Check(CrewNavigation.Current == CrewView.Boarding && BoardingConfigUi.Instance.IsVisible &&
                    !SystemOverlayUI.Instance.IsVisible && GalaxyMapManager.ShowingUI,
                    "Boarding panel did not return");
                if (!Together("forced")) return;
                if (index == 1) AccessTools.Method(typeof(BoardingConfigUi), "SwapDroneSlots")
                    .Invoke(BoardingConfigUi.Instance, new object[] { 2, 4 });
                Next();
                break;
            case 8:
                if (Member(5) == null || !Together("arranged", FleetKey())) return;
                Check(fleetChanges.Contains("Player 1 moved drone 3 to slot 5"), "Missing guest configuration notice");
                if (index == 1) Disconnect(Session);
                Next();
                break;
            case 9:
                // Once every player has observed the second swap, the host
                // can cancel boarding before the guest's next Update.
                if (!Seen("host-arranged", index))
                {
                    if (Session.Reconnecting || Session.Count != count || !Session.AllReady ||
                        (index <= 1 && Session.Reconnects == 0)) return;
                    Check(Boarding.Preparing && BoardingConfigUi.Instance.IsVisible, "Rejoin lost boarding");
                    if (!Together("rejoin")) return;
                    if (Host && Member(5) != null)
                        AccessTools.Method(typeof(BoardingConfigUi), "SwapDroneSlots")
                            .Invoke(BoardingConfigUi.Instance, new object[] { 4, 2 });
                    if (!fleetChanges.Contains("Player 0 moved drone 5 to slot 3") || Member(3) == null) return;
                }
                if (!Together("host-arranged")) return;
                if (Host)
                {
                    BoardingKeys.Press(KeyCode.Escape);
                    // Run co-op before the map gets its next update.
                    CrewNavigation.BoardingPanels(Session);
                    Check(!BoardingConfigUi.Instance.IsVisible && SystemOverlayUI.Instance.IsVisible,
                        "Escape reopened boarding over the map");
                }
                Next();
                break;
            case 10:
                if (!Session.AllReady || Session.Stage != Stage.Map || Member(3) == null ||
                    CrewNavigation.Current != Panel || !Together("restored")) return;
                Check(!Session.FollowHost, "Lost follow preference");
                Log("Independent panels, concurrent crafting, forced loadout, rejoin and cancellation passed");
                if (Host)
                {
                    Ok(Cargo.Set(Supply.Scrap, 12));
                    Member(2).OverrideCurrentHitpoints(30);
                }
                Next();
                break;
            case 11:
                if (!AllObserved("ready-repair", Member(2).CurrentHitPoints == 30 && Cargo.Get(Supply.Scrap) == 12)) return;
                if (index == 1)
                {
                    var mods = ModificationUI.Instance;
                    var list = mods.DroneList;
                    list.MoveToTop();
                    list.MoveDown();
                    var target = (UIDroneItem)list.SelectHighlightedItem();
                    Check(target.Drone.DroneNumber == 2, "Wrong repair target");
                    mods.ModificationContainer.modList.Clear(false);
                    mods.ModificationContainer.SetItem(target, false);
                    var choices = mods.ModificationContainer.modList;
                    choices.MoveToTop();
                    var repair = (UIModItem)choices.GetHighlightedItem();
                    Check(repair.ModificationList[0] is RepairHpMod, "Missing repair option");
                    mods.QueueContainer.SetItem(repair, false);
                    FocusMods(mods, "ModificationPanel", choices);
                    FleetMenus.ExecuteKey.Execute(mods);
                    Check(Session.Editing, "Repair not submitted");
                }
                Next();
                break;
            case 12:
                if (Session.Editing || !fleetChanges.Exists(s => s.Contains("Repair Hp"))) return;
                Check(Member(2).CurrentHitPoints == 40 && Cargo.Get(Supply.Scrap) == 11, "Wrong repair or cost");
                if (index == 1)
                {
                    var ui = ModificationUI.Instance;
                    Check(ui.DroneList.CurrentHighlightedIndex == 1, "Repair lost selection");
                    Check(ReferenceEquals(Traverse.Create(ui).Field("selectedList").GetValue<IUIList>(), ui.ModificationContainer.modList) &&
                        ui.ModificationContainer.modList.GetHighlightedItem() != null, "Guest lost modification panel focus");
                }
                if (!Together("repaired", FleetKey())) return;
                if (count == 4)
                {
                    if (Host)
                    {
                        Ok(DroneAbilities.Grant(DroneUpgradeType.Lure, out var lure));
                        ((IStorageUpgrade)lure).OverrideQuantity(0);
                        Ok(Cargo.Equip(Member(2), 1, lure));
                    }
                    Next();
                    break;
                }
                step += 2;
                goto case 14;
            case 13:
                if (!AllObserved("equipped", Member(2).Upgrades[1] is LureUpgrade)) return;
                if (index == 1 && !Seen("refill-request", index))
                {
                    var mods = ModificationUI.Instance;
                    var rows = Traverse.Create(mods.DroneUpgradeList).Field("itemList").GetValue<UIUpgradeItem[]>();
                    var lure = Array.Find(rows, row => row.InventoryItem == Member(2).Upgrades[1]);
                    Check(lure != null, "No installed lure in modifications");
                    var choices = mods.ModificationContainer.modList;
                    choices.Clear(false);
                    mods.ModificationContainer.SetItem(lure, false);
                    choices.MoveToTop();
                    for (int i = 0; i < choices.ItemCount; i++)
                    {
                        var choice = (UIModItem)choices.GetHighlightedItem();
                        if (choice.ModificationList[0] is AddLuresMod)
                        {
                            mods.QueueContainer.SetItem(choice, false);
                            break;
                        }
                        choices.MoveDown();
                    }
                    FleetMenus.ExecuteKey.Execute(mods);
                    Check(Session.Editing, "Equipment refill not submitted");
                    Mark("refill-request");
                }
                if (!AllObserved("refilled", FleetEditConfirmed && Member(2).Upgrades[1] is IStorageUpgrade storage &&
                    storage.Quantity == 3 && Cargo.Get(Supply.Scrap) == 9)) return;
                if (index == 3)
                {
                    BoardingKeys.Press(KeyCode.Alpha2);
                    BoardingKeys.Press(KeyCode.Return);
                    var ui = Traverse.Create(BoardingConfigUi.Instance);
                    var selected = ui.Field("_selectedDrone").GetValue<BoardingConfigSelectedDrone>();
                    Check(selected.ThisDrone?.DroneNumber == 2, "Drone 2 not selected");
                    selected.SetCursorAtSlot(1);
                    ui.Method("RemoveCurrentUpgradeAndMoveToInventory").GetValue();
                    Check(Session.Editing, "Guest lure removal not submitted");
                }
                Next();
                break;
            case 14:
                if (count == 4)
                {
                    if (!FleetEditConfirmed || Member(2).Upgrades[1] != null || !Together("unequipped", FleetKey())) return;
                    if (index == 3)
                    {
                        var ui = Traverse.Create(BoardingConfigUi.Instance);
                        var selected = ui.Field("_selectedDrone").GetValue<BoardingConfigSelectedDrone>();
                        Check(selected.ThisDrone == Member(2) && selected.CurrentSlotIndex == 1 &&
                            !ui.Field("_upperSectionHasFocus").GetValue<bool>(), "Unequipping reset loadout cursor");
                    }
                }
                if (Host)
                {
                    Check(!Boarding.Preparing && !GalaxyMapManager.ShowingUI, "Map still blocked after Escape");
                    Ok(Boarding.Open());
                }
                Next();
                break;
            case 15:
                if (!Boarding.Preparing || Session.Stage != Stage.Boarding || !Session.AllReady) return;
                if (!Host)
                {
                    Check(!Boarding.Assign(Member(1), 4).Succeeded, "Guest reassigned");
                    Check(!DroneAbilities.Grant(DroneUpgradeType.Scanner, out _).Succeeded, "Guest granted equipment");
                }
                if (!Together("prepare")) return;
                if (!AllObserved("overlap", SharedDroneCursor())) return;
                if (index == 1 && !Seen("rename", index))
                {
                    Check(Session.RequestFleet(new FleetEdit(FleetAction.Rename, 1, 0, "Voyager")), "Boarding rename");
                    Mark("rename");
                }
                if (!AllObserved("renamed", FleetEditConfirmed && Member(1)?.DroneName == "Voyager")) return;
                Check(fleetChanges.Contains("Player 1 renamed drone 1 to Voyager"), "Missing rename notice");
                if (Host) Refit();
                Next();
                break;
            case 16:
                if (Member(1)?.DroneName != "Pioneer" || Member(5) == null || Cargo.Get(Supply.Scrap) != 31) return;
                var sensor = Member(1).Upgrades[1];
                Check(Member(1).CurrentHitPoints == 45 && sensor.NumMissions == 3 &&
                    ((IStorageUpgrade)sensor).Quantity == 2 && sensor.BreakProbability == 0.125f, "Refit");
                Check(ShipSystems.Get(ShipUpgradeType.RemotePower) != null && Cargo.Items.Length > 0, "Ship cargo");
                if (!Together("refit", FleetKey())) return;
                if (index == count - 1)
                    Check(Session.RequestFleet(new FleetEdit(FleetAction.StoreShip,
                        FleetOperations.Index(ShipSystems.Get(ShipUpgradeType.RemotePower)))), "Guest ship removal");
                Next();
                break;
            case 17:
                if (!AllObserved("stored", FleetEditConfirmed && ShipSystems.Get(ShipUpgradeType.RemotePower) == null)) return;
                Check(fleetChanges.Exists(s => s.StartsWith("Player " + (count - 1) + " removed ") &&
                    s.EndsWith(" from the ship")), "Missing ship removal notice");
                if (index == 1)
                {
                    var remote = Array.Find(Cargo.Items, item => item is BaseShipUpgrade upgrade &&
                        upgrade.UpgradeType == ShipUpgradeType.RemotePower);
                    Check(Session.RequestFleet(new FleetEdit(FleetAction.InstallShip, FleetOperations.Index(remote))),
                        "Guest ship install");
                }
                Next();
                break;
            case 18:
                if (!FleetEditConfirmed || ShipSystems.Get(ShipUpgradeType.RemotePower) == null ||
                    !Together("installed", FleetKey())) return;
                Check(fleetChanges.Exists(s => s.StartsWith("Player 1 installed ") && s.EndsWith(" on the ship")),
                    "Missing ship install notice");
                if (Host)
                {
                    Member(1).OverrideCurrentHitpoints(Member(1).TotalHitpoints);
                    GameSaveFile.Save("WS_LOAD_NOTFULL", count == 2);
                    BoardingKeys.Press(KeyCode.Return);
                    if (count == 4)
                    {
                        Check(Dialogs.Visible && !Session.Finalizing, "Skipped the reserve drone warning");
                        AccessTools.Method(typeof(DialogUI), "CloseDialogWithResult")
                            .Invoke(DialogUI.Instance, new object[] { ModalWindowResult.Yes });
                    }
                    Check(Boarding.Preparing && BoardingConfigUi.Instance.IsVisible && !BoardingConfigUi.Instance.ReadyToBoard,
                        "Native confirmation tore down the map before launch");
                    Check(Session.Finalizing && !Session.CanLaunch, "Launch did not wait for final acknowledgements");
                }
                Log("Matching ships, resources, cargo, reserve, repairs and loadouts");
                Next();
                break;
            case 19:
                if (!World.IsLoaded || !GlobalSettings.MissionStarted || !Session.AllReady || frames < 100) return;
                CheckCrew(false);
                var first = World.FindDrone(1);
                Check(World.Drones.Length == 2 && first.Name == "Pioneer" && first.MaxHealth == first.Health, "Deployment");
                Check(first.Upgrade(DroneUpgradeType.Sensor) != null && World.FindDrone(3) == null, "Boarded loadout");
                if (Together("deployed", first.PersistentId + "/" + first.Health + "/" + World.FindDrone(2).PersistentId))
                    Finish("PASS");
                break;
        }
    }
}
