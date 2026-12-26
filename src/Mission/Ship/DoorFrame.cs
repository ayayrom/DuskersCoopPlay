using System;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal partial struct DoorFrame
    {
        public Vector3 Position;
        public bool Airlock;
        public float BoardingSound;
        string label;
        bool open, power, corridorPower, welded, dead, disconnected, map, known, explored, overlay, visible, hazard, leadIn;
        CorridorFlash discovery;
        static readonly AccessTools.FieldRef<DungeonManager, System.Collections.Generic.List<Corridor>> entrances =
            AccessTools.FieldRefAccess<DungeonManager, System.Collections.Generic.List<Corridor>>("leadInOpenCorridors");
        bool partiallyOpen, partiallyClosed, failing, opening, closing, disconnecting;
        Warning warning;
        float animation, retry, stun;
        int pass;
        static readonly AccessTools.FieldRef<Door, bool> Disconnecting = AccessTools.FieldRefAccess<Door, bool>("isDisconnecting");
        static readonly AccessTools.FieldRef<Door, float> animate = AccessTools.FieldRefAccess<Door, float>("timerAnimate");
        static readonly AccessTools.FieldRef<Door, float> retryTime = AccessTools.FieldRefAccess<Door, float>("timerRetry");
        static readonly AccessTools.FieldRef<Door, int> attempt = AccessTools.FieldRefAccess<Door, int>("pryAttemptPass");
        static readonly AccessTools.FieldRef<Door, ColorBlinkManager> blink =
            AccessTools.FieldRefAccess<Door, ColorBlinkManager>("_blinkManager");
        static readonly AccessTools.FieldRef<Door, ColorBlinkManager> cameraBlink =
            AccessTools.FieldRefAccess<Door, ColorBlinkManager>("_blinkManagerDroneView");

        internal static void RefreshLabel(Corridor corridor)
        {
            var door = corridor.door;
            if (door == null) return;
            if (GlobalSettings.cameraMode == CameraMode.Drone)
            {
                // Both cameras reuse the same text. Native door updates recolor
                // the drone overlays but can leave the schematic tint on the name.
                var manager = DungeonManager.Instance;
                if (manager == null) return;
                corridor.labelTextObject.color = door.IsDead ? door.DeadColor :
                    door.IsDisconnected ? door.DisconnectedColor :
                    corridor.IsAirlock ? (door.powered ? manager.DVPoweredAirlock : manager.DVUnPoweredAirlock) :
                    door.powered ? manager.DVPoweredDoor : manager.DVUnPoweredDoor;
            }
            else if (!door.IsDead && !door.IsDisconnected && blink(door)?.IsActive != true)
                corridor.labelTextObject.color = door.SchematicViewColor;
        }

        internal static bool Failing(Door d, out float delay)
        {
            bool active = Disconnecting(d);
            delay = active ? animate(d) : 0;
            return active;
        }
        static readonly AccessTools.FieldRef<Door, bool> seal = AccessTools.FieldRefAccess<Door, bool>("isBlinkingAirlockSeal");
        float health;
        Vector3 a, b;
        static readonly AccessTools.FieldRef<Door, bool> partialOpen = AccessTools.FieldRefAccess<Door, bool>("isPartiallyOpen");
        static readonly AccessTools.FieldRef<Door, bool> partialClosed = AccessTools.FieldRefAccess<Door, bool>("isPartiallyClosed");
        static readonly System.Reflection.FieldInfo hp = AccessTools.Field(typeof(Door), "currentHitPoints");
        static readonly System.Reflection.FieldInfo destroyed = AccessTools.Field(typeof(Door), "isDead");
        static readonly System.Reflection.FieldInfo corridorExplored = AccessTools.Field(typeof(Corridor), "_isExplored");
        static readonly System.Reflection.MethodInfo close = AccessTools.Method(typeof(Door), "CloseDoor");

        public static void Write(BinaryWriter w, DoorHandle door, bool boarding = false)
        {
            var d = door.Native;
            var c = d.corridor;
            var position = d.transform.position;
            w.Write(position.x);
            w.Write(position.y);
            w.Text(d.LabelSimple);
            w.Write(c.IsAirlock);
            w.Write(c.IsAirlock && seal(d));
            w.Write(d.state == DoorState.Open);
            w.Write(d.powered);
            w.Write(c.isPowered);
            w.Write(c.isWelded);
            w.Write(d.IsDead);
            w.Write(d.IsDisconnected);
            w.Write(c.onSchematic);
            w.Write(c.hasBeenDiscovered);
            CorridorFlash.Write(w, c);
            w.Write(c.isExplored);
            w.Write(c.hasOverlayBeenTriggered);
            w.Write(c.droneUIObject != null && c.droneUIObject.Visible);
            w.Write(c.isSurroundedByRadiation);
            w.Write(entrances(DungeonManager.Instance).Contains(c));
            w.Write(d.CurrentHitPoints);
            w.Write(d.IsStunned ? d.TimeStunned : 0f);
            w.Write(Disconnecting(d));
            w.Write(d.IsTryingToOpen);
            w.Write(d.IsTryingToClose);
            w.Write(animate(d));
            w.Write(retryTime(d));
            w.Write(attempt(d));
            w.Write(partialOpen(d));
            w.Write(partialClosed(d));
            var left = d.sliderA.localPosition;
            var right = d.sliderB.localPosition;
            w.Write(left.x);
            w.Write(left.y);
            w.Write(right.x);
            w.Write(right.y);
            Warning.Write(w, d);
            if (boarding) w.Write(Presentation.DoorSound.BoardingTime(d));
        }

        public static DoorFrame Read(BinaryReader r, bool boarding) => new DoorFrame {
            Position = new Vector3(r.Real(), r.Real(), 0), label = r.GameName(24), Airlock = r.ReadBoolean(),
            failing = r.ReadBoolean(), open = r.ReadBoolean(), power = r.ReadBoolean(), corridorPower = r.ReadBoolean(),
            welded = r.ReadBoolean(), dead = r.ReadBoolean(),
            disconnected = r.ReadBoolean(), map = r.ReadBoolean(), known = r.ReadBoolean(),
            discovery = CorridorFlash.Read(r), explored = r.ReadBoolean(),
            overlay = r.ReadBoolean(), visible = r.ReadBoolean(), hazard = r.ReadBoolean(), leadIn = r.ReadBoolean(),
            health = r.Real(), stun = r.Real(0, float.MaxValue),
            disconnecting = r.ReadBoolean(), opening = r.ReadBoolean(), closing = r.ReadBoolean(),
            animation = r.Real(), retry = r.Real(), pass = r.Range(0, 3),
            partiallyOpen = r.ReadBoolean(), partiallyClosed = r.ReadBoolean(),
            a = new Vector3(r.Real(), r.Real(), 0), b = new Vector3(r.Real(), r.Real(), 0),
            warning = Warning.Read(r), BoardingSound = boarding ? r.Real(-1, float.MaxValue) : -1
        };

        public bool Matches(DoorHandle door)
        {
            var d = door.Native;
            return d.IsDead == dead && d.corridor.isWelded == welded && d.IsDisconnected == disconnected &&
                Mathf.Abs(d.CurrentHitPoints - health) < 0.1f;
        }

        public void Apply(DoorHandle door)
        {
            var d = door.Native;
            var c = d.corridor;
            if (!string.IsNullOrEmpty(label) && label != d.LabelSimple)
            {
                d.Label = d.LabelSimple = label;
                if (c.labelTextObject != null) c.labelTextObject.text = label;
            }
            bool discovered = known && (!c.hasBeenDiscovered || overlay && !c.hasOverlayBeenTriggered);
            if (map != c.onSchematic) c.onSchematic = map;
            if (known != c.hasBeenDiscovered) Authority.Set(c, "hasBeenDiscovered", known);
            if (explored != c.isExplored) corridorExplored.SetValue(c, explored);
            c.isSurroundedByRadiation = hazard;
            var list = entrances(DungeonManager.Instance);
            if (leadIn && !list.Contains(c)) list.Add(c);
            else if (!leadIn) list.Remove(c);
            // Redocking changes the power source without changing either
            // room's power. The corridor also stays live behind a dead door.
            bool refresh = corridorPower != c.isPowered || welded != c.isWelded || dead != d.IsDead ||
                disconnected != d.IsDisconnected;
            // Proximity changes the dotted outline to a solid one even for an
            // already known corridor. Replaying the callback would also reveal
            // local enemies and show a docking hint in the wrong camera.
            if (overlay != c.hasOverlayBeenTriggered)
            {
                Authority.Set(c, "hasOverlayBeenTriggered", overlay);
                var outline = overlay ? c.solidOutline : c.dottedOutline;
                d.fillSVA.GetComponent<Renderer>().material = outline;
                d.fillSVB.GetComponent<Renderer>().material = outline;
                refresh = true;
            }
            if (corridorPower != c.isPowered) Authority.Set(c, "isPowered", corridorPower);
            c.isWelded = welded;
            bool changed = d.IsDead != dead || d.IsDisconnected != disconnected || d.CurrentHitPoints != health;
            if (dead != d.IsDead) destroyed.SetValue(d, dead);
            if (disconnected != d.IsDisconnected) Authority.Set(d, "IsDisconnected", disconnected);
            if (power != d.powered)
            {
                if (dead) d.powered = power;
                else d.power(power);
            }
            if (refresh) c.RefreshColors();
            discovery.Apply(c, discovered);
            // A scan can reveal the drone markers without visiting the corridor.
            Discovery.Show(c.droneUIObject, visible);
            if (health != d.CurrentHitPoints) hp.SetValue(d, health);
            if (stun != d.TimeStunned) Authority.Set(d, "TimeStunned", stun);
            if ((stun > 0) != d.IsStunned) Authority.Set(d, "IsStunned", stun > 0);
            if (open && d.state != DoorState.Open) d.open(false, false);
            if (!open && d.state != DoorState.Closed) close.Invoke(d, null);
            if (disconnecting != Disconnecting(d))
            {
                if (disconnecting) d.DisconnectDoor();
                else
                {
                    Disconnecting(d) = false;
                    blink(d).Stop();
                    cameraBlink(d).Stop();
                    changed = true;
                }
            }
            if (opening != d.IsTryingToOpen) Authority.Set(d, "IsTryingToOpen", opening);
            d.IsTryingToClose = closing;
            animate(d) = animation;
            retryTime(d) = retry;
            attempt(d) = pass;
            if (changed) d.ForceSetDoorColorsRegardlessOfView();
            if (Airlock && failing != seal(d))
            {
                if (failing) d.BeginSealFailureVisual();
                else d.EndSealFailureVisual();
            }
            warning.Apply(d);
            partialOpen(d) = partiallyOpen;
            partialClosed(d) = partiallyClosed;
            d.sliderA.localPosition = new Vector3(a.x, a.y, d.sliderA.localPosition.z);
            d.sliderB.localPosition = new Vector3(b.x, b.y, d.sliderB.localPosition.z);
        }
    }
}
