using DuskersAPI;
using UnityEngine;
using UnityEngine.UI;

namespace CoopPlay
{
    internal static class CrewHud
    {
        internal static readonly Color Signal = new Color(0.275f, 0.796f, 0.996f);
        internal static readonly Color Value = new Color(0.769f, 0.925f, 1);
        // Seat order survives host migration. Keep the same identity on all screens.
        static readonly Color[] colors = {
            new Color32(68, 213, 255, 255), new Color32(255, 183, 54, 255),
            new Color32(240, 115, 218, 255), new Color32(135, 244, 91, 255)
        };
        internal static Color Player(int slot) => slot >= 0 && slot < colors.Length ? colors[slot] : Signal;
        static readonly Color warning = new Color(1, 0.434f, 0);
        static ScreenPanel wait;
        static int waitWidth;

        internal static RectTransform Child(Transform parent, string name, float x, float y, float w, float h)
        {
            var obj = new GameObject(name, typeof(RectTransform)) { layer = parent.gameObject.layer };
            var rect = (RectTransform)obj.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.up;
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(w, h);
            return rect;
        }

        static PanelStyle Style(Color color)
        {
            var dialog = DialogUI.Instance;
            var font = dialog != null ? dialog.bodyLabel?.label?.font : null;
            if (font == null && World.IsLoaded && ConsoleWindow3.Instance != null)
                font = ConsoleWindow3.Instance.GetComponentInChildren<Text>(true)?.font;
            return new PanelStyle(Color.black, color, Mathf.Clamp(Screen.width / 96, 15, 22), 1, font);
        }

        static void Frame(ScreenPanel panel, Color color)
        {
            if (DialogUI.Instance == null) return;
            var template = DialogUI.Instance.transform.FindChild("background/border")?.GetComponent<Image>();
            if (template == null) return;
            var rect = Child(panel.Background.transform, "Frame", 0, 0, 0, 0);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            var image = rect.gameObject.AddComponent<Image>();
            image.sprite = template.sprite;
            image.type = template.type;
            image.color = color;
            image.raycastTarget = false;
        }

        static void Fit(ScreenPanel panel, bool waiting)
        {
            // Leave the top-left notification stack clear even at 1024x768.
            float notices = Mathf.Min(470, Mathf.Floor(Screen.width * 0.42f));
            float width = waiting ? Mathf.Min(640, Screen.width - notices - 30) : notices;
            float x = waiting ? Mathf.Max(notices + 20, (Screen.width - width) / 2) : 10;
            var label = panel.Label;
            label.alignment = waiting ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
            var rect = new Rect(x, 10, width, 50);
            panel.Bounds = rect;
            rect.height = Mathf.Ceil(label.preferredHeight) + 24;
            panel.Bounds = rect;
        }

        public static ScreenPanel Notify(ModContext mod, string message, float seconds = 4, int slot = -1)
        {
            var panel = Screens.Notify(mod, "> " + message, seconds, Style(Value));
            Frame(panel, Player(slot));
            Fit(panel, false);
            return panel;
        }

        internal static void ClearWait()
        {
            wait?.Dispose();
            wait = null;
        }

        internal static void Wait(ModContext mod, string reason)
        {
            if (reason == null)
            {
                ClearWait();
                return;
            }
            if (wait == null || !wait.IsCurrent)
            {
                wait = Screens.Panel(mod, InputLayer.None, new Rect(10, 10, 400, 50), reason, Style(warning));
                Frame(wait, warning);
            }
            else if (wait.Text == reason && waitWidth == Screen.width) return;
            waitWidth = Screen.width;
            wait.Text = reason;
            Fit(wait, true);
        }
    }
}
