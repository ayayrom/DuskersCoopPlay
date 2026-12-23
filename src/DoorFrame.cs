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
        bool open, power, welded, dead, disconnected, map, known, explored, hazard, docking;
        bool partiallyOpen, partiallyClosed, failing, opening, closing, disconnecting;
        float animation, retry;
        int pass;
        internal static readonly System.Reflection.FieldInfo Disconnecting = AccessTools.Field(typeof(Door), "isDisconnecting");
        static readonly System.Reflection.FieldInfo animate = AccessTools.Field(typeof(Door), "timerAnimate");
        static readonly System.Reflection.FieldInfo retryTime = AccessTools.Field(typeof(Door), "timerRetry");
        static readonly System.Reflection.FieldInfo attempt = AccessTools.Field(typeof(Door), "pryAttemptPass");
        static readonly System.Reflection.FieldInfo blink = AccessTools.Field(typeof(Door), "_blinkManager");
        static readonly System.Reflection.FieldInfo cameraBlink = AccessTools.Field(typeof(Door), "_blinkManagerDroneView");

        internal static bool Failing(Door d, out float delay)
        {
            bool active = (bool)Disconnecting.GetValue(d);
            delay = active ? (float)animate.GetValue(d) : 0;
            return active;
        }
        static readonly System.Reflection.FieldInfo seal = AccessTools.Field(typeof(Door), "isBlinkingAirlockSeal");
        float health;
        Vector3 a, b;
        static readonly System.Reflection.FieldInfo partialOpen = AccessTools.Field(typeof(Door), "isPartiallyOpen");
        static readonly System.Reflection.FieldInfo partialClosed = AccessTools.Field(typeof(Door), "isPartiallyClosed");
        static readonly System.Reflection.FieldInfo hp = AccessTools.Field(typeof(Door), "currentHitPoints");
        static readonly System.Reflection.FieldInfo destroyed = AccessTools.Field(typeof(Door), "isDead");
        static readonly System.Reflection.FieldInfo corridorExplored = AccessTools.Field(typeof(Corridor), "_isExplored");
        static readonly System.Reflection.MethodInfo close = AccessTools.Method(typeof(Door), "CloseDoor");

        public static void Write(BinaryWriter w, DoorHandle door)
        {
            var d = door.Native;
            var c = door.Corridor;
            w.Write(door.Position.x);
            w.Write(door.Position.y);
            w.Text(d.LabelSimple);
            w.Write(door.IsAirlock);
            w.Write(door.IsAirlock && (bool)seal.GetValue(d));
            w.Write(door.State == DoorState.Open);
            w.Write(door.IsPowered);
            w.Write(door.IsWelded);
            w.Write(d.IsDead);
            w.Write(door.IsDisconnected);
            w.Write(c.onSchematic);
            w.Write(c.hasBeenDiscovered);
            w.Write(c.isExplored);
            w.Write(c.isSurroundedByRadiation);
            var ship = BoardingShip.Instance;
            w.Write(door.IsAirlock && ship != null &&
                (ship.IsRedockingShip ? ship.destinationAirlock == c : ship.CurrentAirlock == c));
            w.Write(door.Health);
            w.Write((bool)Disconnecting.GetValue(d));
            w.Write(d.IsTryingToOpen);
            w.Write(d.IsTryingToClose);
            w.Write((float)animate.GetValue(d));
            w.Write((float)retryTime.GetValue(d));
            w.Write((int)attempt.GetValue(d));
            w.Write((bool)partialOpen.GetValue(d));
            w.Write((bool)partialClosed.GetValue(d));
            w.Write(d.sliderA.localPosition.x);
            w.Write(d.sliderA.localPosition.y);
            w.Write(d.sliderB.localPosition.x);
            w.Write(d.sliderB.localPosition.y);
        }

        public static DoorFrame Read(BinaryReader r) => new DoorFrame {
            Position = new Vector3(r.Real(), r.Real(), 0), label = r.GameName(24), Airlock = r.ReadBoolean(),
            failing = r.ReadBoolean(), open = r.ReadBoolean(), power = r.ReadBoolean(), welded = r.ReadBoolean(), dead = r.ReadBoolean(),
            disconnected = r.ReadBoolean(), map = r.ReadBoolean(), known = r.ReadBoolean(), explored = r.ReadBoolean(),
            hazard = r.ReadBoolean(), docking = r.ReadBoolean(), health = r.Real(),
            disconnecting = r.ReadBoolean(), opening = r.ReadBoolean(), closing = r.ReadBoolean(),
            animation = r.Real(), retry = r.Real(), pass = r.Range(0, 3),
            partiallyOpen = r.ReadBoolean(), partiallyClosed = r.ReadBoolean(),
            a = new Vector3(r.Real(), r.Real(), 0), b = new Vector3(r.Real(), r.Real(), 0)
        };

        public bool Matches(DoorHandle door) => door.Native.IsDead == dead && door.IsWelded == welded &&
            door.IsDisconnected == disconnected && Mathf.Abs(door.Health - health) < 0.1f;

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
            if (open && d.state != DoorState.Open) d.open(false, false);
            if (!open && d.state != DoorState.Closed) close.Invoke(d, null);
            if (disconnecting != (bool)Disconnecting.GetValue(d))
            {
                if (disconnecting) d.DisconnectDoor();
                else
                {
                    Disconnecting.SetValue(d, false);
                    ((ColorBlinkManager)blink.GetValue(d)).Stop();
                    ((ColorBlinkManager)cameraBlink.GetValue(d)).Stop();
                    changed = true;
                }
            }
            if (opening != d.IsTryingToOpen) Authority.Set(d, "IsTryingToOpen", opening);
            d.IsTryingToClose = closing;
            animate.SetValue(d, animation);
            retryTime.SetValue(d, retry);
            attempt.SetValue(d, pass);
            if (changed) d.ForceSetDoorColorsRegardlessOfView();
            if (Airlock && failing != (bool)seal.GetValue(d))
            {
                if (failing) d.BeginSealFailureVisual();
                else d.EndSealFailureVisual();
            }
            if (partiallyOpen != (bool)partialOpen.GetValue(d)) partialOpen.SetValue(d, partiallyOpen);
            if (partiallyClosed != (bool)partialClosed.GetValue(d)) partialClosed.SetValue(d, partiallyClosed);
            d.sliderA.localPosition = new Vector3(a.x, a.y, d.sliderA.localPosition.z);
            d.sliderB.localPosition = new Vector3(b.x, b.y, d.sliderB.localPosition.z);
            if (Airlock && docking && !door.IsDocked && BoardingShip.Instance != null && !BoardingShip.Instance.IsRedockingShip)
                BoardingShip.Instance.Dock(c);
        }
    }
}
