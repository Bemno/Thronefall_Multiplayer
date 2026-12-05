using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using Rewired;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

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

    // A letter bound here must not fire while it is being typed into the chat or a lobby field, nor while a game menu
    // is open: the key may also be a menu key there (E applies), and the menus own the keyboard and player freeze.
    public static bool Pressed(ConfigEntry<KeyCode> bind) =>
        !Listening && Input.GetKeyDown(bind.Value) && !TextInputFocused() && !MenuOpen();

    private static bool MenuOpen() => UIFrameManager.instance != null && UIFrameManager.instance.ActiveFrame != null;

    private static bool TextInputFocused()
    {
        var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
        return selected != null && selected.TryGetComponent<TMP_InputField>(out var field) && field.isFocused;
    }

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

        // Vanilla destroys the previous generation's rows with a deferred Destroy, so counting children would include
        // them; continue after the last new vanilla row instead.
        var lastVanilla = vanillaButtons[vanillaButtons.Count - 1];
        var nextId = lastVanilla.GetComponent<ScrollElementID>().id + 1;
        ThronefallUIElement previous = lastVanilla.target;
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
                // On the plugin, not the menu: closing the menu mid-capture would stop a coroutine running on it and
                // leave KeyRebinder.listening set and every Rewired map disabled.
                Plugin.Instance.StartCoroutine(ListenForKey(rebinder, row));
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
            if (rebinder == null || !rebinder.isActiveAndEnabled)
            {
                break;
            }

            rebinder.remapListenTimerText.text = Mathf.RoundToInt(deadline - Time.unscaledTime).ToString();
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                break;
            }

            var key = PressedKeyboardKey();
            if (key != KeyCode.None)
            {
                row.Bind.Value = key;
                break;
            }

            yield return null;
        }

        if (rebinder != null)
        {
            rebinder.listeningToRemapPopUp.SetActive(false);
        }

        if (row.Display != null)
        {
            Refresh(row);
        }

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

// Vanilla's own ListenForRebind coroutine dies with the menu if the Controls frame is closed mid-capture (in MP the
// game keeps running behind menus, so victory, a level load or a host restart can do that), leaving listening set and
// every Rewired map disabled. Undo that when the menu goes away.
[HarmonyPatch(typeof(KeyRebinder), "OnDisable")]
public static class KeyRebinderDisablePatch
{
    private static void Postfix(KeyRebinder __instance)
    {
        if (!KeyRebinder.listening)
        {
            return;
        }

        __instance.listeningToRemapPopUp.SetActive(false);
        KeyRebinder.listening = false;
        ReInput.players.GetPlayer(0).controllers.maps.SetAllMapsEnabled(true);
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
