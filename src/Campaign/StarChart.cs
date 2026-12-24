using System;
using System.Collections.Generic;
using System.IO;
using DuskersAPI;
using UnityEngine;

namespace CoopPlay
{
    // A seed determines topology. Names, progress, paths and visited gates
    // subsequently change, including when a guest joins a resumed campaign.
    internal sealed class StarChart
    {
        struct Node
        {
            public int Id, Parent, Edge;
            public string Name;
            public bool Visited, Enabled, Linked;
            public Vector3 Position;
        }

        sealed class SystemInfo
        {
            public int Id, Number;
            public string Name;
            public Vector3 Position;
            public bool Visited, Gate;
            public StarSystemBackgroundScanEnum Scan;
            public MapManifest Locations;
        }

        public int Galaxy { get; private set; }
        int nextId, seed;
        int[] path;
        Node[] galaxies;
        SystemInfo[] systems;

        public static void Write(BinaryWriter w)
        {
            w.Write(GalaxySaveFile.CurrentGalaxyID);
            w.Write(Campaign.GalaxySeed);
            w.Write(GlobalSettings.GameState.NextSystemId);
            var visits = Maps.VisitHistory;
            w.Size(visits.Length, 16384);
            foreach (int n in visits) w.Write(n);
            var nodes = Maps.Galaxies;
            w.Size(nodes.Length, 4096);
            foreach (var node in nodes)
            {
                w.Write(node.InternalID);
                w.Write(node.parent?.InternalID ?? 0);
                w.Write(node.edgeToParent?.InternalID ?? 0);
                w.Text(node.name);
                w.Write(node.IsVisited);
                w.Write(node.IsEnabled);
                w.Write(node.edgeToParent?.IsEnabled ?? false);
                w.Write(node.pos.x);
                w.Write(node.pos.y);
            }
            var local = Maps.Systems;
            w.Size(local.Length, 2048);
            foreach (var system in local)
            {
                w.Write(system.InternalId);
                w.Write(system.Id);
                w.Text(system.Name);
                w.Write(system.Coordinates.x);
                w.Write(system.Coordinates.y);
                w.Write(GalaxySaveFile.Get(system.GroupKey, "VIEWED", false));
                w.Write(system.IsStargateVisited);
                w.Write((int)system.ScannedBackground);
                MapManifest.Write(w, system);
            }
        }

        public static StarChart Read(BinaryReader r)
        {
            var chart = new StarChart {
                Galaxy = r.ReadInt32(), seed = r.ReadInt32(), nextId = r.Range(0), path = new int[r.Size(16384)]
            };
            for (int i = 0; i < chart.path.Length; i++) chart.path[i] = r.Range(0);
            chart.galaxies = new Node[r.Size(4096)];
            for (int i = 0; i < chart.galaxies.Length; i++)
                chart.galaxies[i] = new Node {
                    Id = r.ReadInt32(), Parent = r.ReadInt32(), Edge = r.ReadInt32(), Name = r.GameName(),
                    Visited = r.ReadBoolean(), Enabled = r.ReadBoolean(), Linked = r.ReadBoolean(),
                    Position = new Vector3(r.Real(), r.Real(), 0)
                };
            chart.systems = new SystemInfo[r.Size(2048)];
            for (int i = 0; i < chart.systems.Length; i++)
                chart.systems[i] = new SystemInfo {
                    Id = r.ReadInt32(), Number = r.Range(0), Name = r.GameName(),
                    Position = new Vector3(r.Real(), r.Real(), 0), Visited = r.ReadBoolean(), Gate = r.ReadBoolean(),
                    Scan = r.Kind<StarSystemBackgroundScanEnum>(), Locations = MapManifest.Read(r)
                };
            return chart;
        }

        public void Apply()
        {
            if (Maps.Galaxy == null || Galaxy != Maps.Galaxy.InternalID || Campaign.GalaxySeed != seed)
                throw new IOException("Unexpected galaxy. Check installed game and mod versions.");
            var nodes = new Dictionary<int, UniverseNode>();
            foreach (var g in Maps.Galaxies) nodes.Add(g.InternalID, g);
            if (nodes.Count != galaxies.Length) throw new IOException("Galaxy count differs from host.");
            var local = new Dictionary<int, StarSystemInfo>();
            foreach (var system in Maps.Systems) local.Add(system.InternalId, system);
            if (local.Count != systems.Length) throw new IOException("Star system count differs from host.");
            UniverseSaveFile.BeginBatch();
            GalaxySaveFile.BeginBatch();
            try
            {
                foreach (var node in galaxies)
                {
                    if (!nodes.TryGetValue(node.Id, out var g) || (g.parent?.InternalID ?? 0) != node.Parent ||
                        (g.edgeToParent?.InternalID ?? 0) != node.Edge) throw new IOException("Universe topology differs from host.");
                    if (g.IsVisited != node.Visited) g.IsVisited = node.Visited;
                    g.name = node.Name;
                    g.pos = new Vector3(node.Position.x, node.Position.y, g.pos.z);
                    if (g.gameObject != null) g.gameObject.transform.position = g.pos;
                }
                // Changing IsVisited also changes adjacent link availability.
                foreach (var node in galaxies)
                {
                    var g = nodes[node.Id];
                    if (g.IsEnabled != node.Enabled) g.IsEnabled = node.Enabled;
                    if (g.edgeToParent != null && g.edgeToParent.IsEnabled != node.Linked)
                        g.edgeToParent.IsEnabled = node.Linked;
                }
                foreach (var record in systems)
                {
                    if (!local.TryGetValue(record.Id, out var system)) throw new IOException("Different star system IDs.");
                    if (system.Id != record.Number) system.Id = record.Number;
                    if (system.Name != record.Name) system.Name = record.Name;
                    if (system.IsStargateVisited != record.Gate) system.IsStargateVisited = record.Gate;
                    if (GalaxySaveFile.Get(system.GroupKey, "VIEWED", false) != record.Visited)
                        GalaxySaveFile.Save(system.GroupKey, "VIEWED", record.Visited);
                    system.Coordinates = new Vector3(record.Position.x, record.Position.y, system.Coordinates.z);
                    system.ScannedBackground = record.Scan;
                    // Native systems that have not been opened yet are populated lazily.
                    if (system.Dungeons != null && system.Dungeons.Count > 0) record.Locations.Apply();
                }
                var visits = Maps.VisitHistory;
                bool same = visits.Length == path.Length;
                for (int i = 0; same && i < path.Length; i++) same = visits[i] == path[i];
                if (!same)
                {
                    GalaxySaveFile.ClearStarSystemPath();
                    foreach (int visit in path) GalaxySaveFile.AppendStarSystemToPath(visit);
                }
                if (GlobalSettings.GameState.NextSystemId != nextId)
                {
                    GlobalSettings.GameState.NextSystemId = nextId;
                    UniverseSaveFile.Save("LAST_SYS_ID", nextId);
                }
            }
            finally
            {
                GalaxySaveFile.EndBatch();
                UniverseSaveFile.EndBatch();
            }
        }

        // A resumed guest may be several gates away. The native jump loader
        // requires a real incoming edge, including for a read-only preview.
        public static void Jump(int id, bool preview)
        {
            var target = Array.Find(Maps.Galaxies, g => g.InternalID == id);
            if (target == null) throw new IOException("Host galaxy not found.");
            var from = Maps.Galaxy;
            var edges = target.GetAllConnectionNodes();
            if (!edges.Contains(from)) from = target.parent ?? edges.Find(node => node != null);
            if (from == null) throw new IOException("No incoming gate for this galaxy.");
            Maps.Universe.BeginJumpToGalaxy(from, target, preview ||
                Maps.Universe.IsReadOnlyGalaxy && Maps.Universe.PreViewStartingNode == target);
            if (Maps.Universe.IsInTravelMode) Maps.Universe.EndTravelMode();
        }
    }
}
