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
        readonly Seat[] seats = new Seat[Drones + 1];
        readonly Action<int, WorldEvent> notify;

        sealed class Seat
        {
            public int Pilot = -1, Revision;
            public readonly List<int> Waiting = new List<int>(Slots - 1);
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
            for (int d = 1; d <= Drones; d++) Disable(d);
        }

        public void Disable(int drone)
        {
            var seat = seats[drone];
            if (seat.Pilot >= 0) seat.Revision++;
            seat.Pilot = -1;
            seat.Waiting.Clear();
            for (int i = 0; i < Slots; i++)
                if (view[i] == drone) view[i] = 0;
        }

        public void Leave(int slot)
        {
            int drone = view[slot];
            if (drone == 0) return;
            view[slot] = 0;
            var seat = seats[drone];
            if (seat.Pilot != slot)
            {
                seat.Waiting.Remove(slot);
                return;
            }
            seat.Revision++;
            if (seat.Waiting.Count == 0) { seat.Pilot = -1; return; }
            seat.Pilot = seat.Waiting[0];
            seat.Waiting.RemoveAt(0);
            notify(seat.Pilot, new WorldEvent(EventKind.Acquired, drone));
        }

        // A revision changes on every transfer, even if control returns to the same
        // player before their next packet. Never use the triggering packet to drive.
        public bool Request(int slot, int drone, PilotRequest request, int revision)
        {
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
                    seat.Pilot = slot;
                    seat.Revision++;
                    notify(slot, new WorldEvent(EventKind.Acquired, drone));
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

        public bool PermitsOrder(int slot, int drone, int revision) =>
            drone > 0 && drone <= Drones && revision == seats[drone].Revision &&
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
