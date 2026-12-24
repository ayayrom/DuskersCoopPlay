using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using BepInEx.Bootstrap;
using DuskersAPI;

namespace CoopPlay
{
    internal static class PluginManifest
    {
        static string Digest(Stream stream)
        {
            using (stream)
            using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(stream));
        }

        internal static Compatibility Capture()
        {
            var manifest = new Compatibility { Game = Api.GameVersion, Api = Api.Version.ToString() };
            foreach (var pair in Chainloader.PluginInfos)
            {
                var info = pair.Value;
                if (info.Instance == null || info.Instance is Plugin || info.Instance is DuskersAPI.Plugin) continue;
                var contract = Multiplayer.Find(pair.Key);
                if (contract != null)
                {
                    if (contract.Role == MultiplayerRole.Gameplay)
                        manifest.Add(contract.Id, contract.Version.ToString(), Digest(File.OpenRead(info.Location)),
                            contract.ConfigurationHash, false);
                    continue;
                }
                // Preserve the convention used by mods predating DuskersAPI 1.1.
                var type = info.Instance.GetType();
                var declaration = type.GetProperty("CoopPlayCompatibility", BindingFlags.Public | BindingFlags.Static);
                string value = declaration?.PropertyType == typeof(string) ? (string)declaration.GetValue(null, null) : null;
                if (value == "cosmetic" || value == "interface") continue;
                string config = string.IsNullOrEmpty(value) ? "" :
                    Digest(new MemoryStream(Encoding.UTF8.GetBytes(value)));
                manifest.Add(pair.Key, info.Metadata.Version.ToString(), Digest(File.OpenRead(info.Location)), config, false);
            }
            return manifest;
        }
    }
}
