using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Steamworks;
using ThronefallMP.Network.Packets.PlayerCommand;
using UnityEngine;
using UnityEngine.Events;

namespace ThronefallMP.Patches;

// Craaghelm's coin-paid path toggles (cutting a Dwarven Bridge) only switched the path on the machine of the player
// who paid: the host, which runs the enemies' pathing, kept the old path, and its shared gold was never charged.
// The host decides: a client's toggle is a request the host accepts (charging the gold) or refuses, and every peer,
// the payer included, takes the state the host broadcasts.
[HarmonyPatch(typeof(CutOpenPathInteractor), "ToggleComplete")]
internal static class CutOpenPathPatch
{
    private static bool Prefix(CutOpenPathInteractor __instance)
    {
        if (!Plugin.Instance.Network.Online || __instance.CanBeInteractedWith)
        {
            return true;
        }

        // Another player toggled it while this hold was filling (once per day): give the coins back instead.
        var traverse = Traverse.Create(__instance);
        traverse.Field<CostDisplay>("costDisplay").Value.CancelFill(PlayerInteraction.instance);
        traverse.Field<bool>("interactionComplete").Value = true;
        return false;
    }

    private static void Postfix(CutOpenPathInteractor __instance, bool __runOriginal)
    {
        var network = Plugin.Instance.Network;
        if (!__runOriginal || !network.Online)
        {
            return;
        }

        var index = All().IndexOf(__instance);
        if (index >= 0)
        {
            network.Send(StatePacket(__instance, (ushort)index, Plugin.Instance.PlayerManager.LocalId));
        }
    }

    public static void Handle(CSteamID sender, TogglePathPacket packet)
    {
        var all = All();
        if (packet.Index >= all.Count)
        {
            return;
        }

        var interactor = all[packet.Index];
        var traverse = Traverse.Create(interactor);
        var network = Plugin.Instance.Network;
        if (network.Server)
        {
            var cost = traverse.Field<int>("toggleCost").Value;
            if (traverse.Field<bool>("pathOpened").Value != packet.Opened && interactor.CanBeInteractedWith &&
                GlobalData.Balance >= cost)
            {
                GlobalData.Balance -= cost;
                SetState(interactor, packet.Opened, true);
            }

            network.Send(StatePacket(interactor, packet.Index, packet.PlayerID));
            return;
        }

        if (packet.PlayerID == Plugin.Instance.PlayerManager.LocalId)
        {
            // Our prediction spent the coins locally; the host's balance now holds the charge, or no charge if it
            // refused.
            GlobalData.LocalBalanceDelta += traverse.Field<int>("toggleCost").Value;
        }

        SetState(interactor, packet.Opened, packet.ToggledToday);
    }

    private static TogglePathPacket StatePacket(CutOpenPathInteractor interactor, ushort index, ushort player)
    {
        var traverse = Traverse.Create(interactor);
        return new TogglePathPacket
        {
            PlayerID = player,
            Index = index,
            Opened = traverse.Field<bool>("pathOpened").Value,
            ToggledToday = traverse.Field<bool>("wasToggledThisDay").Value
        };
    }

    private static void SetState(CutOpenPathInteractor interactor, bool opened, bool toggledToday)
    {
        var traverse = Traverse.Create(interactor);
        if (traverse.Field<bool>("pathOpened").Value != opened)
        {
            traverse.Method("ToggleCutPath").GetValue();
            traverse.Field<UnityEvent<bool>>("pathStateChanged").Value?.Invoke(traverse.Field<bool>("pathOpened").Value);
            if (TooltipManager.instance != null)
            {
                TooltipManager.instance.SetInteractorRefreshFlag();
            }
        }

        traverse.Field<bool>("wasToggledThisDay").Value = toggledToday;
    }

    // Same order on every peer: by hierarchy position, not FindObjectsOfType's.
    private static List<CutOpenPathInteractor> All()
    {
        return Object.FindObjectsOfType<CutOpenPathInteractor>(true)
            .OrderBy(i => HierarchyKey(i.transform), System.StringComparer.Ordinal)
            .ToList();
    }

    private static string HierarchyKey(Transform transform)
    {
        var parts = new List<string>();
        for (var t = transform; t != null; t = t.parent)
        {
            parts.Add(t.GetSiblingIndex().ToString("D5"));
        }

        parts.Add(transform.gameObject.scene.name);
        parts.Reverse();
        return string.Join("/", parts);
    }
}
