using LiveStock.Config;
using Kind = CCTVAudienceVote.EventKind;

/// <summary>
/// Catalog of audience vote events: web id, default name and description, server_config.yml keys and durations.
/// The name and description shown everywhere (server panel, web vote buttons, result broadcast) can be
/// overridden per event under <c>audience.events.&lt;key&gt;.name / .desc</c> in server_config.yml.
/// </summary>
internal static class AudienceEvents
{
    internal const float NpcFrenzySeconds = 10f;
    internal const float NpcFrenzyMultiplier = 2f;
    internal const float PlayerSlowSeconds = 5f;
    internal const float PlayerSlowMultiplier = .5f;
    internal const float PoopRainSeconds = 10f;
    internal const float GiantNpcSeconds = 10f;
    internal const float GiantNpcScale = 2f;
    internal const float CctvLowResSeconds = 10f;
    internal const float CctvFlipSeconds = 10f;
    internal const int AppleInflationCount = 2;

    readonly struct Info
    {
        public readonly string Id, Name, Desc, NameKey, DescKey;

        public Info(string id, string name, string desc, string nameKey, string descKey)
        {
            Id = id;
            Name = name;
            Desc = desc;
            NameKey = nameKey;
            DescKey = descKey;
        }
    }

    static Info Get(Kind kind) => kind switch
    {
        Kind.CameraObstruction => new Info("camera-obstruction", "監視器停電", "遮擋所有監視器畫面",
            ServerConfigKeys.AudienceEventCameraObstructionName, ServerConfigKeys.AudienceEventCameraObstructionDesc),
        Kind.ExtraApple => new Info("extra-apple", "加點蘋果", "蘋果需求 +1",
            ServerConfigKeys.AudienceEventExtraAppleName, ServerConfigKeys.AudienceEventExtraAppleDesc),
        Kind.Shuffle => new Info("shuffle", "羊群大風吹", "所有玩家隨機傳到重生點",
            ServerConfigKeys.AudienceEventShuffleName, ServerConfigKeys.AudienceEventShuffleDesc),
        Kind.NpcFrenzy => new Info("npc-frenzy", "羊群暴走", "NPC 速度 x2，10 秒",
            ServerConfigKeys.AudienceEventNpcFrenzyName, ServerConfigKeys.AudienceEventNpcFrenzyDesc),
        Kind.PlayerSlow => new Info("player-slow", "踩到口香糖", "玩家減速 50%，5 秒",
            ServerConfigKeys.AudienceEventPlayerSlowName, ServerConfigKeys.AudienceEventPlayerSlowDesc),
        Kind.PoopRain => new Info("poop-rain", "天降黃金雨", "全場下大便雨，10 秒",
            ServerConfigKeys.AudienceEventPoopRainName, ServerConfigKeys.AudienceEventPoopRainDesc),
        Kind.AppleInflation => new Info("apple-inflation", "蘋果通膨", "蘋果需求 +2",
            ServerConfigKeys.AudienceEventAppleInflationName, ServerConfigKeys.AudienceEventAppleInflationDesc),
        Kind.GiantNpc => new Info("giant-npc", "巨羊降臨", "一半 NPC 變大兩倍，10 秒",
            ServerConfigKeys.AudienceEventGiantNpcName, ServerConfigKeys.AudienceEventGiantNpcDesc),
        Kind.CctvLowRes => new Info("cctv-lowres", "訊號剩一格", "監視器畫質變 144p，10 秒",
            ServerConfigKeys.AudienceEventCctvLowResName, ServerConfigKeys.AudienceEventCctvLowResDesc),
        Kind.CctvFlip => new Info("cctv-flip", "澳洲視角", "監視器上下顛倒，10 秒",
            ServerConfigKeys.AudienceEventCctvFlipName, ServerConfigKeys.AudienceEventCctvFlipDesc),
        _ => new Info(kind.ToString(), kind.ToString(), "", null, null)
    };

    internal static string Id(Kind kind) => Get(kind).Id;

    internal static string Name(Kind kind)
    {
        var info = Get(kind);
        return info.NameKey != null ? ServerConfig.String(info.NameKey, info.Name).Trim() : info.Name;
    }

    internal static string Description(Kind kind)
    {
        var info = Get(kind);
        string desc = info.DescKey != null ? ServerConfig.String(info.DescKey, info.Desc).Trim() : info.Desc;
        return desc.Equals("none", System.StringComparison.OrdinalIgnoreCase) ? "" : desc;
    }

    /// <summary>「名稱（說明）」, or just the name when the description is empty.</summary>
    internal static string Label(Kind kind)
    {
        string desc = Description(kind);
        return string.IsNullOrEmpty(desc) ? Name(kind) : $"{Name(kind)}（{desc}）";
    }
}
