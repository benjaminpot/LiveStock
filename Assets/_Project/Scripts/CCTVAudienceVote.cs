using System;
using System.Collections.Generic;

/// <summary>One timed event vote per room: yes/no on one event, or a pick of one event from several.</summary>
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
    /// <summary>
    /// Audience events. Keep existing values in place and append new ones at the end; names, descriptions and
    /// durations live in <see cref="AudienceEvents"/>.
    /// </summary>
    internal enum EventKind
    {
        CameraObstruction, ExtraApple, Shuffle, NpcFrenzy, PlayerSlow, PoopRain, AppleInflation, GiantNpc,
        CctvLowRes, CctvFlip
    }

    /// <summary>Every event kind, in the order the server panel lists them. Add new events here.</summary>
    internal static readonly EventKind[] AllKinds = (EventKind[])Enum.GetValues(typeof(EventKind));

    /// <summary>Display text: the event's name plus its effect, both editable in server_config.yml.</summary>
    internal static string KindLabel(EventKind kind) => AudienceEvents.Label(kind);

    /// <summary>Web id sent in the status message.</summary>
    internal static string KindId(EventKind kind) => AudienceEvents.Id(kind);

    internal EventKind Kind { get; private set; }

    /// <summary>Events of a pick-one vote, or null for a yes/no vote. Kept after resolving for the result message.</summary>
    internal IReadOnlyList<EventKind> Options => options;
    internal bool IsMultiChoice => options != null;

    /// <summary>Ballots for the winning event of the last resolved pick-one vote.</summary>
    internal int WinnerVotes { get; private set; }

    // Yes/no: choice 1 = yes, 2 = no. Pick-one: choice n = options[n - 1].
    private readonly Dictionary<int, int> ballotBySpectator = new();
    private EventKind[] options;
    private int[] tally;
    private int yesVotes;
    private double closesAt;
    private double opensAt;
    private double disruptionEndsAt;

    internal int RoundId { get; private set; }
    internal bool IsOpen => closesAt > 0;

    internal bool CanOpen(double now) => !IsOpen && now >= opensAt;
    internal int SecondsLeft(double now) => IsOpen ? (int)Math.Ceiling(Math.Max(0, closesAt - now)) : 0;
    internal int SecondsToNext(double now) => IsOpen ? 0 : (int)Math.Ceiling(Math.Max(0, opensAt - now));
    /// <summary>The spectator's ballot: a <see cref="Choice"/> value, or an option number for pick-one votes; 0 if none.</summary>
    internal int VotedFor(int spectator) => ballotBySpectator.TryGetValue(spectator, out var choice) ? choice : 0;
    internal bool IsDisrupted(double now) => now < disruptionEndsAt;

    internal bool TryOpen(double now, bool canAddApple, bool manual = false)
        => TryOpenKind(now, canAddApple && UnityEngine.Random.Range(0, 2) == 0 ? EventKind.ExtraApple : EventKind.CameraObstruction, manual);

    /// <summary>Opens a vote for a specific event chosen by the server operator or the auto-vote pool.</summary>
    internal bool TryOpenKind(double now, EventKind kind, bool manual = false)
    {
        if (IsOpen || (!manual && now < opensAt)) return false;
        RoundId++;
        Kind = kind;
        options = null;
        tally = null;
        closesAt = now + VotingSeconds;
        opensAt = now + RoundIntervalSeconds;
        return true;
    }

    /// <summary>Server: opens a vote where spectators pick which of these events happens. Needs two or more.</summary>
    internal bool TryOpenChoice(double now, IReadOnlyList<EventKind> choices)
    {
        if (IsOpen || choices == null || choices.Count < 2) return false;
        RoundId++;
        options = new EventKind[choices.Count];
        for (int i = 0; i < options.Length; i++) options[i] = choices[i];
        tally = new int[options.Length];
        Kind = options[0];
        closesAt = now + VotingSeconds;
        opensAt = now + RoundIntervalSeconds;
        return true;
    }

    internal bool TryVote(int spectator, int roundId, int choice, double now)
    {
        bool valid = IsMultiChoice ? choice >= 1 && choice <= options.Length
            : choice == (int)Choice.Yes || choice == (int)Choice.No;
        if (spectator <= 0 || !IsOpen || roundId != RoundId || now >= closesAt || !valid ||
            !ballotBySpectator.TryAdd(spectator, choice)) return false;
        Count(choice, 1);
        return true;
    }

    internal void RemoveSpectator(int spectator)
    {
        if (ballotBySpectator.Remove(spectator, out var choice)) Count(choice, -1);
    }

    private void Count(int choice, int delta)
    {
        if (IsMultiChoice) tally[choice - 1] += delta;
        else if (choice == (int)Choice.Yes) yesVotes += delta;
    }

    internal bool Resolve(double now, out bool passed)
    {
        passed = false;
        if (!IsOpen || now < closesAt) return false;

        if (IsMultiChoice)
        {
            // Highest tally wins; ties, and a vote nobody joined, are settled at random among the leaders.
            int best = 0;
            foreach (int votes in tally) best = Math.Max(best, votes);
            var leaders = new List<EventKind>();
            for (int i = 0; i < tally.Length; i++)
                if (tally[i] == best) leaders.Add(options[i]);
            Kind = leaders[UnityEngine.Random.Range(0, leaders.Count)];
            WinnerVotes = best;
            passed = true;
        }
        else passed = yesVotes > ballotBySpectator.Count - yesVotes;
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
        if (tally != null) Array.Clear(tally, 0, tally.Length);
        closesAt = 0;
    }
}
