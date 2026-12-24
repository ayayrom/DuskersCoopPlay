using System;
using System.IO;

namespace CoopPlay
{
    // A release carries one complete game client beside its helper. Both
    // players use the same deployment, even after upgrading from an old profile.
    internal static class EosConfig
    {
        internal const string DirectoryName = "CoopPlayEOS";
        internal const string FileName = "game-client.ini";
        internal static readonly string[] Keys = { "ProductId", "SandboxId", "DeploymentId", "ClientId", "ClientSecret" };

        internal static string BundledPath(string root) => Path.Combine(Path.Combine(root, DirectoryName), FileName);

        internal static string[] Load(string root, Func<string, string> setting)
        {
            if (root != null && File.Exists(BundledPath(root)))
            {
                try { return Parse(File.ReadAllText(BundledPath(root))); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException)
                {
                    throw new IOException("Damaged online files. Reinstall the CoopPlayEOS folder from the Windows ZIP.");
                }
            }

            // Unpackaged developer builds and the legacy native bridge can
            // still use BepInEx. Never mix fields from different deployments.
            return Array.ConvertAll(Keys, key => {
                string value = setting(key);
                if (string.IsNullOrEmpty(value) || value.Trim().Length == 0)
                    throw new IOException("Online files missing. Extract the entire CoopPlayEOS folder beside Duskers.exe.");
                return value.Trim();
            });
        }

        // Shared with the packager. Only these five fields from [EOS] can
        // reach the archive. Never echo a credential or an input line on error.
        internal static string[] Parse(string text)
        {
            var values = new string[Keys.Length];
            bool inSection = false, seen = false;
            using (var reader = new StringReader(text))
            {
                while (reader.ReadLine() is string raw)
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    if (line[0] == '[')
                    {
                        inSection = line == "[EOS]";
                        if (inSection && seen) throw new InvalidDataException("Duplicate [EOS] section.");
                        seen |= inSection;
                        continue;
                    }
                    if (!inSection) continue;
                    int separator = line.IndexOf('=');
                    int index = separator < 1 ? -1 : Array.IndexOf(Keys, line.Substring(0, separator).Trim());
                    if (index < 0) throw new InvalidDataException("Unexpected field in [EOS].");
                    if (values[index] != null) throw new InvalidDataException("Duplicate EOS field " + Keys[index]);
                    string token = line.Substring(separator + 1).Trim();
                    if (token.Length < 16 || token.Length > 256 || token == new string(token[0], token.Length) ||
                        Array.Exists(token.ToCharArray(), c => c <= ' ' || c > '~' || c == '#' || c == ';'))
                        throw new InvalidDataException("Invalid EOS field " + Keys[index]);
                    values[index] = token;
                }
            }
            for (int i = 0; i < values.Length; i++)
                if (values[i] == null) throw new InvalidDataException("Missing EOS field " + Keys[i]);
            return values;
        }
    }
}
