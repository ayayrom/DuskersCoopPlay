using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal sealed class BoardingFrame
    {
        enum Phase { Docked, Departing, Moving, Arriving }
        static FieldInfo Field(string name) => AccessTools.Field(typeof(BoardingShip), name);
        static readonly FieldInfo leaving = Field("isFadingOutShip");
        static readonly FieldInfo arriving = Field("isFadingInShip");
        static readonly FieldInfo moving = Field("isMovingShip");
        static readonly FieldInfo turn = Field("isDockingChanging90Deg");
        static readonly FieldInfo flipX = Field("isDockingOnOppositeX");
        static readonly FieldInfo flipY = Field("isDockingOnOppositeY");
        static readonly FieldInfo facing = Field("dockingChange");
        static readonly FieldInfo fade = Field("timerFade");
        static readonly FieldInfo transit = Field("timerMove");
        static readonly FieldInfo secondary = Field("isSecondaryScan");
        static readonly FieldInfo countdown = Field("timerObjective");
        static readonly FieldInfo notice = Field("nextObjectiveNotice");
        static readonly FieldInfo outline = Field("visitedOutline");
        static readonly FieldInfo cover = Field("fakeFadeObject");
        static readonly MethodInfo updateAlpha = AccessTools.Method(typeof(BoardingShip), "RefreshAlphaOnShipObjects");
        static readonly MethodInfo detach = AccessTools.Method(typeof(BoardingShip), "DetachShipFromAirlock");
        static readonly MethodInfo attach = AccessTools.Method(typeof(BoardingShip), "ConnectShipToAirlock");

        struct Passenger
        {
            internal int Key;
            internal Vector3 Offset;
        }

        static readonly FieldInfo[] manifests = {
            Field("travelingDroneList"), Field("travelingEnemyList"),
            Field("travelingDroppableItemsList"), Field("travelingShipUpgradeList")
        };
        static readonly string[] links = { "drone", "enemy", "item", "item" };

        int berth, change, next;
        Phase phase;
        bool quarterTurn, reverseX, reverseY, scan, repeat, connected;
        float alpha, time, remaining, angle;
        Vector3 position;
        Passenger[][] passengers;

        // The native Update also animates the room. Keep presentation local,
        // but let only the host advance a voyage or complete an objective.
        [HarmonyPatch(typeof(BoardingShip), "Update")]
        internal static class Advance
        {
            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var dock = AccessTools.PropertyGetter(typeof(BoardingShip), "IsRedockingShip");
                var scan = AccessTools.PropertyGetter(typeof(BoardingShip), "isExecutingPandemicQuarantineObjective");
                foreach (var instruction in instructions)
                {
                    yield return instruction;
                    if (!instruction.Calls(dock) && !instruction.Calls(scan)) continue;
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.PropertyGetter(typeof(Authority), "Replica"));
                    yield return new CodeInstruction(OpCodes.Ldc_I4_0);
                    yield return new CodeInstruction(OpCodes.Ceq);
                    yield return new CodeInstruction(OpCodes.And);
                }
            }
        }

        internal static void Write(BinaryWriter w, DropSync drops)
        {
            var ship = BoardingShip.Instance;
            var port = ship == null ? null : ship.destinationAirlock ?? ship.CurrentAirlock;
            w.Write(port != null);
            if (port == null) return;
            w.Write(Array.IndexOf(DungeonManager.Instance.corridors, port));
            w.Write(port.LeadsIntoShip);
            w.Write(ship.isExecutingPandemicQuarantineObjective);
            if (ship.isExecutingPandemicQuarantineObjective)
            {
                w.Write((bool)secondary.GetValue(ship));
                w.Write((float)countdown.GetValue(ship));
                w.Write((int)notice.GetValue(ship));
            }
            var phase = !ship.IsRedockingShip ? Phase.Docked : (bool)leaving.GetValue(ship) ? Phase.Departing :
                (bool)arriving.GetValue(ship) ? Phase.Arriving : Phase.Moving;
            w.Write((int)phase);
            if (phase == Phase.Docked) return;
            w.Write(ship.ShipAlpha);
            w.Write((float)(phase == Phase.Moving ? transit : fade).GetValue(ship));
            var point = ship.transform.position;
            w.Write(point.x);
            w.Write(point.y);
            w.Write(point.z);
            w.Write(ship.transform.eulerAngles.z);
            w.Write((bool)turn.GetValue(ship));
            w.Write((bool)flipX.GetValue(ship));
            w.Write((bool)flipY.GetValue(ship));
            w.Write((int)facing.GetValue(ship));
            for (int group = 0; group < manifests.Length; group++)
            {
                var list = (IList)manifests[group].GetValue(ship);
                w.Size(list?.Count ?? 0, 4096);
                if (list == null) continue;
                foreach (var entry in list)
                {
                    var actor = AccessTools.Field(entry.GetType(), links[group]).GetValue(entry) as UnityEngine.Object;
                    int id = -1;
                    if (actor != null)
                    {
                        if (actor is Drone drone) id = drone.DroneNumber;
                        else if (actor is BaseEnemy enemy) id = enemy.Id;
                        else if (actor is DropableItem item) id = drops.Identify(item);
                        else if (actor is ShipUpgradeInGameObject gear) id = DungeonManager.Instance.ShipUpgrades.IndexOf(gear);
                    }
                    var offset = (Vector3)AccessTools.Field(entry.GetType(), "offset").GetValue(entry);
                    w.Write(id);
                    w.Write(offset.x);
                    w.Write(offset.y);
                    w.Write(offset.z);
                }
            }
        }

        internal static BoardingFrame Read(BinaryReader r)
        {
            if (!r.ReadBoolean()) return null;
            var state = new BoardingFrame { berth = r.Range(0, 511), connected = r.ReadBoolean(), scan = r.ReadBoolean() };
            if (state.scan)
            {
                state.repeat = r.ReadBoolean();
                state.remaining = r.Real(0, 10000);
                state.next = r.Range(-1, 10000);
            }
            state.phase = r.Kind<Phase>();
            if (state.phase == Phase.Docked) return state;
            state.alpha = r.Real(0, 1);
            state.time = r.Real(0, 10000);
            state.position = new Vector3(r.Real(), r.Real(), r.Real());
            state.angle = r.Real(-360, 360);
            state.quarterTurn = r.ReadBoolean();
            state.reverseX = r.ReadBoolean();
            state.reverseY = r.ReadBoolean();
            state.change = r.Range(0, 13);
            state.passengers = new Passenger[manifests.Length][];
            for (int i = 0; i < state.passengers.Length; i++)
            {
                var group = state.passengers[i] = new Passenger[r.Size(4096)];
                for (int j = 0; j < group.Length; j++)
                    group[j] = new Passenger { Key = r.Range(-1), Offset = new Vector3(r.Real(), r.Real(), r.Real()) };
            }
            return state;
        }

        // Attach the topology directly. Dock() would take a new census of the
        // local bay, start a five-second trip and move the wrong passengers.
        internal bool Apply()
        {
            var ship = BoardingShip.Instance;
            var corridors = DungeonManager.Instance.corridors;
            if (ship == null || berth >= corridors.Length || !corridors[berth].IsAirlock)
                throw new InvalidDataException("Unknown boarding airlock.");
            var port = corridors[berth];
            bool detached = phase == Phase.Departing || phase == Phase.Moving;
            var desired = detached ? null : port;
            bool changed = ship.CurrentAirlock != desired;
            if (changed && ship.CurrentAirlock != null) detach.Invoke(ship, null);
            if (changed && desired != null)
            {
                Authority.Set(ship, "destinationAirlock", desired);
                attach.Invoke(ship, null);
                NavigationHelper.Refresh();
            }
            port.LeadsIntoShip = connected;
            if (ship.isExecutingPandemicQuarantineObjective != scan)
                Authority.Set(ship, "isExecutingPandemicQuarantineObjective", scan);
            if (scan)
            {
                secondary.SetValue(ship, repeat);
                countdown.SetValue(ship, remaining);
                notice.SetValue(ship, next);
            }
            if (phase == Phase.Docked && !ship.IsRedockingShip) return changed;
            Authority.Set(ship, "IsRedockingShip", phase != Phase.Docked);
            Authority.Set(ship, "destinationAirlock", detached ? port : null);
            if (detached)
            {
                ship.transform.position = position;
                ship.transform.rotation = Quaternion.Euler(0, 0, angle);
            }
            leaving.SetValue(ship, phase == Phase.Departing);
            moving.SetValue(ship, phase == Phase.Moving);
            arriving.SetValue(ship, phase == Phase.Arriving);
            transit.SetValue(ship, phase == Phase.Moving ? time : 0);
            fade.SetValue(ship, phase == Phase.Moving ? 0 : time);
            turn.SetValue(ship, quarterTurn);
            flipX.SetValue(ship, reverseX);
            flipY.SetValue(ship, reverseY);
            facing.SetValue(ship, Enum.ToObject(facing.FieldType, change));
            float opacity = phase == Phase.Docked ? 1 : alpha;
            Authority.Set(ship, "ShipAlpha", opacity);
            ((OutlineGroup)outline.GetValue(ship))?.SetAlpha(opacity);
            var mask = (GameObject)cover.GetValue(ship);
            if (mask != null)
            {
                var renderer = mask.GetComponent<Renderer>();
                renderer.enabled = GlobalSettings.cameraMode == CameraMode.Drone && phase != Phase.Docked;
                var color = renderer.material.color;
                color.a = 1 - opacity;
                renderer.material.color = color;
            }
            updateAlpha.Invoke(ship, null);
            return changed;
        }

        internal void ResumePassengers(GameSync sync)
        {
            if (passengers == null) return;
            var hardware = DungeonManager.Instance.ShipUpgrades;
            for (int i = 0; i < manifests.Length; i++)
            {
                var field = manifests[i];
                var type = field.FieldType.GetGenericArguments()[0];
                var list = (IList)Activator.CreateInstance(field.FieldType);
                foreach (var traveler in passengers[i])
                {
                    int key = traveler.Key;
                    if (key < 0) continue;
                    UnityEngine.Object actor = null;
                    switch (i)
                    {
                        case 0: actor = OrderSyntax.Find(key); break;
                        case 1: actor = sync.Enemies.Find(key); break;
                        case 2: actor = sync.Drops.Find(key); break;
                        case 3: if (key < hardware.Count) actor = hardware[key]; break;
                    }
                    if (actor != null) list.Add(Activator.CreateInstance(type, new object[] { traveler.Offset, actor }));
                }
                field.SetValue(BoardingShip.Instance, list.Count == 0 ? null : list);
            }
        }
    }
}
