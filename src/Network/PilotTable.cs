using System;
using System.Collections.Generic;
using System.IO;

namespace CoopPlay
{
    internal enum PilotRequest : byte { Schematic, Observe, Drive }

    // Only the host changes seats. A viewer is not a waiter until they try to drive.
    internal sealed class PilotTable
    {
        public const int Drones = 4, Slots = 4;
        readonly int[] view = new int[Slots];
        readonly float[] releaseAt = new float[Slots];
        readonly Seat[] seats = new Seat[Drones + 1];
        readonly Action<int, WorldEvent> notify;

        // Host-only identity for orders accepted before a camera change.
        internal sealed class OrderLease { }
        static readonly OrderLease denied = new OrderLease();

        sealed class Seat
        {
            public int Pilot = -1, ReleasedBy = -1, Revision;
            public readonly List<int> Waiting = new List<int>(Slots - 1);
            public readonly OrderLease[] Leases = new OrderLease[Slots];

            public void Assign(int pilot)
            {
                ReleasedBy = -1;
                Pilot = pilot;
                Revision++;
                // Keep only the new pilot's previously authorized follow-ups.
                for (int slot = 0; slot < Slots; slot++)
                    if (slot != pilot) Leases[slot] = null;
            }
        }

        public PilotTable(Action<int, WorldEvent> notify)
        {
            this.notify = notify;
            for (int d = 0; d <= Drones; d++) seats[d] = new Seat();
        }

        public int Owner(int drone) => seats[drone].Pilot;
        public int Revision(int drone) => seats[drone].Revision;
        public int Position(int drone, int slot) => seats[drone].Waiting.IndexOf(slot) + 1;

        internal int Assignment(int slot)
        {
            for (int d = 1; d <= Drones; d++)
                if (Owner(d) == slot || Position(d, slot) > 0) return d;
            return 0;
        }

        // Rebuild the host-only view index, keeping queue order but never
        // carrying an input lease across an authority change.
        internal void Restore(PilotTable prior, string[] players, int available)
        {
            Reset();
            for (int d = 1; d <= Drones; d++)
            {
                var old = prior.seats[d];
                var seat = seats[d];
                seat.Revision = old.Revision + 1;
                if ((available & 1 << d) == 0) continue;
                if (old.Pilot >= 0 && players[old.Pilot] != null)
                {
                    seat.Pilot = old.Pilot;
                    view[old.Pilot] = d;
                }
                foreach (int slot in old.Waiting)
                {
                    if (players[slot] == null) continue;
                    view[slot] = d;
                    if (seat.Pilot < 0) seat.Pilot = slot;
                    else seat.Waiting.Add(slot);
                }
            }
        }

        public void Reset()
        {
            Array.Clear(view, 0, view.Length);
            Array.Clear(releaseAt, 0, releaseAt.Length);
            for (int d = 1; d <= Drones; d++) Disable(d);
        }

        public void Disable(int drone)
        {
            var seat = seats[drone];
            if (seat.Pilot >= 0) seat.Revision++;
            seat.Pilot = -1;
            seat.ReleasedBy = -1;
            Array.Clear(seat.Leases, 0, Slots);
            seat.Waiting.Clear();
            for (int i = 0; i < Slots; i++)
                if (view[i] == drone) { view[i] = 0; releaseAt[i] = 0; }
        }

        public void Disconnect(int slot)
        {
            Leave(slot);
            for (int d = 1; d <= Drones; d++)
            {
                seats[d].Leases[slot] = null;
                if (seats[d].ReleasedBy == slot) seats[d].ReleasedBy = -1;
            }
        }

        public void Leave(int slot)
        {
            releaseAt[slot] = 0;
            int drone = view[slot];
            if (drone == 0) return;
            view[slot] = 0;
            var seat = seats[drone];
            if (seat.Pilot != slot)
            {
                seat.Waiting.Remove(slot);
                return;
            }
            if (seat.Waiting.Count == 0)
            {
                seat.Revision++;
                seat.ReleasedBy = slot;
                seat.Pilot = -1;
                return;
            }
            seat.Assign(seat.Waiting[0]);
            seat.Waiting.RemoveAt(0);
            notify(seat.Pilot, new WorldEvent(EventKind.Acquired, drone));
        }

        // Keep the seat, never the steering input, during a brief map visit.
        // Disconnects, disabled drones and direct drone switches still release immediately.
        internal void ExpireViews(float now)
        {
            for (int slot = 0; slot < Slots; slot++)
                if (releaseAt[slot] > 0 && now >= releaseAt[slot]) Leave(slot);
        }

        // A revision changes on every transfer, even if control returns to the same
        // player before their next packet. Never use the triggering packet to drive.
        public bool Request(int slot, int drone, PilotRequest request, int revision, float now)
        {
            if (drone == 0 && view[slot] != 0 && Owner(view[slot]) == slot)
            {
                if (releaseAt[slot] == 0) releaseAt[slot] = now + 1.5f;
                return false;
            }
            releaseAt[slot] = 0;
            bool changed = view[slot] != drone;
            if (changed) Leave(slot);
            if (drone == 0) return false;
            var seat = seats[drone];
            if (seat.Pilot == slot) return revision == seat.Revision;
            if (revision != seat.Revision) return false;
            view[slot] = drone;
            if (seat.Pilot < 0)
            {
                if (changed || request == PilotRequest.Drive)
                {
                    seat.Assign(slot);
                }
                return false;
            }
            if (request == PilotRequest.Drive && !seat.Waiting.Contains(slot))
            {
                seat.Waiting.Add(slot);
                notify(seat.Pilot, new WorldEvent(EventKind.Requested, drone, slot));
                notify(slot, new WorldEvent(EventKind.Queued, drone, seat.Pilot, seat.Waiting.Count));
            }
            return false;
        }

        internal OrderLease CaptureLease(int slot, int drone, int revision)
        {
            if (drone < 1 || drone > Drones) return denied;
            var seat = seats[drone];
            // The last schematic-view packet may release a seat while its
            // owner's command is in flight. Only that one revision can cross
            // an uncontested release. Steering still requires an exact match.
            if (!PermitsOrder(slot, drone, revision) && !(seat.Pilot < 0 &&
                seat.ReleasedBy == slot && revision == seat.Revision - 1)) return denied;
            var leases = seat.Leases;
            return leases[slot] ?? (leases[slot] = new OrderLease());
        }

        // Restore advances every seat once. A different revision or another
        // operator taking either drone invalidates the old follow-up.
        internal bool Reauthorize(int slot, ref PilotInput order, int available)
        {
            int drone = order.OrderDrone;
            if (!order.Chained || !order.NeedsDrone || (available & 1 << drone) == 0 ||
                !PermitsOrder(slot, drone, order.OrderRevision + 1)) return false;
            if (order.HasDroneTarget)
            {
                // Loot and swap targets may be disabled. Only the operator's
                // drone must be flyable. Both seat revisions must still match.
                if (!PermitsOrder(slot, order.Target, order.TargetRevision + 1)) return false;
                order.TargetRevision = Revision(order.Target);
                order.TargetLease = CaptureLease(slot, order.Target, order.TargetRevision);
            }
            order.OrderRevision = Revision(drone);
            order.OrderLease = CaptureLease(slot, drone, order.OrderRevision);
            return true;
        }

        public bool PermitsOrder(int slot, int drone, int revision, OrderLease lease = null) =>
            drone > 0 && drone <= Drones &&
            (lease == null ? revision == seats[drone].Revision : lease == seats[drone].Leases[slot]) &&
            (seats[drone].Pilot < 0 || seats[drone].Pilot == slot);

        public void Write(BinaryWriter w)
        {
            for (int d = 1; d <= Drones; d++)
            {
                var seat = seats[d];
                w.Write(seat.Revision);
                w.Write((byte)(seat.Pilot + 1));
                w.Write((byte)seat.Waiting.Count);
                foreach (int slot in seat.Waiting) w.Write((byte)slot);
            }
        }

        public void Read(BinaryReader r)
        {
            int used = 0;
            for (int d = 1; d <= Drones; d++)
            {
                var seat = seats[d];
                seat.Revision = r.ReadInt32();
                seat.Pilot = r.ReadByte() - 1;
                int count = r.ReadByte();
                if (seat.Revision < 0 || count >= Slots || seat.Pilot < 0 && count > 0)
                    throw new InvalidDataException("Invalid pilot queue.");
                seat.Waiting.Clear();
                if (seat.Pilot >= 0) Claim(seat.Pilot, ref used);
                for (int i = 0; i < count; i++)
                {
                    int slot = r.ReadByte();
                    Claim(slot, ref used);
                    seat.Waiting.Add(slot);
                }
            }
        }

        static void Claim(int slot, ref int used)
        {
            if (slot >= Slots || (used & 1 << slot) != 0)
                throw new InvalidDataException("Invalid or duplicate pilot.");
            used |= 1 << slot;
        }
    }
}
