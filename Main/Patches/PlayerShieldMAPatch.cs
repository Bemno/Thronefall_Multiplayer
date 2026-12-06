using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace ThronefallMP.Patches;

// The shield active (Battle Axe and its Craaghelm variant) makes PlayerMovement.instance invulnerable, and the
// Craaghelm one slows it: always the local pawn, whichever pawn cast it. Point the singleton at the caster for the
// duration of the call. Both the base and the override are patched; the saved value nests, so the outer call
// restores the local pawn.
[HarmonyPatch]
internal static class PlayerShieldMAPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var type in new[] { typeof(PlayerShieldMA), typeof(PlayerShiledExtMA) })
        {
            yield return AccessTools.DeclaredMethod(type, "EffectEnable");
            yield return AccessTools.DeclaredMethod(type, "EffectDisable");
        }
    }

    private static void Prefix(PlayerShieldMA __instance, out PlayerMovement __state)
    {
        __state = PlayerMovement.instance;
        var caster = __instance.GetComponentInParent<PlayerMovement>();
        if (caster != null)
        {
            PlayerMovement.instance = caster;
        }
    }

    private static void Finalizer(PlayerMovement __state)
    {
        PlayerMovement.instance = __state;
    }
}
