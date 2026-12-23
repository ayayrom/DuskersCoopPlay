using System;
using System.IO;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    // Ordered local test mailboxes substitute for the SDK only. Exercise
    // RelayTransport, the game protocol, profile switching and native scenes.
    sealed class TestRelay : IRelay, ILobbyMembers
    {
        readonly Probe probe;
        readonly int[] sent = new int[4], received = new int[4];
        public TestRelay(Probe probe) { this.probe = probe; }
        public IntPtr Local => new IntPtr(probe.index + 1);
        public IntPtr Owner { get; private set; }
        public bool Present(string identity) => identity != "test-1" || probe.scenario != "loss" || !probe.Seen("change");
        bool restarted;
        public string Member(IntPtr peer) => "test-" + peer;
        public bool Tick()
        {
            if (!restarted && probe.scenario == "restart" && probe.Seen("fresh"))
            {
                restarted = true;
                Array.Clear(sent, 0, sent.Length);
                Array.Clear(received, 0, received.Length);
            }
            Owner = new IntPtr(probe.Seen("change") ? 2 : 1);
            return true;
        }

        string FileName(int from, int to, int n) => Path.Combine(probe.sync, (restarted ? "fresh-" : "frame-") + from + "-" + to + "-" + n);
        public bool Send(IntPtr peer, byte[] packet, int length)
        {
            int to = peer.ToInt32() - 1;
            var file = FileName(probe.index, to, sent[to]++);
            using (var stream = File.Create(file + ".tmp")) stream.Write(packet, 0, length);
            File.Move(file + ".tmp", file);
            return true;
        }

        public int Receive(out IntPtr peer, byte[] packet)
        {
            peer = IntPtr.Zero;
            for (int from = 0; from < probe.count; from++)
            {
                if (from == probe.index) continue;
                var file = FileName(from, probe.index, received[from]);
                if (!File.Exists(file)) continue;
                byte[] bytes;
                try { bytes = File.ReadAllBytes(file); } catch (IOException) { continue; }
                received[from]++;
                peer = new IntPtr(from + 1);
                bytes.CopyTo(packet, 0);
                return bytes.Length;
            }
            return 0;
        }

        public void Close(IntPtr peer) { }
        public void Dispose() { }
    }

    [HarmonyPatch(typeof(CoopPlay.Plugin), "Direct")]
    static class SimulatedLobby
    {
        internal static Probe current;
        static bool Prefix(bool hosting, float now, ref Session __result)
        {
            var transport = new RelayTransport(hosting, new TestRelay(current), now);
            __result = new Session(hosting, transport, "Player " + current.index, "test-1234", now);
            return false;
        }
    }

    string original;
    void Migration()
    {
        if (step == 7)
        {
            original = Campaign.UniverseSeed + "/" + Session.Ship + "/" + World.Rooms.Length + "/" + World.Doors.Length;
            if (!Together("initial", original)) return;
            if (Host && scenario == "migration") Mark("change");
            else if (Host) Mark("terminate");
            Next();
            return;
        }
        if (scenario == "restart")
        {
            if (!Seen("fresh") || Session == null || !World.IsLoaded || !GlobalSettings.MissionStarted ||
                !Session.AllReady || Session.Count != count || Host && Session.Reconnects < 1) return;
            Check(Session.Slot == index && Session.Hosting == Host && Session.Generation == 1, "Restarted in wrong slot");
            string match = Campaign.UniverseSeed + "/" + Session.Ship + "/" + World.Rooms.Length + "/" + World.Doors.Length;
            Check(ReadMarker("initial") == match, "Different ship after restart");
            if (Together("resumed", match)) Finish("PASS");
            return;
        }
        if (Session != null && frames % 1500 == 0)
            Log("Recovery " + Session.Slot + " ready " + Session.LocalReady + " e" + Session.Epoch +
                " preparing " + Boarding.Preparing + " pending " + Session.ApplyingSnapshot + " log " + MissionLog.Reading +
                " final " + Session.Finalizing + " reject " + Session.RejectedInputs + " reconnect " + Session.Reconnecting);
        if (Session == null || Session.Generation < 2 || !Session.AllReady || Session.Count != (scenario == "loss" ? count - 1 : count) ||
            !World.IsLoaded || !GlobalSettings.MissionStarted) return;
        Check(Session.Hosting == (index == 1) && Session.Players[Session.HostSlot] == "Player 1", "Incorrect owner");
        var restored = Campaign.UniverseSeed + "/" + Session.Ship + "/" + World.Rooms.Length + "/" + World.Doors.Length;
        Check(original == restored, "Different regenerated ship " + restored + " vs " + original);
        Check(File.Exists(Path.Combine(GameFileHelper.GetBaseGameFileLocation(), "hosted.txt")) == Session.Hosting,
            "Wrong save owner");
        Mark("restored", restored);
        for (int i = scenario == "loss" ? 1 : 0; i < count; i++)
            if (!Seen("restored", i)) return;
        Finish("PASS");
    }
}
