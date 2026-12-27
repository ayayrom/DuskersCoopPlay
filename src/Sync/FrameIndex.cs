using System;
using System.Collections.Generic;

namespace CoopPlay
{
    // A mission frame refers to native slots, including gaps. Detect in-place
    // reordering as well as replacement arrays before each host capture.
    internal static class FrameIndex<T> where T : class
    {
        static readonly Dictionary<T, int> slots = new Dictionary<T, int>();
        static T[] previous;

        internal static void Refresh(T[] values)
        {
            if (values == null)
            {
                previous = null;
                slots.Clear();
                return;
            }
            if (previous != null && previous.Length == values.Length)
            {
                int i = 0;
                while (i < values.Length && ReferenceEquals(values[i], previous[i])) i++;
                if (i == values.Length) return;
            }
            else previous = new T[values.Length];

            slots.Clear();
            // Match Array.IndexOf even if two slots refer to the same object.
            for (int i = values.Length - 1; i >= 0; i--)
            {
                var value = previous[i] = values[i];
                if (value != null) slots[value] = i;
            }
        }

        internal static int Find(T[] values, T item)
        {
            if (item != null && slots.TryGetValue(item, out int index) &&
                index < values.Length && ReferenceEquals(values[index], item)) return index;
            // Also support standalone writers and native null slots.
            return Array.IndexOf(values, item);
        }
    }
}
