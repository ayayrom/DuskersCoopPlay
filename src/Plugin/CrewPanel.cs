using DuskersAPI;
using static CoopPlay.CrewHud;
using UnityEngine;
using UnityEngine.UI;

namespace CoopPlay
{
    // Both rosters live on their own native canvas. Never reparent a native
    // control or copy its input handlers, layout groups or animations.
    internal sealed class CrewPanel
    {
        const int Row = 35;
        static readonly string[] screens = { "System Map", "Galaxy Map", "Universe", "Modifications",
            "Ship Config", "Drone Config", "Boarding", "Travel", "Briefing", "Schematic", "Drone Cam",
            "Log", "Aliases", "Swap", "Menu", "Loading", "Trading Post" };
        static readonly string[,] droneLabels = new string[2, 7];
        internal static string ScreenName(Session game, int slot)
        {
            var view = game.Views[slot];
            string screen = screens[(int)view];
            var cursor = game.Cursors[slot];
            if (view == CrewView.Drones || view == CrewView.Boarding)
            {
                int drone = cursor.Kind == FocusKind.Drone ? cursor.Target :
                    cursor.Kind == FocusKind.Inventory ? cursor.Detail : -1;
                if (drone >= 0 && drone < 7)
                {
                    int row = view == CrewView.Boarding ? 1 : 0;
                    return droneLabels[row, drone] ?? (droneLabels[row, drone] = screen + "  D" + (drone + 1));
                }
            }
            return screen;
        }

        readonly Text[] names = new Text[PilotTable.Slots], views = new Text[PilotTable.Slots];
        readonly string[] players = new string[PilotTable.Slots];
        RectTransform panel, frame, list, button;
        Text title, mode;
        Transform owner;
        int host, self;
        float width;
        bool boarding;

        static RectTransform Box(RectTransform rect, Image source)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.sprite = source.sprite;
            image.type = source.type;
            image.color = source.color;
            image.raycastTarget = false;
            return rect;
        }

        static Text Label(RectTransform rect, Text source, TextAnchor alignment)
        {
            var label = rect.gameObject.AddComponent<Text>();
            label.font = source.font;
            label.fontSize = label.resizeTextMaxSize = source.fontSize;
            label.resizeTextMinSize = 10;
            label.resizeTextForBestFit = true;
            label.color = source.color;
            label.alignment = alignment;
            label.supportRichText = label.raycastTarget = false;
            return label;
        }

        bool Create(Transform root, bool board)
        {
            var parent = root.FindChild(board ? "PanelPlayerShip/PanelShipInfo" : "panelMap") as RectTransform;
            var target = root.FindChild(board ? "PanelPlayerShip" : "PanelRightMask/PanelTargetInfo");
            var background = root.FindChild(board ? "PanelTitle" : "panelMap/PanelResources")?.GetComponent<Image>();
            var border = board ? parent?.GetComponent<Image>() : target?.GetComponent<Image>();
            var inner = board ? root.FindChild("PanelLowerLeft/PanelLoadoutTitle/ImageBorder")?.GetComponent<Image>() :
                target?.FindChild("infoTitlesPanel")?.GetComponent<Image>();
            var heading = board ? root.FindChild("PanelTitle/Text")?.GetComponent<Text>() :
                target?.FindChild("TextName")?.GetComponent<Text>();
            var key = target?.FindChild(board ? "ShipInfo" : "infoTitlesPanel/ClassLabelText")?.GetComponent<Text>();
            var value = target?.FindChild(board ? "PanelCTA/BoardingText" : "infoTitlesValuesPanel/ClassValueText")?.GetComponent<Text>();
            if (parent == null || background == null || border == null || inner == null ||
                heading == null || key == null || value == null) return false;

            owner = root;
            boarding = board;
            width = board ? parent.rect.width : 220;
            panel = Box(Child(parent, "CoopCrew", board ? 0 : 7, board ? 18 : 14, width, 0), background);
            if (board) panel.anchorMin = panel.anchorMax = Vector2.zero;
            frame = Box(Child(panel, "Frame", 0, 0, width, 0), border);
            list = Box(Child(panel, "Players", 5, 22, width - 10, 0), inner);
            var tab = Box(Child(panel, "Caption", (width - 134) / 2, -6, 134, 21), background);
            Box(Child(tab, "Border", 0, 0, 134, 21), inner);
            title = Label(Child(tab, "Title", 3, 0, 128, 21), heading, TextAnchor.MiddleCenter);
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = Label(Child(panel, "Operator" + i, 11, 0, width - 22, 20), key, TextAnchor.MiddleLeft);
                names[i].color = Player(i);
                views[i] = Label(Child(panel, "Screen" + i, 11, 0, width - 22, 20), value, TextAnchor.MiddleRight);
                if (board)
                {
                    views[i].font = key.font;
                    views[i].fontSize = views[i].resizeTextMaxSize = key.fontSize;
                }
            }
            var outline = board ? border : parent.FindChild("PanelButtons/buttonObjectives/border")?.GetComponent<Image>();
            button = Box(Child(panel, "Shortcut", 5, 0, width - 10, 28), outline ?? border);
            mode = Label(Child(button, "Mode", 4, 0, width - 18, 28), board ? value : heading, TextAnchor.MiddleCenter);
            host = -1;
            return true;
        }

        string ActionLabel(Session game)
        {
            if (boarding) return game.Finalizing ? "Confirming Loadout" : "[F4] Crew Chat";
            if (game.Hosting) return game.StableMap ? "[F6] Manage Crew" : "";
            if (game.Reconnecting || game.Views[game.HostSlot] == CrewView.Travel) return "";
            return game.FollowHost ? "[F] Stop Following" : "[F] Follow Host";
        }

        internal void Display(Session game)
        {
            bool board = game.Stage == Stage.Boarding && Boarding.Preparing && BoardingConfigUi.Instance != null &&
                BoardingConfigUi.Instance.IsVisible && CrewNavigation.Current == CrewView.Boarding &&
                Controls.Focus == InputLayer.Boarding;
            if (!board && !CrewNavigation.OnMap(game))
            {
                if (panel != null && panel.gameObject.activeSelf) panel.gameObject.SetActive(false);
                return;
            }
            var root = board ? BoardingConfigUi.Instance.transform : SystemOverlayUI.Instance.transform;
            if (panel != null && owner != root) Clear();
            if (panel == null && !Create(root, board)) return;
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
                    names[i].rectTransform.anchoredPosition = new Vector2(11, -25 - count * Row);
                    views[i].rectTransform.anchoredPosition = new Vector2(11, -42 - count * Row);
                }
                if (player == null) continue;
                views[i].text = ScreenName(game, i);
                count++;
            }
            string action = ActionLabel(game);
            if (!layout && mode.text == action) return;
            title.text = "Crew  " + count + "/" + players.Length;
            mode.text = action;
            button.gameObject.SetActive(action != "");
            button.anchoredPosition = new Vector2(5, -35 - count * Row);
            list.sizeDelta = new Vector2(width - 10, count * Row + 8);
            panel.sizeDelta = frame.sizeDelta = new Vector2(width, count * Row + (action == "" ? 35 : 68));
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
