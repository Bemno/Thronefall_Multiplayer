using HarmonyLib;
using UnityEngine;

namespace ThronefallMP.Patches;

// FinalBossDragon.SpawnSecondBossStage (Totend) moves and enables the stage 2 spawner, then runs its on-death wave
// (the Corrupt King) in a tight while(!HasFinished) loop within one frame. The wave is boss-registered, so on a
// client SpawnPatch leaves its Spawn unfinished until the host's BossSpawnPacket arrives, and that loop would never
// end. The host runs vanilla; clients do nothing here and enable the stage from the King's packet instead
// (HandleBossSpawn), so the King never becomes active on a client before he has his network id.
[HarmonyPatch(typeof(FinalBossDragon), "SpawnSecondBossStage")]
internal static class FinalBossDragonPatch
{
    private static bool Prefix()
    {
        var network = Plugin.Instance.Network;
        return !network.Online || network.Server;
    }

    // Places the stage 2 spawner where the host did and enables it, once. A no-op on the host, where vanilla
    // SpawnSecondBossStage already enabled it before spawning the King.
    public static void ActivateStage2(GameObject stage2, Vector3 position)
    {
        if (stage2.activeSelf)
        {
            return;
        }

        stage2.transform.position = position;
        stage2.SetActive(true);
    }
}
