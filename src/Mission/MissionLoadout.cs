using System.Collections.Generic;
using System.IO;

namespace CoopPlay
{
    // Capture both hulls after the approved exchange. The API needs the
    // original manifest too if a new host finishes the handover.
    internal sealed class MissionLoadout
    {
        internal bool HasTarget;
        TransferReport.Manifest approved;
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
                TransferReport.Manifest.WriteApproval(w);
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
                if (r.ReadBoolean()) state.approved = TransferReport.Manifest.Read(r);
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
            if (NativePiloting.Game.Hosting) approved?.ResumeApproval();
            var gear = new List<BaseShipUpgrade>();
            UniverseSaveFile.BeginBatch();
            try
            {
                ship.Detach(player.MyShip, gear);
                target?.Detach(player.CurrentDockedDungeon, gear);
                // CommandeerCurrentDerelict clears the old ship's SLOT_ records
                // before attaching the upgrades to the replacement. The slot
                // objects survive, but their save-backed numbers all return 0.
                if (HasTarget && player.MyShip.slotList != null)
                    foreach (var slot in player.MyShip.slotList) UniverseSaveFile.ClearGroup(slot.GroupKey);
                ship.Install(player.MyShip, gear);
                // During a handoff the replacement is still the docked
                // derelict. Native commandeering has already saved its
                // installed equipment under SHIP for the next resume.
                target?.Install(player.CurrentDockedDungeon, gear, commandeered: true);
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
