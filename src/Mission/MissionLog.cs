using System;
using System.IO;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

namespace CoopPlay
{
    // The native log generator consumes random choices and advances objectives.
    // Let only the host run it. Guests display the result in the same LogUI.
    internal sealed class MissionLog
    {
        static Session Game => NativePiloting.Game;
        static readonly System.Reflection.MethodInfo lose = AccessTools.Method(typeof(GameplayManager), "InitiateGameOver");
        static readonly System.Reflection.FieldInfo timer = AccessTools.Field(typeof(GameplayManager), "_gameOverTimer");
        static string intro, text, report;
        static bool read, leaving;
        public static string Briefing => text;
        internal static string Title => intro;

        internal static void Restore(string title, string body)
        {
            intro = title;
            text = body;
        }
        public static string Report => report;
        public static bool Reading => LogUI.Instance != null && LogUI.Instance.IsShowing;
        string title, body, ending;
        bool over;

        public static void Install(ModContext mod)
        {
            MissionControl.GeneratingBriefing.Subscribe(mod, request =>
            {
                if (Game == null) return;
                Clear();
                if (!Game.Hosting || GameSync.Rebuilding) request.Cancel("The host supplied the briefing.");
            });
            mod.Patch(typeof(Statistics));
            mod.Patch(typeof(Show));
            mod.Patch(typeof(ReadReport));
            mod.Patch(typeof(Pause));
            mod.Patch(typeof(Defeat));
        }

        public static void Clear()
        {
            intro = text = report = null;
            leaving = read = false;
        }

        [HarmonyPatch(typeof(GameOverWindow), "ShowWindow")]
        static class Statistics
        {
            static bool Prefix() => Game == null || Game.Hosting;
        }

        [HarmonyPatch(typeof(LogUI), "ShowWindow", typeof(string), typeof(string), typeof(Color), typeof(int), typeof(float))]
        static class Show
        {
            static void Prefix(string __0, string __1, int __3)
            {
                if (Game == null || DungeonManager.Instance == null) return;
                if (__3 == 1) { intro = __0; text = __1; }
                if (__3 == 3 && GlobalSettings.GameIsOver) report = __1;
            }
        }

        [HarmonyPatch(typeof(GameplayManager), "InitiateGameOver")]
        static class Defeat
        {
            [HarmonyPriority(Priority.First)]
            static bool Prefix() => Game == null || Game.Hosting && !GameSync.Rebuilding || NavigationGuard.Applying;
        }

        [HarmonyPatch(typeof(GameplayManager), "ShowPauseMenuPostDeath")]
        static class Pause
        {
            // The native post-death pause menu immediately resets the campaign.
            static bool Prefix() => Game == null || !GlobalSettings.GameIsOver;
        }

        [HarmonyPatch(typeof(LogUI), "PumpUpdate")]
        static class ReadReport
        {
            static void Postfix(LogUI __instance, ref bool __result)
            {
                if (Game == null) return;
                // Let the game's caller finish the normal opening transition.
                // Never dismiss a story choice, extraction or game-over report.
                if (!__result && Game.SkipBriefing && !Game.Hosting && Game.Stage == Stage.Mission &&
                    !GlobalSettings.MissionStarted && __instance.Tag == 1 && __instance.IsShowing)
                {
                    __instance.CloseWindow();
                    AccessTools.Method(typeof(LogUI), "Reset").Invoke(__instance, null);
                    __result = true;
                }
                if (!GlobalSettings.GameIsOver || __instance.Tag != 3 || !__result) return;
                read = true;
                __result = false;
            }
        }

        public static void Tick(Session game)
        {
            if (game.Stage != Stage.Ended || !read || leaving || game.Reconnecting) return;
            game.Ready();
            // Guests leave after the host has acknowledged all readers. The
            // host keeps the socket alive until every peer has seen that frame.
            if (!game.AllReady || game.Hosting && game.Count > 1) return;
            leaving = true;
            GameplayManager.Instance.GotoMainMenu();
        }

        public static void Write(BinaryWriter w, bool waiting)
        {
            w.Write(GlobalSettings.GameIsOver);
            bool transmit = waiting && text != null && !GlobalSettings.GameIsOver;
            w.Write(transmit);
            if (transmit) { w.Display(intro); w.Display(text); }
            w.Write(report != null);
            if (report != null) w.Display(report);
        }

        public static MissionLog Read(BinaryReader r)
        {
            var frame = new MissionLog { over = r.ReadBoolean() };
            if (r.ReadBoolean()) { frame.title = r.Display(); frame.body = r.Display(); }
            if (r.ReadBoolean()) frame.ending = r.Display();
            return frame;
        }

        public bool Follow()
        {
            var window = LogUI.Instance;
            if (window == null) return false;
            if (over)
            {
                if (!GlobalSettings.GameIsOver)
                {
                    timer.SetValue(GameplayManager.Instance, 0f);
                    lose.Invoke(GameplayManager.Instance, null);
                }
                if (ending != null && report == null && !Reading)
                {
                    GlobalSettings.ShowingGameOverlayWindow = true;
                    window.ShowWindow(">\n> Loading statistics", ending, GlobalSettings.Constants.GAME_END_DEFAULT_COLOR, 3, 0.3f);
                }
                return false;
            }
            if (body != null && text == null && !Reading)
                window.ShowWindow(title, body, GlobalSettings.Constants.LOG_DEFAULT_COLOR, 1);
            return GlobalSettings.MissionStarted || !Reading && !GlobalSettings.ShowingGameOverlayWindow;
        }
    }
}
