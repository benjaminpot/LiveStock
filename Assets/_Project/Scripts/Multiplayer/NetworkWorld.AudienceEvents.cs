using System.Collections.Generic;
using System.Linq;
using Fusion;
using UnityEngine;

/// <summary>
/// Audience vote events that change the game world. The Server starts them; the timers are replicated so every
/// Client (and the Server's CCTV cameras) shows the same effect. <see cref="AudienceEventEffects"/> applies the
/// per-frame visuals (poop rain, giant NPCs) and the Server-side NPC speed; player slowdown is read by the local
/// player's locomotion.
/// </summary>
public sealed partial class NetworkWorld
{
    [Networked] public TickTimer PlayerSlowTimer { get; private set; }
    [Networked] public TickTimer PoopRainTimer { get; private set; }
    [Networked] public TickTimer NpcFrenzyTimer { get; private set; }
    [Networked] public TickTimer GiantNpcTimer { get; private set; }
    /// <summary>Picks which NPCs grow, so every peer enlarges the same half.</summary>
    [Networked] public int GiantNpcSeed { get; private set; }

    bool TimerActive(TickTimer timer) => Object != null && Object.IsValid && timer.IsRunning && !timer.Expired(Runner);

    public bool PlayerSlowActive => TimerActive(PlayerSlowTimer);
    public bool PoopRainActive => TimerActive(PoopRainTimer);
    public bool NpcFrenzyActive => TimerActive(NpcFrenzyTimer);
    public bool GiantNpcActive => TimerActive(GiantNpcTimer);

    /// <summary>Movement multiplier for VR and desktop players while an audience slowdown runs.</summary>
    public float PlayerSpeedMultiplier => PlayerSlowActive ? AudienceEvents.PlayerSlowMultiplier : 1f;

    /// <summary>Whether this NPC is in the enlarged half during <see cref="GiantNpcActive"/>.</summary>
    public bool IsGiantNpc(NetworkObject npc)
    {
        if (npc == null || !npc.IsValid) return false;
        uint hash = (npc.Id.Raw * 2654435761u) ^ (uint)GiantNpcSeed;
        hash ^= hash >> 15;
        hash *= 2246822519u;
        return ((hash >> 13) & 1u) == 0u;
    }

    bool CanRunAudienceEvent => Object != null && Object.IsValid && Object.HasStateAuthority && !Runner.IsSceneManagerBusy
        && state.Phase == LobbySessionState.SessionPhase.Running;

    internal void StartPlayerSlow()
    {
        if (CanRunAudienceEvent) PlayerSlowTimer = TickTimer.CreateFromSeconds(Runner, AudienceEvents.PlayerSlowSeconds);
    }

    internal void StartPoopRain()
    {
        if (CanRunAudienceEvent) PoopRainTimer = TickTimer.CreateFromSeconds(Runner, AudienceEvents.PoopRainSeconds);
    }

    internal void StartNpcFrenzy()
    {
        if (CanRunAudienceEvent) NpcFrenzyTimer = TickTimer.CreateFromSeconds(Runner, AudienceEvents.NpcFrenzySeconds);
    }

    internal void StartGiantNpc()
    {
        if (!CanRunAudienceEvent) return;
        // A fresh seed each time, unless one is already running (keep the same half growing).
        if (!GiantNpcActive) GiantNpcSeed = Random.Range(1, int.MaxValue);
        GiantNpcTimer = TickTimer.CreateFromSeconds(Runner, AudienceEvents.GiantNpcSeconds);
    }

    void ResetAudienceEffects()
    {
        PlayerSlowTimer = default;
        PoopRainTimer = default;
        NpcFrenzyTimer = default;
        GiantNpcTimer = default;
    }

    /// <summary>The shuffle needs a map with two or more random spawn points and a VR player to move.</summary>
    internal bool CanShufflePlayers
    {
        get
        {
            if (!CanRunAudienceEvent) return false;
            var marker = FlowSceneMarker.For(Runner);
            return marker != null && marker.VRSpawnPoint != null && marker.RandomSpawnCount >= 2 && ShuffleTargets(marker).Count > 0;
        }
    }

    List<PlayerRef> ShuffleTargets(FlowSceneMarker marker)
    {
        var targets = new List<PlayerRef>();
        foreach (var pair in players)
        {
            var entry = pair.Value;
            if (entry.IsVR && !entry.Eliminated && entry.Stage == marker.Stage && entry.Avatar != null &&
                entry.Avatar.IsValid && Runner.ActivePlayers.Contains(pair.Key)) targets.Add(pair.Key);
        }
        return targets;
    }

    /// <summary>Server: sends every living VR player to a different random spawn point. Returns how many moved.</summary>
    internal int ShufflePlayers()
    {
        if (!CanShufflePlayers) return 0;
        var marker = FlowSceneMarker.For(Runner);
        var targets = ShuffleTargets(marker);
        var slots = new List<int>();
        for (int i = 0; i < Mathf.Max(marker.RandomSpawnCount, targets.Count); i++) slots.Add(i);
        for (int i = slots.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (slots[i], slots[j]) = (slots[j], slots[i]);
        }
        for (int i = 0; i < targets.Count; i++)
        {
            var player = targets[i];
            marker.GetVRSpawnPose(player.PlayerId, slots[i], out var position, out var rotation);
            TeleportAvatar(player, players[player], position, rotation);
        }
        return targets.Count;
    }
}
