using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Xml.Linq;
using CoopPlay;

if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
    throw new PlatformNotSupportedException("Use Windows with the x64 .NET 10 SDK.");
if (!File.Exists("CoopPlay.csproj"))
    throw new DirectoryNotFoundException("Run from the CoopPlay repository root.");
if (args is not ["--public-game-client" or "--client-config", var clientFile])
    return Fail("Supply --public-game-client <file> for release or --client-config <file> for a private build.");
bool privateBuild = args[0] == "--client-config";
if (privateBuild && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
    return Fail("Only a designated public game client can be used for CI releases.");
string[] client;
try { client = EosConfig.Parse(File.ReadAllText(clientFile)); }
catch (InvalidDataException error) { return Fail(error.Message); }
catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
{
    return Fail("EOS game client file not found. Pass the path to an existing INI file. " +
        "Relative paths start at the CoopPlay repository root. See native/README.md for the [EOS] template.");
}
catch (UnauthorizedAccessException)
{
    return Fail("Access denied to the EOS game client file. Check that the path names a readable file.");
}
catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
{
    return Fail("Cannot read the EOS game client file. Check the path and whether another program has locked the file.");
}

var properties = XDocument.Load("CoopPlay.csproj").Root!.Elements("PropertyGroup");
string version = properties.Elements("Version").Single().Value;
var minimumApi = Version.Parse(properties.Elements("MinimumDuskersApiVersion").Single().Value);
if (!Version.TryParse(version, out var parsed) || parsed.Revision != -1 || parsed.Build < 0 || parsed.ToString() != version)
    throw new InvalidDataException("Expected a major.minor.patch version in CoopPlay.csproj.");
string output = Path.GetFullPath(Path.Combine("bin", "Release", privateBuild ? "Private" : "Platforms", version));
string api = Path.GetFullPath("../DuskersAPI/bin/Release/net35");
string archive = $"CoopPlay-{version}-Windows.zip";
var temp = Directory.CreateTempSubdirectory("CoopPlay-package-");
try
{
    string stage = temp.CreateSubdirectory("stage").FullName;
    string helper = Path.Combine(stage, EosConfig.DirectoryName);
    // Always build the sibling API checkout, even when a local DLL is configured.
    await Dotnet("build", "CoopPlay.csproj", "-c", "Release", "-p:InstallMod=false", "-p:DuskersApiPath=");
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
    if (Directory.EnumerateFiles(stage, "*.cfg", SearchOption.AllDirectories).Any())
        throw new InvalidDataException("Unexpected profile configuration in the package.");
    using (var writer = File.CreateText(EosConfig.BundledPath(stage)))
    {
        writer.WriteLine("[EOS]");
        for (int i = 0; i < client.Length; i++)
            writer.WriteLine($"{EosConfig.Keys[i]} = {client[i]}");
    }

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
        if (!File.Exists(Path.Combine(check, EosConfig.DirectoryName, name)))
            throw new InvalidDataException("Missing helper dependency " + name);
    if (!EosConfig.Load(check, _ => throw new InvalidDataException("Missing bundled game client.")).SequenceEqual(client))
        throw new InvalidDataException("Packaged EOS game client does not match the release input.");
    string VersionOf(string file) => AssemblyName.GetAssemblyName(Path.Combine(check, file)).Version!.ToString(3);
    if (VersionOf(plugin) != version || VersionOf("CoopPlayEOS/CoopPlay.EosHost.dll") != version ||
        VersionOf(library) != VersionOf(patcher))
        throw new InvalidDataException("Plugin, helper or API version mismatch.");
    if (Version.Parse(VersionOf(library)) < minimumApi)
        throw new InvalidDataException($"CoopPlay requires DuskersAPI {minimumApi} or newer.");
    await Dotnet("run", "--project", "tests/NetworkTests.csproj", "-c", "Release", "--", "--eos-check", check);
    Directory.CreateDirectory(output);
    File.Copy(zip, Path.Combine(output, archive), true);
    File.WriteAllText(Path.Combine(output, "SHA256SUMS.txt"), $"{Digest(zip)}  {archive}\n");
    Console.WriteLine(Path.Combine(output, archive));
}
finally { temp.Delete(true); }
return 0;

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}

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
    foreach (string arg in arguments) info.ArgumentList.Add(arg);
    using var process = Process.Start(info)!;
    process.OutputDataReceived += (_, e) => { if (e.Data != null) Console.WriteLine(e.Data); };
    process.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.Error.WriteLine(e.Data); };
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    await process.WaitForExitAsync();
    if (process.ExitCode != 0) throw new InvalidOperationException("Failed dotnet " + arguments[0]);
}
