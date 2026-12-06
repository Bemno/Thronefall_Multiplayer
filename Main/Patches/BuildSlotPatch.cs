using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using ThronefallMP.Components;
using ThronefallMP.Network.Packets.PlayerCommand;
using UnityEngine;

namespace ThronefallMP.Patches;

public static class BuildSlotPatch
{
    public struct UpgradeInfo
    {
        public int Cost;
        public int EnergyCoreCost;
        public int CurrentLevel;
    }
    
    public static GameObject CoinPrefab;
    
    private static bool _disableNetworkHook; 
    
    public static void Apply()
    {
        On.BuildSlot.Start += Start;
        On.BuildSlot.OnUpgradeChoiceComplete += OnUpgradeChoiceComplete;
    }

    private static void Start(On.BuildSlot.orig_Start original, BuildSlot self)
    {
        original(self);
        if (self.ActivatorBuilding == null)
        {
            // TODO: Maybe change this to happen on SceneManager sceneLoaded instead?
            self.StartCoroutine(ProcessBuildings(self));
        }
    }

    private static IEnumerator ProcessBuildings(BuildSlot root)
    {
        yield return new WaitForEndOfFrame();
        Identifier.Clear(IdentifierType.BuildSlot);
        Identifier.Clear(IdentifierType.Building);
        Identifier.Clear(IdentifierType.Ally);
        
        Plugin.Log.LogInfo("Processing buildings");
        // Craaghelm maps nest build slots in sub-groups, so sibling indices collide; traversal order is
        // identical on every peer and gives unique ids.
        var slots = new List<BuildSlot> { root };
        var visited = new HashSet<BuildSlot>();
        ushort nextId = 0;
        // Several Craaghelm slots share respawners in their subtree; number each respawner's units once.
        var processedRespawners = new HashSet<UnitRespawnerForBuildings>();
        ushort nextAllyId = 0;
        while (slots.Count > 0)
        {
            var current = slots[0];
            slots.RemoveAt(0);
            if (!visited.Add(current))
            {
                continue;
            }
            slots.AddRange(current.IsRootOf);
            var buildingId = nextId++;
            AssignId(current, buildingId);
            foreach (var respawn in current.GetComponentsInChildren<UnitRespawnerForBuildings>(true))
            {
                if (processedRespawners.Add(respawn))
                {
                    ProcessUnits(respawn, ref nextAllyId);
                }
            }
        }

        CoinPrefab = root.buildingInteractor.coinSpawner.coinPrefab;

        // Safety net for the phantom-player root cause: a Player-tagged TaggedObject destroyed while
        // inactive never runs OnDisable, so it lingers in TagManager.bufferedPlayers as a Unity-fake-null
        // entry into the next gameplay scene (players=3 with 2 players -> gate/PushPlayer2D NREs). Runs
        // once per gameplay-scene load on every peer (only the activator-less root BuildSlot reaches here).
        if (TagManager.instance != null)
        {
            var buffered = Traverse.Create(TagManager.instance)
                .Field<List<TaggedObject>>("bufferedPlayers").Value;
            buffered?.RemoveAll(o => o == null);
        }
    }

    private static void AssignId(BuildSlot self, ushort id)
    {
        {
            var identifier = self.gameObject.AddComponent<Identifier>();
            identifier.SetIdentity(IdentifierType.BuildSlot, id);
        }
        {
            // The slot's own building Hp. The first Hp found under the slot can belong to a nested slot or a unit,
            // which made HpSync apply another building's health (e.g. 0 from an unbuilt slot) to a new wall.
            var first = self.GetComponentInChildren<Hp>(true);
            var building = Traverse.Create(self).Field<Hp>("hpParent").Value ?? first;
            if (building != first)
            {
                Plugin.Log.LogInfo($"[BuildDiag] slot {id} '{self.name}': hpParent '{building?.name}' differs from first Hp '{first?.name}'");
            }

            if (building != null && System.Array.Exists(building.GetComponents<Identifier>(), i => i.Type == IdentifierType.Building))
            {
                Plugin.Log.LogWarning($"[BuildDiag] slot {id} '{self.name}': Hp '{building.name}' already has an id, skipping");
                building = null;
            }

            if (building != null)
            {
                var identifier = building.gameObject.AddComponent<Identifier>();
                identifier.SetIdentity(IdentifierType.Building, id);
            }
        }
    }

    private static void ProcessUnits(UnitRespawnerForBuildings respawn, ref ushort nextAllyId)
    {
        for (var i = 0; i < respawn.transform.childCount; ++i)
        {
            var unit = respawn.transform.GetChild(i);
            var identifier = unit.gameObject.AddComponent<Identifier>();
            identifier.SetIdentity(IdentifierType.Ally, nextAllyId++);
        }
    }

    private static void OnUpgradeChoiceComplete(
        On.BuildSlot.orig_OnUpgradeChoiceComplete original,
        BuildSlot self,
        Choice choice)
    {
        var upgradeSelected = Traverse.Create(self).Field<BuildSlot.Upgrade>("upgradeSelected").Value;
        if (upgradeSelected == null)
        {
            // We happened to get here because we finished our choice after handling a ConfirmBuildPacket
            return;
        }

        if (self.GetComponent<Identifier>() == null)
        {
            // Ids are assigned at the end of the scene's first frame. Builds before that come from level-start scripts
            // (AncientShrinePerk builds every shrine for free) that run identically on every peer, so build locally.
            original(self, choice);
            return;
        }

        if (!_disableNetworkHook && choice != null && !Plugin.Instance.Network.Server &&
            Traverse.Create(self).Field<PlayerInteraction>("playerInteractionSelected").Value == null)
        {
            // A free build scripted by a perk (Outpost towers, Builders' Guild houses) with no player behind it. The
            // host runs the same script and confirms the build; a request from here would be charged as a purchase.
            return;
        }

        if (!_disableNetworkHook && choice != null && self.ActivatorUpgradesThis && !Plugin.Instance.Network.Server)
        {
            // Part of a group (wall pieces) that vanilla builds together with its activator. Only the activator is
            // requested and paid for; the host builds the whole group like its own build (UpgradeDependents).
            return;
        }

        if (!_disableNetworkHook && choice != null)
        {
            var buildingId = self.GetComponent<Identifier>().Id;
            var upgradeIndex = 0;
            for (; upgradeIndex < self.upgrades.Count; ++upgradeIndex)
            {
                if (self.upgrades[upgradeIndex] == upgradeSelected)
                {
                    break;
                }
            }

            var choiceIndex = 0;
            for (; choiceIndex < upgradeSelected.upgradeBranches.Count; ++choiceIndex)
            {
                if (upgradeSelected.upgradeBranches[choiceIndex].choiceDetails == choice)
                {
                    break;
                }
            }

            if (Plugin.Instance.Network.Server)
            {
                var packet = new ConfirmBuildPacket()
                {
                    BuildingId = buildingId,
                    Level = (byte)upgradeIndex,
                    Choice = (byte)choiceIndex,
                    PlayerID = Plugin.Instance.PlayerManager.LocalId
                };
                
                Plugin.Instance.Network.Send(packet, true);
            }
            else
            {
                var packet = new BuildOrUpgradePacket
                {
                    BuildingId = buildingId,
                    Level = (byte)upgradeIndex,
                    Choice = (byte)choiceIndex
                };

                Plugin.Instance.Network.Send(packet);
            }
        }
        else
        {
            original(self, choice);
        }
    }
    
    public static UpgradeInfo GetUpgradeInfo(ushort id, byte level, byte choice)
    {
        var building = Identifier.GetGameObject(IdentifierType.BuildSlot, id).GetComponent<BuildSlot>();
        var upgrade = building.upgrades[level];
        return new UpgradeInfo()
        {
            Cost = upgrade.cost,
            EnergyCoreCost = upgrade.energyCoreCost,
            // Not building.Level: for group members that returns the activator's level, which rejected valid builds.
            CurrentLevel = Traverse.Create(building).Field<int>("level").Value
        };
    }

    public static void HandleUpgrade(ushort playerId, ushort id, byte level, byte choice)
    {
        var building = Identifier.GetGameObject(IdentifierType.BuildSlot, id).GetComponent<BuildSlot>();
        if (building == null)
        {
            Plugin.Log.LogInfo($"Unable to build {id}:{level}:{choice} for {playerId}");
        }

        if (building.buildingInteractor == null)
        {
            Plugin.Log.LogInfo($"Building interactor for {id}:{level}:{choice} inactive");
            building.buildingInteractor = building.GetComponentInChildren<BuildingInteractor>(true);
        }
        
        var upgrade = building.upgrades[level];
        var branch = upgrade.upgradeBranches[choice];
        var upgradeSelected = Traverse.Create(building).Field<BuildSlot.Upgrade>("upgradeSelected");
        upgradeSelected.Value = upgrade;
        _disableNetworkHook = true;
        building.buildingInteractor.MarkAsHarvested();
        // Activator-gated / startDeactivated slots (walls, wall-towers, tiered buildings) keep their
        // root GameObject inactive until their activator's OnUpgrade event fires — which never happens
        // for a network-driven build on the non-builder peer. Without an active ancestor,
        // OnUpgradeChoiceComplete's buildingParent.SetActive(true) leaves activeInHierarchy false, so the
        // 'Main Mesh' GO stays inactive and BuildingMeshTracker.FreezeMeshWithDelay cannot StartCoroutine
        // to bake the MeshFusionPro combined mesh — the wall/building renders invisible. Mirror vanilla
        // BuildSlot.Activate()'s root-GO activation here.
        if (!building.gameObject.activeSelf)
        {
            building.gameObject.SetActive(true);
        }
        building.OnUpgradeChoiceComplete(branch.choiceDetails);
        _disableNetworkHook = false;
        upgradeSelected.Value = null;
        UpgradeDependents(building, id, choice);

        // DIAGNOSTIC (walls invisible to remote peers): report the post-build state so we can tell whether the
        // slot built logically on this peer (bpActive) but its combined wall mesh (MeshFusionPro via
        // BuildingMeshTracker) failed to re-bake. Remove once the wall sync is fixed.
        var diagParent = Traverse.Create(building).Field<GameObject>("buildingParent").Value;
        var diagTracker = Traverse.Create(building).Field<BuildingMeshTracker>("buildingMeshTracker").Value;
        var diagFuserActive = false;
        if (diagTracker != null)
        {
            var fuser = Traverse.Create(diagTracker).Field<NGS.MeshFusionPro.MeshFusionSource>("meshFuser").Value;
            diagFuserActive = fuser != null && fuser.gameObject.activeInHierarchy;
        }
        Plugin.Log.LogInfo($"[BuildDiag] built id={id} lvl={building.Level} byPlayer={playerId} local={Plugin.Instance.PlayerManager.LocalId} bpActive={(diagParent != null && diagParent.activeInHierarchy)} meshTracker={(diagTracker != null)} fuserActive={diagFuserActive}");
        if (!diagFuserActive)
        {
            LogSlotDetails(building, id, diagParent);
        }

        var focussed = Traverse.Create(building.buildingInteractor).Field<bool>("focussed");
        if (playerId == Plugin.Instance.PlayerManager.LocalId && ReleaseChoiceWaits(building))
        {
        }
        else if (building.buildingInteractor.IsWaitingForChoice)
        {
            Plugin.Log.LogInfo("Cancel choice");
            // We are waiting on choice when the building has already been built, cancel it.
            UIFrameManager.instance.CloseActiveFrame();
            ChoiceManager.instance.CancelChoice();
        }
        else switch (focussed.Value)
        {
            case true when playerId != Plugin.Instance.PlayerManager.LocalId:
            {
                Plugin.Log.LogInfo("Redo our focus");
                //Traverse.Create(building.buildingInteractor).Field<bool>("isWaitingForChoice").Value = true;
                //building.OnUpgradeChoiceComplete(null);
                var player = Plugin.Instance.PlayerManager.LocalPlayer.Object.GetComponent<PlayerInteraction>();
                building.buildingInteractor.Unfocus(player);
                break;
            }
            case true:
            {
                Traverse.Create(building.buildingInteractor).Method("BuildComplete").GetValue();
                break;
            }
        }
    }

    // Our own choice, already made: the choice coroutine has finished, so cancelling it does nothing. An interactor the
    // upgrade does not reach through OnUpgrade (a Craaghelm Royal Forge research; a group member, whose purchase goes
    // through its activator and fires OnParentUpgrade) stayed waiting for good, kept the focus and swallowed every
    // Interact press: no attack, no building.
    private static bool ReleaseChoiceWaits(BuildSlot building)
    {
        var interactors = new HashSet<BuildingInteractor>();
        if (building.buildingInteractor != null)
        {
            interactors.Add(building.buildingInteractor);
        }

        if (TagManager.instance != null)
        {
            interactors.UnionWith(TagManager.instance.playerBuildingInteractors);
        }

        var released = false;
        foreach (var interactor in interactors)
        {
            if (interactor == null || !interactor.IsWaitingForChoice)
            {
                continue;
            }

            var target = interactor.targetBuilding;
            if (interactor != building.buildingInteractor && target != building &&
                (target == null || target.ActivatorBuilding != building))
            {
                continue;
            }

            Plugin.Log.LogInfo($"Releasing the choice wait of {interactor.name}");
            Traverse.Create(interactor).Method("OnTargetUpgrade").GetValue();
            released = true;
        }

        return released;
    }

    // Vanilla TryToBuildOrUpgradeAndPay also builds the slots its activator upgrades along with it (the gate in a
    // wall). The network path only built the wall itself, so peers that did not build it had a hole where the gate
    // should be and enemies walked straight to the castle.
    private static void UpgradeDependents(BuildSlot building, ushort id, byte choice)
    {
        var level = Traverse.Create(building).Field<int>("level").Value;
        var dependents = Traverse.Create(building).Field<List<BuildSlot>>("builtSlotsThatRelyOnThisBuilding").Value;
        if (dependents == null)
        {
            return;
        }

        foreach (var dependent in dependents)
        {
            if (dependent == null || !dependent.ActivatorUpgradesThis || dependent.ActivatorBuilding != building)
            {
                continue;
            }

            var dependentLevel = Traverse.Create(dependent).Field<int>("level").Value;
            if (dependentLevel >= level || dependentLevel >= dependent.upgrades.Count)
            {
                continue;
            }

            var upgrade = dependent.upgrades[dependentLevel];
            if (upgrade.upgradeBranches.Count == 0)
            {
                continue;
            }

            var branch = upgrade.upgradeBranches[Mathf.Min(choice, upgrade.upgradeBranches.Count - 1)];
            var selected = Traverse.Create(dependent).Field<BuildSlot.Upgrade>("upgradeSelected");
            dependent.gameObject.SetActive(true);
            selected.Value = upgrade;
            _disableNetworkHook = true;
            dependent.OnUpgradeChoiceComplete(branch.choiceDetails);
            _disableNetworkHook = false;
            selected.Value = null;
            Plugin.Log.LogInfo($"[BuildDiag] slot {id}: also built dependent '{dependent.name}' to level {dependentLevel + 1}");
        }
    }

    // DIAGNOSTIC (wall parts missing on the host when a client builds): describe the slot so it can be identified.
    private static void LogSlotDetails(BuildSlot building, ushort id, GameObject buildingParent)
    {
        var path = building.name;
        for (var node = building.transform.parent; node != null; node = node.parent)
        {
            path = node.name + "/" + path;
        }

        var inactive = new List<string>();
        if (buildingParent != null)
        {
            foreach (var child in buildingParent.GetComponentsInChildren<Transform>(true))
            {
                if (!child.gameObject.activeSelf)
                {
                    inactive.Add(child.name);
                }
            }
        }

        var dependents = Traverse.Create(building).Field<List<BuildSlot>>("builtSlotsThatRelyOnThisBuilding").Value;
        var dependentInfo = new List<string>();
        if (dependents != null)
        {
            foreach (var dependent in dependents)
            {
                if (dependent != null)
                {
                    dependentInfo.Add($"{dependent.name}(upgradesThis={dependent.ActivatorUpgradesThis}, active={dependent.gameObject.activeInHierarchy})");
                }
            }
        }

        var tracker = Traverse.Create(building).Field<BuildingMeshTracker>("buildingMeshTracker").Value;
        var fuser = tracker != null ? Traverse.Create(tracker).Field<NGS.MeshFusionPro.MeshFusionSource>("meshFuser").Value : null;
        Plugin.Log.LogInfo($"[BuildDiag] slot {id} path={path} activator={(building.ActivatorBuilding != null ? building.ActivatorBuilding.name : "none")} " +
                           $"upgradesThis={building.ActivatorUpgradesThis} startDeactivated={Traverse.Create(building).Field<bool>("startDeactivated").Value} " +
                           $"gotActivated={Traverse.Create(building).Field<bool>("gotActivated").Value} fuser={(fuser != null ? fuser.name : "null")} " +
                           $"dependents=[{string.Join(", ", dependentInfo)}] inactive=[{string.Join(", ", inactive)}]");
    }

    public static void CancelBuild(ushort id)
    {
        var building = Identifier.GetGameObject(IdentifierType.BuildSlot, id).GetComponent<BuildSlot>();
        building.OnUpgradeChoiceComplete(null);
    }
}