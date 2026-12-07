using System.Collections.Generic;
using System.Linq;
using Fusion;
using UnityEngine;

/// <summary>Server-owned player registry, avatar lifetime and pose routing for one room.</summary>
[DisallowMultipleComponent]
public sealed class NetworkWorld : NetworkBehaviour
{
    [Header("Player prefabs")]
    [SerializeField, Tooltip("Desktop avatar registered in Fusion's prefab table.")]
    NetworkObject desktopAvatarPrefab;
    [SerializeField, Tooltip("VR sheep registered in Fusion's prefab table. Created even without tracking.")]
    NetworkObject vrAvatarPrefab;
    [System.Serializable]
    public sealed class SceneSpawn
    {
        public NetworkObject Prefab;
        [Tooltip("Offset relative to the MainGame player spawn point.")]
        public Vector3 Offset;
    }
    readonly List<NetworkObject> spawnedSceneObjects = new();

    sealed class PlayerEntry
    {
        public bool IsVR;
        public bool Eliminated;
        public int Stage;
        public bool Spawning;
        public NetworkObject Avatar;
        public PlayerBodyPose Body;
        public TickTimer InputExpiry;
        public bool HasHead;
        public Vector3 HeadPosition, HeadForward;
    }

    [Header("Apples")]
    [SerializeField, Min(0.1f), Tooltip("Horizontal radius, in metres, for each player's nearby real-apple count.")]
    float nearbyAppleRadius = 2f;
    readonly List<FruitPickup> apples = new();
    readonly Dictionary<FruitPickup, PlayerRef> eaters = new();
    readonly List<PlayerRef> staleNearby = new();

    readonly Dictionary<PlayerRef, PlayerEntry> players = new();
    readonly List<PlayerRef> departed = new();
    LobbySessionState state;
    CCTVViewSwitcher cctv;
    int sceneGeneration;
    bool npcsStarted;
    [Networked] public int CollectedFruitCount { get; private set; }
    [Networked] public int RequiredFruitCount { get; private set; }
    [Networked] public int AliveVRPlayerCount { get; private set; }
    /// <summary>Real, uneaten apples within <see cref="NearbyAppleRadius"/> of each player, computed by the Server.</summary>
    [Networked, Capacity(32)] NetworkDictionary<PlayerRef, byte> NearbyRealApples => default;
    /// <summary>Set by the crazy-mode flow through <see cref="OpenEscapeGatesAsServer"/>; drives the gate guide arrow.</summary>
    [Networked] public NetworkBool EscapeGatesOpen { get; private set; }
    public bool MissionComplete => RequiredFruitCount > 0 && CollectedFruitCount >= RequiredFruitCount;
    public float NearbyAppleRadius => nearbyAppleRadius;

    /// <summary>Returns the replicated nearby real-apple count for one player (0 when unknown).</summary>
    public int NearbyRealAppleCountFor(PlayerRef player)
        => Object != null && Object.IsValid && NearbyRealApples.TryGet(player, out var count) ? count : 0;

    /// <summary>Server-only entry for the crazy-mode flow: opens the escape gates for every VR guide arrow.</summary>
    [ContextMenu("測試/開啟逃生門指示")]
    public void OpenEscapeGatesAsServer()
    {
        if (Object != null && Object.IsValid && Object.HasStateAuthority) EscapeGatesOpen = true;
    }

    public override void Spawned()
    {
        if (Object.HasStateAuthority) { RequiredFruitCount = 3; AliveVRPlayerCount = 0; }
    }
    [Header("Runtime diagnostics")]
    [SerializeField, Tooltip("Number of accepted input samples on this Server. Client replicas keep their own zero counter.")]
    int acceptedInputCount;
    public int AcceptedInputCount => acceptedInputCount;

    public int RegisteredPlayerCount => players.Count;
    public int AvatarCount => players.Values.Count(p => p.Avatar != null && p.Avatar.IsValid);
    public bool HasActiveVRPlayers => players.Any(p => p.Value.IsVR && p.Value.Stage == 2
        && !p.Value.Eliminated && Runner.ActivePlayers.Contains(p.Key));

    /// <summary>Finds the world through that Runner's replicated room object.</summary>
    public static NetworkWorld For(NetworkRunner runner) => LobbySessionState.For(runner)?.World;

    void Awake() => state = GetComponent<LobbySessionState>();

    internal void SetCctvSource(CCTVViewSwitcher source) => cctv = source;

    /// <summary>Looks up the server-owned avatar belonging to an authenticated player.</summary>
    public bool TryGetPlayer(PlayerRef player, out NetworkObject avatar)
    {
        avatar = players.TryGetValue(player, out var entry) ? entry.Avatar : null;
        return avatar != null && avatar.IsValid;
    }

    /// <summary>Registers a fixed role and moves or creates the avatar after a stage acknowledgement.</summary>
    public bool RegisterPlayer(PlayerRef player, bool isVR, int stage)
    {
        if (!Object.HasStateAuthority || !Runner.ActivePlayers.Contains(player)) return false;
        if (!players.TryGetValue(player, out var entry))
        {
            entry = new PlayerEntry { IsVR = isVR };
            players.Add(player, entry);
        }
        if (entry.IsVR != isVR) return false;
        bool changedStage = entry.Stage != stage;
        if (stage == 1) entry.Eliminated = false;
        entry.Stage = stage;
        var marker = FlowSceneMarker.For(Runner);
        var spawn = marker != null ? marker.VRSpawnPoint : null;
        if (changedStage && entry.Avatar != null && spawn != null)
        {
            Vector3 position = entry.IsVR ? marker.VRSpawnPosition(player.PlayerId) : spawn.position;
            entry.Avatar.GetComponent<NetworkTransform>().Teleport(position, spawn.rotation);
            entry.Avatar.GetComponent<NetworkTargetPose>()?.ResetPose();
        }
        EnsureAvatar(player, entry);
        return true;
    }

    /// <summary>Invalidates pending spawns while keeping each connected player's role across scenes.</summary>
    public void BeginSceneLoad()
    {
        if (!Object.HasStateAuthority) return;
        sceneGeneration++;
        LiveStock.Multiplayer.RandomNPCSpawner.DespawnFor(Runner);
        foreach (var obj in spawnedSceneObjects) if (obj != null && obj.IsValid) Runner.Despawn(obj);
        spawnedSceneObjects.Clear();
        npcsStarted = false;
        CollectedFruitCount = 0;
        RequiredFruitCount = 3;
        EscapeGatesOpen = false;
        NearbyRealApples.Clear();
        foreach (var entry in players.Values) { entry.Stage = 0; entry.Eliminated = false; InvalidateInput(entry); }
        AliveVRPlayerCount = 0;
        RPC_ResetEliminations();
    }

    /// <summary>Removes a departed player's avatar and its registration on the server.</summary>
    public void RemovePlayer(PlayerRef player)
    {
        if (!Object.HasStateAuthority || !players.Remove(player, out var entry)) return;
        if (entry.Avatar != null && entry.Avatar.IsValid) Runner.Despawn(entry.Avatar);
        RefreshAliveVRPlayerCount();
        if (state.Phase == LobbySessionState.SessionPhase.Running && !HasActiveVRPlayers) state.EndHuntersWin();
    }

    public override void FixedUpdateNetwork()
    {
        if (!Object.HasStateAuthority) return;
        if (!npcsStarted && state.Phase == LobbySessionState.SessionPhase.Running && !Runner.IsSceneManagerBusy)
        {
            npcsStarted = true;
            FlowSceneMarker.For(Runner)?.GetComponent<MapNetworkSetup>()?.StartGameplay(this);
        }
        bool allowCctvExposure = state.Phase == LobbySessionState.SessionPhase.Running &&
            !Runner.IsSceneManagerBusy && cctv != null;
        departed.Clear();
        foreach (var pair in players)
        {
            if (!Runner.ActivePlayers.Contains(pair.Key)) departed.Add(pair.Key);
            else
            {
                EnsureAvatar(pair.Key, pair.Value);
                if (Runner.TryGetInputForPlayer(pair.Key, out PlayerNetworkInput input)) ApplyInput(pair.Value, input);
                else if (pair.Value.InputExpiry.ExpiredOrNotRunning(Runner)) InvalidateInput(pair.Value);
                var entry = pair.Value;
                if (entry.IsVR && entry.Avatar != null && entry.Avatar.IsValid &&
                    entry.Avatar.TryGetComponent<VRNetworkAvatar>(out var sheep))
                {
                    bool seen = allowCctvExposure && entry.Stage == 2 && entry.Body.IsValid &&
                        cctv.IsTargetLit(entry.Body.Center, sheep.transform);
                    sheep.SetCctvExposure(seen);
                }
            }
        }
        foreach (var player in departed) RemovePlayer(player);
        RefreshAliveVRPlayerCount();
        TickApples();
    }

    /// <summary>Advances head-down eating and refreshes nearby real-apple counts on the Server.</summary>
    void TickApples()
    {
        bool running = state.Phase == LobbySessionState.SessionPhase.Running && !Runner.IsSceneManagerBusy;
        apples.Clear();
        eaters.Clear();
        if (running)
            foreach (var obj in spawnedSceneObjects)
                if (obj != null && obj.IsValid && obj.TryGetComponent<FruitPickup>(out var apple)) apples.Add(apple);

        float radiusSq = nearbyAppleRadius * nearbyAppleRadius;
        foreach (var pair in players)
        {
            var entry = pair.Value;
            bool active = running && entry.Stage == 2 && !entry.Eliminated && entry.Avatar != null && entry.Body.IsValid;
            int nearby = 0;
            FruitPickup target = null;
            float best = float.MaxValue;
            if (active)
                foreach (var apple in apples)
                {
                    if (apple.IsCollected) continue;
                    Vector3 offset = apple.transform.position - entry.Body.Center;
                    offset.y = 0f;
                    if (!apple.IsFakeOnServer && offset.sqrMagnitude <= radiusSq) nearby++;
                    if (!entry.HasHead || !apple.IsNearby(entry.Body) || !apple.IsHeadDown(entry.HeadForward)) continue;
                    float distance = (apple.transform.position - entry.HeadPosition).sqrMagnitude;
                    if (distance < best) { best = distance; target = apple; }
                }
            // The first eater found keeps the credit when two players share one apple.
            if (target != null && !eaters.ContainsKey(target)) eaters.Add(target, pair.Key);
            byte count = (byte)Mathf.Min(nearby, byte.MaxValue);
            if (!active) NearbyRealApples.Remove(pair.Key);
            else if (!NearbyRealApples.TryGet(pair.Key, out var previous) || previous != count) NearbyRealApples.Set(pair.Key, count);
        }
        staleNearby.Clear();
        foreach (var pair in NearbyRealApples) if (!players.ContainsKey(pair.Key)) staleNearby.Add(pair.Key);
        foreach (var player in staleNearby) NearbyRealApples.Remove(player);

        foreach (var apple in apples)
        {
            bool eating = eaters.TryGetValue(apple, out var eater);
            if (apple.TickEatingAsServer(eating, Runner.DeltaTime)) FinishEating(apple, eater);
        }
    }

    void FinishEating(FruitPickup apple, PlayerRef eater)
    {
        CollectedFruitCount = spawnedSceneObjects.Count(o => o != null && o.IsValid
            && o.TryGetComponent<FruitPickup>(out var a) && a.IsCollected && !a.IsPoop);
        string feedback = apple.IsPoop ? "噁！這是假蘋果"
            : MissionComplete ? "蘋果已收集完成！" : $"已收集蘋果 {CollectedFruitCount}/{RequiredFruitCount}";
        RPC_CollectFeedback(eater, feedback);
    }

    void EnsureAvatar(PlayerRef player, PlayerEntry entry)
    {
        if (entry.Avatar != null || entry.Spawning || entry.Stage == 0 || entry.Eliminated || Runner.IsSceneManagerBusy) return;
        var marker = FlowSceneMarker.For(Runner);
        if (marker == null || marker.Stage != entry.Stage || marker.VRSpawnPoint == null) return;
        var prefab = entry.IsVR ? vrAvatarPrefab : desktopAvatarPrefab;
        if (prefab != null) SpawnAvatar(player, entry, prefab, marker);
    }

    async void SpawnAvatar(PlayerRef player, PlayerEntry entry, NetworkObject prefab, FlowSceneMarker marker)
    {
        var runner = Runner;
        int generation = sceneGeneration;
        entry.Spawning = true;
        try
        {
            Vector3 position = entry.IsVR ? marker.VRSpawnPosition(player.PlayerId) : marker.VRSpawnPoint.position;
            var avatar = await runner.SpawnAsync(prefab, position, marker.VRSpawnPoint.rotation, player,
                flags: NetworkSpawnFlags.DontDestroyOnLoad);
            // A completed spawn may belong to a departed player, an earlier stage or a stopped Runner.
            bool current = this != null && Object != null && Object.IsValid && runner != null && runner.IsRunning
                && generation == sceneGeneration && players.TryGetValue(player, out var registered)
                && ReferenceEquals(registered, entry) && runner.ActivePlayers.Contains(player);
            if (current) entry.Avatar = avatar;
            else if (runner != null && runner.IsRunning && avatar != null && avatar.IsValid) runner.Despawn(avatar);
        }
        catch (System.Exception exception)
        {
            if (this != null && runner != null && runner.IsRunning) Debug.LogException(exception, this);
        }
        finally { entry.Spawning = false; }
    }

    /// <summary>Consumes tick input identified by Fusion and accepts the owner's movement result.</summary>
    void ApplyInput(PlayerEntry entry, PlayerNetworkInput input)
    {
        if (input.IsVR != entry.IsVR || entry.Eliminated || entry.Stage == 0
            || input.Stage != entry.Stage || Runner.IsSceneManagerBusy || entry.Avatar == null
            || state.Phase == LobbySessionState.SessionPhase.LoadingMainGame
            || state.Phase == LobbySessionState.SessionPhase.Ended
            || !input.HasPose || !input.Pose.IsFinite)
        {
            InvalidateInput(entry);
            return;
        }
        bool trackingValid = !entry.IsVR || input.TrackingValid;
        if (entry.IsVR) entry.Avatar.GetComponent<VRNetworkAvatar>().SetTrackingValid(trackingValid);
        // Tolerate brief packet loss, but never keep an interactive body indefinitely without input.
        entry.InputExpiry = TickTimer.CreateFromSeconds(Runner, .5f);
        // Collection uses body proximity even when one controller is unavailable for the full sheep pose.
        entry.Body = input.Body.IsValid && Vector3.Distance(input.Body.Center, input.Pose.RootPosition) < 4f
            ? input.Body : default;
        // Eating reads the headset view; desktop test clients send a lowered view while holding the eat key.
        var rootRotation = input.Pose.RootRotation.normalized;
        entry.HeadPosition = input.Pose.RootPosition + rootRotation * input.Pose.ViewHead;
        entry.HeadForward = rootRotation * input.Pose.ViewHeadRotation.normalized * Vector3.forward;
        entry.HasHead = true;
        if (entry.IsVR) entry.Avatar.GetComponent<VRNetworkAvatar>().SetPose(input.Pose);
        else entry.Avatar.transform.SetPositionAndRotation(input.Pose.RootPosition, input.Pose.RootRotation.normalized);
        acceptedInputCount++;
    }

    /// <summary>Revokes interaction and VR tracking when a sample is invalid or its grace period expires.</summary>
    void InvalidateInput(PlayerEntry entry)
    {
        entry.Body = default;
        entry.InputExpiry = default;
        entry.HasHead = false;
        if (entry.IsVR && entry.Avatar != null && entry.Avatar.IsValid)
            entry.Avatar.GetComponent<VRNetworkAvatar>().SetTrackingValid(false);
    }

    /// <summary>Accepts a VR elimination only for the currently registered avatar on State Authority.</summary>
    public bool TryEliminateVRPlayer(VRNetworkAvatar avatar)
    {
        if (!Object.HasStateAuthority || avatar == null || avatar.Object == null || !avatar.Object.IsValid
            || state.Phase != LobbySessionState.SessionPhase.Running || Runner.IsSceneManagerBusy) return false;

        PlayerRef player = avatar.Object.InputAuthority;
        if (!players.TryGetValue(player, out var entry) || !entry.IsVR || entry.Eliminated
            || entry.Stage != 2 || entry.Avatar != avatar.Object || !Runner.ActivePlayers.Contains(player)) return false;

        entry.Eliminated = true;
        entry.Body = default;
        entry.InputExpiry = default;
        entry.Avatar = null;
        bool lastPlayer = !HasActiveVRPlayers;
        if (lastPlayer) state.EndHuntersWin();
        RPC_PlayerEliminated(player, lastPlayer);
        Runner.Despawn(avatar.Object);
        RefreshAliveVRPlayerCount();
        if (cctv != null)
            cctv.BroadcastSystemMessage($"VR 玩家 {player.PlayerId} 被抓了！");
        return true;
    }

    void RefreshAliveVRPlayerCount()
    {
        if (Object.HasStateAuthority)
            AliveVRPlayerCount = players.Values.Count(p => p.IsVR && p.Stage == 2 && !p.Eliminated);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
    void RPC_PlayerEliminated(PlayerRef player, bool roundEnded)
    {
        if (Runner.LocalPlayer != player) return;
        var owner = ConnectionManager.For(Runner);
        owner?.GetComponent<PlayerGameplay>()?.MarkEliminated();
        var spectator = owner?.GetComponent<VRSpectatorController>();
        if (roundEnded) spectator?.ShowRoundResult();
        else spectator?.ShowDeathScreen();
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
    void RPC_ResetEliminations()
    {
        var owner = ConnectionManager.For(Runner);
        owner?.GetComponent<PlayerGameplay>()?.ResetEliminated();
        owner?.GetComponent<VRSpectatorController>()?.EndSpectating();
    }

    /// <summary>Creates a registered Fusion prefab on this Server and tracks its scene lifetime.</summary>
    public NetworkObject SpawnObject(NetworkObject prefab, Vector3 position, Quaternion rotation)
    {
        if (!Object.HasStateAuthority || state.Phase != LobbySessionState.SessionPhase.Running || Runner.IsSceneManagerBusy) return null;
        var obj = Runner.Spawn(prefab, position, rotation);
        if (obj != null) spawnedSceneObjects.Add(obj);
        return obj;
    }

    /// <summary>Routes an interaction from this Client's replicated world to its Server.</summary>
    public void RequestToggle(NetworkObject target)
    {
        if (Object.IsValid && target != null && target.IsValid && target.Runner == Runner) RPC_RequestToggle(target.Id);
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    void RPC_RequestToggle(NetworkId targetId, RpcInfo info = default)
    {
        if (state.Phase != LobbySessionState.SessionPhase.Running || !players.TryGetValue(info.Source, out var player)
            || player.Eliminated || player.Stage != 2 || player.Avatar == null || !Runner.TryFindObject(targetId, out var target)
            || Vector3.Distance(player.Avatar.transform.position, target.transform.position) > 3f) return;
        target.GetComponent<NetworkSwitch>()?.ToggleAsServer();
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
    void RPC_CollectFeedback(PlayerRef player, string feedback)
    {
        if (Runner.LocalPlayer == player)
            ConnectionManager.For(Runner)?.GetComponent<PlayerGameplay>()?.ShowFeedback(feedback);
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        sceneGeneration++;
        players.Clear();
    }
}
