using HarmonyLib;
using UnityEngine;

namespace ThronefallMP.Patches;

// FinalBossDragon.SpawnSecondBossStage (Totend) moves and enables the stage 2 spawner, then runs its on-death wave
// (the Corrupt King) in a tight while(!HasFinished) loop within one frame. The wave is boss-registered, so on a
// client SpawnPatch leaves its Spawn unfinished until the host's BossSpawnPacket arrives, and that loop would never
// end. Clients therefore only enable the stage and let the host's packet spawn the King. The host runs vanilla.
[HarmonyPatch(typeof(FinalBossDragon), "SpawnSecondBossStage")]
internal static class FinalBossDragonPatch
{
    private static bool Prefix(FinalBossDragon __instance)
    {
        var network = Plugin.Instance.Network;
        if (!network.Online || network.Server)
        {
            return true;
        }

        ActivateStage2(__instance);
        return false;
    }

    // Vanilla's placement of the stage 2 spawner, run once. On a client the host's King packet usually arrives before
    // the client's own copy of the dragon dies (that comes later through HpSync), so HandleBossSpawn calls this first.
    public static void ActivateStage2(FinalBossDragon dragon)
    {
        var t = Traverse.Create(dragon);
        var stage2 = t.Field<GameObject>("stage2SpawnerObj").Value;
        if (stage2 == null || stage2.activeSelf)
        {
            return;
        }

        var spawnFrom = t.Field<Transform>("spawnFromPosition").Value;
        var castleCenter = t.Field<Transform>("castleCenter").Value;
        var minDistance = t.Field<float>("minDistanceStage2").Value;
        stage2.transform.position = EnemySpawner.GetValidSpawnPointForEnemy(false, false, spawnFrom.position);
        var offset = stage2.transform.position - castleCenter.position;
        if (offset.magnitude < minDistance)
        {
            stage2.transform.position = castleCenter.position + offset.normalized * minDistance;
            stage2.transform.position = EnemySpawner.GetValidSpawnPointForEnemy(false, false, stage2.transform.position);
        }

        stage2.SetActive(true);
    }
}
