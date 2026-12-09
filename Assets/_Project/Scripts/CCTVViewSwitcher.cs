using System;
using System.Collections.Generic;
using System.Text;
using LiveStock.Config;
using Unity.RenderStreaming;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Utilities;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

[DisallowMultipleComponent]
[DefaultExecutionOrder(-100)]
public sealed class CCTVViewSwitcher : SignalingHandlerBase,
    IOfferHandler, IAddChannelHandler, IDisconnectHandler, IDeletedConnectionHandler
{
    [Serializable]
    public sealed class CCTVView
    {
        public Camera streamCamera;
        public Camera previewCamera;
        public string displayName;
    }

    [Tooltip("The existing Video Stream Sender provides settings for each connection's own sender.")]
    [SerializeField] private VideoStreamSender videoSender;

    [SerializeField] private LiveStock.Economy.MoneyManager moneyManager;
    [SerializeField] private LiveStock.Economy.ShopManager shopManager;
    [SerializeField] private LiveStock.Items.ItemUseManager itemUseManager;

    [Tooltip("For each CCTV group, assign its CCTV camera and local preview camera.")]
    [SerializeField] private CCTVView[] views = Array.Empty<CCTVView>();

    [Header("Monitor rules")]
    [SerializeField, Min(1)] private float heatLimit = 100;
    [SerializeField, Min(0.1f)] private float heatPerViewer = 5;
    [SerializeField, Min(0)] private float coolingRate = 10;
    [SerializeField, Min(0.1f)] private float recoveryDuration = 10;
    [SerializeField, Min(0)] private float switchCooldown = 3;
    [SerializeField, Min(0)] private float switchWarmup = 4;

    [Header("CCTV spotlight")]
    [SerializeField, Min(0)] private float spotlightRange = 24;
    [SerializeField, Range(1, 179)] private float spotlightAngle = 48;
    [SerializeField, Min(0)] private float spotlightIntensity = 5;
    [SerializeField] private LayerMask spotlightOccluders = ~0;

    [Header("Test projectile")]
    [SerializeField] private CCTVTestProjectile projectilePrefab;

    [Header("Hunter link")]
    [Tooltip("Only for standalone CCTV test scenes. In the Lobby flow the key is created when the Lobby opens; fix it with -hunterKey (HUNTERKEY in Start-Server.bat). Empty = random key per server run.")]
    [SerializeField] private string hunterKey;

    private int previewIndex;
    private CCTVMonitorState state;
    private Light[] spotlights;
    private NetworkWorld cctvWorld;
    private SignalingManager signalingManager;
    private Broadcast sourceBroadcast;
    private InputReceiver inputTemplate;
    private InputActionAsset inputActions;
    private InputAction switchAction;
    private bool senderWasEnabled;
    private bool inputWasEnabled;
    private bool registered;
    private readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>();
    private readonly Dictionary<Camera, CameraOutput> cameraOutputs = new Dictionary<Camera, CameraOutput>();
    private readonly HashSet<Camera> blackedOutCameras = new HashSet<Camera>();
    private float nextStatusTime;
    private int nextChatPlayerNumber;
    private readonly Session[] hunters = new Session[PlayerRoomCapacity];
    private readonly HunterMessage[] hunterRoster = new HunterMessage[PlayerRoomCapacity];
    private CCTVAudienceVote audienceVote;
    private double cctvLowResEndsAt;
    private double cctvFlipEndsAt;
    private bool audienceRoundRunning = true;
    private bool AudienceVotingEnabled => audienceRoundRunning &&
        (itemUseManager == null || itemUseManager.Mode != LiveStock.Economy.ItemUseState.UseMode.Ended);

    private const string SpectatorRoomCode = "FARM-WATCH";
    private const string PlayerRoomCode = "FARM-PLAY";
    private const int PlayerRoomCapacity = 2;
    private const int DisplayNameLimit = 24;
    private enum WebRoom { None, Spectator, Player }

    private const int ChatMessageLimit = 160;
    private const double ChatSendInterval = 0.5;

    public SignalingManager ManagedSignalingManager => signalingManager != null
        ? signalingManager
        : videoSender != null ? videoSender.GetComponent<SignalingManager>() : null;

    /// <summary>讓多人場景只保留 CCTV 的本機預覽 Camera，不要把串流來源誤當一般場景 Camera 關閉。</summary>
    public void CollectPreviewCameras(ICollection<Camera> target)
    {
        if (target == null || views == null)
            return;

        foreach (var view in views)
            if (view != null && view.previewCamera != null)
                target.Add(view.previewCamera);
    }

    private sealed class Session
    {
        public GameObject output;
        // DEMO TEMPORARY: 網頁目前只展示一個主 CCTV。只建立一個 sender，避免隱藏的
        // 第二串流繼續渲染及累積過熱；正式恢復雙畫面時將長度改回 2。
        public ViewOutput[] views = new ViewOutput[1];
        public InputReceiver input;
        public CCTVMonitorState.Viewer viewer;
        public InputActionAsset actions;
        public RTCDataChannel channel;
        public DelegateOnMessage onMessage;
        public DelegateOnClose onClose;
        public int kills;
        public int missionCollected = -1;
        public int missionRequired = -1;
        public int missionAlivePlayers = -1;
        public bool missionRunning;
        public int missionRemainingSeconds = -1;
        public string missionWinner;
        public int chatPlayerNumber;
        public double nextChatSendTime;
        public WebRoom room;
        public string displayName;
        public int spectatedHunterId;
        /// <summary>Spectator's own monitor choice; -1 follows a hunter. Never counted as a viewer (no heat, no detection).</summary>
        public int spectatorFreeIndex = -1;
        public double warmupEndsAt;
    }

    private bool roundEndedApplied;

    private sealed class ViewOutput
    {
        public Camera camera;
        public VideoStreamSender sender;
        public int appliedIndex = -1;
    }

    private struct CameraOutput
    {
        public int cullingMask;
        public CameraClearFlags clearFlags;
        public Color backgroundColor;
    }

    [Serializable]
    private sealed class StatusMessage
    {
        public string type = "cctv-state";
        public int selectedIndex;
        public int[] selectedIndices;
        public string[] videoMids;
        public float cooldownRemaining;
        public float cooldownDuration;
        public float warmupRemaining;
        public float warmupDuration;
        public float heatLimit;
        public MonitorMessage[] monitors;
        public int spectatedHunterId;
        public bool spectatorFreeView;
        public HunterMessage[] hunters;
        public bool allCamerasDisrupted;
        public bool cctvLowRes;
        public bool cctvFlipped;
        public bool audienceVotingEnabled;
        public AudienceVoteMessage audienceVote;
    }

    [Serializable]
    private sealed class AudienceVoteMessage
    {
        public int roundId;
        public int secondsLeft;
        public int secondsToNext;
        public int votedChoice;
        public string kind;
        public string kindLabel;
        // Pick-one votes only: option n (1-based voteChoice) is optionIds[n - 1]; empty for yes/no votes.
        public string[] optionIds;
        public string[] optionLabels;
    }

    [Serializable]
    private sealed class HunterMessage
    {
        public int id;
        public string displayName;
    }

    [Serializable]
    private sealed class MoneyStatusMessage
    {
        public string type = "money-state";
        public int balance;
    }

    [Serializable]
    private sealed class RoomStatusMessage
    {
        public string type = "room-state";
        public string status;
        public string displayName;
    }

    [Serializable]
    private sealed class ChatStateMessage
    {
        public string type = "chat-state";
        public int playerNumber;
        public string displayName;
    }

    [Serializable]
    private sealed class ChatMessage
    {
        public string type = "chat-message";
        public int playerNumber;
        public string displayName;
        public string text;
    }

    [Serializable]
    private sealed class ChatSystemMessage
    {
        public string type = "chat-system";
        public string text;
    }

    [Serializable]
    private sealed class ChatResult
    {
        public string type = "chat-result";
        public string status;
    }

    [Serializable]
    private sealed class MissionStatusMessage
    {
        public string type = "mission-status";
        public int collected, required;
        public int alivePlayers;
        public bool completed, running;
        public int remainingSeconds;
        public string winner;
    }

    [Serializable]
    private sealed class ShopStatusMessage
    {
        public string type = "shop-state";
        public int lastRequestId;
        public ShopProductMessage[] items;
    }

    [Serializable]
    private sealed class ShopProductMessage
    {
        public string id;
        public string name;
        public int price;
        public int quantity;
    }

    [Serializable]
    private sealed class ShopResultMessage
    {
        public string type = "shop-result";
        public int requestId;
        public string itemId;
        public string status;
    }

    [Serializable]
    private sealed class ItemStatusMessage
    {
        public string type = "item-state";
        public int lastRequestId;
        public string mode;
        public string gunItemId = LiveStock.Items.ItemUseManager.CrazyGunItemId;
        public int shotCost;
        public float fireInterval;
    }

    [Serializable]
    private sealed class ItemResultMessage
    {
        public string type = "item-result";
        public int requestId;
        public string itemId;
        public int slot;
        public int index;
        public string status;
        public string objectName;
        public int kills;
    }

    [Serializable]
    private sealed class MonitorMessage
    {
        public string name;
        public string status;
        public float heat;
        public float recoveryRemaining;
        public int viewers;
    }

    [Serializable]
    private sealed class Command
    {
        public string type;
        public int index;
        public int slot;
        public float x;
        public float y;
        public string itemId;
        public int requestId;
        public string text;
        public string roomCode;
        public string hunterKey;
        public string displayName;
        public int hunterId;
        public int voteRoundId;
        public int voteChoice;
    }

    [Serializable]
    private sealed class FireResult
    {
        public string type = "cctv-fire-result";
        public int slot;
        public int index;
        public string status;
        public string objectName;
        public int kills;
    }

    private static bool IsValidHunterKey(string key)
    {
        string expected = LiveStock.Streaming.ViewerLinks.HunterKey;
        return !string.IsNullOrEmpty(expected) && !string.IsNullOrEmpty(key) &&
            string.Equals(key.Trim(), expected, StringComparison.OrdinalIgnoreCase);
    }

    private void Awake()
    {
        // Normally the key already exists: ServerConnectionManager announces the links when
        // the Lobby opens. Standalone CCTV test scenes still get one here, before signaling starts.
        LiveStock.Streaming.ViewerLinks.EnsureHunterKey(hunterKey);

        if (videoSender == null || views.Length == 0)
        {
            Debug.LogWarning("[CCTVViewSwitcher] Assign Video Sender and at least one view.", this);
            enabled = false;
            return;
        }

        if (videoSender.source != VideoStreamSource.Camera)
        {
            Debug.LogWarning("[CCTVViewSwitcher] Set Video Stream Sender Source to Camera.", this);
            enabled = false;
            return;
        }

        for (int i = 0; i < views.Length; i++)
        {
            var view = views[i];
            if (view == null || view.streamCamera == null || view.previewCamera == null ||
                view.streamCamera == view.previewCamera)
            {
                Debug.LogWarning($"[CCTVViewSwitcher] View {i + 1} needs separate stream and preview cameras.", this);
                enabled = false;
                return;
            }

            for (int j = 0; j < i; j++)
            {
                var previous = views[j];
                if (view.streamCamera == previous.streamCamera ||
                    view.streamCamera == previous.previewCamera ||
                    view.previewCamera == previous.streamCamera ||
                    view.previewCamera == previous.previewCamera)
                {
                    Debug.LogWarning("[CCTVViewSwitcher] Each view must use its own cameras.", this);
                    enabled = false;
                    return;
                }
            }
        }

        signalingManager = videoSender.GetComponent<SignalingManager>();
        sourceBroadcast = videoSender.GetComponent<Broadcast>();
        inputTemplate = videoSender.GetComponent<InputReceiver>();
        if (signalingManager == null || sourceBroadcast == null || inputTemplate == null)
        {
            Debug.LogWarning("[CCTVViewSwitcher] Keep Signaling Manager, Broadcast and Input Receiver on the template Video Sender object.", this);
            enabled = false;
            return;
        }
        inputActions = inputTemplate.actions;
        if (inputActions == null)
        {
            enabled = false;
            return;
        }
        foreach (var actionEvent in inputTemplate.actionEvents)
            for (int i = 0; i < actionEvent.GetPersistentEventCount(); i++)
                if (actionEvent.GetPersistentTarget(i) == this && actionEvent.GetPersistentMethodName(i) == nameof(OnSwitch))
                    switchAction = inputActions.FindAction(actionEvent.actionId);
        if (switchAction == null) switchAction = inputActions.FindAction("Player/CCTV Switch");

        // server_config.yml overrides; MainGame reloads every round, so the fallback is the Inspector value.
        heatLimit = ServerConfig.Float(ServerConfigKeys.CctvHeatLimit, heatLimit, 1f, 100000f);
        heatPerViewer = ServerConfig.Float(ServerConfigKeys.CctvHeatPerViewer, heatPerViewer, 0.1f, 100000f);
        coolingRate = ServerConfig.Float(ServerConfigKeys.CctvCoolingRate, coolingRate, 0f, 100000f);
        recoveryDuration = ServerConfig.Float(ServerConfigKeys.CctvRecoveryDuration, recoveryDuration, 0.1f, 600f);
        switchCooldown = ServerConfig.Float(ServerConfigKeys.CctvSwitchCooldown, switchCooldown, 0f, 600f);
        state = new CCTVMonitorState(views.Length, heatLimit, heatPerViewer,
            coolingRate, recoveryDuration, switchCooldown);
        audienceVote = new CCTVAudienceVote(
            ServerConfig.Float(ServerConfigKeys.AudienceVotingSeconds, CCTVAudienceVote.DefaultVotingSeconds, 1f, 600f),
            ServerConfig.Float(ServerConfigKeys.AudienceRoundIntervalSeconds, CCTVAudienceVote.DefaultRoundIntervalSeconds, 1f, 3600f),
            ServerConfig.Float(ServerConfigKeys.AudienceDisruptionSeconds, CCTVAudienceVote.DefaultDisruptionSeconds, 0f, 600f));

        // Register video creation before Broadcast answers the offer. Broadcast
        // continues to handle audio; it must not also send the shared video/input.
        sourceBroadcast.RemoveComponent(videoSender);
        sourceBroadcast.RemoveComponent(inputTemplate);
        senderWasEnabled = videoSender.enabled;
        inputWasEnabled = inputTemplate.enabled;
        videoSender.enabled = false;
        inputTemplate.enabled = false;
        signalingManager.RemoveSignalingHandler(sourceBroadcast);
        signalingManager.AddSignalingHandler(this);
        signalingManager.AddSignalingHandler(sourceBroadcast);
        registered = true;
        if (moneyManager != null) moneyManager.BalanceChanged += OnMoneyChanged;
        if (itemUseManager != null) itemUseManager.Impact += OnItemImpact;
        if (itemUseManager != null) itemUseManager.ModeChanged += OnItemModeChanged;
        spotlights = new Light[views.Length];
        for (int i = 0; i < views.Length; i++)
        {
            var camera = views[i].streamCamera;
            camera.enabled = false;
            var lightObject = new GameObject("CCTV Spotlight");
            lightObject.transform.SetParent(camera.transform, false);
            var light = lightObject.AddComponent<Light>();
            light.enabled = false;
            light.type = LightType.Spot;
            light.range = spotlightRange;
            light.spotAngle = spotlightAngle;
            light.intensity = spotlightIntensity;
            light.shadows = LightShadows.Hard;
            spotlights[i] = light;
        }
        ApplyPreview();
    }

    // Identify the template's old click-to-switch action so remote receivers
    // can exclude it. Inspector calls here still control the local preview.
    public void OnSwitch(InputAction.CallbackContext context)
    {
        if (context.performed)
            SwitchNext();
    }

    public void SwitchNext()
    {
        if (isActiveAndEnabled) SwitchToView((previewIndex + 1) % views.Length);
    }

    public void SwitchToView(int index)
    {
        if (!isActiveAndEnabled || state == null || index < 0 || index >= views.Length) return;
        previewIndex = index;
        ApplyPreview();
    }

    [ContextMenu("測試/進入瘋狂模式")]
    public void EnterCrazyMode()
    {
        if (!Application.isPlaying) return;
        if (!isActiveAndEnabled || shopManager == null || !shopManager.IsConfiguredFor(moneyManager) ||
            itemUseManager == null || !itemUseManager.IsConfiguredFor(shopManager) ||
            !itemUseManager.EnterCrazyMode())
            Debug.LogWarning("[CCTVViewSwitcher] Crazy mode needs the scene's configured MoneyManager, ShopManager and ItemUseManager.", this);
    }

    [ContextMenu("測試/結束本局")]
    public void EndRound()
    {
        if (Application.isPlaying && itemUseManager != null) itemUseManager.EndRound();
    }

    private void Update()
    {
        if (state == null) return;
        var runner = Fusion.NetworkRunner.GetRunnerForGameObject(gameObject);
        var round = runner != null && runner.IsRunning && runner.IsServer ? LobbySessionState.For(runner) : null;
        if (round != null && round.Phase == LobbySessionState.SessionPhase.Ended && !roundEndedApplied)
        {
            roundEndedApplied = true;
            EndRound();
        }
        state.Tick(Time.unscaledDeltaTime, ConnectedViewers());
        UpdateSpotlights();
        double now = Time.unscaledTimeAsDouble;
        bool wasAudienceRunning = audienceRoundRunning;
        audienceRoundRunning = round == null || round.Phase == LobbySessionState.SessionPhase.Running;
        if (audienceRoundRunning) UpdateAudienceVote(now, round?.World);
        else if (wasAudienceRunning) { audienceVote.Cancel(); ClearCctvEffects(); }
        foreach (var session in sessions.Values) ApplySessionViews(session);
        ApplyPreview();
        if (Time.unscaledTime >= nextStatusTime)
        {
            SendStatus();
            nextStatusTime = Time.unscaledTime + 0.2f;
        }
    }

    private void UpdateAudienceVote(double now, NetworkWorld world)
    {
        if (!AudienceVotingEnabled) return;
        if (audienceVote.Resolve(now, out bool passed))
        {
            var kind = audienceVote.Kind;
            string name = AudienceEvents.Name(kind);
            if (!passed)
            {
                BroadcastSystemMessage($"觀眾投票未通過，「{name}」不會發生。");
                return;
            }
            string prefix = !audienceVote.IsMultiChoice ? "觀眾投票通過"
                : audienceVote.WinnerVotes > 0 ? $"觀眾選出（{audienceVote.WinnerVotes} 票）" : "沒有人投票，隨機選出";
            string problem = ApplyAudienceEvent(kind, world, now);
            BroadcastSystemMessage(problem == null ? $"{prefix}：{name}！" : $"{prefix}：{name}，但{problem}");
            return;
        }
        // Automatic votes only when the server operator turned them on (off by default).
        if (!AudienceVoteSettings.AutoEnabled || !audienceVote.CanOpen(now)) return;

        foreach (var session in sessions.Values)
        {
            if (session.room != WebRoom.Spectator || session.channel?.ReadyState != RTCDataChannelState.Open) continue;
            if (AudienceVoteSettings.TryPickAutoKind(world, out var kind))
                audienceVote.TryOpenKind(now, kind);
            return;
        }
    }

    internal bool CanLaunchAudienceVote => isActiveAndEnabled && AudienceVotingEnabled && audienceVote is { IsOpen: false };

    internal bool IsAudienceVoteOpen => audienceVote is { IsOpen: true };

    internal int AudienceVoteSecondsLeft => audienceVote?.SecondsLeft(Time.unscaledTimeAsDouble) ?? 0;

    internal CCTVAudienceVote.EventKind AudienceVoteKind => audienceVote?.Kind ?? default;

    internal bool IsAudienceChoiceVote => audienceVote is { IsMultiChoice: true };

    /// <summary>Server: opens a vote for the event selected in the server's vote panel.</summary>
    internal bool TryLaunchAudienceVote(NetworkWorld world) => TryLaunchAudienceVote(world, AudienceVoteSettings.SelectedKind);

    internal bool TryLaunchAudienceVote(NetworkWorld world, CCTVAudienceVote.EventKind kind)
    {
        if (!CanLaunchAudienceVote || world == null || !AudienceVoteSettings.CanRun(kind, world) ||
            !audienceVote.TryOpenKind(Time.unscaledTimeAsDouble, kind, manual: true)) return false;
        SendStatus();
        return true;
    }

    /// <summary>
    /// Server: makes a passed or picked event happen. Returns null on success, or why it could not fully happen
    /// (shown after 「但」 in the result broadcast).
    /// </summary>
    private string ApplyAudienceEvent(CCTVAudienceVote.EventKind kind, NetworkWorld world, double now)
    {
        switch (kind)
        {
            case CCTVAudienceVote.EventKind.CameraObstruction:
                return null; // CCTVAudienceVote.Resolve already started the obstruction.
            case CCTVAudienceVote.EventKind.CctvLowRes:
                cctvLowResEndsAt = now + AudienceEvents.CctvLowResSeconds;
                return null;
            case CCTVAudienceVote.EventKind.CctvFlip:
                cctvFlipEndsAt = now + AudienceEvents.CctvFlipSeconds;
                return null;
        }
        if (world == null) return "目前無法執行。";
        switch (kind)
        {
            case CCTVAudienceVote.EventKind.ExtraApple:
                return world.TryAddAudienceApple() ? null : "目前無法追加蘋果。";
            case CCTVAudienceVote.EventKind.AppleInflation:
            {
                int added = world.TryAddAudienceApples(AudienceEvents.AppleInflationCount);
                return added == AudienceEvents.AppleInflationCount ? null
                    : added > 0 ? $"只追加了 {added} 顆蘋果。" : "目前無法追加蘋果。";
            }
            case CCTVAudienceVote.EventKind.Shuffle:
                return world.ShufflePlayers() > 0 ? null : "目前沒有可以傳送的玩家或重生點。";
            case CCTVAudienceVote.EventKind.NpcFrenzy:
                world.StartNpcFrenzy();
                return null;
            case CCTVAudienceVote.EventKind.PlayerSlow:
                world.StartPlayerSlow();
                return null;
            case CCTVAudienceVote.EventKind.PoopRain:
                world.StartPoopRain();
                return null;
            case CCTVAudienceVote.EventKind.GiantNpc:
                world.StartGiantNpc();
                return null;
            default:
                return "這個事件還沒有效果。";
        }
    }

    private bool CctvLowResActive(double now) => now < cctvLowResEndsAt;

    private bool CctvFlipActive(double now) => now < cctvFlipEndsAt;

    private void ClearCctvEffects()
    {
        cctvLowResEndsAt = 0;
        cctvFlipEndsAt = 0;
    }

    /// <summary>
    /// The web page shows a flipped feed by rotating the video 180° and still reports where the click landed on the
    /// unrotated element, so turn that point back to hit what the hunter actually aimed at.
    /// </summary>
    private Vector3 AimViewportPoint(float x, float y)
        => CctvFlipActive(Time.unscaledTimeAsDouble) ? new Vector3(1f - x, 1f - y, 0f) : new Vector3(x, y, 0f);

    /// <summary>Server: opens a vote where spectators pick which random event happens; the most-voted one runs.</summary>
    internal bool TryLaunchChoiceVote(NetworkWorld world)
    {
        if (!CanLaunchAudienceVote || world == null ||
            !audienceVote.TryOpenChoice(Time.unscaledTimeAsDouble, AudienceVoteSettings.RunnableChoiceKinds(world))) return false;
        SendStatus();
        return true;
    }

    private string MonitorName(int index) => string.IsNullOrWhiteSpace(views[index].displayName)
        ? $"CCTV {index + 1:00}" : views[index].displayName;

    private void UpdateSpotlights()
    {
        if (cctvWorld == null)
        {
            var runner = Fusion.NetworkRunner.GetRunnerForGameObject(gameObject);
            if (runner != null && runner.IsRunning && runner.IsServer)
            {
                var world = NetworkWorld.For(runner);
                if (world != null && world.Object != null && world.Object.IsValid && world.Object.HasStateAuthority)
                {
                    cctvWorld = world;
                    world.SetCctvSource(this);
                }
            }
        }
        for (int i = 0; i < spotlights.Length; i++)
        {
            var monitor = state.Monitors[i];
            spotlights[i].enabled = spotlightRange > 0 && spotlightIntensity > 0 &&
                monitor.Viewers > 0 && !monitor.Overheated;
        }
    }

    private static readonly List<Renderer> exposureRenderers = new();
    private readonly Vector3[] exposurePoints = new Vector3[10];

    /// <summary>
    /// Server: true when the sheep is visible in any CCTV picture someone is watching right now:
    /// inside that camera's view (same field of view and far plane as the stream) and not hidden behind
    /// a wall. Several points over the head and body are tested, so a partly visible sheep counts.
    /// <paramref name="cameraPosition"/> is the camera that saw it (its spotlight sits there), for the alert sound.
    /// </summary>
    internal bool IsTargetSeen(Vector3 bodyCenter, bool hasHead, Vector3 head, Transform target, out Vector3 cameraPosition)
    {
        cameraPosition = default;
        if (!isActiveAndEnabled || state == null || views == null || target == null) return false;
        int count = CollectExposurePoints(bodyCenter, hasHead, head, target);
        var physics = gameObject.scene.GetPhysicsScene();
        int occluders = spotlightOccluders & ~WaterCollisionLayer;
        for (int i = 0; i < views.Length && i < state.Monitors.Length; i++)
        {
            var monitor = state.Monitors[i];
            var camera = views[i]?.streamCamera;
            if (camera == null || monitor.Viewers <= 0 || monitor.Overheated) continue;
            for (int p = 0; p < count; p++)
                if (CameraSees(physics, camera, exposurePoints[p], target, occluders))
                {
                    cameraPosition = camera.transform.position;
                    return true;
                }
        }
        return false;
    }

    private int CollectExposurePoints(Vector3 bodyCenter, bool hasHead, Vector3 head, Transform target)
    {
        int count = 0;
        exposurePoints[count++] = bodyCenter;
        if (hasHead) exposurePoints[count++] = head;
        target.GetComponentsInChildren(false, exposureRenderers);
        bool hasBounds = false;
        var bounds = default(Bounds);
        foreach (var renderer in exposureRenderers)
        {
            if (!renderer.enabled || renderer is ParticleSystemRenderer || renderer is TrailRenderer) continue;
            if (!hasBounds) { bounds = renderer.bounds; hasBounds = true; }
            else bounds.Encapsulate(renderer.bounds);
        }
        exposureRenderers.Clear();
        // Ignore stray bounds (e.g. a renderer left far away) so the sample points stay on the sheep.
        if (!hasBounds || bounds.extents.sqrMagnitude > 9f || (bounds.center - bodyCenter).sqrMagnitude > 9f) return count;
        Vector3 c = bounds.center, e = bounds.extents * 0.7f;
        exposurePoints[count++] = c;
        exposurePoints[count++] = c + Vector3.up * e.y;
        exposurePoints[count++] = c + new Vector3(e.x, 0f, 0f);
        exposurePoints[count++] = c - new Vector3(e.x, 0f, 0f);
        exposurePoints[count++] = c + new Vector3(0f, 0f, e.z);
        exposurePoints[count++] = c - new Vector3(0f, 0f, e.z);
        return count;
    }

    internal static bool CameraSees(PhysicsScene physics, Camera camera, Vector3 point, Transform target, int occluders)
    {
        Vector3 viewport = camera.WorldToViewportPoint(point);
        if (viewport.z < camera.nearClipPlane || viewport.z > camera.farClipPlane ||
            viewport.x < 0f || viewport.x > 1f || viewport.y < 0f || viewport.y > 1f) return false;
        Vector3 origin = camera.transform.position;
        Vector3 offset = point - origin;
        float distance = offset.magnitude;
        if (distance <= Mathf.Epsilon) return true;
        return !physics.Raycast(origin, offset / distance, out var hit, distance, occluders, QueryTriggerInteraction.Ignore)
            || hit.collider.transform.IsChildOf(target);
    }

    private const int WaterCollisionLayer = 1 << 4; // Unity's built-in Water layer holds player-only river banks.

    internal static bool HitsSpotlight(PhysicsScene physics, Light light, Vector3 point, Transform target, int occluders)
    {
        var source = light.transform;
        var offset = point - source.position;
        float distanceSquared = offset.sqrMagnitude;
        if (distanceSquared <= Mathf.Epsilon || distanceSquared > light.range * light.range) return false;
        float distance = Mathf.Sqrt(distanceSquared);
        Vector3 direction = offset / distance;
        if (Vector3.Dot(source.forward, direction) < Mathf.Cos(light.spotAngle * .5f * Mathf.Deg2Rad)) return false;
        return !physics.Raycast(source.position, direction, out var hit, distance, occluders & ~WaterCollisionLayer, QueryTriggerInteraction.Ignore)
            || hit.collider.transform.IsChildOf(target);
    }

    private void OnDisable()
    {
        audienceVote?.Cancel();
        ClearCctvEffects();
        if (spotlights == null) return;
        foreach (var light in spotlights)
            if (light != null) light.enabled = false;
    }

    private IEnumerable<string> ConnectedViewers()
    {
        foreach (var entry in sessions)
            if (entry.Value.room == WebRoom.Player &&
                entry.Value.views[0].sender.Transceivers.ContainsKey(entry.Key) && IsConnected(entry.Key))
                yield return entry.Key;
    }

    private void SwitchNextFor(string connectionId, int slot = 0)
    {
        if (!state.Viewers.TryGetValue(connectionId, out var viewer) || slot < 0 || slot > 1 || viewer.IndexAt(slot) < 0) return;
        for (int offset = 1; offset < views.Length; offset++)
        {
            int index = (viewer.IndexAt(slot) + offset) % views.Length;
            if (!state.Monitors[index].Overheated)
            {
                SwitchFor(connectionId, index, slot);
                return;
            }
        }
    }

    private void SwitchFor(string connectionId, int index, int slot = 0)
    {
        if (!isActiveAndEnabled || !sessions.TryGetValue(connectionId, out var session) ||
            !IsConnected(connectionId) || !state.TrySwitch(connectionId, index, slot)) return;
        session.warmupEndsAt = Time.unscaledTimeAsDouble + Mathf.Max(0, switchWarmup);
        state.Tick(0, ConnectedViewers());
        ApplySessionViews(session);
        previewIndex = index;
        ApplyPreview();
        SendStatus();
    }

    private void ApplyPreview()
    {
        for (int i = 0; i < views.Length; i++)
        {
            views[i].previewCamera.enabled = i == previewIndex;
            SetBlackout(views[i].previewCamera, state.Monitors[i].Overheated);
        }
    }

    private void ApplySessionViews(Session session)
    {
        if (session.room == WebRoom.Spectator && session.spectatorFreeIndex >= 0)
        {
            // An outsider: shows the chosen monitor (blacked out while a hunter has it overheated).
            ApplySessionView(session.views[0], session.spectatorFreeIndex);
            return;
        }
        if (session.room == WebRoom.Spectator)
        {
            Session target = null;
            foreach (var hunter in hunters)
            {
                if (hunter == null) continue;
                target ??= hunter;
                if (hunter.chatPlayerNumber != session.spectatedHunterId) continue;
                target = hunter;
                break;
            }
            session.spectatedHunterId = target?.chatPlayerNumber ?? 0;
            ApplySessionView(session.views[0], target?.viewer.SelectedIndex ?? 0);
            return;
        }
        for (int slot = 0; slot < session.views.Length; slot++)
            ApplySessionView(session.views[slot], session.viewer.IndexAt(slot), session.room == WebRoom.Player);
    }

    private void ApplySessionView(ViewOutput session, int index, bool admitted = true)
    {
        bool active = index >= 0;
        if (session.sender.Track != null && session.sender.Track.Enabled != active)
            session.sender.Track.Enabled = active;
        if (!active)
        {
            SetBlackout(session.camera, false);
            session.camera.enabled = false;
            return;
        }
        if (session.appliedIndex != index)
        {
            SetBlackout(session.camera, false);
            // Retain this session's render texture and video track when changing
            // viewpoint; never replace another browser's sender source.
            var texture = session.camera.targetTexture;
            session.camera.CopyFrom(views[index].streamCamera);
            session.camera.targetTexture = texture;
            var sourceData = views[index].streamCamera.GetComponent<UniversalAdditionalCameraData>();
            var outputData = session.camera.GetComponent<UniversalAdditionalCameraData>();
            if (sourceData != null)
            {
                if (outputData == null) outputData = session.camera.gameObject.AddComponent<UniversalAdditionalCameraData>();
                JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(sourceData), outputData);
            }
            else if (outputData != null) outputData.enabled = false;
            session.appliedIndex = index;
        }
        session.camera.enabled = true;
        session.camera.transform.SetPositionAndRotation(views[index].streamCamera.transform.position,
            views[index].streamCamera.transform.rotation);
        SetBlackout(session.camera, !admitted || state.Monitors[index].Overheated);
    }

    private void LateUpdate()
    {
        // Follow moving physical monitors after their gameplay scripts update.
        foreach (var session in sessions.Values)
            foreach (var output in session.views)
            if (output.camera.enabled && output.appliedIndex >= 0)
            {
                var source = views[output.appliedIndex].streamCamera.transform;
                output.camera.transform.SetPositionAndRotation(source.position, source.rotation);
            }
    }

    public void OnOffer(SignalingEventData data)
    {
        if (!isActiveAndEnabled || sessions.ContainsKey(data.connectionId)) return;
        var output = new GameObject("CCTV Viewer " + data.connectionId);
        output.SetActive(false);
        output.transform.SetParent(transform, false);
        var session = new Session {
            output = output, input = output.AddComponent<InputReceiver>(), viewer = state.AddViewer(data.connectionId)
        };
        // Copy component settings only. Instantiating the template GameObject
        // would duplicate its Signaling Manager, Broadcast and AudioListener.
        for (int slot = 0; slot < session.views.Length; slot++)
        {
            var viewObject = new GameObject("View " + (slot + 1));
            viewObject.transform.SetParent(output.transform, false);
            var view = new ViewOutput { camera = viewObject.AddComponent<Camera>(),
                sender = viewObject.AddComponent<VideoStreamSender>() };
            session.views[slot] = view;
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(videoSender), view.sender);
            view.sender.source = VideoStreamSource.Camera;
            view.sender.sourceCamera = view.camera;
            // Even an initially hidden slot needs a valid capture source.
            ApplySessionView(view, session.viewer.SelectedIndex, false);
        }
        session.input.actions = inputActions;
        session.input.defaultActionMap = inputTemplate.defaultActionMap;
        var events = new List<PlayerInput.ActionEvent>();
        foreach (var actionEvent in inputTemplate.actionEvents)
            if (switchAction == null || actionEvent.actionId != switchAction.id.ToString()) events.Add(actionEvent);
        session.input.actionEvents = new ReadOnlyArray<PlayerInput.ActionEvent>(events.ToArray());
        sessions.Add(data.connectionId, session);
        ApplySessionViews(session);
        output.SetActive(true);
        session.actions = session.input.actions;
        // Both views are available in the initial answer without another
        // connection or an extra UI switch. Audio remains a single shared track.
        foreach (var view in session.views) AddSender(data.connectionId, view.sender);
        ApplySessionViews(session);
    }

    private void RememberOutput(Camera camera)
    {
        cameraOutputs[camera] = new CameraOutput {
            cullingMask = camera.cullingMask, clearFlags = camera.clearFlags,
            backgroundColor = camera.backgroundColor
        };
    }

    private void SetBlackout(Camera camera, bool blackout)
    {
        if (blackout)
        {
            if (!blackedOutCameras.Add(camera)) return;
            RememberOutput(camera);
        }
        else if (!blackedOutCameras.Remove(camera)) return;
        var output = cameraOutputs[camera];
        camera.cullingMask = blackout ? 0 : output.cullingMask;
        camera.clearFlags = blackout ? CameraClearFlags.SolidColor : output.clearFlags;
        camera.backgroundColor = blackout ? Color.black : output.backgroundColor;
    }

    // A separate JSON channel; keep the official binary "input" channel unchanged.
    public void OnAddChannel(SignalingEventData data)
    {
        if (!isActiveAndEnabled || !sessions.TryGetValue(data.connectionId, out var session)) return;
        if (data.channel.Label == "input")
        {
            if (session.room == WebRoom.Player) session.input.SetChannel(data.connectionId, data.channel);
            return;
        }
        if (data.channel.Label != "cctv") return;
        RemoveStatusChannel(data.connectionId);
        session.channel = data.channel;
        session.onMessage = bytes =>
        {
            if (session.channel == data.channel) ReceiveCommand(data.connectionId, bytes);
        };
        session.onClose = () =>
        {
            if (session.channel == data.channel) RemoveStatusChannel(data.connectionId);
        };
        session.channel.OnMessage += session.onMessage;
        session.channel.OnClose += session.onClose;
    }

    private void ReceiveCommand(string connectionId, byte[] bytes)
    {
        if (!isActiveAndEnabled || state == null || bytes.Length > 1024 ||
            !sessions.TryGetValue(connectionId, out var session) || session.channel == null ||
            session.channel.ReadyState != RTCDataChannelState.Open) return;
        Command command;
        try { command = JsonUtility.FromJson<Command>(Encoding.UTF8.GetString(bytes)); }
        catch (ArgumentException) { return; }
        if (command == null) return;
        if (command.type == "cctv-ready")
        {
            if (session.room == WebRoom.None)
            {
                string displayName = command.displayName?.Trim();
                string status = IsValidChatText(displayName, DisplayNameLimit)
                    ? AdmitToRoom(session, command.roomCode, command.hunterKey) : "invalid-name";
                if (session.room != WebRoom.None) session.displayName = displayName;
                session.channel.Send(JsonUtility.ToJson(new RoomStatusMessage {
                    status = status, displayName = session.displayName
                }));
            }
            if (session.room == WebRoom.None) return;
            ApplySessionViews(session);
            session.missionCollected = -1;
            session.missionRequired = -1;
            if (session.chatPlayerNumber == 0)
            {
                session.chatPlayerNumber = ++nextChatPlayerNumber;
                if (session.room == WebRoom.Player)
                    hunterRoster[Array.IndexOf(hunters, session)] = new HunterMessage {
                        id = session.chatPlayerNumber, displayName = session.displayName
                    };
                session.channel.Send(JsonUtility.ToJson(new ChatStateMessage {
                    playerNumber = session.chatPlayerNumber, displayName = session.displayName
                }));
            }
            if (session.room == WebRoom.Spectator)
            {
                SendStatus();
                return;
            }
            // Data-channel open can precede the peer's Connected notification.
            // The open, session-owned channel is sufficient for this handshake.
            if (moneyManager != null && moneyManager.isActiveAndEnabled)
            {
                moneyManager.RegisterPlayer(connectionId);
                moneyManager.StartIncome(connectionId);
                SendMoneyStatus(connectionId);
            }
            if (shopManager != null && shopManager.IsConfiguredFor(moneyManager))
            {
                shopManager.RegisterPlayer(connectionId);
                SendShopStatus(connectionId, session, session.channel);
            }
            if (itemUseManager != null && itemUseManager.IsConfiguredFor(shopManager))
            {
                itemUseManager.RegisterPlayer(connectionId);
                SendItemStatus(connectionId, session, session.channel);
            }
        }
        else if (session.room == WebRoom.None) return;
        else if (command.type == "chat-send")
        {
            BroadcastChat(session, command.text);
            return;
        }
        else if (session.room == WebRoom.Spectator)
        {
            if (command.type == "audience-vote" && AudienceVotingEnabled &&
                audienceVote.TryVote(session.chatPlayerNumber, command.voteRoundId,
                    command.voteChoice, Time.unscaledTimeAsDouble))
                SendStatus();
            if (command.type == "spectator-follow" && command.hunterId > 0)
                foreach (var hunter in hunters)
                {
                    if (hunter?.chatPlayerNumber != command.hunterId) continue;
                    session.spectatedHunterId = command.hunterId;
                    session.spectatorFreeIndex = -1;
                    ApplySessionViews(session);
                    SendStatus();
                    break;
                }
            // Free camera: no cooldown or warmup, and spectators never add heat or reveal anyone.
            if (command.type == "spectator-view" && command.index >= 0 && command.index < views.Length &&
                !state.Monitors[command.index].Overheated)
            {
                session.spectatorFreeIndex = command.index;
                ApplySessionViews(session);
                SendStatus();
            }
            return;
        }
        else if (!IsConnected(connectionId)) return;
        else if (command.type == "cctv-select") SwitchFor(connectionId, command.index, command.slot);
        else if (command.type == "cctv-next") SwitchNextFor(connectionId, command.slot);
        else if (command.type == "cctv-fire") Fire(connectionId, command);
        else if (command.type == "shop-buy") Purchase(connectionId, session, command);
        else if (command.type == "item-use") UseItem(connectionId, session, command);
        SendStatus();
    }

    private string AdmitToRoom(Session session, string roomCode, string key)
    {
        switch (roomCode)
        {
            case SpectatorRoomCode:
                session.room = WebRoom.Spectator;
                return "spectator";
            case PlayerRoomCode:
                // Hunters must come from the private hunter link; the audience QR code has no key.
                if (!IsValidHunterKey(key)) return "bad-key";
                int slot = Array.IndexOf(hunters, null);
                if (slot < 0) return "full";
                hunters[slot] = session;
                session.room = WebRoom.Player;
                return "player";
            default:
                return "invalid";
        }
    }

    private void BroadcastChat(Session sender, string text)
    {
        if (sender.chatPlayerNumber == 0) return;
        text = text?.Trim();
        bool valid = IsValidChatText(text);
        double now = Time.unscaledTimeAsDouble;
        if (!valid || now < sender.nextChatSendTime)
        {
            sender.channel.Send(JsonUtility.ToJson(new ChatResult { status = valid ? "slow-down" : "invalid" }));
            return;
        }

        sender.nextChatSendTime = now + ChatSendInterval;
        SendChatToRoom(JsonUtility.ToJson(new ChatMessage {
            playerNumber = sender.chatPlayerNumber, displayName = sender.displayName, text = text
        }));
        ForwardDanmaku(sender.displayName, text, false);
    }

    /// <summary>Mirrors web chat and system broadcasts to the VR players' HUD as danmaku.</summary>
    private void ForwardDanmaku(string author, string text, bool system)
    {
        var runner = Fusion.NetworkRunner.GetRunnerForGameObject(gameObject);
        if (runner == null || !runner.IsRunning || !runner.IsServer) return;
        var world = NetworkWorld.For(runner);
        if (world != null) world.SendDanmaku(author, text, system);
    }

    /// <summary>Called by server gameplay after confirming an event. Connected web players and spectators; no replay.</summary>
    public void BroadcastSystemMessage(string text)
    {
        if (!Application.isPlaying || !isActiveAndEnabled) return;
        text = text?.Trim();
        if (!IsValidChatText(text)) return;
        SendChatToRoom(JsonUtility.ToJson(new ChatSystemMessage { text = text }));
        ForwardDanmaku(null, text, true);
    }

    private static bool IsValidChatText(string text, int maxLength = ChatMessageLimit)
    {
        if (string.IsNullOrEmpty(text) || text.Length > maxLength) return false;
        foreach (char c in text)
            if (char.IsControl(c)) return false;
        return true;
    }

    private void SendChatToRoom(string message)
    {
        foreach (var recipient in sessions.Values)
        {
            if (recipient.chatPlayerNumber != 0 && recipient.channel?.ReadyState == RTCDataChannelState.Open)
                recipient.channel.Send(message);
        }
    }

    private void Fire(string connectionId, Command command)
    {
        var session = sessions[connectionId];
        if (session.channel == null || session.channel.ReadyState != RTCDataChannelState.Open) return;
        var result = new FireResult { slot = command.slot, index = command.index, status = "unavailable" };
        if (!RoundRunning()) { session.channel.Send(JsonUtility.ToJson(result)); return; }
        // An assigned item manager opts the scene in, including when its setup is invalid.
        // Never restore free test ammunition as a fallback for a broken item configuration.
        if (itemUseManager != null)
        {
            result.status = "item-required";
            session.channel.Send(JsonUtility.ToJson(result));
            return;
        }
        if (Time.unscaledTimeAsDouble >= session.warmupEndsAt &&
            projectilePrefab != null && command.slot >= 0 && command.slot < session.views.Length &&
            command.x >= 0 && command.x <= 1 && command.y >= 0 && command.y <= 1 &&
            state.Viewers[connectionId].IndexAt(command.slot) == command.index &&
            command.index >= 0 && !state.Monitors[command.index].Overheated)
        {
            var output = session.views[command.slot];
            ApplySessionView(output, command.index);
            Ray ray = output.camera.ViewportPointToRay(AimViewportPoint(command.x, command.y));
            var projectile = Instantiate(projectilePrefab, ray.GetPoint(0.12f), Quaternion.LookRotation(ray.direction));
            projectile.Launch(ray.direction, (status, objectName) =>
            {
                if (this == null || !isActiveAndEnabled ||
                    !sessions.TryGetValue(connectionId, out var current) || current != session ||
                    session.channel == null || session.channel.ReadyState != RTCDataChannelState.Open) return;
                if (status == "kill") session.kills++;
                var impact = new FireResult {
                    slot = command.slot, index = command.index,
                    status = status, objectName = objectName ?? "", kills = session.kills
                };
                session.channel.Send(JsonUtility.ToJson(impact));
            });
            result.status = "launched";
        }
        session.channel.Send(JsonUtility.ToJson(result));
    }

    private void OnMoneyChanged(string connectionId, int balance)
    {
        SendMoneyStatus(connectionId);
    }

    private void SendMoneyStatus(string connectionId)
    {
        if (!isActiveAndEnabled || moneyManager == null || !moneyManager.isActiveAndEnabled ||
            !sessions.TryGetValue(connectionId, out var session) ||
            session.channel == null || session.channel.ReadyState != RTCDataChannelState.Open ||
            !moneyManager.TryGetBalance(connectionId, out int balance)) return;
        session.channel.Send(JsonUtility.ToJson(new MoneyStatusMessage { balance = balance }));
    }

    private bool IsCurrentChannel(string connectionId, Session session, RTCDataChannel channel)
    {
        return isActiveAndEnabled && sessions.TryGetValue(connectionId, out var current) &&
            current == session && channel != null && session.channel == channel &&
            channel.ReadyState == RTCDataChannelState.Open;
    }

    private void SendShopStatus(string connectionId, Session session, RTCDataChannel channel)
    {
        if (!IsCurrentChannel(connectionId, session, channel) || shopManager == null ||
            !shopManager.IsConfiguredFor(moneyManager) ||
            !shopManager.TryGetLastRequestId(connectionId, out int lastRequestId)) return;
        var message = new ShopStatusMessage {
            lastRequestId = lastRequestId,
            items = new ShopProductMessage[shopManager.ProductCount]
        };
        for (int i = 0; i < message.items.Length; i++)
        {
            var product = shopManager.GetProduct(i);
            if (!shopManager.TryGetQuantity(connectionId, product.Id, out int quantity)) return;
            message.items[i] = new ShopProductMessage {
                id = product.Id, name = product.Name, price = product.Price, quantity = quantity
            };
        }
        channel.Send(JsonUtility.ToJson(message));
    }

    private void OnItemModeChanged()
    {
        foreach (var entry in sessions)
            SendItemStatus(entry.Key, entry.Value, entry.Value.channel);
        if (itemUseManager.Mode == LiveStock.Economy.ItemUseState.UseMode.Crazy)
            BroadcastSystemMessage("已進入瘋狂模式！");
        else if (!AudienceVotingEnabled)
        {
            audienceVote.Cancel();
            SendStatus();
        }
    }

    private void SendItemStatus(string connectionId, Session session, RTCDataChannel channel)
    {
        if (!IsCurrentChannel(connectionId, session, channel) || itemUseManager == null ||
            !itemUseManager.IsConfiguredFor(shopManager) ||
            !itemUseManager.TryGetLastRequestId(connectionId, out int lastRequestId)) return;
        string mode = itemUseManager.Mode == LiveStock.Economy.ItemUseState.UseMode.Crazy ? "crazy"
            : itemUseManager.Mode == LiveStock.Economy.ItemUseState.UseMode.Ended ? "ended" : "normal";
        channel.Send(JsonUtility.ToJson(new ItemStatusMessage {
            lastRequestId = lastRequestId, mode = mode, fireInterval = itemUseManager.CrazyFireInterval,
            shotCost = itemUseManager.CrazyShotCost
        }));
    }

    private void UseItem(string connectionId, Session session, Command command)
    {
        var channel = session.channel;
        var status = LiveStock.Economy.ItemUseState.UseStatus.Unavailable;
        if (RoundRunning() && itemUseManager != null && shopManager != null &&
            shopManager.IsConfiguredFor(moneyManager) && itemUseManager.IsConfiguredFor(shopManager))
        {
            Ray ray = default;
            bool allowed = Time.unscaledTimeAsDouble >= session.warmupEndsAt &&
                command.slot >= 0 && command.slot < session.views.Length &&
                command.index >= 0 && command.index < views.Length &&
                command.x >= 0 && command.x <= 1 && command.y >= 0 && command.y <= 1 &&
                state.Viewers.TryGetValue(connectionId, out var viewer) &&
                viewer.IndexAt(command.slot) == command.index && !state.Monitors[command.index].Overheated;
            if (allowed)
            {
                var output = session.views[command.slot];
                allowed = output != null && output.camera != null;
                if (allowed)
                {
                    ApplySessionView(output, command.index);
                    ray = output.camera.ViewportPointToRay(AimViewportPoint(command.x, command.y));
                }
            }
            status = itemUseManager.Use(connectionId, command.itemId, command.requestId,
                ray, command.slot, command.index, allowed).Status;
        }
        SendShopStatus(connectionId, session, channel);
        SendItemStatus(connectionId, session, channel);
        if (!IsCurrentChannel(connectionId, session, channel)) return;
        channel.Send(JsonUtility.ToJson(new ItemResultMessage {
            requestId = command.requestId, itemId = command.itemId,
            slot = command.slot, index = command.index,
            status = ItemStatusName(status), objectName = "", kills = session.kills
        }));
    }

    private void OnItemImpact(string connectionId, LiveStock.Items.ItemUseManager.ItemImpact impact)
    {
        if (!isActiveAndEnabled || !sessions.TryGetValue(connectionId, out var session) ||
            !IsCurrentChannel(connectionId, session, session.channel)) return;
        session.kills += impact.KillCount;
        session.channel.Send(JsonUtility.ToJson(new ItemResultMessage {
            requestId = impact.RequestId, itemId = impact.ItemId,
            slot = impact.Slot, index = impact.Index, status = impact.Status,
            objectName = impact.ObjectName ?? "", kills = session.kills
        }));
    }

    private static string ItemStatusName(LiveStock.Economy.ItemUseState.UseStatus status)
    {
        switch (status)
        {
            case LiveStock.Economy.ItemUseState.UseStatus.Launched: return "launched";
            case LiveStock.Economy.ItemUseState.UseStatus.NoStock: return "no-stock";
            case LiveStock.Economy.ItemUseState.UseStatus.InvalidItem: return "invalid-item";
            case LiveStock.Economy.ItemUseState.UseStatus.InvalidRequest: return "invalid-request";
            case LiveStock.Economy.ItemUseState.UseStatus.UnknownPlayer: return "unknown-player";
            case LiveStock.Economy.ItemUseState.UseStatus.Cooldown: return "cooldown";
            case LiveStock.Economy.ItemUseState.UseStatus.StaleRequest: return "stale-request";
            case LiveStock.Economy.ItemUseState.UseStatus.InsufficientFunds: return "insufficient-funds";
            case LiveStock.Economy.ItemUseState.UseStatus.RoundEnded: return "round-ended";
            default: return "unavailable";
        }
    }

    private void Purchase(string connectionId, Session session, Command command)
    {
        var channel = session.channel;
        bool purchasingAllowed = itemUseManager == null ||
            itemUseManager.Mode == LiveStock.Economy.ItemUseState.UseMode.Normal;
        var result = purchasingAllowed && shopManager != null && shopManager.IsConfiguredFor(moneyManager)
            ? shopManager.Purchase(connectionId, command.itemId, command.requestId)
            : new LiveStock.Economy.ShopState.PurchaseResult(command.requestId, command.itemId,
                LiveStock.Economy.ShopState.PurchaseStatus.Unavailable);
        SendShopStatus(connectionId, session, channel);
        if (!IsCurrentChannel(connectionId, session, channel)) return;
        channel.Send(JsonUtility.ToJson(new ShopResultMessage {
            requestId = result.RequestId, itemId = result.ItemId, status = ShopStatusName(result.Status)
        }));
    }

    private static string ShopStatusName(LiveStock.Economy.ShopState.PurchaseStatus status)
    {
        switch (status)
        {
            case LiveStock.Economy.ShopState.PurchaseStatus.Success: return "success";
            case LiveStock.Economy.ShopState.PurchaseStatus.InsufficientFunds: return "insufficient-funds";
            case LiveStock.Economy.ShopState.PurchaseStatus.InvalidItem: return "invalid-item";
            case LiveStock.Economy.ShopState.PurchaseStatus.InvalidRequest: return "invalid-request";
            case LiveStock.Economy.ShopState.PurchaseStatus.UnknownPlayer: return "unknown-player";
            case LiveStock.Economy.ShopState.PurchaseStatus.InventoryFull: return "inventory-full";
            case LiveStock.Economy.ShopState.PurchaseStatus.StaleRequest: return "stale-request";
            default: return "unavailable";
        }
    }

    private void SendStatus()
    {
        if (state == null) return;
        double now = Time.unscaledTimeAsDouble;
        var vote = new AudienceVoteMessage {
            roundId = audienceVote.RoundId, secondsLeft = audienceVote.SecondsLeft(now),
            secondsToNext = audienceVote.SecondsToNext(now),
            kind = CCTVAudienceVote.KindId(audienceVote.Kind),
            kindLabel = CCTVAudienceVote.KindLabel(audienceVote.Kind)
        };
        if (audienceVote.IsMultiChoice && audienceVote.IsOpen)
        {
            var options = audienceVote.Options;
            vote.optionIds = new string[options.Count];
            vote.optionLabels = new string[options.Count];
            for (int i = 0; i < options.Count; i++)
            {
                vote.optionIds[i] = CCTVAudienceVote.KindId(options[i]);
                vote.optionLabels[i] = CCTVAudienceVote.KindLabel(options[i]);
            }
        }
        var message = new StatusMessage {
            heatLimit = state.HeatLimit, cooldownDuration = switchCooldown, warmupDuration = switchWarmup,
            audienceVotingEnabled = AudienceVotingEnabled, audienceVote = vote,
            allCamerasDisrupted = audienceVote.IsDisrupted(now),
            cctvLowRes = CctvLowResActive(now),
            cctvFlipped = CctvFlipActive(now),
            monitors = new MonitorMessage[views.Length]
        };
        for (int i = 0; i < views.Length; i++)
        {
            var monitor = state.Monitors[i];
            message.monitors[i] = new MonitorMessage {
                name = MonitorName(i),
                status = monitor.Overheated ? "overheated" : monitor.Viewers > 0 ? "watching" : "ready",
                heat = monitor.Heat, recoveryRemaining = monitor.RecoveryRemaining, viewers = monitor.Viewers
            };
        }
        foreach (var entry in sessions)
        {
            if (entry.Value.channel == null || entry.Value.channel.ReadyState != RTCDataChannelState.Open) continue;
            var session = entry.Value;
            bool spectator = session.room == WebRoom.Spectator;
            message.selectedIndex = spectator ? session.views[0].appliedIndex : session.viewer.SelectedIndex;
            message.spectatorFreeView = spectator && session.spectatorFreeIndex >= 0;
            message.spectatedHunterId = spectator && !message.spectatorFreeView ? session.spectatedHunterId : 0;
            message.hunters = spectator ? hunterRoster : null;
            // DEMO TEMPORARY: 保留陣列格式相容前端，但第二槽固定為 -1。
            message.selectedIndices = new[] { message.selectedIndex, -1 };
            message.videoMids = new string[entry.Value.views.Length];
            for (int slot = 0; slot < message.videoMids.Length; slot++)
                if (entry.Value.views[slot].sender.Transceivers.TryGetValue(entry.Key, out var transceiver))
                    message.videoMids[slot] = transceiver.Mid;
            message.cooldownRemaining = spectator ? 0 : session.viewer.CooldownRemaining;
            message.warmupRemaining = spectator ? 0 :
                (float)Math.Max(0, session.warmupEndsAt - Time.unscaledTimeAsDouble);
            vote.votedChoice = spectator ? audienceVote.VotedFor(session.chatPlayerNumber) : 0;
            entry.Value.channel.Send(JsonUtility.ToJson(message));
            if (entry.Value.room != WebRoom.None) SendMissionStatus(entry.Value);
        }
    }

    /// <summary>Sends shared progress on changes and on every new browser's ready handshake.</summary>
    private void SendMissionStatus(Session session)
    {
        var runner = Fusion.NetworkRunner.GetRunnerForGameObject(gameObject);
        var world = runner != null && runner.IsRunning && runner.IsServer ? NetworkWorld.For(runner) : null;
        if (world == null || world.Object == null || !world.Object.IsValid) return;
        var round = LobbySessionState.For(runner);
        bool running = round.Phase == LobbySessionState.SessionPhase.Running;
        int remainingSeconds = round.RemainingSeconds;
        string winner = round.Winner == LobbySessionState.RoundWinner.Hunters ? "hunters"
            : round.Winner == LobbySessionState.RoundWinner.VRPlayers ? "vr" : "";
        if (session.missionCollected == world.CollectedFruitCount && session.missionRequired == world.RequiredFruitCount
            && session.missionAlivePlayers == world.AliveVRPlayerCount
            && session.missionRunning == running && session.missionRemainingSeconds == remainingSeconds
            && session.missionWinner == winner) return;
        session.missionCollected = world.CollectedFruitCount;
        session.missionRequired = world.RequiredFruitCount;
        session.missionAlivePlayers = world.AliveVRPlayerCount;
        session.missionRunning = running;
        session.missionRemainingSeconds = remainingSeconds;
        session.missionWinner = winner;
        session.channel.Send(JsonUtility.ToJson(new MissionStatusMessage {
            collected = world.CollectedFruitCount, required = world.RequiredFruitCount,
            alivePlayers = world.AliveVRPlayerCount, completed = world.MissionComplete, running = running,
            remainingSeconds = remainingSeconds, winner = winner
        }));
    }

    private bool RoundRunning()
    {
        var runner = Fusion.NetworkRunner.GetRunnerForGameObject(gameObject);
        if (runner == null) return true; // Preserve standalone CCTV test scenes without a Fusion round.
        if (!runner.IsRunning || !runner.IsServer) return false;
        var round = LobbySessionState.For(runner);
        return round == null || round.Phase == LobbySessionState.SessionPhase.Running;
    }

    public void OnDisconnect(SignalingEventData data) => RemoveSession(data.connectionId);
    public void OnDeletedConnection(SignalingEventData data) => RemoveSession(data.connectionId);

    private void RemoveStatusChannel(string connectionId)
    {
        if (itemUseManager != null) itemUseManager.RemovePlayer(connectionId);
        if (shopManager != null) shopManager.RemovePlayer(connectionId);
        if (moneyManager != null) moneyManager.RemovePlayer(connectionId);
        if (!sessions.TryGetValue(connectionId, out var entry) || entry.channel == null) return;
        entry.channel.OnMessage -= entry.onMessage;
        entry.channel.OnClose -= entry.onClose;
        entry.channel = null;
        if (entry.room == WebRoom.Spectator) audienceVote?.RemoveSpectator(entry.chatPlayerNumber);
        if (entry.room == WebRoom.Player)
        {
            int slot = Array.IndexOf(hunters, entry);
            hunters[slot] = null;
            hunterRoster[slot] = null;
            entry.input.SetChannel(connectionId, null);
        }
        entry.room = WebRoom.None;
        entry.displayName = null;
        entry.chatPlayerNumber = 0;
        entry.nextChatSendTime = 0;
        entry.spectatedHunterId = 0;
        entry.spectatorFreeIndex = -1;
        entry.warmupEndsAt = 0;
    }

    private void RemoveSession(string connectionId, bool removeSender = true)
    {
        RemoveStatusChannel(connectionId);
        if (!sessions.TryGetValue(connectionId, out var session)) return;
        sessions.Remove(connectionId);
        state.RemoveViewer(connectionId);
        foreach (var view in session.views)
        {
            if (removeSender && view.sender != null && view.sender.Transceivers.ContainsKey(connectionId))
                RemoveSender(connectionId, view.sender);
            if (view.camera != null)
            {
                SetBlackout(view.camera, false);
                cameraOutputs.Remove(view.camera);
            }
        }
        if (session.input != null) session.input.SetChannel(connectionId, null);
        // Restore/discard this private output without touching another viewer's camera.
        if (session.output != null)
        {
            session.output.SetActive(false);
            Destroy(session.output);
        }
        if (session.actions != null) Destroy(session.actions);
    }

    private void OnDestroy()
    {
        if (spotlights != null)
            foreach (var light in spotlights)
                if (light != null) Destroy(light.gameObject);
        if (moneyManager != null) moneyManager.BalanceChanged -= OnMoneyChanged;
        if (itemUseManager != null) itemUseManager.Impact -= OnItemImpact;
        if (itemUseManager != null) itemUseManager.ModeChanged -= OnItemModeChanged;
        foreach (var connectionId in new List<string>(sessions.Keys)) RemoveSession(connectionId, false);
        if (registered && signalingManager != null) signalingManager.RemoveSignalingHandler(this);
        if (registered && sourceBroadcast != null)
        {
            sourceBroadcast.AddComponent(videoSender);
            sourceBroadcast.AddComponent(inputTemplate);
        }
        if (registered && videoSender != null) videoSender.enabled = senderWasEnabled;
        if (registered && inputTemplate != null) inputTemplate.enabled = inputWasEnabled;
        foreach (var camera in cameraOutputs.Keys)
            if (camera != null) SetBlackout(camera, false);
    }
}
