using System;
using System.Collections.Generic;

/// <summary>One timed vote per room, with a camera-specific visual disruption.</summary>
internal sealed class CCTVAudienceVote
{
    private const double VotingSeconds = 15;
    private const double BreakSeconds = 60;
    private const double DisruptionSeconds = 5;

    private readonly Dictionary<int, int> ballotBySpectator = new();
    private readonly int[] totals;
    private double closesAt;
    private double opensAt;
    private int disruptedCamera = -1;
    private double disruptionEndsAt;

    internal CCTVAudienceVote(int cameraCount) => totals = new int[cameraCount];

    internal int RoundId { get; private set; }
    internal int[] Options { get; private set; } = Array.Empty<int>();
    private bool IsOpen => Options.Length > 0;

    internal bool CanOpen(double now) => !IsOpen && now >= opensAt;
    internal int SecondsLeft(double now) => IsOpen ? (int)Math.Ceiling(Math.Max(0, closesAt - now)) : 0;
    internal int SecondsToNext(double now) => IsOpen ? 0 : (int)Math.Ceiling(Math.Max(0, opensAt - now));
    internal int VotedFor(int spectator) => ballotBySpectator.TryGetValue(spectator, out int camera) ? camera : -1;
    internal bool IsDisrupted(int camera, double now) => camera == disruptedCamera && now < disruptionEndsAt;

    // Options are a snapshot of the watched, available cameras when the poll opens.
    internal void Open(int[] options, double now)
    {
        if (!CanOpen(now) || options.Length == 0) return;
        RoundId++;
        Options = options;
        closesAt = now + VotingSeconds;
    }

    internal bool TryVote(int spectator, int roundId, int camera, double now)
    {
        if (spectator <= 0 || !IsOpen || roundId != RoundId || now >= closesAt ||
            Array.IndexOf(Options, camera) < 0 || !ballotBySpectator.TryAdd(spectator, camera)) return false;
        totals[camera]++;
        return true;
    }

    internal void RemoveSpectator(int spectator)
    {
        if (ballotBySpectator.Remove(spectator, out int camera)) totals[camera]--;
    }

    internal bool Resolve(double now, out int winner)
    {
        winner = -1;
        if (!IsOpen || now < closesAt) return false;

        int most = 0;
        foreach (int camera in Options)
        {
            int count = totals[camera];
            if (count == most) winner = -1;
            else if (count > most)
            {
                most = count;
                winner = camera;
            }
        }
        ClearBallots();
        opensAt = now + BreakSeconds;
        if (winner >= 0)
        {
            disruptedCamera = winner;
            disruptionEndsAt = now + DisruptionSeconds;
        }
        return true;
    }

    internal void Cancel()
    {
        ClearBallots();
        opensAt = 0;
        disruptedCamera = -1;
        disruptionEndsAt = 0;
    }

    private void ClearBallots()
    {
        foreach (int camera in Options) totals[camera] = 0;
        ballotBySpectator.Clear();
        Options = Array.Empty<int>();
    }
}
