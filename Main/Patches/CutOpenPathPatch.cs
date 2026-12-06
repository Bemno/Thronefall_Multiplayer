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
[HarmonyPatch(typeof(CutOpenPathInteractor), "ToggleComplete")]
internal static class CutOpenPathPatch
{
    private static void Postfix(CutOpenPathInteractor __instance)
    {
        var network = Plugin.Instance.Network;
        if (!network.Online)
        {
            return;
        }

        var index = All().IndexOf(__instance);
        if (index < 0)
        {
            return;
        }

        network.Send(new TogglePathPacket
        {
            PlayerID = Plugin.Instance.PlayerManager.LocalId,
            Index = (ushort)index,
            Opened = Traverse.Create(__instance).Field<bool>("pathOpened").Value
        });
    }

    public static void Handle(CSteamID sender, TogglePathPacket packet)
    {
        var all = All();
        if (packet.Index >= all.Count)
        {
            return;
        }

        var interactor = all[packet.Index];
        var network = Plugin.Instance.Network;
        if (network.Server)
        {
            GlobalData.Balance -= Traverse.Create(interactor).Field<int>("toggleCost").Value;
            network.Send(packet);
        }
        else if (packet.PlayerID == Plugin.Instance.PlayerManager.LocalId)
        {
            GlobalData.LocalBalanceDelta = 0;
            return;
        }

        SetState(interactor, packet.Opened);
    }

    private static void SetState(CutOpenPathInteractor interactor, bool opened)
    {
        var traverse = Traverse.Create(interactor);
        if (traverse.Field<bool>("pathOpened").Value == opened)
        {
            traverse.Field<bool>("wasToggledThisDay").Value = true;
            return;
        }

        traverse.Method("ToggleCutPath").GetValue();
        traverse.Field<UnityEvent<bool>>("pathStateChanged").Value?.Invoke(traverse.Field<bool>("pathOpened").Value);
        if (TooltipManager.instance != null)
        {
            TooltipManager.instance.SetInteractorRefreshFlag();
        }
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
