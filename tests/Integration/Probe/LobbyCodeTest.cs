using System.Collections.Generic;
using CoopPlay;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    // Keep the isolated games from overwriting the user's desktop clipboard.
    [HarmonyPatch(typeof(CoopPlay.Plugin), "CopyPrivateCode")]
    static class Clipboard
    {
        public static string Value;
        public static bool Blocked;

        static void Write(string text) { if (!Blocked) Value = text; }
        static string Read() => Value;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var setter = AccessTools.PropertySetter(typeof(GUIUtility), "systemCopyBuffer");
            var getter = AccessTools.PropertyGetter(typeof(GUIUtility), "systemCopyBuffer");
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(setter)) instruction.operand = AccessTools.Method(typeof(Clipboard), nameof(Write));
                if (instruction.Calls(getter)) instruction.operand = AccessTools.Method(typeof(Clipboard), nameof(Read));
                yield return instruction;
            }
        }
    }

    void CheckLobbyCode()
    {
        Check(!Rows.Exists(row => row.Text?.underlyingMenuItem?.ShortcutKey == KeyCode.P), "LAN copy action");
        new Harmony("test.coopplay.clipboard").PatchAll(typeof(Clipboard));
        var mod = (ModContext)AccessTools.Field(typeof(CoopPlay.Plugin), "mod").GetValue(plugin);
        DialogRequest notice = null;
        Dialogs.Opening.Subscribe(mod, request => notice = request);

        // Exercise both private lobby menus while keeping the test session on loopback.
        var lobby = GameMenus.Current;
        var lan = AccessTools.Field(typeof(CoopPlay.Plugin), "lan");
        var code = AccessTools.Field(typeof(CoopPlay.Plugin), "code");
        string expected = JoinCode.Generate();
        lan.SetValue(plugin, false);
        code.SetValue(plugin, expected);
        MenuPanelUI.Instance.Clear();
        lobby.LoadMenu();
        Check(Rows.Exists(row => row.Text?.underlyingMenuItem?.ShortcutKey == KeyCode.P &&
            row.Text.underlyingMenuItem.Label.Contains(expected)), "Private code missing");
        foreach (bool blocked in new[] { true, false })
        {
            Clipboard.Blocked = blocked;
            notice = null;
            Select(KeyCode.P);
            Check(Clipboard.Value == (blocked ? null : expected), "Clipboard content");
            Check(Dialogs.Visible && notice?.Kind == ModalWindowType.OK &&
                notice.Text.Contains(blocked ? "Could not copy" : "copied to your clipboard"), "Copy feedback");
            AccessTools.Method(typeof(DialogUI), "CloseDialogWithResult")
                .Invoke(DialogUI.Instance, new object[] { ModalWindowResult.OK });
            Check(!Dialogs.Visible && GameMenus.Current == lobby, "Copy dialog left the lobby");
        }
        lan.SetValue(plugin, true);
        code.SetValue(plugin, "");
        MenuPanelUI.Instance.Clear();
        lobby.LoadMenu();
        Log("Private lobby copy, failure, retry and OK passed");
    }
}
