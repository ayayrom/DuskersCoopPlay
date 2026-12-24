using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;

if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
    throw new PlatformNotSupportedException("Use Windows with the x64 .NET 10 SDK.");
if (!File.Exists("CoopPlay.csproj"))
    throw new DirectoryNotFoundException("Run from the CoopPlay repository root.");
if (args.Length != 0 && args is not ["--client-config", _])
    throw new ArgumentException("For a private local package only, specify --client-config <file>.");
bool privateBuild = args.Length != 0;
if (privateBuild && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
    throw new InvalidOperationException("CI packages must not include a client configuration.");

string version = XDocument.Load("CoopPlay.csproj").Root!.Elements("PropertyGroup").Elements("Version").Single().Value;
if (!Version.TryParse(version, out var parsed) || parsed.Revision != -1 || parsed.Build < 0 || parsed.ToString() != version)
    throw new InvalidDataException("Expected a major.minor.patch version in CoopPlay.csproj.");
string output = Path.GetFullPath(Path.Combine("bin", "Release", privateBuild ? "Private" : "Platforms", version));
string api = Path.GetFullPath("../DuskersAPI/bin/Release/net35");
string archive = $"CoopPlay-{version}-Windows.zip";
var temp = Directory.CreateTempSubdirectory("CoopPlay-package-");
try
{
    string stage = temp.CreateSubdirectory("stage").FullName;
    string helper = Path.Combine(stage, "CoopPlayEOS");
    await Dotnet("build", "CoopPlay.csproj", "-c", "Release", "-p:InstallMod=false");
    await Dotnet("publish", "eos/CoopPlay.EosHost.csproj", "-c", "Release", "-r", "win-x64",
        "--self-contained", "true", "-p:DebugType=None", "-p:Version=" + version, "-o", helper);

    // Stage explicit plugin files and a fresh self-contained helper. Never copy a game profile.
    void Copy(string source, string destination)
    {
        string path = Path.Combine(stage, destination);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(source, path);
    }
    const string plugin = "BepInEx/plugins/CoopPlay/CoopPlay.dll";
    const string library = "BepInEx/plugins/DuskersAPI/DuskersAPI.dll";
    const string patcher = "BepInEx/patchers/DuskersAPI/DuskersAPI.Profiles.dll";
    Copy("bin/Release/net35/CoopPlay.dll", plugin);
    Copy(Path.Combine(api, "DuskersAPI.dll"), library);
    Copy(Path.Combine(api, "patchers/DuskersAPI.Profiles.dll"), patcher);
    Copy("INSTALL.md", "INSTALL.md");
    Copy("COMMANDS.md", "COMMANDS.md");
    if (privateBuild)
    {
        var directory = Directory.CreateDirectory(Path.Combine(stage, "BepInEx/config"));
        var lines = File.ReadAllLines(args[1]);
        var client = new List<string> { "[EOS]" };
        foreach (string key in new[] { "ProductId", "SandboxId", "DeploymentId", "ClientId", "ClientSecret" })
        {
            var values = lines.Where(line => Regex.IsMatch(line, $@"^{key}\s*=\s*\S+\s*$")).ToArray();
            if (values.Length != 1) throw new InvalidDataException("Missing or ambiguous client field " + key);
            client.Add(values[0]);
        }
        File.WriteAllLines(Path.Combine(directory.FullName, "ayayrom.duskers.coopplay.cfg"), client);
    }
    else if (Directory.EnumerateFiles(stage, "*.cfg", SearchOption.AllDirectories).Any())
        throw new InvalidDataException("Unexpected client configuration in the public package.");

    string zip = Path.Combine(temp.FullName, archive);
    ZipFile.CreateFromDirectory(stage, zip);
    string check = Path.Combine(temp.FullName, "check");
    ZipFile.ExtractToDirectory(zip, check);
    foreach (var file in Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories))
    {
        string relative = Path.GetRelativePath(stage, file);
        if (Digest(file) != Digest(Path.Combine(check, relative)))
            throw new InvalidDataException("Archive mismatch in " + relative);
    }
    foreach (var name in new[] { "EOSSDK-Win64-Shipping.dll", "xaudio2_9redist.dll", "CoopPlay.EosHost.exe",
                                 "CoopPlay.EosHost.dll", "coreclr.dll", "hostpolicy.dll" })
        if (!File.Exists(Path.Combine(check, "CoopPlayEOS", name)))
            throw new InvalidDataException("Missing helper dependency " + name);
    string VersionOf(string file) => AssemblyName.GetAssemblyName(Path.Combine(check, file)).Version!.ToString(3);
    if (VersionOf(plugin) != version || VersionOf("CoopPlayEOS/CoopPlay.EosHost.dll") != version ||
        VersionOf(library) != VersionOf(patcher))
        throw new InvalidDataException("Plugin, helper or API version mismatch.");
    await Dotnet("run", "--project", "tests/NetworkTests.csproj", "-c", "Release", "--", "--eos-check", check);
    Directory.CreateDirectory(output);
    File.Copy(zip, Path.Combine(output, archive), true);
    File.WriteAllText(Path.Combine(output, "SHA256SUMS.txt"), $"{Digest(zip)}  {archive}\n");
    Console.WriteLine(Path.Combine(output, archive));
}
finally { temp.Delete(true); }

static string Digest(string path)
{
    using var file = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
}

static async Task Dotnet(params string[] arguments)
{
    var info = new ProcessStartInfo("dotnet")
    {
        UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
        RedirectStandardOutput = true, RedirectStandardError = true
    };
    // Package the API checkout used to build this plugin even if a local install is configured.
    info.Environment.Remove("DUSKERS_API_PATH");
    foreach (string arg in arguments) info.ArgumentList.Add(arg);
    using var process = Process.Start(info)!;
    process.OutputDataReceived += (_, e) => { if (e.Data != null) Console.WriteLine(e.Data); };
    process.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.Error.WriteLine(e.Data); };
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    await process.WaitForExitAsync();
    if (process.ExitCode != 0) throw new InvalidOperationException("Failed dotnet " + arguments[0]);
}
