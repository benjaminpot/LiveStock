using System;
using System.Collections.Generic;

/// <summary>One timed vote per room to disrupt all camera feeds.</summary>
internal sealed class CCTVAudienceVote
{
    private const double VotingSeconds = 15;
    private const double BreakSeconds = 60;
    private const double DisruptionSeconds = 5;

    internal enum Choice { None, Yes, No }

    private readonly Dictionary<int, Choice> ballotBySpectator = new();
    private int yesVotes;
    private double closesAt;
    private double opensAt;
    private double disruptionEndsAt;

    internal int RoundId { get; private set; }
    private bool IsOpen => closesAt > 0;

    internal bool CanOpen(double now) => !IsOpen && now >= opensAt;
    internal int SecondsLeft(double now) => IsOpen ? (int)Math.Ceiling(Math.Max(0, closesAt - now)) : 0;
    internal int SecondsToNext(double now) => IsOpen ? 0 : (int)Math.Ceiling(Math.Max(0, opensAt - now));
    internal Choice VotedFor(int spectator) => ballotBySpectator.TryGetValue(spectator, out var choice) ? choice : Choice.None;
    internal bool IsDisrupted(double now) => now < disruptionEndsAt;

    internal void Open(double now)
    {
        if (!CanOpen(now)) return;
        RoundId++;
        closesAt = now + VotingSeconds;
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
        opensAt = now + BreakSeconds;
        if (passed) disruptionEndsAt = now + DisruptionSeconds;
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
