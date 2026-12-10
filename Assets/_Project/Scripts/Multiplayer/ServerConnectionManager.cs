using System;
using System.Threading.Tasks;
using Fusion;
using Fusion.Photon.Realtime;
using LiveStock.Config;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

/// <summary>Starts a dedicated server and exposes separate map-loading and gameplay-start operations.</summary>
public sealed class ServerConnectionManager : MonoBehaviour
{
    public const string SceneFolder = "Assets/_Project/Scenes/_flow test/";
    [SerializeField] string roomName = "LIVESTOCK-DEV";
    [SerializeField] string region = "asia";
    [SerializeField, Range(1, 16)] int playerLimit = 4;
    [SerializeField] NetworkObject sessionStatePrefab;
    [SerializeField] TMP_Text roomText, statusText, playerCountText;
    [SerializeField] UnityEngine.UI.Button startGameButton;
    [SerializeField, Tooltip("Loads and positions players without starting NPC simulation.")]
    UnityEngine.UI.Button loadMapButton;
    [SerializeField] bool startOnPlay = true;

    NetworkSessionController session;
    TMP_Text primaryActionLabel;
    public NetworkRunner Runner => session != null ? session.Runner : null;
    public bool IsBusy { get; private set; }
    public string Status { get; private set; } = "Server not started.";
    public LobbySessionState State => LobbySessionState.For(Runner);
    public string RoomName { get => roomName; set => roomName = value; }
    public string Region { get => region; set => region = value; }

    void Awake()
    {
        DontDestroyOnLoad(transform.root.gameObject);
        Application.runInBackground = true;
        if (startGameButton != null) primaryActionLabel = startGameButton.GetComponentInChildren<TMP_Text>();
        CreateAdminButton();
        ApplyCommandLineOverrides();
    }

    /// <summary>
    /// Adds a "Player Admin" button under the round controls by cloning Load MainGame's style.
    /// The server UI is never streamed (CCTV sends camera textures), so this stays operator-only.
    /// </summary>
    void CreateAdminButton()
    {
        var template = loadMapButton != null ? loadMapButton : startGameButton;
        var below = startGameButton != null ? startGameButton : loadMapButton;
        if (template == null || below == null) return;
        var button = Instantiate(template, below.transform.parent);
        button.name = "PlayerAdminButton";
        button.onClick = new UnityEngine.UI.Button.ButtonClickedEvent(); // drop the cloned Load MainGame listener
        button.onClick.AddListener(LiveStock.Multiplayer.ServerAdminPanel.Toggle);
        button.interactable = true;
        var label = button.GetComponentInChildren<TMP_Text>();
        if (label != null) label.text = "Player Admin (F9)";
        button.transform.SetSiblingIndex(below.transform.GetSiblingIndex() + 1);
        if (button.transform.parent.GetComponent<UnityEngine.UI.LayoutGroup>() != null) return;

        // ServerPanel has no layout group: place it one row below and grow the panel (top-left pivot) to fit.
        var rect = (RectTransform)button.transform;
        var belowRect = (RectTransform)below.transform;
        float step = loadMapButton != null && startGameButton != null
            ? Mathf.Abs(((RectTransform)startGameButton.transform).anchoredPosition.y
                - ((RectTransform)loadMapButton.transform).anchoredPosition.y)
            : belowRect.rect.height + 8f;
        rect.anchorMin = belowRect.anchorMin;
        rect.anchorMax = belowRect.anchorMax;
        rect.pivot = belowRect.pivot;
        rect.sizeDelta = belowRect.sizeDelta;
        rect.anchoredPosition = belowRect.anchoredPosition + Vector2.down * step;
        if (button.transform.parent is not RectTransform panel) return;
        panel.sizeDelta += new Vector2(0f, step);
        // Growing a top-pivoted panel drags children anchored at height fraction a down by (1-a)*step; undo that.
        foreach (Transform child in panel)
            if (child is RectTransform c && Mathf.Approximately(c.anchorMin.y, c.anchorMax.y))
                c.anchoredPosition += Vector2.up * (1f - c.anchorMin.y) * step;
    }

    /// <summary>server_config.yml overrides the scene values; "-room NAME" and "-region CODE" on the command line win over both.</summary>
    void ApplyCommandLineOverrides()
    {
        roomName = ServerConfig.String(ServerConfigKeys.ServerRoom, roomName).Trim();
        region = ServerConfig.String(ServerConfigKeys.ServerRegion, region).Trim().ToLowerInvariant();
        playerLimit = ServerConfig.Int(ServerConfigKeys.ServerPlayerLimit, playerLimit, 1, 16);
        string room = ReadArg("-room"), reg = ReadArg("-region");
        if (!string.IsNullOrWhiteSpace(room)) roomName = room.Trim();
        if (!string.IsNullOrWhiteSpace(reg)) region = reg.Trim().ToLowerInvariant();
        if (room != null || reg != null)
            Debug.Log($"[ServerConnectionManager] Command line: room={roomName}, region={region}", this);
    }

    static string ReadArg(string name)
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }
    async void Start() { if (startOnPlay) await StartServerAsync(); }

    /// <summary>Creates a fresh Server Runner; the room exists only after StartGame succeeds.</summary>
    public async Task<bool> StartServerAsync()
    {
        if (!Application.isPlaying) { Status = "Enter Play Mode before starting the server."; return false; }
        if (IsBusy || (Runner != null && Runner.IsRunning)) return false;
        int lobbyIndex = SceneUtility.GetBuildIndexByScenePath(NetworkSceneSettings.Current.LobbyScene);
        if (lobbyIndex < 0 || sessionStatePrefab == null || string.IsNullOrWhiteSpace(roomName)
            || string.IsNullOrWhiteSpace(PhotonAppSettings.Global.AppSettings.AppIdFusion))
        { Status = "Check Fusion App ID, room name, Lobby scene and session-state prefab."; return false; }
        IsBusy = true;
        NetworkSessionController starting = null;
        try
        {
            Status = "Opening Lobby...";
            starting = NetworkSessionController.Create("Lobby Server Runner");
            session = starting;
            starting.Stopped += (stopped, reason) =>
            {
                if (session == stopped)
                {
                    session = null;
                    Status = "Server stopped: " + reason;
                }
            };
            var result = await starting.StartAsync(GameMode.Server, roomName, region, lobbyIndex, playerLimit);
            if (!result.Ok) throw new InvalidOperationException(result.ShutdownReason.ToString());
            // Fusion's persistence flag applies on all replicas, not just the server instance.
            await Runner.SpawnAsync(sessionStatePrefab, flags: NetworkSpawnFlags.DontDestroyOnLoad);
            if (Runner.Config.PeerMode == NetworkProjectConfig.PeerModes.Multiple) Runner.SetVisible(false);
            // Hunters get their link now and wait on the viewer page until MainGame's CCTV host joins.
            LiveStock.Streaming.ViewerLinks.AnnounceForSession(Runner.SessionInfo.Name);
            Status = "Lobby open. Waiting for players.";
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogException(ex, this);
            if (starting != null) await starting.ShutdownAsync();
            if (session == starting) session = null;
            if (starting != null) Destroy(starting.gameObject);
            Status = "Server failed: " + ex.Message;
            return false;
        }
        finally { IsBusy = false; }
    }

    /// <summary>Only the authoritative server may close the room and load the game scene.</summary>
    public void LoadMainGame()
    {
        var state = State;
        if (IsBusy || Runner == null || !Runner.IsServer || state == null || !state.CanLoadMap) return;
        int index = SceneUtility.GetBuildIndexByScenePath(NetworkSceneSettings.Current.MainGameScene);
        if (index < 0) { Status = "Enable MainGame in the build scene list."; return; }
        state.Phase = LobbySessionState.SessionPhase.LoadingMainGame;
        Runner.SessionInfo.IsOpen = false;
        Status = "Loading MainGame...";
        Runner.LoadScene(SceneRef.FromIndex(index), LoadSceneMode.Single);
    }

    /// <summary>
    /// After a round ends, kicks every connected player back to their own Menu, then reopens the same room
    /// in a fresh Lobby. Players join again from their Menu; nobody is left behind in the old MainGame.
    /// </summary>
    [ContextMenu("Return to Lobby")]
    public void ReturnToLobby()
    {
        var state = State;
        if (IsBusy || Runner == null || !Runner.IsServer || state == null || !state.CanReturnToLobby) return;
        int index = SceneUtility.GetBuildIndexByScenePath(NetworkSceneSettings.Current.LobbyScene);
        if (index < 0) { Status = "Enable the Lobby scene in the build scene list."; return; }
        // Clients return to their Menu when the server drops them (ConnectionManager's Stopped handler).
        var players = new System.Collections.Generic.List<PlayerRef>(Runner.ActivePlayers);
        foreach (var player in players) Runner.Disconnect(player);
        if (players.Count > 0)
            Debug.Log($"[ServerConnectionManager] Back to Lobby: kicked {players.Count} player(s) to their Menu.", this);
        // Edits to server_config.yml apply from the next round (room, region and tick rate need a restart).
        ServerConfig.Reload();
        if (!state.ResetToLobby()) return;
        // Everyone rejoins the reopened room from their Menu for the next round.
        Runner.SessionInfo.IsOpen = true;
        Status = "Returning to Lobby...";
        Runner.LoadScene(SceneRef.FromIndex(index), LoadSceneMode.Single);
    }

    /// <summary>Starts gameplay only after all connected players finish map loading.</summary>
    public void StartGame()
    {
        var state = State;
        if (IsBusy || state == null) return;
        state.TryStartRound();
    }

    public void HandlePrimaryAction()
    {
        var state = State;
        if (IsBusy || state == null || Runner == null || !Runner.IsServer) return;
        if (state.Phase == LobbySessionState.SessionPhase.Running)
        {
            var world = state.World;
            if (world != null && world.CctvSource != null) world.CctvSource.TryLaunchAudienceVote(world);
        }
        else if (state.Phase == LobbySessionState.SessionPhase.Ended) ReturnToLobby();
        else StartGame();
    }

    public async void StopServer() => await StopServerAsync();
    public async Task StopServerAsync()
    {
        if (IsBusy || Runner == null) return;
        IsBusy = true;
        try { await session.ShutdownAsync(); }
        finally { IsBusy = false; }
    }

    void Update()
    {
        var state = State;
        if (state != null)
            Status = state.Phase == LobbySessionState.SessionPhase.Lobby ? "Lobby - ready to load map."
                : state.Phase == LobbySessionState.SessionPhase.LoadingMainGame ? "Loading MainGame..."
                : state.Phase == LobbySessionState.SessionPhase.AwaitingStart ? "Map ready. Waiting for Start Game."
                : state.Phase == LobbySessionState.SessionPhase.Ended
                    ? (state.Winner == LobbySessionState.RoundWinner.VRPlayers ? "Round ended. VR players win." : "Round ended. Hunters win.")
                        + "\nPress Back to Lobby for a new round."
                : $"Game running. {state.ClockText}";
        string hunterUrl = LiveStock.Streaming.ViewerLinks.LastHunterUrl;
        var keyboard = Keyboard.current;
        if (hunterUrl != null && keyboard != null && keyboard.f8Key.wasPressedThisFrame)
        {
            GUIUtility.systemCopyBuffer = hunterUrl;
            Debug.Log("[ServerConnectionManager] Hunter link copied to clipboard.", this);
        }
        if (roomText != null) roomText.text = $"Room: {roomName} | Region: {region}"
            + (hunterUrl != null ? $"\nHunter link (F8 to copy): {hunterUrl}" : "");
        if (statusText != null) statusText.text = Status;
        if (playerCountText != null) playerCountText.text = state == null ? "Connected players: 0"
            : $"Connected players: {state.PlayerCount} | Loaded: {state.LoadedPlayers}/{state.PlayerCount}"
                + (state.World != null ? $" | Avatars: {state.World.AvatarCount} | VR alive: {state.World.AliveVRPlayerCount}" : "");
        if (loadMapButton != null) loadMapButton.interactable = !IsBusy && state != null && state.CanLoadMap;
        bool running = state != null && state.Phase == LobbySessionState.SessionPhase.Running;
        bool ended = state != null && state.Phase == LobbySessionState.SessionPhase.Ended;
        if (startGameButton != null)
        {
            var cctv = running ? state.World?.CctvSource : null;
            startGameButton.interactable = !IsBusy && (running ? cctv != null && cctv.CanLaunchAudienceVote
                : ended ? state.CanReturnToLobby
                : state != null && state.CanStart);
        }
        if (primaryActionLabel != null)
        {
            string label = running ? "Launch Vote" : ended ? "Back to Lobby" : "Start Game";
            if (primaryActionLabel.text != label) primaryActionLabel.text = label;
        }
    }
}
