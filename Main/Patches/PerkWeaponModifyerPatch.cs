using ThronefallMP.Components;
using ThronefallMP.Utils;
using UnityEngine;

namespace ThronefallMP.Patches;

public static class PerkWeaponModifyerPatch
{
    public static void Apply()
    {
        On.PerkWeaponModifyer.Start += Start;
    }

    // Weapon-keyed modifiers follow the pawn's own synced weapon, like WeaponEquipperPatch, for every weapon.
    private static void Start(On.PerkWeaponModifyer.orig_Start original, PerkWeaponModifyer self)
    {
        var equipment = Equip.Convert(self.requiredPerk);
        if (!Plugin.Instance.Network.Online || !Equip.Weapons.Contains(equipment))
        {
            original(self);
            return;
        }

        Plugin.Log.LogInfo($"Checking PerkWeaponModifyer in '{Helpers.GetPath(self.transform)}'");
        var id = self.GetComponentInParent<Identifier>();
        if (id != null && id.Type == IdentifierType.Player &&
            Plugin.Instance.PlayerManager.Get(id.Id)?.Weapon == equipment)
        {
            self.autoAttack.weapon = self.weaponToInsert;
        }

        Object.Destroy(self);
    }
}
