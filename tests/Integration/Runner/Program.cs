using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;

string Setting(string name) => Path.GetFullPath(Assembly.GetExecutingAssembly()
    .GetCustomAttributes<AssemblyMetadataAttribute>().Single(m => m.Key == name).Value!);
string game = Setting("Game");
string current = Path.Combine(AppContext.BaseDirectory, "validation");
string previous = args.Contains("--resume") ? Environment.GetEnvironmentVariable("COOP_TEST_SAVE_BUILD") : null;
string[] assemblies = { "DuskersAPI.dll", "CoopPlay.dll", "CoopPlayVerification.dll" };
if (!string.IsNullOrEmpty(previous))
{
    foreach (string file in assemblies)
        if (!File.Exists(Path.Combine(previous, file)))
        {
            Console.Error.WriteLine("COOP_TEST_SAVE_BUILD is missing " + file);
            Environment.ExitCode = 1;
            return;
        }
    var version = AssemblyName.GetAssemblyName(Path.Combine(previous, "CoopPlay.dll")).Version;
    Console.WriteLine($"Creating save with CoopPlay {version}");
}
else previous = null;
var launch = GameLaunch.Detect(game, false);
if (args.Contains("--test-relay") && args.Contains("--impaired"))
    throw new ArgumentException("The impaired connection scenario uses a LAN proxy.");
int count = args.Contains("--four") || args.Contains("--queue") ? 4 : 2;
using var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
int port = ((IPEndPoint)listener.LocalEndpoint).Port;
listener.Stop();
var work = Directory.CreateDirectory(Setting("Work"));
string run = Path.Combine(work.FullName, Guid.NewGuid().ToString("N"));
Console.WriteLine($"Running {count} isolated players in {run}");

void InstallProbe(string copy, string build)
{
    string plugins = Directory.CreateDirectory(Path.Combine(copy, "BepInEx", "plugins")).FullName;
    foreach (string file in assemblies)
        File.Copy(Path.Combine(build, file), Path.Combine(plugins, file), true);

    // Older save fixtures predate the profile patcher. Only use their own copy.
    const string patcher = "DuskersAPI.Profiles.dll";
    string source = Path.Combine(build, patcher);
    if (build != current && !File.Exists(source)) return;
    if (AssemblyName.GetAssemblyName(source).Version != AssemblyName.GetAssemblyName(Path.Combine(build, "DuskersAPI.dll")).Version)
        throw new InvalidDataException("The profile patcher must match the test API.");
    string target = Directory.CreateDirectory(Path.Combine(copy, "BepInEx", "patchers", "DuskersAPI")).FullName;
    File.Copy(source, Path.Combine(target, patcher), true);
}

bool testAliases = args.Contains("--aliases") || args.Contains("--security") || args.Contains("--offline") || args.Contains("--resume");
string VanillaAliases(string root, bool resumed = false) =>
    $"vanilla{Path.GetFileName(root)}=info\nsharedcheck=info\ncheckstatus=status\n" +
    (resumed ? "updated=time\n" : "updated=info\n") +
    (args.Contains("--offline") ? "begin=status\n" : "begin=open a1;navigate 1 2 a1; generator 2; status\n") +
    "end=navigate 1 2 3 4 r1\ndrag=navigate $x $r; tow $x; navigate $x r1; tow $x\n" +
    "st=open $d; close $d; stealth\nga=navigate 1 $r; gather all\n" +
    "int=navigate $x $r; interface\ndef=defense\ngen=navigate 2 $r; generator 2;\n" +
    "sw=swap\nsee=navigate $x $r; motion $x\n" +
    "roundtrip=navigate $x r1; navigate $x $r; gather $x list\n";

void Prepare(string scratch)
{
    string copy = Path.Combine(scratch, "game");
    string profile = Path.Combine(scratch, "Duskers");
    Directory.CreateDirectory(profile);
    File.WriteAllText(Path.Combine(profile, "gamesave.txt"), "sentinel");
    if (testAliases)
        File.WriteAllText(Path.Combine(profile, "alias.txt"), VanillaAliases(scratch));
    if (args.Contains("--aliases") || args.Contains("--offline") && Path.GetFileName(scratch) == "player0")
    {
        var modded = Directory.CreateDirectory(profile + "-Modded");
        File.WriteAllText(Path.Combine(modded.FullName, "alias.txt"),
            "begin=open a1;navigate 1 2 a1; generator 2; status\nend=navigate 1 2 3 4 r1\n" +
            (args.Contains("--aliases") ? $"modded{Path.GetFileName(scratch)}=status\nsharedcheck=time\n" : ""));
    }

    void Copy(string relative)
    {
        string from = Path.Combine(game, relative);
        string to = Path.Combine(copy, relative);
        if (File.GetAttributes(from).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Unexpected link in game fixture " + from);
        if (Directory.Exists(from))
        {
            Directory.CreateDirectory(to);
            foreach (string item in Directory.EnumerateFileSystemEntries(from))
                Copy(Path.Combine(relative, Path.GetFileName(item)));
        }
        else File.Copy(from, to);
    }

    if (launch.Host != GameHost.MacOS) Copy(launch.DataDirectory(game));
    Copy(Path.Combine("BepInEx", "core"));
    launch.CopyLauncher(copy, Copy);
    string config = Directory.CreateDirectory(Path.Combine(copy, "BepInEx", "config")).FullName;
    File.WriteAllText(Path.Combine(config, "BepInEx.cfg"),
        "[Preloader.Entrypoint]\nAssembly = UnityEngine.dll\nType = MonoBehaviour\nMethod = .cctor\n");
    InstallProbe(copy, previous ?? current);

    if (args.Contains("--eos-check"))
    {
        string helper = Environment.GetEnvironmentVariable("COOP_TEST_HELPER") ?? Setting("EosHelper");
        string destination = Directory.CreateDirectory(Path.Combine(copy, "CoopPlayEOS")).FullName;
        foreach (var file in Directory.GetFiles(helper, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(helper, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    // Exercise startup without the storefront bindings in the isolated copy.
    // This simulates missing types, not an authenticated Epic client.
    if (args.Contains("--no-steam"))
    {
        string firstpass = Path.Combine(copy, launch.DataDirectory(copy), "Managed", "Assembly-CSharp-firstpass.dll");
        using var bindings = ModuleDefinition.ReadModule(firstpass, new ReaderParameters { InMemory = true });
        foreach (string name in new[] { "Steamworks.SteamUserStats", "Steamworks.SteamFriends" })
        {
            var type = bindings.GetType(name);
            if (type != null) type.Namespace = "FixtureWithoutSteam";
        }
        bindings.Write(firstpass);
    }

    // Isolate even the unmodded save path before launching a copied executable.
    string dll = Path.Combine(copy, launch.DataDirectory(copy), "Managed", "Assembly-CSharp.dll");
    static MethodDefinition Root(ModuleDefinition m) =>
        m.GetType("GameFileHelper").Methods.Single(x => x.Name == "GetBaseGameFileLocation");
    using (var module = ModuleDefinition.ReadModule(dll, new ReaderParameters { InMemory = true }))
    {
        var getter = Root(module);
        getter.Body = new Mono.Cecil.Cil.MethodBody(getter);
        var il = getter.Body.GetILProcessor();
        il.Emit(OpCodes.Ldstr, profile);
        il.Emit(OpCodes.Ret);
        module.Write(dll);
    }
    using var check = ModuleDefinition.ReadModule(dll);
    var instructions = Root(check).Body.Instructions;
    if (instructions.Count != 2 || instructions[0].OpCode != OpCodes.Ldstr ||
        (string)instructions[0].Operand != profile || instructions[1].OpCode != OpCodes.Ret)
        throw new IOException("Fixture profile check failed.");
}

var roots = Enumerable.Range(0, count).Select(i => Path.Combine(run, "player" + i)).ToArray();
foreach (string root in roots) Prepare(root);
void Play(string scenario, int seconds)
{
    var processes = new List<Process>();
    using var link = scenario == "impaired" ? new ImpairedLink(port) : null;
    try
    {
        foreach (string root in roots)
        {
            string copy = Path.Combine(root, "game");
            var start = launch.Start(copy, root, args.Contains("--graphics"));
            if (args.Contains("--test-relay")) start.ArgumentList.Add("-coopTestRelay");
            start.Environment["COOP_EOS_CHECK"] = args.Contains("--eos-check") ? "1" : "0";
            start.Environment["COOP_SCENARIO"] = scenario;
            start.Environment["COOP_ENDURANCE"] = args.Contains("--endurance") ? "1" : "0";
            start.Environment["COOP_TEN"] = args.Contains("--ten") ? "1" : "0";
            start.Environment["COOP_FAST"] = args.Contains("--fast") ? "1" : "0";
            start.Environment["COOP_PLAYER"] = processes.Count.ToString();
            start.Environment["COOP_COUNT"] = count.ToString();
            start.Environment["COOP_PORT"] = (processes.Count > 0 && link != null ? link.Port : port).ToString();
            start.Environment["COOP_SYNC"] = Path.Combine(run, scenario);
            Directory.CreateDirectory(start.Environment["COOP_SYNC"]!);
            File.WriteAllText(Path.Combine(copy, "probe.log"), "");
            processes.Add(Process.Start(start)!);
        }
        var clock = Stopwatch.StartNew();
        var lines = new int[count];
        bool killedHost = scenario == "loss" || scenario == "travel-loss" || scenario == "save-loss";
        bool terminated = false;
        string sync = Path.Combine(run, scenario);
        while (true)
        {
            bool done = true;
            if (!terminated && (scenario == "restart" || killedHost) &&
                File.Exists(Path.Combine(sync, "terminate-0")))
            {
                int victim = killedHost ? 0 : 1;
                var process = processes[victim];
                if (process.HasExited) throw new Exception("Player exited before termination test");
                process.Kill(true);
                process.WaitForExit();
                terminated = true;
                Console.WriteLine("Terminated isolated player " + victim);
                if (killedHost) File.WriteAllText(Path.Combine(sync, "change-0"), "");
                else
                {
                    var start = process.StartInfo;
                    process.Dispose();
                    File.WriteAllText(Path.Combine(sync, "fresh-0"), "");
                    File.WriteAllText(Path.Combine(roots[victim], "game", "probe.log"), "");
                    lines[victim] = 0;
                    processes[victim] = Process.Start(start)!;
                }
            }
            for (int i = 0; i < count; i++)
            {
                if (i == 0 && terminated && killedHost) continue;
                var process = processes[i];
                string copy = Path.Combine(roots[i], "game");
                bool exited = process.HasExited;
                string[] log;
                using (var stream = File.Open(Path.Combine(copy, "probe.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream))
                    log = reader.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                string bep = Path.Combine(copy, "BepInEx", "LogOutput.log");
                if (lines[i] == 0 && clock.Elapsed.TotalSeconds > 10 && File.Exists(bep))
                {
                    using var stream = File.Open(bep, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(stream);
                    if (reader.ReadToEnd().Contains("[Error")) throw new Exception("Plugin error in " + bep);
                }
                foreach (string line in log.Skip(lines[i])) Console.WriteLine($"P{i} {line}");
                lines[i] = log.Length;
                if (log.Any(x => x.StartsWith("FAIL") || x.StartsWith("Connection error")) ||
                    Directory.EnumerateDirectories(copy, "20??-??-??_*").Any() ||
                    exited && (process.ExitCode != 0 || log.LastOrDefault() != "PASS"))
                    throw new Exception("Check player " + i + " in " + run);
                if (!exited) done = false;
            }
            if (done) break;
            if (clock.Elapsed.TotalSeconds > seconds) throw new TimeoutException(scenario);
            Thread.Sleep(200);
        }
        foreach (string root in roots)
        {
            string profile = Path.Combine(root, "Duskers");
            if (File.ReadAllText(Path.Combine(profile, "gamesave.txt")) != "sentinel" ||
                Directory.GetFileSystemEntries(profile).Length != (testAliases ? 2 : 1) ||
                testAliases && File.ReadAllText(Path.Combine(profile, "alias.txt")) != VanillaAliases(root, scenario == "resume"))
                throw new IOException("Unexpected vanilla write in " + root);
            string log = File.ReadAllText(Path.Combine(root, "game", "BepInEx", "LogOutput.log"));
            if (log.Contains("[Error") || log.Contains("[Warning:  CoopPlay") || log.Contains("[Fatal"))
                throw new Exception("Check BepInEx log in " + root);
            var error = File.ReadLines(Path.Combine(root, "game", "unity.log"))
                .FirstOrDefault(line => line.Contains("Exception:"));
            if (error != null) throw new Exception(error + " in " + root);
        }
        link?.Check();
        Console.WriteLine($"{scenario} passed in {clock.Elapsed.TotalSeconds:F1}s with isolated profiles.");
    }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        Environment.ExitCode = 1;
    }
    finally
    {
        foreach (var process in processes)
        {
            if (!process.HasExited) { process.Kill(true); process.WaitForExit(); }
            process.Dispose();
        }
    }
}

if (args.Contains("--endurance")) Play("soak", 7500);
else if (args.Contains("--collector") || args.Contains("--collector-breach") || args.Contains("--takeover") ||
    args.Contains("--takeover-opening") || args.Contains("--takeover-full") || args.Contains("--takeover-cancel") ||
    args.Contains("--takeover-late") || args.Contains("--takeover-legacy"))
{
    var scenario = args.Contains("--collector") ? "collector" : args.Contains("--collector-breach") ? "collector-breach" :
        args.Contains("--takeover-opening") ? "takeover-opening" : args.Contains("--takeover-legacy") ? "takeover-legacy" :
        args.Contains("--takeover-full") ? "takeover-full" :
        args.Contains("--takeover-cancel") ? "takeover-cancel" : args.Contains("--takeover-late") ? "takeover-late" : "takeover";
    Play(scenario, 240);
    // In two-player relay tests with a second handoff during extraction,
    // the original PC owns the save again when the map reopens.
    bool returned = count == 2 && scenario is "takeover" or "takeover-full" or "collector" or "collector-breach";
    if (Environment.ExitCode == 0 && (!args.Contains("--test-relay") || returned)) Play(scenario + "-resume", 150);
}
else if (args.Contains("--difficulty"))
{
    Play("difficulty", 240);
    if (Environment.ExitCode == 0) Play("difficulty-resume", 240);
}
else if (args.Contains("--trade"))
{
    Play("trade", 240);
    if (Environment.ExitCode == 0) Play("trade-resume", 240);
}
else if (args.Contains("--map-reset"))
{
    Play("map-reset", 240);
    if (Environment.ExitCode == 0) Play("reset-resume", 150);
}
else if (args.Contains("--route-resume"))
{
    Play("route", 240);
    if (Environment.ExitCode == 0) Play("route-resume", 240);
}
else if (args.Contains("--gate-resume") || args.Contains("--expedition") || args.Contains("--ten"))
{
    Play("galaxy", 240);
    if (Environment.ExitCode == 0) Play(args.Contains("--expedition") || args.Contains("--ten") ? "expedition" : "return-gate", 1050);
}
else if (args.Contains("--resume"))
{
    // To check an actual upgrade, create the save with an earlier build's
    // matching plugin, API and probe. Switch only after all players exit.
    Play("save", 150);
    if (Environment.ExitCode == 0)
    {
        foreach (string root in roots)
        {
            if (previous != null) InstallProbe(Path.Combine(root, "game"), current);
            File.WriteAllText(Path.Combine(root, "Duskers", "alias.txt"), VanillaAliases(root, true));
        }
        Play("resume", 150);
    }
}
else
{
    string[] scenarios = { "lobby", "mission", "travel", "fleet", "campaign", "motion", "queue", "world", "hazards", "systems", "chat", "legacy", "abilities", "security", "solder", "decontaminate", "overload", "transport", "late", "migration", "gather-approach", "gather-pump", "redock", "transfers", "restart", "loss", "save-loss", "travel-loss", "combat",
        "equipment", "galaxy", "ending", "offline", "impaired", "recovery", "catchup", "soak", "terminal",
        "cameras", "solo-cameras", "profile", "aliases", "video-repair" };
    var chosen = scenarios.SingleOrDefault(name => args.Contains("--" + name)) ?? "lobby";
    Play(chosen, chosen == "soak" ? 3900 : chosen == "ending" ? 480 : chosen.EndsWith("cameras") ? 320 : 240);
}
if (Environment.ExitCode == 0 && !args.Contains("--keep") && Directory.GetParent(run)!.FullName == work.FullName)
{
    // Windows can keep the image mapped briefly after the Unity process exits.
    for (int attempt = 0; attempt < 12 && Directory.Exists(run); attempt++)
    {
        try { Directory.Delete(run, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (attempt == 11) Console.WriteLine("Fixture retained in " + run + ". " + e.Message);
            else Thread.Sleep(250);
        }
    }
}
