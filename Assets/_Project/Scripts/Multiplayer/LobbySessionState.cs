using System.Collections.Generic;
using System.Linq;
using Fusion;
using LiveStock.Config;
using UnityEngine;

/// <summary>Server-owned room state that survives Lobby-to-MainGame scene changes.</summary>
public sealed class LobbySessionState : NetworkBehaviour
{
    public enum SessionPhase { Lobby = 1, LoadingMainGame = 2, AwaitingStart = 3, Running = 4, Ended = 5 }
    public enum RoundWinner { None, Hunters, VRPlayers }
    /// <summary>Fallback round length; server_config.yml round.durationSeconds replaces it per server.</summary>
    public const int DefaultRoundDurationSeconds = 180;
    /// <summary>Fallback crazy-mode countdown; server_config.yml round.crazyModeSeconds replaces it per server.</summary>
    public const int DefaultCrazyModeSeconds = 60;
    int crazyModeSeconds = DefaultCrazyModeSeconds; // Server only.
    [Networked] public SessionPhase Phase { get; set; }
    /// <summary>Round length chosen by the Server (replicated so every client clock agrees).</summary>
    [Networked] public int RoundDurationSeconds { get; private set; }
    // Server-chosen player tuning from server_config.yml. Zero means "keep the client's prefab value".
    [Networked] public float PlayerMaxSpeed { get; private set; }
    [Networked] public float PlayerAcceleration { get; private set; }
    [Networked] public float PlayerDeceleration { get; private set; }
    [Networked] public float PlayerTurnSpeed { get; private set; }
    [Networked] public float DesktopMoveSpeed { get; private set; }
    [Networked] public TickTimer RoundTimer { get; private set; }
    [Networked] public RoundWinner Winner { get; private set; }
    [Networked] public int RoundEndTick { get; private set; }
    [Networked] public NetworkBool HuntersWinByElimination { get; private set; }
    [Networked] public int PlayerCount { get; set; }
    [Networked] public int LoadedPlayers { get; set; }

    static readonly List<LobbySessionState> instances = new();
    readonly Dictionary<PlayerRef, int> loadedStages = new();
    int sentStage;
    int pendingStage;
    float readyAt;
    public NetworkWorld World { get; private set; }

    void Awake() => World = GetComponent<NetworkWorld>();

    public bool CanLoadMap => ReadyAt(SessionPhase.Lobby);
    public bool CanStart => ReadyAt(SessionPhase.AwaitingStart) && World != null && World.HasActiveVRPlayers;
    int RoundLength => RoundDurationSeconds > 0 ? RoundDurationSeconds : DefaultRoundDurationSeconds;
    public int RemainingSeconds => Phase == SessionPhase.Running
        ? Mathf.Clamp(Mathf.CeilToInt(RoundTimer.RemainingTime(Runner) ?? 0f), 0, 3600)
        : Phase == SessionPhase.Ended ? 0 : RoundLength;
    public string ClockText => $"{RemainingSeconds / 60:0}:{RemainingSeconds % 60:00}";

    public bool TryStartRound()
    {
        if (!CanStart) return false;
        Winner = RoundWinner.None;
        RoundEndTick = 0;
        HuntersWinByElimination = false;
        RoundTimer = TickTimer.CreateFromSeconds(Runner, RoundLength);
        Phase = SessionPhase.Running;
        return true;
    }

    /// <summary>Server: crazy mode replaces the remaining round time with round.crazyModeSeconds.</summary>
    public void StartCrazyModeCountdown()
    {
        if (!Object.HasStateAuthority || Phase != SessionPhase.Running) return;
        RoundTimer = TickTimer.CreateFromSeconds(Runner, crazyModeSeconds);
    }

    public void EndHuntersWin() => EndHuntersWin(false);

    public void EndHuntersWin(bool byElimination)
    {
        if (!Object.HasStateAuthority || Phase != SessionPhase.Running) return;
        RoundEndTick = Runner.Tick.Raw;
        HuntersWinByElimination = byElimination;
        Winner = RoundWinner.Hunters;
        RoundTimer = default;
        Phase = SessionPhase.Ended;
    }

    public void EndVRPlayersWin()
    {
        if (!Object.HasStateAuthority || Phase != SessionPhase.Running) return;
        RoundEndTick = Runner.Tick.Raw;
        HuntersWinByElimination = false;
        Winner = RoundWinner.VRPlayers;
        RoundTimer = default;
        Phase = SessionPhase.Ended;
    }

    public bool CanReturnToLobby => Object != null && Object.IsValid && Object.HasStateAuthority
        && Phase == SessionPhase.Ended && !Runner.IsSceneManagerBusy;

    /// <summary>Server: clears the finished round so the Lobby can load a fresh map with the same room.</summary>
    public bool ResetToLobby()
    {
        if (!CanReturnToLobby) return false;
        Winner = RoundWinner.None;
        RoundEndTick = 0;
        HuntersWinByElimination = false;
        RoundTimer = default;
        LoadedPlayers = 0;
        loadedStages.Clear(); // Players re-acknowledge stage 1 once their Lobby copy has loaded.
        ApplyServerConfig(); // Picks up server_config.yml edits made between rounds.
        Phase = SessionPhase.Lobby;
        return true;
    }

    bool ReadyAt(SessionPhase phase) => Object != null && Object.IsValid && Object.HasStateAuthority
        && Phase == phase && PlayerCount > 0 && LoadedPlayers == PlayerCount
        && PlayerCount == Runner.ActivePlayers.Count() && !Runner.IsSceneManagerBusy;

    /// <summary>Returns the replicated state for a specific peer, never another local Runner.</summary>
    public static LobbySessionState For(NetworkRunner runner) =>
        instances.FirstOrDefault(s => s != null && s.Object != null && s.Object.IsValid && s.Runner == runner);

    public override void Spawned()
    {
        instances.Add(this);
        if (Object.HasStateAuthority)
        {
            Phase = SessionPhase.Lobby;
            ApplyServerConfig();
        }
    }

    /// <summary>Server: copies the per-server rules that clients also need into replicated state.</summary>
    void ApplyServerConfig()
    {
        RoundDurationSeconds = ServerConfig.Int(ServerConfigKeys.RoundDurationSeconds, DefaultRoundDurationSeconds, 10, 3600);
        crazyModeSeconds = ServerConfig.Int(ServerConfigKeys.RoundCrazyModeSeconds, DefaultCrazyModeSeconds, 5, 3600);
        PlayerMaxSpeed = ServerConfig.Float(ServerConfigKeys.PlayerMaxSpeed, 0f, 0f, 20f);
        PlayerAcceleration = ServerConfig.Float(ServerConfigKeys.PlayerAcceleration, 0f, 0f, 100f);
        PlayerDeceleration = ServerConfig.Float(ServerConfigKeys.PlayerDeceleration, 0f, 0f, 100f);
        PlayerTurnSpeed = ServerConfig.Float(ServerConfigKeys.PlayerTurnSpeed, 0f, 0f, 720f);
        DesktopMoveSpeed = ServerConfig.Float(ServerConfigKeys.PlayerDesktopMoveSpeed, 0f, 0f, 50f);
    }

    public override void Despawned(NetworkRunner runner, bool hasState) => instances.Remove(this);
    void OnDestroy() => instances.Remove(this);

    public override void FixedUpdateNetwork()
    {
        if (!Object.HasStateAuthority) return;
        var players = Runner.ActivePlayers.ToArray();
        foreach (var left in loadedStages.Keys.Where(p => !players.Contains(p)).ToArray()) loadedStages.Remove(left);
        int expectedStage = Phase == SessionPhase.Lobby ? 1 : 2;
        PlayerCount = players.Length; // A dedicated server has no local player to count.
        LoadedPlayers = players.Count(p => loadedStages.TryGetValue(p, out int stage) && stage == expectedStage);
        var marker = FlowSceneMarker.For(Runner);
        if (Phase == SessionPhase.LoadingMainGame && !Runner.IsSceneManagerBusy
            && marker != null && marker.Stage == 2 && LoadedPlayers == PlayerCount)
            Phase = SessionPhase.AwaitingStart;
    }

    void Update()
    {
        if (Object == null || !Object.IsValid || !Runner.IsRunning || !Runner.IsClient || Runner.IsSceneManagerBusy) return;
        var marker = FlowSceneMarker.For(Runner);
        if (marker == null || marker.Stage == sentStage) return;
        if (pendingStage != marker.Stage)
        {
            pendingStage = marker.Stage;
            var owner = ConnectionManager.For(Runner);
            readyAt = Time.unscaledTime + (owner != null ? owner.ReadyReportDelaySeconds : 0f);
        }
        if (Time.unscaledTime < readyAt) return;
        var client = ConnectionManager.For(Runner);
        RPC_ReportLoaded(marker.Stage, client != null && !client.IsDesktop);
        sentStage = marker.Stage;
    }

    // The sender is identified by Fusion. Never trust a player ID supplied by a client.
    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    void RPC_ReportLoaded(int stage, bool vrPlayer, RpcInfo info = default)
    {
        int expectedStage = Phase == SessionPhase.Lobby ? 1 : 2;
        if (stage != expectedStage || !Runner.ActivePlayers.Contains(info.Source)) return;
        if (!World.RegisterPlayer(info.Source, vrPlayer, stage)) return;
        loadedStages[info.Source] = stage;
    }
}
