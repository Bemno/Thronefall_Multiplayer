using System.Collections;
using HarmonyLib;
using ThronefallMP.Components;
using UnityEngine;

namespace ThronefallMP.Patches;

// Scales one pawn's attack cooldowns the way RoyalForgeUpgrade's static helpers scale PlayerInteraction.instance's.
public static class PawnCooldowns
{
    public static void AutoAttack(PlayerInteraction pawn, float multi)
    {
        if (pawn != null && pawn.AutoAttack != null)
        {
            pawn.AutoAttack.cooldownTime *= multi;
        }
    }

    public static void ManualAttack(PlayerInteraction pawn, float multi)
    {
        if (pawn == null || pawn.ManualAttack == null)
        {
            return;
        }

        if (pawn.ManualAttack is StabMA stab)
        {
            stab.maximumCooldownTime *= multi;
        }
        else
        {
            pawn.ManualAttack.cooldownTime *= multi;
        }
    }

    public static IEnumerable All()
    {
        foreach (var player in Plugin.Instance.PlayerManager.GetAllPlayers())
        {
            var pawn = player.Object != null ? player.Object.GetComponent<PlayerInteraction>() : null;
            if (pawn != null)
            {
                yield return pawn;
            }
        }
    }
}

// A finished Royal Forge research (and its save restore) runs once per machine, and vanilla then speeds up only the
// local pawn, so every other pawn kept the old cooldown on that machine. Apply it to every pawn.
[HarmonyPatch]
internal static class RoyalForgeUpgradePatch
{
    [HarmonyPatch(typeof(RoyalForgeUpgrade), nameof(RoyalForgeUpgrade.AutoAttackMulti))]
    [HarmonyPrefix]
    private static bool AutoAttackMulti(float _multi)
    {
        if (!Plugin.Instance.Network.Online)
        {
            return true;
        }

        foreach (PlayerInteraction pawn in PawnCooldowns.All())
        {
            PawnCooldowns.AutoAttack(pawn, _multi);
        }

        return false;
    }

    [HarmonyPatch(typeof(RoyalForgeUpgrade), nameof(RoyalForgeUpgrade.ManualAttackMulti))]
    [HarmonyPrefix]
    private static bool ManualAttackMulti(float _multi)
    {
        if (!Plugin.Instance.Network.Online)
        {
            return true;
        }

        foreach (PlayerInteraction pawn in PawnCooldowns.All())
        {
            PawnCooldowns.ManualAttack(pawn, _multi);
        }

        return false;
    }
}

// Pacifist Pact sits on every pawn and calls the forge helpers above, which act on all pawns (and PlayerHealthMulti on
// all registered players), so with N pawns each got the pact N times. Apply it to the pact's own pawn only.
[HarmonyPatch(typeof(PacifistPact), "Start")]
internal static class PacifistPactPatch
{
    private static bool Prefix(PacifistPact __instance)
    {
        if (!Plugin.Instance.Network.Online || !PerkManager.instance.PacifistPactEquipped)
        {
            return true;
        }

        __instance.StartCoroutine(Enable(__instance));
        return false;
    }

    private static IEnumerator Enable(PacifistPact pact)
    {
        // Vanilla waits two frames too, so the weapon equippers have armed the pawn.
        yield return null;
        yield return null;
        var perks = PerkManager.instance;
        var pawn = pact.GetComponentInParent<PlayerInteraction>();
        PawnCooldowns.AutoAttack(pawn, perks.pacifistAutoAttackMulti);
        PawnCooldowns.ManualAttack(pawn, perks.pacifistManualAttackMulti);
        var movement = pact.GetComponentInParent<PlayerMovement>();
        var hp = movement != null ? movement.Hp : null;
        if (hp != null)
        {
            hp.maxHp *= perks.pacifistHpMulti;
            hp.Heal(float.MaxValue);
        }

        // Machine-wide regen multiplier: once per machine, from the local pawn's pact.
        var data = pact.GetComponentInParent<PlayerNetworkData>();
        if (data == null || data.IsLocal)
        {
            PlayerUpgradeManager.instance.PlayerHealthRegenerationMultiplyer *= perks.pacifistHpMulti;
        }

        Object.Destroy(pact);
    }
}
