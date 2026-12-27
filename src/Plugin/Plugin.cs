using System;
using System.IO;
using BepInEx;
using DuskersAPI;
using UnityEngine;

namespace CoopPlay
{
    [BepInPlugin("ayayrom.duskers.coopplay", "CoopPlay", BuildVersion.Number)]
    [BepInDependency(DuskersAPI.Plugin.PluginId, BuildVersion.MinimumApi)]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        ModContext mod;
        Session session;
        CampaignSlot resume;
        readonly GameSync sync = new GameSync();
        Func<PilotInput> readInput;
        Action<BinaryWriter> writeWorld;
        Action<BinaryReader> readWorld;
        bool launched, leftMenu, background;
        string disconnected;
        bool lan;
        string code = "";
        string Setting(string name) => Config.Bind("EOS", name, "", "EOS game client configuration").Value;
        string playerName = "Operator", address = "127.0.0.1", port = "27835", password = "";
        internal static bool Focused { get; private set; } = true;
        void OnApplicationFocus(bool focused) => Focused = focused;

        void Awake()
        {
            readInput = sync.ReadInput;
            writeWorld = sync.Write;
            readWorld = sync.Read;
            if (!File.Exists(EosConfig.BundledPath(Paths.GameRootPath)))
                foreach (string name in EosConfig.Keys) Setting(name);
            mod = Mods.Register(this, "ayayrom", "Online co-op", start: Initialize);
        }

        // A failed hook invalidates the entire session. ModContext rolls back every
        // subscription and patch on initialization failure, including Online Play.
        void Initialize(ModContext owner)
        {
            mod = owner;
            foreach (var feature in new[] { "menus", "console", "mission-control", "generation", "replays",
                "travel", "weapons", "drones", "session-profiles", "native-actions", "presentation",
                "guidance", "terminal-output", "boards", "determinism", "multiplayer", "checkpoints" })
                if (!Api.Supports(feature)) throw new InvalidOperationException("Missing DuskersAPI feature " + feature);
            Multiplayer.Register(mod);
            OnlineRun.Install(mod);
            NavigationGuard.Install(mod);
            Departure.Install(mod);
            MissionLog.Install(mod);
            CampaignJournal.Install(mod);
            Authority.Install(mod, () => reloading);
            CombatSync.Install(mod);
            MissionMessages.Install(mod);
            mod.Patch(typeof(CrewMenu));
            Terminal.Sending.Subscribe(mod, line =>
            {
                if (session == null || !World.IsLoaded || line.IsCancelled) return;
                string text = line.Text.Trim();
                if (text.StartsWith("say ", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(text, "say", StringComparison.OrdinalIgnoreCase))
                {
                    line.Cancel(session.Say(text.Substring(3).Trim()) ? "Message sent." : "Wait or enter a shorter message.");
                    return;
                }
                // Sending observes a single submission. Executing sees each
                // expanded step, which must never count as another confirmation.
                if (!session.Hosting || session.AllReady || session.Stage != Stage.Mission ||
                    text.Equals("coop", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("coop ", StringComparison.OrdinalIgnoreCase)) return;
                var reason = session.RequestStart(text);
                if (reason != null) line.Cancel(reason);
            });
            GameMenus.Opening.Subscribe(mod, menu =>
            {
                if (menu.Kind != MenuKind.Main) return;
                if (leftMenu && !reloading) ReturnToMenu();
                if (SessionProfile.Current == null) CampaignAliases.Load(mod);
                var key = menu.Uses(KeyCode.F9) ? KeyCode.F10 : KeyCode.F9;
                menu.Add(mod, "[" + key + "] Online Play", key, OpenLobby, "Host or join a co-op campaign");
            });
        }

        bool loadedLastLobby;
        static string LastLobby => Path.Combine(CampaignSlot.Root, "last-lobby.txt");

        void RememberLobby(bool load)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            try
            {
                if (load)
                {
                    if (loadedLastLobby || code.Length != 0 || !File.Exists(LastLobby)) return;
                    loadedLastLobby = true;
                    var lines = File.ReadAllLines(LastLobby);
                    if (lines.Length != 2 || JoinCode.Parse(lines[0]) == null) return;
                    playerName = Protocol.Name(lines[1]);
                    code = lines[0];
                }
                else if (!lan && JoinCode.Parse(code) != null)
                {
                    Directory.CreateDirectory(CampaignSlot.Root);
                    File.WriteAllLines(LastLobby, new[] { code, playerName });
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                error is InvalidDataException) { Logger.LogInfo("Previous private lobby unavailable."); }
        }

        void OpenLobby()
        {
            if (launched || session != null) return;
            RememberLobby(true);
            MenuPanelUI.Instance.Clear();
            new ConnectionMenu(this);
        }

        IRelay CreateRelay(bool hosting, string lobbyCode) =>
            Environment.OSVersion.Platform == PlatformID.Win32NT
                ? (IRelay)new EosProcess(Paths.GameRootPath, hosting, lobbyCode, Setting)
                : new EosNative(hosting, lobbyCode, Setting);

        void Connect(bool hosting)
        {
            if (session != null) return;
            try
            {
                var manifest = PluginManifest.Capture();
                float now = Time.realtimeSinceStartup;
                if (lan)
                {
                    if (!int.TryParse(port, out int number)) throw new ArgumentException("Enter a valid TCP port.");
                    session = new Session(hosting, address, number, playerName, password, now);
                }
                else
                {
                    code = hosting ? JoinCode.Generate() : JoinCode.Require(code);
                    var relay = CreateRelay(hosting, code);
                    session = new Session(hosting, new RelayTransport(hosting, relay, now), playerName, password, now);
                }
                session.OwnershipChanged += Reload;
                session.Manifest = manifest;
                session.ChatReceived += DisplayChat;
                session.ReceivedSnapshot += sync.ReadSnapshot;
                session.ReuseMap = sync.ReuseMap;
                background = Application.runInBackground;
                Application.runInBackground = true;
                password = "";
                MenuPanelUI.Instance.Clear();
                new LobbyMenu(this);
            }
            catch (Exception error) { ReportError(error); }
        }

        void StartGame(CampaignSlot selected = null)
        {
            if (session == null || !session.Hosting || !session.Connected || session.Started) return;
            resume = selected;
            session.Start(selected?.Seed ?? Session.NewSeed(), selected?.ScriptedOpening == true);
        }

        GameSync.MissionCheckpoint checkpoint;
        bool reloading;
        float reloadDeadline;

        void Reload()
        {
            reloading = true;
            reloadDeadline = Time.realtimeSinceStartup + 45;
            checkpoint = sync.PromotionCheckpoint();
            CrewHud.Notify(mod, session.RestartMission ? "Host changed. Recovering the mission." :
                "Host changed. Restoring the campaign.", 6);
            sync.Clear();
            leftMenu = launched = false;
            GameplayManager.ResetGameState();
            GlobalSettings.IsGamePaused = false;
            UnityEngine.SceneManagement.SceneManager.LoadScene("MenuScene");
        }

        void Leave()
        {
            CrewMenu.Reset();
            CrewHud.ClearWait();
            if (session != null) Application.runInBackground = background;
            reloading = false;
            checkpoint = null;
            session?.Dispose();
            session = null;
            resume = null;
            password = "";
            sync.Clear();
        }

        void ReturnToMenu()
        {
            Leave();
            OnlineRun.Restore();
            launched = leftMenu = false;
        }

        void OnDestroy()
        {
            Leave();
            mod?.Dispose();
        }

        void ReportError(Exception error)
        {
            Logger.LogWarning("CoopPlay: " + error);
            if (GameMenus.Current is LobbyMenu lobby) MenuPanelUI.Instance.PopMenu(lobby);
            // A detached EOS host must not continue autosaving a fork of the campaign.
            bool returnToMenu = launched && (sync.Guest || !lan || session?.Restoring == true || session?.Generation > 1);
            Leave();
            if (returnToMenu)
            {
                disconnected = error.Message;
                leftMenu = true;
                if (World.IsLoaded && GameplayManager.Instance != null) GameplayManager.Instance.GotoMainMenu();
                else
                {
                    GameplayManager.ResetGameState();
                    GlobalSettings.IsGamePaused = false;
                    UnityEngine.SceneManagement.SceneManager.LoadScene("MenuScene");
                }
                return;
            }
            if (!Dialogs.Warn("Online Play", error.Message).Succeeded)
                CrewHud.Notify(mod, error.Message);
        }

        void ShowWait()
        {
            string reason = reloading ? "Host changed. Reloading the shared campaign..." : session.WaitReason();
            if (!reloading && !session.Reconnecting && World.IsLoaded && session.Stage == Stage.Mission)
            {
                if (MissionLog.Reading && (!session.AllReady || MissionControl.IsPaused))
                    reason = "Close the mission log to continue.";
                else if (reason == null && MissionControl.IsPaused)
                    reason = session.Hosting || GameMenus.Kind == MenuKind.Pause ? "Mission paused. Resume to continue." :
                        "Mission paused. Waiting for " + session.Players[session.HostSlot] + " to resume.";
            }
            CrewHud.Wait(mod, reason);
        }

        void LateUpdate()
        {
            if (session == null || !launched && !reloading) return;
            try
            {
                ShowWait();
                if (launched) sync.Render();
            }
            catch (Exception error) { ReportError(error); }
        }

        void Update()
        {
            if (mod == null || mod.IsDisposed || !mod.IsStarted) return;
            try
            {
                if (session != null && Simulation.Faulted)
                    throw new InvalidOperationException("Co-op simulation control failed. See the plugin log.");
                if (disconnected != null && GameMenus.Kind == MenuKind.Main)
                {
                    string message = disconnected;
                    disconnected = null;
                    if (!Dialogs.Warn("Disconnected", message).Succeeded) CrewHud.Notify(mod, message);
                }
                if (reloading)
                {
                    if (Time.realtimeSinceStartup > reloadDeadline) throw new System.IO.IOException("Host migration timed out.");
                    if (GameMenus.Kind != MenuKind.Main || Controls.Focus != InputLayer.MainMenu) return;
                    // A guest can miss the old host's final reset. Let the
                    // successor supply its seed before generating the map.
                    if (session.AwaitingOwner)
                    {
                        session.Tick(Time.realtimeSinceStartup, readInput, writeWorld, readWorld);
                        if (session.AwaitingOwner || session.Hosting) return;
                    }
                    OnlineRun.Restore();
                    sync.Join(mod, session);
                    if (session.Hosting) sync.Recover(checkpoint);
                    checkpoint = null;
                    OnlineRun.Launch(session.Seed, true, null);
                    launched = true;
                    reloading = false;
                    return;
                }
                if (launched && !leftMenu && GameMenus.Kind != MenuKind.Main) leftMenu = true;
                if (leftMenu && GameMenus.Kind == MenuKind.Main) { ReturnToMenu(); return; }
                if (session == null) return;
                float now = Time.realtimeSinceStartup;
                if (launched && !World.IsLoaded && !Dialogs.Visible &&
                    (session.Stage == Stage.Map || session.Stage == Stage.Boarding) && Input.GetKeyDown(KeyCode.F4))
                    OpenChat();
                if (launched && session.Hosting)
                {
                    sync.PrepareHost();
                    if (Input.GetKeyDown(KeyCode.F6)) ManageCrew();
                }
                session.Tick(now, readInput, writeWorld, readWorld);
                if (reloading) return;
                if (!launched)
                {
                    if (!(GameMenus.Current is LobbyMenu lobby)) { Leave(); return; }
                    lobby.Refresh();
                    if (!session.Started || !session.Hosting && session.Difficulty < 0) return;

                    // LaunchGameFinal expects the main menu at the top of the native stack.
                    MenuPanelUI.Instance.PopMenu(lobby);
                    if (GameMenus.Current is ConnectionMenu setup) MenuPanelUI.Instance.PopMenu(setup);
                    sync.Join(mod, session);
                    OnlineRun.Launch(session.Seed, sync.Guest, resume);
                    RememberLobby(false);
                    launched = true;
                    return;
                }
                sync.Update(mod);
            }
            catch (Exception error) { ReportError(error); }
        }
    }
}
