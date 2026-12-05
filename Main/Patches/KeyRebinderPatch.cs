using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using Rewired;
using UnityEngine;

namespace ThronefallMP.Patches;

// The mod's own hotkeys, rebindable from the game's Controls menu. Rewired actions are fixed in the game's data,
// so these are plain Unity KeyCodes stored in the BepInEx config and shown as extra rows under the vanilla ones.
public static class ModKeybinds
{
    private static ConfigEntry<KeyCode> _openChat;
    private static ConfigEntry<KeyCode> _playerList;

    public static ConfigEntry<KeyCode> OpenChat =>
        _openChat ??= Plugin.Instance.Config.Bind("Controls", "OpenChat", KeyCode.Return, "Key that opens the chat box.");

    public static ConfigEntry<KeyCode> PlayerList =>
        _playerList ??= Plugin.Instance.Config.Bind("Controls", "PlayerList", KeyCode.BackQuote,
            "Key that toggles the player list and the invite button.");

    // True while the Controls menu waits for a key, so the key being bound does not also trigger its action.
    public static bool Listening => KeyRebinder.listening;

    public static bool Pressed(ConfigEntry<KeyCode> bind) => !Listening && Input.GetKeyDown(bind.Value);

    public static string DisplayName(KeyCode key) => key switch
    {
        KeyCode.Return => "Enter",
        KeyCode.KeypadEnter => "Num Enter",
        KeyCode.BackQuote => "~",
        KeyCode.None => "﹘",
        >= KeyCode.Alpha0 and <= KeyCode.Alpha9 => ((int)(key - KeyCode.Alpha0)).ToString(),
        _ => key.ToString()
    };
}

[HarmonyPatch(typeof(KeyRebinder), nameof(KeyRebinder.RegenerateButtons))]
public static class KeyRebinderRegeneratePatch
{
    private class Row
    {
        public ConfigEntry<KeyCode> Bind;
        public TMPro.TextMeshProUGUI Display;
    }

    private static readonly List<Row> Rows = new();

    private static void Postfix(KeyRebinder __instance)
    {
        Rows.Clear();
        var vanillaButtons = __instance.buttons;
        if (vanillaButtons.Count == 0)
        {
            return;
        }

        var nextId = __instance.buttonParent.GetComponentsInChildren<ScrollElementID>(true).Length;
        ThronefallUIElement previous = vanillaButtons[vanillaButtons.Count - 1].target;
        previous.botNav = AddRow(__instance, "Open Chat (Multiplayer)", ModKeybinds.OpenChat, ref nextId, previous);
        previous = previous.botNav;
        previous.botNav = AddRow(__instance, "Player List (Multiplayer)", ModKeybinds.PlayerList, ref nextId, previous);
        previous = previous.botNav;
        previous.botNav = __instance.tabButton;
        __instance.tabButton.topNav = previous;
        __instance.GetComponentInParent<UIFrame>().RefetchManagedElements();
    }

    private static ThronefallUIElement AddRow(
        KeyRebinder rebinder, string label, ConfigEntry<KeyCode> bind, ref int nextId, ThronefallUIElement previous)
    {
        var template = UnityEngine.Object.Instantiate(rebinder.buttonPrefab, rebinder.buttonParent);
        var target = template.target;
        var indicator = template.selectionIndicator;
        var row = new Row { Bind = bind, Display = template.displayKeyboard };
        template.displayMouse.text = ModKeybinds.DisplayName(KeyCode.None);
        template.displayController.text = ModKeybinds.DisplayName(KeyCode.None);
        // ControlMapButton.Start would wire onApply to a Rewired rebind of a null action; drop it before it runs.
        UnityEngine.Object.DestroyImmediate(template);

        indicator.SetActive(false);
        target.onSelectionStateChange.AddListener(() =>
            indicator.SetActive(target.CurrentState == ThronefallUIElement.SelectionState.Selected));
        target.onApply.AddListener(() =>
        {
            if (!KeyRebinder.listening)
            {
                rebinder.StartCoroutine(ListenForKey(rebinder, row));
            }
        });
        target.SetOriginalString(label);
        target.topNav = previous;
        target.gameObject.AddComponent<ScrollElementID>().id = nextId++;
        Rows.Add(row);
        Refresh(row);
        return target;
    }

    private static void Refresh(Row row)
    {
        row.Display.text = ModKeybinds.DisplayName(row.Bind.Value);
    }

    public static void RefreshAll()
    {
        foreach (var row in Rows)
        {
            Refresh(row);
        }
    }

    // Mirrors KeyRebinder.ListenForRebind: same popup, 3 s timeout, gameplay input disabled meanwhile.
    // Escape cancels, since it also closes menus and would be a trap as the chat key.
    private static IEnumerator ListenForKey(KeyRebinder rebinder, Row row)
    {
        KeyRebinder.listening = true;
        var player = ReInput.players.GetPlayer(0);
        player.controllers.maps.SetAllMapsEnabled(false);
        rebinder.listeningToRemapPopUp.SetActive(true);
        yield return new WaitForSecondsRealtime(0.1f);

        var deadline = Time.unscaledTime + 3f;
        while (Time.unscaledTime < deadline)
        {
            rebinder.remapListenTimerText.text = Mathf.RoundToInt(deadline - Time.unscaledTime).ToString();
            var key = PressedKeyboardKey();
            if (key == KeyCode.Escape)
            {
                break;
            }

            if (key != KeyCode.None)
            {
                row.Bind.Value = key;
                break;
            }

            yield return null;
        }

        rebinder.listeningToRemapPopUp.SetActive(false);
        Refresh(row);
        yield return new WaitForSecondsRealtime(0.1f);
        KeyRebinder.listening = false;
        player.controllers.maps.SetAllMapsEnabled(true);
    }

    private static KeyCode PressedKeyboardKey()
    {
        if (!Input.anyKeyDown)
        {
            return KeyCode.None;
        }

        foreach (KeyCode key in Enum.GetValues(typeof(KeyCode)))
        {
            // Keyboard only: mouse buttons start at Mouse0, joystick buttons after them.
            if (key != KeyCode.None && key < KeyCode.Mouse0 && Input.GetKeyDown(key))
            {
                return key;
            }
        }

        return KeyCode.None;
    }
}

[HarmonyPatch(typeof(KeyRebinder), nameof(KeyRebinder.TriggerControlsReset))]
public static class KeyRebinderResetPatch
{
    private static void Postfix()
    {
        ModKeybinds.OpenChat.Value = (KeyCode)ModKeybinds.OpenChat.DefaultValue;
        ModKeybinds.PlayerList.Value = (KeyCode)ModKeybinds.PlayerList.DefaultValue;
        KeyRebinderRegeneratePatch.RefreshAll();
    }
}
