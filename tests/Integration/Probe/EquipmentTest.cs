using System;
using System.Collections.Generic;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    int trapCharges, trapIdentity, weaponAlerts, deployments;
    bool heardStun, heardMine, sensorFlash, probeFlash;
    AudioClip stunClip;
    AudioClip[] mineClips;
    string deviceRoster;

    static ColorBlinkManager DamageFlash(DropableItem item) =>
        (ColorBlinkManager)AccessTools.Field(item.GetType(), "_blinkManager").GetValue(item);

    static void AdvanceFlash(DropableItem item, float seconds)
    {
        item.GetComponent<Renderer>().material.color = DamageFlash(item).Update(seconds);
    }

    static ShipUpgradeInGameObject PlaceHardware(Drone drone, float distance = 0.72f)
    {
        var dungeon = DungeonManager.Instance;
        var module = Instantiate(ResourceManager.ShipUpgradeObjectPrefab).GetComponent<ShipUpgradeInGameObject>();
        module.ThisUpgrade = ShipUpgradeFactory.CreateUpgrade(ShipUpgradeType.RemotePower);
        module.roomLocation = drone.CurrentRoom;
        module.ShipUpgradeStatus = ShipUpgradeInGameObject.ShipUpgradeStatusEnum.Loose;
        module.MoveToPosition(drone.Position + Vector3.up * distance);
        dungeon.ShipUpgrades.Add(module);
        module.Scanned();
        var pickup = (UpgradePickupItem)Instantiate(dungeon.PickupItemTemplate, drone.Position, Quaternion.identity);
        pickup.SetUpgradeItem(DroneUpgradeFactory.CreateUpgradeInstance(DroneUpgradeType.Scanner));
        pickup.roomLocation = drone.CurrentRoom;
        drone.CurrentRoom.roomItems.Add(pickup);
        pickup.UpdateCameraView();
        return module;
    }

    void CheckTowNames(ShipUpgradeInGameObject hardware)
    {
        var orders = new List<PilotInput>();
        void Expect(string target, ShipUpgradeInGameObject match)
        {
            orders.Clear();
            string error = OrderSyntax.Parse("tow 3 " + target, Session, orders);
            if (match == null)
                Check(error != null && orders.Count == 0, "Ambiguous tow ID " + target);
            else
                Check(error == null && orders.Count == 1 && orders[0].Command == Order.TowEquipment &&
                    orders[0].Target == match.ThisUpgrade.Id, "Wrong equipment tow ID " + target + " " + error);
        }

        Expect("Remote P", hardware);
        // The full ID of one module can itself be a prefix of another.
        var items = DungeonManager.Instance.ShipUpgrades;
        var other = Instantiate(ResourceManager.ShipUpgradeObjectPrefab).GetComponent<ShipUpgradeInGameObject>();
        try
        {
            other.ThisUpgrade = ShipUpgradeFactory.CreateUpgrade(ShipUpgradeType.RemotePower, hardware.ThisUpgrade.Id * 10 + 1);
            other.roomLocation = hardware.roomLocation;
            other.ShipUpgradeStatus = ShipUpgradeInGameObject.ShipUpgradeStatusEnum.Loose;
            other.CanBeTowed = true;
            foreach (int position in new[] { 0, items.Count })
            {
                items.Insert(position, other);
                Expect("Remote P", null);
                Expect(hardware.TowId, hardware);
                Expect(other.TowId, other);
                items.Remove(other);
            }
        }
        finally
        {
            items.Remove(other);
            Destroy(other.gameObject);
        }
    }

    bool PrepareSharedItem()
    {
        var bag = Equipment.Current;
        string id = probeMod.ContentIdFor("relay");
        var item = bag.First(id);
        if (Host && item == null)
        {
            Ok(bag.Grant(id));
            item = bag.First(id);
            Ok(bag.Install(item, Member(1).InternalID, 0));
            Ok(bag.SetData(item, "local-only"));
            Ok(bag.Activate(item));
        }
        if (item == null || item.Charges != 3 || item.Cooldown <= 0) return false;
        Check(Host ? Simulation.Suspended == SimulationSystem.None :
            Simulation.Suspended == SimulationSystem.Equipment && string.IsNullOrEmpty(item.Data),
            "Guest advanced a map clock or received private item data");
        if (!Host && !Seen("item", index))
            Check(!bag.Activate(item).Succeeded && !bag.Grant(id).Succeeded, "Guest edited shared API inventory");
        return Together("item", item.Key + "/" + item.HostId);
    }

    void EquipmentTest()
    {
        Check(Session != null, "Device session ended");
        var one = World.FindDrone(1);
        var two = World.FindDrone(2);
        var trap = one.Upgrade(DroneUpgradeType.Trap) as IStorageUpgrade;
        var devices = Deployables.All;
        var sensor = Array.Find(devices, d => d.Kind == DropItemType.Sensor);
        var probe = Array.Find(devices, d => d.Kind == DropItemType.Probe);
        var bomb = Array.Find(devices, d => d.Kind == DropItemType.Trap);
        var room = World.BoardingRoom.Native;
        var hardware = DungeonManager.Instance.ShipUpgrades.Find(u => u != null && u.roomLocation == room &&
            u.ThisUpgrade?.UpgradeType == ShipUpgradeType.RemotePower);
        var pickup = room.roomItems.Find(x => x is UpgradePickupItem p && p.UpgradeItem != null) as UpgradePickupItem;
        if (frames == 400) Log("Devices " + devices.Length + " replies " + results.Count + " charges " + trap?.Quantity +
            " sensor " + sensor?.Motion + " hardware " + hardware?.TowId + " pickup " + pickup?.UpgradeItem?.Id);
        switch (step)
        {
            case 7:
                if (!Terminal.Available || Controls.Focus != InputLayer.Mission) return;
                var relay = Equipment.Current.First(probeMod.ContentIdFor("relay"));
                Check(relay != null && relay.HostId == one.Native.InternalID &&
                    relay.Charges == 3 && relay.Cooldown > 0 && (Host ? relay.Data == "local-only" : string.IsNullOrEmpty(relay.Data)),
                    "Lost shared equipment across boarding");
                ListenForResults();
                PresentationEvents.Playing.Subscribe(probeMod, sound =>
                {
                    if (!sound.IsCancelled && sound.Sound == GameAudio.SoundEnum.WeaponTriggered) weaponAlerts++;
                });
                Session.Notification += value =>
                {
                    if (value.Kind == EventKind.Effect && value.Effect == MissionEffect.Drop) deployments++;
                    if (value.Kind == EventKind.Damage && value.Amount == 13)
                    {
                        if (!Host) Check(CombatSync.Find(Sync.Enemies, value.Target) == (ICombatTarget)
                            Array.Find(Deployables.All, d => d.Kind == DropItemType.Sensor).Native, "Wrong damage target");
                        hits++;
                    }
                };
                if (Host)
                {
                    var types = new[] { DroneUpgradeType.Sensor, DroneUpgradeType.Trap, DroneUpgradeType.Probe,
                        DroneUpgradeType.Lure, DroneUpgradeType.ProximityMine, DroneUpgradeType.Stun };
                    for (int i = 0; i < types.Length; i++)
                    {
                        var carrier = i < 3 ? one.Native : two.Native;
                        if (carrier.Upgrades[i % 3] != null) carrier.RemoveDroneUpgrade(i % 3, false);
                        Install(carrier, i % 3, types[i]);
                    }
                    PlaceHardware(one.Native);
                }
                Next();
                break;
            case 8:
                if (!Seen("hardware", index))
                {
                    if (hardware == null || !hardware.WasScanned || !hardware.CanBeTowed || pickup == null ||
                        trap == null || two.Upgrade(DroneUpgradeType.Stun) == null) return;
                    trapCharges = trap.Quantity;
                    int nextDrone = UniverseSaveFile.Get("LAST_DU_ID", 1), nextShip = UniverseSaveFile.Get("LAST_SU_ID", 1);
                    Check(nextDrone > pickup.UpgradeItem.Id && nextShip > hardware.ThisUpgrade.Id, "Live upgrade ID could be reused");
                    Mark("hardware", hardware.TowId + "/" + pickup.UpgradeItem.Id + "/" + trapCharges +
                        "/" + nextDrone + "/" + nextShip);
                }
                if (!Together("hardware", ReadMarker("hardware", index))) return;
                if (index == 1)
                {
                    Issue("sensor 1");
                    Issue("trap 1");
                    Issue("probe 1");
                    Issue("lure 2 drop");
                    Issue("mine 2 drop");
                    Issue("stun 2 drop");
                }
                Next();
                break;
            case 9:
                if (devices.Length != 6 || results.Count != 6 || probe?.Health <= 0 || sensor?.Health <= 0 ||
                    sensor == null || bomb == null || probe == null) return;
                var roster = new List<string>();
                foreach (var item in devices)
                {
                    int id = Sync.Drops.Id(item.Native);
                    if (id < 1) return;
                    var gear = item.Native.DroppingUpgrade as BaseDroneUpgrade;
                    Check(gear != null && item.Room != null, "Missing source or room " + item.Kind);
                    roster.Add(id + "/" + item.Kind + "/" + gear.Id);
                }
                roster.Sort();
                deviceRoster = string.Join("|", roster.ToArray());
                trapIdentity = Sync.Drops.Id(bomb.Native);
                Check(trap.Quantity == trapCharges - 1 && sensor.Motion != MotionReading.Inactive, "Device charge");
                if (!Together("placed", deviceRoster) || !Together("statistics", StatisticsKey())) return;
                if (Host)
                {
                    Ok(MissionControl.Pause());
                    Ok(probe.SetConnection(false));
                    ((ICombatTarget)sensor.Native).TakeDamage(13, DamageType.Physical, two.Native);
                    ((ICombatTarget)probe.Native).TakeDamage(10, DamageType.Physical, two.Native);
                    AdvanceFlash(sensor.Native, 0.07f);
                    AdvanceFlash(probe.Native, 0.13f);
                    pickup.collected = true;
                    hardware.MoveToPosition(one.Position + Vector3.right * 0.95f);
                }
                Next();
                break;
            case 10:
                sensorFlash |= DamageFlash(sensor.Native).IsActive;
                probeFlash |= DamageFlash(probe.Native).IsActive;
                if (hits != 1 || sensor.Health != 87 || probe.Health != 90 || probe.Connected || !Host && pickup != null ||
                    Vector3.Distance(hardware.transform.position, one.Position + Vector3.right * 0.95f) > 0.05f) return;
                if (!Seen("changed", index))
                {
                    if (!MissionControl.IsPaused) return;
                    Mark("changed", sensor.Native.GetComponent<Renderer>().material.color.ToString("F3") + "/" +
                        probe.Native.GetComponent<Renderer>().material.color.ToString("F3"));
                }
                if (!Together("changed", ReadMarker("changed", index))) return;
                Check(probeFlash && sensorFlash, "Missing device damage flash " + probeFlash + "/" + sensorFlash);
                Check((bool)HarmonyLib.AccessTools.Field(typeof(SensorItem), "hasBeenAttacked").GetValue(sensor.Native),
                    "Sensor lost its first attack warning");
                Check(deployments == 6, "Incorrect deployment cue count " + deployments);
                if (Host && MissionControl.IsPaused)
                {
                    // Leave the collected object in the room until every guest has
                    // confirmed its removal, then clean up the test object too.
                    Check(pickup != null && pickup.collected && room.roomItems.Remove(pickup),
                        "Host lost the collected upgrade before cleanup");
                    Destroy(pickup.gameObject);
                    Ok(MissionControl.Resume());
                }
                if (MissionControl.IsPaused || index == 1 && !Terminal.Available) return;
                if (index == 1) Issue("trap 1 pickup");
                Next();
                break;
            case 11:
                Check(pickup == null, "Collected upgrade still present after cleanup");
                if (!AllObserved("retrieved", devices.Length == 5 && bomb == null && trap.Quantity == trapCharges &&
                    results.Count == 7)) return;
                if (index == 1) Issue("trap 1");
                Next();
                break;
            case 12:
                if (!Seen("replaced", index))
                {
                    if (bomb == null || devices.Length != 6 || results.Count != 8) return;
                    int fresh = Sync.Drops.Id(bomb.Native);
                    if (fresh == 0) return;
                    Check(fresh > trapIdentity && trap.Quantity == trapCharges - 1 && denied == 0, "Trap alias or charge");
                    Mark("replaced", deviceRoster + "/" + fresh);
                    Log("Shared six drops " + deviceRoster + ", retrieval, replacement " + fresh + " and loose equipment");
                }
                if (!Together("replaced", ReadMarker("replaced", index))) return;
                if (index == 1)
                {
                    Issue("sensor 1 pickup");
                    Issue("trap 1 pickup");
                    Issue("pickup 2 lure");
                    Issue("mine 2 pickup");
                    Issue("stun 2 pickup");
                }
                Next();
                break;
            case 13:
                if (results.Count != 12 || devices.Length != 2 || sensor == null || probe == null) return;
                // SensorUpgrade.Pickup returns zero unconditionally in 1.205.
                Check(denied == (index == 1 ? 1 : 0), "Sensor denial must stay private");
                if (!Together("recoverables")) return;
                if (Host)
                {
                    // Park the roaming probe while slower clients confirm range.
                    HarmonyLib.AccessTools.Field(typeof(ProbeItem), "_roomChangePauseTimer").SetValue(probe.Native, 10f);
                    one.Native.MoveToPosition(probe.Native.transform.position);
                    one.Native.CurrentRoom = probe.Room.Native;
                }
                Next();
                break;
            case 14:
                if (Vector3.Distance(one.Position, probe.Native.transform.position) > 0.4f || !Together("near-probe")) return;
                if (index == 1) Issue("probe 1 pickup");
                Next();
                break;
            case 15:
                if (devices.Length != 1 || sensor == null || probe != null || results.Count != 13) return;
                if (!Together("devices-returned", string.Join("|", results.ToArray()))) return;
                Log("Recovered trap, lure, mine, stun and probe. Sensor remained deployed.");
                if (Host)
                {
                    // Keep the listener and its equipment outside the trap blast.
                    ClearGeneratedEnemies();
                    var target = Array.Find(World.Rooms, r => !r.IsBoardingVessel);
                    one.Native.MoveToPosition(target.Center);
                    one.Native.CurrentRoom = target.Native;
                    Issue("trap 1 drop");
                }
                Next();
                break;
            case 16:
                if (!AllObserved("last-trap", results.Count == 14 && bomb != null)) return;
                if (index == 1) Issue("trap boom");
                Next();
                break;
            case 17:
                if (!AllObserved("detonated", results.Count == 15 && bomb == null && weaponAlerts > 0)) return;
                Check(weaponAlerts == 1, "Duplicate detonation alert");
                if (Host)
                {
                    var target = Array.Find(World.Rooms, r => !r.IsBoardingVessel && r.Native != one.Native.CurrentRoom);
                    two.Native.Drop(DropItemType.ProximityMine, (IDropperUpgrade)two.Upgrade(DroneUpgradeType.ProximityMine),
                        target.Center, target.Native);
                    two.Native.Drop(DropItemType.StunBomb, (IDropperUpgrade)two.Upgrade(DroneUpgradeType.Stun),
                        target.Center, target.Native);
                }
                Next();
                break;
            case 18:
                if (!Host && Views.Mode != CameraMode.Drone) Focus(2);
                var stun = Array.Find(devices, d => d.Native is StunItem)?.Native as StunItem;
                var mine = Array.Find(devices, d => d.Native is ProximityMineItem)?.Native as ProximityMineItem;
                if (stun == null || mine == null || !Host && Views.Mode != CameraMode.Drone) return;
                stunClip = stun.stunSound.clip;
                mineClips = mine.explosionSoundArray;
                if (!Together("deployed-charges")) return;
                var mineLight = AccessTools.Field(typeof(ProximityMineItem), "timer");
                var stunLight = AccessTools.Field(typeof(StunItem), "timer");
                if (Host && !MissionControl.IsPaused)
                {
                    Ok(MissionControl.Pause());
                    mineLight.SetValue(mine, 0.2f);
                    stunLight.SetValue(stun, 0.8f);
                    mine.GetComponent<Renderer>().material = mine.detonatedMtl;
                    stun.GetComponent<Renderer>().material = stun.normalMtl;
                }
                if (!MissionControl.IsPaused || !Together("frozen-lights")) return;
                if (!Host)
                    Check(hardware != null && hardware.Show && hardware.GetComponent<Renderer>().enabled,
                        "Host schematic hid loose hardware in the guest's drone view");
                Check((float)mineLight.GetValue(mine) == 0.2f && (float)stunLight.GetValue(stun) == 0.8f &&
                    mine.GetComponent<Renderer>().material.color == mine.detonatedMtl.color &&
                    stun.GetComponent<Renderer>().material.color == stun.normalMtl.color, "Device lights out of phase");
                Next();
                break;
            case 19:
                if (!Together("explosives")) return;
                if (Host && !Seen("fired"))
                {
                    Ok(MissionControl.Resume());
                    Mark("fired");
                    ((StunItem)Array.Find(devices, d => d.Native is StunItem).Native).Detonate();
                    ((ProximityMineItem)Array.Find(devices, d => d.Native is ProximityMineItem).Native).Detonate();
                }
                // One-shots must outlive their source even when the host is
                // using the schematic and the listener is in drone view.
                if (!Host && !(heardStun && heardMine))
                {
                    foreach (var source in FindObjectsOfType<AudioSource>())
                    {
                        if (!source.isPlaying || source.clip == null) continue;
                        heardStun |= source.clip == stunClip;
                        heardMine |= Array.IndexOf(mineClips, source.clip) >= 0;
                    }
                }
                if (!AllObserved("exploded", weaponAlerts >= 3 && (Host || heardStun && heardMine))) return;
                Check(weaponAlerts == 3, "Duplicate mine or stun alert");
                Log("Matched mine and stun detonations after deployment");
                Finish("PASS");
                break;
        }
    }
}
