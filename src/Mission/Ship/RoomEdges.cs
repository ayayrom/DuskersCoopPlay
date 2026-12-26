using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // Room.TestEdge moves touched segments between two lists. The room's
    // child order stays fixed even when drones touch different walls first.
    internal sealed class RoomEdges
    {
        const int Limit = 4096;
        static readonly AccessTools.FieldRef<Room, List<GameObject>> visible =
            AccessTools.FieldRefAccess<Room, List<GameObject>>("outlineLineListVisible");
        static readonly AccessTools.FieldRef<Room, List<GameObject>> hidden =
            AccessTools.FieldRefAccess<Room, List<GameObject>>("outlineLineListNotVisible");
        static readonly Dictionary<Room, RoomEdges> rooms = new Dictionary<Room, RoomEdges>();
        readonly GameObject[] segments;
        readonly Dictionary<GameObject, int> indices = new Dictionary<GameObject, int>();
        readonly byte[] mask;
        int known;

        internal static void Clear() => rooms.Clear();

        RoomEdges(List<GameObject> shown, List<GameObject> unseen)
        {
            segments = new GameObject[shown.Count + unseen.Count];
            unseen.CopyTo(segments);
            shown.CopyTo(segments, unseen.Count);
            if (shown.Count != 0)
                Array.Sort(segments, (a, b) => a.transform.GetSiblingIndex().CompareTo(b.transform.GetSiblingIndex()));
            for (int i = 0; i < segments.Length; i++) indices.Add(segments[i], i);
            mask = new byte[(segments.Length + 7) / 8];
        }

        static RoomEdges Get(Room room)
        {
            if (room.boardingVessel) return null;
            var shown = visible(room);
            var unseen = hidden(room);
            if (shown == null || unseen == null) return null;
            if (!rooms.TryGetValue(room, out var edges) || edges.segments.Length != shown.Count + unseen.Count)
                rooms[room] = edges = new RoomEdges(shown, unseen);
            // Native discovery is additive. Prediction may reveal a segment
            // before the next authoritative update corrects it.
            if (edges.known != shown.Count)
            {
                Array.Clear(edges.mask, 0, edges.mask.Length);
                foreach (var segment in shown)
                {
                    int i = edges.indices[segment];
                    edges.mask[i >> 3] |= (byte)(1 << (i & 7));
                }
                edges.known = shown.Count;
            }
            return edges;
        }

        internal static void Write(BinaryWriter w, Room room)
        {
            var edges = Get(room);
            w.Size(edges?.segments.Length ?? 0, Limit);
            if (edges != null) w.Write(edges.mask);
        }

        internal static byte[] Read(BinaryReader r, out int count)
        {
            count = r.Size(Limit);
            if (count == 0) return null;
            int length = (count + 7) / 8;
            var bits = r.ReadBytes(length);
            if (bits.Length != length) throw new EndOfStreamException();
            if ((count & 7) != 0 && bits[length - 1] >> (count & 7) != 0)
                throw new InvalidDataException("Invalid wall segment mask.");
            return bits;
        }

        internal static void Apply(Room room, int count, byte[] bits)
        {
            if (count == 0) return;
            var edges = Get(room);
            if (edges == null) return; // The room has not run Start yet.
            if (edges.segments.Length != count) throw new InvalidDataException("Room wall layouts differ.");
            if (Protocol.Matches(edges.mask, bits)) return;
            var shown = visible(room);
            var unseen = hidden(room);
            var dungeon = DungeonManager.Instance;
            var color = room.isPowered ? dungeon.EdgeOutlinePoweredColor : dungeon.EdgeOutlineUnPoweredColor;
            bool map = GlobalSettings.cameraMode == CameraMode.Schematic;
            for (int i = 0; i < count; i++)
            {
                int bit = 1 << (i & 7);
                if (((bits[i >> 3] ^ edges.mask[i >> 3]) & bit) == 0) continue;
                bool found = (bits[i >> 3] & bit) != 0;
                var line = edges.segments[i];
                (found ? unseen : shown).Remove(line);
                (found ? shown : unseen).Add(line);
                Paint(line, "SVEdgeLine", found && map, color);
                Paint(line, "DVEdgeLine", found && !map, color);
            }
            bits.CopyTo(edges.mask, 0);
            edges.known = shown.Count;
        }

        static void Paint(GameObject line, string layer, bool enabled, Color color)
        {
            var renderer = line.transform.FindChild(layer)?.GetComponent<Renderer>();
            if (renderer == null) return;
            renderer.material.color = color;
            renderer.enabled = enabled;
        }
    }
}
