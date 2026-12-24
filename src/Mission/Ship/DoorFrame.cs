using System;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal struct DoorFrame
    {
        public Vector3 Position;
        public bool Airlock;
        string label;
        bool open, power, welded, dead, disconnected, map, known, explored, hazard;
        bool partiallyOpen, partiallyClosed, failing, opening, closing, disconnecting;
        float animation, retry, stun;
        int pass;
        static readonly AccessTools.FieldRef<Door, bool> Disconnecting = AccessTools.FieldRefAccess<Door, bool>("isDisconnecting");
        static readonly AccessTools.FieldRef<Door, float> animate = AccessTools.FieldRefAccess<Door, float>("timerAnimate");
        static readonly AccessTools.FieldRef<Door, float> retryTime = AccessTools.FieldRefAccess<Door, float>("timerRetry");
        static readonly AccessTools.FieldRef<Door, int> attempt = AccessTools.FieldRefAccess<Door, int>("pryAttemptPass");
        static readonly System.Reflection.FieldInfo blink = AccessTools.Field(typeof(Door), "_blinkManager");
        static readonly System.Reflection.FieldInfo cameraBlink = AccessTools.Field(typeof(Door), "_blinkManagerDroneView");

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

        public static void Write(BinaryWriter w, DoorHandle door)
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
            w.Write(c.isWelded);
            w.Write(d.IsDead);
            w.Write(d.IsDisconnected);
            w.Write(c.onSchematic);
            w.Write(c.hasBeenDiscovered);
            w.Write(c.isExplored);
            w.Write(c.isSurroundedByRadiation);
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
        }

        public static DoorFrame Read(BinaryReader r) => new DoorFrame {
            Position = new Vector3(r.Real(), r.Real(), 0), label = r.GameName(24), Airlock = r.ReadBoolean(),
            failing = r.ReadBoolean(), open = r.ReadBoolean(), power = r.ReadBoolean(), welded = r.ReadBoolean(), dead = r.ReadBoolean(),
            disconnected = r.ReadBoolean(), map = r.ReadBoolean(), known = r.ReadBoolean(), explored = r.ReadBoolean(),
            hazard = r.ReadBoolean(), health = r.Real(), stun = r.Real(0, float.MaxValue),
            disconnecting = r.ReadBoolean(), opening = r.ReadBoolean(), closing = r.ReadBoolean(),
            animation = r.Real(), retry = r.Real(), pass = r.Range(0, 3),
            partiallyOpen = r.ReadBoolean(), partiallyClosed = r.ReadBoolean(),
            a = new Vector3(r.Real(), r.Real(), 0), b = new Vector3(r.Real(), r.Real(), 0)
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
            if (map != c.onSchematic) c.onSchematic = map;
            if (known != c.hasBeenDiscovered) Authority.Set(c, "hasBeenDiscovered", known);
            if (explored != c.isExplored) corridorExplored.SetValue(c, explored);
            c.isSurroundedByRadiation = hazard;
            if (power != d.powered) d.power(power);
            c.isWelded = welded;
            bool changed = d.IsDead != dead || d.IsDisconnected != disconnected || d.CurrentHitPoints != health;
            if (dead != d.IsDead) destroyed.SetValue(d, dead);
            if (disconnected != d.IsDisconnected) Authority.Set(d, "IsDisconnected", disconnected);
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
                    ((ColorBlinkManager)blink.GetValue(d)).Stop();
                    ((ColorBlinkManager)cameraBlink.GetValue(d)).Stop();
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
            partialOpen(d) = partiallyOpen;
            partialClosed(d) = partiallyClosed;
            d.sliderA.localPosition = new Vector3(a.x, a.y, d.sliderA.localPosition.z);
            d.sliderB.localPosition = new Vector3(b.x, b.y, d.sliderB.localPosition.z);
        }
    }
}
