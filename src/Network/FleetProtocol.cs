using System;
using System.IO;

namespace CoopPlay
{
    internal enum CrewView : byte { System, Galaxy, Universe, Modifications, Ship, Drones, Boarding, Travel,
        Briefing, Schematic, Drone, Log, Aliases, Swap, Menu, Loading, Trading }
    internal enum FleetAction : byte { Assign, Equip, Store, InstallShip, StoreShip, Modify, Craft, Scrap, Rename }

    // A cursor identifies a native object or list position, never screen
    // coordinates, text being edited, or an instruction to move another cursor.
    internal enum FocusKind : byte { None, Map, Board, Drone, Inventory, Ship, Stores, Category, Item, Queue, Swap }

    internal struct CrewCursor
    {
        internal readonly FocusKind Kind;
        internal readonly int Target, Detail, Page, Action;

        internal CrewCursor(FocusKind kind, int target, int detail = 0, int page = 0, int action = 0)
        {
            Kind = kind;
            Target = target;
            Detail = detail;
            Page = page;
            Action = action;
        }

        internal void Write(BinaryWriter w)
        {
            w.Write((byte)Kind);
            if (Kind == FocusKind.None) return;
            w.Write(Target);
            w.Write((byte)Detail);
            w.Write((byte)Page);
            w.Write((byte)Action);
        }

        internal static CrewCursor Read(BinaryReader r)
        {
            var kind = (FocusKind)r.ReadByte();
            if (kind > FocusKind.Swap) throw new InvalidDataException("Invalid crew cursor.");
            return kind == FocusKind.None ? default(CrewCursor) :
                new CrewCursor(kind, r.ReadInt32(), r.ReadByte(), r.ReadByte(), r.ReadByte());
        }
    }

    // References are indices into one particular fleet revision. Never accept
    // equipment definitions, prices, balances or arbitrary methods from a guest.
    internal struct FleetEdit
    {
        public FleetAction Action;
        public int Target, Slot;
        public string Detail;

        public FleetEdit(FleetAction action, int target, int slot = 0, string detail = "")
        {
            Action = action;
            Target = target;
            Slot = slot;
            Detail = detail;
        }

        public void Write(BinaryWriter w)
        {
            w.Write((byte)Action);
            w.Write(Target);
            w.Write(Slot);
            w.Text(Detail);
        }

        public static FleetEdit Read(BinaryReader r)
        {
            var action = (FleetAction)r.ReadByte();
            if (action > FleetAction.Rename) throw new InvalidDataException("Unknown fleet action.");
            return new FleetEdit(action, r.Range(0, 1024), r.Range(0, 256), r.GameName(48));
        }
    }

    internal sealed partial class Session
    {
        public readonly CrewView[] Views = new CrewView[PilotTable.Slots];
        internal readonly CrewCursor[] Cursors = new CrewCursor[PilotTable.Slots];
        public bool FollowHost { get; set; }
        public int FleetRevision { get; private set; }
        public int FleetEditor { get; private set; }
        public bool Editing => pending != null;
        public bool Finalizing { get; private set; }
        internal bool Launching;
        int confirmedRevision;
        public Action PrepareLaunch { get; set; }

        public void SealFleet()
        {
            if (!Hosting || Stage != Stage.Boarding || !AllReady || Finalizing) return;
            FleetChanged(Slot); // Always require a fresh install, even for an unchanged loadout.
            Finalizing = true;
            foreach (var peer in peers) peer.Snapshot = 0;
        }

        public void ConfirmFleet(int revision)
        {
            if (!Hosting && Finalizing && !Editing && !ApplyingSnapshot && revision == FleetRevision)
                confirmedRevision = revision;
        }

        public bool CanLaunch
        {
            get
            {
                if (!Hosting || !Finalizing || !AllReady || Launching) return false;
                for (int i = 0; i < Players.Length; i++)
                    if (i != HostSlot && Players[i] != null &&
                        (states[i].Confirmed != FleetRevision || states[i].Checkpoint != snapshotVersion)) return false;
                return true;
            }
        }
        internal bool ApplyingSnapshot { get; set; }
        public string FleetNotice;
        public Func<int, FleetEdit[], bool> ExecuteFleet;
        FleetEdit[] pending;
        int transaction, editRevision, editEpoch;
        internal const int MaxEdits = 8;

        public bool RequestFleet(params FleetEdit[] edits)
        {
            if (Hosting || Finalizing || !AllReady || Editing || ApplyingSnapshot || Views[HostSlot] == CrewView.Travel ||
                (Stage != Stage.Map && Stage != Stage.Boarding) || edits.Length == 0 || edits.Length > MaxEdits) return false;
            pending = edits;
            editEpoch = Epoch;
            editRevision = FleetRevision;
            transaction++;
            nextWrite = 0;
            return true;
        }

        public void FleetChanged(int editor)
        {
            if (!Hosting) throw new InvalidOperationException();
            FleetRevision++;
            FleetEditor = editor;
            nextWrite = 0;
        }

        static CrewView ReadView(BinaryReader r)
        {
            var view = (CrewView)r.ReadByte();
            if (view > CrewView.Trading) throw new InvalidDataException("Unknown crew view.");
            return view;
        }

        void WriteEdit(BinaryWriter w)
        {
            w.Write((byte)Views[Slot]);
            Cursors[Slot].Write(w);
            w.Write(confirmedRevision);
            w.Write(Editing ? transaction : 0);
            if (!Editing) return;
            w.Write(editRevision);
            w.Write((byte)pending.Length);
            foreach (var edit in pending) edit.Write(w);
        }

        void ReceiveEdit(int slot, int epoch, BinaryReader r)
        {
            var view = ReadView(r);
            var cursor = CrewCursor.Read(r);
            if (epoch == Epoch)
            {
                Views[slot] = view;
                Cursors[slot] = cursor;
            }
            int confirmed = r.Range(0, FleetRevision);
            if (epoch == Epoch && Finalizing) states[slot].Confirmed = confirmed;
            int id = r.Range(0);
            if (id == 0) return;
            int revision = r.Range(0);
            int count = r.ReadByte();
            if (count < 1 || count > MaxEdits) throw new InvalidDataException("Invalid edit count.");
            var edits = new FleetEdit[count];
            for (int i = 0; i < count; i++) edits[i] = FleetEdit.Read(r);
            if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("Trailing fleet data.");
            var state = states[slot];
            if (id <= state.Transaction) return;
            state.Transaction = id;
            state.Accepted = false;
            state.EditVersion = 0;
            if (Finalizing || epoch != Epoch || !AllReady || revision != FleetRevision ||
                (Stage != Stage.Map && Stage != Stage.Boarding)) return;
            state.Accepted = ExecuteFleet != null && ExecuteFleet(slot, edits);
            if (state.Accepted && Relay?.Owner != null) state.EditVersion = snapshotVersion;
        }

        // A peer can become the next EOS owner even if its previous send was
        // backlogged. Only acknowledge an edit once every connected successor
        // has verified a checkpoint containing it. Later revisions count too.
        void WriteEditResult(BinaryWriter w, PlayerState state)
        {
            if (state.EditVersion != 0)
            {
                for (int i = 0; i < Players.Length; i++)
                    if (i != HostSlot && states[i] != null && states[i].RecoveryVersion < state.EditVersion &&
                        (Players[i] != null || Relay.Present(states[i].Identity)))
                    {
                        w.Write(0);
                        w.Write(false);
                        return;
                    }
                state.EditVersion = 0;
            }
            w.Write(state.Transaction);
            w.Write(state.Accepted);
        }

        void PublishFleet(int slot, BinaryWriter w)
        {
            for (int i = 0; i < Views.Length; i++)
            {
                w.Write((byte)Views[i]);
                Cursors[i].Write(w);
            }
            w.Write(FleetRevision);
            w.Write(Finalizing);
            w.Write((byte)FleetEditor);
            WriteEditResult(w, states[slot]);
        }

        void ReadFleet(BinaryReader r)
        {
            for (int i = 0; i < Views.Length; i++)
            {
                var view = ReadView(r);
                var cursor = CrewCursor.Read(r);
                if (i == Slot) continue;
                Views[i] = view;
                Cursors[i] = cursor;
            }
            FleetRevision = r.Range(FleetRevision);
            Finalizing = r.ReadBoolean();
            if (!Finalizing) confirmedRevision = 0;
            FleetEditor = r.ReadByte();
            if (FleetEditor >= Players.Length) throw new InvalidDataException("Invalid editor.");
            int ack = r.Range(0, transaction);
            bool ok = r.ReadBoolean();
            if (!Editing || (editEpoch == Epoch && ack < transaction)) return;
            pending = null;
            if (ack != transaction || !ok) FleetNotice = "Fleet edit declined. Check the current loadout and supplies.";
        }
    }
}
