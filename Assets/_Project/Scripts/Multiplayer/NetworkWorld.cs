using System.Collections.Generic;
using System.Linq;
using Fusion;
using UnityEngine;
using LiveStock.Config;
using LiveStock.Items;

/// <summary>Server-owned player registry, avatar lifetime and pose routing for one room.</summary>
[DisallowMultipleComponent]
public sealed partial class NetworkWorld : NetworkBehaviour
{
    [Header("Player prefabs")]
    [SerializeField, Tooltip("Desktop avatar registered in Fusion's prefab table.")]
    NetworkObject desktopAvatarPrefab;
    [SerializeField, Tooltip("VR sheep registered in Fusion's prefab table. Created even without tracking.")]
    NetworkObject vrAvatarPrefab;
    [SerializeField] ItemUseManager projectileVisualCatalog;
    [System.Serializable]
    public sealed class SceneSpawn
    {
        public NetworkObject Prefab;
        [Tooltip("Offset relative to the MainGame player spawn point.")]
        public Vector3 Offset;
    }
    private const int DefaultStartingFruitGoal = 3;
    // Effective per-round rules: Inspector values overridden by server_config.yml (see ApplyServerConfig).
    int startingFruitGoal = DefaultStartingFruitGoal;
    float activeSprintDuration, activeSprintMultiplier, activeInvincibilityDuration,
        activeEscapeSprintDuration, activeEscapeSprintMultiplier;
    readonly List<NetworkObject> spawnedSceneObjects = new();

    sealed class PlayerEntry
    {
        public bool IsVR;
        public string DisplayName;
        public int SkinIndex; // Validated sheep skin from the connection token (VR players).
        public bool Eliminated;
        public int Stage;
        public bool Spawning;
        public NetworkObject Avatar;
        public PlayerBodyPose Body;
        public TickTimer InputExpiry;
        public Vector3 PreviousBodyCenter;
        public bool HasPreviousBodyCenter;
        public int PersonalAppleCount;
        public int ShieldCharges;
        public int SprintCharges;
        public bool SprintActive;
        public bool ShieldInvincible;
        public bool EscapeSprintActive;
        public TickTimer SprintTimer;
        public TickTimer InvincibilityTimer;
        public TickTimer EscapeSprintTimer;
    
        public bool HasHead;
        public Vector3 HeadPosition, HeadForward;

        // Server admin rescue bookkeeping (never replicated).
        public bool HasStillAnchor;
        public Vector3 StillAnchor;
        public float StillSince;
        public bool AdminTeleportPending;
        public Vector3 AdminTeleportTarget;
        public TickTimer AdminTeleportTimer;
    }

    [Header("Apples")]
    [SerializeField, Min(0.1f), Tooltip("Horizontal radius, in metres, for each player's nearby real-apple count.")]
    float nearbyAppleRadius = 2f;
    readonly List<FruitPickup> apples = new();
    readonly Dictionary<FruitPickup, PlayerRef> eaters = new();
    readonly List<PlayerRef> staleNearby = new();

    readonly Dictionary<PlayerRef, PlayerEntry> players = new();
    readonly List<PlayerRef> departed = new();
    readonly List<(PlayerRef Player, NetworkObject Avatar, TickTimer Timer)> dyingAvatars = new();

    void TickDyingAvatars()
    {
        for (int i = dyingAvatars.Count - 1; i >= 0; i--)
        {
            var dying = dyingAvatars[i];
            if (dying.Avatar != null && dying.Avatar.IsValid && !dying.Timer.ExpiredOrNotRunning(Runner)) continue;
            if (dying.Avatar != null && dying.Avatar.IsValid) Runner.Despawn(dying.Avatar);
            dyingAvatars.RemoveAt(i);
        }
    }

    void ClearDyingAvatars(PlayerRef? player = null)
    {
        for (int i = dyingAvatars.Count - 1; i >= 0; i--)
        {
            var dying = dyingAvatars[i];
            if (player.HasValue && dying.Player != player.Value) continue;
            if (dying.Avatar != null && dying.Avatar.IsValid) Runner.Despawn(dying.Avatar);
            dyingAvatars.RemoveAt(i);
        }
    }

    LobbySessionState state;
    CCTVViewSwitcher cctv;
    [Header("Gameplay Audio")]
    [SerializeField] AudioClip arrowShotClip;
    [SerializeField] AudioClip sniperShotClip;
    [SerializeField] AudioClip bombExplosionClip;
    [SerializeField] AudioClip playerHitClip;
    [SerializeField] AudioClip spotlightDetectedClip;
    AudioSource playerHitAudio;

    enum SpatialSound { Arrow, Sniper, Spotlight }
    FlowSceneMarker visualSceneMarker;
    CrazyModeLightingController sceneLightingController;
    int sceneGeneration;
    bool npcsStarted;
    NetworkEscapeGate[] escapeGates;
    [Networked] public NetworkBool GatesOpening { get; private set; }
    [Networked] public TickTimer GateOpenTimer { get; private set; }
    [Networked] public int CollectedFruitCount { get; private set; }
    [Networked] public int RequiredFruitCount { get; private set; }
    [Networked] public int AliveVRPlayerCount { get; private set; }
    /// <summary>Real, uneaten apples within <see cref="NearbyAppleRadius"/> of each player, computed by the Server.</summary>
    [Networked, Capacity(32)] NetworkDictionary<PlayerRef, byte> NearbyRealApples => default;
    /// <summary>
    /// Server-chosen spawn slot per player for the current scene: a random point from
    /// <see cref="FlowSceneMarker.RandomSpawnPoints"/>, or the lowest free place in the line when the scene has none.
    /// Slots (not PlayerIds) keep the line compact after players leave and rejoin with new, larger PlayerIds.
    /// </summary>
    [Networked, Capacity(16)] NetworkDictionary<PlayerRef, byte> SpawnSlots => default;
    readonly List<int> freeSpawnSlots = new();
    /// <summary>Server-validated display name per connected player; outlives avatar respawns between stages.</summary>
    [Networked, Capacity(16)] NetworkDictionary<PlayerRef, NetworkString<_32>> PlayerNames => default;

    /// <summary>Player's display name, or "玩家 N" when no name was registered.</summary>
    public string PlayerLabel(PlayerRef player)
    {
        string name = DisplayNameFor(player);
        return string.IsNullOrWhiteSpace(name) ? $"玩家 {player.PlayerId}" : name;
    }

    /// <summary>Returns a player's replicated name, or "" before the Server registers it.</summary>
    public string DisplayNameFor(PlayerRef player)
        => Object != null && Object.IsValid && PlayerNames.TryGet(player, out var name) ? name.ToString() : string.Empty;
    // The standard two hunters can have at most 60 shots flying (6 s at 0.2 s per shot).
    [Networked, Capacity(64)] NetworkDictionary<int, ProjectileFlightState> ProjectileFlights => default;
    readonly Dictionary<int, (ItemProjectile projectile, ProjectileModel model)> projectileSources = new();
    int nextProjectileId;
    bool warnedProjectileCapacity;
    ProjectileFlightViews projectileViews;
    /// <summary>Set by the crazy-mode flow through <see cref="OpenEscapeGatesAsServer"/>; drives the gate guide arrow.</summary>
    [Networked] public NetworkBool EscapeGatesOpen { get; private set; }
    public bool MissionComplete => RequiredFruitCount > 0 && CollectedFruitCount >= RequiredFruitCount;
    /// <summary>Server-chosen nearby-apple radius, replicated so the client HUD shows the radius actually used.</summary>
    [Networked] float NearbyRadius { get; set; }
    public float NearbyAppleRadius => Object != null && Object.IsValid && NearbyRadius > 0f ? NearbyRadius : nearbyAppleRadius;

    /// <summary>Returns the replicated nearby real-apple count for one player (0 when unknown).</summary>
    public int NearbyRealAppleCountFor(PlayerRef player)
        => Object != null && Object.IsValid && NearbyRealApples.TryGet(player, out var count) ? count : 0;

    /// <summary>Returns the replicated random spawn slot for one player, or -1 before the Server assigns it.</summary>
    public int SpawnSlotFor(PlayerRef player)
        => Object != null && Object.IsValid && SpawnSlots.TryGet(player, out var slot) ? slot : -1;

    /// <summary>Server: gives every active player a distinct slot (random point, or lowest free line place).</summary>
    void EnsureSpawnSlots(FlowSceneMarker marker)
    {
        if (!Object.HasStateAuthority || marker == null || Runner.IsSceneManagerBusy) return;
        int count = marker.RandomSpawnCount;
        foreach (var player in Runner.ActivePlayers)
        {
            if (SpawnSlots.ContainsKey(player) || SpawnSlots.Count >= SpawnSlots.Capacity) continue;
            freeSpawnSlots.Clear();
            // Prefer unused scene points; only past the point count do slots wrap with an offset.
            int range = Mathf.Max(count, SpawnSlots.Count + 1);
            for (int slot = 0; slot < range; slot++)
            {
                bool used = false;
                foreach (var pair in SpawnSlots) if (pair.Value == slot) { used = true; break; }
                if (!used) freeSpawnSlots.Add(slot);
            }
            SpawnSlots.Set(player, (byte)freeSpawnSlots[count > 0 ? Random.Range(0, freeSpawnSlots.Count) : 0]);
        }
    }

    /// <summary>Server start pose for a player's avatar in the marker's scene.</summary>
    void GetSpawnPose(PlayerRef player, PlayerEntry entry, FlowSceneMarker marker, out Vector3 position, out Quaternion rotation)
    {
        if (!entry.IsVR)
        {
            position = marker.VRSpawnPoint.position;
            rotation = marker.VRSpawnPoint.rotation;
            return;
        }
        EnsureSpawnSlots(marker);
        marker.GetVRSpawnPose(player.PlayerId, SpawnSlotFor(player), out position, out rotation);
    }

    /// <summary>Server-only entry for the crazy-mode flow: opens the escape gates for every VR guide arrow.</summary>
    [ContextMenu("測試/開啟逃生門指示")]
    public void OpenEscapeGatesAsServer()
    {
        if (Object != null && Object.IsValid && Object.HasStateAuthority) EscapeGatesOpen = true;
    }

    [Header("Apple skill pool (Server)")]
    [SerializeField, Min(0f), Tooltip("Relative draw weight. Shield and sprint default to 1:1 (50% each). Full skills are excluded.")]
    float shieldDrawWeight = 1f;
    [SerializeField, Min(0f), Tooltip("Relative draw weight for sprint. Zero excludes this skill from draws.")]
    float sprintDrawWeight = 1f;
    [SerializeField, Min(1), Tooltip("Maximum stored shield charges per player.")]
    int maxShieldCharges = 3;
    [SerializeField, Min(1), Tooltip("Maximum stored sprint charges per player.")]
    int maxSprintCharges = 3;
    [SerializeField, Range(0f, 100f), Tooltip("Calculated shield chance before capacity exclusions; updated in Edit Mode.")]
    float shieldDrawChancePercent = 50f;
    [SerializeField, Range(0f, 100f), Tooltip("Calculated sprint chance before capacity exclusions; updated in Edit Mode.")]
    float sprintDrawChancePercent = 50f;
    bool warnedInvalidSkillPool;
    bool abilitiesClearedAfterRound;

    void OnValidate()
    {
        shieldDrawWeight = float.IsNaN(shieldDrawWeight) || float.IsInfinity(shieldDrawWeight) ? 0f : Mathf.Max(0f, shieldDrawWeight);
        sprintDrawWeight = float.IsNaN(sprintDrawWeight) || float.IsInfinity(sprintDrawWeight) ? 0f : Mathf.Max(0f, sprintDrawWeight);
        maxShieldCharges = Mathf.Max(1, maxShieldCharges);
        maxSprintCharges = Mathf.Max(1, maxSprintCharges);
        double total = (double)shieldDrawWeight + sprintDrawWeight;
        shieldDrawChancePercent = total > 0 ? (float)(shieldDrawWeight / total * 100d) : 0f;
        sprintDrawChancePercent = total > 0 ? 100f - shieldDrawChancePercent : 0f;
        if (total <= 0d) Debug.LogWarning("Apple skill pool has no positive draw weights; apples will grant no skills.", this);
    }

    [Header("Apple Buff Rules")]
    [SerializeField, Min(0f), Tooltip("Duration of one active sprint charge.")]
    float sprintDuration = 3f;
    [SerializeField, Min(1f), Tooltip("Temporary movement speed multiplier for active sprint.")]
    float sprintSpeedMultiplier = 1.8f;
    [SerializeField, Min(0f), Tooltip("Invulnerability duration after the shield blocks a lethal hit.")]
    float invincibilityDuration = 3f;
    [SerializeField, Min(0f), Tooltip("Automatic escape sprint duration after the shield blocks a lethal hit.")]
    float escapeSprintDuration = 2f;
    [SerializeField, Min(1f), Tooltip("Temporary movement speed multiplier for escape sprint.")]
    float escapeSprintSpeedMultiplier = 2f;

    public override void Spawned()
    {
        if (Object.HasStateAuthority) { ApplyServerConfig(); RequiredFruitCount = startingFruitGoal; AliveVRPlayerCount = 0; }
    }

    /// <summary>Server: reads this round's rules. Called on spawn and before every scene load.</summary>
    void ApplyServerConfig()
    {
        startingFruitGoal = ServerConfig.Int(ServerConfigKeys.RoundRequiredFruitCount, DefaultStartingFruitGoal, 1, 64);
        NearbyRadius = ServerConfig.Float(ServerConfigKeys.ApplesNearbyRadius, nearbyAppleRadius, 0.1f, 100f);
        activeSprintDuration = ServerConfig.Float(ServerConfigKeys.BuffSprintDuration, sprintDuration, 0f, 60f);
        activeSprintMultiplier = ServerConfig.Float(ServerConfigKeys.BuffSprintMultiplier, sprintSpeedMultiplier, 1f, 10f);
        activeInvincibilityDuration = ServerConfig.Float(ServerConfigKeys.BuffInvincibilityDuration, invincibilityDuration, 0f, 60f);
        activeEscapeSprintDuration = ServerConfig.Float(ServerConfigKeys.BuffEscapeSprintDuration, escapeSprintDuration, 0f, 60f);
        activeEscapeSprintMultiplier = ServerConfig.Float(ServerConfigKeys.BuffEscapeSprintMultiplier, escapeSprintSpeedMultiplier, 1f, 10f);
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
    internal CCTVViewSwitcher CctvSource => cctv;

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
            AssignDisplayName(player, entry);
        }
        if (entry.IsVR != isVR) return false;
        bool changedStage = entry.Stage != stage;
        if (stage == 1) entry.Eliminated = false;
        entry.Stage = stage;
        var marker = FlowSceneMarker.For(Runner);
        var spawn = marker != null ? marker.VRSpawnPoint : null;
        if (changedStage && entry.Avatar != null && spawn != null)
        {
            GetSpawnPose(player, entry, marker, out var position, out var rotation);
            entry.Avatar.GetComponent<NetworkTransform>().Teleport(position, rotation);
            entry.Avatar.GetComponent<NetworkTargetPose>()?.ResetPose();
        }
        EnsureAvatar(player, entry);
        return true;
    }

    /// <summary>Server: validates the name the client sent in its connection token and makes it unique in the room.</summary>
    void AssignDisplayName(PlayerRef player, PlayerEntry entry)
    {
        string requested = PlayerDisplayName.FromToken(Runner.GetPlayerConnectionToken(player), out int skin);
        var skins = LiveStock.Skins.SheepSkinCatalog.Load();
        // Only skins offered in the menu are accepted; anything else (old client, tampered token) gets the default.
        entry.SkinIndex = skins == null ? 0 : skins.IsPlayerSelectable(skin) ? skin : skins.SafeDefault;
        if (string.IsNullOrEmpty(requested)) requested = $"Sheep-{player.PlayerId}";
        requested = FitNetworkName(requested, 26); // Leaves room for a " (16)" suffix within NetworkString<_32>.
        string unique = requested;
        for (int n = 2; players.Values.Any(p => p != entry && string.Equals(p.DisplayName, unique,
            System.StringComparison.OrdinalIgnoreCase)); n++)
            unique = $"{requested} ({n})";
        entry.DisplayName = unique;
        if (PlayerNames.Count < PlayerNames.Capacity || PlayerNames.ContainsKey(player)) PlayerNames.Set(player, unique);
        else Debug.LogWarning($"[NetworkWorld] No room to replicate the name of player {player.PlayerId}.", this);
    }

    /// <summary>Drops whole characters until the name fits in <paramref name="maxCodePoints"/> UTF-32 code points.</summary>
    static string FitNetworkName(string name, int maxCodePoints)
    {
        var elements = System.Globalization.StringInfo.ParseCombiningCharacters(name);
        int length = elements.Length;
        while (length > 0 && CodePoints(name.Substring(0, length < elements.Length ? elements[length] : name.Length)) > maxCodePoints)
            length--;
        return length < elements.Length ? name.Substring(0, elements[length]) : name;
    }

    static int CodePoints(string text)
    {
        int count = 0;
        for (int i = 0; i < text.Length; i++) { count++; if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length) i++; }
        return count;
    }

    /// <summary>Invalidates pending spawns while keeping each connected player's role across scenes.</summary>
    public void BeginSceneLoad()
    {
        if (!Object.HasStateAuthority) return;
        ClearDyingAvatars();
        sceneGeneration++;
        abilitiesClearedAfterRound = false;
        warnedInvalidSkillPool = false;
        LiveStock.Multiplayer.RandomNPCSpawner.DespawnFor(Runner);
        foreach (var obj in spawnedSceneObjects) if (obj != null && obj.IsValid) Runner.Despawn(obj);
        spawnedSceneObjects.Clear();
        npcsStarted = false;
        CollectedFruitCount = 0;
        ApplyServerConfig();
        RequiredFruitCount = startingFruitGoal;
        EscapeGatesOpen = false;
        NearbyRealApples.Clear();
        SpawnSlots.Clear(); // Every scene load draws fresh random spawn points.
        cctv = null; // The CCTV switcher lives in MainGame; a reloaded map registers its new instance.
        projectileSources.Clear();
        ProjectileFlights.Clear();
        GatesOpening = false;
        GateOpenTimer = default;
        ResetAudienceEffects();

        foreach (var entry in players.Values)
        {
            entry.Stage = 0; entry.Eliminated = false; InvalidateInput(entry);
            ResetAppleAbilities(entry);
        }
        foreach (var pair in players) SendAbilityState(pair.Key, pair.Value);
        escapeGates = null;
        AliveVRPlayerCount = 0;
        RPC_ResetEliminations();
    }

    /// <summary>Removes a departed player's avatar and its registration on the server.</summary>
    public void RemovePlayer(PlayerRef player)
    {
        if (!Object.HasStateAuthority) return;
        ClearDyingAvatars(player);
        SpawnSlots.Remove(player);
        PlayerNames.Remove(player);
        if (!players.Remove(player, out var entry)) return;
        if (entry.Avatar != null && entry.Avatar.IsValid) Runner.Despawn(entry.Avatar);
        RefreshAliveVRPlayerCount();
        if (state.Phase == LobbySessionState.SessionPhase.Running && !HasActiveVRPlayers) state.EndHuntersWin();
    }

    public override void FixedUpdateNetwork()
    {
        if (!Object.HasStateAuthority) return;
        TickDyingAvatars();
        if (state.Phase == LobbySessionState.SessionPhase.Running) abilitiesClearedAfterRound = false;
        else if (state.Phase == LobbySessionState.SessionPhase.Ended && !abilitiesClearedAfterRound)
        {
            foreach (var pair in players)
            {
                ResetAppleAbilities(pair.Value);
                SendAbilityState(pair.Key, pair.Value);
            }
            abilitiesClearedAfterRound = true;
        }
        var flights = ProjectileFlights;
        foreach (var pair in projectileSources)
            flights.Set(pair.Key, pair.Value.projectile.FlightPose(pair.Value.model));
        EnsureEscapeGates();
        EnsureSpawnSlots(FlowSceneMarker.For(Runner));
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
                UpdateAbilityTimers(pair.Key, entry);
                if (entry.IsVR && entry.Avatar != null && entry.Avatar.IsValid &&
                    entry.Avatar.TryGetComponent<VRNetworkAvatar>(out var sheep))
                {
                    Vector3 cameraPosition = default;
                    bool seen = allowCctvExposure && entry.Stage == 2 && entry.Body.IsValid &&
                        cctv.IsTargetSeen(entry.Body.Center, entry.HasHead, entry.HeadPosition, sheep.transform, out cameraPosition);
                    if (seen && !sheep.IsSpottedByCCTV)
                        RPC_PlaySpatialSound(SpatialSound.Spotlight, cameraPosition);
                    sheep.SetCctvExposure(seen);
                }
            }
        }
        foreach (var player in departed) RemovePlayer(player);
        RefreshAliveVRPlayerCount();
        if (state.Phase == LobbySessionState.SessionPhase.Running && MissionComplete && !GatesOpening)
        {
            GatesOpening = true;
            GateOpenTimer = TickTimer.CreateFromSeconds(Runner, 2f);
            state.StartCrazyModeCountdown();
            cctv?.EnterCrazyMode();
        }
        if (escapeGates != null)
            foreach (var gate in escapeGates) if (gate != null) gate.ShowOpen(GatesOpening, GateOpenTimer, Runner);
        if (state.Phase == LobbySessionState.SessionPhase.Running && state.RoundTimer.Expired(Runner)) state.EndHuntersWin();

        TickApples();
    }

    public override void Render()
    {
        if (!Object.HasStateAuthority) RenderProjectileViews();
        var marker = FlowSceneMarker.For(Runner);
        if (marker != visualSceneMarker)
        {
            visualSceneMarker = marker;
            sceneLightingController = marker != null ? marker.GetComponent<CrazyModeLightingController>() : null;
        }
        sceneLightingController?.ApplyReplicatedState(GatesOpening, state != null
            ? state.Phase : LobbySessionState.SessionPhase.Lobby);

        EnsureEscapeGates(marker);
        if (escapeGates == null) return;
        foreach (var gate in escapeGates) if (gate != null) gate.ShowOpen(GatesOpening, GateOpenTimer, Runner);
    }

    void EnsureEscapeGates()
        => EnsureEscapeGates(FlowSceneMarker.For(Runner));

    void EnsureEscapeGates(FlowSceneMarker marker)
    {
        if (escapeGates != null || Runner.IsSceneManagerBusy) return;
        if (marker == null || marker.Stage != 2) return;
        escapeGates = FindObjectsByType<Animator>(FindObjectsSortMode.None)
            .Where(a => a.gameObject.scene == marker.gameObject.scene
                && a.gameObject.name.StartsWith("EscapeGate_EXIT"))
            .Select(a => a.GetComponent<NetworkEscapeGate>() ?? a.gameObject.AddComponent<NetworkEscapeGate>()).ToArray();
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

        float radiusSq = NearbyAppleRadius * NearbyAppleRadius;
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
                    // Measure from the player's eyes, which is what "2 m" means to someone in VR; the body
                    // capsule centre sits behind the head and lags room-scale movement, shrinking the felt radius.
                    Vector3 offset = apple.transform.position - (entry.HasHead ? entry.HeadPosition : entry.Body.Center);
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
        // Both collection entry points reach this only after CollectAsServer changes IsCollected.
        if (!apple.IsPoop && players.TryGetValue(eater, out var entry) && entry.IsVR && !entry.Eliminated)
        {
            entry.PersonalAppleCount++;
            DrawAppleSkill(entry);
            SendAbilityState(eater, entry);
        }
        CollectedFruitCount = spawnedSceneObjects.Count(o => o != null && o.IsValid
            && o.TryGetComponent<FruitPickup>(out var a) && a.IsCollected && !a.IsPoop);
        string feedback = apple.IsPoop ? "噁！這是假蘋果"
            : MissionComplete ? "蘋果已收集完成！" : $"已收集蘋果 {CollectedFruitCount}/{RequiredFruitCount}";
        RPC_CollectFeedback(eater, feedback);
    }

    void DrawAppleSkill(PlayerEntry entry)
    {
        if (entry.ShieldCharges >= maxShieldCharges && entry.SprintCharges >= maxSprintCharges) return;
        double shieldWeight = entry.ShieldCharges < maxShieldCharges && shieldDrawWeight > 0f
            && !float.IsInfinity(shieldDrawWeight) ? shieldDrawWeight : 0d;
        double sprintWeight = entry.SprintCharges < maxSprintCharges && sprintDrawWeight > 0f
            && !float.IsInfinity(sprintDrawWeight) ? sprintDrawWeight : 0d;
        double total = shieldWeight + sprintWeight;
        if (total <= 0d)
        {
            if (!warnedInvalidSkillPool)
            {
                Debug.LogWarning("No eligible positive-weight apple skill. Apple progress still counts.", this);
                warnedInvalidSkillPool = true;
            }
            return;
        }
        if (sprintWeight <= 0d || (shieldWeight > 0d && Random.value * total < shieldWeight))
            entry.ShieldCharges++;
        else entry.SprintCharges++;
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
            GetSpawnPose(player, entry, marker, out var position, out var rotation);
            int skin = entry.SkinIndex;
            var avatar = await runner.SpawnAsync(prefab, position, rotation, player,
                onBeforeSpawned: (_, obj) =>
                {
                    if (obj.TryGetComponent<LiveStock.Skins.SheepSkinSync>(out var sheepSkin))
                        sheepSkin.SetSkinAsServer(skin);
                },
                flags: NetworkSpawnFlags.DontDestroyOnLoad);
            // A completed spawn may belong to a departed player, an earlier stage or a stopped Runner.
            bool current = this != null && Object != null && Object.IsValid && runner != null && runner.IsRunning
                && generation == sceneGeneration && players.TryGetValue(player, out var registered)
                && ReferenceEquals(registered, entry) && runner.ActivePlayers.Contains(player);
            if (current)
            {
                entry.Avatar = avatar;
                SendAbilityState(player, entry);
            }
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
        if (entry.IsVR && input.TrackingValid && !entry.Eliminated && entry.Body.IsValid)
        {
            Vector3 current = entry.Body.Center;
            if (entry.HasPreviousBodyCenter && Vector3.Distance(entry.PreviousBodyCenter, current) <= 3f
                && GatesOpening && GateOpenTimer.ExpiredOrNotRunning(Runner) && escapeGates != null)
                foreach (var gate in escapeGates)
                    if (gate != null && gate.TryCross(entry.PreviousBodyCenter, current))
                    { state.EndVRPlayersWin(); return; }
            entry.PreviousBodyCenter = current;
            entry.HasPreviousBodyCenter = true;
        }
        else entry.HasPreviousBodyCenter = false;


        // Eating reads the headset view; desktop test clients send a lowered view while holding the eat key.
        var rootRotation = input.Pose.RootRotation.normalized;
        entry.HeadPosition = input.Pose.RootPosition + rootRotation * input.Pose.ViewHead;
        entry.HeadForward = rootRotation * input.Pose.ViewHeadRotation.normalized * Vector3.forward;
        entry.HasHead = true;

        // After an admin teleport, poses sampled before the client moved its rig are still in flight;
        // ignore them so the avatar does not snap back, until the client reports the new position.
        if (entry.AdminTeleportPending)
        {
            bool arrived = (input.Pose.RootPosition - entry.AdminTeleportTarget).sqrMagnitude < 4f;
            if (arrived || entry.AdminTeleportTimer.ExpiredOrNotRunning(Runner)) entry.AdminTeleportPending = false;
            if (!arrived && entry.AdminTeleportPending) { entry.HasPreviousBodyCenter = false; return; }
        }
        Vector3 root = input.Pose.RootPosition;
        if (!entry.HasStillAnchor || (root - entry.StillAnchor).sqrMagnitude > AdminStillRadius * AdminStillRadius)
        {
            entry.StillAnchor = root;
            entry.StillSince = Runner.SimulationTime;
            entry.HasStillAnchor = true;
        }

        if (entry.IsVR) entry.Avatar.GetComponent<VRNetworkAvatar>().SetPose(input.Pose);
        else entry.Avatar.transform.SetPositionAndRotation(input.Pose.RootPosition, input.Pose.RootRotation.normalized);
        acceptedInputCount++;
    }

    /// <summary>Revokes interaction and VR tracking when a sample is invalid or its grace period expires.</summary>
    void InvalidateInput(PlayerEntry entry)
    {
        entry.Body = default;
        entry.HasPreviousBodyCenter = false;
        entry.InputExpiry = default;
        entry.HasHead = false;
        entry.HasStillAnchor = false;
        if (entry.IsVR && entry.Avatar != null && entry.Avatar.IsValid)
            entry.Avatar.GetComponent<VRNetworkAvatar>().SetTrackingValid(false);
    }

    /// <summary>Accepts a VR elimination only for the currently registered avatar on State Authority.</summary>
    public bool TryEliminateVRPlayer(VRNetworkAvatar avatar, bool playHitSound = true)
    {
        if (!Object.HasStateAuthority || avatar == null || avatar.Object == null || !avatar.Object.IsValid
            || state.Phase != LobbySessionState.SessionPhase.Running || Runner.IsSceneManagerBusy) return false;

        PlayerRef player = avatar.Object.InputAuthority;
        if (!players.TryGetValue(player, out var entry) || !entry.IsVR || entry.Eliminated
            || entry.Stage != 2 || entry.Avatar != avatar.Object || !Runner.ActivePlayers.Contains(player)) return false;

        if (entry.ShieldInvincible && !entry.InvincibilityTimer.ExpiredOrNotRunning(Runner)) return false;
        if (playHitSound) RPC_PlayPlayerHit(player);
        if (entry.ShieldCharges > 0)
        {
            entry.ShieldCharges--;
            entry.ShieldInvincible = true;
            entry.EscapeSprintActive = true;
            entry.InvincibilityTimer = TickTimer.CreateFromSeconds(Runner, activeInvincibilityDuration);
            entry.EscapeSprintTimer = TickTimer.CreateFromSeconds(Runner, activeEscapeSprintDuration);
            SendAbilityState(player, entry, shieldBroken: true);
            return false;
        }

        EliminateEntry(player, entry, announce: true);
        return true;
    }

    /// <summary>Server: eliminates immediately; retains the noninteractive avatar until its death clip finishes.</summary>
    void EliminateEntry(PlayerRef player, PlayerEntry entry, bool announce)
    {
        ResetAppleAbilities(entry);
        SendAbilityState(player, entry);
        var avatarObject = entry.Avatar;
        entry.Eliminated = true;
        entry.Body = default;
        entry.InputExpiry = default;
        entry.Avatar = null;
        entry.AdminTeleportPending = false;
        entry.HasStillAnchor = false;
        bool lastPlayer = !HasActiveVRPlayers;
        if (lastPlayer) state.EndHuntersWin(byElimination: announce);
        RPC_PlayerEliminated(player, lastPlayer, announce);
        if (avatarObject != null && avatarObject.IsValid)
        {
            float duration = avatarObject.TryGetComponent<VRNetworkAvatar>(out var dyingSheep)
                ? dyingSheep.BeginDeath() : 0f;
            if (duration > 0f)
                dyingAvatars.Add((player, avatarObject, TickTimer.CreateFromSeconds(Runner, duration)));
            else Runner.Despawn(avatarObject);
        }
        RefreshAliveVRPlayerCount();
        if (announce && cctv != null)
            cctv.BroadcastSystemMessage($"{PlayerLabel(player)} 被抓了！");
    }

    // ---------------------------------------------------------------------------------------------
    // Server admin rescue (used by ServerAdminPanel). Nothing here is visible to CCTV or other players.
    // ---------------------------------------------------------------------------------------------

    const float AdminStillRadius = 0.15f;
    const float AdminTeleportGraceSeconds = 2f;
    const float AdminBelowMapMargin = 3f;

    /// <summary>Read-only view of one registered player for the server admin panel.</summary>
    public struct AdminPlayerSnapshot
    {
        public PlayerRef Player;
        public string DisplayName;
        public bool IsVR, Eliminated, HasAvatar, InputActive, BelowMap, TeleportPending;
        public int Stage, PersonalApples;
        public int Shield, Sprint;
        public Vector3 Position;
        public float NearestSpawnDistance, StillSeconds, RttMs;
    }

    /// <summary>Server: fills <paramref name="into"/> with every registered player, ordered by PlayerId.</summary>
    public void GetAdminSnapshots(List<AdminPlayerSnapshot> into)
    {
        into.Clear();
        if (Object == null || !Object.IsValid || !Object.HasStateAuthority) return;
        var marker = Runner.IsSceneManagerBusy ? null : FlowSceneMarker.For(Runner);
        float belowY = AdminBelowMapY(marker);
        foreach (var pair in players)
        {
            var entry = pair.Value;
            bool hasAvatar = entry.Avatar != null && entry.Avatar.IsValid;
            Vector3 position = hasAvatar ? entry.Avatar.transform.position : Vector3.zero;
            float spawnDistance = -1f;
            if (hasAvatar && marker != null && TryFindNearestSpawn(pair.Key, entry, marker, position, out var spawn, out _))
                spawnDistance = Vector3.Distance(position, spawn);
            double rtt = 0;
            try { rtt = Runner.GetPlayerRtt(pair.Key); } catch { }
            into.Add(new AdminPlayerSnapshot
            {
                Player = pair.Key,
                DisplayName = entry.DisplayName,
                IsVR = entry.IsVR,
                Eliminated = entry.Eliminated,
                HasAvatar = hasAvatar,
                InputActive = !entry.InputExpiry.ExpiredOrNotRunning(Runner),
                BelowMap = hasAvatar && position.y < belowY,
                TeleportPending = entry.AdminTeleportPending,
                Stage = entry.Stage,
                PersonalApples = entry.PersonalAppleCount,
                Shield = entry.ShieldCharges,
                Sprint = entry.SprintCharges,
                Position = position,
                NearestSpawnDistance = spawnDistance,
                StillSeconds = entry.HasStillAnchor ? Runner.SimulationTime - entry.StillSince : 0f,
                RttMs = (float)(rtt * 1000.0),
            });
        }
        into.Sort((a, b) => a.Player.PlayerId.CompareTo(b.Player.PlayerId));
    }

    /// <summary>Height under which a player is considered to have fallen through the map.</summary>
    float AdminBelowMapY(FlowSceneMarker marker)
    {
        if (marker == null || marker.VRSpawnPoint == null) return float.NegativeInfinity;
        float lowest = marker.VRSpawnPoint.position.y;
        if (marker.RandomSpawnPoints != null)
            foreach (var point in marker.RandomSpawnPoints)
                if (point != null) lowest = Mathf.Min(lowest, point.position.y);
        return lowest - AdminBelowMapMargin;
    }

    /// <summary>Nearest spawn point by horizontal distance (a fallen player's height would skew a 3D distance).</summary>
    bool TryFindNearestSpawn(PlayerRef player, PlayerEntry entry, FlowSceneMarker marker, Vector3 from,
        out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.identity;
        if (marker == null || marker.VRSpawnPoint == null) return false;
        if (!entry.IsVR || marker.RandomSpawnCount == 0)
        {
            GetSpawnPose(player, entry, marker, out position, out rotation);
            return true;
        }
        float best = float.MaxValue;
        foreach (var point in marker.RandomSpawnPoints)
        {
            if (point == null) continue;
            Vector3 offset = point.position - from;
            offset.y = 0f;
            if (offset.sqrMagnitude >= best) continue;
            best = offset.sqrMagnitude;
            position = point.position;
            rotation = point.rotation;
        }
        return best < float.MaxValue;
    }

    /// <summary>Server: moves a stuck or fallen player to the nearest spawn point.</summary>
    public bool AdminTeleportToNearestSpawn(PlayerRef player, out string result)
    {
        result = "失敗";
        if (Object == null || !Object.IsValid || !Object.HasStateAuthority) return false;
        if (Runner.IsSceneManagerBusy || state.Phase == LobbySessionState.SessionPhase.LoadingMainGame)
        { result = "場景載入中"; return false; }
        if (!players.TryGetValue(player, out var entry) || !Runner.ActivePlayers.Contains(player))
        { result = "玩家不存在"; return false; }
        if (entry.Eliminated || entry.Avatar == null || !entry.Avatar.IsValid)
        { result = "玩家沒有角色（已淘汰或尚未生成）"; return false; }
        var marker = FlowSceneMarker.For(Runner);
        if (marker == null || marker.Stage != entry.Stage)
        { result = "找不到目前場景的重生點"; return false; }
        Vector3 from = entry.Avatar.transform.position;
        if (!TryFindNearestSpawn(player, entry, marker, from, out var position, out var rotation))
        { result = "場景沒有重生點"; return false; }

        TeleportAvatar(player, entry, position, rotation);
        result = $"已傳送到 ({position.x:0.0}, {position.y:0.0}, {position.z:0.0})";
        Debug.Log($"[ServerAdmin] Teleported player {player.PlayerId} from {from} to {position}.", this);
        return true;
    }

    /// <summary>Server: moves a player's avatar and tells its Client, which owns the VR rig position.</summary>
    void TeleportAvatar(PlayerRef player, PlayerEntry entry, Vector3 position, Quaternion rotation)
    {
        if (entry.Avatar.TryGetComponent<NetworkTransform>(out var networkTransform))
            networkTransform.Teleport(position, rotation);
        else entry.Avatar.transform.SetPositionAndRotation(position, rotation);
        entry.Avatar.GetComponent<NetworkTargetPose>()?.ResetPose();
        entry.HasPreviousBodyCenter = false;
        entry.HasStillAnchor = false;
        entry.AdminTeleportPending = true;
        entry.AdminTeleportTarget = position;
        entry.AdminTeleportTimer = TickTimer.CreateFromSeconds(Runner, AdminTeleportGraceSeconds);
        RPC_AdminTeleport(player, position, rotation);
    }

    /// <summary>Server: eliminates a VR player regardless of shield. No CCTV announcement.</summary>
    public bool AdminEliminate(PlayerRef player, out string result)
    {
        result = "失敗";
        if (Object == null || !Object.IsValid || !Object.HasStateAuthority) return false;
        if (state.Phase != LobbySessionState.SessionPhase.Running || Runner.IsSceneManagerBusy)
        { result = "只能在遊戲進行中使用"; return false; }
        if (!players.TryGetValue(player, out var entry) || !Runner.ActivePlayers.Contains(player))
        { result = "玩家不存在"; return false; }
        if (!entry.IsVR || entry.Stage != 2 || entry.Eliminated)
        { result = "只能淘汰主遊戲中存活的 VR 玩家"; return false; }
        EliminateEntry(player, entry, announce: false);
        result = "已判定死亡";
        Debug.Log($"[ServerAdmin] Eliminated player {player.PlayerId}.", this);
        return true;
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
    void RPC_AdminTeleport(PlayerRef player, Vector3 position, Quaternion rotation)
    {
        if (Runner.LocalPlayer != player) return;
        ConnectionManager.For(Runner)?.GetComponent<PlayerGameplay>()?.ApplyServerTeleport(position, rotation);
    }

    internal void PlayBombBlast(Vector3 center, float radius)
    {
        if (Object.HasStateAuthority) RPC_PlayBombBlast(center, radius);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    void RPC_PlayBombBlast(Vector3 center, float radius)
    {
        var marker = FlowSceneMarker.For(Runner);
        if (marker != null) LiveStock.Items.BombBlast.Play(marker.gameObject.scene, center, radius);
        if (Runner.IsClient) PlaySpatialClip(bombExplosionClip, center);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    void RPC_PlaySpatialSound(SpatialSound sound, Vector3 position)
    {
        if (!Runner.IsClient && sound != SpatialSound.Spotlight) return;
        var clip = sound switch
        {
            SpatialSound.Arrow => arrowShotClip,
            SpatialSound.Sniper => sniperShotClip,
            SpatialSound.Spotlight => spotlightDetectedClip,
            _ => null
        };
        PlaySpatialClip(clip, position);
    }

    void PlaySpatialClip(AudioClip clip, Vector3 position)
    {
        if (clip == null) return;
        var marker = FlowSceneMarker.For(Runner);
        if (marker == null || marker.Stage != 2) return;

        var emitter = new GameObject(clip.name);
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(emitter, marker.gameObject.scene);
        emitter.transform.position = position;
        var audio = emitter.AddComponent<AudioSource>();
        audio.playOnAwake = false;
        audio.spatialBlend = 1f;
        audio.rolloffMode = AudioRolloffMode.Linear;
        audio.minDistance = 2f;
        audio.maxDistance = 30f;
        audio.PlayOneShot(clip);
        Destroy(emitter, clip.length + 0.1f);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    void RPC_PlayPlayerHit(PlayerRef player)
    {
        if (Runner.LocalPlayer != player || playerHitClip == null) return;
        if (playerHitAudio == null)
        {
            playerHitAudio = gameObject.AddComponent<AudioSource>();
            playerHitAudio.playOnAwake = false;
        }
        playerHitAudio.PlayOneShot(playerHitClip);
    }

    internal int TrackProjectile(ItemProjectile projectile, ProjectileModel model)
    {
        if (model == ProjectileModel.None || !Object.HasStateAuthority) return 0;
        if (model == ProjectileModel.Bow)
            RPC_PlaySpatialSound(SpatialSound.Arrow, projectile.transform.position);
        else if (model == ProjectileModel.Sniper)
            RPC_PlaySpatialSound(SpatialSound.Sniper, projectile.transform.position);
        var flights = ProjectileFlights;
        if (flights.Count == flights.Capacity)
        {
            if (!warnedProjectileCapacity)
            {
                warnedProjectileCapacity = true;
                Debug.LogWarning("Projectile visual capacity exceeded. Check hunter cooldowns and projectile lifetimes.", this);
            }
            return 0;
        }
        int id = ++nextProjectileId;
        projectileSources.Add(id, (projectile, model));
        flights.Add(id, projectile.FlightPose(model));
        return id;
    }

    internal void UntrackProjectile(int id)
    {
        if (projectileSources.Remove(id) && Object != null && Object.IsValid) ProjectileFlights.Remove(id);
    }

    private void RenderProjectileViews()
    {
        if (projectileViews == null && ProjectileFlights.Count == 0) return;
        var marker = FlowSceneMarker.For(Runner);
        if (Runner.IsSceneManagerBusy || state.Phase != LobbySessionState.SessionPhase.Running || marker == null)
        {
            ClearProjectileViews();
            return;
        }
        var scene = marker.gameObject.scene;
        if (projectileViews != null && !projectileViews.IsInScene(scene)) ClearProjectileViews();
        if (projectileViews == null)
        {
            if (ProjectileFlights.Count == 0) return;
            projectileViews = new ProjectileFlightViews(scene, projectileVisualCatalog);
        }
        // Without interpolation snapshots (e.g. right after joining) still show the latest poses,
        // so projectiles never disappear on clients.
        if (!TryGetSnapshotsBuffers(out var from, out var to, out float alpha))
        {
            projectileViews.RenderLatest(ProjectileFlights);
            return;
        }
        var reader = GetDictionaryReader<int, ProjectileFlightState>(nameof(ProjectileFlights));
        projectileViews.Render(ProjectileFlights, reader.Read(from), reader.Read(to), alpha);
    }

    private void ClearProjectileViews()
    {
        projectileViews?.Dispose();
        projectileViews = null;
    }

    void RefreshAliveVRPlayerCount()
    {
        if (Object.HasStateAuthority)
            AliveVRPlayerCount = players.Values.Count(p => p.IsVR && p.Stage == 2 && !p.Eliminated);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
    void RPC_PlayerEliminated(PlayerRef player, bool roundEnded, bool lethalHit)
    {
        if (Runner.LocalPlayer != player) return;
        var owner = ConnectionManager.For(Runner);
        owner?.GetComponent<PlayerGameplay>()?.MarkEliminated();
        var spectator = owner?.GetComponent<VRSpectatorController>();
        if (roundEnded) spectator?.ShowRoundResultAfterElimination(lethalHit);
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

    private MapNetworkSetup AudienceAppleMap()
    {
        if (!Object.HasStateAuthority || !npcsStarted || state.Phase != LobbySessionState.SessionPhase.Running ||
            Runner.IsSceneManagerBusy || MissionComplete || RequiredFruitCount != startingFruitGoal) return null;
        return FlowSceneMarker.For(Runner)?.GetComponent<MapNetworkSetup>();
    }

    internal bool CanAddAudienceApple => AudienceAppleMap()?.HasAudienceAppleSpawn == true;

    /// <summary>Host callback after an approved spectator vote; never raises the goal without spawning the apple.</summary>
    internal bool TryAddAudienceApple() => TryAddAudienceApples(1) == 1;

    /// <summary>
    /// Spawns up to <paramref name="count"/> extra apples next to the map's audience-apple point and raises the goal
    /// by the number actually spawned. Returns that number.
    /// </summary>
    internal int TryAddAudienceApples(int count)
    {
        var map = AudienceAppleMap();
        if (map == null || !map.HasAudienceAppleSpawn) return 0;
        int added = 0;
        for (int i = 0; i < count; i++)
        {
            // Spread extra apples on a small circle so they never overlap.
            Vector3 offset = i == 0 ? Vector3.zero : Quaternion.Euler(0f, i * 137.5f, 0f) * Vector3.forward * 0.8f;
            if (map.SpawnAudienceApple(this, offset)) added++;
        }
        RequiredFruitCount += added;
        return added;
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

    /// <summary>Asks the server to check the selected apple's body-proximity range in this player's room.</summary>
    public void RequestCollect(FruitPickup fruit)
    {
        if (Object.IsValid && fruit != null && fruit.Object != null && fruit.Object.IsValid && fruit.Runner == Runner)
            RPC_RequestCollect(fruit.Object.Id);
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    void RPC_RequestCollect(NetworkId fruitId, RpcInfo info = default)
    {
        string feedback = "玩家尚未準備完成";
        if (state.Phase == LobbySessionState.SessionPhase.Running && !Runner.IsSceneManagerBusy
            && players.TryGetValue(info.Source, out var player) && !player.Eliminated && player.Stage == 2 && player.Avatar != null
            && Runner.TryFindObject(fruitId, out var target) && spawnedSceneObjects.Contains(target)
            && target.TryGetComponent<FruitPickup>(out var fruit))
        {
            if (fruit.IsCollected) feedback = "這顆蘋果已被收集";
            else if (!fruit.IsNearby(player.Body)) feedback = "請靠近蘋果";
            else if (fruit.CollectAsServer())
            {
                FinishEating(fruit, info.Source);
                return;
            }
        }
        RPC_CollectFeedback(info.Source, feedback);
    }

    /// <summary>Requests one stored sprint charge; State Authority validates eligibility and use count.</summary>
    public void RequestActiveSprint()
    {
        if (Object != null && Object.IsValid) RPC_RequestActiveSprint();
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    void RPC_RequestActiveSprint(RpcInfo info = default)
    {
        if (state.Phase != LobbySessionState.SessionPhase.Running || Runner.IsSceneManagerBusy
            || !players.TryGetValue(info.Source, out var entry) || !entry.IsVR || entry.Eliminated
            || entry.Stage != 2 || entry.Avatar == null || !entry.Avatar.IsValid
            || entry.SprintCharges <= 0 || (entry.SprintActive && !entry.SprintTimer.ExpiredOrNotRunning(Runner))) return;
        entry.SprintCharges--;
        entry.SprintActive = true;
        entry.SprintTimer = TickTimer.CreateFromSeconds(Runner, activeSprintDuration);
        SendAbilityState(info.Source, entry);
    }

    void UpdateAbilityTimers(PlayerRef player, PlayerEntry entry)
    {
        bool changed = false;
        if (entry.SprintActive && entry.SprintTimer.ExpiredOrNotRunning(Runner))
        { entry.SprintActive = false; entry.SprintTimer = default; changed = true; }
        if (entry.ShieldInvincible && entry.InvincibilityTimer.ExpiredOrNotRunning(Runner))
        { entry.ShieldInvincible = false; entry.InvincibilityTimer = default; changed = true; }
        if (entry.EscapeSprintActive && entry.EscapeSprintTimer.ExpiredOrNotRunning(Runner))
        { entry.EscapeSprintActive = false; entry.EscapeSprintTimer = default; changed = true; }
        if (changed) SendAbilityState(player, entry);
    }

    void ResetAppleAbilities(PlayerEntry entry)
    {
        entry.PersonalAppleCount = 0;
        entry.ShieldCharges = 0;
        entry.SprintCharges = 0;
        entry.SprintActive = false;
        entry.ShieldInvincible = false;
        entry.EscapeSprintActive = false;
        entry.SprintTimer = entry.InvincibilityTimer = entry.EscapeSprintTimer = default;
    }

    void SendAbilityState(PlayerRef player, PlayerEntry entry, bool shieldBroken = false)
    {
        if (entry.Avatar == null || !entry.Avatar.IsValid) return;
        var avatar = entry.Avatar.GetComponent<VRNetworkAvatar>();
        if (avatar == null) return;
        avatar.SendAbilityState(entry.PersonalAppleCount, entry.ShieldCharges, entry.SprintCharges,
            entry.SprintActive ? entry.SprintTimer.RemainingTime(Runner) ?? 0f : 0f,
            entry.ShieldInvincible ? entry.InvincibilityTimer.RemainingTime(Runner) ?? 0f : 0f,
            entry.EscapeSprintActive ? entry.EscapeSprintTimer.RemainingTime(Runner) ?? 0f : 0f,
            activeSprintMultiplier, activeEscapeSprintMultiplier, shieldBroken);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
    void RPC_CollectFeedback(PlayerRef player, string feedback)
    {
        if (Runner.LocalPlayer == player)
            ConnectionManager.For(Runner)?.GetComponent<PlayerGameplay>()?.ShowFeedback(feedback);
    }

    // Fusion RPC payloads are capped at 512 bytes, so long chat lines are shortened for the VR danmaku.
    const int DanmakuTextLimit = 100;
    const int DanmakuAuthorLimit = 24;

    /// <summary>Server: shows a web chat line or system broadcast as danmaku on every VR player's HUD.</summary>
    internal void SendDanmaku(string author, string text, bool system)
    {
        if (Object == null || !Object.HasStateAuthority || string.IsNullOrWhiteSpace(text)) return;
        RPC_Danmaku(Shorten(author ?? "", DanmakuAuthorLimit), Shorten(text.Trim(), DanmakuTextLimit), system);
    }

    static string Shorten(string value, int limit)
    {
        if (value.Length <= limit) return value;
        int cut = limit - 1;
        if (char.IsHighSurrogate(value[cut - 1])) cut--;
        return value.Substring(0, cut) + "…";
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    void RPC_Danmaku(string author, string text, NetworkBool system)
    {
        if (!Runner.IsClient) return;
        VRDanmakuHud.Post(ConnectionManager.For(Runner), author, text, system);
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        sceneGeneration++;
        players.Clear();
        projectileSources.Clear();
        ClearProjectileViews();
    }
}
