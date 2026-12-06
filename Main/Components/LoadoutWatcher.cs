using System.Collections.Generic;
using System.Linq;
using Steamworks;
using ThronefallMP.Network;
using ThronefallMP.Network.Packets.Game;
using ThronefallMP.Patches;
using ThronefallMP.UI;
using UnityEngine;

namespace ThronefallMP.Components;

// Drives the shared loadout popup: detects open/close edges by polling LoadoutFrames.PopupOpen,
// diff-watches PerkManager.CurrentlyEquipped for selection changes, broadcasts the loadout packets,
// and renders the weapon-pick status strip. Attached to the Plugin GameObject (always alive).
public class LoadoutWatcher : MonoBehaviour
{
    private bool _open;
    private bool _ready;
    private int _lastPlayerCount;
    private List<Equipment> _selectionSnapshot = new();
    private Equipment _weaponSnapshot = Equipment.Invalid;
    private float _diagHeartbeat;
    private bool _lastOnline;
    private bool _lastInLevelSelect;
    private bool _lastPopupOpen;

    private void Update()
    {
        var network = Plugin.Instance.Network;
        var inLevelSelect = SceneTransitionManagerPatch.InLevelSelect;
        var online = network.Online;

        // Heartbeat + state-transition logging to disambiguate "no diag lines" cases.
        var popupOpen = LoadoutFrames.PopupOpen;
        if (online != _lastOnline || inLevelSelect != _lastInLevelSelect || popupOpen != _lastPopupOpen)
        {
            _lastOnline = online;
            _lastInLevelSelect = inLevelSelect;
            _lastPopupOpen = popupOpen;
            Plugin.Log.LogInfo($"[LoadoutDiag] state online={online} inLevelSelect={inLevelSelect} " +
                $"popupOpen={popupOpen} _open={_open} {LoadoutFrames.DebugState()}");
        }

        if (online || inLevelSelect)
        {
            _diagHeartbeat += Time.deltaTime;
            if (_diagHeartbeat >= 5f)
            {
                _diagHeartbeat = 0f;
                Plugin.Log.LogInfo($"[LoadoutDiag] heartbeat online={online} inLevelSelect={inLevelSelect} " +
                    $"popupOpen={popupOpen} _open={_open} server={network.Server} {LoadoutFrames.DebugState()}");
            }
        }
        else
        {
            _diagHeartbeat = 0f;
        }

        if (!network.Online || !SceneTransitionManagerPatch.InLevelSelect)
        {
            _ready = false;
            if (_open)
            {
                // Scene changed / went offline while the popup was open; clean up silently.
                _open = false;
                LoadoutStatusStrip.Hide();
                LoadoutState.Reset();
            }
            return;
        }

        if (!_ready)
        {
            _ready = true;
            if (!network.Server)
            {
                // While joining (and during scene transitions) InLevelSelect is false and every loadout
                // packet is silently dropped — the natural "open the popup while the friend's screen is
                // still fading in" flow loses the one-and-only open broadcast. Now that this machine can
                // actually show the popup, ask the host to replay its state if one is open.
                Plugin.Log.LogInfo("[LoadoutDiag] ready, requesting loadout state");
                network.Send(new LoadoutStateRequestPacket());
            }
        }

        var open = LoadoutFrames.PopupOpen;
        if (open && !_open)
        {
            OnOpened(network);
        }
        else if (!open && _open)
        {
            OnClosed(network);
        }
        _open = open;
        if (!open)
        {
            return;
        }

        // Late join while the popup is open: the host re-broadcasts the full loadout context so the
        // new player's popup opens and converges.
        var playerCount = Plugin.Instance.PlayerManager.GetAllPlayers().Count();
        if (network.Server && _lastPlayerCount > 0 && playerCount > _lastPlayerCount)
        {
            BroadcastOpen(network);
            BroadcastSelection(network);
            // The packet carries PlayerId, so the host can speak for everyone — re-send every known
            // pick, not just its own, or the joiner's strip misses the other clients' weapons.
            foreach (var pick in LoadoutState.WeaponPicks)
            {
                network.Send(new LoadoutWeaponPacket { PlayerId = pick.Key, Weapon = pick.Value });
            }
        }
        _lastPlayerCount = playerCount;

        // A local weapon click must never be absorbed by the selection-suppress below — remote
        // selections never touch weapon entries, so the weapon diff always runs.
        var (selection, weapon) = Capture();
        if (weapon != _weaponSnapshot)
        {
            _weaponSnapshot = weapon;
            LoadoutState.WeaponPicks[Plugin.Instance.PlayerManager.LocalId] = weapon;
            network.Send(new LoadoutWeaponPacket
            {
                PlayerId = Plugin.Instance.PlayerManager.LocalId,
                Weapon = weapon
            });
        }

        if (LoadoutState.SuppressNextDiff)
        {
            // A remote selection was just applied; re-snapshot without treating it as a local edit.
            _selectionSnapshot = selection;
            LoadoutState.SuppressNextDiff = false;
            UpdateStrip();
            return;
        }

        if (!selection.SequenceEqual(_selectionSnapshot))
        {
            _selectionSnapshot = selection;
            network.Send(new LoadoutSelectionPacket { Selection = new List<Equipment>(selection) });
        }

        UpdateStrip();
    }

    private void OnOpened(Network.Network network)
    {
        CaptureSnapshot();
        _lastPlayerCount = Plugin.Instance.PlayerManager.GetAllPlayers().Count();
        LoadoutState.WeaponPicks[Plugin.Instance.PlayerManager.LocalId] = _weaponSnapshot;

        var remote = LoadoutState.RemoteOpenPending;
        // Consume BOTH pendings: a remote open+close handled in the same packet pump produces no UI
        // edge, and a leaked flag would misclassify this (or a later) edge.
        LoadoutState.RemoteOpenPending = false;
        LoadoutState.RemoteClosePending = false;
        Plugin.Log.LogInfo($"[LoadoutDiag] open edge remote={remote} level=" +
            (LevelInteractor.lastActiveLevelInfo != null ? LevelInteractor.lastActiveLevelInfo.sceneName : "null"));
        if (remote)
        {
            // Opened because another player opened it: publish only our own weapon pick; the opener's
            // selection broadcast is authoritative for the shared perks/mutators.
            BroadcastWeapon(network);
        }
        else
        {
            // We initiated: tell everyone to open, and publish the full initial state.
            BroadcastOpen(network);
            BroadcastSelection(network);
            BroadcastWeapon(network);
        }

        LoadoutStatusStrip.Show();
        UpdateStrip();
    }

    // ESC semantics: a local ESC from the grid only pops back to the level-select frame — no close
    // edge, no packet — and the vanilla cancel-revert that fires then is diff-broadcast like any local
    // edit, so "revert wins for all". Remote closes lock the loadout in first (LoadoutFrames) and
    // revert nothing.
    private void OnClosed(Network.Network network)
    {
        var remote = LoadoutState.RemoteClosePending;
        LoadoutState.RemoteClosePending = false;
        LoadoutState.RemoteOpenPending = false;
        Plugin.Log.LogInfo($"[LoadoutDiag] close edge remote={remote}");
        if (!remote)
        {
            network.Send(new LoadoutClosePacket());
        }

        LoadoutStatusStrip.Hide();
        LoadoutState.WeaponPicks.Clear();
        // The close path never reaches the suppress block, so a flag set by HandleLoadoutClose would
        // otherwise leak into the next open.
        LoadoutState.SuppressNextDiff = false;
    }

    private void BroadcastOpen(Network.Network network)
    {
        var info = LevelInteractor.lastActiveLevelInfo;
        if (info != null)
        {
            if (network.Server)
            {
                // The join-time list goes stale as the host unlocks more during the session.
                network.Send(PacketHandler.BuildHostUnlocksPacket());
            }

            network.Send(new LoadoutOpenPacket { Scene = info.sceneName });
        }
    }

    private void BroadcastSelection(Network.Network network)
    {
        network.Send(new LoadoutSelectionPacket { Selection = new List<Equipment>(_selectionSnapshot) });
    }

    private void BroadcastWeapon(Network.Network network)
    {
        network.Send(new LoadoutWeaponPacket
        {
            PlayerId = Plugin.Instance.PlayerManager.LocalId,
            Weapon = _weaponSnapshot
        });
    }

    // Snapshot = (sorted non-weapon Equipment list, the single local weapon or Invalid).
    private (List<Equipment> selection, Equipment weapon) Capture()
    {
        var selection = new List<Equipment>();
        var weapon = Equipment.Invalid;
        if (PerkManager.instance != null)
        {
            foreach (var item in PerkManager.instance.CurrentlyEquipped)
            {
                var equipment = Equip.Convert(item.name);
                if (equipment == Equipment.Invalid)
                {
                    continue;
                }

                if (Equip.Weapons.Contains(equipment))
                {
                    weapon = equipment;
                }
                else
                {
                    selection.Add(equipment);
                }
            }
        }

        selection.Sort();
        return (selection, weapon);
    }

    private void CaptureSnapshot()
    {
        (_selectionSnapshot, _weaponSnapshot) = Capture();
    }

    private void UpdateStrip()
    {
        var parts = new List<string>();
        foreach (var player in Plugin.Instance.PlayerManager.GetAllPlayers())
        {
            var name = SteamFriends.GetFriendPersonaName(player.SteamID);
            LoadoutState.WeaponPicks.TryGetValue(player.Id, out var pick);
            var weaponName = "—";
            if (pick != Equipment.Invalid)
            {
                var equippable = Equip.Convert(pick);
                weaponName = equippable != null ? equippable.displayName : pick.ToString();
            }
            parts.Add($"{name}: {weaponName}");
        }

        LoadoutStatusStrip.SetText(string.Join("   ·   ", parts));
    }
}
