using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

[BepInPlugin("test.coopplay.probe", "CoopPlay verification", "1.0.0")]
[BepInDependency("ayayrom.duskers.coopplay")]
public sealed partial class Probe : BaseUnityPlugin
{
    readonly int index = int.Parse(Environment.GetEnvironmentVariable("COOP_PLAYER"));
    readonly int count = int.Parse(Environment.GetEnvironmentVariable("COOP_COUNT"));
    readonly string sync = Environment.GetEnvironmentVariable("COOP_SYNC");
    readonly string scenario = Environment.GetEnvironmentVariable("COOP_SCENARIO");
    readonly string port = Environment.GetEnvironmentVariable("COOP_PORT");
    int step, frames;
    float started;
    CoopPlay.Plugin plugin;
    bool Host => index == 0;
    static readonly bool simulateRelay = Array.IndexOf(Environment.GetCommandLineArgs(), "-coopTestRelay") >= 0;
    bool PrivateLobby => simulateRelay || scenario == "migration" || scenario == "restart" || scenario == "loss" ||
        scenario == "transfers" || scenario == "redock" || GatherTransfer || MapLoss;
    bool Resume => scenario == "resume" || scenario == "reset-resume" || scenario == "route-resume" || ReopenHull ||
        scenario == "return-gate" || scenario == "expedition" || scenario == "trade-resume" ||
        scenario == "difficulty-resume";
    Session Session => NativePiloting.Game;

    // Only test games opt in to a frame rate. Log the observed rate too
    // because the headless player can ignore Application.targetFrameRate.
    static void ConfigureTestRate(bool soak)
    {
        bool fast = Environment.GetEnvironmentVariable("COOP_FAST") == "1";
        if (!fast && !soak) return;
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = fast ? 240 : 60;
    }

    static void AuditCommands()
    {
        CommandHelper.Initialize();
        var library = (Dictionary<string, List<CommandDefinition>>)
            AccessTools.Field(typeof(CommandHelper), "_commandLookup").GetValue(null);
        foreach (var group in library)
        {
            var commands = new List<string>();
            foreach (var command in group.Value)
                commands.Add(command.CommandName + (command.DeveloperCommand ? "*" : "") +
                    (command.InternalCmd ? "!" : ""));
            Log("Registry " + group.Key + " " + string.Join(" ", commands.ToArray()));
        }
    }

    ModContext probeMod;
    ModStorage soloStorage;
    byte sharedMarker;

    void InstallHooks()
    {
        probeMod = Mods.Register(this);
        if (scenario == "migration") InstallTransferChecks();
        if (TakingOver) TrackApprovals();
        if (Collecting)
            PresentationEvents.Playing.Subscribe(probeMod, sound =>
            {
                if (!sound.IsCancelled && sound.Sound == GameAudio.SoundEnum.ShipCollector) heardCollector = true;
            });
        if (scenario == "equipment")
            Equipment.Items.Register(probeMod, "relay", new ItemSpec("Relay", ItemKind.DroneUpgrade,
                upgrade: new UpgradeSpec(capacity: 4, duration: 1, cooldown: 60)));
        soloStorage = probeMod.Storage(SaveScope.Profile);
        soloStorage.Write("probe", "offline");
        sharedMarker = Host ? (byte)37 : (byte)1;
        Multiplayer.Register(probeMod, configuration: () => "shared-test-settings", stateVersion: 1,
            capture: () => new[] { Host && World.IsLoaded ? (byte)93 : sharedMarker },
            prepare: data =>
            {
                if (data.Length != 1 || data[0] != 1 && data[0] != 37 && data[0] != 93)
                    throw new InvalidDataException("Invalid shared test marker.");
                return () => sharedMarker = data[0];
            });
        var hooks = new Harmony("test.coopplay.probe");
        if (Host && !Resume && (LegacyTakeover || ProceduralTakeover))
        {
            PreviousOpening.Mode = LegacyTakeover ? OpeningMode.LegacyNursery : OpeningMode.Procedural;
            hooks.PatchAll(typeof(PreviousOpening));
        }
        if ((scenario == "reset-resume" || scenario == "difficulty") && Host) hooks.PatchAll(typeof(ReplayReset));
        if (scenario == "map-reset" && index == 1) hooks.PatchAll(typeof(DelayFirstMap));
        if (scenario == "profile")
        {
            hooks.PatchAll(typeof(Timings));
            hooks.PatchAll(typeof(LanReads));
        }
        string seedText = Environment.GetEnvironmentVariable("COOP_TEST_SEED") ??
            (scenario == "redock" ? "32711" : scenario == "profile" || GatherTransfer || Collecting ||
                TakingOver ? "610260618" : null);
        if (Host && !Resume && int.TryParse(seedText, out int seed) && seed > 0)
        {
            Reproduce.Seed = seed;
            hooks.PatchAll(typeof(Reproduce));
        }
        hooks.PatchAll(typeof(Steering));
        hooks.PatchAll(typeof(ReadLog));
        hooks.PatchAll(typeof(SlowLoad));
        hooks.PatchAll(typeof(Errors));
        if (PrivateLobby)
        {
            SimulatedLobby.current = this;
            if (Collecting) hooks.PatchAll(typeof(RetiringRoom));
            if (scenario == "save-loss" && Host) hooks.PatchAll(typeof(SaveLoss));
            hooks.PatchAll(typeof(SimulatedLobby));
        }
        if (scenario == "queue") hooks.PatchAll(typeof(DelayedInput));
        if (MissTakeover || scenario == "map-reset") hooks.PatchAll(typeof(DelayReconnect));
        if (scenario == "catchup")
        {
            hooks.PatchAll(typeof(StallApplication));
            hooks.PatchAll(typeof(DelayReconnect));
        }
        if (Collecting || scenario == "world" || scenario == "redock" || scenario == "hazards" ||
            scenario == "systems" || UpgradeScenario || GatherTransfer) ConfigureDevices();
        if (scenario == "hazards")
        {
            hooks.PatchAll(typeof(Printed));
            hooks.PatchAll(typeof(NurseryClock));
        }
        if (scenario == "abilities") hooks.PatchAll(typeof(Detonation));
        if (scenario == "combat")
        {
            hooks.PatchAll(typeof(InitialEncounter));
            if (simulateRelay) hooks.PatchAll(typeof(StallApplication));
        }
    }
    [HarmonyPatch(typeof(CoopPlay.Plugin), "ReportError")]
    static class Errors
    {
        static void Prefix(Exception error) => Log("Connection error " + error);
    }
    [HarmonyPatch(typeof(Session), nameof(CoopPlay.Session.Start))]
    static class Reproduce
    {
        internal static int Seed;
        static void Prefix(ref int __0) => __0 = Seed;
    }

    static void Check(bool pass, string reason) { if (!pass) throw new Exception(reason); }
    static void Log(string message) => File.AppendAllText(Path.Combine(Paths.GameRootPath, "probe.log"), message + Environment.NewLine);
    static bool loadingSeen;

    [HarmonyPatch(typeof(LoadingUI), "SetStatusText")]
    static class Loading
    {
        static void Postfix(LoadingUI __instance)
        {
            string line = __instance.statusLabel?.text;
            if (line != null && line.StartsWith("Co-op ") && line.Contains("/")) loadingSeen = true;
        }
    }
    string markerPrefix = "";
    string Marker(string key, int who) => Path.Combine(sync, markerPrefix + key + "-" + who);
    bool Seen(string key, int who = 0) => File.Exists(Marker(key, who));

    string ReadMarker(string key, int who = 0)
    {
        // A published marker is immutable. On Windows its new name can be
        // visible just before the publisher releases the rename handle.
        string file = Marker(key, who);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using (var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                    return reader.ReadToEnd();
            }
            catch (IOException) when (attempt < 4)
            {
                System.Threading.Thread.Sleep(1 << attempt);
            }
        }
    }

    void Mark(string key, string value = "")
    {
        string file = Marker(key, index);
        if (File.Exists(file)) return;
        File.WriteAllText(file + ".tmp", value);
        File.Move(file + ".tmp", file);
    }
    bool Together(string key, string value = "")
    {
        Mark(key, value);
        for (int i = 0; i < count; i++)
        {
            if (!Seen(key, i)) return false;
            Check(ReadMarker(key, i) == value, "Players disagree on " + key + " for player " + i);
        }
        return true;
    }

    // The last player to observe a transient condition can immediately
    // reverse it. Keep each player's proof until all have reached the step.
    bool AllObserved(string key, bool observed) => (observed || Seen(key, index)) && Together(key);

    void Next() { step++; frames = 0; started = Time.realtimeSinceStartup; }
    void Finish(string result) { Log(result); step = -1; Application.Quit(); }
    List<MenuPanelUI.UITextWithValue> Rows => (List<MenuPanelUI.UITextWithValue>)
        AccessTools.Field(typeof(MenuPanelUI), "menuItems").GetValue(MenuPanelUI.Instance);

    void Select(KeyCode key)
    {
        foreach (var row in Rows)
        {
            var item = row.Text?.underlyingMenuItem;
            if (item == null || item.ShortcutKey != key || item.Disabled) continue;
            item.SelectAction(item);
            return;
        }
        throw new Exception("Missing native menu option " + key);
    }

    void ManageLobby(bool testRemoval)
    {
        var dialog = DialogUI.Instance;
        var finish = AccessTools.Method(typeof(DialogUI), "CloseDialogWithResult");
        if (testRemoval)
        {
            plugin.ManageCrew();
            var menu = AccessTools.Inner(typeof(CoopPlay.Plugin), "CrewMenu");
            var active = AccessTools.Field(menu, "active").GetValue(null);
            AccessTools.Method(menu, "Select").Invoke(active, new object[] { 1 });
            finish.Invoke(dialog, new object[] { ModalWindowResult.Cancel });
            Check(Dialogs.Visible && dialog.bodyLabel.label.text.Contains("Player 1") &&
                dialog.buttonPanel.FocusedButtonIndex() == 1, "Missing safe removal confirmation");
            finish.Invoke(dialog, new object[] { ModalWindowResult.No });
            Check(Session.Count == count && Session.Open, "Cancelled removal changed the crew");
        }
        plugin.ManageCrew();
        Canvas.ForceUpdateCanvases();
        Check(Dialogs.Visible && !dialog.inputBox.gameObject.activeSelf && dialog.titleLabel.label.text == "Crew Management",
            "Expected native crew controls");
        var body = dialog.bodyLabel.label.rectTransform;
        var grid = body.parent.FindChild("CoopSeats") as RectTransform;
        Check(grid != null && grid.rect.width >= 513 && grid.rect.height >= 132 &&
            grid.localPosition.y + grid.rect.yMin >= body.localPosition.y + body.rect.yMax - 1,
            "Crew table does not fit the dialog " + body.rect);
        Check(grid.FindChild("Operator1").GetComponent<Text>().text == "Player 1" &&
            grid.FindChild("Ping1").GetComponent<Text>().text.EndsWith(" ms"), "Missing guest details");
        var buttons = dialog.buttonPanel.GetComponentsInChildren<UIButton>();
        Check(buttons[buttons.Length - 2].label.text == (Session.Open ? "[O] Close Lobby" : "[O] Open Lobby") &&
            buttons[buttons.Length - 1].label.text == "[Esc] Back" && dialog.buttonPanel.FocusedButtonIndex() == 1,
            "Wrong crew management actions");
        finish.Invoke(dialog, new object[] { ModalWindowResult.OK });
        if (!testRemoval) return;
        using (var notice = CrewHud.Notify(probeMod, "Operator > " + new string('A', 160)))
        {
            CrewHud.Wait(probeMod, "Waiting for all operators to confirm their loadout.");
            var pause = (ScreenPanel)AccessTools.Field(typeof(CrewHud), "wait").GetValue(null);
            Check(notice.Label.font == dialog.bodyLabel.label.font && notice.Bounds.height > 62 &&
                notice.Background.transform.FindChild("Frame") != null &&
                !notice.Bounds.Overlaps(pause.Bounds), "Crew notifications clipped or overlapping");
            CrewHud.ClearWait();
        }
    }

    void Edit(KeyCode key, string value)
    {
        if (key == KeyCode.F4 && step >= 3) plugin.OpenChat();
        else Select(key);
        Check(Dialogs.Visible, "Input dialog missing");
        if (key == KeyCode.F4) Check(DialogUI.Instance.titleLabel.label.text == "Crew Chat", "Missing chat title");
        var field = DialogUI.Instance.inputBox.inputField;
        Check((field.inputType == InputField.InputType.Password) == (key == KeyCode.W), "Password input mode");
        field.text = "";
        foreach (char c in value)
        {
            Check(field.onValidateInput(field.text, field.text.Length, c) == c, "Invalid input " + key);
            field.text += c;
        }
        if (key == KeyCode.W) Check(!field.textComponent.text.Contains(value), "Password visible");
        AccessTools.Method(typeof(DialogUI), "CloseDialogWithResult")
            .Invoke(DialogUI.Instance, new object[] { ModalWindowResult.OK });
    }

    void Update()
    {
        if (step < 0) return;
        try
        {
            frames++;
            if (step == 0 && frames == 5 && MainMenu.Instance == null) Screens.SkipBoot();
            bool soaking = scenario == "soak" && step == 8;
            bool cameras = scenario == "cameras" && step == 7 || scenario == "solo-cameras" && step == 18;
            if (Time.realtimeSinceStartup - started > (soaking ? soakMinutes * 60 + 100 : cameras ? 260 : 45))
                throw new TimeoutException("Step " + step + " " + Maps.View);
            // Host migration detaches the native scene until the successor's
            // first world arrives. Keep the timeout and real disconnect checks.
            if (PrivateLobby && step > 3 && Session == null &&
                (bool)AccessTools.Field(typeof(CoopPlay.Plugin), "reloading").GetValue(plugin)) return;
            // Sample short sounds and steering convergence from the next
            // frame. Ten frames can exceed a whole clip on a slow display.
            if (frames < 10 && !(scenario == "motion" && (step == 11 || step == 13 || step == 14) ||
                scenario == "terminal" && step == 15 ||
                scenario == "world" && step == 20 || scenario == "combat" && (step == 16 || step == 17))) return;
            if (!soaking && !cameras && step >= 3 && Session != null && frames % 450 == 0)
                Log("Step " + step + " " + Session.Stage + " " +
                    Session.ReadyCount + "/" + Session.Count + " tick " + Session.TickNumber + " " +
                    Maps.View + " " + Maps.CurrentSystem?.InternalId + "/" + Maps.SelectedShip?.InternalId);
            if (cameras) CameraTest(scenario == "cameras");
            else if (scenario == "offline" || scenario == "solo-cameras" || scenario == "ending" && step >= 14) Offline();
            else if (step <= 3) Lobby();
            else if (scenario == "profile" && (step == 4 || step == 7)) Profile();
            else if (MapLoss) InterruptMap();
            else if (scenario == "transfers") Transfers();
            else if (scenario == "travel") Navigation();
            else if (scenario == "difficulty" || scenario == "difficulty-resume") CheckDifficulty();
            else if (scenario == "trade" || scenario == "trade-resume") TradeAtPost();
            else if (scenario == "route" || scenario == "route-resume") RevisitSystems();
            else if (scenario == "map-reset" || scenario == "reset-resume") ResetCampaign();
            else if (ReopenHull) ResumeTakeover();
            else if (scenario == "galaxy") GalaxyTest();
            else if (scenario == "return-gate" || scenario == "expedition" && !gateVerified) ResumeAtGate();
            else if (scenario == "fleet") FleetTest();
            else if (scenario == "save" || scenario == "resume") Persistence();
            else if (scenario == "campaign" || scenario == "expedition" || scenario == "ending" && step <= 10) CampaignTest();
            else if (scenario == "ending") EndCampaign();
            else if (scenario == "mission" || step <= 6 && scenario != "lobby") PilotMission();
            else if (scenario == "video-repair") VideoRepair();
            else if (scenario == "migration" || scenario == "restart" || scenario == "loss") Migration();
            else if (GatherTransfer) TransferGather();
            else if (scenario == "redock") TransferRedock();
            else if (Collecting || TakingOver) SalvageTest();
            else if (scenario == "motion") MotionTest();
            else if (scenario == "world") WorldTest();
            else if (scenario == "hazards") HazardTest();
            else if (scenario == "systems") SystemsTest();
            else if (UpgradeScenario) UpgradeOrders();
            else if (scenario == "chat")
            {
                if (index == 1 && !Seen("mission-chat", index))
                {
                    var reply = Terminal.Execute("say I found a generator; exit");
                    Check(reply.Reason == "Message sent.", "Chat did not intercept " + reply.Reason);
                    Mark("mission-chat");
                }
                if (Session.Chat.Length < 4) return;
                string history = string.Join("|", Session.Chat);
                Check(history == "Player 1 > hello crew|Player 0 > prepare|Player 1 > ready|Player 1 > I found a generator; exit"
                    && Session.Stage == Stage.Mission, "Chat mismatch " + history);
                if (Together("messages", history)) Finish("PASS");
            }
            else if (scenario == "combat") CombatTest();
            else if (scenario == "equipment") EquipmentTest();
            else if (scenario == "soak") Soak();
            else if (scenario == "catchup") CatchUpTest();
            else if (scenario == "impaired" || scenario == "recovery") Recovery();
            else if (scenario == "terminal") TerminalTest();
            else if (scenario == "aliases") AliasTest();
            else if (scenario == "queue") QueueTest();
            else if (Together("finish")) Finish("PASS");
        }
        catch (Exception error) { Finish("FAIL " + error); }
    }

    int connectionSwitches;

    bool CheckConnectionMenu()
    {
        // The game creates inactive rows and reveals them one at a time.
        // Wait for input before switching, as a player using L would.
        if (!MenuPanelUI.Instance.inputPanelObject.activeInHierarchy) return false;
        bool lan = connectionSwitches != 1;
        var keys = lan ? new[] { KeyCode.L, KeyCode.A, KeyCode.P, KeyCode.F5, KeyCode.F6 }
                       : new[] { KeyCode.L, KeyCode.H, KeyCode.J };
        foreach (var key in keys)
            Check(Rows.Exists(row => row.Text?.underlyingMenuItem?.ShortcutKey == key &&
                row.Text.label.isActiveAndEnabled), "Connection menu option not visible: " + key);
        if (connectionSwitches == 2) return true;
        Select(KeyCode.L);
        connectionSwitches++;
        return false;
    }

    void Lobby()
    {
        switch (step)
        {
            case 0:
                if (Controls.Focus != InputLayer.MainMenu || frames < 100) return;
                InstallHooks();
                if (scenario == "save") PrepareUpgradeHistory();
                new Harmony("test.coopplay.loading").PatchAll(typeof(Loading));
                if (scenario == "ending") GameSaveFile.Save("COOP_VERIFY_PROFILE", 7351);
                if (scenario == "resume")
                    File.AppendAllText(GameFileHelper.AliasFullPath(), "\nnewsoloalias=time\nsavedcheck=info\n");
                plugin = FindObjectOfType<CoopPlay.Plugin>();
                Check(plugin != null && Simulation.Controller == "ayayrom.duskers.coopplay" && !Simulation.Faulted,
                    "CoopPlay simulation controller missing");
                if (Environment.GetEnvironmentVariable("COOP_EOS_CHECK") == "1")
                {
                    EosPreflight.Run(Paths.GameRootPath);
                    Log("EOS forced relay preflight passed from " + (IntPtr.Size * 8) + "-bit Unity");
                }
                Select(KeyCode.F9);
                Check(GameMenus.Current.ActiveText == "Online Play", "Setup missing");
                Check(Rows.Exists(row => row.Text?.underlyingMenuItem?.ShortcutKey == KeyCode.J), "Missing private play");
                if (!PrivateLobby)
                {
                    Select(KeyCode.L);
                    Edit(KeyCode.A, "127.0.0.1");
                    Edit(KeyCode.P, port);
                }
                Edit(KeyCode.N, "Player " + index);
                Edit(KeyCode.W, "test-1234");
                Next();
                break;
            case 1:
                if (scenario == "lobby" && !CheckConnectionMenu()) return;
                if (!Host && !Seen("listening")) return;
                if (scenario == "late" && index == count - 1 && !Seen("admit")) return;
                if (!PrivateLobby) Select(Host ? KeyCode.F5 : KeyCode.F6);
                else if (Host) Select(KeyCode.H);
                else Edit(KeyCode.J, ReadMarker("code").ToLowerInvariant());
                Check(GameMenus.Current.ActiveText == (Host ? "Host Lobby" : "Join Lobby"), "Wrong lobby");
                if (!Host) Check(Rows.Exists(row => row.Text?.underlyingMenuItem?.Label == "Connecting..."),
                    "Connection status missing");
                if (PrivateLobby) CheckLobbyCode();
                else if (scenario == "lobby")
                {
                    Check(!Rows.Exists(row => row.Text?.underlyingMenuItem?.ShortcutKey == KeyCode.P), "LAN copy action");
                    if (Host) AuditCommands();
                }
                if (Host) Mark("listening");
                Next();
                break;
            case 2:
                string text = "";
                foreach (var row in Rows) text += " | " + row.Text?.underlyingMenuItem?.Label;
                if (scenario == "restart" && !Host && Seen("fresh")) { step = 7; Next(); return; }
                if (scenario == "late" && index == count - 1) { Next(); return; }
                int initial = scenario == "late" ? count - 1 : count;
                if (!text.Contains(initial + "/4")) return;
                if (scenario == "lobby")
                {
                    if (Host && !Seen("closing")) { Select(KeyCode.O); Mark("closing"); }
                    if (!AllObserved("closed", text.Contains("Closed"))) return;
                    if (Host && !Seen("reopening")) { Select(KeyCode.O); Mark("reopening"); }
                    if (!text.Contains("Password protected")) return;
                }
                Check(text.Contains("Password protected") && text.Contains("HOST") && text.Contains("YOU"), "Lobby status");
                Check(text.Contains("[S]tart Game") == Host, "Start permissions");
                Check(text.Contains("[R]esume") == (Host && Resume), "Resume permissions");
                for (int i = 0; i < initial; i++) Check(text.Contains("Player " + i), "Missing player");
                if (scenario == "chat")
                {
                    var lobby = (Session)AccessTools.Field(typeof(CoopPlay.Plugin), "session").GetValue(plugin);
                    Check(text.Contains("Close lobby") == Host, "Host permissions");
                    if (index == 1 && !Seen("said", index)) { Edit(KeyCode.F4, "hello crew"); Mark("said"); }
                    if (lobby.Chat.Length == 0) return;
                    Check(lobby.Chat[0] == "Player 1 > hello crew", "Lobby chat");
                }
                Mark("roster");
                if (Host)
                {
                    for (int i = 0; i < initial; i++) if (!Seen("roster", i)) return;
                    Select(Resume ? KeyCode.R : KeyCode.S);
                }
                Log("Native lobby" + text);
                Next();
                break;
            case 3:
                // A resumed galaxy can open at the star-system level. Opt into
                // following before comparing the host's selected derelict.
                if (Resume && !Host && Session != null) Session.FollowHost = true;
                if (Resume && Host && Session?.AllReady == true && !Travel.IsMoving &&
                    Maps.View == GalaxyMapState.StarSystems)
                {
                    Ok(Maps.SwitchTo(GalaxyMapState.Dungeons));
                    return;
                }
                if (Maps.SelectedShip == null || frames < 100 || Session == null || !Session.AllReady) return;
                Check(AccessTools.Field(typeof(CoopPlay.Plugin), "session").GetValue(plugin) != null, "Connection closed");
                Check(SessionProfile.Current?.IsActive == true && !soloStorage.IsCurrent &&
                    GameFileHelper.GetBaseGameFileLocation() == ModdedRun.ProfileDirectory &&
                    ModdedRun.ProfileDirectory.StartsWith(Path.Combine(ModdedRun.RootDirectory, "CoopPlay") +
                    Path.DirectorySeparatorChar), "Profile escaped");
                Check(Determinism.Seed == Session.Seed && sharedMarker == 37, "Campaign seed or mod state not replicated");
                float version = Session.Opening == OpeningMode.LegacyNursery ? 0f : GlobalSettings.Constants.GAME_VERSION;
                Check(GameSaveFile.Get("GAME_VER", 0f) == version, "Wrong generation rules for session");
                if (!Resume || ScriptedTakeover || ProceduralTakeover)
                    Check(Session.Opening == (LegacyTakeover ? OpeningMode.LegacyNursery :
                        ProceduralTakeover ? OpeningMode.Procedural : OpeningMode.Nursery), "Wrong campaign opening");
                // Native startup still labels the first system a nursery. URESET
                // controls whether it overwrites generated ships with tutorial data.
                Check(Session.ScriptedOpening ? !GameSaveFile.Get("URESET", false) || Resume :
                    GameSaveFile.Get("URESET", false) && GameSaveFile.Get("NC", false), "Unexpected opening mode");
                foreach (var location in Maps.CurrentSystem.Dungeons)
                    if (location.DungeonType == DungeonTypeEnum.Derelict && location.Definition.Value != null &&
                        !location.IsDesignedShip && !Session.ScriptedOpening &&
                        // Abandoned player hulls retain their own capacity.
                        GalaxySaveFile.Get(location.GroupKey, "ORIG_ID", "") == "")
                        Check(location.ScrapMax >= location.Definition.Value.scrapContainerMin &&
                            location.ScrapMax <= location.Definition.Value.scrapContainerMax, "Incorrect ship scrap limit " + location.ScrapMax);
                    else if (location.DungeonType == DungeonTypeEnum.Derelict && location.Definition.Value != null &&
                        location.Definition.Value.scrapContainerMax > 0 && location.Definition.Value.scrapContainerMax < 999)
                        Check(location.ScrapMax != 999, "Legacy scrap limit remained");
                var online = probeMod.Storage(SaveScope.Profile);
                Check(online.Read("probe") != "offline", "Solo data visible online");
                if (online.Read("probe") == null) online.Write("probe", "online");
                string ship = Campaign.UniverseSeed + "/" + Maps.CurrentSystem.InternalId + "/" + Maps.SelectedShip.InternalId;
                if (!Resume && (scenario == "lobby" || ScriptedTakeover) && !CheckOpening("initial-opening")) return;
                if (scenario == "late" && Host && Session.StableMap) Mark("admit");
                if (Session.Count != count || !Together("map", ship)) return;
                if (scenario == "chat")
                {
                    if (Host && !Seen("managed"))
                    {
                        if (!Session.StableMap) return;
                        ManageLobby(true);
                        Check(!Session.Open, "Failed to close admission");
                        Mark("managed");
                    }
                    if (!AllObserved("closed", !Session.Open)) return;
                    if (Host && !Session.Open) ManageLobby(false);
                    if (!Session.Open) return;
                    if (Host && !Seen("map-chat")) { Edit(KeyCode.F4, "prepare"); Mark("map-chat"); }
                    if (Session.Chat.Length < 2) return;
                }
                Log("Native map " + ship + " " + Maps.SelectedShip.Name);
                if (!Host && scenario != "fleet" && scenario != "travel") Session.FollowHost = true;
                Session.Notification += OnMessage;
                Next();
                break;
        }
    }
}
