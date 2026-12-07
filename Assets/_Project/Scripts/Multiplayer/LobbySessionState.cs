using System.Collections.Generic;
using System.Linq;
using Fusion;
using UnityEngine;

/// <summary>Server-owned room state that survives Lobby-to-MainGame scene changes.</summary>
public sealed class LobbySessionState : NetworkBehaviour
{
    public enum SessionPhase { Lobby = 1, LoadingMainGame = 2, AwaitingStart = 3, Running = 4, Ended = 5 }
    public enum RoundWinner { None, Hunters, VRPlayers }
    public const int RoundDurationSeconds = 180;
    [Networked] public SessionPhase Phase { get; set; }
    [Networked] public TickTimer RoundTimer { get; private set; }
    [Networked] public RoundWinner Winner { get; private set; }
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
    public int RemainingSeconds => Phase == SessionPhase.Running
        ? Mathf.Clamp(Mathf.CeilToInt(RoundTimer.RemainingTime(Runner) ?? 0f), 0, RoundDurationSeconds)
        : Phase == SessionPhase.Ended ? 0 : RoundDurationSeconds;
    public string ClockText => $"{RemainingSeconds / 60:0}:{RemainingSeconds % 60:00}";

    public bool TryStartRound()
    {
        if (!CanStart) return false;
        Winner = RoundWinner.None;
        RoundTimer = TickTimer.CreateFromSeconds(Runner, RoundDurationSeconds);
        Phase = SessionPhase.Running;
        return true;
    }

    public void EndHuntersWin()
    {
        if (!Object.HasStateAuthority || Phase != SessionPhase.Running) return;
        Winner = RoundWinner.Hunters;
        RoundTimer = default;
        Phase = SessionPhase.Ended;
    }

    public void EndVRPlayersWin()
    {
        if (!Object.HasStateAuthority || Phase != SessionPhase.Running) return;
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
        RoundTimer = default;
        LoadedPlayers = 0;
        loadedStages.Clear(); // Players re-acknowledge stage 1 once their Lobby copy has loaded.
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
        if (Object.HasStateAuthority) Phase = SessionPhase.Lobby;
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
