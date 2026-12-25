using System;
using System.Collections.Generic;

namespace CoopPlay
{
    // Vanilla keeps these settings across universe resets. Each co-op universe
    // has its own profile, so combine only the host's prior upgrade progress
    // before GalaxyMapManager.RandomlyChoosePlayerUpgrades runs.
    internal static class UpgradeHistory
    {
        internal static void Inherit()
        {
            var known = GlobalSettings.DiscoveredUpgrades;
            var exploring = GlobalSettings.DiscoveredUpgrades_Exploring;
            int initialKnown = known.Count, initialExploring = exploring.Count;
            foreach (var settings in CampaignSlot.HostedSettings())
            foreach (var line in settings)
            {
                int split = line.IndexOf('=');
                if (split <= 0) continue;
                string key = line.Substring(0, split);
                switch (key)
                {
                    case "AREASENSOR_USED":
                    case "STEALTH_USED":
                    case "INTERFACE_USED":
                        if (bool.TryParse(line.Substring(split + 1), out bool used) && used && !GameSaveFile.Get(key, false))
                            GameSaveFile.Save(key, true);
                        break;
                    case "DiscoveredUpgrades":
                        Merge(known, line.Substring(split + 1));
                        break;
                    case "DiscoveredUpgradesExploring":
                        Merge(exploring, line.Substring(split + 1));
                        break;
                }
            }
            if (known.Count != initialKnown) GameSaveFile.SaveDiscoveredUpgradesList(known);
            if (exploring.Count != initialExploring) GameSaveFile.SaveDiscoveredUpgradesExploringList(exploring);
        }

        static void Merge(List<DroneUpgradeType> pool, string values)
        {
            foreach (var name in values.Split(','))
            {
                if (!Enum.IsDefined(typeof(DroneUpgradeType), name)) continue;
                var type = (DroneUpgradeType)Enum.Parse(typeof(DroneUpgradeType), name);
                if (type != DroneUpgradeType.Undefined && type != DroneUpgradeType.NumberOfUpgrades &&
                    !pool.Contains(type)) pool.Add(type);
            }
        }
    }
}
