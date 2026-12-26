using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // An operator can miss entire trips, or load the same ship twice during
    // recovery. The API journals each local scene change, including interrupted
    // attempts. Reconcile the campaign journal before another boarding or save.
    internal sealed class FlightHistory
    {
        internal struct Flight
        {
            internal int Day, Days, Ship, SystemId, Scrap;
            internal string Name, SystemName;
            internal int[] Drones;
            internal MissionOutcome? Outcome;
            internal float Seconds;

            internal bool SameTrip(FlightRecord other) =>
                other.Day == Day && other.ShipId == Ship && other.SystemId == SystemId &&
                other.Kind == (Outcome.HasValue ? FlightKind.Mission : FlightKind.Travel);

            internal bool Matches(FlightRecord other) =>
                SameTrip(other) && other.DaysTraveled == Days && (other.ShipName ?? "") == Name &&
                (other.SystemName ?? "") == SystemName && other.Outcome == Outcome &&
                other.MissionSeconds == Seconds && other.ScrapCollected == Scrap && Drones.SequenceEqual(other.DroneIds);

            // Use the API's schema and local campaign scope. Never import a
            // storage key, save path, profile ID or drone note from a peer.
            internal string Encode(string attempt)
            {
                var state = new ContentState(DuskersAPI.Plugin.PluginId + ":flight");
                state.Set("day", Day);
                state.Set("kind", (int)(Outcome.HasValue ? FlightKind.Mission : FlightKind.Travel));
                state.Set("days", Days);
                state.Set("ship", Ship);
                state["name"] = Name;
                state.Set("system", SystemId);
                state["systemName"] = SystemName;
                state["drones"] = string.Join(",", Array.ConvertAll(Drones, id => id.ToString(CultureInfo.InvariantCulture)));
                if (Outcome.HasValue)
                {
                    state["mission"] = attempt;
                    state.Set("seconds", Seconds);
                    state.Set("outcome", (int)Outcome.Value);
                    state.Set("scrap", Scrap);
                }
                return state.Serialize();
            }
        }

        Flight[] flights;
        int last;
        FlightReport report;
        TransferReport transfer;

        internal static void Write(BinaryWriter w)
        {
            w.Write(Campaign.Id != null);
            if (Campaign.Id == null) return;
            var records = Fleet.History();
            var summary = MissionControl.Last;
            int latest = -1;
            w.Size(records.Length, 32768);
            for (int i = 0; i < records.Length; i++)
            {
                var row = records[i];
                w.Write(row.Day);
                w.Write(row.DaysTraveled);
                w.Write(row.ShipId);
                w.Text(row.ShipName);
                w.Write(row.SystemId);
                w.Text(row.SystemName);
                var ids = row.DroneIds;
                w.Size(ids.Length, 256);
                foreach (int id in ids) w.Write(id);
                w.Write(row.Outcome.HasValue);
                if (!row.Outcome.HasValue) continue;
                w.Write((int)row.Outcome.Value);
                w.Write(row.MissionSeconds);
                w.Write(row.ScrapCollected);
                if (summary?.CampaignId == Campaign.Id && row.MissionId == summary.MissionId) latest = i;
            }
            w.Write(latest);
            if (latest >= 0) FlightReport.Write(w, summary);
            TransferReport.Write(w);
        }

        internal static FlightHistory Read(BinaryReader r)
        {
            if (!r.ReadBoolean()) return null;
            var rows = new Flight[r.Size(32768)];
            for (int i = 0; i < rows.Length; i++)
            {
                var row = new Flight
                {
                    Day = r.Range(0), Days = r.Range(0), Ship = r.ReadInt32(), Name = r.GameName(),
                    SystemId = r.ReadInt32(), SystemName = r.GameName(), Drones = new int[r.Size(256)]
                };
                if (row.Drones.Length == 0) throw new InvalidDataException("Flight without participants.");
                for (int j = 0; j < row.Drones.Length; j++) row.Drones[j] = r.ReadInt32();
                if (r.ReadBoolean())
                {
                    row.Outcome = r.Kind<MissionOutcome>();
                    row.Seconds = r.Real(0, 10000000);
                    row.Scrap = r.ReadInt32();
                }
                rows[i] = row;
            }
            int index = r.Range(-1, rows.Length - 1);
            if (index >= 0 && !rows[index].Outcome.HasValue) throw new InvalidDataException("Report for a travel entry.");
            return new FlightHistory { flights = rows, last = index, report = index < 0 ? null : FlightReport.Read(r),
                transfer = TransferReport.Read(r) };
        }

        internal void Apply()
        {
            if (!OnlineRun.Active || Campaign.Id == null) return;
            var local = Fleet.History();
            bool changed = local.Length != flights.Length;
            for (int i = 0; !changed && i < flights.Length; i++) changed = !flights[i].Matches(local[i]);
            string latest = null;
            if (changed)
            {
                var data = new StringBuilder();
                for (int i = 0; i < flights.Length; i++)
                {
                    var row = flights[i];
                    string id = null;
                    if (row.Outcome.HasValue)
                        id = i < local.Length && row.SameTrip(local[i]) ? local[i].MissionId : Guid.NewGuid().ToString("N");
                    if (i == last) latest = id;
                    data.Append(row.Encode(id)).Append('\n');
                }
                ModStorage.Open(DuskersAPI.Plugin.PluginId, SaveScope.Campaign).Write("fleet.flights", data.ToString());
                // Invalidate the API's cached log without firing travel,
                // challenge or mission-completion callbacks a second time.
                AccessTools.Method(typeof(Fleet), "Clear").Invoke(null, null);
            }
            else if (last >= 0) latest = local[last].MissionId;
            if (last >= 0) report.Apply(flights[last], latest);
            else if (MissionControl.Last?.CampaignId == Campaign.Id) FlightReport.SetLast(null);
            TransferReport.Apply(transfer);
        }
    }
}
