using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    internal struct SensorFrame
    {
        static FieldInfo Field(string name) => AccessTools.Field(typeof(AreaSensorVisual), name);
        static readonly FieldInfo count = Field("_enabledReferenceCount");
        static readonly FieldInfo restricted = Field("distanceRestriction");
        static readonly FieldInfo distance = Field("distance");
        static readonly FieldInfo origin = Field("distanceOriginPoint");
        static readonly FieldInfo detected = Field("_enemiesDetected");
        static readonly FieldInfo last = Field("lastKnownState");
        static readonly FieldInfo horizontal = Field("_horizontalLineMat");
        static readonly FieldInfo vertical = Field("_verticalLineMat");
        static readonly FieldInfo dx = Field("_horizontalLineVelocity");
        static readonly FieldInfo dy = Field("_verticalLineVelocity");
        static readonly FieldInfo fastX = Field("_horizontalFastSpeed");
        static readonly FieldInfo fastY = Field("_verticalFastSpeed");

        MotionReading reading;
        int references;
        bool limited;
        float radius;
        Vector3 center;

        internal static void Write(BinaryWriter w, RoomHandle room)
        {
            var sensor = room.Native.AreaSensorVisual;
            var reading = room.Motion;
            w.Write((int)reading);
            if (reading == MotionReading.Inactive) return;
            w.Write((int)count.GetValue(sensor));
            bool limited = (bool)restricted.GetValue(sensor);
            w.Write(limited);
            if (!limited) return;
            w.Write((float)distance.GetValue(sensor));
            var point = (Vector3)origin.GetValue(sensor);
            w.Write(point.x);
            w.Write(point.y);
            w.Write(point.z);
        }

        internal static SensorFrame Read(BinaryReader r)
        {
            var state = new SensorFrame { reading = r.Kind<MotionReading>() };
            if (state.reading == MotionReading.Inactive) return state;
            state.references = r.Range(1, 4096);
            state.limited = r.ReadBoolean();
            if (state.limited)
            {
                state.radius = r.Real(0);
                state.center = new Vector3(r.Real(), r.Real(), r.Real());
            }
            return state;
        }

        internal void Apply(RoomHandle room)
        {
            var sensor = room.Native.AreaSensorVisual;
            if (sensor == null) return;
            if (room.Motion != reading)
            {
                if (sensor.IsEnabled) sensor.ForceDisableRegardlessOfReferenceCount();
                if (reading == MotionReading.Inactive) return;
                sensor.Enable(reading == MotionReading.Inconclusive);
                if (reading == MotionReading.Detected)
                {
                    detected.SetValue(sensor, true);
                    last.SetValue(sensor, 1);
                    var color = GraphicalOptions.ColorBlindMode ? sensor.ColorBlindActivatedColor : sensor.ActivatedColor;
                    ((Material)horizontal.GetValue(sensor)).color = color;
                    ((Material)vertical.GetValue(sensor)).color = color;
                    dx.SetValue(sensor, Mathf.Sign((float)dx.GetValue(sensor)) * (float)fastX.GetValue(sensor));
                    dy.SetValue(sensor, Mathf.Sign((float)dy.GetValue(sensor)) * (float)fastY.GetValue(sensor));
                }
            }
            if (reading == MotionReading.Inactive) return;
            // More than one motion upgrade can be watching the same room.
            count.SetValue(sensor, references);
            restricted.SetValue(sensor, limited);
            if (limited)
            {
                distance.SetValue(sensor, radius);
                origin.SetValue(sensor, center);
            }
        }
    }
}
