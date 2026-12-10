using System.Collections.Generic;
using System.Linq;
using LiveStock.VR;
using Oculus.Interaction;
using Oculus.Interaction.Locomotion;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Owns the eliminated VR client's death prompt and local free-roam spectator. The spectator walks with the
/// normal arm-swing locomotion (walls still block, max speed 6 m/s) and can teleport next to any living player
/// with X / A. Everything is local: an eliminated client sends no input, so nobody else sees the spectator.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(ConnectionManager))]
public sealed partial class VRSpectatorController : MonoBehaviour
{
    private enum SpectatorState { Playing, DeathPrompt, Spectating, Result }

    [Header("Free-roam spectator")]
    [SerializeField, Min(0.5f), Tooltip("Maximum walking speed while spectating, in m/s.")]
    private float spectatorMaxSpeed = 6f;
    [SerializeField, Min(0.5f), Tooltip("Teleport lands this far behind the chosen player, in metres.")]
    private float teleportBehindDistance = 2f;
    [SerializeField, Tooltip("Spectator help panel pose relative to the VR rig root (like Player_UI). Zero = use Player_UI's local position.")]
    private Vector3 spectatorPanelLocalPosition = Vector3.zero;
    [SerializeField, Min(0.0001f), Tooltip("World-space scale of the spectator help panel (canvas units to metres).")]
    private float spectatorPanelScale = 0.0025f;

    [Header("Round Result Audio")]
    [SerializeField] private AudioClip diedClip;
    [SerializeField] private AudioClip winClip;
    [SerializeField] private AudioClip loseClip;
    private AudioSource resultAudioSource;

    private ConnectionManager owner;
    private VRClientPoseSource poseSource;
    private SpectatorState state;
    private readonly List<Behaviour> blockedInputs = new();
    private readonly List<bool> inputDefaults = new();
    private readonly List<Renderer> localVisuals = new();
    private readonly List<bool> localVisualDefaults = new();
    private readonly List<VRNetworkAvatar> candidates = new();
    private VRNetworkAvatar target;
    private SheepArmSwingLocomotion spectatorLocomotion;
    private bool waitForARelease;
    private Canvas overlay;
    private GameObject deathPanel;
    private GameObject spectatorPanel;
    private Canvas spectatorCanvas;
    private TMP_Text spectatorStatus;
    private TMP_Text deathClock;
    private GameObject resultPanel;
    private TMP_Text resultTitle;
    private static readonly Color WinColor = new Color(.2f, .9f, .3f);
    private static readonly Color LoseColor = new Color(.64f, .015f, .025f);

    public string TargetLabel
    {
        get
        {
            if (!IsValid(target)) return "自由移動";
            var world = owner != null ? NetworkWorld.For(owner.Runner) : null;
            return world != null ? world.PlayerLabel(target.Player) : $"玩家 {target.Player.PlayerId}";
        }
    }

    private void Awake()
    {
        owner = GetComponent<ConnectionManager>();
        poseSource = GetComponent<VRClientPoseSource>();
    }

    /// <summary>Called on the eliminated player's client after the server confirms the hit.</summary>
    public void ShowDeathScreen()
    {
        if (owner == null || owner.IsDesktop || deathStartedAt >= 0f || resultWon || presentationFailed) return;
        // A private death RPC may arrive after the replicated round result. Keep its death presentation,
        // but never allow it to replace the result state or open the individual death UI.
        if (state != SpectatorState.Playing && state != SpectatorState.Result) return;
        if (state == SpectatorState.Playing)
        {
            state = SpectatorState.DeathPrompt;
            BlockLocalInteraction();
        }
        GetComponent<PlayerGameplay>()?.MarkEliminated();
        GetComponent<NetworkInputSource>()?.Clear();
        EnsureOverlay();
        if (deathPanel != null) deathPanel.SetActive(false);
        if (spectatorPanel != null) spectatorPanel.SetActive(false);
        // The overlay is reused across rounds; never let an earlier round's result show with YOU DIED.
        if (resultPanel != null) resultPanel.SetActive(false);
        BeginIndividualDeathPresentation();
    }

    public void EndSpectating()
    {
        ResetLocalPresentation();
        resultWon = false;
        if (state == SpectatorState.Playing) return;
        state = SpectatorState.Playing;
        if (resultAudioSource != null) resultAudioSource.Stop();
        target = null;
        waitForARelease = false;
        SetSpectatorMovement(false);
        RestoreLocalInteraction();
        GetComponent<PlayerGameplay>()?.RestoreRoundResult();
        if (deathPanel != null) deathPanel.SetActive(false);
        if (spectatorPanel != null) spectatorPanel.SetActive(false);
        if (resultPanel != null) resultPanel.SetActive(false);
        if (overlay != null) overlay.gameObject.SetActive(false);
        if (spectatorCanvas != null) spectatorCanvas.gameObject.SetActive(false);
    }

    private void OnDisable()
    {
        EndSpectating();
        if (resultAudioSource != null) resultAudioSource.Stop();
    }
    private void OnDestroy()
    {
        // The spectator panel lives under the VR rig, not under this component.
        if (spectatorCanvas != null) Destroy(spectatorCanvas.gameObject);
        ResetLocalPresentation();
        SetSpectatorMovement(false);
        RestoreLocalInteraction();
    }

    public void ShowRoundResult()
    {
        ShowRoundResult(false);
    }

    public void ShowRoundResultAfterElimination(bool lethalHit)
    {
        // This entry point is a confirmed local elimination, including the admin test path.
        ShowDeathScreen();
        ShowRoundResult(false);
    }

    private void ShowRoundResult(bool won)
    {
        if (owner == null || owner.IsDesktop || state == SpectatorState.Result) return;
        bool wasPlaying = state == SpectatorState.Playing;
        if (wasPlaying) BlockLocalInteraction();
        resultWon = won;
        state = SpectatorState.Result;
        waitForARelease = true;
        target = null;
        SetSpectatorMovement(false);
        GetComponent<PlayerGameplay>()?.HideForRoundResult();
        EnsureOverlay();
        if (deathPanel != null) deathPanel.SetActive(false);
        if (spectatorPanel != null) spectatorPanel.SetActive(false);
        if (resultPanel != null) resultPanel.SetActive(won);
        if (resultTitle != null)
        {
            resultTitle.text = won ? "YOU WIN" : "YOU LOSE";
            resultTitle.color = won ? WinColor : LoseColor;
        }
        MainGameBgm.StopForRoundResult(owner.Runner);
        if (won)
        {
            BeginWinPresentation();
            PlayResultAudio(true);
        }
        else
        {
            BeginLosePresentation(wasPlaying);
        }
    }

    private void PlayResultAudio(bool won)
    {
        AudioClip clip = won ? winClip : loseClip;
        if (clip == null) return;

        if (resultAudioSource == null)
        {
            resultAudioSource = gameObject.AddComponent<AudioSource>();
            resultAudioSource.playOnAwake = false;
            resultAudioSource.loop = false;
            resultAudioSource.spatialBlend = 0f;
        }

        resultAudioSource.PlayOneShot(clip);
    }

    private void PlayDeathAudio()
    {
        if (diedClip == null) return;

        if (resultAudioSource == null)
        {
            resultAudioSource = gameObject.AddComponent<AudioSource>();
            resultAudioSource.playOnAwake = false;
            resultAudioSource.loop = false;
            resultAudioSource.spatialBlend = 0f;
        }

        resultAudioSource.PlayOneShot(diedClip);
    }

    private void Update()
    {
        if (owner == null) return;
        if (!owner.IsConnected) { EndSpectating(); return; }
        var round = LobbySessionState.For(owner.Runner);
        // IsDying is authoritative too: it covers a result snapshot arriving before the private RPC.
        var localAvatar = VRNetworkAvatar.LocalFor(owner.Runner);
        if (localAvatar != null && localAvatar.IsDying) ShowDeathScreen();
        if (round != null && round.Phase == LobbySessionState.SessionPhase.Ended)
            ShowRoundResult(round.Winner == LobbySessionState.RoundWinner.VRPlayers);
        // The Server started a new round (Lobby / loading / awaiting start); drop the result or spectator screen.
        // Any phase other than Running or Ended means the previous round is over, so a fast phase change
        // that skips past Lobby in one frame cannot leave the player stuck with a hidden Player_UI.
        if (state != SpectatorState.Playing && round != null
            && round.Phase != LobbySessionState.SessionPhase.Running
            && round.Phase != LobbySessionState.SessionPhase.Ended)
        {
            EndSpectating();
            GetComponent<PlayerGameplay>()?.ResetEliminated();
        }
        TickLocalPresentation();
        if (state == SpectatorState.Playing) return;
        if (state == SpectatorState.Result)
        {
            if (losePresentationActive || LocalCameraRetreatActive) return;
            if (waitForARelease && !HeldA()) waitForARelease = false;
            if (!waitForARelease && PressedA()) owner.ReturnToMenu();
            return;
        }
        if (deathClock != null) deathClock.text = round != null ? $"剩餘時間 {round.ClockText}" : "";
        if (state == SpectatorState.DeathPrompt)
        {
            if (deathPanel != null && deathPanel.activeSelf
                && (deathFade == null || deathFade.alpha > 0f) && PressedA()) EnterSpectating();
            return;
        }

        if (waitForARelease && !HeldA()) waitForARelease = false;
        if (PressedX()) TeleportToNext(-1);
        if (!waitForARelease && PressedA()) TeleportToNext(1);
        if (target != null && (!IsValid(target) || !target.HasPose)) target = null;
        UpdateSpectatorStatus();
    }

    private bool PressedA() => owner.IsVRPreview
        ? Keyboard.current != null && Keyboard.current.aKey.wasPressedThisFrame
        : OVRInput.GetDown(OVRInput.Button.One, OVRInput.Controller.RTouch);

    private bool HeldA() => owner.IsVRPreview
        ? Keyboard.current != null && Keyboard.current.aKey.isPressed
        : OVRInput.Get(OVRInput.Button.One, OVRInput.Controller.RTouch);

    private bool PressedX() => owner.IsVRPreview
        ? Keyboard.current != null && Keyboard.current.xKey.wasPressedThisFrame
        : OVRInput.GetDown(OVRInput.Button.One, OVRInput.Controller.LTouch);

    private void EnterSpectating()
    {
        ReleaseDeathCameraToSpectator();
        state = SpectatorState.Spectating;
        waitForARelease = true;
        if (deathPanel != null) deathPanel.SetActive(false);
        EnsureSpectatorPanel();
        if (spectatorCanvas != null) spectatorCanvas.gameObject.SetActive(true);
        if (spectatorPanel != null) spectatorPanel.SetActive(true);
        target = null;
        SetSpectatorMovement(true);
        UpdateSpectatorStatus();
    }

    /// <summary>Turns the normal arm-swing locomotion back on (capped at the spectator speed) or off again.</summary>
    private void SetSpectatorMovement(bool enabled)
    {
        if (spectatorLocomotion == null && owner != null && owner.LocalVRRig != null)
            spectatorLocomotion = owner.LocalVRRig.GetComponent<SheepArmSwingLocomotion>();
        if (spectatorLocomotion != null)
        {
            spectatorLocomotion.ClearDestination();
            spectatorLocomotion.SetSpectatorMaxSpeed(enabled ? spectatorMaxSpeed : 0f);
        }
        // BlockLocalInteraction disabled every input; re-enable only movement and the UI rays (GameMenu),
        // grabbing and other interaction stay blocked. FruitRayInteractor keeps rays off apples.
        var menuRays = new HashSet<Transform>();
        foreach (var input in blockedInputs)
            if (input is RayInteractor) menuRays.Add(input.transform);
        for (int i = 0; i < blockedInputs.Count; i++)
        {
            var input = blockedInputs[i];
            if (input == null || !(input is VRLocomotionActions or SheepArmSwingLocomotion or FirstPersonLocomotor
                or RayInteractor or FruitRayInteractor or ISelector || IsRayGroup(input, menuRays))) continue;
            input.enabled = enabled ? inputDefaults[i] : false;
        }
    }

    /// <summary>Interactor groups drive their child interactors, so a ray only works with its parent groups on.</summary>
    private static bool IsRayGroup(Behaviour input, HashSet<Transform> rays)
    {
        if (input is not IInteractor) return false;
        foreach (var ray in rays)
            if (ray != input.transform && ray.IsChildOf(input.transform)) return true;
        return false;
    }

    /// <summary>Teleports the spectator just behind the previous/next living player, facing the same way.</summary>
    private void TeleportToNext(int direction)
    {
        RefreshCandidates();
        if (candidates.Count == 0) { target = null; return; }
        int index = candidates.IndexOf(target);
        if (index < 0) index = direction > 0 ? -1 : 0;
        target = candidates[(index + direction + candidates.Count) % candidates.Count];
        if (!target.TryGetViewHeadPose(out Vector3 head, out Quaternion headRotation)) return;
        Vector3 forward = Vector3.ProjectOnPlane(headRotation * Vector3.forward, Vector3.up);
        if (forward.sqrMagnitude < 1e-4f) forward = Vector3.forward;
        forward.Normalize();
        Vector3 feet = FeetBehind(head, forward);
        var rotation = Quaternion.LookRotation(forward, Vector3.up);
        if (owner.IsVRPreview)
        {
            var preview = owner.PreviewCamera;
            if (preview != null) preview.transform.SetPositionAndRotation(feet + Vector3.up * 1.2f, rotation);
            return;
        }
        if (spectatorLocomotion != null) spectatorLocomotion.TeleportTo(feet, rotation);
        else if (owner.LocalVRRig != null) owner.LocalVRRig.transform.SetPositionAndRotation(feet, rotation);
    }

    /// <summary>Ground point behind the head; falls back toward the player when a wall is in the way.</summary>
    private Vector3 FeetBehind(Vector3 head, Vector3 forward)
    {
        Vector3 back = -forward;
        float distance = teleportBehindDistance;
        if (Physics.SphereCast(head, 0.3f, back, out var wallHit, distance, ~0, QueryTriggerInteraction.Ignore))
            distance = Mathf.Max(0f, wallHit.distance - 0.3f);
        Vector3 above = head + back * distance;
        return Physics.Raycast(above + Vector3.up * 0.5f, Vector3.down, out var ground, 6f, ~0, QueryTriggerInteraction.Ignore)
            ? ground.point
            : above - Vector3.up * 0.8f;
    }

    private void RefreshCandidates()
    {
        candidates.Clear();
        if (!owner.IsConnected) return;
        candidates.AddRange(FindObjectsByType<VRNetworkAvatar>(FindObjectsSortMode.None)
            .Where(avatar => IsValid(avatar) && avatar.HasPose && avatar.Runner == owner.Runner
                && avatar.Player != owner.Runner.LocalPlayer)
            .OrderBy(avatar => avatar.Player.ToString()));
    }

    private static bool IsValid(VRNetworkAvatar avatar) => avatar != null && avatar.Object != null && avatar.Object.IsValid && !avatar.IsDying;

    private void BlockLocalInteraction()
    {
        foreach (var component in GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (component is not (IInteractor or ISelector or FruitRayInteractor or VRLocomotionActions
                or SheepArmSwingLocomotion or FirstPersonLocomotor)) continue;
            blockedInputs.Add(component);
            inputDefaults.Add(component.enabled);
            if (component is SheepArmSwingLocomotion armSwing) armSwing.ClearDestination();
            component.enabled = false;
        }
        if (poseSource == null || poseSource.RigRoot == null) return;
        foreach (var visual in poseSource.RigRoot.GetComponentsInChildren<Renderer>(true))
        {
            localVisuals.Add(visual);
            localVisualDefaults.Add(visual.forceRenderingOff);
            visual.forceRenderingOff = true;
        }
    }

    private void RestoreLocalInteraction()
    {
        for (int i = 0; i < blockedInputs.Count; i++)
            if (blockedInputs[i] != null) blockedInputs[i].enabled = inputDefaults[i];
        blockedInputs.Clear();
        inputDefaults.Clear();
        for (int i = 0; i < localVisuals.Count; i++)
            if (localVisuals[i] != null) localVisuals[i].forceRenderingOff = localVisualDefaults[i] || owner == null || !owner.ViewSelected;
        localVisuals.Clear();
        localVisualDefaults.Clear();
    }

    private void UpdateSpectatorStatus()
    {
        if (spectatorStatus == null) return;
        var world = NetworkWorld.For(owner.Runner);
        var round = LobbySessionState.For(owner.Runner);
        spectatorStatus.text = $"觀戰中（{TargetLabel}）　·　存活 {(world != null ? world.AliveVRPlayerCount : 0)} 人　·　{(round != null ? round.ClockText : "3:00")}\n揮動雙臂 自由移動　／　搖桿左右 轉向　／　左手 X 傳送到上一位　／　右手 A 傳送到下一位";
    }

    private void EnsureOverlay()
    {
        if (overlay != null) { overlay.gameObject.SetActive(true); EnsureSpectatorPanel(); return; }
        Transform eye = owner.IsVRPreview && owner.PreviewCamera != null
            ? owner.PreviewCamera.transform
            : poseSource != null && poseSource.TrackingRig != null ? poseSource.TrackingRig.centerEyeAnchor : null;
        if (eye == null) { Debug.LogError("[VRSpectatorController] No VR eye camera for death UI.", this); return; }

        var root = new GameObject("VR Death And Spectator UI", typeof(RectTransform), typeof(Canvas));
        root.transform.SetParent(eye, false);
        root.transform.localPosition = new Vector3(0f, 0f, 1f);
        root.transform.localRotation = Quaternion.identity;
        root.transform.localScale = Vector3.one * .0015f;
        overlay = root.GetComponent<Canvas>();
        overlay.renderMode = RenderMode.WorldSpace;
        overlay.sortingOrder = 500;
        root.GetComponent<RectTransform>().sizeDelta = new Vector2(3000, 3000);

        deathPanel = CreatePanel(root.transform, "Death Panel");
        deathFade = deathPanel.AddComponent<CanvasGroup>();
        deathFade.blocksRaycasts = false;
        var shade = CreateImage(deathPanel.transform, "Black Veil", new Vector2(3000, 3000), Vector2.zero,
            new Color(0f, 0f, 0f, .76f));
        shade.transform.SetAsFirstSibling();
        CreateText(deathPanel.transform, "Death Title", "YOU DIED", 140, new Color(.64f, .015f, .025f),
            new Vector2(1200, 220), new Vector2(0, 200));
        CreateImage(deathPanel.transform, "Spectate Button", new Vector2(960, 170), new Vector2(0, -120),
            new Color(.12f, .12f, .12f, .9f));
        CreateText(deathPanel.transform, "Spectate Button Label", "A  進入觀戰模式", 68, Color.white,
            new Vector2(900, 150), new Vector2(0, -120));
        deathClock = CreateText(deathPanel.transform, "Remaining Time", "", 52, Color.white,
            new Vector2(900, 100), new Vector2(0, -350));

        resultPanel = CreatePanel(root.transform, "Round Result Panel");
        resultFade = resultPanel.AddComponent<CanvasGroup>();
        resultFade.blocksRaycasts = false;
        resultVeil = CreateImage(resultPanel.transform, "Result Veil", new Vector2(3000, 3000), Vector2.zero,
            new Color(0f, 0f, 0f, .85f));
        resultTitle = CreateText(resultPanel.transform, "Result Title", "YOU LOSE", 140, LoseColor,
            new Vector2(1200, 220), new Vector2(0, 170));
        CreateText(resultPanel.transform, "Result Action", "A  返回選單", 68, Color.white,
            new Vector2(1000, 160), new Vector2(0, -150));
        CreateText(resultPanel.transform, "Result Caption", "本局結束", 52, Color.white,
            new Vector2(900, 100), new Vector2(0, -340));
        resultPanel.SetActive(false);
        EnsureSpectatorPanel();
    }

    /// <summary>
    /// The spectator help text is a world-space canvas fixed to the VR rig root, like Player_UI: it moves and
    /// turns with the player's locomotion but does not follow head rotation. It takes Player_UI's place, which
    /// is hidden while eliminated. Without a rig (VR preview) it falls back to the head-attached overlay.
    /// </summary>
    private void EnsureSpectatorPanel()
    {
        if (spectatorPanel != null) return;
        Transform rig = owner.IsVRPreview ? null
            : poseSource != null && poseSource.RigRoot != null ? poseSource.RigRoot
            : owner.LocalVRRig != null ? owner.LocalVRRig.transform : null;
        Transform parent;
        if (rig != null)
        {
            Transform playerUi = null;
            foreach (var canvas in rig.GetComponentsInChildren<Canvas>(true))
                if (canvas.gameObject.name == "Player_UI") { playerUi = canvas.transform; break; }
            var root = new GameObject("VR Spectator UI", typeof(RectTransform), typeof(Canvas));
            root.layer = playerUi != null ? playerUi.gameObject.layer : rig.gameObject.layer;
            root.transform.SetParent(rig, false);
            Vector3 localPosition = spectatorPanelLocalPosition != Vector3.zero ? spectatorPanelLocalPosition
                : playerUi != null && playerUi.parent == rig ? playerUi.localPosition
                : new Vector3(0f, 1.6f, 1.8f);
            root.transform.localPosition = localPosition;
            root.transform.localRotation = playerUi != null && playerUi.parent == rig ? playerUi.localRotation : Quaternion.identity;
            root.transform.localScale = Vector3.one * spectatorPanelScale;
            spectatorCanvas = root.GetComponent<Canvas>();
            spectatorCanvas.renderMode = RenderMode.WorldSpace;
            spectatorCanvas.sortingOrder = 500;
            ((RectTransform)root.transform).sizeDelta = new Vector2(1800, 260);
            parent = root.transform;
        }
        else
        {
            if (overlay == null) return;
            parent = overlay.transform;
        }

        // On the rig the panel is centred on its own canvas; on the head overlay it keeps the old low position.
        Vector2 position = rig != null ? Vector2.zero : new Vector2(0, -650);
        spectatorPanel = CreatePanel(parent, "Spectator Panel");
        CreateImage(spectatorPanel.transform, "Status Backing", new Vector2(1800, 260), position,
            new Color(0f, 0f, 0f, .62f));
        spectatorStatus = CreateText(spectatorPanel.transform, "Spectator Status", "", 50, Color.white,
            new Vector2(1740, 230), position);
        if (rig != null)
            foreach (var child in spectatorPanel.GetComponentsInChildren<Transform>(true))
                child.gameObject.layer = parent.gameObject.layer;
        spectatorPanel.SetActive(false);
    }

    private static GameObject CreatePanel(Transform parent, string name)
    {
        var panel = new GameObject(name, typeof(RectTransform));
        panel.transform.SetParent(parent, false);
        panel.GetComponent<RectTransform>().sizeDelta = new Vector2(3000, 3000);
        return panel;
    }

    private static Image CreateImage(Transform parent, string name, Vector2 size, Vector2 position, Color color)
    {
        var image = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image)).GetComponent<Image>();
        image.transform.SetParent(parent, false);
        image.rectTransform.sizeDelta = size;
        image.rectTransform.anchoredPosition = position;
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private static TextMeshProUGUI CreateText(Transform parent, string name, string value, float size,
        Color color, Vector2 bounds, Vector2 position)
    {
        var label = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI))
            .GetComponent<TextMeshProUGUI>();
        label.transform.SetParent(parent, false);
        label.rectTransform.sizeDelta = bounds;
        label.rectTransform.anchoredPosition = position;
        label.font = VRGameplayFont.Asset;
        label.text = value;
        label.fontSize = size;
        label.color = color;
        label.alignment = TextAlignmentOptions.Center;
        label.raycastTarget = false;
        return label;
    }
}
