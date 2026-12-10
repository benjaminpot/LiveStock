namespace LiveStock.Config
{
    /// <summary>server_config.yml 的所有 key。新增參數時加在這裡，ServerConfig 才會認得。</summary>
    public static class ServerConfigKeys
    {
        // 房間
        public const string ServerRoom = "server.room";
        public const string ServerRegion = "server.region";
        public const string ServerPlayerLimit = "server.playerLimit";

        // 網路（Fusion，整場共用）
        public const string NetworkTickRate = "network.tickRate";
        public const string NetworkServerSendInterval = "network.serverSendInterval";

        // 回合
        public const string RoundDurationSeconds = "round.durationSeconds";
        public const string RoundRequiredFruitCount = "round.requiredFruitCount";
        public const string RoundCrazyModeSeconds = "round.crazyModeSeconds";

        // 玩家（同步給 Client）
        public const string PlayerMaxSpeed = "player.maxSpeed";
        public const string PlayerAcceleration = "player.acceleration";
        public const string PlayerDeceleration = "player.deceleration";
        public const string PlayerTurnSpeed = "player.turnSpeed";
        public const string PlayerDesktopMoveSpeed = "player.desktopMoveSpeed";

        // 蘋果
        public const string ApplesTotal = "apples.total";
        public const string ApplesReal = "apples.real";
        public const string ApplesMinSpacing = "apples.minSpacing";
        public const string ApplesSeed = "apples.seed";
        public const string ApplesNearbyRadius = "apples.nearbyRadius";
        public const string ApplesFixedFakeCount = "apples.fixedFakeCount";

        // 吃蘋果能力
        public const string BuffSprintDuration = "buff.sprintDuration";
        public const string BuffSprintMultiplier = "buff.sprintMultiplier";
        public const string BuffInvincibilityDuration = "buff.invincibilityDuration";
        public const string BuffEscapeSprintDuration = "buff.escapeSprintDuration";
        public const string BuffEscapeSprintMultiplier = "buff.escapeSprintMultiplier";

        // NPC
        public const string NpcCount = "npc.count";
        public const string NpcMaxNetworked = "npc.maxNetworked";
        public const string NpcSeed = "npc.seed";
        public const string NpcMinSpacing = "npc.minSpacing";
        public const string NpcSpawnPerFrame = "npc.spawnPerFrame";
        public const string NpcMaxHealth = "npc.maxHealth";
        public const string NpcRespawnDelay = "npc.respawnDelay";
        public const string NpcThinkInterval = "npc.thinkInterval";
        public const string NpcHungerPerSecond = "npc.hungerPerSecond";
        public const string NpcThirstPerSecond = "npc.thirstPerSecond";
        public const string NpcSkinWeights = "npc.skinWeights";

        // 經濟
        public const string EconomyInitialBalance = "economy.initialBalance";
        public const string EconomyIncomePerSecond = "economy.incomePerSecond";

        // 道具
        public const string ItemsCrazyShotCost = "items.crazyShotCost";
        public const string ItemsUseCooldown = "items.useCooldown";
        public const string ItemsCrazyFireInterval = "items.crazyFireInterval";

        // 商店價格（會同步到網頁）
        public const string ItemsPriceCaptureBall = "items.prices.captureBall";
        public const string ItemsPriceBow = "items.prices.bow";
        public const string ItemsPriceSniper = "items.prices.sniper";
        public const string ItemsPriceBomb = "items.prices.bomb";

        // 觀眾投票
        public const string AudienceVotingSeconds = "audience.votingSeconds";
        public const string AudienceRoundIntervalSeconds = "audience.roundIntervalSeconds";
        public const string AudienceDisruptionSeconds = "audience.disruptionSeconds";

        // 觀眾投票事件的名稱與說明（顯示在 Server 面板、網頁投票按鈕和系統廣播）
        public const string AudienceEventCameraObstructionName = "audience.events.cameraObstruction.name";
        public const string AudienceEventCameraObstructionDesc = "audience.events.cameraObstruction.desc";
        public const string AudienceEventExtraAppleName = "audience.events.extraApple.name";
        public const string AudienceEventExtraAppleDesc = "audience.events.extraApple.desc";
        public const string AudienceEventShuffleName = "audience.events.shuffle.name";
        public const string AudienceEventShuffleDesc = "audience.events.shuffle.desc";
        public const string AudienceEventNpcFrenzyName = "audience.events.npcFrenzy.name";
        public const string AudienceEventNpcFrenzyDesc = "audience.events.npcFrenzy.desc";
        public const string AudienceEventPlayerSlowName = "audience.events.playerSlow.name";
        public const string AudienceEventPlayerSlowDesc = "audience.events.playerSlow.desc";
        public const string AudienceEventPoopRainName = "audience.events.poopRain.name";
        public const string AudienceEventPoopRainDesc = "audience.events.poopRain.desc";
        public const string AudienceEventAppleInflationName = "audience.events.appleInflation.name";
        public const string AudienceEventAppleInflationDesc = "audience.events.appleInflation.desc";
        public const string AudienceEventGiantNpcName = "audience.events.giantNpc.name";
        public const string AudienceEventGiantNpcDesc = "audience.events.giantNpc.desc";
        public const string AudienceEventCctvLowResName = "audience.events.cctvLowRes.name";
        public const string AudienceEventCctvLowResDesc = "audience.events.cctvLowRes.desc";
        public const string AudienceEventCctvFlipName = "audience.events.cctvFlip.name";
        public const string AudienceEventCctvFlipDesc = "audience.events.cctvFlip.desc";

        // CCTV 過熱
        public const string CctvHeatLimit = "cctv.heatLimit";
        public const string CctvHeatPerViewer = "cctv.heatPerViewer";
        public const string CctvCoolingRate = "cctv.coolingRate";
        public const string CctvRecoveryDuration = "cctv.recoveryDuration";
        public const string CctvSwitchCooldown = "cctv.switchCooldown";
    }
}
