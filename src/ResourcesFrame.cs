using System.IO;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    internal struct ResourcesFrame
    {
        public int Scrap, Propulsion, Reserve, Jump, Rations, Days, UniverseDays;

        public static void Write(BinaryWriter w, LocalPlayer player)
        {
            var inventory = player.Inventory;
            w.Write(inventory.Scrap);
            w.Write(inventory.PropulsionFuelCharge);
            w.Write(inventory.PropulsionFuelReserve);
            w.Write(inventory.JumpFuel);
            w.Write(UniverseSaveFile.Get("DUSKERSAPI_RATIONS", 0));
            w.Write(player.DaysAlive);
            w.Write(GlobalSettings.UniverseDaysSurvived);
        }

        public static ResourcesFrame Read(BinaryReader r)
        {
            var result = new ResourcesFrame
            {
                Scrap = r.ReadInt32(), Propulsion = r.ReadInt32(), Reserve = r.ReadInt32(),
                Jump = r.ReadInt32(), Rations = r.ReadInt32(), Days = r.ReadInt32(), UniverseDays = r.ReadInt32()
            };
            if (result.Scrap < 0 || result.Propulsion < 0 || result.Reserve < 0 || result.Jump < 0 ||
                result.Rations < 0 || result.Days < 0 || result.UniverseDays < 0 ||
                (long)result.Propulsion + result.Reserve > int.MaxValue)
                throw new InvalidDataException("Invalid campaign resources.");
            return result;
        }

        public void Apply(LocalPlayer player)
        {
            var inventory = player.Inventory;
            if (inventory.Scrap == Scrap && inventory.PropulsionFuelCharge == Propulsion &&
                inventory.PropulsionFuelReserve == Reserve && inventory.JumpFuel == Jump &&
                UniverseSaveFile.Get("DUSKERSAPI_RATIONS", 0) == Rations && player.DaysAlive == Days &&
                GlobalSettings.UniverseDaysSurvived == UniverseDays) return;
            UniverseSaveFile.BeginBatch();
            try
            {
                if (inventory.Scrap != Scrap) inventory.Scrap = Scrap;
                if (inventory.PropulsionFuelCharge != Propulsion) inventory.AddSpecificPropulsionChargeFuel(Propulsion);
                if (inventory.PropulsionFuelReserve != Reserve) inventory.PropulsionFuelReserve = Reserve;
                if (inventory.JumpFuel != Jump) inventory.JumpFuel = Jump;
                UniverseSaveFile.Save("DUSKERSAPI_RATIONS", Rations);
                if (player.DaysAlive != Days)
                    AccessTools.PropertySetter(typeof(LocalPlayer), "DaysAlive").Invoke(player, new object[] { Days });
                GlobalSettings.UniverseDaysSurvived = UniverseDays;
                UniverseSaveFile.Save("GSTATE", "UNIVERSE_DAYS", UniverseDays);
            }
            finally { UniverseSaveFile.EndBatch(); }
        }
    }
}
