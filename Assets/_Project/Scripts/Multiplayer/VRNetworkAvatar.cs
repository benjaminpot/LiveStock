using Fusion;
using System.Collections.Generic;
using LiveStock.Multiplayer;
using UnityEngine;

/// <summary>Server-owned sheep root and replicated head/hand IK targets for the new connection flow.</summary>
public sealed partial class VRNetworkAvatar : NetworkBehaviour
{
    [SerializeField] RemoteVRPoseTargets visualTargets;
    NetworkTargetPose targets;
    static readonly Dictionary<NetworkRunner, VRNetworkAvatar> localAvatars = new();
    public bool HasPose => !IsDying && targets != null && targets.HasPose;
    public PlayerRef Player => Object != null && Object.IsValid ? Object.InputAuthority : PlayerRef.None;
    [Networked] public NetworkBool TrackingValid { get; private set; }
    [Networked] public NetworkBool IsSpottedByCCTV { get; private set; }
    public VRTrackedPose Pose => new VRTrackedPose
    {
        RootPosition = transform.position, RootRotation = transform.rotation,
        Head = targets.State.Head, LeftHand = targets.State.Left, RightHand = targets.State.Right,
        ViewHead = targets.State.ViewHead, ViewHeadRotation = targets.State.ViewHeadRotation,
        HeadRotation = targets.State.HeadRotation, LeftRotation = targets.State.LeftRotation,
        RightRotation = targets.State.RightRotation
    };
    public RemoteVRPoseTargets VisualTargets => visualTargets;
    public bool TryGetViewHeadPose(out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.identity;
        return !IsDying && targets != null && targets.TryGetViewHeadPose(out position, out rotation);
    }

    /// <summary>Returns this Runner's locally controlled sheep, or null before spawn/after despawn.</summary>
    public static VRNetworkAvatar LocalFor(NetworkRunner runner) =>
        runner != null && localAvatars.TryGetValue(runner, out var avatar) &&
        avatar != null && avatar.Object != null && avatar.Object.IsValid ? avatar : null;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ClearLocalAvatars() => localAvatars.Clear();

    internal void SetCctvExposure(bool seen)
    {
        if (Object.HasStateAuthority && (bool)IsSpottedByCCTV != seen) IsSpottedByCCTV = seen;
    }

    public void SetTrackingValid(bool valid)
    {
        if (Object.HasStateAuthority) TrackingValid = valid;
    }

    public override void Spawned()
    {
        abilityStateSequence = lastAbilityStateSequence = 0;
        targets = GetComponent<NetworkTargetPose>();
        if (Object.HasInputAuthority) localAvatars[Runner] = this;
        foreach (var animator in GetComponentsInChildren<Animator>(true))
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        // Runner visibility may re-enable Renderers when switching views; keep the owner's duplicate hidden.
        foreach (var visual in GetComponentsInChildren<Renderer>(true))
            visual.forceRenderingOff = Object.InputAuthority == Runner.LocalPlayer;
        PlayerNameTag.AttachTo(this);
        if (IsDying) ApplyDeathPresentation();
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        EndVictoryPresentation();
        if (localAvatars.TryGetValue(runner, out var avatar) && avatar == this) localAvatars.Remove(runner);
    }

    /// <summary>Called only by the session's state authority after validating the sender.</summary>
    public void SetPose(VRTrackedPose pose)
    {
        if (!Object.HasStateAuthority || IsDying) return;
        transform.SetPositionAndRotation(pose.RootPosition, pose.RootRotation.normalized);
        targets.SetPose(ThreeTargetPose.FromTracked(pose));
    }

    /// <summary>Routes private apple ability state only to this sheep's Input Authority.</summary>
    int abilityStateSequence;
    int lastAbilityStateSequence;

    public void SendAbilityState(int personalAppleCount, int shieldCharges, int sprintCharges,
        float sprintRemaining, float invincibilityRemaining, float escapeSprintRemaining,
        float sprintMultiplier, float escapeSprintMultiplier, bool shieldBroken)
    {
        if (Object != null && Object.IsValid && Object.HasStateAuthority)
            RPC_AbilityState(++abilityStateSequence, Runner.SimulationTime, personalAppleCount, shieldCharges, sprintCharges, sprintRemaining,
                invincibilityRemaining, escapeSprintRemaining, sprintMultiplier, escapeSprintMultiplier, shieldBroken);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    void RPC_AbilityState(int sequence, float sampledAt, int personalAppleCount, int shieldCharges, int sprintCharges,
        float sprintRemaining, float invincibilityRemaining, float escapeSprintRemaining,
        float sprintMultiplier, float escapeSprintMultiplier, bool shieldBroken)
    {
        if (sequence <= lastAbilityStateSequence) return;
        lastAbilityStateSequence = sequence;
        float age = Mathf.Max(0f, Runner.SimulationTime - sampledAt);
        sprintRemaining = Mathf.Max(0f, sprintRemaining - age);
        invincibilityRemaining = Mathf.Max(0f, invincibilityRemaining - age);
        escapeSprintRemaining = Mathf.Max(0f, escapeSprintRemaining - age);
        ConnectionManager.For(Runner)?.GetComponent<PlayerGameplay>()?.ApplyAbilityState(personalAppleCount,
            shieldCharges, sprintCharges, sprintRemaining, invincibilityRemaining,
            escapeSprintRemaining, sprintMultiplier, escapeSprintMultiplier, shieldBroken);
    }
}
