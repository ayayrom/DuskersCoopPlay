using System.IO;
using DifficultyValues = DungeonConfigurationManager.DifficultyValues;

namespace CoopPlay
{
    // The seed describes the original derelict. A fleet can now own it,
    // and its old hull can be at the same berth with different capacities.
    internal sealed class ShipHull
    {
        const string GeneratedScene = "DungeonScene_Generated_Pro";
        internal string Model, Variant;
        string savedThreats;
        int number, fuel, slots, art, age;
        internal bool HasSlotList;
        ShipUpgradeType fixedUpgrade;
        HullIntegrity integrity;
        float difficulty, minimum, maximum;
        // Duskers moves the mission assignments along with the hull between
        // the galaxy and the player's universe save on each commandeer.
        static readonly string[] assignments = ObjectiveTargets.Fields;
        int[] markers;
        int configurationSeed, dungeonSeed, openingIndex;
        DifficultyValues risks;
        bool owned, hideCount, generated, designed, openingLayout;

        internal static void Write(BinaryWriter w, DungeonInfo ship)
        {
            w.Text(ship.Definition.Key.name);
            w.Text(ship.Definition.Value?.name);
            w.Write(ship.Id);
            w.Write(Setting(ship, "MAX_PFUEL"));
            w.Write(Setting(ship, "SLOTS"));
            w.Text(SavedThreats(ship));
            w.Write(ship.slotList != null);
            w.Write(ship.BackgroundImageID);
            w.Write(ship.Age);
            w.Write((int)ship.FixedShipUpgradeType);
            w.Write((int)ship.HullIntegrity);
            w.Write(ship.DifficultyFactor);
            w.Write(ship.OriginalDifficultyMin);
            w.Write(ship.OriginalDifficultyMax);
            w.Write(ship.WasPlayerOwned);
            w.Write(ship.HideDisplayCount);
            w.Write(ship.SceneName == GeneratedScene);
            w.Write(ship.IsDesignedShip);
            w.Write(ship.EarlyPlayProperties != null);
            w.Write(Setting(ship, "SEED_C"));
            w.Write(Setting(ship, "SEED_D"));
            w.Write(Setting(ship, "EPIDX"));
            foreach (var key in assignments) w.Write(Setting(ship, key));
            var values = ship.CalculatedDifficultyValues;
            w.Write(values != null);
            if (values == null) return;
            w.Write(values.InfestationTypeValue);
            w.Write(values.EnemyRatioValue);
            w.Write(values.HullIntegrityValue);
            w.Write(values.TransporterValue);
            w.Write(values.AsteroidValue);
            w.Write(values.EventDoorValue);
            w.Write(values.EventCloseValue);
            w.Write(values.EventSwarmChewValue);
            w.Write(values.VentValue);
        }

        internal static ShipHull Read(BinaryReader r) => new ShipHull {
            Model = r.GameName(), Variant = r.GameName(), number = r.Range(0), fuel = r.Range(-1),
            slots = r.Range(-1, 32), savedThreats = ReadThreats(r), HasSlotList = r.ReadBoolean(),
            art = r.Range(-1), age = r.ReadInt32(),
            fixedUpgrade = r.Kind<ShipUpgradeType>(),
            integrity = r.Kind<HullIntegrity>(), difficulty = r.Real(), minimum = r.Real(), maximum = r.Real(),
            owned = r.ReadBoolean(), hideCount = r.ReadBoolean(), generated = r.ReadBoolean(),
            designed = r.ReadBoolean(), openingLayout = r.ReadBoolean(),
            configurationSeed = r.ReadInt32(), dungeonSeed = r.ReadInt32(),
            openingIndex = r.Range(-1, 63),
            markers = System.Array.ConvertAll(assignments, _ => r.Range(-1, 64)),
            risks = !r.ReadBoolean() ? null : new DifficultyValues {
                InfestationTypeValue = r.Real(), EnemyRatioValue = r.Real(), HullIntegrityValue = r.Real(),
                TransporterValue = r.Real(), AsteroidValue = r.Real(), EventDoorValue = r.Real(),
                EventCloseValue = r.Real(), EventSwarmChewValue = r.Real(), VentValue = r.Real()
            }
        };

        static int Setting(DungeonInfo ship, string key) => ship.Parent == null ?
            UniverseSaveFile.Get(ship.GroupKey, key, -1) : GalaxySaveFile.Get(ship.GroupKey, key, -1);

        static string SavedThreats(DungeonInfo ship) => ship.Parent == null ?
            UniverseSaveFile.Get(ship.GroupKey, "ITYPE", "") : GalaxySaveFile.Get(ship.GroupKey, "ITYPE", "");

        internal static string ReadThreats(BinaryReader r)
        {
            string value = r.Text();
            if (value.Length > 0)
                foreach (string name in value.Split(','))
                    if (!System.Enum.IsDefined(typeof(ShipInfestationType), name))
                        throw new InvalidDataException("Unknown saved infestation.");
            return value;
        }

        static void Set(DungeonInfo ship, string key, int value)
        {
            if (Setting(ship, key) == value) return;
            if (ship.Parent == null)
            {
                if (value == -1) UniverseSaveFile.Clear(ship.GroupKey, key);
                else UniverseSaveFile.Save(ship.GroupKey, key, value);
            }
            else if (value == -1) GalaxySaveFile.Clear(ship.GroupKey, key);
            else GalaxySaveFile.Save(ship.GroupKey, key, value);
        }

        // A swap keeps the berth's current difficulty rolls. Reopening it
        // recalculates them using the replacement hull's saved seeds and
        // limits. The weighted difficulty alone cannot reconstruct either.
        internal void ApplyGeneration(DungeonInfo ship)
        {
            // A captured hull can have an empty live list while its original
            // threats travel with the save through further swaps and reloads.
            if (SavedThreats(ship) != savedThreats)
            {
                if (ship.Parent == null)
                {
                    if (savedThreats.Length == 0) UniverseSaveFile.Clear(ship.GroupKey, "ITYPE");
                    else UniverseSaveFile.Save(ship.GroupKey, "ITYPE", savedThreats);
                }
                else if (savedThreats.Length == 0) GalaxySaveFile.Clear(ship.GroupKey, "ITYPE");
                else GalaxySaveFile.Save(ship.GroupKey, "ITYPE", savedThreats);
            }
            Set(ship, "MAX_PFUEL", fuel);
            Set(ship, "SLOTS", slots);
            Set(ship, "SEED_C", configurationSeed);
            Set(ship, "SEED_D", dungeonSeed);
            if (openingIndex >= 0)
            {
                var opening = DungeonConfigurationManager.GetEarlyPlayDifficultyValues();
                if (openingIndex >= opening.Length)
                    throw new InvalidDataException("Unknown opening ship.");
                if (ship.Parent == null) UniverseSaveFile.Save(ship.GroupKey, "SD", true);
                if (openingLayout && ship.EarlyPlayProperties?.DesignedShipFile != opening[openingIndex].DesignedShipFile)
                    ship.SetEarlyPlayProperties(opening[openingIndex]);
            }
            // A player who missed a takeover still has the original ship's
            // tiles on the berth. They belong to the new player ship.
            if (!openingLayout && ship.EarlyPlayProperties != null)
            {
                Authority.Set(ship, nameof(DungeonInfo.EarlyPlayProperties), null);
                Authority.Set(ship, nameof(DungeonInfo.designedBoardObjects), null);
                ship.designedShipTileData = null;
                ship.metaDataList = null;
            }
            ship.IsDesignedShip = designed;
            if (ship.Age != age) Authority.Set(ship, nameof(DungeonInfo.Age), age);
            Set(ship, "EPIDX", openingIndex);
            for (int i = 0; i < assignments.Length; i++) Set(ship, assignments[i], markers[i]);
            ship.CalculatedDifficultyValues = risks;
        }

        internal void Apply(DungeonInfo ship)
        {
            var definition = DungeonConfigurationManager.DungeonHelper.GetDungeonDefinition(
                DungeonTypeEnum.Derelict, Model, Variant);
            if (definition.Key == null) throw new InvalidDataException("Unknown ship model.");
            ship.Definition = definition;
            if (ship.Id != number) ship.Id = number;
            if (ship.BackgroundImageID != art) ship.BackgroundImageID = art;
            if (ship.FixedShipUpgradeType != fixedUpgrade) ship.FixedShipUpgradeType = fixedUpgrade;
            ship.HullIntegrity = integrity;
            ship.UpdateCommonDifficultyValues(difficulty);
            if (ship.OriginalDifficultyMin != minimum) ship.OriginalDifficultyMin = minimum;
            if (ship.OriginalDifficultyMax != maximum) ship.OriginalDifficultyMax = maximum;
            ApplyGeneration(ship);
            ship.WasPlayerOwned = owned;
            ship.HideDisplayCount = hideCount;
            // Only swap the native generated scene and the empty player
            // hull. Never load an arbitrary scene name from the network.
            if (string.IsNullOrEmpty(ship.SceneName) || ship.SceneName == GeneratedScene)
                ship.SceneName = generated ? GeneratedScene : null;
        }
    }
}
