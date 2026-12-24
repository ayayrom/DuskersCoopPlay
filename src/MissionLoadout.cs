using System.Collections.Generic;
using System.IO;

namespace CoopPlay
{
    // A commandeer moves mounts and cargo before the final fleet-capacity
    // question. The native game can leave them moved even on cancellation.
    internal sealed class MissionLoadout
    {
        internal bool HasTarget;
        FleetFrame ship, target;
        EquipmentState[] cargo;
        int scrap, propulsion, jump;

        internal static void Write(BinaryWriter w, bool includeTarget)
        {
            var player = GlobalSettings.GameState.ThePlayer;
            var dungeon = DungeonManager.Instance;
            FleetFrame.WriteLoadout(w, player.MyShip);
            w.Write(includeTarget);
            if (includeTarget)
            {
                FleetFrame.WriteLoadout(w, player.CurrentDockedDungeon);
                w.Write(dungeon.RationsAddedWhenCommandeering);
                w.Write(dungeon.PropulsionFuelAddedWhenCommandeering);
                w.Write(dungeon.JumpFuelAddedWhenCommandeering);
            }
            var items = player.Inventory.Items;
            int count = 0;
            foreach (var item in items) if (item is BaseShipUpgrade) count++;
            w.Size(count, 256);
            foreach (var item in items) if (item is BaseShipUpgrade ship) EquipmentState.Write(w, ship, -1);
        }

        internal static MissionLoadout Read(BinaryReader r)
        {
            var state = new MissionLoadout { ship = new FleetFrame() };
            state.ship.ReadLoadout(r);
            state.HasTarget = r.ReadBoolean();
            if (state.HasTarget)
            {
                state.target = new FleetFrame();
                state.target.ReadLoadout(r);
                state.scrap = r.Range(0, 1000000);
                state.propulsion = r.Range(0, 1000000);
                state.jump = r.Range(0, 1000000);
            }
            state.cargo = new EquipmentState[r.Size(256)];
            for (int i = 0; i < state.cargo.Length; i++) state.cargo[i] = EquipmentState.Read(r, -1, true);
            return state;
        }

        internal void Apply()
        {
            var dungeon = DungeonManager.Instance;
            var player = GlobalSettings.GameState.ThePlayer;
            var gear = new List<BaseShipUpgrade>();
            UniverseSaveFile.BeginBatch();
            try
            {
                ship.Detach(player.MyShip, gear);
                target?.Detach(player.CurrentDockedDungeon, gear);
                ship.Install(player.MyShip, gear);
                target?.Install(player.CurrentDockedDungeon, gear);
                // Keep unrelated cargo in place, including drone upgrades.
                foreach (var item in cargo)
                {
                    var existing = player.Inventory.Items.Find(x => x is BaseShipUpgrade s &&
                        s.Id == item.Id && s.UpgradeType == item.ShipType);
                    if (existing != null) item.Apply((BaseShipUpgrade)existing);
                    else player.AddToInventory(FleetFrame.RecoverItem(item, gear));
                }
                Authority.Set(dungeon, "RationsAddedWhenCommandeering", scrap);
                Authority.Set(dungeon, "PropulsionFuelAddedWhenCommandeering", propulsion);
                Authority.Set(dungeon, "JumpFuelAddedWhenCommandeering", jump);
            }
            finally { UniverseSaveFile.EndBatch(); }
        }
    }
}
