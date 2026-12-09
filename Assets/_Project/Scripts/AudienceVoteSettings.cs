using System.Collections.Generic;

/// <summary>
/// Server operator's audience-vote choices. Static so they survive the MainGame reload between rounds.
/// Automatic votes are off by default: the server launches every vote unless the operator turns auto on.
/// </summary>
internal static class AudienceVoteSettings
{
    /// <summary>Event the "Launch Vote" button opens.</summary>
    internal static CCTVAudienceVote.EventKind SelectedKind = CCTVAudienceVote.EventKind.CameraObstruction;

    /// <summary>When true the system opens a vote on its own every round interval.</summary>
    internal static bool AutoEnabled;

    /// <summary>Kinds the automatic vote may pick from.</summary>
    internal static readonly HashSet<CCTVAudienceVote.EventKind> AutoKinds = new(CCTVAudienceVote.AllKinds);

    /// <summary>Picks a random auto kind that can run now, or false when none can.</summary>
    internal static bool TryPickAutoKind(bool canAddApple, out CCTVAudienceVote.EventKind kind)
    {
        var candidates = new List<CCTVAudienceVote.EventKind>();
        foreach (var k in CCTVAudienceVote.AllKinds)
            if (AutoKinds.Contains(k) && CanRun(k, canAddApple)) candidates.Add(k);
        kind = candidates.Count > 0 ? candidates[UnityEngine.Random.Range(0, candidates.Count)] : default;
        return candidates.Count > 0;
    }

    internal static bool CanRun(CCTVAudienceVote.EventKind kind, bool canAddApple)
        => kind != CCTVAudienceVote.EventKind.ExtraApple || canAddApple;
}
