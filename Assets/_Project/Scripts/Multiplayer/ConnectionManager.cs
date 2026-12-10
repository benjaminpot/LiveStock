using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Fusion;
using Fusion.Photon.Realtime;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>Reads LogInMenu inputs, joins the server's Lobby and keeps one local VR rig across stages.</summary>
[DefaultExecutionOrder(-20000)]
public class ConnectionManager : MonoBehaviour
{
    [Header("LogInMenu references")]
    [SerializeField, Tooltip("LogInMenu's name field. Create it with LiveStock > Connection Test > Add Player Name Field To LogInMenu.")]
    TMP_InputField playerNameInput;
    [SerializeField] TMP_InputField roomNameInput;
    [SerializeField] TMP_InputField regionInput;
    [SerializeField] Button connectButton;
    [SerializeField] TMP_Text statusText;
    [Header("Connection defaults")]
    [SerializeField] string defaultRoomName = "LIVESTOCK-DEV";
    [SerializeField] string defaultRegion = "asia";

    [Header("Local presentation - never a network avatar")]
    [SerializeField] GameObject localVRRig;
    [SerializeField] GameObject vrEventSystem;
    [SerializeField] Canvas menuCanvas;
    [SerializeField] AudioClip buttonClickClip;
    [SerializeField] Canvas sessionCanvas;
    [SerializeField] TMP_Text sessionStatusText;
    [SerializeField] Camera desktopCamera;
    [SerializeField] GameObject[] menuWorldRoots = Array.Empty<GameObject>();
    [Header("Menu fall recovery")]
    [SerializeField, Min(0.5f), Tooltip("In the menu, the VR rig is sent back to its start point once it drops this far below it.")]
    float menuFallDepth = 3f;
    [SerializeField, Min(1f), Tooltip("In the menu, the VR rig is also sent back once it is this far (horizontal) from its start point.")]
    float menuMaxDistance = 30f;

    [SerializeField] bool desktopMode;
    [SerializeField, Tooltip("Editor/device-free VR role. Uses serialized tracking anchors without starting XR.")]
    bool vrPreviewMode;
    [SerializeField] DesktopTestPlayer desktopPlayerPrefab;
    DesktopTestPlayer desktopPlayer;
    public bool IsDesktop => desktopMode || FlowLaunchOptions.DesktopClient;
    public bool IsVRPreview => !IsDesktop && (vrPreviewMode || FlowLaunchOptions.VRPreview);
    public GameObject LocalVRRig => localVRRig;
    public bool ViewSelected { get; private set; } = true;
    public Camera PreviewCamera => desktopCamera;
    public static IReadOnlyList<ConnectionManager> Clients => instances;
    public void ConfigureDesktop(bool desktop) => desktopMode = desktop;
    static readonly List<ConnectionManager> instances = new();
    Vector3 menuRigPosition;
    Quaternion menuRigRotation;
    int shownStage;
    string gameplayFeedback;
    public void SetGameplayFeedback(string message) => gameplayFeedback = message;
    bool returning;
    bool returnToMenuAfterDrop; // Set from Fusion's shutdown callback; handled next Update, outside that callback.
    LiveStock.VR.VRRecenterController recenter;
    int desktopWorldMask;
    readonly Dictionary<UnityEngine.Behaviour, bool> viewStates = new();
    Vector3 menuCameraPosition;
    Quaternion menuCameraRotation;
    NetworkSessionController session;
    public NetworkRunner Runner => session != null ? session.Runner : null;
    public bool IsBusy { get; private set; }
    public bool IsConnected => Runner != null && Runner.IsRunning && Runner.IsClient && Runner.IsConnectedToServer;
    public string Status { get; private set; } = "Ready to connect.";
    // Editor tests may delay this acknowledgement to exercise the server's loaded-player gate.
    [NonSerialized] public float ReadyReportDelaySeconds;
    public LobbySessionState State => LobbySessionState.For(Runner);
    /// <summary>The sanitized name sent with the last connection attempt.</summary>
    public string PlayerName { get; private set; } = string.Empty;
    /// <summary>The camera this peer renders with, used to face other players' name tags.</summary>
    public Camera ViewCamera
    {
        get
        {
            if (IsDesktop || IsVRPreview) return desktopCamera;
            if (localVRRig == null) return null;
            foreach (var camera in localVRRig.GetComponentsInChildren<Camera>())
                if (camera.isActiveAndEnabled && camera.stereoTargetEye != StereoTargetEyeMask.None) return camera;
            return null;
        }
    }
    public static ConnectionManager For(NetworkRunner runner) => instances.FirstOrDefault(c => c != null && c.Runner == runner);

    void Awake()
    {
        instances.Add(this);
        Application.runInBackground = true;
        SetupPlayerNameInput();
        // Reparent only explicitly assigned local objects. Never steal another Runner's rig.
        if (localVRRig != null)
        {
            // RuntimeInitialize callbacks run at startup, not on every return to the menu.
            if (IsDesktop || IsVRPreview) localVRRig.SetActive(false);
            menuRigPosition = localVRRig.transform.position;
            menuRigRotation = localVRRig.transform.rotation;
            localVRRig.transform.SetParent(transform, true);
        }
        if (vrEventSystem != null) vrEventSystem.transform.SetParent(transform, true);
        if (menuCanvas != null) menuCanvas.transform.SetParent(transform, true);
        if (sessionCanvas != null) { sessionCanvas.transform.SetParent(transform, true); sessionCanvas.gameObject.SetActive(false); }
        // Keep this scene's offline environment available when returning from a network scene.
        foreach (var root in menuWorldRoots) if (root != null) root.transform.SetParent(transform, true);
        if (IsDesktop && desktopPlayerPrefab != null)
        {
            if (desktopCamera != null) desktopCamera.gameObject.SetActive(false);
            desktopPlayer = Instantiate(desktopPlayerPrefab, transform);
            desktopPlayer.Initialize(this);
            desktopCamera = desktopPlayer.ViewCamera;
        }
        if (desktopCamera != null)
        {
            desktopWorldMask = desktopCamera.cullingMask;
            if (desktopPlayer == null) desktopCamera.transform.SetParent(transform, true);
            desktopCamera.targetDisplay = 0;
            // The fallback camera is for desktop test runs without a headset.
            desktopCamera.gameObject.SetActive(IsDesktop || IsVRPreview);
            desktopCamera.enabled = IsDesktop || IsVRPreview;
            // The scene's preview listener may be disabled; desktop mode owns exactly one listener.
            var listener = desktopCamera.GetComponent<AudioListener>();
            if (listener == null && (IsDesktop || IsVRPreview)) listener = desktopCamera.gameObject.AddComponent<AudioListener>();
            if (listener != null) listener.enabled = IsDesktop || IsVRPreview;
            if (IsDesktop)
            {
                desktopCamera.clearFlags = CameraClearFlags.SolidColor;
                desktopCamera.backgroundColor = new Color(.04f, .06f, .09f);
                desktopCamera.cullingMask = 0;

            }
        }
        if (IsDesktop && menuCanvas != null)
        {
            // A mouse-operated test uses its own scoped input module; the server has a separate UI root.
            if (vrEventSystem != null) vrEventSystem.SetActive(false);
            foreach (var canvas in new[] { menuCanvas, sessionCanvas })
                if (canvas != null)
                {
                    foreach (var pointable in canvas.GetComponents<Oculus.Interaction.PointableCanvas>()) pointable.enabled = false;
                    foreach (var ray in canvas.GetComponents<Oculus.Interaction.RayInteractable>()) ray.enabled = false;
                }
            foreach (var overlay in menuCanvas.GetComponents<OVROverlayCanvas>()) overlay.enabled = false;
            menuCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            menuCanvas.transform.localScale = Vector3.one;
            var menuScaler = menuCanvas.GetComponent<CanvasScaler>();
            if (menuScaler != null) { menuScaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize; menuScaler.referenceResolution = new Vector2(1280, 720); }
            // Keep the mouse-operated menu clear of the server panel at the top left.
            foreach (Transform child in menuCanvas.transform)
                if (child is RectTransform rect) rect.anchoredPosition += new Vector2(200, 0);
            if (sessionCanvas != null)
            {
                sessionCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
                sessionCanvas.transform.localScale = Vector3.one;
                var scaler = sessionCanvas.GetComponent<CanvasScaler>() ?? sessionCanvas.gameObject.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1280, 720);
                if (sessionStatusText != null) { sessionStatusText.rectTransform.anchoredPosition = new Vector2(-390, 270); sessionStatusText.rectTransform.sizeDelta = new Vector2(440, 110); sessionStatusText.fontSize = 20; sessionStatusText.alignment = TextAlignmentOptions.TopLeft; }
                var background = sessionCanvas.transform.Find("Background") as RectTransform;
                if (background != null) { background.anchoredPosition = new Vector2(-390, 235); background.sizeDelta = new Vector2(480, 210); }
                foreach (var button in sessionCanvas.GetComponentsInChildren<Button>(true))
                    { var rect = button.GetComponent<RectTransform>(); rect.anchoredPosition = new Vector2(-390, 160); rect.sizeDelta = new Vector2(240, 44); }
            }
            var input = new GameObject("Desktop Client Input", typeof(UnityEngine.InputSystem.UI.MultiplayerEventSystem),
                typeof(UnityEngine.InputSystem.UI.InputSystemUIInputModule));
            input.transform.SetParent(transform, false);
            input.GetComponent<UnityEngine.InputSystem.UI.MultiplayerEventSystem>().playerRoot = gameObject;
            input.GetComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>().AssignDefaultActions();
        }
        if (IsVRPreview && desktopCamera != null && menuCanvas != null)
        {
            // Device-free observation keeps the original world-space VR menu and its scene.
            desktopCamera.transform.position = localVRRig.transform.position + Vector3.up * 1.65f;
            desktopCamera.transform.LookAt(menuCanvas.transform.position);
            desktopCamera.stereoTargetEye = StereoTargetEyeMask.None;
            var data = desktopCamera.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
            if (data != null) data.allowXRRendering = false;
        }
        if (desktopCamera != null)
        {
            menuCameraPosition = desktopCamera.transform.position;
            menuCameraRotation = desktopCamera.transform.rotation;
        }
        DontDestroyOnLoad(gameObject);
        if (localVRRig != null && !IsDesktop)
        {
            // A recenter moves the tracked head relative to the rig; in the menu put the player back on the start point.
            recenter = localVRRig.GetComponentInChildren<LiveStock.VR.VRRecenterController>(true);
            if (recenter != null) recenter.Recentered += OnRecentered;
        }
        if (!IsDesktop) GetComponent<VRClientPoseSource>()?.Initialize(this);
        if (ConnectionTestViews.Instance != null) ConnectionTestViews.Instance.Select(this);
    }

    void OnRecentered()
    {
        if (InMenu) ResetMenuRig("recentered");
    }

    /// <summary>True while this VR client stands in the offline menu world (not joining, in or leaving a session).</summary>
    bool InMenu => !IsDesktop && localVRRig != null && localVRRig.activeInHierarchy && !IsConnected && !IsBusy
        && !returning && shownStage == 0 && (menuCanvas == null || menuCanvas.gameObject.activeInHierarchy);

    /// <summary>
    /// Puts the VR rig back on the menu start point, facing the menu. It goes through the locomotor as a
    /// teleport: moving the rig transform alone leaves the locomotor's character capsule behind, which then
    /// drags the player back toward (or off the edge at) its old spot.
    /// </summary>
    void ResetMenuRig(string reason)
    {
        if (localVRRig == null) return;
        Vector3 feet = MenuFeet();
        var locomotion = localVRRig.GetComponent<LiveStock.VR.SheepArmSwingLocomotion>();
        if (locomotion != null) locomotion.TeleportTo(feet, menuRigRotation);
        else localVRRig.transform.SetPositionAndRotation(menuRigPosition, menuRigRotation);
        if (reason != null) Debug.Log($"[ConnectionManager] Menu rig reset ({reason}).", this);
    }

    /// <summary>Ground right under the menu start point, ignoring every client's rig.</summary>
    Vector3 MenuFeet()
    {
        var hits = Physics.RaycastAll(menuRigPosition + Vector3.up * 2f, Vector3.down, 12f, ~0, QueryTriggerInteraction.Ignore);
        float nearest = float.PositiveInfinity;
        Vector3 feet = menuRigPosition;
        foreach (var hit in hits)
        {
            if (hit.collider.GetComponentInParent<ConnectionManager>() != null || hit.distance >= nearest) continue;
            nearest = hit.distance;
            feet = hit.point;
        }
        return feet;
    }

    /// <summary>Safety net: a player who falls off (or walks out of) the menu world is sent back automatically.</summary>
    void RecoverFallenMenuRig()
    {
        if (!InMenu) return;
        Vector3 position = localVRRig.transform.position;
        Vector3 offset = position - menuRigPosition;
        offset.y = 0f;
        if (position.y < menuRigPosition.y - menuFallDepth) ResetMenuRig("fell out of the world");
        else if (offset.magnitude > menuMaxDistance) ResetMenuRig("left the menu area");
    }

    System.Collections.IEnumerator ResetMenuRigAfterStartup()
    {
        // Let the locomotor and tracking settle for a frame so they do not undo the placement.
        yield return null;
        if (InMenu) ResetMenuRig(null);
    }

    void Start()
    {
        if (!IsDesktop && localVRRig != null) StartCoroutine(ResetMenuRigAfterStartup());
        if (buttonClickClip == null) return;
        var audio = gameObject.AddComponent<AudioSource>();
        audio.playOnAwake = false;
        foreach (var button in GetComponentsInChildren<Button>(true))
            button.onClick.AddListener(() => audio.PlayOneShot(buttonClickClip));
    }
    /// <summary>Routes rendering and input to the peer selected with F2.</summary>
    public void SetViewSelected(bool selected)
    {
        if (ViewSelected == selected) return;
        ViewSelected = selected;
        // The unselected VR rig still simulates locomotion, so its menu floor must keep colliding.
        foreach (var root in menuWorldRoots) if (root != null)
        {
            root.SetActive(shownStage == 0);
            foreach (var visual in root.GetComponentsInChildren<Renderer>(true)) visual.forceRenderingOff = !selected;
        }
        if (desktopPlayer != null)
            foreach (var visual in desktopPlayer.GetComponentsInChildren<Renderer>(true)) visual.enabled = selected;
        // Keep the local rig tracking while preventing its model from appearing in another peer's camera.
        if (localVRRig != null)
            foreach (var visual in localVRRig.GetComponentsInChildren<Renderer>(true)) visual.forceRenderingOff = !selected;
        // Preserve each camera's SDK/authored state. Enabling every eye and fallback camera breaks VR rendering.
        if (!selected)
        {
            viewStates.Clear();
            foreach (var component in GetComponentsInChildren<UnityEngine.Behaviour>(true))
                if (component is Canvas || component is Camera || component is AudioListener || component is Light
                    || component is UnityEngine.EventSystems.EventSystem)
                {
                    viewStates[component] = component.enabled;
                    component.enabled = false;
                }
        }
        else
            foreach (var pair in viewStates) if (pair.Key != null) pair.Key.enabled = pair.Value;
        if (Runner != null && Runner.IsRunning) Runner.SetVisible(selected);
    }
    void OnDestroy()
    {
        instances.Remove(this);
        if (recenter != null) recenter.Recentered -= OnRecentered;
    }

    [ContextMenu("Connect to server")]
    public async void Connect()
    {
        string room = roomNameInput != null ? roomNameInput.text : defaultRoomName;
        string region = regionInput != null ? regionInput.text : defaultRegion;
        await ConnectAsync(room, region, playerNameInput != null ? playerNameInput.text : null);
    }

    /// <summary>Restores the last name used on this device into LogInMenu's name field.</summary>
    void SetupPlayerNameInput()
    {
        // On Quest, selecting a field with the ray opens the Meta system keyboard overlay
        // (OculusProjectConfig > Requires System Keyboard). Editor/desktop runs type on the physical keyboard.
        foreach (var field in new[] { playerNameInput, roomNameInput, regionInput })
            if (field != null) { field.shouldHideSoftKeyboard = false; field.shouldHideMobileInput = true; }
        if (playerNameInput == null) return;
        playerNameInput.characterLimit = 0; // Sanitize counts visible characters; TMP's limit counts UTF-16 units.
        playerNameInput.lineType = TMP_InputField.LineType.SingleLine;
        playerNameInput.contentType = TMP_InputField.ContentType.Standard;
        playerNameInput.text = PlayerDisplayName.LoadSaved();
        playerNameInput.onEndEdit.AddListener(value => playerNameInput.SetTextWithoutNotify(PlayerDisplayName.Sanitize(value)));
        // Room names are ASCII, but player names may be Chinese: use the runtime CJK font.
        var font = VRGameplayFont.Asset;
        if (font != null)
            foreach (var text in playerNameInput.GetComponentsInChildren<TMP_Text>(true)) text.font = font;
    }

    /// <summary>Joins an existing room; this never falls back to creating a room or offline mode.</summary>
    public async Task<bool> ConnectAsync(string room, string region, string playerName = null)
    {
        if (!Application.isPlaying) { SetStatus("Enter Play Mode before connecting."); return false; }
        if (IsBusy || IsConnected) return false;
        room = room?.Trim(); region = region?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(room)) { SetStatus("Please enter a room name."); return false; }
        if (string.IsNullOrWhiteSpace(PhotonAppSettings.Global.AppSettings.AppIdFusion))
        { SetStatus("Set App Id Fusion in Fusion > Realtime Settings first."); return false; }
        int index = SceneUtility.GetBuildIndexByScenePath(NetworkSceneSettings.Current.LobbyScene);
        if (index < 0) { SetStatus("Enable the Lobby scene in the build Scene List."); return false; }
        if (!IsDesktop && ConnectionTestViews.Instance != null) ConnectionTestViews.Instance.Select(this);
        PlayerName = PlayerDisplayName.Sanitize(playerName);
        if (string.IsNullOrEmpty(PlayerName)) PlayerName = PlayerDisplayName.RandomDefault();
        if (playerNameInput != null)
        {
            playerNameInput.SetTextWithoutNotify(PlayerName);
            PlayerDisplayName.Save(PlayerName);
        }
        IsBusy = true;
        NetworkSessionController connecting = null;
        try
        {
            SetStatus($"Connecting to {room}...");
            connecting = NetworkSessionController.Create(name + " Runner");
            session = connecting;
            connecting.BindClient(this);
            connecting.Stopped += (stopped, reason) =>
            {
                if (session == stopped)
                {
                    session = null;
                    SetStatus("Disconnected: " + reason);
                    // Dropped by the server (kicked at Back to Lobby, server closed, network lost) rather than by
                    // our own Disconnect/Return to Menu: go back to the Menu instead of staying in the old scene.
                    if (!IsBusy && !returning) returnToMenuAfterDrop = true;
                }
            };
            var result = await connecting.StartAsync(GameMode.Client, room, region, index,
                connectionToken: PlayerDisplayName.ToToken(PlayerName, LiveStock.Skins.SheepSkinChoice.Current));
            if (!result.Ok || !IsConnected)
            {
                await connecting.ShutdownAsync();
                SetStatus("Connection failed: " + result.ShutdownReason);
                if (session == connecting) session = null;
                if (connecting != null) Destroy(connecting.gameObject);
                return false;
            }
            // Only the visible VR/desktop operator client renders its copy of the world.
            if (Runner.Config.PeerMode == NetworkProjectConfig.PeerModes.Multiple) Runner.SetVisible(ViewSelected);
            SetStatus($"Connected: {Runner.SessionInfo.Name}. Loading Lobby...");
            return true;
        }
        catch (Exception exception)
        {
            Debug.LogException(exception, this);
            if (connecting != null) await connecting.ShutdownAsync();
            if (session == connecting) session = null;
            if (connecting != null) Destroy(connecting.gameObject);
            SetStatus("Connection failed: " + exception.Message);
            return false;
        }
        finally { IsBusy = false; }
    }

    public async void Disconnect() => await DisconnectAsync();
    public async Task DisconnectAsync()
    {
        if (IsBusy || Runner == null) return;
        IsBusy = true;
        try
        {
            await session.ShutdownAsync();
            GetComponent<PlayerGameplay>()?.ResetEliminated();
            GetComponent<VRSpectatorController>()?.EndSpectating();
            SetStatus("Disconnected. Return to Menu to join again.");
        }
        finally { IsBusy = false; }
    }

    /// <summary>Returns to the existing local menu in Multi-Peer, or reloads it in a standalone client.</summary>
    public async void ReturnToMenu()
    {
        if (IsBusy || returning) return;
        returning = true;
        await DisconnectAsync();
        GetComponent<VRSpectatorController>()?.EndSpectating();
        GetComponent<PlayerGameplay>()?.ResetEliminated();
        if (NetworkProjectConfig.Global.PeerMode == NetworkProjectConfig.PeerModes.Multiple)
        {
            shownStage = 0;
            foreach (var root in menuWorldRoots) if (root != null) root.SetActive(true);
            ResetMenuRig(null);
            if (menuCanvas != null) menuCanvas.gameObject.SetActive(true);
            if (sessionCanvas != null) sessionCanvas.gameObject.SetActive(false);
            if (desktopCamera != null && (IsDesktop || IsVRPreview))
            {
                desktopCamera.cullingMask = IsDesktop ? 0 : desktopWorldMask;
                desktopCamera.transform.SetPositionAndRotation(menuCameraPosition, menuCameraRotation);
            }
            returning = false;
            SetStatus("Ready to connect.");
        }
        else
        {
            Destroy(gameObject); // Destroy the preserved rig/UI before a fresh menu creates replacements.
            await Task.Yield(); // Let the old rig's OnDestroy clear headset SDK singletons first.
            SceneManager.LoadScene(NetworkSceneSettings.Current.MenuScene);
        }
    }

    void Update()
    {
        if (returnToMenuAfterDrop && !IsBusy)
        {
            returnToMenuAfterDrop = false;
            if (!returning) ReturnToMenu();
            if (this == null) return;
        }
        RecoverFallenMenuRig();
        var state = IsConnected ? State : null;
        var marker = IsConnected && !Runner.IsSceneManagerBusy ? FlowSceneMarker.For(Runner) : null;
        // Wait until the Server's spawn slot replicates so rig and avatar agree (random point or line place).
        int spawnSlot = -1;
        bool waitingForSpawnSlot = false;
        if (marker != null && marker.Stage != shownStage && !IsDesktop)
        {
            var world = NetworkWorld.For(Runner);
            spawnSlot = world != null ? world.SpawnSlotFor(Runner.LocalPlayer) : -1;
            waitingForSpawnSlot = spawnSlot < 0;
        }
        if (marker != null && marker.Stage != shownStage && !waitingForSpawnSlot)
        {
            shownStage = marker.Stage;
            if (localVRRig != null)
                localVRRig.GetComponent<LiveStock.VR.SheepArmSwingLocomotion>()?.ClearDestination();
            foreach (var root in menuWorldRoots) if (root != null) root.SetActive(false);
            if (menuCanvas != null) menuCanvas.gameObject.SetActive(false);
            if (sessionCanvas != null) sessionCanvas.gameObject.SetActive(true);
            var spawn = marker.VRSpawnPoint;
            if (spawn != null)
            {
                Vector3 playerSpawn = spawn.position;
                Quaternion spawnRotation = spawn.rotation;
                if (!IsDesktop) marker.GetVRSpawnPose(Runner.LocalPlayer.PlayerId, spawnSlot, out playerSpawn, out spawnRotation);
                if (localVRRig != null) localVRRig.transform.SetPositionAndRotation(playerSpawn, spawnRotation);
                if (desktopCamera != null && desktopCamera.gameObject.activeSelf)
                {
                    if (desktopPlayer != null) desktopPlayer.Warp(spawn);
                    else desktopCamera.transform.SetPositionAndRotation(playerSpawn + Vector3.up * 1.65f, spawnRotation);
                    desktopCamera.cullingMask = desktopWorldMask;
                }
                if (sessionCanvas != null)
                    sessionCanvas.transform.SetPositionAndRotation(playerSpawn + spawnRotation * new Vector3(0, 1.5f, 2), spawnRotation);
            }
        }
        if (state != null)
            Status = $"{state.Phase} | Players: {state.PlayerCount} | Loaded: {state.LoadedPlayers}/{state.PlayerCount}"
                + (state.Phase == LobbySessionState.SessionPhase.Lobby ? "\nWaiting for the server to start." : "");
        if (state != null && !IsDesktop && !IsVRPreview)
        {
            var source = GetComponent<VRClientPoseSource>();
            if (source != null && !source.TrackingAvailable) Status += "\nWaiting for VR tracking.";
        }
        string viewLabel = ConnectionTestViews.Instance != null ? name + " | F2 next view\n" : "";
        if (statusText != null) statusText.text = viewLabel + Status;
        if (sessionStatusText != null) sessionStatusText.text = viewLabel + Status
            + (IsDesktop && IsConnected ? "\n" + gameplayFeedback : "")
            + (IsDesktop && IsConnected ? "\nPC: WASD move | RMB look | Q/E down/up | Shift fast" : "");
        bool canEdit = !IsBusy && !IsConnected;
        if (connectButton != null) connectButton.interactable = canEdit;
        if (roomNameInput != null) roomNameInput.interactable = canEdit;
        if (regionInput != null) regionInput.interactable = canEdit;
    }
    void LateUpdate()
    {
        // The preview camera follows the same anchor hierarchy sampled by the VR pose sender.
        if (!IsVRPreview || !IsConnected || desktopCamera == null) return;
        var source = GetComponent<VRClientPoseSource>();
        if (source != null && source.HeadAnchor != null)
            desktopCamera.transform.SetPositionAndRotation(source.HeadAnchor.position, source.HeadAnchor.rotation);
    }
    void SetStatus(string message) { Status = message; Debug.Log("[ConnectionManager] " + message, this); }
}
