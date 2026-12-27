using System.Linq;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    StarSystemInfo preview;
    DungeonInfo homeDock;
    int previewStep, previewUpdates, previewRepairs, firstNumber;
    float previewStart;

    void ChoosePreview(LocalPlayer player)
    {
        preview = Maps.Systems.Where(s => s != Maps.CurrentSystem && s.Dungeons == null)
            .OrderByDescending(s => s.galaxyNode.IsScanned).ThenByDescending(s => s.HasStargate)
            .ThenBy(s => s.InternalId).First();
        homeDock = player.CurrentDockedDungeon;
        firstNumber = UniverseSaveFile.Get("LAST_SHIP_ID", 0);
    }

    void OpenSystem(bool native)
    {
        Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
        if (native)
        {
            // The view shortcut calls this directly. Maps.Preview already
            // restores the dock in its own wrapper.
            Ok(Maps.Select(preview));
            AccessTools.Method(typeof(GalaxyMapManager), "ShowStarSystemView")
                .Invoke(GalaxyMapManager.Instance, new object[] { preview, true, true });
        }
        else Ok(Maps.Preview(preview));
        Check(GlobalSettings.GameState.ThePlayer.CurrentDockedDungeon == homeDock, "Preview moved the dock");
        Check(Maps.SelectedShip?.Parent == preview && preview.Dungeons.Count > 0, "Missing system preview");
        for (int i = 0; i < preview.Dungeons.Count; i++)
            Check(preview.Dungeons[i].Id == firstNumber + i, "Missing preview ship number");
    }

    void CloseSystem()
    {
        Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
        Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
        Check(Maps.SelectedSystem == Maps.CurrentSystem && Maps.SelectedShip == homeDock,
            "Returning from preview selected a different system");
        Check(GalaxySaveFile.Get(preview.GroupKey, "LAST_DOCKED_ID", "") == "",
            "Home dock recorded in previewed system");
    }

    bool PreviewSystems(LocalPlayer player)
    {
        if (Session.ApplyingSnapshot) return false;
        switch (previewStep)
        {
            case 0:
                ChoosePreview(player);
                if (!Together("preview-origin", preview.InternalId + "/" + firstNumber + "/" + homeDock.InternalId))
                    return false;
                if (!Host)
                {
                    previewRepairs = Sync.Checks.Divergences;
                    previewUpdates = Session.FullUpdates;
                    OpenSystem(true);
                    Session.RequestResync();
                }
                previewStart = Time.realtimeSinceStartup;
                break;
            case 1:
                if (Time.realtimeSinceStartup - previewStart < 2 || !Host && Session.FullUpdates == previewUpdates)
                    return false;
                if (!Host)
                {
                    Check(Sync.Checks.Divergences == previewRepairs, "Preview triggered a chart repair");
                    Check(Maps.SelectedShip?.Parent == preview, "Resync closed preview");
                    if (preview.HasStargate)
                        Check(preview.Dungeons.Any(d => d.DungeonType == DungeonTypeEnum.Stargate &&
                            GalaxySaveFile.Get(d.GroupKey, "P", "") == preview.GroupKey),
                            "Resync erased the preview stargate");
                }
                Check(player.CurrentDockedDungeon == homeDock && UniverseSaveFile.Get("LAST_SHIP_ID", 0) == firstNumber &&
                    GalaxySaveFile.Get(preview.GroupKey, "FIRST_SHIP_ID", 0) == 0, "Private preview changed campaign");
                if (!Together("preview-held", GlobalSettings.GameState.NextDungeonId.ToString())) return false;
                if (!Host) CloseSystem();
                break;
            case 2:
                Check(preview.Dungeons == null, "Private system still loaded");
                if (!Together("preview-return", DestinationKey())) return false;
                if (!Host)
                {
                    // Exercise the other exit from a private preview. A fresh
                    // snapshot must arrive before the host opens this system.
                    previewUpdates = Session.FullUpdates;
                    OpenSystem(false);
                    Session.RequestResync();
                }
                break;
            case 3:
                if (!Host && Session.FullUpdates == previewUpdates) return false;
                if (!Together("second-preview")) return false;
                if (Host) OpenSystem(true);
                break;
            case 4:
                if (GalaxySaveFile.Get(preview.GroupKey, "FIRST_SHIP_ID", 0) != firstNumber) return false;
                Check(player.CurrentDockedDungeon == homeDock && Maps.SelectedShip?.Parent == preview,
                    "Opening the same system changed dock or selection");
                if (!Together("preview-shared", RouteKey() + "/" + DestinationKey())) return false;
                CloseSystem();
                break;
            default:
                if (!Together("preview-closed", RouteKey())) return false;
                Log("Private and shared system previews retained dock, numbering and chart");
                return true;
        }
        previewStep++;
        return false;
    }
}
