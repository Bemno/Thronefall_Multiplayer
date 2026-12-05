using System.Collections.Generic;
using HarmonyLib;
using ThronefallMP.Utils;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ThronefallMP.Network;

// Boss minion waves (Ghostqueen's ghosts, Eismoloch/KeyframedBoss' wave) live on private Spawn
// instances inside the boss components, so they cannot be addressed through EnemySpawner.waves
// indices like the regular pipeline. Instead every peer lazily builds the same index over all
// boss-reachable Spawns in the loaded scene: entries are ordered by the owning boss' hierarchy
// path and the spawn's position inside its wave, both serialized scene data and therefore
// identical on every peer. Invalidated on every scene load so a level restart (same scene name,
// fresh boss instances) rebuilds against the new objects.
public static class BossSpawnRegistry
{
    private static List<Spawn> _spawns;
    private static readonly Dictionary<Spawn, GameObject> DragonDeathSpawns = new();

    static BossSpawnRegistry()
    {
        SceneManager.sceneLoaded += (_, _) => _spawns = null;
    }

    // The final dragon's on-death wave (Totend's Corrupt King) lives inside its stage 2 spawner, which has to be
    // active before the King can be spawned on a peer. The spawner object is kept rather than the dragon: the dragon
    // is destroyed the frame it dies, often before a client receives the King's packet.
    public static GameObject DeathStage(Spawn spawn)
    {
        EnsureBuilt();
        return DragonDeathSpawns.TryGetValue(spawn, out var stage) ? stage : null;
    }

    // Returns the deterministic index of a boss-owned Spawn, or -1 if the Spawn is not reachable
    // from any boss (i.e. some other vanilla code is driving it).
    public static int GetRef(Spawn spawn)
    {
        EnsureBuilt();
        return _spawns.IndexOf(spawn);
    }

    public static Spawn Resolve(int index)
    {
        EnsureBuilt();
        return index >= 0 && index < _spawns.Count ? _spawns[index] : null;
    }

    private static void EnsureBuilt()
    {
        if (_spawns != null)
        {
            return;
        }

        DragonDeathSpawns.Clear();
        // Bosses can be inactive until triggered, so include inactive objects.
        var entries = new List<(string path, int index, Spawn spawn)>();
        foreach (var boss in Object.FindObjectsOfType<Ghostqueen>(true))
        {
            var spawn = Traverse.Create(boss).Field<Spawn>("waveToSpawn").Value;
            if (spawn != null)
            {
                entries.Add((Helpers.GetPath(boss.transform), 0, spawn));
            }
        }

        foreach (var boss in Object.FindObjectsOfType<KeyframedBoss>(true))
        {
            var wave = Traverse.Create(boss).Field<Wave>("waveToSpawn").Value;
            if (wave?.spawns == null)
            {
                continue;
            }

            for (var i = 0; i < wave.spawns.Count; ++i)
            {
                entries.Add((Helpers.GetPath(boss.transform), i, wave.spawns[i]));
            }
        }

        // Craaghelm bosses (Crystal Dragon, Construct Colossus) summon minions through InstantEnemySpawn, which
        // drives its private Wave the same way KeyframedBoss does.
        foreach (var spawner in Object.FindObjectsOfType<InstantEnemySpawn>(true))
        {
            var wave = Traverse.Create(spawner).Field<Wave>("wave").Value;
            if (wave?.spawns == null)
            {
                continue;
            }

            for (var i = 0; i < wave.spawns.Count; ++i)
            {
                entries.Add((Helpers.GetPath(spawner.transform), i, wave.spawns[i]));
            }
        }

        // Freifort's Iron Castle calls in its own reinforcement waves at 75/50/25% health.
        foreach (var spawner in Object.FindObjectsOfType<IronCastleEnemySpawning>(true))
        {
            var waves = Traverse.Create(spawner).Field<List<Wave>>("waves").Value;
            if (waves == null)
            {
                continue;
            }

            for (var w = 0; w < waves.Count; ++w)
            {
                if (waves[w]?.spawns == null)
                {
                    continue;
                }

                for (var i = 0; i < waves[w].spawns.Count; ++i)
                {
                    entries.Add((Helpers.GetPath(spawner.transform), w * 1000 + i, waves[w].spawns[i]));
                }
            }
        }

        // Totend's dragon summons a wave each time it loses a health segment, and the Corrupt King when it dies.
        foreach (var dragon in Object.FindObjectsOfType<FinalBossDragon>(true))
        {
            var path = Helpers.GetPath(dragon.transform);
            var waves = Traverse.Create(dragon).Field<List<Wave>>("waves").Value;
            if (waves != null)
            {
                for (var w = 0; w < waves.Count; ++w)
                {
                    if (waves[w]?.spawns == null)
                    {
                        continue;
                    }

                    for (var i = 0; i < waves[w].spawns.Count; ++i)
                    {
                        entries.Add((path, w * 1000 + i, waves[w].spawns[i]));
                    }
                }
            }

            var onDeath = Traverse.Create(dragon).Field<Wave>("immediateWaveOnDeath").Value;
            var stage2 = Traverse.Create(dragon).Field<GameObject>("stage2SpawnerObj").Value;
            if (onDeath?.spawns == null)
            {
                continue;
            }

            for (var i = 0; i < onDeath.spawns.Count; ++i)
            {
                entries.Add((path, 1000000 + i, onDeath.spawns[i]));
                DragonDeathSpawns[onDeath.spawns[i]] = stage2;
            }
        }

        entries.Sort((a, b) =>
        {
            var order = string.CompareOrdinal(a.path, b.path);
            return order != 0 ? order : a.index.CompareTo(b.index);
        });

        _spawns = new List<Spawn>(entries.Count);
        foreach (var entry in entries)
        {
            _spawns.Add(entry.spawn);
        }
    }
}
