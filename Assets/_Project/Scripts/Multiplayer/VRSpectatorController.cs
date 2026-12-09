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
/// Owns the eliminated VR client's death prompt and local third-person spectator camera. The camera smoothly
/// follows behind the observed sheep, but only its position follows: the view direction always comes from the
/// spectator's own head (plus right-stick snap turns), so another player's head motion never rotates the view.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(ConnectionManager))]
public sealed class VRSpectatorController : MonoBehaviour
{
    private enum SpectatorState { Playing, DeathPrompt, Spectating, Result }

    [Header("Third-person spectator")]
    [SerializeField, Min(0.5f), Tooltip("Horizontal distance behind the observed sheep's head, in metres.")]
    private float followDistance = 2.5f;
    [SerializeField, Tooltip("Height above the observed sheep's head, in metres.")]
    private float followHeight = 1.2f;
    [SerializeField, Min(0.01f), Tooltip("Position smoothing time; larger is calmer but lags more.")]
    private float positionSmoothTime = 0.35f;
    [SerializeField, Min(0f), Tooltip("How quickly the camera swings around behind the target when it turns (1/s). The view itself never rotates.")]
    private float yawFollowRate = 0.8f;
    [SerializeField, Range(10f, 90f)] private float snapTurnDegrees = 45f;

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
    private bool followInitialized;
    private Vector3 followPosition, followVelocity;
    private float followYaw;
    private Vector3 eyeLocalAtSelect;
    private bool snapTurnHeld;
    private float nextRefresh;
    private bool waitForARelease;
    private Canvas overlay;
    private GameObject deathPanel;
    private GameObject spectatorPanel;
    private TMP_Text spectatorStatus;
    private TMP_Text deathClock;
    private GameObject resultPanel;
    private TMP_Text resultTitle;
    private Camera resultCamera;
    private int resultCameraMask;
    private CameraClearFlags resultCameraClearFlags;
    private Color resultCameraBackground;

    public string TargetLabel => IsValid(target) ? $"玩家 {target.Player}" : "等待存活玩家";

    private void Awake()
    {
        owner = GetComponent<ConnectionManager>();
        poseSource = GetComponent<VRClientPoseSource>();
    }

    /// <summary>Called on the eliminated player's client after the server confirms the hit.</summary>
    public void ShowDeathScreen()
    {
        if (owner == null || owner.IsDesktop || state != SpectatorState.Playing) return;
        state = SpectatorState.DeathPrompt;
        BlockLocalInteraction();
        EnsureOverlay();
        if (deathPanel != null) deathPanel.SetActive(true);
        if (spectatorPanel != null) spectatorPanel.SetActive(false);
        // The overlay is reused across rounds; never let an earlier round's result show with YOU DIED.
        if (resultPanel != null) resultPanel.SetActive(false);
        PlayDeathAudio();
    }

    public void EndSpectating()
    {
        if (state == SpectatorState.Playing) return;
        state = SpectatorState.Playing;
        if (resultAudioSource != null) resultAudioSource.Stop();
        target = null;
        followInitialized = false;
        waitForARelease = false;
        RestoreLocalInteraction();
        RestoreResultCamera();
        GetComponent<PlayerGameplay>()?.RestoreRoundResult();
        if (deathPanel != null) deathPanel.SetActive(false);
        if (spectatorPanel != null) spectatorPanel.SetActive(false);
        if (resultPanel != null) resultPanel.SetActive(false);
        if (overlay != null) overlay.gameObject.SetActive(false);
    }

    // Re-pin after the headset pose update so the follow position holds exactly at render time.
    private void OnEnable() => Application.onBeforeRender += ApplyFollow;
    private void OnDisable()
    {
        Application.onBeforeRender -= ApplyFollow;
        if (resultAudioSource != null) resultAudioSource.Stop();
    }
    private void OnDestroy()
    {
        RestoreLocalInteraction();
        RestoreResultCamera();
    }

    public void ShowRoundResult()
    {
        ShowRoundResult(false);
    }

    private void ShowRoundResult(bool won)
    {
        if (owner == null || owner.IsDesktop || state == SpectatorState.Result) return;
        if (state == SpectatorState.Playing) BlockLocalInteraction();
        state = SpectatorState.Result;
        waitForARelease = true;
        SelectTarget(null);
        GetComponent<PlayerGameplay>()?.HideForRoundResult();
        EnsureOverlay();
        if (deathPanel != null) deathPanel.SetActive(false);
        if (spectatorPanel != null) spectatorPanel.SetActive(false);
        if (resultPanel != null) resultPanel.SetActive(true);
        if (resultTitle != null) resultTitle.text = won ? "YOU WIN" : "YOU LOSE";
        if (won) HideResultEnvironment();
        MainGameBgm.StopForRoundResult(owner.Runner);
        PlayResultAudio(won);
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
        if (owner == null || !owner.IsConnected) return;
        var round = LobbySessionState.For(owner.Runner);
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
        if (state == SpectatorState.Playing) return;
        if (state == SpectatorState.Result)
        {
            if (waitForARelease && !HeldA()) waitForARelease = false;
            if (!waitForARelease && PressedA()) owner.ReturnToMenu();
            return;
        }
        if (deathClock != null) deathClock.text = round != null ? $"剩餘時間 {round.ClockText}" : "";
        if (state == SpectatorState.DeathPrompt)
        {
            if (PressedA()) EnterSpectating();
            return;
        }

        if (waitForARelease && !HeldA()) waitForARelease = false;
        if (PressedX()) Cycle(-1);
        if (!waitForARelease && PressedA()) Cycle(1);
        HandleSnapTurn();
        if (Time.unscaledTime >= nextRefresh || !IsValid(target) || !target.HasPose)
        {
            nextRefresh = Time.unscaledTime + .25f;
            RefreshCandidates();
            if (!IsValid(target) || !target.HasPose) SelectTarget(candidates.Count > 0 ? candidates[0] : null);
        }
        UpdateSpectatorStatus();
    }

    private void LateUpdate()
    {
        UpdateFollow(Time.unscaledDeltaTime);
        ApplyFollow();
    }

    private bool PressedA() => owner.IsVRPreview
        ? Keyboard.current != null && Keyboard.current.aKey.wasPressedThisFrame
        : OVRInput.GetDown(OVRInput.Button.One, OVRInput.Controller.RTouch);

    private bool HeldA() => owner.IsVRPreview
        ? Keyboard.current != null && Keyboard.current.aKey.isPressed
        : OVRInput.Get(OVRInput.Button.One, OVRInput.Controller.RTouch);

    private bool PressedX() => owner.IsVRPreview
        ? Keyboard.current != null && Keyboard.current.xKey.wasPressedThisFrame
        : OVRInput.GetDown(OVRInput.Button.Three, OVRInput.Controller.LTouch);

    private void EnterSpectating()
    {
        state = SpectatorState.Spectating;
        waitForARelease = true;
        if (deathPanel != null) deathPanel.SetActive(false);
        if (spectatorPanel != null) spectatorPanel.SetActive(true);
        RefreshCandidates();
        SelectTarget(candidates.Count > 0 ? candidates[0] : null);
        UpdateSpectatorStatus();
    }

    private Transform SpectatorEye => poseSource != null && poseSource.TrackingRig != null
        ? poseSource.TrackingRig.centerEyeAnchor : null;

    private static float YawOf(Quaternion rotation)
    {
        Vector3 forward = rotation * Vector3.forward;
        forward.y = 0f;
        return forward.sqrMagnitude < 1e-4f ? 0f : Quaternion.LookRotation(forward).eulerAngles.y;
    }

    private Vector3 DesiredEyePosition(Vector3 headPosition)
        => headPosition + Quaternion.Euler(0f, followYaw, 0f) * new Vector3(0f, followHeight, -followDistance);

    /// <summary>Snaps behind a newly chosen target once; afterwards only the follow position moves.</summary>
    private void BeginFollow()
    {
        followInitialized = false;
        if (!IsValid(target) || !target.TryGetViewHeadPose(out Vector3 headPosition, out Quaternion headRotation)) return;
        followYaw = YawOf(headRotation);
        followPosition = DesiredEyePosition(headPosition);
        followVelocity = Vector3.zero;
        followInitialized = true;
        if (owner.IsVRPreview) return;
        var root = poseSource != null ? poseSource.RigRoot : null;
        var eye = SpectatorEye;
        if (root == null || eye == null) return;
        // One rotation at selection: turn the rig so the spectator's current gaze faces the target's heading.
        float eyeYawInRoot = YawOf(Quaternion.Inverse(root.rotation) * eye.rotation);
        root.rotation = Quaternion.Euler(0f, followYaw - eyeYawInRoot, 0f);
        // Keep the spectator's physical head movement from this moment on (leaning still moves the view).
        eyeLocalAtSelect = root.InverseTransformPoint(eye.position);
    }

    private void UpdateFollow(float deltaTime)
    {
        if (state != SpectatorState.Spectating || !IsValid(target) || !target.HasPose) return;
        if (!target.TryGetViewHeadPose(out Vector3 headPosition, out Quaternion headRotation)) return;
        if (!followInitialized) { BeginFollow(); return; }
        float rate = 1f - Mathf.Exp(-yawFollowRate * deltaTime);
        followYaw = Mathf.LerpAngle(followYaw, YawOf(headRotation), rate);
        Vector3 desired = DesiredEyePosition(headPosition);
        // Large jumps (respawn, teleport) snap instead of sliding across the map.
        if ((desired - followPosition).sqrMagnitude > 15f * 15f) { followPosition = desired; followVelocity = Vector3.zero; }
        else followPosition = Vector3.SmoothDamp(followPosition, desired, ref followVelocity, positionSmoothTime,
            Mathf.Infinity, deltaTime);
    }

    private void ApplyFollow()
    {
        if (state != SpectatorState.Spectating || !followInitialized || !IsValid(target)) return;
        if (owner.IsVRPreview)
        {
            var preview = owner.PreviewCamera;
            if (preview == null || !target.TryGetViewHeadPose(out Vector3 head, out _)) return;
            Vector3 look = head - followPosition;
            preview.transform.SetPositionAndRotation(followPosition,
                look.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(look) : preview.transform.rotation);
            return;
        }
        var root = poseSource != null ? poseSource.RigRoot : null;
        if (root == null) return;
        // Translate only: the root's rotation is left to the spectator (snap turns), never to the target.
        root.position = followPosition - root.TransformVector(eyeLocalAtSelect);
    }

    /// <summary>Right thumbstick left/right turns the spectator in fixed steps around their own eye.</summary>
    private void HandleSnapTurn()
    {
        if (owner.IsVRPreview || !followInitialized) return;
        float x = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, OVRInput.Controller.RTouch).x;
        if (Mathf.Abs(x) < 0.3f) { snapTurnHeld = false; return; }
        if (snapTurnHeld || Mathf.Abs(x) < 0.75f) return;
        snapTurnHeld = true;
        var root = poseSource != null ? poseSource.RigRoot : null;
        if (root != null) root.rotation = Quaternion.Euler(0f, Mathf.Sign(x) * snapTurnDegrees, 0f) * root.rotation;
    }

    private void Cycle(int direction)
    {
        RefreshCandidates();
        if (candidates.Count == 0) { SelectTarget(null); return; }
        int index = candidates.IndexOf(target);
        if (index < 0) index = direction > 0 ? -1 : 0;
        SelectTarget(candidates[(index + direction + candidates.Count) % candidates.Count]);
    }

    private void SelectTarget(VRNetworkAvatar next)
    {
        if (target == next) return;
        target = next;
        // Third person: the observed sheep stays visible; snap behind it on the next frame.
        followInitialized = false;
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

    private static bool IsValid(VRNetworkAvatar avatar) => avatar != null && avatar.Object != null && avatar.Object.IsValid;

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
        spectatorStatus.text = $"觀戰 {TargetLabel}　·　存活 {(world != null ? world.AliveVRPlayerCount : 0)} 人　·　{(round != null ? round.ClockText : "3:00")}\n左手 X 上一位　／　右手 A 下一位　／　右搖桿 轉向";
    }

    private void EnsureOverlay()
    {
        if (overlay != null) { overlay.gameObject.SetActive(true); return; }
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

        spectatorPanel = CreatePanel(root.transform, "Spectator Panel");
        CreateImage(spectatorPanel.transform, "Status Backing", new Vector2(1800, 260), new Vector2(0, -650),
            new Color(0f, 0f, 0f, .62f));
        spectatorStatus = CreateText(spectatorPanel.transform, "Spectator Status", "", 50, Color.white,
            new Vector2(1740, 230), new Vector2(0, -650));
        spectatorPanel.SetActive(false);

        resultPanel = CreatePanel(root.transform, "Round Result Panel");
        CreateImage(resultPanel.transform, "Result Veil", new Vector2(3000, 3000), Vector2.zero,
            new Color(0f, 0f, 0f, .85f));
        resultTitle = CreateText(resultPanel.transform, "Result Title", "YOU LOSE", 140, new Color(.64f, .015f, .025f),
            new Vector2(1200, 220), new Vector2(0, 170));
        CreateText(resultPanel.transform, "Result Action", "A  返回選單", 68, Color.white,
            new Vector2(1000, 160), new Vector2(0, -150));
        CreateText(resultPanel.transform, "Result Caption", "本局結束", 52, Color.white,
            new Vector2(900, 100), new Vector2(0, -340));
        resultPanel.SetActive(false);
    }

    private void HideResultEnvironment()
    {
        if (overlay == null || resultCamera != null) return;
        resultCamera = overlay.GetComponentInParent<Camera>();
        if (resultCamera == null) return;
        resultCameraMask = resultCamera.cullingMask;
        resultCameraClearFlags = resultCamera.clearFlags;
        resultCameraBackground = resultCamera.backgroundColor;
        foreach (var child in overlay.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 5;
        resultCamera.cullingMask = 1 << 5;
        resultCamera.clearFlags = CameraClearFlags.SolidColor;
        resultCamera.backgroundColor = Color.black;
    }

    private void RestoreResultCamera()
    {
        if (resultCamera == null) return;
        resultCamera.cullingMask = resultCameraMask;
        resultCamera.clearFlags = resultCameraClearFlags;
        resultCamera.backgroundColor = resultCameraBackground;
        resultCamera = null;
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
