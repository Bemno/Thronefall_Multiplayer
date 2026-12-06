using HarmonyLib;
using ThronefallMP.Components;

namespace ThronefallMP.Patches;

// Craaghelm's Barrage active initialises only if this machine's PerkManager holds its weapon (only the local pick in
// co-op) and caches PlayerMovement.instance (the local pawn) as the mover. For another player's pawn, check that
// pawn's own synced weapon instead and cache that pawn's movement.
[HarmonyPatch(typeof(BarrageMA), nameof(BarrageMA.Start))]
internal static class BarrageMAPatch
{
    private struct State
    {
        public PlayerMovement Local;
        public Equippable Added;
    }

    private static void Prefix(BarrageMA __instance, out State __state)
    {
        __state = new State { Local = PlayerMovement.instance };
        if (!Plugin.Instance.Network.Online)
        {
            return;
        }

        var caster = __instance.GetComponentInParent<PlayerMovement>();
        if (caster != null)
        {
            PlayerMovement.instance = caster;
        }

        var equipper = Traverse.Create(__instance).Field<WeaponEquipper>("weaponEquipper").Value;
        var id = __instance.GetComponentInParent<Identifier>();
        if (equipper == null || equipper.requiredWeapon == null || id == null || id.Type != IdentifierType.Player ||
            PerkManager.IsEquipped(equipper.requiredWeapon))
        {
            return;
        }

        if (Plugin.Instance.PlayerManager.Get(id.Id)?.Weapon == Equip.Convert(equipper.requiredWeapon))
        {
            PerkManager.instance.CurrentlyEquipped.Add(equipper.requiredWeapon);
            __state.Added = equipper.requiredWeapon;
        }
    }

    private static void Finalizer(State __state)
    {
        PlayerMovement.instance = __state.Local;
        if (__state.Added != null)
        {
            PerkManager.instance.CurrentlyEquipped.Remove(__state.Added);
        }
    }
}
