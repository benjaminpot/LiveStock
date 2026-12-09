using System;
using System.Collections.Generic;

/// <summary>One timed yes/no event vote per room.</summary>
internal sealed class CCTVAudienceVote
{
    internal const float DefaultVotingSeconds = 15;
    internal const float DefaultRoundIntervalSeconds = 60;
    internal const float DefaultDisruptionSeconds = 5;

    private readonly double VotingSeconds;
    private readonly double RoundIntervalSeconds;
    private readonly double DisruptionSeconds;

    internal CCTVAudienceVote(double votingSeconds = DefaultVotingSeconds,
        double roundIntervalSeconds = DefaultRoundIntervalSeconds, double disruptionSeconds = DefaultDisruptionSeconds)
    {
        VotingSeconds = votingSeconds;
        RoundIntervalSeconds = roundIntervalSeconds;
        DisruptionSeconds = disruptionSeconds;
    }

    internal enum Choice { None, Yes, No }
    internal enum EventKind { CameraObstruction, ExtraApple }

    /// <summary>Every event kind, in the order the server panel lists them. Add new events here.</summary>
    internal static readonly EventKind[] AllKinds = (EventKind[])Enum.GetValues(typeof(EventKind));

    internal static string KindLabel(EventKind kind) => kind switch
    {
        EventKind.ExtraApple => "羊方多收集一顆蘋果",
        EventKind.CameraObstruction => "遮擋所有 CCTV 畫面",
        _ => kind.ToString()
    };

    /// <summary>Web id sent in the status message; the web panel picks its question text from it.</summary>
    internal static string KindId(EventKind kind) => kind switch
    {
        EventKind.ExtraApple => "extra-apple",
        EventKind.CameraObstruction => "camera-obstruction",
        _ => kind.ToString()
    };

    internal EventKind Kind { get; private set; }

    private readonly Dictionary<int, Choice> ballotBySpectator = new();
    private int yesVotes;
    private double closesAt;
    private double opensAt;
    private double disruptionEndsAt;

    internal int RoundId { get; private set; }
    internal bool IsOpen => closesAt > 0;

    internal bool CanOpen(double now) => !IsOpen && now >= opensAt;
    internal int SecondsLeft(double now) => IsOpen ? (int)Math.Ceiling(Math.Max(0, closesAt - now)) : 0;
    internal int SecondsToNext(double now) => IsOpen ? 0 : (int)Math.Ceiling(Math.Max(0, opensAt - now));
    internal Choice VotedFor(int spectator) => ballotBySpectator.TryGetValue(spectator, out var choice) ? choice : Choice.None;
    internal bool IsDisrupted(double now) => now < disruptionEndsAt;

    internal bool TryOpen(double now, bool canAddApple, bool manual = false)
        => TryOpenKind(now, canAddApple && UnityEngine.Random.Range(0, 2) == 0 ? EventKind.ExtraApple : EventKind.CameraObstruction, manual);

    /// <summary>Opens a vote for a specific event chosen by the server operator or the auto-vote pool.</summary>
    internal bool TryOpenKind(double now, EventKind kind, bool manual = false)
    {
        if (IsOpen || (!manual && now < opensAt)) return false;
        RoundId++;
        Kind = kind;
        closesAt = now + VotingSeconds;
        opensAt = now + RoundIntervalSeconds;
        return true;
    }

    internal bool TryVote(int spectator, int roundId, Choice choice, double now)
    {
        if (spectator <= 0 || !IsOpen || roundId != RoundId || now >= closesAt ||
            (choice != Choice.Yes && choice != Choice.No) || !ballotBySpectator.TryAdd(spectator, choice)) return false;
        if (choice == Choice.Yes) yesVotes++;
        return true;
    }

    internal void RemoveSpectator(int spectator)
    {
        if (ballotBySpectator.Remove(spectator, out var choice) && choice == Choice.Yes) yesVotes--;
    }

    internal bool Resolve(double now, out bool passed)
    {
        passed = false;
        if (!IsOpen || now < closesAt) return false;

        passed = yesVotes > ballotBySpectator.Count - yesVotes;
        ClearBallots();
        if (passed && Kind == EventKind.CameraObstruction) disruptionEndsAt = now + DisruptionSeconds;
        return true;
    }

    internal void Cancel()
    {
        ClearBallots();
        opensAt = 0;
        disruptionEndsAt = 0;
    }

    private void ClearBallots()
    {
        ballotBySpectator.Clear();
        yesVotes = 0;
        closesAt = 0;
    }
}
