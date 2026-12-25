using DuskersAPI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace CoopPlay
{
    public sealed partial class Plugin
    {
        internal void ManageCrew()
        {
            var game = session;
            if (game == null || !game.Hosting || !game.StableMap || !CrewNavigation.OnMap(game)) return;
            new CrewMenu(this, game).Open();
        }

        // Let DialogUI own focus, dimming, arrow navigation, sound and dismissal.
        [HarmonyPatch(typeof(DialogUI), "DoTestKeyInput")]
        sealed class CrewMenu
        {
            const string Title = "Crew Management";
            static CrewMenu active;
            readonly Plugin owner;
            readonly Session game;
            readonly DialogUI dialog = DialogUI.Instance;
            readonly Text[,] cells = new Text[PilotTable.Slots, 4];
            readonly string[] seats = new string[PilotTable.Slots];
            RectTransform table;
            float nextRefresh;
            int selected = -1;

            internal CrewMenu(Plugin owner, Session game)
            {
                this.owner = owner;
                this.game = game;
            }

            internal void Open()
            {
                var result = Dialogs.Ask(owner.mod, Title, "Select a bracketed seat to remove or release.",
                    Complete, ModalWindowType.OKCancel);
                if (!result.Succeeded) return;
                var buttons = dialog.buttonPanel;
                // Clear() in the game defers destruction of the previous dialog's
                // buttons until the end of the frame. The last two are ours.
                var controls = buttons.GetComponentsInChildren<UIButton>();
                controls[controls.Length - 2].label.text = game.Open ? "[O] Close Lobby" : "[O] Open Lobby";
                controls[controls.Length - 1].label.text = "[Esc] Back";
                buttons.SetFocusByIndex(1);

                // Reserve space in the auto-sized dialog body. Separate columns
                // keep long operator names from shifting the screen and ping.
                var body = dialog.bodyLabel.label;
                table = CrewHud.Child(body.transform.parent, "CoopSeats", 0, 0, 514, 132);
                table.SetSiblingIndex(body.transform.GetSiblingIndex());
                var layout = table.gameObject.AddComponent<LayoutElement>();
                layout.minHeight = layout.preferredHeight = 132;
                string[] headers = { "Seat", "Operator", "Screen", "Ping" };
                int[] edges = { 0, 58, 280, 432, 514 };
                for (int col = 0; col < headers.Length; col++)
                {
                    for (int row = -1; row < seats.Length; row++)
                    {
                        var rect = CrewHud.Child(table, headers[col] + row, edges[col], (row + 1) * 26, edges[col + 1] - edges[col] - 4, 23);
                        var cell = rect.gameObject.AddComponent<Text>();
                        cell.font = body.font;
                        cell.fontSize = cell.resizeTextMaxSize = body.fontSize;
                        cell.resizeTextForBestFit = true;
                        cell.resizeTextMinSize = 11;
                        cell.supportRichText = cell.raycastTarget = false;
                        cell.alignment = col == 3 ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
                        if (row < 0)
                        {
                            cell.color = body.color;
                            cell.text = headers[col];
                        }
                        else cells[row, col] = cell;
                    }
                }
                active = this;
                Refresh();
            }

            void Refresh()
            {
                nextRefresh = Time.realtimeSinceStartup + 0.5f;
                for (int i = 0; i < seats.Length; i++)
                {
                    bool host = i == game.HostSlot, present = game.Players[i] != null;
                    seats[i] = game.Reservation(i);
                    bool selectable = !host && seats[i] != null;
                    cells[i, 0].text = selectable ? "[" + (i + 1) + "]" : (i + 1).ToString();
                    cells[i, 1].text = seats[i] ?? "Available";
                    cells[i, 2].text = present ? host ? "Host" : CrewPanel.ScreenName(game.Views[i]) :
                        selectable ? "Reserved" : "";
                    cells[i, 3].text = present && !host ? (game.Latency(i) * 1000).ToString("0") + " ms" : "";
                    for (int col = 0; col < 4; col++)
                        cells[i, col].color = !present ? dialog.bodyLabel.label.color :
                            col == 0 || col == 2 ? CrewHud.Signal : CrewHud.Value;
                }
            }

            bool Current => owner.session == game && game.Hosting && game.StableMap && game.Stage == Stage.Map;

            // Intercept only seat keys in this dialog, before vanilla plays its
            // invalid-key sound. All other input goes through the normal buttons.
            static void Prefix(DialogUI __instance, bool ___hasResult)
            {
                var menu = active;
                if (menu == null || ___hasResult || menu.dialog != __instance) return;
                if (!menu.Current || !__instance.IsShowing || __instance.titleLabel.label.text != Title)
                {
                    Reset();
                    return;
                }
                for (int i = 0; i < menu.seats.Length; i++)
                    if (Input.GetKeyDown(KeyCode.Alpha1 + i) || Input.GetKeyDown(KeyCode.Keypad1 + i))
                    {
                        menu.Select(i);
                        return;
                    }
                if (Time.realtimeSinceStartup >= menu.nextRefresh) menu.Refresh();
            }

            void Select(int slot)
            {
                if (slot == game.HostSlot || seats[slot] == null) return;
                selected = slot;
                dialog.CloseDialog();
            }

            internal static void Reset()
            {
                if (active?.table != null)
                {
                    active.table.gameObject.SetActive(false);
                    active.table.name = "ClosedSeats";
                    Destroy(active.table.gameObject);
                }
                active = null;
            }

            void Complete(DialogAnswer answer)
            {
                if (active != this) return;
                Reset();
                if (!Current) return;
                if (selected >= 0)
                {
                    owner.ConfirmRemoval(game, selected, seats[selected]);
                    return;
                }
                if (answer.Button == ModalWindowResult.OK && game.SetOpen(!game.Open))
                    CrewHud.Notify(owner.mod, game.Open ? "Lobby open." : "Lobby closed.");
            }
        }

        void ConfirmRemoval(Session game, int slot, string player)
        {
            if (player == null || !ReferenceEquals(game.Reservation(slot), player)) return;
            bool reserved = game.Players[slot] == null;
            string prompt = reserved ? "Release the seat reserved for " + player + "?" :
                player + "    " + (game.Latency(slot) * 1000).ToString("0") + " ms\n\nRemove this operator from the crew?";
            var result = Dialogs.Ask(mod, "Crew Management", prompt, answer =>
            {
                if (answer.Button != ModalWindowResult.Yes || session != game || !game.Hosting) return;
                if (ReferenceEquals(game.Reservation(slot), player) && reserved == (game.Players[slot] == null) &&
                    game.Remove(slot)) CrewHud.Notify(mod, player + (reserved ? " released." : " removed."));
                else CrewHud.Notify(mod, "Crew changed. Check the seat again.");
            });
            if (result.Succeeded) DialogUI.Instance.buttonPanel.SetFocusByIndex(1);
        }
    }
}
