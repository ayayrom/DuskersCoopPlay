using System;
using System.Linq;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    int shipTarget, systemTarget, galaxyTarget;
    int initialFuel, day;
    string Balances() => Campaign.DaysAlive + "/" + Cargo.Get(Supply.Scrap) + "/" +
        Cargo.Get(Supply.Propulsion) + "/" + Cargo.Get(Supply.Reserve) + "/" + Cargo.Get(Supply.Jump);

    static void SelectGalaxy(UniverseNode galaxy) =>
        AccessTools.PropertySetter(typeof(UniverseMapManager), "selectedViewNode").Invoke(Maps.Universe, new object[] { galaxy });

    void Navigation()
    {
        Check(Session != null, "Session ended");
        var player = GlobalSettings.GameState?.ThePlayer;
        if (Travel.IsMoving || !Session.AllReady || player?.CurrentDockedDungeon == null) return;
        switch (step)
        {
            case 4:
                if (Host)
                {
                    GameSaveFile.Save("HNT_DISABLE", true);
                    GameSaveFile.Save("MSG_DJ", true);
                    Ok(Cargo.Set(Supply.Reserve, 31));
                    Ok(Cargo.Set(Supply.Jump, 50));
                    Ok(Cargo.Set(Supply.Scrap, 11));
                }
                Next();
                break;
            case 5:
                if (Cargo.Get(Supply.Scrap) != 11 || Cargo.Get(Supply.Jump) != 50) return;
                initialFuel = Cargo.Native.TotalPropulsionFuel;
                day = Campaign.DaysAlive;
                var next = Travel.Routes(false, true).OrderBy(x => x.Days).First().Destination;
                shipTarget = next.InternalId;
                if (!Host && !Seen("denied", index))
                {
                    var dock = Maps.SelectedShip;
                    Check(!Boarding.Open().Succeeded && !Boarding.Preparing, "Guest opened boarding");
                    Ok(Maps.Select(next));
                    Check(Maps.SelectedShip == next, "Guest could not browse");
                    Travel.Visit(next);
                    Check(!Travel.IsMoving && player.CurrentDockedDungeon == dock && Campaign.DaysAlive == day,
                        "Guest started ship travel");
                    Ok(Maps.SwitchTo(GalaxyMapState.Universe));
                    Session.FollowHost = true;
                }
                if (!Together("denied", shipTarget + "/" + Balances())) return;
                if (Host) Ok(Maps.Select(next));
                Next();
                break;
            case 6:
                if (Maps.SelectedShip?.InternalId != shipTarget || !Together("ship")) return;
                if (Host) Ok(Travel.Visit(Maps.SelectedShip));
                Next();
                break;
            case 7:
                if (player.CurrentDockedDungeon.InternalId != shipTarget || Campaign.DaysAlive == day) return;
                Check(Cargo.Native.TotalPropulsionFuel == initialFuel - (Campaign.DaysAlive - day), "Travel cost");
                if (!Together("cost", Balances())) return;
                Log("Matched ship travel, days/scrap/fuel " + Balances());
                if (Host) Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
                Next();
                break;
            case 8:
                if (Maps.View != GalaxyMapState.StarSystems) return;
                var system = Travel.Routes(true, true).OrderByDescending(x => x.System.HasStargate)
                    .ThenBy(x => x.Days).First().System;
                systemTarget = system.InternalId;
                if (!Host && !Seen("systems", index))
                {
                    var here = Maps.CurrentSystem;
                    Check(!Maps.Select(system).Succeeded, "Guest selected system");
                    Travel.Jump(system);
                    Check(!Travel.IsMoving && Maps.CurrentSystem == here, "Guest initiated jump");
                }
                if (!Together("systems", systemTarget.ToString())) return;
                if (Host) Ok(Maps.Select(system));
                Next();
                break;
            case 9:
                if (Maps.SelectedSystem?.InternalId != systemTarget || !Together("selected")) return;
                CheckCrew(true);
                if (Host) Ok(Maps.SwitchTo(GalaxyMapState.Universe));
                Next();
                break;
            case 10:
                if (Maps.View != GalaxyMapState.Universe) return;
                var galaxy = Maps.Galaxies.First(g => g != Maps.Galaxy);
                galaxyTarget = galaxy.InternalID;
                if (!Host && !Seen("universe", index))
                {
                    var initial = Maps.Universe.selectedViewNode;
                    SelectGalaxy(galaxy);
                    Check(initial == Maps.Universe.selectedViewNode, "Guest selected galaxy");
                }
                if (!Together("universe", galaxyTarget.ToString())) return;
                if (Host) SelectGalaxy(galaxy);
                Next();
                break;
            case 11:
                if (Maps.Universe.selectedViewNode?.InternalID != galaxyTarget || !Together("galaxy")) return;
                CheckCrew(true);
                Log("Replicated host universe, system and ship selections");
                if (Host) Ok(Maps.SwitchTo(GalaxyMapState.StarSystems));
                Next();
                break;
            case 12:
                if (Maps.View != GalaxyMapState.StarSystems || !Together("jumping")) return;
                day = Campaign.DaysAlive;
                if (Host) Ok(Travel.Jump(Maps.Systems.First(s => s.InternalId == systemTarget)));
                Next();
                break;
            case 13:
                if (Host && Maps.CurrentSystem.InternalId == systemTarget && Maps.View == GalaxyMapState.StarSystems)
                {
                    Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
                    var gate = Array.Find(Maps.Locations, x => x.DungeonType == DungeonTypeEnum.Stargate);
                    if (gate != null) gate.Name = "Shared gate";
                    return;
                }
                if (Maps.CurrentSystem.InternalId != systemTarget || Campaign.DaysAlive == day ||
                    Maps.Locations.Length == 0 || Maps.View != GalaxyMapState.Dungeons) return;
                Check(Cargo.Get(Supply.Jump) < 50, "No jump fuel spent");
                string ids = string.Join(",", Maps.Locations.Select(d => d.InternalId + "/" + d.Name).ToArray());
                if (!Together("arrival", Balances() + " " + ids + " " + player.CurrentDockedDungeon.InternalId)) return;
                Log("Matched star system jump " + Balances() + " " + ids);
                Next();
                break;
            case 14:
                if (Host) CrewNavigation.Toggle(CrewView.Modifications);
                Next();
                break;
            case 15:
                if (CrewNavigation.Current != CrewView.Modifications || !Together("following")) return;
                CheckCrew(false);
                if (!Host)
                {
                    Check(Session.FollowHost, "Guest did not follow host into modifications");
                    AccessTools.Method(typeof(ModificationUI), "Close").Invoke(ModificationUI.Instance, null);
                }
                Next();
                break;
            case 16:
                if (!Host)
                {
                    Check(!Session.FollowHost && CrewNavigation.Current == CrewView.System,
                        "Follow Host reopened a dismissed panel");
                    CheckCrew(true);
                }
                if (Together("finish")) Finish("PASS");
                break;
        }
    }
}
