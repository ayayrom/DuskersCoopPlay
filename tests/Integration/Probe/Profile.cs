using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using CoopPlay;
using HarmonyLib;

public sealed partial class Probe
{
    [HarmonyPatch(typeof(LanLink), "Receive")]
    static class LanReads
    {
        static int reads, empty;

        static void Postfix(int __result)
        {
            if (!Timings.Recording) return;
            if (__result > 0) reads++;
            else empty++;
        }

        internal static void Report()
        {
            if (reads + empty > 0) Log("LAN reads with data " + reads + ", empty polls " + empty);
            reads = empty = 0;
        }
    }

    // All hooks run on the game thread. Times include nested calls and must not be added together.
    [HarmonyPatch]
    static class Timings
    {
        static readonly Dictionary<MethodBase, List<long>> samples = new Dictionary<MethodBase, List<long>>();
        internal static bool Recording;

        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(CoopPlay.Plugin), "Update");
            yield return AccessTools.Method(typeof(Session), "Tick");
            yield return AccessTools.Method(typeof(GameSync), "CaptureFleet");
            yield return AccessTools.Method(typeof(Session), "SetSnapshot");
            yield return AccessTools.Method(typeof(WorldFrame), "Write");
            yield return AccessTools.Method(typeof(DroneFrame), "Write");
            yield return AccessTools.Method(typeof(RoomFrame), "Write");
            yield return AccessTools.Method(typeof(DoorFrame), "Write");
            yield return AccessTools.Method(typeof(DeviceFrame), "WriteAll");
            yield return AccessTools.Method(typeof(EnemyFrame), "WriteAll");
            yield return AccessTools.Method(typeof(HazardFrame), "Write");
            yield return typeof(DuskersAPI.MissionCheckpoint).GetMethod("CaptureTo") ??
                AccessTools.Method(typeof(DuskersAPI.MissionCheckpoint), "Capture");
            yield return AccessTools.Method(typeof(GameSync), "ApplyState");
            yield return AccessTools.Method(typeof(MissionMemory), "Capture");
            yield return AccessTools.Method(typeof(Peer), "Write");
            yield return AccessTools.Method(typeof(Peer), "WriteFrame");
            yield return AccessTools.Method(typeof(Protocol), "WriteRevision");
            yield return AccessTools.Method(typeof(WorldFrame), "Read");
            yield return AccessTools.Method(typeof(GameSync), "Update");
        }

        static void Prefix(out long __state) => __state = Stopwatch.GetTimestamp();
        static void Postfix(MethodBase __originalMethod, long __state)
        {
            if (!Recording) return;
            long elapsed = Stopwatch.GetTimestamp() - __state;
            if (!samples.TryGetValue(__originalMethod, out var list))
                samples.Add(__originalMethod, list = new List<long>(1024));
            list.Add(elapsed);
        }

        internal static void Report()
        {
            foreach (var pair in samples)
            {
                var list = pair.Value;
                list.Sort();
                double total = 0;
                foreach (long t in list) total += t;
                double ms = 1000.0 / Stopwatch.Frequency;
                Log(string.Format("{0}.{1} x{2} total {3:F2} ms, p95 {4:F3} ms",
                    pair.Key.DeclaringType.Name, pair.Key.Name, list.Count, total * ms,
                    list[(list.Count * 95 - 1) / 100] * ms));
            }
            samples.Clear();
        }
    }

    List<Peer> measuredPeers;
    int startTick, collections;
    long startBytes;
    readonly Stopwatch profileClock = new Stopwatch();

    long SentBytes()
    {
        long total = 0;
        foreach (var peer in measuredPeers) total += peer.BytesSent;
        return total;
    }

    void Profile()
    {
        bool map = step == 4;
        Check(Session.Count == count && Session.Reconnects == 0 && Session.Stage == (map ? Stage.Map : Stage.Mission),
            "Profile session interrupted");
        if (measuredPeers == null)
        {
            ConfigureTestRate(true);
            if (!map && index < 3) { Focus(index + 1); buttons = 4; }
            measuredPeers = (List<Peer>)AccessTools.Field(typeof(Session), "peers").GetValue(Session);
            startTick = Session.TickNumber;
        }
        if (profileClock.ElapsedTicks == 0)
        {
            if (Session.TickNumber - startTick < 80) return;
            startTick = Session.TickNumber;
            startBytes = SentBytes();
            collections = GC.CollectionCount(0);
            profileClock.Start();
            Timings.Recording = true;
        }
        int ticks = Session.TickNumber - startTick;
        if (ticks < 480) return;
        if (Timings.Recording)
        {
            Timings.Recording = false;
            profileClock.Stop();
            Log(string.Format("Profile {0} seed {1}, {2} ticks at {3:F1} Hz, {4:F1} sent bytes/tick, {5} collections, {6} resyncs",
                Session.Stage, Session.Seed, ticks, ticks / profileClock.Elapsed.TotalSeconds,
                (SentBytes() - startBytes) / (double)ticks, GC.CollectionCount(0) - collections, Session.Resyncs));
            Timings.Report();
            LanReads.Report();
            buttons = 0;
        }
        if (!map)
        {
            if (Together("profile-end")) Finish("PASS");
            return;
        }
        PilotMission();
        if (step == 4) return;
        measuredPeers = null;
        profileClock.Reset();
    }
}
