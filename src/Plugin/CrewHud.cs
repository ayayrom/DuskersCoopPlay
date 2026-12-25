using DuskersAPI;
using UnityEngine;
using UnityEngine.UI;

namespace CoopPlay
{
    internal static class CrewHud
    {
        static readonly Color background = new Color(0.008f, 0.018f, 0.014f, 0.94f);
        static readonly Color signal = new Color(0.53f, 1, 0.63f);
        static readonly Color dim = new Color(0.33f, 0.59f, 0.39f);
        static readonly Color text = new Color(0.85f, 0.94f, 0.86f);
        static readonly Color amber = new Color(1, 0.78f, 0.32f);
        static Font font;
        static GUIStyle style;
        static Font Typeface
        {
            get
            {
                if (font == null)
                {
                    var root = World.IsLoaded ? (Component)ConsoleWindow3.Instance :
                        BoardingConfigUi.Instance != null ? (Component)BoardingConfigUi.Instance : MenuPanelUI.Instance;
                    if (root != null) font = root.GetComponentInChildren<Text>(true)?.font;
                }
                return font;
            }
        }

        public static void Notify(ModContext mod, string message, float seconds = 4) =>
            Screens.Notify(mod, "> " + message, seconds, new PanelStyle(background, signal, 15, 1, Typeface));

        static void Fill(float x, float y, float width, float height, Color color)
        {
            var prior = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(new Rect(x, y, width, height), Texture2D.whiteTexture);
            GUI.color = prior;
        }

        static GUIStyle Label(Color color, int size, TextAnchor anchor = TextAnchor.MiddleLeft)
        {
            if (style == null) style = new GUIStyle { richText = false, clipping = TextClipping.Clip };
            style.font = Typeface;
            style.fontSize = size;
            style.normal.textColor = color;
            style.alignment = anchor;
            style.wordWrap = false;
            return style;
        }

        public static void Roster(Session game, string[] labels)
        {
            if (Event.current.type != EventType.Repaint) return;
            bool boarding = game.Stage == Stage.Boarding, mission = game.Stage == Stage.Mission;
            string keys = mission ? "[F5]  CREW STATUS" : boarding ?
                game.Finalizing ? "CONFIRMING LOADOUT..." : "[F7] MODS    [F8] SHIP" :
                "[M] MODS    [S] SHIP    [D] DRONES";
            string mode = !game.Hosting && game.Stage == Stage.Map && game.Views[game.HostSlot] != CrewView.Travel ?
                "[F] FOLLOW HOST   " + (game.FollowHost ? "ON" : "OFF") :
                game.Hosting && game.StableMap ? "[F6] CREW   " + (game.Open ? "OPEN" : "CLOSED") : null;
            int size = Mathf.Clamp(Screen.width / 102, 12, 17);
            float x = 10, y = Mathf.Max(80, Screen.height * 0.13f), w = size * 22, row = size + 7;
            float h = row * (game.Count + (mode == null ? 2 : 3)) + 14;
            Fill(x, y, w, h, background);
            Fill(x, y, 2, h, dim);
            Fill(x, y, w, row + 1, signal);
            GUI.Label(new Rect(x + 9, y, w - 18, row), "CREW  //  0" + game.Count + " OF 04", Label(Color.black, size));
            y += row + 4;
            for (int i = 0; i < game.Players.Length; i++)
            {
                if (game.Players[i] == null) continue;
                bool self = i == game.Slot;
                string name = (i == game.HostSlot ? "[H] " : "") + game.Players[i];
                GUI.Label(new Rect(x + 8, y, w * 0.57f, row), (self ? "> " : "  ") + name, Label(self ? signal : text, size));
                GUI.Label(new Rect(x + w * 0.60f, y, w * 0.40f - 9, row), labels[(int)game.Views[i]].ToUpperInvariant(),
                    Label(game.Views[i] == CrewView.Briefing ? amber : signal, size - 1, TextAnchor.MiddleRight));
                y += row;
            }
            Fill(x + 8, y + 2, w - 16, 1, dim);
            GUI.Label(new Rect(x + 9, y + 5, w - 16, row), keys, Label(text, size - 1));
            if (mode != null) GUI.Label(new Rect(x + 9, y + row + 5, w - 16, row), mode, Label(signal, size - 1));
        }

        public static void Wait(string reason)
        {
            if (Event.current.type != EventType.Repaint) return;
            var line = Label(amber, Mathf.Clamp(Screen.width / 90, 13, 18), TextAnchor.MiddleCenter);
            line.wordWrap = true;
            var content = new GUIContent("> " + reason);
            float width = Mathf.Min(600, Screen.width - 24), height = line.CalcHeight(content, width - 20) + 16;
            float x = (Screen.width - width) / 2, y = 12;
            Fill(x, y, width, height, background);
            Fill(x, y, width, 2, amber);
            GUI.Label(new Rect(x + 10, y, width - 20, height), content, line);
        }
    }
}
