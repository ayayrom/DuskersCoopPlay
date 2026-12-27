using System.Diagnostics;
using CoopPlay;

// Isolate the cost of a full index refresh plus one lookup per slot.
// These are managed stand-ins, not timings of Unity or an entire world frame.
static class FrameIndexBenchmark
{
    public static void Run()
    {
        foreach (int size in new[] { 6, 32, 256, 512 })
        {
            var slots = Enumerable.Range(0, size).Select(_ => new object()).ToArray();
            int frames = 1_000_000 / size;
            int Scan()
            {
                int sum = 0;
                foreach (var slot in slots) sum += Array.IndexOf(slots, slot);
                return sum;
            }
            int Indexed()
            {
                FrameIndex<object>.Refresh(slots);
                int sum = 0;
                foreach (var slot in slots) sum += FrameIndex<object>.Find(slots, slot);
                return sum;
            }

            if (Scan() != Indexed()) throw new Exception("Different native indices");
            Measure("scan", size, frames, Scan);
            Measure("indexed", size, frames, Indexed);
        }
        FrameIndex<object>.Refresh(null);
    }

    static void Measure(string mode, int slots, int frames, Func<int> sweep)
    {
        for (int i = 0; i < 1000; i++) sweep();
        long before = GC.GetAllocatedBytesForCurrentThread();
        int collections = GC.CollectionCount(0);
        long start = Stopwatch.GetTimestamp();
        int sum = 0;
        for (int i = 0; i < frames; i++) sum += sweep();
        double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / frames;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        if (sum != frames * slots * (slots - 1) / 2) throw new Exception("Incorrect sweep");
        Console.WriteLine($"{slots} slots {mode}: {ns:F1} ns/sweep, {bytes} bytes, {GC.CollectionCount(0) - collections} collections");
    }
}
