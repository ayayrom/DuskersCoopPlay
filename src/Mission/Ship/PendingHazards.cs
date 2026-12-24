using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace CoopPlay
{
    // Checkpoints own event state. Only send display labels visible to the crew.
    internal static class PendingHazards
    {
        static readonly FieldInfo groups = AccessTools.Field(typeof(AsteroidEvent), "asteroidGroupList");
        static readonly FieldInfo seals = AccessTools.Field(typeof(AirlockSealFailEvent), "processingAirlocks");

        static T Get<T>(object item, string property) =>
            (T)AccessTools.Property(item.GetType(), property).GetValue(item, null);

        internal static void Describe(BaseGameEvent e, List<ActiveHazard> warnings, float now)
        {
            if (!(e is AsteroidEvent || e is AirlockSealFailEvent)) return;
            bool impact = e is AsteroidEvent;
            var list = (IList)(impact ? groups : seals).GetValue(e);
            if (list == null) return;
            foreach (var entry in list)
            {
                var corridor = Get<Corridor>(entry, impact ? "dockedCorridor" : "airlock");
                float remaining = Get<float>(entry, impact ? "timerIncomming" : "timerToBreak");
                if (impact)
                {
                    var rooms = Get<List<Room>>(entry, "potRoomList");
                    var odds = Get<List<float>>(entry, "potPerList");
                    var names = new List<string>();
                    for (int i = 0; i < rooms.Count; i++)
                    {
                        var room = rooms[i];
                        if (room == null || room.boardingVessel && BoardingShip.Instance.CurrentAirlock != corridor) continue;
                        names.Add(room.LabelSimple + " " + odds[i].ToString("P0"));
                    }
                    warnings.Add(new ActiveHazard { Kind = Danger.Asteroid,
                        Location = string.Join(", ", names.ToArray()), Until = now + remaining });
                }
                else
                {
                    bool breaking = Get<bool>(entry, "isBreaking");
                    if (!breaking) continue;
                    var door = corridor?.door;
                    warnings.Add(new ActiveHazard { Kind = Danger.Seal,
                        Location = door != null && door.onSchematic ? door.LabelSimple : "unknown", Until = now + remaining });
                }
            }
        }
    }
}
