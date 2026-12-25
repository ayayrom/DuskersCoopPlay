using DuskersAPI;
using UnityEngine;
using UnityEngine.UI;

namespace CoopPlay
{
    internal static class CrewHud
    {
        static readonly Color background = new Color(0, 0, 0, 0.96f);
        static readonly Color signal = new Color(0.275f, 0.796f, 0.996f);
        static readonly Color amber = new Color(1, 0.434f, 0);
        static Component source;
        static Font font;
        static GUIStyle style;
        static Font Typeface
        {
            get
            {
                var root = World.IsLoaded ? (Component)ConsoleWindow3.Instance :
                    SystemOverlayUI.Instance != null ? (Component)SystemOverlayUI.Instance : MenuPanelUI.Instance;
                if (root == null) return null;
                if (source != root || font == null)
                {
                    source = root;
                    font = root.transform.FindChild("panelMap/PanelResources/TextScrap")?.GetComponent<Text>()?.font ??
                        root.GetComponentInChildren<Text>(true)?.font;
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

        public static void Wait(string reason)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (style == null) style = new GUIStyle { richText = false, wordWrap = true, alignment = TextAnchor.MiddleCenter };
            style.font = Typeface;
            style.fontSize = Mathf.Clamp(Screen.width / 90, 13, 18);
            style.normal.textColor = amber;
            var content = new GUIContent("> " + reason);
            float width = Mathf.Min(600, Screen.width - 24), height = style.CalcHeight(content, width - 20) + 16;
            float x = (Screen.width - width) / 2, y = 12;
            Fill(x, y, width, height, amber);
            Fill(x + 1, y + 1, width - 2, height - 2, background);
            GUI.Label(new Rect(x + 10, y, width - 20, height), content, style);
        }
    }
}
