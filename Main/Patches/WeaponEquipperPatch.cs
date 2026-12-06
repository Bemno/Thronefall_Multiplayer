using ThronefallMP.Components;
using UnityEngine;

namespace ThronefallMP.Patches;

public static class WeaponEquipperPatch
{
    public static void Apply()
    {
        On.WeaponEquipper.Start += Start;
    }

    // Vanilla arms a pawn with every weapon equipped in this machine's PerkManager, which in co-op holds only the local
    // pick (plus, before the sync fix, the host's). Arm each pawn with its own player's synced pick instead, for every
    // weapon, not only the three basic ones.
    private static void Start(On.WeaponEquipper.orig_Start original, WeaponEquipper self)
    {
        // Offline there is no weapon sync and Player.Weapon keeps its default; the loadout is vanilla's own.
        var equipment = Equip.Convert(self.requiredWeapon);
        if (!Plugin.Instance.Network.Online || !Equip.Weapons.Contains(equipment))
        {
            original(self);
            return;
        }

        var id = self.GetComponentInParent<Identifier>();
        if (id == null || id.Type != IdentifierType.Player)
        {
            Object.Destroy(self.gameObject);
            return;
        }

        var weapon = Plugin.Instance.PlayerManager.Get(id.Id)?.Weapon;
        if (weapon != equipment)
        {
            if (id.Id == Plugin.Instance.PlayerManager.LocalId && weapon != null)
            {
                Plugin.Log.LogInfo($"[WeaponDiag] local pawn skips '{self.requiredWeapon?.name}' ({(int)equipment}), synced weapon {(int)weapon.Value} = {Equip.Convert(weapon.Value)?.name}");
            }

            Object.Destroy(self.gameObject);
            return;
        }

        var interaction = self.GetComponentInParent<PlayerInteraction>();
        Plugin.Log.LogInfo($"[WeaponDiag] player {id.Id} armed with '{self.requiredWeapon.name}'");
        interaction.EquipWeapon(self.activeWeapon, self.passiveWeapon);
        self.GetComponentInParent<PlayerAttack>().AssignManualAttack(self.activeWeapon);
        self.gameObject.AddComponent<PlayerWeaponVisuals>().Init(self.visuals, self.passiveWeapon);
        self.facer.AssignAttack(self.passiveWeapon);
        Object.Destroy(self);
        ApplyCooldownPerks(interaction);
    }

    // Vanilla's tail of WeaponEquipper.Start, aimed at this pawn: RoyalForgeUpgrade's helpers only touch
    // PlayerInteraction.instance, which would hit the local pawn once per pawn.
    private static void ApplyCooldownPerks(PlayerInteraction interaction)
    {
        var perks = PerkManager.instance;
        if (perks.LightMaterialsEquipped)
        {
            PawnCooldowns.AutoAttack(interaction, perks.lightMaterialsCooldownMulti);
        }

        if (perks.SpellScrollActive)
        {
            PawnCooldowns.ManualAttack(interaction, perks.spellScrollActiveCooldownMulti);
        }
    }
}
