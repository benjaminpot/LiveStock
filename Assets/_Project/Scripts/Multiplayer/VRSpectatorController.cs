using System.Collections.Generic;
using System.Linq;
using LiveStock.VR;
using Oculus.Interaction;
using Oculus.Interaction.Locomotion;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>Owns the eliminated VR client's death prompt and local first-person spectator camera.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(ConnectionManager))]
public sealed class VRSpectatorController : MonoBehaviour
{
    private enum SpectatorState { Playing, DeathPrompt, Spectating, Result }

    [Header("Round Result Audio")]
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
    private readonly List<Renderer> targetVisuals = new();
    private readonly List<bool> targetVisualDefaults = new();
    private readonly List<VRNetworkAvatar> candidates = new();
    private VRNetworkAvatar target;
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
    }

    public void EndSpectating()
    {
        if (state == SpectatorState.Playing) return;
        state = SpectatorState.Playing;
        if (resultAudioSource != null) resultAudioSource.Stop();
        target = null;
        waitForARelease = false;
        RestoreTargetVisuals();
        RestoreLocalInteraction();
        RestoreResultCamera();
        GetComponent<PlayerGameplay>()?.RestoreRoundResult();
        if (overlay != null) overlay.gameObject.SetActive(false);
    }

    private void OnEnable() => Application.onBeforeRender += FollowTargetHead;
    private void OnDisable()
    {
        Application.onBeforeRender -= FollowTargetHead;
        if (resultAudioSource != null) resultAudioSource.Stop();
    }
    private void OnDestroy()
    {
        RestoreTargetVisuals();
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
        if (Time.unscaledTime >= nextRefresh || !IsValid(target) || !target.HasPose)
        {
            nextRefresh = Time.unscaledTime + .25f;
            RefreshCandidates();
            if (!IsValid(target) || !target.HasPose) SelectTarget(candidates.Count > 0 ? candidates[0] : null);
        }
        UpdateSpectatorStatus();
    }

    private void LateUpdate() => FollowTargetHead();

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

    private void FollowTargetHead()
    {
        if (state != SpectatorState.Spectating || !IsValid(target) || !target.HasPose || poseSource == null) return;
        if (!target.TryGetViewHeadPose(out Vector3 headPosition, out Quaternion headRotation)) return;
        if (owner.IsVRPreview)
        {
            var preview = owner.PreviewCamera;
            if (preview != null) preview.transform.SetPositionAndRotation(headPosition, headRotation);
            return;
        }

        var root = poseSource.RigRoot;
        var eye = poseSource.TrackingRig != null ? poseSource.TrackingRig.centerEyeAnchor : null;
        if (root == null || eye == null) return;
        // Solve the root transform so the tracked center eye lands on the replicated head pose.
        Vector3 eyeLocalPosition = root.InverseTransformPoint(eye.position);
        Quaternion eyeLocalRotation = Quaternion.Inverse(root.rotation) * eye.rotation;
        Quaternion rootRotation = headRotation * Quaternion.Inverse(eyeLocalRotation);
        root.SetPositionAndRotation(headPosition - rootRotation * eyeLocalPosition, rootRotation);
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
        RestoreTargetVisuals();
        target = next;
        if (!IsValid(target)) return;
        // Only the spectator's client hides the observed sheep's head from its own camera.
        foreach (var visual in target.GetComponentsInChildren<Renderer>(true))
        {
            targetVisuals.Add(visual);
            targetVisualDefaults.Add(visual.forceRenderingOff);
            visual.forceRenderingOff = true;
        }
    }

    private void RestoreTargetVisuals()
    {
        for (int i = 0; i < targetVisuals.Count; i++)
            if (targetVisuals[i] != null) targetVisuals[i].forceRenderingOff = targetVisualDefaults[i];
        targetVisuals.Clear();
        targetVisualDefaults.Clear();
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
        spectatorStatus.text = $"觀戰 {TargetLabel}　·　存活 {(world != null ? world.AliveVRPlayerCount : 0)} 人　·　{(round != null ? round.ClockText : "3:00")}\n左手 X 上一位　／　右手 A 下一位";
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
