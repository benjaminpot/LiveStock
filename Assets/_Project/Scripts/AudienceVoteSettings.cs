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

    /// <summary>Kinds the server ticked for the pick-one ("choose an event") vote.</summary>
    internal static readonly HashSet<CCTVAudienceVote.EventKind> ChoiceKinds = new(CCTVAudienceVote.AllKinds);

    /// <summary>Picks a random auto kind that can run now, or false when none can.</summary>
    internal static bool TryPickAutoKind(NetworkWorld world, out CCTVAudienceVote.EventKind kind)
    {
        var candidates = new List<CCTVAudienceVote.EventKind>();
        foreach (var k in CCTVAudienceVote.AllKinds)
            if (AutoKinds.Contains(k) && CanRun(k, world)) candidates.Add(k);
        kind = candidates.Count > 0 ? candidates[UnityEngine.Random.Range(0, candidates.Count)] : default;
        return candidates.Count > 0;
    }

    /// <summary>Ticked pick-one kinds that can run right now, in panel order.</summary>
    internal static List<CCTVAudienceVote.EventKind> RunnableChoiceKinds(NetworkWorld world)
    {
        var kinds = new List<CCTVAudienceVote.EventKind>();
        foreach (var k in CCTVAudienceVote.AllKinds)
            if (ChoiceKinds.Contains(k) && CanRun(k, world)) kinds.Add(k);
        return kinds;
    }

    /// <summary>Whether this event can take effect on the current map and round.</summary>
    internal static bool CanRun(CCTVAudienceVote.EventKind kind, NetworkWorld world) => kind switch
    {
        CCTVAudienceVote.EventKind.ExtraApple => world != null && world.CanAddAudienceApple,
        CCTVAudienceVote.EventKind.AppleInflation => world != null && world.CanAddAudienceApple,
        CCTVAudienceVote.EventKind.Shuffle => world != null && world.CanShufflePlayers,
        _ => true
    };

    /// <summary>Why <see cref="CanRun"/> is false, for the server panel.</summary>
    internal static string WhyNot(CCTVAudienceVote.EventKind kind) => kind switch
    {
        CCTVAudienceVote.EventKind.ExtraApple or CCTVAudienceVote.EventKind.AppleInflation =>
            "這張地圖沒有追加蘋果的位置，或本局已經追加過蘋果。",
        CCTVAudienceVote.EventKind.Shuffle => "這張地圖沒有重生點可傳送。",
        _ => ""
    };
}
