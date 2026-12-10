using Fusion;
using LiveStock.Multiplayer;
using UnityEngine;

public sealed partial class VRNetworkAvatar
{
    [Networked, OnChangedRender(nameof(ApplyDeathPresentation))]
    public NetworkBool IsDying { get; private set; }
    [Networked] public int DeathStartTick { get; private set; }
    [Header("Death animation model binding")]
    [SerializeField, Tooltip("Model root matching the baked clip's paths; separate from the network/player root.")]
    Transform deathAnimationRoot;
    [SerializeField] Transform deathSkeletonRoot;
    SheepDeathPose deathPose;
    MapNetworkSetup deathMap;

    /// <summary>State authority confirms visual death; NetworkWorld owns delayed despawn and early cleanup.</summary>
    internal float BeginDeath()
    {
        if (Object == null || !Object.IsValid || !Object.HasStateAuthority || IsDying) return 0f;
        deathMap = FlowSceneMarker.For(Runner)?.GetComponent<MapNetworkSetup>();
        if (deathMap == null || deathMap.SheepDeathClip == null || deathMap.SheepDeathDuration <= 0f
            || deathAnimationRoot == null || deathSkeletonRoot == null) return 0f;
        DeathStartTick = Runner.Tick.Raw;
        IsDying = true;
        TrackingValid = false;
        IsSpottedByCCTV = false;
        ApplyDeathPresentation();
        return deathMap.SheepDeathDuration;
    }

    void ApplyDeathPresentation()
    {
        if (!IsDying || deathPose != null) return;
        deathMap = FlowSceneMarker.For(Runner)?.GetComponent<MapNetworkSetup>();
        if (deathMap == null || deathMap.SheepDeathClip == null
            || deathAnimationRoot == null || deathSkeletonRoot == null) return;
        foreach (var collider in GetComponentsInChildren<Collider>(true)) collider.enabled = false;
        if (targets != null) targets.enabled = false;
        deathPose = new SheepDeathPose(deathAnimationRoot.gameObject, deathSkeletonRoot,
            deathMap.SheepDeathClip, deathMap.SheepDeathOffset);
    }

    public override void Render()
    {
        if (IsDying) ApplyDeathPresentation();
    }

    void LateUpdate()
    {
        if (Object == null || !Object.IsValid || !IsDying) return;
        ApplyDeathPresentation();
        if (deathPose == null) return;
        float elapsed = Mathf.Max(0f, (Runner.Tick.Raw - DeathStartTick) * Runner.DeltaTime);
        deathPose.Sample(elapsed * deathMap.SheepDeathPlaybackSpeed);
    }
}
