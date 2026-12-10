using Fusion;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using LiveStock.VR;

/// <summary>Routes apple collection and ability requests to State Authority, and presents local VR player feedback.</summary>
[DefaultExecutionOrder(1500)]
[RequireComponent(typeof(ConnectionManager))]
public sealed class PlayerGameplay : MonoBehaviour
{
    [SerializeField, Tooltip("The original Player_UI/state text used for aim, collection and completion feedback.")]
    private TMP_Text stateText;
    [SerializeField, Tooltip("Remaining-apple icons in collection order; each server-confirmed apple hides one icon.")]
    private UnityEngine.UI.Image[] appleIcons;
    [SerializeField, Tooltip("The existing Locomotor's body capsule, not a hand collider.")]
    private CapsuleCollider body;
    [SerializeField, Tooltip("Optional dedicated HUD text for the nearby real-apple count. " +
        "When empty, the count is appended to the state text.")]
    private TMP_Text nearbyAppleText;
    [SerializeField] private WarningEyeController warningPrefab;
    private WarningEyeController cctvWarning;
    private CrazyModeUI crazyModeUi;
    private bool playerUiBound;
    private bool warningFromRig;
    private AppleLoadingAnimation fruitWaitAnimation;
    private ConnectionManager owner;
    private DesktopTestPlayer desktop;
    private string feedback;
    private float feedbackUntil;
    private int hoverFrame = -1;
    private FruitPickup hovered;
    private int previousCount = -1;
    private int previousRequired = -1;
    private NetworkWorld previousWorld;
    private bool eliminated;
    private Canvas vrGameplayCanvas;
    private bool roundResultHidden;
    [Header("Apple Ability HUD")]
    [SerializeField, Tooltip("Sprint and escape sprint icon. Uses the text symbol when unassigned.")]
    private Sprite thunderIcon;
    [SerializeField, Tooltip("Shield icon. Uses the text symbol when unassigned.")]
    private Sprite shieldIcon;
    [SerializeField, Tooltip("Background colour for sprint and escape sprint.")]
    private Color sprintHudColor = new Color(1f, 0.9f, 0.55f);
    [SerializeField, Tooltip("Background colour for the shield icon.")]
    private Color shieldHudColor = new Color(0.65f, 0.9f, 1f);
    [SerializeField, Tooltip("Light outline around the existing black skill artwork; no replacement sprite required.")]
    private Color abilityIconOutlineColor = Color.white;
    [SerializeField, Range(0f, 4f)] private float abilityIconOutlineWidth = 1.5f;
    [SerializeField, Min(16f)] private float abilityIconSize = 64f;
    [SerializeField, Min(0f)] private float abilityIconSpacing = 16f;
    [SerializeField, Min(12f), Tooltip("Diameter of the remaining-charge badge on each icon.")]
    private float chargeBadgeSize = 22f;
    [SerializeField, Tooltip("Badge centre offset from the icon's lower-right corner.")]
    private Vector2 chargeBadgeOffset = Vector2.zero;
    [SerializeField, Min(1f)] private float countdownRingThickness = 5f;
    [SerializeField, Min(1f)] private float buttonHintSize = 24f;
    [SerializeField] private Vector2 buttonHintOffset = Vector2.zero;
    [SerializeField] private Vector2 abilityHudOffset = new Vector2(8f, 8f);
    [Header("Body-following world-space HUD")]
    [SerializeField, Tooltip("Player body/locomotion root, not the tracked head. Falls back to this client's VR pose root.")]
    private Transform abilityBodyAnchor;
    [SerializeField, Tooltip("HUD position in metres relative to the body root, using its upright yaw. Y is height above the root.")]
    private Vector3 abilityHudBodyOffset = new Vector3(-0.45f, 1.4f, 1.5f);
    [SerializeField, Tooltip("Extra HUD rotation relative to the body's upright yaw.")]
    private Vector3 abilityHudBodyRotation;
    [SerializeField, Min(0.1f), Tooltip("Distance for the separate shield edge glow; this does not position the skill icons.")]
    private float abilityHudViewingDistance = 1.5f;
    [SerializeField, Min(0.01f)] private float abilityHudScale = 0.1f;
    [SerializeField, Range(0f, 1f)] private float lockedAbilityOpacity = 0.35f;
    [SerializeField, Range(0f, 1f)] private float readyAbilityOpacity = 1f;
    [SerializeField, Min(0f)] private float abilityFadeDuration = 0.2f;
    [SerializeField, Min(0f)] private float unlockMessageDuration = 3f;
    [SerializeField, Min(0f)] private float shieldBrokenMessageDuration = 2f;
    [SerializeField, Range(0f, 1f)] private float invincibilityGlowIntensity = 0.2f;
    [SerializeField, Min(0f)] private float glowFadeInDuration = 0.1f;
    [SerializeField, Min(0f)] private float glowFadeOutDuration = 0.3f;
    [SerializeField] private AudioClip shieldBreakSound;
    [SerializeField] private AudioClip sprintSound;
    [SerializeField] private AudioClip abilityUnlockSound;
    [SerializeField, Range(0f, 1f)] private float shieldBreakSoundVolume = 0.8f;
    [SerializeField, Range(0f, 1f)] private float hapticAmplitude = 0.5f;
    [SerializeField, Min(0f)] private float hapticDuration = 0.2f;
    private Canvas abilityCanvas;
    private RectTransform abilityHud;
    private readonly Image[] abilityBackgrounds = new Image[3];
    private readonly TMP_Text[] abilityCounts = new TMP_Text[2];
    private readonly RectTransform[] abilityBadges = new RectTransform[2];
    private Canvas abilityWorldCanvas;
    private readonly Image[] abilityIcons = new Image[3];
    private readonly Outline[] abilityIconOutlines = new Outline[3];
    private readonly Image[] abilityRings = new Image[3];
    private readonly Image[] abilityRingCenters = new Image[3];
    private readonly TMP_Text[] abilityLabels = new TMP_Text[3];
    private Image sprintHintBackground;
    private TMP_Text sprintHint;
    private TMP_Text abilityMessage;
    private RectTransform shieldGlowFrame;
    private CanvasGroup shieldGlowGroup;
    private float shieldGlowAlpha;
    private int shieldCharges;
    private int sprintCharges;
    private float sprintEndsAt;
    private float invincibilityEndsAt;
    private float escapeSprintEndsAt;
    private float sprintMultiplier = 1f;
    private float escapeSprintMultiplier = 1f;
    private float abilityMessageEndsAt;
    private string abilityMessageText;
    private float sprintDurationForHud;
    private float invincibilityDurationForHud;
    private float escapeDurationForHud;
    private SheepArmSwingLocomotion localLocomotion;
    private Transform localHeadAnchor;
    public bool IsEliminated => eliminated;
    public string Feedback => stateText != null ? stateText.text : feedback;
    public bool CanInteract => owner != null && owner.IsConnected && !owner.IsBusy
        && !owner.Runner.IsSceneManagerBusy && owner.State != null
        && owner.State.Phase == LobbySessionState.SessionPhase.Running && !eliminated;

    void Awake()
    {
        owner = GetComponent<ConnectionManager>();
        // VR rigs carry WarningUI / CrazyModeCanvas inside Player_UI (bound lazily in BindPlayerUi);
        // the prefab is only a fallback for the camera-based VR preview.
        if (warningPrefab != null && !owner.IsDesktop && owner.IsVRPreview)
        {
            var eye = owner.IsVRPreview ? owner.PreviewCamera.transform : GetComponent<VRClientPoseSource>().HeadAnchor;
            cctvWarning = Instantiate(warningPrefab, eye, false);
        }
        if (owner.IsDesktop || stateText == null) return;
        vrGameplayCanvas = stateText.GetComponentInParent<Canvas>();
        if (VRGameplayFont.Asset != null) stateText.font = VRGameplayFont.Asset;
        if (owner.LocalVRRig != null)
            localLocomotion = owner.LocalVRRig.GetComponent<SheepArmSwingLocomotion>();
        localHeadAnchor = GetComponent<VRClientPoseSource>()?.HeadAnchor;
    }

    /// <summary>Samples only this client's body; desktop uses the original test-player capsule dimensions.</summary>
    public PlayerBodyPose ReadBody()
    {
        if (owner == null) return default;
        if (!owner.IsDesktop)
            return body != null && (owner.IsVRPreview || body.gameObject.activeInHierarchy)
                ? PlayerBodyPose.From(body) : default;
        if (desktop == null) desktop = GetComponentInChildren<DesktopTestPlayer>(true);
        return desktop == null ? default : new PlayerBodyPose { Center = desktop.transform.position + Vector3.up,
            Axis = Vector3.up, Height = 2f, Radius = .5f };
    }

    /// <summary>Updates local aim feedback without mutating shared collection state.</summary>
    public void OfferTarget(FruitPickup fruit)
    {
        if (fruit == null || fruit.Object == null || !fruit.Object.IsValid || fruit.Runner != owner.Runner) return;
        hovered = fruit;
        hoverFrame = Time.frameCount;
    }

    /// <summary>Shows a short-lived action result in the user's Player_UI/state field.</summary>
    public void ShowFeedback(string message)
    {
        feedback = message;
        feedbackUntil = Time.unscaledTime + 2f;
        owner.SetGameplayFeedback(message);
    }

    /// <summary>Server admin rescue: moves this client's own rig (or desktop player) to the given feet pose.</summary>
    public void ApplyServerTeleport(Vector3 position, Quaternion rotation)
    {
        if (owner == null) return;
        if (owner.IsDesktop)
        {
            if (desktop == null) desktop = GetComponentInChildren<DesktopTestPlayer>(true);
            if (desktop != null) desktop.transform.SetPositionAndRotation(position, rotation);
            return;
        }
        if (owner.LocalVRRig == null) return;
        if (localLocomotion == null) localLocomotion = owner.LocalVRRig.GetComponent<SheepArmSwingLocomotion>();
        if (localLocomotion != null) localLocomotion.TeleportTo(position, rotation);
        else owner.LocalVRRig.transform.SetPositionAndRotation(position, rotation);
    }

    public void MarkEliminated()
    {
        ResetLocalAbilities();
        eliminated = true;
        feedbackUntil = 0;
        hovered = null;
        hoverFrame = -1;
        ApplyGameplayCanvasVisibility();
    }

    public void ResetEliminated()
    {
        eliminated = false;
        feedbackUntil = 0;
        ApplyGameplayCanvasVisibility();
    }

    public void HideForRoundResult()
    {
        roundResultHidden = true;
        ApplyGameplayCanvasVisibility();
    }

    public void RestoreRoundResult()
    {
        roundResultHidden = false;
        ApplyGameplayCanvasVisibility();
    }

    /// <summary>
    /// Player_UI is hidden while eliminated or showing the round result, and visible otherwise.
    /// Derived from both flags (instead of each caller saving/restoring the previous enabled state)
    /// so a new round restores the UI regardless of the order the reset calls arrive in.
    /// </summary>
    void ApplyGameplayCanvasVisibility()
    {
        if (vrGameplayCanvas == null) return;
        bool visible = !eliminated && !roundResultHidden;
        if (vrGameplayCanvas.enabled != visible) vrGameplayCanvas.enabled = visible;
    }

    void Update()
    {
        if (owner != null && !owner.IsDesktop && !owner.IsVRPreview && owner.ViewSelected && CanInteract
            && OVRInput.GetDown(OVRInput.Button.One, OVRInput.Controller.LTouch))
            NetworkWorld.For(owner.Runner)?.RequestActiveSprint();

        if (!owner.IsDesktop || !owner.ViewSelected || !CanInteract) return;
        if (desktop == null) desktop = GetComponentInChildren<DesktopTestPlayer>(true);
        if (desktop == null || desktop.ViewCamera == null) return;
        var ray = desktop.ViewCamera.ViewportPointToRay(new Vector3(.5f, .5f));
        if (!owner.Runner.GetPhysicsScene().Raycast(ray.origin, ray.direction, out var hit, 5f, ~0, QueryTriggerInteraction.Ignore)) return;
        var fruit = hit.collider.GetComponentInParent<FruitPickup>();
        if (fruit != null) OfferTarget(fruit);
    }

    /// <summary>Updates the original icons and status text from this room's replicated apple progress.</summary>
    void LateUpdate()
    {
        var world = owner.IsConnected ? NetworkWorld.For(owner.Runner) : null;
        var marker = owner.IsConnected ? FlowSceneMarker.For(owner.Runner) : null;
        var round = owner.State;
        bool inBuffGame = !owner.IsDesktop && marker != null && marker.Stage == 2
            && round != null && round.Phase == LobbySessionState.SessionPhase.Running;
        UpdateMainGameUi(inBuffGame, world, round);
        UpdateFruitWaitAnimation(round == null || round.Phase != LobbySessionState.SessionPhase.Running);
        if (inBuffGame)
        {
            EnsureAbilityHud();
            if (abilityHud != null) abilityHud.gameObject.SetActive(owner.ViewSelected && !eliminated && !roundResultHidden);
        }
        else
        {
            ResetLocalAbilities();
            if (abilityHud != null) abilityHud.gameObject.SetActive(false);
        }
        if (abilityWorldCanvas != null)
            abilityWorldCanvas.enabled = inBuffGame && owner.ViewSelected && !eliminated && !roundResultHidden;
        UpdateAbilityHud();
        if (world != previousWorld)
        {
            previousWorld = world;
            previousCount = -1;
            previousRequired = -1;
            feedbackUntil = 0;
            hovered = null;
            hoverFrame = -1;
        }
        int required = world != null ? world.RequiredFruitCount : DefaultAppleIconCount;
        int count = world != null ? world.CollectedFruitCount : 0;
        UpdateAppleIcons(required, count);
        // Every client responds to replicated progress, including collection by another player.
        if (world != null && previousRequired > 0 && required > previousRequired)
            ShowFeedback($"觀眾追加一顆蘋果！　{count}/{required}");
        else if (world != null && previousCount >= 0 && count > previousCount)
            ShowFeedback(world.MissionComplete ? "蘋果已收集完成！" : $"已收集蘋果 {count}/{required}");
        previousCount = count;
        previousRequired = required;
        string message = eliminated
            ? $"你已遭淘汰　·　存活 { (world != null ? world.AliveVRPlayerCount : 0) } 人\n揮動雙臂自由移動　·　搖桿左右轉向　·　左手 X／右手 A 傳送到其他玩家"
            : world != null && world.MissionComplete ? $"蘋果已收集完成！　{count}/{required}"
            : Time.unscaledTime < feedbackUntil ? feedback
            : !CanInteract ? "等待遊戲開始"
            : hoverFrame >= Time.frameCount - 1 && hovered != null && !hovered.IsCollected
                ? hovered.IsNearby(ReadBody())
                    ? $"{(owner.IsDesktop ? "按住 F" : "低頭")}吃蘋果（{hovered.EatSeconds:0} 秒）　{count}/{required}"
                    : $"請靠近蘋果　{count}/{required}"
                : $"尋找蘋果　{count}/{required}";
        bool running = !eliminated && world != null && owner.State != null
            && owner.State.Phase == LobbySessionState.SessionPhase.Running;
        // During crazy mode the CrazyModeCanvas countdown shows the round clock, so it is not repeated here.
        bool crazyClockShown = crazyModeUi != null && crazyModeUi.IsCountdownVisible;
        string info = "";
        if (running && !owner.IsDesktop)
            info = crazyClockShown ? $"存活 {world.AliveVRPlayerCount} 人"
                : $"存活 {world.AliveVRPlayerCount} 人　·　剩餘 {owner.State.ClockText}";
        string nearby = running
            ? $"附近 {world.NearbyAppleRadius:0.#}m 內真蘋果：{world.NearbyRealAppleCountFor(owner.Runner.LocalPlayer)} 顆" : "";
        if (nearby.Length > 0) info = info.Length > 0 ? info + "\n" + nearby : nearby;
        string full = info.Length > 0 ? message + "\n" + info : message;
        if (nearbyAppleText != null)
        {
            // Separate lines: status above, round info / nearby apples below, apple icons at the bottom.
            nearbyAppleText.text = info;
            if (stateText != null) stateText.text = message;
        }
        else if (stateText != null) stateText.text = full;
        owner.SetGameplayFeedback(full);
    }

    const int DefaultAppleIconCount = 3;
    [Header("Apple Counter HUD")]
    [SerializeField, Min(1f), Tooltip("Apple icon size in FruitCounter units.")]
    private float appleIconSize = 90f;
    [SerializeField, Min(0f), Tooltip("Gap between apple icons in FruitCounter units.")]
    private float appleIconGap = 12f;
    [SerializeField, Min(100f), Tooltip("Maximum row width for the apple icons; icons shrink to fit when the goal is large.")]
    private float appleRowMaxWidth = 600f;
    private int laidOutAppleIcons = -1;

    /// <summary>
    /// Shows one icon per remaining apple. The prefab has three icons; extra ones are cloned so a round
    /// configured with more apples (or an audience bonus apple) shows the real goal.
    /// </summary>
    void UpdateAppleIcons(int required, int collected)
    {
        if (appleIcons == null || appleIcons.Length == 0 || appleIcons[0] == null) return;
        bool waiting = fruitWaitAnimation != null && fruitWaitAnimation.enabled;
        int wanted = waiting ? DefaultAppleIconCount : Mathf.Max(required, DefaultAppleIconCount);
        if (appleIcons.Length < wanted)
        {
            var template = appleIcons[appleIcons.Length - 1];
            var list = new System.Collections.Generic.List<Image>(appleIcons);
            while (list.Count < wanted)
            {
                var clone = Instantiate(template, template.transform.parent, false);
                clone.name = "Apple" + (list.Count + 1);
                clone.color = Color.white;
                list.Add(clone);
            }
            appleIcons = list.ToArray();
        }
        int shown = waiting ? Mathf.Min(DefaultAppleIconCount, appleIcons.Length) : Mathf.Max(0, required - collected);
        int slots = waiting ? DefaultAppleIconCount : Mathf.Max(1, required);
        if (slots != laidOutAppleIcons) LayoutAppleIcons(slots);
        for (int i = 0; i < appleIcons.Length; i++)
            if (appleIcons[i] != null && appleIcons[i].gameObject.activeSelf != (i < shown))
                appleIcons[i].gameObject.SetActive(i < shown);
    }

    /// <summary>Right-aligned row anchored to FruitCounter's bottom-right; Apple1 is the right-most icon.</summary>
    void LayoutAppleIcons(int slots)
    {
        laidOutAppleIcons = slots;
        float step = Mathf.Min(appleIconSize + appleIconGap, appleRowMaxWidth / Mathf.Max(1, slots));
        float size = Mathf.Min(appleIconSize, step * appleIconSize / (appleIconSize + appleIconGap));
        for (int i = 0; i < appleIcons.Length; i++)
        {
            if (appleIcons[i] == null) continue;
            var rect = appleIcons[i].rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(1f, 0f);
            rect.pivot = new Vector2(1f, 0f);
            rect.sizeDelta = Vector2.one * size;
            rect.anchoredPosition = new Vector2(-i * step, 0f);
        }
    }

    void BindPlayerUi()
    {
        if (playerUiBound || owner.IsDesktop || owner.LocalVRRig == null) return;
        playerUiBound = true;
        var eye = owner.LocalVRRig.GetComponentInChildren<WarningEyeController>(true);
        if (eye != null) { cctvWarning = eye; warningFromRig = true; }
        crazyModeUi = owner.LocalVRRig.GetComponentInChildren<CrazyModeUI>(true);
        // Build the hidden crazy-mode texts now: the CJK font atlas is dynamic, and generating its glyphs the
        // first time the warning panel appears caused a visible hitch on the headset when crazy mode began.
        if (crazyModeUi != null)
            foreach (var text in crazyModeUi.GetComponentsInChildren<TMP_Text>(true))
                text.ForceMeshUpdate(ignoreActiveState: true, forceTextReparsing: true);

        // The scene's old stateText / appleIcons references were lost when Player_UI moved into the sheep
        // prefab, so bind FruitCounter's "state" text and Apple1-3 icons from the rig when unassigned.
        var counter = owner.LocalVRRig.GetComponentInChildren<AppleLoadingAnimation>(true);
        if (counter != null)
        {
            fruitWaitAnimation = counter;
            if (stateText == null)
            {
                foreach (var text in counter.GetComponentsInChildren<TMP_Text>(true))
                    if (text.gameObject.name == "state") { stateText = text; break; }
                if (stateText != null)
                {
                    vrGameplayCanvas = stateText.GetComponentInParent<Canvas>();
                    if (VRGameplayFont.Asset != null) stateText.font = VRGameplayFont.Asset;
                    ApplyGameplayCanvasVisibility();
                }
            }
            if (nearbyAppleText == null)
            {
                foreach (var text in counter.GetComponentsInChildren<TMP_Text>(true))
                    if (text.gameObject.name == "info") { nearbyAppleText = text; break; }
                if (nearbyAppleText != null && VRGameplayFont.Asset != null) nearbyAppleText.font = VRGameplayFont.Asset;
            }
            if (appleIcons == null || appleIcons.Length == 0 || appleIcons[0] == null)
            {
                var icons = new System.Collections.Generic.List<Image>();
                for (int i = 1; i <= 3; i++)
                {
                    var child = counter.transform.Find("Apple" + i);
                    var img = child != null ? child.GetComponent<Image>() : null;
                    if (img != null) icons.Add(img);
                }
                if (icons.Count > 0) appleIcons = icons.ToArray();
            }
        }
        if (localLocomotion == null) localLocomotion = owner.LocalVRRig.GetComponent<SheepArmSwingLocomotion>();
        if (localHeadAnchor == null) localHeadAnchor = GetComponent<VRClientPoseSource>()?.HeadAnchor;
    }

    /// <summary>The apple "loading" pulse is only for the waiting state; in-game the icons show collection progress.</summary>
    void UpdateFruitWaitAnimation(bool waiting)
    {
        if (fruitWaitAnimation == null || fruitWaitAnimation.enabled == waiting) return;
        fruitWaitAnimation.enabled = waiting;
        if (!waiting && appleIcons != null)
            foreach (var icon in appleIcons) if (icon != null) icon.color = Color.white;
    }

    /// <summary>WarningUI and CrazyModeCanvas stay hidden outside MainGame; the crazy canvas appears with crazy mode.</summary>
    void UpdateMainGameUi(bool inMainGame, NetworkWorld world, LobbySessionState round)
    {
        BindPlayerUi();
        if (cctvWarning != null)
        {
            var warningRoot = cctvWarning.gameObject;
            // The rig's own WarningUI follows MainGame; the VR-preview fallback stays always active.
            if (warningFromRig && warningRoot.activeSelf != inMainGame) warningRoot.SetActive(inMainGame);
            if (warningRoot.activeInHierarchy)
            {
                var avatar = CanInteract ? VRNetworkAvatar.LocalFor(owner.Runner) : null;
                cctvWarning.SetDetected(avatar != null && avatar.IsSpottedByCCTV);
            }
        }
        if (crazyModeUi != null)
        {
            var crazyRoot = crazyModeUi.gameObject;
            bool crazy = inMainGame && world != null && world.GatesOpening;
            if (crazy)
            {
                if (!crazyRoot.activeSelf) crazyRoot.SetActive(true);
                crazyModeUi.ShowCrazyMode(round);
            }
            else if (crazyRoot.activeSelf)
            {
                crazyModeUi.ResetUI();
                crazyRoot.SetActive(false);
            }
        }
    }

    /// <summary>Applies the owner-only ability snapshot sent after server-confirmed changes.</summary>
    public void ApplyAbilityState(int personalAppleCount, int remainingShieldCharges, int remainingSprintCharges,
        float sprintRemaining, float invincibilityRemaining, float escapeSprintRemaining,
        float activeSprintMultiplier, float autoSprintMultiplier, bool shieldBroken)
    {
        // Ignore late messages after a local teardown or round result.
        if (owner == null || !owner.IsConnected || eliminated || owner.State == null
            || owner.State.Phase != LobbySessionState.SessionPhase.Running) return;
        bool gained = remainingShieldCharges > shieldCharges || remainingSprintCharges > sprintCharges;
        bool sprintStarted = sprintRemaining > 0f && sprintEndsAt <= Time.unscaledTime;
        shieldCharges = Mathf.Max(0, remainingShieldCharges);
        sprintCharges = Mathf.Max(0, remainingSprintCharges);
        sprintMultiplier = Mathf.Max(1f, activeSprintMultiplier);
        escapeSprintMultiplier = Mathf.Max(1f, autoSprintMultiplier);
        sprintDurationForHud = Mathf.Max(sprintDurationForHud, sprintRemaining);
        invincibilityDurationForHud = Mathf.Max(invincibilityDurationForHud, invincibilityRemaining);
        escapeDurationForHud = Mathf.Max(escapeDurationForHud, escapeSprintRemaining);
        sprintEndsAt = Time.unscaledTime + Mathf.Max(0f, sprintRemaining);
        invincibilityEndsAt = Time.unscaledTime + Mathf.Max(0f, invincibilityRemaining);
        escapeSprintEndsAt = Time.unscaledTime + Mathf.Max(0f, escapeSprintRemaining);
        if (shieldBroken)
        {
            abilityMessageText = "SHIELD BROKEN!\nSPRINT BOOST ACTIVE!";
            abilityMessageEndsAt = Time.unscaledTime + shieldBrokenMessageDuration;
            PlayShieldBreakFeedback();
        }
        else if (gained)
        {
            abilityMessageText = "ABILITY +1";
            abilityMessageEndsAt = Time.unscaledTime + unlockMessageDuration;
            PlayLocalSound(abilityUnlockSound, 0.8f);
        }
        if (sprintStarted) PlayLocalSound(sprintSound, 0.6f);
    }

    void EnsureAbilityHud()
    {
        if (abilityHud != null)
        {
            abilityHud.gameObject.SetActive(true);
            return;
        }
        if (abilityBodyAnchor == null)
        {
            abilityBodyAnchor = GetComponent<VRClientPoseSource>()?.RigRoot;
            if (abilityBodyAnchor == null && owner.LocalVRRig != null)
                abilityBodyAnchor = owner.LocalVRRig.transform;
        }
        if (abilityBodyAnchor == null) return;
        // Keep the HUD under an active owner root, independent of both the tracked head and preview's inactive rig.
        var canvasRoot = new GameObject("AbilityWorldCanvas", typeof(RectTransform), typeof(Canvas));
        canvasRoot.layer = 5;
        canvasRoot.transform.SetParent(transform, false);
        abilityWorldCanvas = canvasRoot.GetComponent<Canvas>();
        abilityWorldCanvas.renderMode = RenderMode.WorldSpace;
        abilityWorldCanvas.sortingOrder = 10;
        var canvasRect = (RectTransform)canvasRoot.transform;
        canvasRect.sizeDelta = new Vector2(abilityIconSize * 3f + abilityIconSpacing * 2f, abilityIconSize);
        canvasRect.pivot = Vector2.zero;
        // Match the previous Player_UI canvas scale, preserving the existing HUD size multiplier.
        canvasRect.localScale = Vector3.one * 0.03f;
        if (!owner.IsVRPreview && owner.LocalVRRig != null)
        {
            foreach (var candidate in owner.LocalVRRig.GetComponentsInChildren<Canvas>(true))
                if (candidate.gameObject.name == "Player_UI") { abilityCanvas = candidate; break; }
        }
        // The edge glow remains on Player_UI in VR; it is separate from the body-following icons.
        if (abilityCanvas == null) abilityCanvas = abilityWorldCanvas;
        EnsureShieldGlow();
        var root = new GameObject("AbilityHUD", typeof(RectTransform), typeof(CanvasGroup));
        abilityHud = root.GetComponent<RectTransform>();
        abilityHud.SetParent(abilityWorldCanvas.transform, false);
        root.layer = abilityCanvas.gameObject.layer;
        abilityHud.anchorMin = abilityHud.anchorMax = Vector2.zero;
        abilityHud.pivot = Vector2.zero;
        abilityHud.anchoredPosition = abilityHudOffset;
        abilityHud.localScale = Vector3.one * abilityHudScale;
        abilityHud.sizeDelta = new Vector2(abilityIconSize * 3f + abilityIconSpacing * 2f, abilityIconSize);
        abilityHud.localRotation = Quaternion.identity;
        for (int i = 0; i < 3; i++)
        {
            var slot = new GameObject($"AbilitySlot{i + 1}", typeof(RectTransform), typeof(CanvasGroup));
            var slotRect = slot.GetComponent<RectTransform>();
            slotRect.SetParent(abilityHud, false);
            slot.layer = abilityCanvas.gameObject.layer;
            slotRect.anchorMin = slotRect.anchorMax = Vector2.zero;
            slotRect.pivot = Vector2.zero;
            slotRect.anchoredPosition = new Vector2(i * (abilityIconSize + abilityIconSpacing), 0f);
            slotRect.sizeDelta = Vector2.one * abilityIconSize;
            abilityBackgrounds[i] = CreateAbilityImage(slotRect, "Background", Vector2.zero, Vector2.one, Vector2.zero);
            var ring = CreateAbilityImage(slotRect, "Countdown", Vector2.zero, Vector2.one, Vector2.one);
            ring.type = Image.Type.Filled;
            ring.fillMethod = Image.FillMethod.Radial360;
            ring.fillOrigin = (int)Image.Origin360.Top;
            ring.fillClockwise = false;
            ring.fillAmount = 0f;
            abilityRings[i] = ring;
            var ringCenter = CreateAbilityImage(slotRect, "CountdownCenter", Vector2.zero, Vector2.one, Vector2.one * countdownRingThickness);
            abilityRingCenters[i] = ringCenter;
            abilityIcons[i] = CreateAbilityImage(slotRect, "Icon", Vector2.zero, Vector2.one, Vector2.one * abilityIconSize * 0.18f);
            abilityIconOutlines[i] = abilityIcons[i].gameObject.AddComponent<Outline>();
            abilityIconOutlines[i].useGraphicAlpha = true;
            var label = CreateAbilityText(slotRect, "Status", new Vector2(0f, -24f),
                new Vector2(abilityIconSize, 22f), 16f);
            label.alignment = TextAlignmentOptions.Center;
            abilityLabels[i] = label;
            if (i < 2)
            {
                var badge = CreateAbilityImage(slotRect, "ChargeBadge", Vector2.zero, Vector2.zero, Vector2.zero);
                badge.color = new Color(0.08f, 0.09f, 0.10f, 1f);
                var rect = badge.rectTransform;
                rect.anchorMin = rect.anchorMax = new Vector2(1f, 0f);
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = chargeBadgeOffset;
                rect.sizeDelta = Vector2.one * chargeBadgeSize;
                abilityBadges[i] = rect;
                var count = CreateAbilityText(rect, "Count", Vector2.zero, Vector2.one * chargeBadgeSize, 16f);
                count.rectTransform.anchorMin = Vector2.zero;
                count.rectTransform.anchorMax = Vector2.one;
                count.rectTransform.offsetMin = count.rectTransform.offsetMax = Vector2.zero;
                count.alignment = TextAlignmentOptions.Center;
                count.enableAutoSizing = true;
                count.fontSizeMin = 8f;
                count.fontSizeMax = 16f;
                count.text = "0";
                abilityCounts[i] = count;
            }
            if (i == 0)
            {
                sprintHintBackground = CreateAbilityImage(slotRect, "XButton", Vector2.zero, Vector2.zero, Vector2.zero);
                sprintHintBackground.rectTransform.anchorMin = sprintHintBackground.rectTransform.anchorMax = Vector2.zero;
                sprintHintBackground.rectTransform.pivot = Vector2.zero;
                sprintHintBackground.rectTransform.anchoredPosition = buttonHintOffset;
                sprintHintBackground.rectTransform.sizeDelta = Vector2.one * buttonHintSize;
                sprintHintBackground.color = new Color(0.08f, 0.09f, 0.10f);
                sprintHint = CreateAbilityText(slotRect, "XLabel", buttonHintOffset, Vector2.one * buttonHintSize, 14f);
                sprintHint.alignment = TextAlignmentOptions.Center;
                sprintHint.text = "X";
            }
        }
        abilityMessage = CreateAbilityText(abilityHud, "AbilityMessage",
            new Vector2(0f, abilityIconSize + 4f), new Vector2(abilityHud.sizeDelta.x, 48f), 20f);
        abilityMessage.alignment = TextAlignmentOptions.BottomLeft;
        abilityHud.gameObject.layer = abilityCanvas.gameObject.layer;
    }

    void EnsureShieldGlow()
    {
        if (shieldGlowFrame != null) return;
        var root = new GameObject("ShieldInvincibilityEdgeGlow", typeof(RectTransform), typeof(CanvasGroup));
        shieldGlowFrame = root.GetComponent<RectTransform>();
        shieldGlowFrame.SetParent(abilityCanvas.transform, false);
        root.layer = abilityCanvas.gameObject.layer;
        shieldGlowFrame.SetAsFirstSibling();
        shieldGlowFrame.anchorMin = Vector2.zero;
        shieldGlowFrame.anchorMax = Vector2.one;
        shieldGlowFrame.offsetMin = Vector2.zero;
        shieldGlowFrame.offsetMax = Vector2.zero;
        shieldGlowGroup = root.GetComponent<CanvasGroup>();
        Color glow = new Color(0.40f, 0.74f, 0.91f, 1f);
        CreateGlowBar("Top", new Vector2(0f, 1f), Vector2.one, new Vector2(0.5f, 1f),
            Vector2.zero, new Vector2(0f, -6f), glow);
        CreateGlowBar("Bottom", Vector2.zero, Vector2.right, new Vector2(0.5f, 0f),
            new Vector2(0f, 6f), Vector2.zero, glow);
        CreateGlowBar("Left", Vector2.zero, Vector2.up, new Vector2(0f, 0.5f),
            Vector2.zero, new Vector2(6f, 0f), glow);
        CreateGlowBar("Right", Vector2.one, Vector2.one, new Vector2(1f, 0.5f),
            new Vector2(-6f, 0f), Vector2.zero, glow);
        shieldGlowGroup.alpha = 0f;
        root.SetActive(false);
    }

    void CreateGlowBar(string name, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot,
        Vector2 offsetMin, Vector2 offsetMax, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        var rect = go.GetComponent<RectTransform>();
        rect.SetParent(shieldGlowFrame, false);
        go.layer = shieldGlowFrame.gameObject.layer;
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.pivot = pivot;
        rect.offsetMin = offsetMin;
        rect.offsetMax = offsetMax;
        var image = go.GetComponent<Image>();
        image.sprite = SquareSprite;
        image.color = color;
        image.raycastTarget = false;
    }

    // Unity 6.3 no longer ships UI/Skin/Knob.psd / UISprite.psd as builtin resources, so build them once.
    static Sprite circleSprite, squareSprite;
    static Sprite CircleSprite => circleSprite != null ? circleSprite : circleSprite = BuildSprite(64, true);
    static Sprite SquareSprite => squareSprite != null ? squareSprite : squareSprite = BuildSprite(4, false);

    static Sprite BuildSprite(int size, bool circle)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var pixels = new Color32[size * size];
        float r = size * 0.5f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float a = 1f;
                if (circle)
                {
                    float d = Mathf.Sqrt((x + 0.5f - r) * (x + 0.5f - r) + (y + 0.5f - r) * (y + 0.5f - r));
                    a = Mathf.Clamp01(r - d);
                }
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
    }

    Image CreateAbilityImage(RectTransform parent, string name, Vector2 min, Vector2 max, Vector2 inset)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        var rect = go.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        go.layer = parent.gameObject.layer;
        rect.anchorMin = min;
        rect.anchorMax = max;
        rect.offsetMin = inset;
        rect.offsetMax = -inset;
        var image = go.GetComponent<Image>();
        image.sprite = CircleSprite;
        image.raycastTarget = false;
        return image;
    }

    TMP_Text CreateAbilityText(RectTransform parent, string name, Vector2 position, Vector2 size, float fontSize)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
        var rect = go.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        go.layer = parent.gameObject.layer;
        rect.anchorMin = rect.anchorMax = Vector2.zero;
        rect.pivot = Vector2.zero;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        var text = go.GetComponent<TextMeshProUGUI>();
        text.font = VRGameplayFont.Asset;
        text.fontSize = fontSize;
        text.color = Color.white;
        text.raycastTarget = false;
        return text;
    }

    /// <summary>Copies the Server's replicated player tuning (server_config.yml) onto the local VR locomotion.</summary>
    void ApplyServerPlayerTuning()
    {
        if (localLocomotion == null || owner == null || !owner.IsConnected) return;
        var state = owner.State;
        if (state == null || state.Object == null || !state.Object.IsValid) return;
        localLocomotion.SetServerTuning(state.PlayerMaxSpeed, state.PlayerAcceleration,
            state.PlayerDeceleration, state.PlayerTurnSpeed);
    }

    void UpdateAbilityHud()
    {
        if (localLocomotion == null && owner != null && owner.LocalVRRig != null)
            localLocomotion = owner.LocalVRRig.GetComponent<SheepArmSwingLocomotion>();
        ApplyServerPlayerTuning();
        float now = Time.unscaledTime;
        bool activeSprint = now < sprintEndsAt;
        bool activeEscape = now < escapeSprintEndsAt;
        if (localLocomotion != null)
        {
            var world = owner != null && owner.IsConnected ? NetworkWorld.For(owner.Runner) : null;
            float audienceSlow = world != null ? world.PlayerSpeedMultiplier : 1f;
            localLocomotion.SetTemporarySpeedMultiplier(Mathf.Max(activeSprint ? sprintMultiplier : 1f,
                activeEscape ? escapeSprintMultiplier : 1f) * audienceSlow);
        }
        UpdateShieldGlow(now);
        if (abilityHud == null || !abilityHud.gameObject.activeSelf) return;
        abilityHud.anchoredPosition = abilityHudOffset;
        abilityHud.localScale = Vector3.one * abilityHudScale;
        if (abilityWorldCanvas != null && abilityBodyAnchor != null)
        {
            // Follow locomotion/body translation and yaw. Looking up/down or sideways cannot move these icons.
            Quaternion bodyYaw = Quaternion.Euler(0f, abilityBodyAnchor.eulerAngles.y, 0f);
            abilityWorldCanvas.transform.SetPositionAndRotation(
                abilityBodyAnchor.position + bodyYaw * abilityHudBodyOffset,
                bodyYaw * Quaternion.Euler(abilityHudBodyRotation));
        }
        abilityHud.sizeDelta = new Vector2(abilityIconSize * 3f + abilityIconSpacing * 2f, abilityIconSize);
        for (int i = 0; i < 3; i++)
        {
            var slot = abilityHud.GetChild(i) as RectTransform;
            slot.anchoredPosition = new Vector2(i * (abilityIconSize + abilityIconSpacing), 0f);
            slot.sizeDelta = Vector2.one * abilityIconSize;
            var iconRect = abilityIcons[i].rectTransform;
            iconRect.offsetMin = Vector2.one * abilityIconSize * 0.18f;
            iconRect.offsetMax = -Vector2.one * abilityIconSize * 0.18f;
            var centerRect = abilityRingCenters[i].rectTransform;
            centerRect.offsetMin = Vector2.one * countdownRingThickness;
            centerRect.offsetMax = -Vector2.one * countdownRingThickness;
        }
        SetAbilitySlot(0, "⚡", sprintCharges, activeSprint,
            activeSprint ? Mathf.Clamp01((sprintEndsAt - now) / Mathf.Max(0.01f, sprintDurationForHud)) : 0f,
            Mathf.Max(0f, sprintEndsAt - now));
        bool shieldActive = now < invincibilityEndsAt;
        SetAbilitySlot(1, "⬡", shieldCharges, shieldActive,
            shieldActive ? Mathf.Clamp01((invincibilityEndsAt - now) / Mathf.Max(0.01f, invincibilityDurationForHud)) : 0f,
            Mathf.Max(0f, invincibilityEndsAt - now));
        SetAbilitySlot(2, "⚡", 0, activeEscape,
            activeEscape ? Mathf.Clamp01((escapeSprintEndsAt - now) / Mathf.Max(0.01f, escapeDurationForHud)) : 0f,
            Mathf.Max(0f, escapeSprintEndsAt - now));
        if (abilityMessage != null)
        {
            abilityMessage.rectTransform.sizeDelta = new Vector2(abilityHud.sizeDelta.x, 48f);
            abilityMessage.text = now < abilityMessageEndsAt ? abilityMessageText : string.Empty;
            abilityMessage.gameObject.SetActive(now < abilityMessageEndsAt);
        }
    }

    void UpdateShieldGlow(float now)
    {
        if (shieldGlowFrame == null || shieldGlowGroup == null) return;
        bool active = now < invincibilityEndsAt && abilityHud != null && abilityHud.gameObject.activeSelf;
        float target = active ? invincibilityGlowIntensity : 0f;
        float duration = target > shieldGlowAlpha ? glowFadeInDuration : glowFadeOutDuration;
        shieldGlowAlpha = duration <= 0f ? target : Mathf.MoveTowards(shieldGlowAlpha, target,
            Time.unscaledDeltaTime * invincibilityGlowIntensity / duration);
        shieldGlowFrame.gameObject.SetActive(shieldGlowAlpha > 0f);
        shieldGlowGroup.alpha = shieldGlowAlpha;
        if (!owner.IsVRPreview && localHeadAnchor != null)
        {
            shieldGlowFrame.SetPositionAndRotation(
                localHeadAnchor.TransformPoint(new Vector3(0f, 0f, abilityHudViewingDistance)), localHeadAnchor.rotation);
            shieldGlowFrame.localScale = Vector3.one;
        }
    }

    void SetAbilitySlot(int index, string glyph, int charges, bool active, float fill, float remaining)
    {
        var icon = abilityIcons[index];
        if (icon == null) return;
        icon.transform.parent.gameObject.SetActive(index != 2 || active);
        Color tint = index == 1 ? shieldHudColor : sprintHudColor;
        abilityBackgrounds[index].color = tint;
        abilityRingCenters[index].color = tint;
        var ring = abilityRings[index];
        ring.color = Color.white;
        ring.fillAmount = fill;
        ring.enabled = active && fill > 0f;
        var sprite = index == 1 ? shieldIcon : thunderIcon;
        icon.sprite = sprite;
        icon.enabled = sprite != null;
        icon.preserveAspect = true;
        icon.color = Color.white; // Preserve the supplied black artwork against the coloured disc.
        var outline = abilityIconOutlines[index];
        outline.effectColor = abilityIconOutlineColor;
        outline.effectDistance = new Vector2(abilityIconOutlineWidth, -abilityIconOutlineWidth);
        var group = abilityBackgrounds[index].GetComponentInParent<CanvasGroup>();
        float opacity = charges > 0 || active ? readyAbilityOpacity : lockedAbilityOpacity;
        group.alpha = abilityFadeDuration <= 0f ? opacity
            : Mathf.MoveTowards(group.alpha, opacity, Time.unscaledDeltaTime / abilityFadeDuration);
        var label = abilityLabels[index];
        label.text = active ? Mathf.CeilToInt(remaining).ToString() + "s" : charges <= 0 ? "EMPTY" : "";
        if (sprite == null) label.text = glyph + " " + label.text;
        if (index < 2)
        {
            abilityBadges[index].anchoredPosition = chargeBadgeOffset;
            abilityBadges[index].sizeDelta = Vector2.one * chargeBadgeSize;
            abilityCounts[index].text = charges.ToString();
        }
    }

    void ResetLocalAbilities()
    {
        shieldCharges = sprintCharges = 0;
        sprintEndsAt = invincibilityEndsAt = escapeSprintEndsAt = 0f;
        sprintDurationForHud = invincibilityDurationForHud = escapeDurationForHud = 0f;
        abilityMessageEndsAt = 0f;
        abilityMessageText = string.Empty;
        if (localLocomotion != null) localLocomotion.SetTemporarySpeedMultiplier(1f);
    }

    void OnDisable()
    {
        ResetLocalAbilities();
        if (abilityHud != null) abilityHud.gameObject.SetActive(false);
        if (shieldGlowFrame != null) shieldGlowFrame.gameObject.SetActive(false);
        if (abilityWorldCanvas != null) abilityWorldCanvas.enabled = false;
    }

    void OnDestroy()
    {
        if (abilityHud != null) Destroy(abilityHud.gameObject);
        if (shieldGlowFrame != null) Destroy(shieldGlowFrame.gameObject);
        if (abilityWorldCanvas != null) Destroy(abilityWorldCanvas.gameObject);
    }

    void PlayShieldBreakFeedback()
    {
        PlayLocalSound(shieldBreakSound, shieldBreakSoundVolume);
        if (hapticDuration > 0f)
            StartCoroutine(PulseControllers());
    }

    void PlayLocalSound(AudioClip clip, float volume)
    {
        if (clip == null || abilityCanvas == null) return;
        var source = abilityCanvas.GetComponent<AudioSource>() ?? abilityCanvas.gameObject.AddComponent<AudioSource>();
        source.spatialBlend = 0f;
        source.PlayOneShot(clip, volume);
    }

    System.Collections.IEnumerator PulseControllers()
    {
        var controllers = OVRInput.Controller.LTouch | OVRInput.Controller.RTouch;
        OVRInput.SetControllerVibration(1f, hapticAmplitude, controllers);
        yield return new WaitForSecondsRealtime(hapticDuration);
        OVRInput.SetControllerVibration(0f, 0f, controllers);
    }
}
