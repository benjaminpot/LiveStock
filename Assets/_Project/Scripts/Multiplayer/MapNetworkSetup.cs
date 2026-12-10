using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>Portable map entry point. The marker supplies the spawn point and this component owns map spawns.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(FlowSceneMarker))]
public sealed class MapNetworkSetup : MonoBehaviour
{
    [SerializeField, Tooltip("Fusion prefabs generated relative to the player spawn when gameplay starts.")]
    NetworkWorld.SceneSpawn[] sceneObjects = System.Array.Empty<NetworkWorld.SceneSpawn>();
    [SerializeField] NetworkObject audienceApplePrefab;
    [SerializeField, Tooltip("World position of the optional apple from a spectator vote.")]
    Vector3 audienceApplePosition;

    [Header("NPC round result presentation (this map only)")]
    [SerializeField, Tooltip("Controller containing a Base Layer/Victory state for the NPC dance.")]
    RuntimeAnimatorController npcVictoryController;
    [SerializeField] AnimationClip npcVictoryClip;
    [SerializeField] AnimationClip npcDefeatClip;
    [SerializeField, Min(0.01f)] float npcResultPlaybackSpeed = 1f;
    [SerializeField] bool loopNpcVictory = true;
    [SerializeField, Tooltip("Recorded root height above the test floor; compensates the baked ragdoll's local bone positions.")]
    Vector3 npcDefeatOffset = new Vector3(0f, 0.3f, 0f);

    internal RuntimeAnimatorController NpcVictoryController => npcVictoryController;
    internal AnimationClip NpcVictoryClip => npcVictoryClip;
    internal AnimationClip NpcDefeatClip => npcDefeatClip;
    internal float NpcResultPlaybackSpeed => Mathf.Max(0.01f, npcResultPlaybackSpeed);
    internal bool LoopNpcVictory => loopNpcVictory;
    internal Vector3 NpcDefeatOffset => npcDefeatOffset;

    [Header("NPC and VR death animation")]
    [SerializeField] AnimationClip sheepDeathClip;
    [SerializeField, Min(0.01f)] float sheepDeathPlaybackSpeed = 1f;
    [SerializeField, Min(0f), Tooltip("Small final-pose hold before hiding or despawning.")]
    float sheepDeathEndHoldSeconds = 0.1f;
    [SerializeField, Tooltip("Compensates the recording root height above the test floor.")]
    Vector3 sheepDeathOffset = new Vector3(0f, 0.3f, 0f);

    internal AnimationClip SheepDeathClip => sheepDeathClip;
    internal float SheepDeathPlaybackSpeed => Mathf.Max(0.01f, sheepDeathPlaybackSpeed);
    internal Vector3 SheepDeathOffset => sheepDeathOffset;
    internal float SheepDeathDuration => sheepDeathClip != null
        ? sheepDeathClip.length / SheepDeathPlaybackSpeed + Mathf.Max(0f, sheepDeathEndHoldSeconds) : 0f;

    internal bool HasAudienceAppleSpawn => audienceApplePrefab != null;

    internal bool SpawnAudienceApple(NetworkWorld world) => SpawnAudienceApple(world, Vector3.zero);

    internal bool SpawnAudienceApple(NetworkWorld world, Vector3 offset) =>
        world.SpawnObject(audienceApplePrefab, audienceApplePosition + offset, Quaternion.identity) != null;

    [SerializeField, Min(0), Tooltip("Apples in Scene Objects (fixed offsets) the Server secretly marks as fake each round. " +
        "At least RequiredFruitCount apples always stay real. Randomly scattered apples are configured on the " +
        "child RandomNPCSpawner (Total Apples / Real Apples) instead.")]
    int fakeAppleCount;

    /// <summary>Starts this map's NPCs and configured objects after the Server enters Running.</summary>
    public void StartGameplay(NetworkWorld world)
    {
        if (!world.Object.HasStateAuthority || world.Runner.IsSceneManagerBusy
            || LobbySessionState.For(world.Runner).Phase != LobbySessionState.SessionPhase.Running) return;
        LiveStock.Multiplayer.RandomNPCSpawner.SpawnFor(world.Runner);
        // var spawn = GetComponent<FlowSceneMarker>().VRSpawnPoint;
        // if (spawn == null) return;
        var spawnedApples = new List<FruitPickup>();
        foreach (var item in sceneObjects)
            if (item.Prefab != null)
            {
                var obj = world.SpawnObject(item.Prefab, item.Offset, Quaternion.identity);
                if (obj != null && obj.TryGetComponent<FruitPickup>(out var apple)) spawnedApples.Add(apple);
            }
        AssignFakeApples(spawnedApples, world.RequiredFruitCount);
    }

    /// <summary>Randomly picks fake apples on the Server; the choice is never replicated.</summary>
    void AssignFakeApples(List<FruitPickup> spawnedApples, int requiredReal)
    {
        int wanted = LiveStock.Config.ServerConfig.Int(LiveStock.Config.ServerConfigKeys.ApplesFixedFakeCount, fakeAppleCount, 0, 64);
        int fakes = Mathf.Clamp(wanted, 0, Mathf.Max(0, spawnedApples.Count - requiredReal));
        if (fakes < wanted)
            Debug.LogWarning($"[MapNetworkSetup] Only {fakes} of {wanted} fake apples assigned so " +
                $"{requiredReal} real apples remain.", this);
        for (int i = spawnedApples.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (spawnedApples[i], spawnedApples[j]) = (spawnedApples[j], spawnedApples[i]);
        }
        for (int i = 0; i < spawnedApples.Count; i++) spawnedApples[i].SetFakeAsServer(i < fakes);
    }
}
