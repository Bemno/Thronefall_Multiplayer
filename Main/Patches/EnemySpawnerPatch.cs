using System.Collections.Generic;
using HarmonyLib;
using ThronefallMP.Components;
using ThronefallMP.Network.Packets.Game;
using UnityEngine;

namespace ThronefallMP.Patches;

public class EnemySpawnerPatch
{
	private static int _nextEnemyId;
	private static int? _loadedBalance;
	private static int _loadedEnergyCores;

    public static void Apply()
    {
	    On.EnemySpawner.Start += Start;
	    On.EnemySpawner.Update += Update;
	    On.EnemySpawner.OnStartOfTheDay += OnStartOfTheDay;
	    On.EnemySpawner.OnSave += OnSave;
	    On.EnemySpawner.OnLoad += OnLoad;
    }

    private static void OnSave(On.EnemySpawner.orig_OnSave original, EnemySpawner self, string guid)
    {
	    original(self, guid);
	    // Persist the AUTHORITATIVE shared gold (GlobalData.Internal.Balance) — the exact value the
	    // restore writes back into (EnemySpawnerPatch.Start) and the value shown on the gold counter.
	    // Previously this saved PlayerInteraction.instance.TrueBalance (the host pawn's balance), which
	    // only tracks the shared gold via a per-frame mirror; when that pawn's balance was stale/low the
	    // dawn save captured a tiny value (e.g. 8) and Retry Day wiped the team's accumulated economy.
	    // Saving GlobalData.Internal.Balance makes save and restore symmetric and removes the mirror
	    // dependency. (Host-only field, but it is also valid/zero on clients whose save we never restore.)
	    var balance = GlobalData.Internal.Balance;
	    MatchSaveLoadHandler.SaveValue(guid, "mpSharedBalance", balance);
	    MatchSaveLoadHandler.SaveValue(guid, "mpSharedEnergyCores", GlobalData.Internal.EnergyCores);
	    Plugin.Log.LogInfo($"[GoldDiag] saved mpSharedBalance={balance} wave={self.Wavenumber}");
    }

    private static void OnLoad(On.EnemySpawner.orig_OnLoad original, EnemySpawner self, string guid)
    {
	    original(self, guid);
	    var value = 0;
	    _loadedBalance = MatchSaveLoadHandler.TryLoadValue<int>(guid, "mpSharedBalance", ref value)
		    ? value
		    : (int?)null;
	    var cores = 0;
	    _loadedEnergyCores = MatchSaveLoadHandler.TryLoadValue<int>(guid, "mpSharedEnergyCores", ref cores) ? cores : 0;
    }

    private static void Start(On.EnemySpawner.orig_Start original, EnemySpawner self)
    {
	    // EnemySpawner.OnLoad (Awake-time save-load pass) zeroes goldBalanceAtStart and sets
	    // loadedBalanceFromSave on retry/continue, so both must be read before original.
	    var loadedBalanceFromSave = Traverse.Create(self).Field<bool>("loadedBalanceFromSave").Value;
	    var captured = self.goldBalanceAtStart;
	    var restored = _loadedBalance;
	    _loadedBalance = null;

	    // Zero the field so the per-player AddCoin grant only carries vanilla's start bonuses
	    // (Loan, and Royal Mint on fresh runs). On the server those still reach GlobalData once
	    // per registered player via the AddCoin hook — harmless ONLY because the branches below
	    // assign (not add) the final Balance/NetWorth, overwriting the inflated values.
	    self.goldBalanceAtStart = 0;
	    original(self);
	    var vanillaBonuses = self.goldBalanceAtStart;
	    self.goldBalanceAtStart = captured + vanillaBonuses;

	    GlobalData.LocalBalanceDelta = 0;
	    GlobalData.LocalEnergyCoreDelta = 0;
	    var restoredEnergyCores = _loadedEnergyCores;
	    _loadedEnergyCores = 0;
	    if (!Plugin.Instance.Network.Server)
	    {
		    return;
	    }

	    if (loadedBalanceFromSave)
	    {
		    // Retry/continue: vanilla grants no start gold or mint bonus and instead restores the
		    // dawn-save balance (persisted on this entity by the OnSave hook above).
		    if (restored == null)
		    {
			    Plugin.Log.LogWarning("Level loaded from save but no restored balance was captured.");
		    }

		    Plugin.Log.LogInfo($"Restoring dawn-save balance {restored ?? 0}");
		    GlobalData.Internal.Balance = restored ?? 0;
		    GlobalData.Internal.NetWorth = 0;
		    GlobalData.Internal.EnergyCores = restoredEnergyCores;
	    }
	    else
	    {
		    Plugin.Log.LogInfo($"Give starting balance {captured + vanillaBonuses}");
		    GlobalData.Internal.Balance = captured + vanillaBonuses;
		    GlobalData.Internal.NetWorth = captured + vanillaBonuses;
		    GlobalData.Internal.EnergyCores = 0;
	    }
    }

    private static void OnStartOfTheDay(On.EnemySpawner.orig_OnStartOfTheDay original, EnemySpawner self)
    {
	    Identifier.Clear(IdentifierType.Enemy);
	    _nextEnemyId = 0;

	    var treasureHunterActive = Traverse.Create(self).Field<bool>("treasureHunterActive");
	    var old = treasureHunterActive.Value;
	    treasureHunterActive.Value = false;
	    original(self);
	    treasureHunterActive.Value = old;
	    // game 2024+ replaced the single PerkManager.treasureHunterGoldAmount with per-wave amounts surfaced
	    // through EnemySpawner.GetTreasureHunterBonus(wave, out amount) (covers the two-before/one-before/final
	    // waves). Route the bonus through the synced GlobalData.Balance on the server, as before.
	    if (old && Plugin.Instance.Network.Server && self.GetTreasureHunterBonus(self.Wavenumber, out var treasureHunterBonus))
	    {
		    GlobalData.Balance += treasureHunterBonus;
	    }
    }

    private static void Update(On.EnemySpawner.orig_Update original, EnemySpawner self)
    {
        var numberOfEnemiesOnTheMap = Traverse.Create(self).Field<int>("numberOfEnemiesOnTheMap");
        Traverse.Create(self).Field<float>("lastSpawnPeriodClock").Value += Time.deltaTime;
        Traverse.Create(self).Method("SpawnPendingDeathSpawns").GetValue();
        if (!self.SpawningInProgress)
        {
            // Vanilla keeps the enemy count fresh while idle so the pacing gate below
            // does not act on a stale value when the next wave starts.
            numberOfEnemiesOnTheMap.Value =
                TagManager.instance.CountAllTaggedObjectsWithTag(TagManager.ETag.EnemyOwned);
            Traverse.Create(self).Field<float>("timeSinceSpaningEnded").Value += Time.deltaTime;
            return;
        }

        var lastSpawnPeriodDuration = Traverse.Create(self).Field<float>("lastSpawnPeriodDuration");
        lastSpawnPeriodDuration.Value += Time.deltaTime;
        // Vanilla pacing gate: hold back wave processing while too many enemies are alive.
        if (numberOfEnemiesOnTheMap.Value < Traverse.Create(self).Field<int>("pauseSpawningAtEnemyCount").Value)
        {
	        if (Plugin.Instance.Network.Server)
	        {
		        for (var i = 0; i < self.waves[self.Wavenumber].spawns.Count; i++)
		        {
			        UpdateSpawn(self.waves[self.Wavenumber].spawns[i], self.Wavenumber, i);
		        }
	        }

	        if (self.waves[self.Wavenumber].HasFinished())
	        {
		        if (!self.InfinitelySpawning)
		        {
			        self.StopSpawnAfterWaveAndReset();
		        }
		        else if (TagManager.instance.CountAllTaggedObjectsWithTag(TagManager.ETag.EnemyOwned) <= 0)
		        {
			        foreach (var spawn in self.waves[self.Wavenumber].spawns)
			        {
				        spawn.Reset(false);
			        }
		        }
	        }
        }

        numberOfEnemiesOnTheMap.Value =
            TagManager.instance.CountAllTaggedObjectsWithTag(TagManager.ETag.EnemyOwned);
        if (numberOfEnemiesOnTheMap.Value <= 0)
        {
            self.waves[self.Wavenumber].ReduceMaxDelayTillNextSpawn();
        }
    }

    // Single id source for every synced enemy spawn (regular waves and boss minion waves) so the
    // two pipelines can never hand out colliding Identifier ids. Reset in OnStartOfTheDay together
    // with Identifier.Clear(Enemy).
    internal static ushort AllocateEnemyId()
    {
	    return (ushort)_nextEnemyId++;
    }

    // Shared by the regular pipeline (UpdateSpawn) and the boss minion pipeline (SpawnPatch).
    // game 2024+ added a required NNConstraint param to GetRandomPointOnSpawnLine; pick the constraint with
    // the same 3-way priority as vanilla Spawn.Update (LargeUnit > Flying > ground).
    internal static Vector3 RollSpawnPosition(Spawn self)
    {
		var tags = self.enemyPrefab.GetComponentInChildren<TaggedObject>().Tags;
		var flying = tags.Contains(TagManager.ETag.Flying);
		var large = tags.Contains(TagManager.ETag.LargeUnit);
		var randomPointOnSpawnLine = self.GetRandomPointOnSpawnLine(
			flying,
			large
				? EnemySpawner.instance.groundConstraintLarge
				: (flying ? EnemySpawner.instance.flyingConstraint : EnemySpawner.instance.groundConstraint));

		// Vanilla god of chaos drags every spawn point toward the castle in a 5 step cycle,
		// except for exploding enemies. Spawn.godOfChaos is just a cached GodOfChaosEquipped.
		if (PerkManager.instance.GodOfChaosEquipped && !tags.Contains(TagManager.ETag.Exploding))
		{
			randomPointOnSpawnLine = Vector3.Lerp(
				randomPointOnSpawnLine,
				CastleCenter.CastleCenterPosition + (flying ? Vector3.up * 5f : Vector3.zero),
				self.SpawnedUnits % 5 / 5f);
		}

		return randomPointOnSpawnLine;
    }

    // Reserves count consecutive ids and returns the first.
    internal static ushort AllocateEnemyIds(int count)
    {
	    var first = AllocateEnemyId();
	    for (var i = 1; i < count; ++i)
	    {
		    AllocateEnemyId();
	    }

	    return first;
    }

    // A level-placed spawn whose root is a container rather than an enemy (Freifort MM1's reverse siege: each night
    // activates an "Enemy Base" holding archers and towers). Every enemy in it needs its own id, or only the host's
    // copies count: kills by other players never reached the host and the night never ended.
    private static List<TaggedObject> ContainerEnemies(GameObject root)
    {
	    var result = new List<TaggedObject>();
	    if (root.GetComponent<Hp>() != null)
	    {
		    return result;
	    }

	    foreach (var tagged in root.GetComponentsInChildren<TaggedObject>(true))
	    {
		    if (tagged.Tags.Contains(TagManager.ETag.EnemyOwned) && tagged.GetComponent<Hp>() != null)
		    {
			    result.Add(tagged);
		    }
	    }

	    return result;
    }

    internal static int SceneEnemyIdCount(Spawn self)
    {
	    if (IsSceneActivation(self) || !self.enemyPrefab.scene.isLoaded)
	    {
		    return 1;
	    }

	    return Mathf.Max(1, ContainerEnemies(self.enemyPrefab).Count);
    }

    internal static bool IsSceneActivation(Spawn self)
    {
	    return self.enemyPrefab != null && self.enemyPrefab.GetComponentInChildren<TaggedObject>() == null;
    }

    // Vanilla's TaggedObject-less branch of Spawn.Update: activate the scene object and finish the spawn, with no
    // position roll, coins or buffs. Runs on every peer from the host's packet so the activation happens together.
    // The object can be an inactive container whose enemy only becomes visible once enabled (Totend's FINAL BOSS FIGHT
    // holds the dragon); that enemy gets the packet's id so HpSync covers it and its phases stay in step on every peer.
    private static void ActivateSceneObject(Spawn self, ushort id)
    {
	    self.enemyPrefab.SetActive(true);
	    Traverse.Create(self).Field<bool>("finished").Value = true;
	    TaggedObject enemy = null;
	    foreach (var tagged in self.enemyPrefab.GetComponentsInChildren<TaggedObject>())
	    {
		    if (tagged.Tags.Contains(TagManager.ETag.EnemyOwned) && tagged.GetComponent<Hp>() != null)
		    {
			    enemy = tagged;
			    break;
		    }
	    }

	    if (enemy != null && enemy.GetComponent<Identifier>() == null)
	    {
		    enemy.gameObject.AddComponent<Identifier>().SetIdentity(IdentifierType.Enemy, id);
	    }

	    Plugin.Log.LogInfo($"Activated scene object '{self.enemyPrefab.name}'{(enemy != null ? $", enemy '{enemy.name}' id {id}" : "")}");
    }

    private static void UpdateSpawn(Spawn self, int waveNumber, int spawnIndex)
    {
	    var finished = Traverse.Create(self).Field<bool>("finished");
		if (finished.Value)
		{
			return;
		}

		var waitBeforeNextSpawn = Traverse.Create(self).Field<float>("waitBeforeNextSpawn");
		waitBeforeNextSpawn.Value -= Time.deltaTime;
		if (waitBeforeNextSpawn.Value > 0f)
		{
			return;
		}

		waitBeforeNextSpawn.Value = self.interval;
		// Boss waves also "spawn" plain scene objects with no TaggedObject (Moorweg's final wave: the intro camera
		// animation, a screen shake and an empty delay before Elara herself). Rolling a position for them threw,
		// they never finished, so the wave never ended and killing the boss did not bring dawn or victory.
		var randomPointOnSpawnLine = IsSceneActivation(self)
			? self.enemyPrefab.transform.position
			: RollSpawnPosition(self);

		var coins = 0;
		var spawnedUnits = Traverse.Create(self).Field<int>("spawnedUnits");
		var goldCoinsPerEnemy = Traverse.Create(self).Field<int[]>("goldCoinsPerEnemy");
		if (goldCoinsPerEnemy.Value.Length > spawnedUnits.Value)
		{
			coins = goldCoinsPerEnemy.Value[spawnedUnits.Value];
		}

		var packet = new EnemySpawnPacket
		{
			Wave = (byte)waveNumber,
			Spawn = (byte)spawnIndex,
			Id = AllocateEnemyIds(SceneEnemyIdCount(self)),
			Position = randomPointOnSpawnLine,
			Coins = (byte)coins,
			Elite = self.eliteEnemies
		};

		Plugin.Instance.Network.Send(packet, true);
    }

    public static void SpawnEnemy(int waveNumber, int spawnIndex, Vector3 position, ushort id, int coins, bool elite)
    {
	    var wave = EnemySpawner.instance.waves[waveNumber];
	    SpawnEnemy(wave.spawns[spawnIndex], wave.difficultyMulti, position, id, coins, elite);
    }

    // Shared spawn implementation for HandleEnemySpawn (regular waves, difficultyMulti taken from
    // the wave) and HandleBossSpawn (boss minion waves, difficultyMulti as the boss passed it to
    // Spawn.Update: 1 for Ghostqueen, the private wave's difficultyMulti for KeyframedBoss).
    public static void SpawnEnemy(Spawn self, float difficultyMulti, Vector3 position, ushort id, int coins, bool elite)
    {
		if (IsSceneActivation(self))
		{
			ActivateSceneObject(self, id);
			return;
		}

		GameObject gameObject;
		// Vanilla's test for an enemy placed in the level (activate it in place). Checking spawnLine == own transform
		// missed bosses whose spawn line is a child (Freifort's Iron Castle, Sturmklamm's Eldermoles): an inactive
		// clone was instantiated instead, the wave counted it as spawned and the final night ended in instant victory.
		if (self.enemyPrefab.scene.isLoaded)
		{
			gameObject = self.enemyPrefab;
			gameObject.SetActive(true);
			var members = ContainerEnemies(gameObject);
			if (members.Count > 0)
			{
				// The host reserved one id per member (UpdateSpawn); the hierarchy order is the same on every peer.
				for (var i = 0; i < members.Count; ++i)
				{
					if (members[i].GetComponent<Identifier>() == null)
					{
						members[i].gameObject.AddComponent<Identifier>().SetIdentity(IdentifierType.Enemy, (ushort)(id + i));
					}
				}

				Plugin.Log.LogInfo($"Activated '{gameObject.name}' with {members.Count} enemies, ids {id}..{id + members.Count - 1}");
			}
			else if (!gameObject.TryGetComponent<Identifier>(out _))
			{
				gameObject.AddComponent<Identifier>().SetIdentity(IdentifierType.Enemy, id);
			}
		}
		else
		{
			gameObject = Object.Instantiate(self.enemyPrefab, position, Quaternion.identity);
			gameObject.AddComponent<Identifier>()
				.SetIdentity(IdentifierType.Enemy, id);
			var instance = EnemySpawnManager.instance;
			if (instance.weaponOnSpawn)
			{
				instance.weaponOnSpawn.Attack(
					position + Vector3.up * instance.weaponAttackHeight,
					null,
					Vector3.forward,
					gameObject.GetComponent<TaggedObject>()
				);
			}
		}

		var singleHp = gameObject.GetComponentInChildren<Hp>();
		singleHp.coinCount = coins;
		var tags = gameObject.GetComponentInChildren<TaggedObject>().Tags;

		// The game's own post-spawn pass handles all perk buffs (turtle/tiger/falcon taunts,
		// anti-air telescope, war gods, growth/range gods) and the elite hp/dmg/material upgrade.
		Spawn.AdjustEnemyParametersAfterSpawn(gameObject, elite);

		// AdjustEnemyParametersAfterSpawn does not take the per-wave difficulty; vanilla
		// Spawn.Update folds difficultyMulti into hp and Lerp(1, multi, 0.5) into damage.
		singleHp.maxHp *= difficultyMulti;
		singleHp.SetHpToMaxHp();

		var damageMulti = Mathf.Lerp(1f, difficultyMulti, 0.5f);
		// Vanilla god of chaos forces a 3 second initial attack cooldown on non-exploding enemies.
		var godOfChaos = PerkManager.instance.GodOfChaosEquipped && !tags.Contains(TagManager.ETag.Exploding);
		foreach (var attack in gameObject.GetComponentsInChildren<AutoAttack>())
		{
			if (godOfChaos)
			{
				attack.SetCooldownTo(3f);
			}

			attack.DamageMultiplyer *= damageMulti;
		}

		// Vanilla gives every 2nd humanoid a death spawn. Host only: clients replay deaths
		// through HpSync's gated TakeDamage, so assigning this on a client too would Instantiate
		// an identifier-less ghost copy there. The host-side death spawn is still unsynced.
		// TODO(boss-minion-sync follow-up): route death-spawned enemies through a spawn packet
		// with an Identifier.
		var spawnsOnDeathAlready = DlcConfiguration.IsDlcAvailable(IDlcProvider.DlcId.CRAAGHELM)
		    && tags.Contains(TagManager.ETag.OnDeathEnemySpawner);
		if (Plugin.Instance.Network.Server
		    && PerkManager.instance.GodOfAfterlifeEquipped
		    && !spawnsOnDeathAlready
		    && self.SpawnedUnits % 2 == 0
		    && tags.Contains(TagManager.ETag.Humanoid))
		{
			singleHp.enemyToSpawnOnDeath = PerkManager.instance.godOfAfterlifeEnemy;
		}

		// Advance the same bookkeeping vanilla Spawn.Update keeps so Spawn.Finished and
		// Wave.HasFinished() observe the wave completing on every peer (the boss minion loops in
		// Ghostqueen.SpawnGhosts and KeyframedBoss.Update depend on this).
		EnemySpawner.totalEnemiesSpawnedThisWave++;
		var spawnedUnits = Traverse.Create(self).Field<int>("spawnedUnits");
		spawnedUnits.Value++;
		if (spawnedUnits.Value >= self.count)
		{
			Traverse.Create(self).Field<bool>("finished").Value = true;
		}
    }
}
