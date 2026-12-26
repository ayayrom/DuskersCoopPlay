using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // Fleet.History stores the trip, while MissionControl.Last also exposes
    // the last debrief's cargo, abandoned equipment and changes to other mods.
    internal sealed class FlightReport
    {
        string scene, reason;
        int propulsion, jump, cargo;
        int[] stranded, deltas;
        string[] abandoned, changes;

        internal static void Write(BinaryWriter w, MissionSummary summary)
        {
            w.Text(summary.Scene);
            w.Display(summary.Reason);
            w.Write(summary.PropulsionCollected);
            w.Write(summary.JumpCollected);
            w.Write(summary.CargoChange);
            for (int i = 0; i <= (int)Supply.Rations; i++) w.Write(summary.Change((Supply)i));
            w.Size(summary.StrandedDroneIds.Length, 256);
            foreach (int id in summary.StrandedDroneIds) w.Write(id);
            w.Size(summary.AbandonedEquipment.Length, 2048);
            foreach (string item in summary.AbandonedEquipment) w.Display(item);
            w.Size(summary.Changes.Length, 16384);
            foreach (string change in summary.Changes) w.Display(change);
        }

        internal static FlightReport Read(BinaryReader r) => new FlightReport {
            scene = r.GameName(), reason = r.Display(), propulsion = r.ReadInt32(), jump = r.ReadInt32(),
            cargo = r.ReadInt32(), deltas = Array.ConvertAll(new int[(int)Supply.Rations + 1], _ => r.ReadInt32()),
            stranded = Array.ConvertAll(new int[r.Size(256)], _ => r.ReadInt32()),
            abandoned = Array.ConvertAll(new string[r.Size(2048)], _ => r.Display()),
            changes = Array.ConvertAll(new string[r.Size(16384)], _ => r.Display())
        };

        bool Matches(MissionSummary summary, FlightHistory.Flight row, string attempt)
        {
            if (summary == null || summary.CampaignId != Campaign.Id || summary.MissionId != attempt ||
                summary.ShipId != row.Ship || summary.ShipName != row.Name || summary.Outcome != row.Outcome ||
                summary.Seconds != row.Seconds || summary.ScrapCollected != row.Scrap ||
                summary.Scene != scene || summary.Reason != reason || summary.PropulsionCollected != propulsion ||
                summary.JumpCollected != jump || summary.CargoChange != cargo) return false;
            for (int i = 0; i < deltas.Length; i++) if (summary.Change((Supply)i) != deltas[i]) return false;
            return stranded.SequenceEqual(summary.StrandedDroneIds) &&
                abandoned.SequenceEqual(summary.AbandonedEquipment) && changes.SequenceEqual(summary.Changes);
        }

        internal static void SetLast(MissionSummary summary) =>
            AccessTools.PropertySetter(typeof(MissionControl), "Last").Invoke(null, new object[] { summary });

        internal void Apply(FlightHistory.Flight row, string attempt)
        {
            if (Matches(MissionControl.Last, row, attempt)) return;

            // Recreate a detached summary using the API's record constructor,
            // leaving any live mission and previously published objects alone.
            var type = AccessTools.Field(typeof(MissionControl), "record").FieldType;
            var record = AccessTools.Constructor(type).Invoke(null);
            void Set(string name, object value) => AccessTools.Field(type, name).SetValue(record, value);
            Set("Id", attempt);
            Set("Scene", scene);
            Set("ShipId", row.Ship);
            Set("ShipName", row.Name);
            Set("Seconds", row.Seconds);
            Set("Scrap", row.Scrap);
            Set("Propulsion", propulsion);
            Set("Jump", jump);
            Set("CargoDelta", cargo);
            Set("Deltas", deltas);
            Set("Stranded", new List<int>(stranded));
            Set("Abandoned", new List<string>(abandoned));
            Set("Changes", new List<string>(changes));
            var constructor = AccessTools.Constructor(typeof(MissionSummary), new[] { type, typeof(MissionOutcome), typeof(string) });
            SetLast((MissionSummary)constructor.Invoke(new[] { record, row.Outcome.Value, reason }));
        }
    }
}
