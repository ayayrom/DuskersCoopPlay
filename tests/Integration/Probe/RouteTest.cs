using System.IO;
using System.Linq;
using CoopPlay;
using DuskersAPI;
using UnityEngine;

public sealed partial class Probe
{
    static string RouteKey() => string.Join("|", Maps.Systems
        .Where(s => s.Dungeons != null).OrderBy(s => s.InternalId).Select(s =>
            s.InternalId + "/" + s.VisitedCount + "/" + GalaxySaveFile.Get(s.GroupKey, "LAST_DOCKED_ID", "") +
            "/" + string.Join(",", s.Dungeons.Select(d =>
                d.Id + "/" + d.InternalId + "/" + d.Name + "/" + d.HaveVisited).ToArray())).ToArray());

    // A returning crew starts in the third system. The guest created a new
    // profile and has never loaded the middle stop or visited its dock.
    void RevisitSystems()
    {
        Check(Session != null, "Disconnected during route");
        if (!Session.AllReady || Session.ApplyingSnapshot || Travel.IsMoving || Maps.CurrentSystem == null) return;
        if (Resume && step >= 10)
        {
            ScannerDamage();
            return;
        }
        if (Resume && step >= 6 && step <= 8)
        {
            TestScanner();
            return;
        }
        if (Host && Maps.View == GalaxyMapState.StarSystems)
        {
            Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
            return;
        }
        if (Maps.View != GalaxyMapState.Dungeons || Maps.SelectedShip?.Parent != Maps.CurrentSystem ||
            Time.realtimeSinceStartup - started < 3) return;
        if (!Resume && step == 4 && Host && !Seen("refueled", index))
        {
            GameSaveFile.Save("MSG_DJ", true);
            GameSaveFile.Save("HNT_DISABLE", true);
            Ok(Cargo.Set(Supply.Jump, 100));
            Ok(Cargo.Set(Supply.Reserve, 100));
            Mark("refueled");
        }
        if (!Resume && step == 4 && (Cargo.Get(Supply.Reserve) != 100 ||
            !Together("origin", Maps.CurrentSystem.InternalId.ToString()))) return;
        if (!Resume && step == 5 && Host)
            GlobalSettings.GameState.ThePlayer.CurrentDockedDungeon.Name = "Middle Dock";
        if ((Resume || step > 4) && !Maps.Systems.Any(s => s.Dungeons?.Any(d => d.Name == "Middle Dock") == true))
            return;
        if (!Together("stop-" + step, RouteKey()) || !Together("chart-" + step, ChartKey()) ||
            !SameScans("scans-" + step)) return;
        if (Resume && step == 4)
        {
            string prior = Path.Combine(Path.GetDirectoryName(sync), "route");
            Check(RouteKey() == File.ReadAllText(Path.Combine(prior, "stop-6-0")), "Lost a dock on reload");
        }
        if (step == 9)
        {
            Check(Maps.CurrentSystem == RouteOrigin(), "Missed the first system");
            if (!Together("video-schedule", UniverseSaveFile.Get("PLAYER", "MTIME", -1f).ToString())) return;
            if (!Together("home", SaveKey()) || !Together("home-orbits", OrbitKey())) return;
            Log("Returned to the first system with matching equipment, routes and shortcuts");
            Next();
            return;
        }
        if (Resume && step == 5 || step == 6)
        {
            if (Resume)
                Check(GlobalSettings.GameState.ThePlayer.CurrentDockedDungeon.Name == "Middle Dock",
                    "Did not return to the saved dock");
            if (!Together("docked", SaveKey()) || !Together("route-orbits", OrbitKey())) return;
            if (!Resume)
            {
                Log("Saved three systems");
                Finish("PASS");
                return;
            }
            Log("Returned to the recorded middle dock");
            if (Host) Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
            Next();
            return;
        }
        if (Host)
        {
            var destination = Resume ? Maps.Systems.Single(s => s.Dungeons?.Any(d => d.Name == "Middle Dock") == true) :
                Travel.Routes(true, true).Where(r => r.System.Dungeons == null).OrderBy(r => r.Days).First().System;
            Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
            Ok(Travel.Jump(destination));
        }
        Next();
    }

    int scannerWarnings;

    void WatchScanner()
    {
        Session.Notification += item =>
        {
            if (item.Kind == EventKind.FleetChange && item.Message.Contains("Long Range Scanner"))
                scannerWarnings++;
        };
    }

    static void PrepareScannerWarning()
    {
        var scanner = ShipSystems.Get(ShipUpgradeType.LongRangeScanner);
        if (scanner == null)
        {
            foreach (var item in ShipSystems.Installed.Where(s => !s.IsPermanentUpgrade).ToArray())
                Ok(ShipSystems.Store(item));
            Ok(ShipSystems.Grant(ShipUpgradeType.LongRangeScanner, true));
            scanner = ShipSystems.Get(ShipUpgradeType.LongRangeScanner);
        }
        scanner.BreakProbability = 14.99f;
    }

    void ScannerDamage()
    {
        var scanner = ShipSystems.Get(ShipUpgradeType.LongRangeScanner);
        var hold = Cargo.Native.Items.OfType<LongRangeScannerUpgrade>().FirstOrDefault();
        var inventory = ShipSystems.Ship.InstalledInventory;
        switch (step)
        {
            case 10:
                WatchScanner();
                if (Host)
                {
                    hold.BreakProbability = 0;
                    Ok(ShipSystems.Install(hold));
                }
                Next();
                break;
            case 11:
                if (scanner == null || !Seen("wear-check", index) && !Together("scanner-installed", SaveKey())) return;
                if (!Host && !Seen("wear-check", index))
                {
                    int uses = scanner.NumMissions;
                    float wear = scanner.BreakProbability;
                    inventory.AgeInventoryItems(1, true);
                    Check(scanner.NumMissions == uses && scanner.BreakProbability == wear,
                        "Guest rolled independent scanner wear");
                }
                if (!Together("wear-check")) return;
                if (Host)
                {
                    PrepareScannerWarning();
                    inventory.AgeInventoryItems(1, true);
                    Check(Dialogs.Visible && scanner.BreakProbability >= 15, "No scanner warning");
                    DialogUI.Instance.CloseDialog();
                }
                Next();
                break;
            case 12:
                Check(Host || !Dialogs.Visible, "Guest blocked on a scanner dialog");
                if (Dialogs.Visible || scanner == null || scanner.BreakProbability < 15 ||
                    !Host && scannerWarnings < 1 || !Together("worn-scanner", SaveKey())) return;
                if (Host)
                {
                    scanner.BreakProbability = 101;
                    inventory.AgeInventoryItems(1, true);
                    Check(Dialogs.Visible, "No scanner failure notice");
                    DialogUI.Instance.CloseDialog();
                }
                Next();
                break;
            case 13:
                Check(Host || !Dialogs.Visible, "Guest blocked on scanner failure");
                if (Dialogs.Visible || scanner != null || hold?.IsBroken != true || !Host && scannerWarnings < 2) return;
                Check(scannerWarnings == (Host ? 0 : 2), "Duplicate scanner warning");
                if (!Together("broken-scanner", SaveKey())) return;
                Log("Only the host rolled scanner wear. All players observed the warning and the broken scanner in cargo.");
                Finish("PASS");
                break;
        }
    }

    StarSystemInfo RouteOrigin()
    {
        string prior = Path.Combine(Path.GetDirectoryName(sync), "route");
        int id = int.Parse(File.ReadAllText(Path.Combine(prior, "origin-0")));
        return Maps.Systems.Single(s => s.InternalId == id);
    }

    void TestScanner()
    {
        if (Maps.View != GalaxyMapState.StarSystems || frames < 70) return;
        var scanner = ShipSystems.Get(ShipUpgradeType.LongRangeScanner);
        if (step == 6)
        {
            if (!Together("before-scan", MapKeys())) return;
            if (Host && scanner == null) Ok(ShipSystems.Grant(ShipUpgradeType.LongRangeScanner, true));
            Next();
            return;
        }
        bool installed = step == 7;
        if (installed != (scanner != null) || GalaxySaveFile.Get(Maps.CurrentSystem.GroupKey, "SCNTYPE", -1) != 1)
            return;
        var ring = Mothership.Instance.transform.Find("ShipScanOuter").GetComponent<Renderer>();
        Check(ring.enabled == installed, "Scanner ring disagrees with the loadout");
        if (!Together("scanner-nodes-" + step, MapKeys()) || !SameScans("scanner-area-" + step)) return;
        if (installed)
        {
            if (Host) Ok(ShipSystems.Store(scanner));
            Next();
            return;
        }
        Log("Compared scan coverage and ring before and after storing the scanner");
        if (Host) Ok(Travel.Jump(RouteOrigin()));
        Next();
    }
}
