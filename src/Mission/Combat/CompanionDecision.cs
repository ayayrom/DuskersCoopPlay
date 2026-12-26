using System.IO;
using System.Reflection;
using Duskers.EnemyStates;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // The companion has its own patrol and pursuit states. Restore its chosen
    // destination and timers after state entry, which otherwise rerolls them.
    internal struct CompanionDecision
    {
        static FieldInfo[] Fields<T>(params string[] names) =>
            System.Array.ConvertAll(names, name => AccessTools.Field(typeof(T), name));

        static readonly FieldInfo[] patrol = Fields<StateDbfPatrolIdle>("_checkForSniffTimer");
        static readonly FieldInfo[] sniff = Fields<StateDbfSniffAround>("_holdPositionTimer");
        static readonly FieldInfo[] combat = Fields<StateDbfCombat>("_targetSwapTimer", "_targetForgetTimer");
        static readonly FieldInfo[] approach = Fields<StateDbfCombatApproach>("_growlCheckTimer", "_pantCheckTimer");
        static readonly FieldInfo[] avoid = Fields<StateDbfCombatAvoid>("_backupTimer");
        static readonly FieldInfo[] idle = Fields<StateDbfCombatIdle>("_idleTimer", "_lookAtTimer", "_barkCheckTimer",
            "_wagCheckTimer", "_pantCheckTimer", "_lungeTime");
        static readonly FieldInfo[] lunge = Fields<StateDbfLunge>("_lungeDoneTimer");

        internal static FieldInfo[] Clocks(string name)
        {
            switch (name)
            {
                case "DbfPatrolIdle": return patrol;
                case "DbfSniffAround": return sniff;
                case "DbfCombat": return combat;
                case "DbfCombatApproach": return approach;
                case "DbfCombatAvoid": return avoid;
                case "DbfCombatIdle": return idle;
                case "DbfCombatLunge": return lunge;
                default: return null;
            }
        }

        static readonly FieldInfo sniffTarget = AccessTools.Field(typeof(StateDbfSniffAround), "_moveToPosition");
        static readonly FieldInfo runTarget = AccessTools.Field(typeof(StateDbfRunToSpot), "_moveToPosition");
        static readonly FieldInfo sniffClose = AccessTools.Field(typeof(StateDbfSniffAround), "_closestWeCanGet");
        static readonly FieldInfo runClose = AccessTools.Field(typeof(StateDbfRunToSpot), "_closestWeCanGet");
        static readonly FieldInfo face = AccessTools.Field(typeof(StateDbfCombatIdle), "_rotateToFace");
        static readonly FieldInfo redirect = AccessTools.Field(typeof(StateDbfCombatApproach), "_canOverride");

        static FieldInfo Flag(string name)
        {
            switch (name)
            {
                case "DbfSniffAround": return sniffClose;
                case "DbfRunToSpot": return runClose;
                case "DbfCombatIdle": return face;
                case "DbfCombatApproach": return redirect;
                default: return null;
            }
        }

        static FieldInfo Point(string name) => name == "DbfSniffAround" ? sniffTarget :
            name == "DbfRunToSpot" ? runTarget : null;

        Vector3 target;
        FieldInfo flag;
        bool value;

        internal static void Write(BinaryWriter w, IState state)
        {
            var field = Flag(state.StateId);
            if (field == null) return;
            w.Write((bool)field.GetValue(state));
            if (!(Point(state.StateId)?.GetValue(state) is Vector3 position)) return;
            w.Write(position.x);
            w.Write(position.y);
            w.Write(position.z);
        }

        internal void Read(BinaryReader r, string name)
        {
            flag = Flag(name);
            if (flag == null) return;
            value = r.ReadBoolean();
            if (Point(name) != null) target = new Vector3(r.Real(), r.Real(), r.Real());
        }

        internal void Apply(IState state)
        {
            if (flag == null || !flag.DeclaringType.IsInstanceOfType(state)) return;
            flag.SetValue(state, value);
            Point(state.StateId)?.SetValue(state, target);
        }

        internal static bool IsAction(string name) => name == "DbfCombatApproach" || name == "DbfCombatAvoid" ||
            name == "DbfCombatIdle" || name == "DbfCombatLunge" || name == "DbfRunToSpot";

        internal IState Restore(DbfBrain friend, string name, ICombatTarget actor, bool nested)
        {
            if (friend == null) return null;
            if (nested && name == "DbfPatrolIdle") return friend.StateDbfPatrolIdle;
            if (nested && name == "DbfSniffAround") return friend.StateDbfSniffAround;
            if (actor == null || actor.ObjectCollider == null) return null;
            if (!nested && name == "DbfCombat")
            {
                friend.StateDbfCombat.Initialize(actor);
                return friend.StateDbfCombat;
            }
            if (!nested) return null;
            switch (name)
            {
                case "DbfCombatApproach": friend.StateDbfCombatApproach.Initialize(actor); return friend.StateDbfCombatApproach;
                case "DbfCombatAvoid": friend.StateDbfCombatAvoid.Initialize(actor); return friend.StateDbfCombatAvoid;
                case "DbfCombatIdle": friend.StateDbfCombatIdle.Initialize(actor); return friend.StateDbfCombatIdle;
                case "DbfCombatLunge": friend.StateDbfLunge.Initialize(actor); return friend.StateDbfLunge;
                case "DbfRunToSpot": friend.StateDbfRunToSpot.Initialize(target, actor); return friend.StateDbfRunToSpot;
                default: return null;
            }
        }
    }
}
