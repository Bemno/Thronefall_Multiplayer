using HarmonyLib;
using ThronefallMP.Components;

namespace ThronefallMP.Patches;

// Craaghelm's electric weapon has the Shadow Codex flaw (see CurseEffectPatch): curses go to the static
// ElectricBlastMA.instance, the last pawn to wake. Register them on the attacking pawn's own blast.
[HarmonyPatch(typeof(ElectricCurse), nameof(ElectricCurse.Effect))]
internal static class ElectricCursePatch
{
    private static bool Prefix(
        Hp _hpHit, TaggedObject _attacked, TaggedObject _attacker, float _damageMultiplyer,
        Weapon ___weaponToDamageEverybody)
    {
        var pawn = _attacker != null ? _attacker.GetComponentInParent<PlayerNetworkData>() : null;
        var blast = pawn != null ? pawn.GetComponentInChildren<ElectricBlastMA>() : null;
        if (blast == null)
        {
            return true;
        }

        blast.AddCursedHp(_hpHit, ___weaponToDamageEverybody, _attacked, _damageMultiplyer);
        return false;
    }
}
