using System;
using BepInEx;
using BepInEx.Configuration;
using DuskersAPI;
using UnityEngine;

namespace CoopPlay
{
    [BepInPlugin("ayayrom.duskers.coopplay", "CoopPlay", "0.1.0")]
    [BepInDependency(DuskersAPI.Plugin.PluginId, "1.0.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        ConfigEntry<string> address;
        ConfigEntry<int> port;
        Session session;
        MissionHost host;
        readonly ConsoleView view = new ConsoleView();
        string notice;
        float hideAt;

        void Awake()
        {
            address = Config.Bind("Host", "Address", "127.0.0.1", "Local IPv4 address on your private LAN or VPN.");
            port = Config.Bind("Host", "Port", 27835, "TCP port to listen on while hosting.");
            Logger.LogInfo("F9 shares the selected drone. F10 joins a clipboard invite from the main menu.");
        }

        void StartHost()
        {
            host = new MissionHost();
            session = Session.Host(address.Value, port.Value);
        }

        void Join(string invite)
        {
            if (Controls.Focus != InputLayer.MainMenu)
                throw new InvalidOperationException("Join from the main menu.");
            session = Session.Join(invite, Time.realtimeSinceStartup);
            view.Reset();
        }

        void End(string reason)
        {
            session?.Dispose();
            session = null;
            host = null;
            notice = reason;
            hideAt = Time.realtimeSinceStartup + 5;
        }

        void OnDestroy() => session?.Dispose();

        void Update()
        {
            try
            {
                if (session == null)
                {
                    if (Input.GetKeyDown(KeyCode.F9))
                    {
                        StartHost();
                        GUIUtility.systemCopyBuffer = session.Invite;
                    }
                    else if (Input.GetKeyDown(KeyCode.F10)) Join(GUIUtility.systemCopyBuffer);
                    return;
                }
                bool hosting = session.Hosting;
                if (Input.GetKeyDown(hosting ? KeyCode.F9 : KeyCode.F10))
                {
                    End("Session closed");
                    return;
                }
                if (hosting ? !host.Active : Controls.Focus != InputLayer.MainMenu)
                {
                    End(hosting ? "Mission or shared drone unavailable" : "Left the main menu");
                    return;
                }
                if (hosting) session.Tick(Time.realtimeSinceStartup, host.Update);
                else
                {
                    session.Tick(Time.realtimeSinceStartup, null);
                    if (session.Connected) view.HandleInput(session);
                }
            }
            catch (Exception error)
            {
                End(error.Message);
                Logger.LogWarning("CoopPlay: " + error.Message);
            }
        }

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            if (session == null)
            {
                if (notice != null && Time.realtimeSinceStartup < hideAt) Banner(notice);
                return;
            }
            if (session.Hosting)
                Banner("DRONE " + host.Number + "   /   " +
                    (session.Connected ? "GUEST ONLINE     " + session.Latest.Status : "Invite copied   /   Waiting for guest") +
                    "     [F9] End");
            else if (!session.Connected) Banner("Connecting to host...     [F10] Cancel");
            else view.Draw(session.Latest);
        }

        static void Banner(string text) =>
            GUI.Box(new Rect((Screen.width - 560) / 2, 12, 560, 32), "COOPPLAY    /    " + text);
    }
}
