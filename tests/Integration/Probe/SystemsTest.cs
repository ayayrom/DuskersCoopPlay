using System;
using System.IO;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;

public sealed partial class Probe
{
    static void CheckEquipment(BaseUpgrade item)
    {
        using (var bytes = new MemoryStream())
        {
            Log("Checking " + item.GetType().Name);
            EquipmentState.Write(new BinaryWriter(bytes), item, 0);
            long length = bytes.Position;
            bytes.Position = 0;
            var copy = EquipmentState.Read(new BinaryReader(bytes), 0).Create();
            Check(item.GetType() == copy.GetType() && bytes.Position == length, "Equipment type changed");
            if (item is BaseShipUpgrade ship)
                Check(((BaseShipUpgrade)copy).MissionCountBeforeCanBreak == ship.MissionCountBeforeCanBreak,
                    "Ship wear threshold changed on copy");
            var original = bytes.ToArray();
            bytes.SetLength(0);
            EquipmentState.Write(new BinaryWriter(bytes), copy, 0);
            Check(Protocol.Matches(original, bytes.ToArray()), "Equipment changed " + item.GetType().Name);
        }
    }

    static void CheckFactories()
    {
        for (var type = DroneUpgradeType.SpeedBoost; type < DroneUpgradeType.NumberOfUpgrades; type++)
        {
            var item = DroneUpgradeFactory.CreateUpgradeInstance(type, 700 + (int)type);
            if (item == null || item.Definition == null) Log("Missing native definition " + type);
            else CheckEquipment(item);
        }
        for (var type = ShipUpgradeType.ShipSurveyor; type < ShipUpgradeType.NumberOfShipUpgradeTypes; type++)
        {
            var item = ShipUpgradeFactory.CreateUpgrade(type, 800 + (int)type);
            Check(item != null, "Missing ship definition " + type);
            CheckEquipment(item);
        }
        Log("Native drone and ship upgrade factory round trips passed");
    }

    int ammo;
    void SystemsTest()
    {
        var gun = ShipSystems.Get(ShipUpgradeType.PermCannon) as IStorageUpgrade;
        Check(gun != null, "Cannon missing");
        switch (step)
        {
            case 7:
                if (!Terminal.Available) return;
                CheckFactories();
                ListenForResults();
                isolated = Array.Find(World.Rooms, r => !r.IsBoardingVessel && r.Occupants.Length == 0 &&
                    Array.TrueForAll(r.Doors, d => d.State == DoorState.Closed));
                Check(isolated != null, "No safe test target");
                if (Host) Ok(isolated.Discover());
                Next();
                break;
            case 8:
                if (!isolated.IsOnSchematic || !Together("weapon", isolated.Label + "/" + gun.Quantity + "/" +
                    ((BaseShipUpgrade)gun).MissionCountBeforeCanBreak)) return;
                ammo = gun.Quantity;
                Check(ammo > 0, "No ammunition");
                if (index == 1)
                {
                    Issue("cannon home confirm");
                    Issue("flag " + isolated.Label);
                }
                Next();
                break;
            case 9:
                if (!isolated.Native.isFlagged || results.Count != 1) return;
                Check(denied == (index == 1 ? 1 : 0) && gun.Quantity == ammo, "Unsafe shot or public denial");
                if (!Together("flagged")) return;
                if (index == 1)
                {
                    var response = Terminal.Execute("cannon " + isolated.Label);
                    Check(response.Reason == "Awaiting confirmation." && Dialogs.Visible, "Missing prompt " + response.Reason);
                    AccessTools.Method(typeof(DialogUI), "CloseDialogWithResult")
                        .Invoke(DialogUI.Instance, new object[] { ModalWindowResult.Yes });
                }
                Next();
                break;
            case 10:
                if (results.Count < 2 || gun.Quantity != ammo - 1 || !isolated.IsPunctured) return;
                if (!Together("shot", string.Join("|", results.ToArray()))) return;
                Log("One private rejection, confirmed cannon, shared flag, breach and charge matched");
                Finish("PASS");
                break;
        }
    }
}
