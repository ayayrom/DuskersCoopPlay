using System;
using System.IO;
using System.Linq;
using DuskersAPI;
using HarmonyLib;

namespace CoopPlay
{
    // Only the host opens and approves a takeover. A guest, including one
    // who missed the entire exit, still needs the same detached API report.
    // The fleet and mod inventory have already been transferred separately.
    internal sealed class TransferReport
    {
        static readonly System.Reflection.FieldInfo pending = AccessTools.Field(typeof(Takeover), "pending");

        internal static void Cancel() => pending.SetValue(null, null);

        internal sealed class Manifest
        {
            int id;
            string name;
            int[] stock, drones;
            string[] cargo, installed;

            // The native game identifies cargo with a fixed prefix and
            // numeric ID. Reconstruct these locally, as for stored mounts.
            static void WriteItems(BinaryWriter w, string[] keys)
            {
                w.Size(keys.Length, 256);
                foreach (var key in keys)
                {
                    bool ship = key.StartsWith("INVITMS_", StringComparison.Ordinal);
                    if (!ship && !key.StartsWith("INVITMD_", StringComparison.Ordinal) ||
                        !int.TryParse(key.Substring(8), out int item) || item < 0)
                        throw new InvalidDataException("Unknown manifest item.");
                    w.Write(ship);
                    w.Write(item);
                }
            }

            static string[] ReadItems(BinaryReader r) => Array.ConvertAll(new int[r.Size(256)],
                _ => (r.ReadBoolean() ? "INVITMS_" : "INVITMD_") + r.Range(0));

            internal static void Write(BinaryWriter w, ShipManifest manifest)
            {
                w.Write(manifest.ShipId);
                w.Text(manifest.Name);
                for (int i = 0; i <= (int)Supply.Rations; i++) w.Write(manifest.Stock((Supply)i));
                var members = manifest.DroneIds;
                w.Size(members.Length, 256);
                foreach (int drone in members) w.Write(drone);
                WriteItems(w, manifest.CargoKeys);
                WriteItems(w, manifest.InstalledKeys);
            }

            internal static Manifest Read(BinaryReader r) => new Manifest {
                id = r.Range(1), name = r.GameName(),
                stock = Array.ConvertAll(new int[(int)Supply.Rations + 1], _ => r.Range(0)),
                drones = Array.ConvertAll(new int[r.Size(256)], _ => r.Range(0)),
                cargo = ReadItems(r), installed = ReadItems(r)
            };

            // Approval precedes BeginExit. The API finishes this request on
            // the next map, after the native ship has actually changed hands.
            internal static void WriteApproval(BinaryWriter w)
            {
                var request = (TakeoverRequest)pending.GetValue(null);
                w.Write(request != null);
                if (request != null) Write(w, request.Current);
            }

            internal void ResumeApproval()
            {
                var target = Takeover.Inspect();
                if (target == null || id != GlobalSettings.GameState.ThePlayer.MyShip.InternalId)
                    throw new InvalidDataException("Takeover does not match the boarding checkpoint.");
                var request = (TakeoverRequest)AccessTools.Constructor(typeof(TakeoverRequest),
                    new[] { typeof(TakeoverCheck) }).Invoke(new object[] { target });
                Restore(request.Current);
                pending.SetValue(null, request);
            }

            internal bool Matches(ShipManifest manifest)
            {
                if (id != manifest.ShipId || name != manifest.Name) return false;
                for (int i = 0; i < stock.Length; i++) if (stock[i] != manifest.Stock((Supply)i)) return false;
                return drones.SequenceEqual(manifest.DroneIds) && cargo.SequenceEqual(manifest.CargoKeys) &&
                    installed.SequenceEqual(manifest.InstalledKeys);
            }

            // The API constructor reads the current ship. Populate a fresh
            // snapshot before publishing it, leaving prior records immutable.
            internal void Restore(ShipManifest snapshot)
            {
                void Set(string field, object value) => AccessTools.Field(typeof(ShipManifest), field).SetValue(snapshot, value);
                Set("<ShipId>k__BackingField", id);
                Set("<Name>k__BackingField", name);
                Set("amounts", stock);
                Set("drones", drones);
                Set("cargo", cargo);
                Set("installed", installed);
            }
        }

        Manifest before, after;
        ActionResult equipment;

        internal static void Write(BinaryWriter w)
        {
            var report = Takeover.Last;
            w.Write(report != null);
            if (report == null) return;
            Manifest.Write(w, report.Before);
            Manifest.Write(w, report.After);
            w.Write((int)report.ModEquipment.Status);
            if (!report.ModEquipment.Succeeded) w.Display(report.ModEquipment.Reason);
        }

        internal static TransferReport Read(BinaryReader r)
        {
            if (!r.ReadBoolean()) return null;
            var report = new TransferReport { before = Manifest.Read(r), after = Manifest.Read(r) };
            var status = r.Kind<ActionStatus>();
            report.equipment = status == ActionStatus.Success ? ActionResult.Success : ActionResult.Reject(r.Display(), status);
            return report;
        }

        internal static void Apply(TransferReport report)
        {
            var current = Takeover.Last;
            if (current == null && report == null) return;
            ShipTransfer restored = null;
            if (report != null)
            {
                if (current != null && report.equipment.Status == current.ModEquipment.Status &&
                    report.equipment.Reason == current.ModEquipment.Reason && report.before.Matches(current.Before) &&
                    report.after.Matches(current.After)) return;
                var prior = (ShipManifest)AccessTools.Constructor(typeof(ShipManifest)).Invoke(null);
                report.before.Restore(prior);
                restored = (ShipTransfer)AccessTools.Constructor(typeof(ShipTransfer),
                    new[] { typeof(ShipManifest), typeof(ActionResult) }).Invoke(new object[] { prior, report.equipment });
                report.after.Restore(restored.After);
            }
            AccessTools.PropertySetter(typeof(Takeover), "Last").Invoke(null, new object[] { restored });
        }
    }
}
