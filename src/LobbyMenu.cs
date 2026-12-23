using System;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace CoopPlay
{
    public sealed partial class Plugin
    {
        // MenuScreenClass calls Initialize and LoadMenu from its constructor.
        // MenuData is already set at that point, including when Back reloads a parent.
        abstract class OnlineMenu : MenuScreenClass
        {
            protected Plugin Owner => (Plugin)MenuData;
            int index;

            protected OnlineMenu(Plugin owner) : base(owner) { }

            protected DuskersMenuItem Row(string label, KeyCode key, string help, Action action = null)
            {
                var item = new DuskersMenuItem(label, key, _ => action?.Invoke(), index++, false)
                {
                    Description = help,
                    Disabled = action == null
                };
                MenuPanelUI.Instance.AddMenuItem(item);
                return item;
            }

            public override void LoadMenu()
            {
                index = 0;
                Build();
                base.LoadMenu();
            }

            protected abstract void Build();
        }

        sealed class ConnectionMenu : OnlineMenu
        {
            public ConnectionMenu(Plugin owner) : base(owner) { }

            protected override void Initialize()
            {
                ActiveText = "Online Play";
                IgnoreCancel = false;
                base.Initialize();
            }

            protected override void Build()
            {
                Field("[N]ame", KeyCode.N, "Operator name", 20, () => Owner.playerName, s => Owner.playerName = s);
                Row(Owner.lan ? "[L] Connection    LAN / Direct" : "[L] Connection    Online (Private)",
                    KeyCode.L, Owner.lan ? "Switch to private EOS relay." : "Switch to LAN / Direct Connect.", () =>
                    {
                        Owner.lan = !Owner.lan;
                        MenuPanelUI.Instance.Clear();
                        LoadMenu();
                    });
                Field("Pass[W]ord", KeyCode.W, "Optional lobby password", 48, () => Owner.password, s => Owner.password = s);
                if (!Owner.lan)
                {
                    Row("[H] Host Game", KeyCode.H, "Create a private lobby. Invite friends from the lobby.", () => Owner.Connect(true));
                    Row("[J] Join with Code   " + Owner.code, KeyCode.J, "Use the host's private lobby code.", () =>
                        Owner.Prompt("Private lobby code", Owner.code, 20, KeyCode.J, value =>
                        {
                            Owner.code = value;
                            Owner.Connect(false);
                        }));
                    return;
                }
                Field("[A]ddress", KeyCode.A, "Host's LAN or VPN IPv4 address", 15, () => Owner.address, s => Owner.address = s);
                Field("[P]ort", KeyCode.P, "TCP port (1-65535)", 5, () => Owner.port, s => Owner.port = s);
                Row("[F5] Host Lobby", KeyCode.F5, "Use your own LAN or VPN address to host.", () => Owner.Connect(true));
                Row("[F6] Join Lobby", KeyCode.F6, "Connect to the host at the address above.", () => Owner.Connect(false));
            }

            void Field(string label, KeyCode key, string prompt, int limit, Func<string> get, Action<string> set)
            {
                bool secret = key == KeyCode.W;
                Func<string> caption = () => label + "      " +
                    (secret ? (get().Length == 0 ? "None" : "Set") : get());
                DuskersMenuItem item = null;
                item = Row(caption(), key, prompt, () =>
                {
                    if (secret && get().Length > 0)
                    {
                        set("");
                        item.Label = caption();
                        item.Description = prompt;
                        return;
                    }
                    Owner.Prompt(prompt, get(), limit, key, value =>
                    {
                        set(value);
                        item.Label = caption();
                        if (secret) item.Description = value.Length == 0 ? prompt : "Select to clear the password.";
                    });
                });
            }

            public override void CancelMenu()
            {
                Owner.password = "";
                base.CancelMenu();
            }
        }

        sealed class LobbyMenu : OnlineMenu
        {
            DuskersMenuItem status;
            DuskersMenuItem[] roster;
            string[] previous;
            int lastSlot = -1;

            public LobbyMenu(Plugin owner) : base(owner) { }

            protected override void Initialize()
            {
                ActiveText = Owner.session.Hosting ? "Host Lobby" : "Join Lobby";
                IgnoreCancel = false;
                base.Initialize();
            }

            protected override void Build()
            {
                var game = Owner.session;
                if (game.Hosting)
                {
                    Row("[S]tart Game", KeyCode.S, "Start a new co-op campaign with the current players.", () => Owner.StartGame());
                    var saves = CampaignSlot.List();
                    if (saves.Length > 0)
                    {
                        int n = 0;
                        Func<string> title = () => "[R]esume   " + saves[n].Saved.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                        var row = Row(title(), KeyCode.R, "Continue this hosted campaign with the current players.",
                            () => Owner.StartGame(saves[n]));
                        if (saves.Length > 1)
                            Row("[C]ycle saves", KeyCode.C, "Show the next hosted campaign.", () =>
                            {
                                n = (n + 1) % saves.Length;
                                row.Label = title() + "   " + (n + 1) + "/" + saves.Length;
                            });
                    }
                }
                if (Owner.lan) Row(Owner.address + ":" + Owner.port, KeyCode.None, "");
                else
                {
                    Row("[P]rivate code    " + Owner.code, KeyCode.P,
                        "Copy the private lobby code to your clipboard.", Owner.CopyPrivateCode);
                    if (Owner.steam.Available) InviteRows();
                }
                Row("Chat [F4]", KeyCode.F4, "Read recent messages or send a message.", Owner.OpenChat);
                if (game.Hosting)
                {
                    DuskersMenuItem access = null;
                    string Admission() => game.Open ? "[O] Close lobby" : "[O] Reopen lobby";
                    access = Row(Admission(), KeyCode.O, "Control admission for new players.", () =>
                    {
                        game.SetOpen(!game.Open);
                        access.Label = Admission();
                    });
                }
                status = Row("Connecting...", KeyCode.None, "");
                roster = new DuskersMenuItem[game.Players.Length];
                previous = new string[roster.Length];
                lastSlot = -1;
                for (int i = 0; i < roster.Length; i++)
                {
                    int slot = i;
                    if (game.Hosting && slot != game.HostSlot)
                        roster[i] = Row("", KeyCode.None, "View latency or remove this operator.", () =>
                        {
                            string player = game.Players[slot];
                            if (player == null) return;
                            Dialogs.Ask(Owner.mod, "Crew management", player + "   " +
                                (game.Latency(slot) * 1000).ToString("0") + " ms RTT\nRemove this player?", answer =>
                            {
                                if (answer.Button == ModalWindowResult.Yes && game.Players[slot] == player)
                                    game.Remove(slot);
                            });
                        });
                    else roster[i] = Row("", KeyCode.None, "");
                }
                Refresh();
            }

            void InviteRows()
            {
                var friends = Owner.steam.Friends();
                if (friends.Count == 0) { Row("No online Steam friends", KeyCode.None, ""); return; }
                int index = 0;
                string Label() => "[T] Steam friend   " + friends[index].Key;
                DuskersMenuItem row = null;
                row = Row(Label(), KeyCode.T, "Select next online friend.", () =>
                {
                    index = (index + 1) % friends.Count;
                    row.Label = Label();
                });
                Row("[I] Invite Steam Friend", KeyCode.I, "Send this friend the lobby code.", () =>
                {
                    if (!Owner.session.Connected) return;
                    bool sent = Owner.steam.Invite(friends[index].Value, Owner.code);
                    Screens.Notify(Owner.mod, sent ? "Invitation sent." : "Steam invitation failed.");
                });
            }

            public void Refresh()
            {
                var game = Owner.session;
                if (!game.Connected) return;
                bool changed = lastSlot != game.Slot;
                for (int i = 0; i < roster.Length; i++)
                {
                    var player = game.Players[i];
                    if (lastSlot == game.Slot && previous[i] == player) continue;
                    previous[i] = player;
                    roster[i].Label = (i + 1) + "   " + (player ?? "Available") +
                        (i == game.HostSlot ? "   HOST" : "") + (game.Slot == i ? "   YOU" : "");
                    changed = true;
                }
                lastSlot = game.Slot;
                if (changed) status.Label = (game.Locked ? "Password protected" : "Open") +
                    "   " + game.Count + "/" + roster.Length + (game.Hosting ? "" : "   Waiting for host");
            }

            public override void CancelMenu()
            {
                if (Owner.session != null && !Owner.session.Started) Owner.Leave();
                base.CancelMenu();
            }
        }

        void DisplayChat(string text)
        {
            if (World.IsLoaded && ConsoleWindow3.Instance != null)
                MissionMessages.Local(text, ConsoleMessageType.Info);
            else Screens.Notify(mod, text, 5);
        }

        internal void ManageCrew()
        {
            var game = session;
            if (game == null || !game.Hosting || !game.StableMap || Dialogs.Visible) return;
            var names = new string[game.Players.Length];
            string text = game.Open ? "O to close admission" : "O to reopen admission";
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = game.Reservation(i);
                if (names[i] == null || i == game.HostSlot) continue;
                text += "\n" + (i + 1) + "   " + names[i] + "   " + (game.Players[i] == null ? "reserved" :
                    (game.Latency(i) * 1000).ToString("0") + " ms RTT");
            }
            Prompt(text + "\nEnter REMOVE and a seat number to release it.", "", 8, KeyCode.F6, value =>
            {
                if (session != game || !game.Hosting || !game.StableMap) return;
                if (string.Equals(value, "O", StringComparison.OrdinalIgnoreCase)) game.SetOpen(!game.Open);
                else if (value.StartsWith("REMOVE ", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(value.Substring(7), out var number) && number >= 1 && number <= names.Length &&
                    names[number - 1] == game.Reservation(number - 1) && game.Remove(number - 1))
                    Screens.Notify(mod, "Seat released.");
                else Screens.Notify(mod, "No change. Check the roster.");
            });
        }

        internal void OpenChat()
        {
            var game = session;
            if (game == null || !game.Connected || Dialogs.Visible) return;
            string[] lines = game.Chat;
            int start = Math.Max(0, lines.Length - 4);
            string recent = string.Join("\n", lines, start, lines.Length - start);
            Prompt("Crew chat\n" + recent, "", 160, KeyCode.F4, text =>
            {
                if (session == game && !game.Say(text)) Screens.Notify(mod, "Wait or enter a shorter message.");
            });
        }

        void CopyPrivateCode()
        {
            if (Dialogs.Visible) return;
            bool copied;
            try
            {
                GUIUtility.systemCopyBuffer = code;
                copied = GUIUtility.systemCopyBuffer == code;
            }
            catch (Exception) { copied = false; }

            string message = copied ? "Private code copied to your clipboard."
                : "Could not copy the private code. Select it again to retry.";
            if (!Dialogs.Warn("Private Lobby", message).Succeeded) Screens.Notify(mod, message);
        }

        void Prompt(string prompt, string initial, int limit, KeyCode key, Action<string> save)
        {
            var dialog = DialogUI.Instance;
            if (dialog == null || dialog.IsShowing) return;
            var field = dialog.inputBox.GetComponent<InputField>();
            var oldLimit = field.characterLimit;
            var oldType = field.inputType;
            var oldContent = field.contentType;
            var oldValidate = field.onValidateInput;
            GameObject temporaryEvents = null;
            dialog.ShowDialog("Online Play", prompt, ModalWindowType.OKCancelInput, Complete, 0, initial, DialogUI.Options.None);
            // The stock focus routine expects the mission's SystemEvents singleton
            // and installs a letters/digits-only validator. Focus this dialog directly.
            AccessTools.Field(typeof(DialogUI), "initialFocusOnInput").SetValue(dialog, false);
            if (EventSystem.current == null)
                temporaryEvents = new GameObject("CoopPlay input", typeof(EventSystem), typeof(StandaloneInputModule));
            field.characterLimit = limit;
            if (key == KeyCode.W) field.inputType = InputField.InputType.Password;
            field.onValidateInput = (text, index, c) =>
            {
                if (key == KeyCode.A && c == '.') return c;
                if (key == KeyCode.A || key == KeyCode.P) return c >= '0' && c <= '9' ? c : '\0';
                return c >= ' ' && c <= '~' && c != '<' && c != '>' ? c : '\0';
            };
            EventSystem.current.SetSelectedGameObject(field.gameObject);
            field.ActivateInputField();

            void Complete(ModalWindowResult result, string displayed)
            {
                // The native callback supplies the visible label, which is masked for passwords.
                string value = field.text;
                field.text = "";
                field.characterLimit = oldLimit;
                field.inputType = oldType;
                field.contentType = oldContent;
                field.onValidateInput = oldValidate;
                if (temporaryEvents != null)
                {
                    temporaryEvents.SetActive(false);
                    Destroy(temporaryEvents);
                }
                if (result == ModalWindowResult.OK && value.Trim().Length > 0)
                    save(key == KeyCode.W ? value : value.Trim());
            }
        }

    }
}
