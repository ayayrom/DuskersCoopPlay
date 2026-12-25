using UnityEngine;
using UnityEngine.UI;

namespace CoopPlay
{
    // Use the same canvas, artwork and label/value styles as the ship details.
    internal sealed class CrewPanel
    {
        const int Width = 220, Row = 34;
        static readonly string[] screens = { "System Map", "Galaxy Map", "Universe", "Modifications",
            "Ship Config", "Drone Config", "Boarding", "Travel", "Briefing", "Schematic", "Drone Cam",
            "Log", "Aliases", "Swap", "Menu", "Loading" };
        readonly Text[] names = new Text[PilotTable.Slots], views = new Text[PilotTable.Slots];
        readonly string[] players = new string[PilotTable.Slots];
        RectTransform panel, frame, list;
        Text mode;
        int host, self;

        static RectTransform Child(Transform parent, string name, int x, int y, int width, int height)
        {
            var obj = new GameObject(name, typeof(RectTransform)) { layer = parent.gameObject.layer };
            var rect = (RectTransform)obj.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.up;
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
            return rect;
        }

        static RectTransform Box(RectTransform rect, Image source)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.sprite = source.sprite;
            image.type = source.type;
            image.color = source.color;
            image.raycastTarget = false;
            return rect;
        }

        Text Label(string name, Text source, TextAnchor alignment)
        {
            var label = Child(panel, name, 10, 0, Width - 20, 21).gameObject.AddComponent<Text>();
            label.font = source.font;
            label.fontSize = label.resizeTextMaxSize = source.fontSize;
            label.resizeTextMinSize = 10;
            label.resizeTextForBestFit = true;
            label.color = source.color;
            label.alignment = alignment;
            label.supportRichText = label.raycastTarget = false;
            return label;
        }

        bool Create(Transform overlay)
        {
            var map = overlay.FindChild("panelMap");
            var target = overlay.FindChild("PanelRightMask/PanelTargetInfo");
            var background = map?.FindChild("PanelResources")?.GetComponent<Image>();
            var border = target?.GetComponent<Image>();
            var inner = target?.FindChild("infoTitlesPanel")?.GetComponent<Image>();
            var heading = target?.FindChild("TextName")?.GetComponent<Text>();
            var key = target?.FindChild("infoTitlesPanel/ClassLabelText")?.GetComponent<Text>();
            var value = target?.FindChild("infoTitlesValuesPanel/ClassValueText")?.GetComponent<Text>();
            if (background == null || border == null || inner == null || heading == null || key == null || value == null)
                return false;

            panel = Box(Child(map, "CoopCrew", 7, 7, Width, 0), background);
            frame = Box(Child(panel, "Frame", 0, 0, Width, 0), border);
            list = Box(Child(panel, "Players", 4, 26, Width - 8, 0), inner);
            var title = Label("Title", heading, TextAnchor.MiddleCenter);
            title.text = "Crew";
            title.rectTransform.anchoredPosition = new Vector2(10, -3);
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = Label("Operator" + i, key, TextAnchor.MiddleLeft);
                views[i] = Label("Screen" + i, value, TextAnchor.MiddleRight);
            }
            mode = Label("Mode", key, TextAnchor.MiddleCenter);
            host = -1;
            return true;
        }

        static string ActionLabel(Session game)
        {
            if (game.Hosting)
            {
                if (!game.StableMap) return "";
                return game.Open ? "[F6] Crew Open" : "[F6] Crew Closed";
            }
            if (game.Reconnecting || game.Views[game.HostSlot] == CrewView.Travel) return "";
            return game.FollowHost ? "[F] Follow Host On" : "[F] Follow Host Off";
        }

        internal void Display(Session game)
        {
            if (!CrewNavigation.OnMap(game))
            {
                if (panel != null && panel.gameObject.activeSelf) panel.gameObject.SetActive(false);
                return;
            }
            var overlay = SystemOverlayUI.Instance.transform;
            if (panel != null && panel.parent.parent != overlay) Clear();
            if (panel == null && !Create(overlay)) return;
            if (!panel.gameObject.activeSelf) panel.gameObject.SetActive(true);

            int count = 0;
            bool layout = host != game.HostSlot || self != game.Slot;
            host = game.HostSlot;
            self = game.Slot;
            for (int i = 0; i < players.Length; i++)
            {
                string player = game.Players[i];
                layout |= players[i] != player;
                if (layout)
                {
                    players[i] = player;
                    names[i].gameObject.SetActive(player != null);
                    views[i].gameObject.SetActive(player != null);
                    names[i].text = (i == self ? "> " : "") + (i == host ? "[H] " : "") + player;
                    names[i].rectTransform.anchoredPosition = new Vector2(10, -29 - count * Row);
                    views[i].rectTransform.anchoredPosition = new Vector2(10, -45 - count * Row);
                }
                if (player == null) continue;
                views[i].text = screens[(int)game.Views[i]];
                count++;
            }
            string action = ActionLabel(game);
            if (!layout && mode.text == action) return;
            mode.text = action;
            mode.rectTransform.anchoredPosition = new Vector2(10, -34 - count * Row);
            list.sizeDelta = new Vector2(Width - 8, count * Row + 8);
            panel.sizeDelta = frame.sizeDelta = new Vector2(Width, count * Row + (action == "" ? 38 : 58));
        }

        internal void Clear()
        {
            if (panel == null) return;
            panel.gameObject.SetActive(false);
            Object.Destroy(panel.gameObject);
            panel = null;
        }
    }
}
