using System;
using System.Collections;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // API effects own their own expiry queues. Their visible door/drone flags
    // are part of the normal world frame. Only a successor resumes the queues.
    internal sealed class ApiTimers
    {
        internal static readonly Type Doors = typeof(DoorHandle).Assembly.GetType("DuskersAPI.DoorTimers", true);
        internal static readonly Type Microphones = typeof(DroneHandle).Assembly.GetType("DuskersAPI.MicrophoneFaults", true);
        static readonly FieldInfo timers = AccessTools.Field(Doors, "timers");
        static readonly FieldInfo faults = AccessTools.Field(Microphones, "faults");
        static readonly Type timer = timers.FieldType.GetGenericArguments()[0], fault = faults.FieldType.GetGenericArguments()[0];
        static readonly FieldInfo door = AccessTools.Field(timer, "Door"), kind = AccessTools.Field(timer, "Kind"),
            duration = AccessTools.Field(timer, "Remaining"), drone = AccessTools.Field(fault, "Drone"),
            remaining = AccessTools.Field(fault, "Remaining"), started = AccessTools.Field(fault, "Frame");
        static readonly MethodInfo set = AccessTools.Method(Doors, "Set");

        struct Entry
        {
            internal int Target, Kind;
            internal float Remaining;
        }

        Entry[] doors, microphones;

        internal static void Write(BinaryWriter w, DoorHandle[] handles)
        {
            var list = (IList)timers.GetValue(null);
            w.Size(list.Count, 1536);
            foreach (var item in list)
            {
                Door target = (Door)door.GetValue(item);
                w.Write(target == null ? -1 : Array.FindIndex(handles, h => h.Native == target));
                w.Write(Convert.ToInt32(kind.GetValue(item)));
                w.Write((float)duration.GetValue(item));
            }
            var microphones = (IList)faults.GetValue(null);
            w.Size(microphones.Count, 128);
            foreach (var item in microphones)
            {
                var target = (Drone)drone.GetValue(item);
                w.Write(target == null ? 0 : target.DroneNumber);
                w.Write((float)remaining.GetValue(item));
            }
        }

        internal static ApiTimers Read(BinaryReader r, int doorCount)
        {
            var result = new ApiTimers { doors = new Entry[r.Size(1536)] };
            for (int i = 0; i < result.doors.Length; i++)
                result.doors[i] = new Entry {
                    Target = r.Range(-1, doorCount - 1), Kind = r.Range(0, 2), Remaining = r.Real(0, float.MaxValue)
                };
            result.microphones = new Entry[r.Size(128)];
            for (int i = 0; i < result.microphones.Length; i++)
                result.microphones[i] = new Entry { Target = r.Range(0, 1024), Remaining = r.Real(0, float.MaxValue) };
            return result;
        }

        internal void Resume()
        {
            var handles = World.Doors;
            ((IList)timers.GetValue(null)).Clear();
            foreach (var entry in doors)
            {
                if (entry.Target < 0) continue;
                var target = handles[entry.Target].Native;
                // Set changes a deadline without replaying a pry or starting
                // the seal animation a second time.
                set.Invoke(null, new object[] { target, Enum.ToObject(kind.FieldType, entry.Kind), entry.Remaining });
            }
            var list = (IList)faults.GetValue(null);
            list.Clear();
            foreach (var entry in microphones)
            {
                var target = entry.Target == 0 ? null : OrderSyntax.Find(entry.Target);
                if (target == null || !target.isMicGlitching || target.IsDead || target.isBeingPulledOut) continue;
                var item = Activator.CreateInstance(fault, true);
                drone.SetValue(item, target);
                remaining.SetValue(item, entry.Remaining);
                started.SetValue(item, Time.frameCount);
                list.Add(item);
            }
        }
    }
}
