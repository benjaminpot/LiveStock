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
    private static Sprite solidUiSprite;
    private static Sprite circularUiSprite;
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
    [SerializeField, Tooltip("Black silhouette sprite shown on the shield ability's colored backing.")]
    private Sprite shieldIcon;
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
    [SerializeField, Min(16f)] private float abilityIconSize = 64f;
    [SerializeField, Min(0f)] private float abilityIconSpacing = 16f;
    [SerializeField, Min(1f)] private float countdownRingThickness = 5f;
    [SerializeField, Min(1f)] private float buttonHintSize = 24f;
    [SerializeField] private Vector2 buttonHintOffset = Vector2.zero;
    [SerializeField] private Vector2 abilityHudOffset = new Vector2(8f, 8f);
    [SerializeField] private Vector2 abilityHudViewOffset = new Vector2(-0.45f, -0.25f);
    [SerializeField] private Vector3 abilityHudViewRotation;
    [SerializeField, Min(0.1f)] private float abilityHudViewingDistance = 1.5f;
    [SerializeField, Min(0.01f)] private float abilityHudScale = 0.1f;
    [SerializeField, Range(0f, 1f)] private float lockedAbilityOpacity = 0.35f;
    [SerializeField, Range(0f, 1f)] private float readyAbilityOpacity = 1f;
    [SerializeField, Range(0f, 1f)] private float usedAbilityOpacity = 0.25f;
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
    private CanvasGroup abilityHudGroup;
    private readonly Image[] abilityIcons = new Image[3];
    private readonly CanvasGroup[] abilitySlotGroups = new CanvasGroup[3];
    private readonly Image[] abilityRings = new Image[3];
    private readonly Image[] abilityRingCenters = new Image[3];
    private readonly TMP_Text[] abilityLabels = new TMP_Text[3];
    private Image shieldIconImage;
    private Image sprintHintBackground;
    private TMP_Text sprintHint;
    private TMP_Text abilityMessage;
    private RectTransform shieldGlowFrame;
    private CanvasGroup shieldGlowGroup;
    private float shieldGlowAlpha;
    private bool shieldAvailable;
    private bool sprintAvailable;
    private bool shieldConsumed;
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
    private int appleCountForAbilities;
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
        if (owner != null && !owner.IsDesktop && owner.ViewSelected && CanInteract
            && OVRInput.GetDown(OVRInput.Button.Three, OVRInput.Controller.LTouch))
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
        if (inBuffGame) EnsureAbilityHud();
        else
        {
            ResetLocalAbilities();
            if (abilityHud != null) abilityHud.gameObject.SetActive(false);
        }
        UpdateAbilityHud();
        if (world != previousWorld)
        {
            ResetLocalAbilities();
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
            ? $"你已遭淘汰　·　存活 { (world != null ? world.AliveVRPlayerCount : 0) } 人\n觀戰：左手 X 上一位／右手 A 下一位　{GetComponent<VRSpectatorController>()?.TargetLabel}"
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
    public void ApplyAbilityState(int personalAppleCount, bool hasShield, bool hasSprint,
        float sprintRemaining, float invincibilityRemaining, float escapeSprintRemaining,
        float activeSprintMultiplier, float autoSprintMultiplier, bool shieldBroken)
    {
        bool justUnlocked = (!shieldAvailable && hasShield) || (!sprintAvailable && hasSprint);
        bool sprintStarted = sprintRemaining > 0f && !sprintAvailable && !shieldBroken;
        appleCountForAbilities = personalAppleCount;
        shieldAvailable = hasShield;
        sprintAvailable = hasSprint;
        if (shieldBroken) shieldConsumed = true;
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
        else if (justUnlocked)
        {
            abilityMessageText = "ABILITY UNLOCKED";
            abilityMessageEndsAt = Time.unscaledTime + unlockMessageDuration;
            PlayLocalSound(abilityUnlockSound, 0.8f);
        }
        if (sprintStarted) PlayLocalSound(sprintSound, 0.6f);
        if (personalAppleCount == 0 && !hasShield && !hasSprint)
        {
            shieldConsumed = false;
            sprintEndsAt = invincibilityEndsAt = escapeSprintEndsAt = 0f;
            sprintDurationForHud = invincibilityDurationForHud = escapeDurationForHud = 0f;
            appleCountForAbilities = 0;
        }
    }

    void EnsureAbilityHud()
    {
        if (abilityHud != null)
        {
            abilityHud.gameObject.SetActive(true);
            return;
        }
        if (owner.LocalVRRig == null) return;
        foreach (var candidate in owner.LocalVRRig.GetComponentsInChildren<Canvas>(true))
            if (candidate.gameObject.name == "Player_UI") { abilityCanvas = candidate; break; }
        if (abilityCanvas == null) abilityCanvas = owner.LocalVRRig.GetComponentInChildren<Canvas>(true);
        if (abilityCanvas == null) return;
        EnsureShieldGlow();
        var root = new GameObject("AbilityHUD", typeof(RectTransform), typeof(CanvasGroup));
        abilityHud = root.GetComponent<RectTransform>();
        abilityHudGroup = root.GetComponent<CanvasGroup>();
        abilityHudGroup.alpha = 1f;
        abilityHudGroup.interactable = false;
        abilityHudGroup.blocksRaycasts = false;
        abilityHud.SetParent(abilityCanvas.transform, false);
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
            abilitySlotGroups[i] = slot.GetComponent<CanvasGroup>();
            slotRect.SetParent(abilityHud, false);
            slotRect.anchorMin = slotRect.anchorMax = Vector2.zero;
            slotRect.pivot = Vector2.zero;
            slotRect.anchoredPosition = new Vector2(i * (abilityIconSize + abilityIconSpacing), 0f);
            slotRect.sizeDelta = Vector2.one * abilityIconSize;
            var icon = CreateAbilityImage(slotRect, "Icon", Vector2.zero, Vector2.one, new Vector2(0.84f, 0.84f));
            abilityIcons[i] = icon;
            var ring = CreateAbilityImage(slotRect, "Countdown", Vector2.zero, Vector2.one, Vector2.one);
            ring.type = Image.Type.Filled;
            ring.fillMethod = Image.FillMethod.Radial360;
            ring.fillOrigin = (int)Image.Origin360.Top;
            ring.fillClockwise = false;
            ring.fillAmount = 0f;
            abilityRings[i] = ring;
            var ringCenter = CreateAbilityImage(slotRect, "CountdownCenter", Vector2.zero, Vector2.one, Vector2.one * countdownRingThickness);
            abilityRingCenters[i] = ringCenter;
            if (i == 1)
            {
                shieldIconImage = CreateAbilityImage(slotRect, "ShieldSilhouette", Vector2.zero, Vector2.one,
                    Vector2.one * (abilityIconSize * 0.25f));
                shieldIconImage.sprite = shieldIcon;
                shieldIconImage.color = Color.black;
                shieldIconImage.preserveAspect = true;
                shieldIconImage.gameObject.SetActive(shieldIcon != null);
            }
            var label = CreateAbilityText(slotRect, "Glyph", new Vector2(2f, 2f),
                new Vector2(abilityIconSize - 4f, abilityIconSize - 4f), 28f);
            label.alignment = TextAlignmentOptions.Center;
            if (i == 0) label.fontSize = 18f;
            if (i == 1)
            {
                label.fontSize = 10f;
                var labelRect = label.rectTransform;
                labelRect.anchorMin = Vector2.zero;
                labelRect.anchorMax = new Vector2(1f, 0.34f);
                labelRect.pivot = new Vector2(0.5f, 0f);
                labelRect.anchoredPosition = new Vector2(0f, 2f);
                labelRect.sizeDelta = Vector2.zero;
            }
            abilityLabels[i] = label;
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
        abilityHud.gameObject.SetActive(false);
    }

    void EnsureShieldGlow()
    {
        if (shieldGlowFrame != null) return;
        var root = new GameObject("ShieldInvincibilityEdgeGlow", typeof(RectTransform), typeof(CanvasGroup));
        shieldGlowFrame = root.GetComponent<RectTransform>();
        shieldGlowFrame.SetParent(abilityCanvas.transform, false);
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
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.pivot = pivot;
        rect.offsetMin = offsetMin;
        rect.offsetMax = offsetMax;
        var image = go.GetComponent<Image>();
        image.sprite = GetSolidUiSprite();
        image.color = color;
        image.raycastTarget = false;
    }

    Image CreateAbilityImage(RectTransform parent, string name, Vector2 min, Vector2 max, Vector2 inset)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        var rect = go.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = min;
        rect.anchorMax = max;
        rect.offsetMin = inset;
        rect.offsetMax = -inset;
        var image = go.GetComponent<Image>();
        image.sprite = GetCircularUiSprite();
        image.raycastTarget = false;
        return image;
    }

    private static Sprite GetSolidUiSprite()
    {
        if (solidUiSprite != null) return solidUiSprite;
        var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false)
        {
            name = "AppleBuffSolidUI",
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        texture.SetPixel(0, 0, Color.white);
        texture.Apply(false, true);
        solidUiSprite = Sprite.Create(texture, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f), 100f);
        solidUiSprite.name = "AppleBuffSolidUI";
        return solidUiSprite;
    }

    private static Sprite GetCircularUiSprite()
    {
        if (circularUiSprite != null) return circularUiSprite;
        const int size = 64;
        const float radius = (size - 1) * 0.5f;
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = x + 0.5f - radius - 0.5f;
            float dy = y + 0.5f - radius - 0.5f;
            float distance = Mathf.Sqrt(dx * dx + dy * dy);
            byte alpha = (byte)(Mathf.Clamp01(radius + 0.5f - distance) * 255f);
            pixels[y * size + x] = new Color32(255, 255, 255, alpha);
        }
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "AppleBuffCircleUI",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        circularUiSprite = Sprite.Create(texture, new Rect(0f, 0f, size, size),
            new Vector2(0.5f, 0.5f), 100f);
        circularUiSprite.name = "AppleBuffCircleUI";
        return circularUiSprite;
    }

    TMP_Text CreateAbilityText(RectTransform parent, string name, Vector2 position, Vector2 size, float fontSize)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
        var rect = go.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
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
            localLocomotion.SetTemporarySpeedMultiplier(Mathf.Max(activeSprint ? sprintMultiplier : 1f,
                activeEscape ? escapeSprintMultiplier : 1f));
        UpdateShieldGlow(now);
        if (abilityHud == null || !abilityHud.gameObject.activeSelf) return;
        if (abilityHudGroup != null) abilityHudGroup.alpha = 1f;
        abilityHud.anchoredPosition = abilityHudOffset;
        abilityHud.localScale = Vector3.one * abilityHudScale;
        if (localHeadAnchor != null)
        {
            Vector3 viewOffset = new Vector3(abilityHudViewOffset.x, abilityHudViewOffset.y, abilityHudViewingDistance);
            abilityHud.SetPositionAndRotation(localHeadAnchor.TransformPoint(viewOffset),
                localHeadAnchor.rotation * Quaternion.Euler(abilityHudViewRotation));
        }
        abilityHud.sizeDelta = new Vector2(abilityIconSize * 3f + abilityIconSpacing * 2f, abilityIconSize);
        for (int i = 0; i < 3; i++)
        {
            var slot = abilityHud.GetChild(i) as RectTransform;
            slot.anchoredPosition = new Vector2(i * (abilityIconSize + abilityIconSpacing), 0f);
            slot.sizeDelta = Vector2.one * abilityIconSize;
            var iconRect = abilityIcons[i].rectTransform;
            iconRect.offsetMin = Vector2.one * abilityIconSize * 0.08f;
            iconRect.offsetMax = -Vector2.one * abilityIconSize * 0.08f;
            var centerRect = abilityRingCenters[i].rectTransform;
            centerRect.offsetMin = Vector2.one * countdownRingThickness;
            centerRect.offsetMax = -Vector2.one * countdownRingThickness;
        }
        if (shieldIconImage != null)
        {
            var shieldRect = shieldIconImage.rectTransform;
            shieldRect.offsetMin = Vector2.one * abilityIconSize * 0.25f;
            shieldRect.offsetMax = -Vector2.one * abilityIconSize * 0.25f;
        }
        SetAbilitySlot(0, "S", sprintAvailable || activeSprint,
            activeSprint || sprintAvailable ? readyAbilityOpacity
                : appleCountForAbilities >= 2 ? usedAbilityOpacity : lockedAbilityOpacity,
            activeSprint ? Mathf.Clamp01((sprintEndsAt - now) / Mathf.Max(0.01f, sprintDurationForHud)) : 0f);
        bool shieldActive = now < invincibilityEndsAt;
        SetAbilitySlot(1, string.Empty, shieldAvailable || shieldActive,
            shieldAvailable ? readyAbilityOpacity : shieldActive ? readyAbilityOpacity
                : shieldConsumed ? usedAbilityOpacity : appleCountForAbilities >= 1 ? usedAbilityOpacity : lockedAbilityOpacity,
            shieldActive ? Mathf.Clamp01((invincibilityEndsAt - now) / Mathf.Max(0.01f, invincibilityDurationForHud)) : 0f);
        bool escapeActive = now < escapeSprintEndsAt;
        SetAbilitySlot(2, "RUN", escapeActive, escapeActive ? readyAbilityOpacity : 0f,
            escapeActive ? Mathf.Clamp01((escapeSprintEndsAt - now) / Mathf.Max(0.01f, escapeDurationForHud)) : 0f);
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
        if (localHeadAnchor != null)
        {
            shieldGlowFrame.SetPositionAndRotation(
                localHeadAnchor.TransformPoint(new Vector3(0f, 0f, abilityHudViewingDistance)), localHeadAnchor.rotation);
            shieldGlowFrame.localScale = Vector3.one;
        }
    }

    void SetAbilitySlot(int index, string glyph, bool readyOrActive, float opacity, float fill)
    {
        if (abilityIcons[index] == null) return;
        var icon = abilityIcons[index];
        var ring = abilityRings[index];
        var label = abilityLabels[index];
        bool slotVisible = index != 2 || fill > 0f;
        icon.transform.parent.gameObject.SetActive(slotVisible);
        Color tint = index == 1 ? new Color(0.40f, 0.74f, 0.91f) : new Color(0.95f, 0.76f, 0.36f);
        icon.color = Color.Lerp(new Color(0.45f, 0.47f, 0.50f), tint, readyOrActive ? 1f : 0f);
        var group = abilitySlotGroups[index];
        if (group != null)
            group.alpha = abilityFadeDuration <= 0f ? opacity
                : Mathf.MoveTowards(group.alpha, opacity, Time.unscaledDeltaTime / abilityFadeDuration);
        label.text = glyph;
        label.color = Color.white;
        ring.color = tint;
        ring.fillAmount = fill;
        ring.enabled = fill > 0f;
        abilityRingCenters[index].color = icon.color;
        if (index == 0)
        {
            label.text = activeSprintForHud() ? $"{glyph}\n{Mathf.CeilToInt(Mathf.Max(0f, sprintEndsAt - Time.unscaledTime))}"
                : sprintAvailable ? glyph : appleCountForAbilities >= 2 ? glyph + "\nUSED" : glyph + "\nLOCK";
            if (sprintHintBackground != null)
            {
                sprintHintBackground.color = new Color(0.08f, 0.09f, 0.10f, 1f);
                sprintHint.color = Color.white;
            }
        }
        else if (index == 1 && !shieldAvailable && !shieldConsumed)
            label.text = "LOCK";
        else if (index == 1 && shieldConsumed && !IsInvincible())
            label.text = "USED";
        else if (index == 1 && IsInvincible())
            label.text = $"{Mathf.CeilToInt(Mathf.Max(0f, invincibilityEndsAt - Time.unscaledTime))}";
        else if (index == 2)
            label.text = $"RUN\n{Mathf.CeilToInt(Mathf.Max(0f, escapeSprintEndsAt - Time.unscaledTime))}";
    }

    bool activeSprintForHud() => Time.unscaledTime < sprintEndsAt;

    void ResetLocalAbilities()
    {
        shieldAvailable = sprintAvailable = shieldConsumed = false;
        appleCountForAbilities = 0;
        sprintEndsAt = invincibilityEndsAt = escapeSprintEndsAt = 0f;
        sprintDurationForHud = invincibilityDurationForHud = escapeDurationForHud = 0f;
        abilityMessageEndsAt = 0f;
        abilityMessageText = string.Empty;
        if (localLocomotion != null) localLocomotion.SetTemporarySpeedMultiplier(1f);
    }

    bool IsInvincible() => Time.unscaledTime < invincibilityEndsAt;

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
