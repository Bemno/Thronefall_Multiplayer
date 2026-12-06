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
            Object.Destroy(self.gameObject);
            return;
        }

        var interaction = self.GetComponentInParent<PlayerInteraction>();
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
        if (perks.LightMaterialsEquipped && interaction.AutoAttack != null)
        {
            interaction.AutoAttack.cooldownTime *= perks.lightMaterialsCooldownMulti;
        }

        if (perks.SpellScrollActive && interaction.ManualAttack != null)
        {
            if (interaction.ManualAttack is StabMA stab)
            {
                stab.maximumCooldownTime *= perks.spellScrollActiveCooldownMulti;
            }
            else
            {
                interaction.ManualAttack.cooldownTime *= perks.spellScrollActiveCooldownMulti;
            }
        }
    }
}
