using HarmonyLib;
using ThronefallMP.Components;

namespace ThronefallMP.Patches;

// Shadow Codex (Cursed Blowpipe): the passive hit registers the cursed enemy on the static CurseBlastMA.instance,
// which is whichever player pawn woke last. With several pawns every peer filed all curses under one pawn, so the
// other player's active blast found an empty list. Register the curse on the attacking pawn's own CurseBlastMA.
[HarmonyPatch(typeof(CurseEffect), nameof(CurseEffect.Effect))]
internal static class CurseEffectPatch
{
    private static bool Prefix(
        Hp _hpHit, TaggedObject _attacked, TaggedObject _attacker, float _damageMultiplyer,
        Weapon ___weaponToDamageEverybody)
    {
        var pawn = _attacker != null ? _attacker.GetComponentInParent<PlayerNetworkData>() : null;
        var blast = pawn != null ? pawn.GetComponentInChildren<CurseBlastMA>() : null;
        if (blast == null)
        {
            return true;
        }

        blast.AddCursedHp(_hpHit, ___weaponToDamageEverybody, _attacked, _damageMultiplyer);
        return false;
    }
}
