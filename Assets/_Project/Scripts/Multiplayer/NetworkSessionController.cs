using System;
using System.Threading.Tasks;
using Fusion;
using Fusion.Photon.Realtime;
using LiveStock.Config;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>Owns one Runner's startup, shutdown and scene callbacks for either local role.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkRunner), typeof(NetworkSceneManagerDefault), typeof(NetworkEvents))]
public sealed class NetworkSessionController : MonoBehaviour
{
    public NetworkRunner Runner { get; private set; }
    public event Action<NetworkSessionController, ShutdownReason> Stopped;
    Task shutdown;
    NetworkInputSource inputSource;

    /// <summary>Attaches this Client's local input cache before starting its Runner.</summary>
    public void BindClient(ConnectionManager client)
    {
        // Meta locomotion uses static Physics queries, so only the local VR peer shares the default 3D scene.
        GetComponent<NetworkSceneManagerDefault>().UseDefaultPhysicsScene = !client.IsDesktop;
        inputSource = gameObject.AddComponent<NetworkInputSource>();
        inputSource.Initialize(client);
    }

    /// <summary>Creates a persistent peer. Each Client and Server gets its own controller.</summary>
    public static NetworkSessionController Create(string label)
    {
        var controller = new GameObject(label).AddComponent<NetworkSessionController>();
        DontDestroyOnLoad(controller.gameObject);
        return controller;
    }

    void Awake()
    {
        Runner = GetComponent<NetworkRunner>();
        // Fusion removes this helper in Single mode, so it cannot be a required component.
        if (NetworkProjectConfig.Global.PeerMode == NetworkProjectConfig.PeerModes.Multiple)
            gameObject.AddComponent<RunnerEnableVisibility>();
        var manager = GetComponent<NetworkSceneManagerDefault>();
        manager.IsSceneTakeOverEnabled = false;
        var events = GetComponent<NetworkEvents>();
        events.OnInput ??= new NetworkEvents.InputEvent();
        events.OnInput.AddListener((runner, input) => input.Set(inputSource != null ? inputSource.Current : default));
        events.OnDisconnectedFromServer ??= new NetworkEvents.DisconnectFromServerEvent();
        events.OnDisconnectedFromServer.AddListener((runner, reason) => { _ = ShutdownAsync(); });
        events.OnShutdown ??= new NetworkEvents.ShutdownEvent();
        events.OnShutdown.AddListener((runner, reason) =>
        {
            Stopped?.Invoke(this, reason);
            Destroy(gameObject);
        });
        events.PlayerLeft ??= new NetworkEvents.PlayerEvent();
        events.PlayerLeft.AddListener((runner, player) =>
        {
            if (runner.IsServer) NetworkWorld.For(runner)?.RemovePlayer(player);
        });
        events.OnSceneLoadStart ??= new NetworkEvents.RunnerEvent();
        events.OnSceneLoadStart.AddListener(runner =>
        {
            if (inputSource != null) inputSource.Clear();
            if (runner.IsServer) NetworkWorld.For(runner)?.BeginSceneLoad();
        });
        events.OnSceneLoadDone ??= new NetworkEvents.RunnerEvent();
        events.OnSceneLoadDone.AddListener(ActivateSceneAuthority);
        Runner.AddCallbacks(events);
    }

    /// <summary>Applies server-only ownership after Fusion finishes assigning this Runner's loaded scene.</summary>
    void ActivateSceneAuthority(NetworkRunner runner)
    {
        var scene = GetComponent<NetworkSceneManagerDefault>().MainRunnerScene;
        foreach (var root in scene.GetRootGameObjects())
            foreach (var serverOnly in root.GetComponentsInChildren<LiveStock.Multiplayer.ServerOnly>(true))
                serverOnly.ActivateFor(runner);
    }

    /// <summary>Starts Fusion with the same room, region and scene contract for both entry points.</summary>
    public Task<StartGameResult> StartAsync(GameMode mode, string room, string region, int sceneIndex, int playerLimit = 4,
        byte[] connectionToken = null)
    {
        var settings = PhotonAppSettings.Global.AppSettings.GetCopy();
        if (!string.IsNullOrWhiteSpace(region)) settings.FixedRegion = region.Trim().ToLowerInvariant();
        var scene = new NetworkSceneInfo();
        scene.AddSceneRef(SceneRef.FromIndex(sceneIndex), LoadSceneMode.Single);
        Runner.ProvideInput = mode == GameMode.Client;
        return Runner.StartGame(new StartGameArgs
        {
            GameMode = mode, SessionName = room.Trim(), PlayerCount = playerLimit,
            CustomPhotonAppSettings = settings, SceneManager = GetComponent<NetworkSceneManagerDefault>(),
            Scene = scene, EnableClientSessionCreation = mode == GameMode.Server,
            IsOpen = true, IsVisible = true, ConnectionToken = connectionToken,
            Config = mode == GameMode.Server ? ServerProjectConfig() : null
        });
    }

    /// <summary>
    /// Server only: copies the global Fusion config with network.tickRate / network.serverSendInterval from
    /// server_config.yml. Returns null (use the global config) when neither is set or the rate is invalid.
    /// </summary>
    static NetworkProjectConfig ServerProjectConfig()
    {
        if (!ServerConfig.Has(ServerConfigKeys.NetworkTickRate) && !ServerConfig.Has(ServerConfigKeys.NetworkServerSendInterval))
            return null;
        var global = NetworkProjectConfig.Global;
        var current = TickRate.Resolve(global.Simulation.TickRateSelection);
        int rate = ServerConfig.Int(ServerConfigKeys.NetworkTickRate, current.Client, 1, 1024);
        if (!TickRate.IsValid(rate))
        {
            Debug.LogWarning($"[ServerConfig] network.tickRate {rate} is not a Fusion tick rate; keeping {current.Client}. " +
                "Common values: 8, 10, 16, 20, 24, 30, 32, 40, 48, 50, 60, 64, 100, 120, 128.");
            return null;
        }
        int sendInterval = ServerConfig.Int(ServerConfigKeys.NetworkServerSendInterval, 1, 1, 64);
        if (rate % sendInterval != 0)
        {
            Debug.LogWarning($"[ServerConfig] network.serverSendInterval {sendInterval} must divide network.tickRate {rate}; using 1.");
            sendInterval = 1;
        }
        var selection = new TickRate.Selection
        {
            Client = rate, ClientSendInterval = 1, ServerTickInterval = 1, ServerSendInterval = sendInterval
        };
        // Round-trip through JSON for a private copy; never mutate the Global config (in the Editor it is an asset).
        var config = NetworkProjectConfig.Deserialize(NetworkProjectConfig.Serialize(global));
        config.Simulation.TickRateSelection = selection;
        var resolved = TickRate.Resolve(selection);
        Debug.Log($"[ServerConfig] Fusion tick {resolved.Server} Hz, server send {resolved.ServerSend} Hz " +
            $"(was tick {current.Server} Hz, send {current.ServerSend} Hz).");
        return config;
    }

    /// <summary>Shares a single shutdown operation between disconnect callbacks and UI requests.</summary>
    public Task ShutdownAsync()
    {
        if (shutdown == null) shutdown = Runner.Shutdown();
        return shutdown;
    }
}
