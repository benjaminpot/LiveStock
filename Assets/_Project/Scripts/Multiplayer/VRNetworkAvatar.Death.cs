using Fusion;
using LiveStock.Multiplayer;
using LiveStock.MotionRecording;
using UnityEngine;
using UnityEngine.Animations.Rigging;

public sealed partial class VRNetworkAvatar
{
    [Networked, OnChangedRender(nameof(ApplyDeathPresentation))]
    public NetworkBool IsDying { get; private set; }
    [Networked] public int DeathStartTick { get; private set; }
    [Header("Death / victory animation model binding")]
    [SerializeField, Tooltip("Model root matching the baked clip's paths; separate from the network/player root.")]
    Transform deathAnimationRoot;
    [SerializeField] Transform deathSkeletonRoot;
    SheepDeathPose deathPose;
    MapNetworkSetup deathMap;
    Animator victoryAnimator;
    RuntimeAnimatorController previousVictoryController;
    float previousVictorySpeed;
    bool victoryActive, previousVictoryEnabled, previousVictoryRootMotion;
    int victoryEndTick, victoryAttemptTick = int.MinValue;
    Transform[] victoryTransforms;
    Vector3[] victoryPositions;
    Quaternion[] victoryRotations;
    readonly System.Collections.Generic.Dictionary<UnityEngine.Behaviour, bool> victoryBehaviours = new();
    SkinnedMeshRenderer[] victorySkins;
    bool[] victoryOffscreenDefaults;
    RigBuilder victoryRig;
    Transform[] victoryTargets, victoryTargetParents;
    int[] victoryTargetSiblingIndices;
    Vector3[] victoryTargetPositions, victoryTargetScales;
    Quaternion[] victoryTargetRotations;
    static readonly int VictoryAnimationState = Animator.StringToHash("Base Layer.Victory");

    void Update()
    {
        if (Object == null || !Object.IsValid) return;
        var round = LobbySessionState.For(Runner);
        bool won = !IsDying && round != null && round.Phase == LobbySessionState.SessionPhase.Ended
            && round.Winner == LobbySessionState.RoundWinner.VRPlayers;
        if (!won || (victoryActive && victoryEndTick != round.RoundEndTick)) EndVictoryPresentation();
        if (!won) { victoryAttemptTick = int.MinValue; return; }
        if (deathMap == null) deathMap = FlowSceneMarker.For(Runner)?.GetComponent<MapNetworkSetup>();
        if (deathMap == null || deathMap.NpcVictoryClip == null || deathMap.NpcVictoryController == null
            || deathMap.NpcVictoryClip.length <= 0f || deathAnimationRoot == null) return;
        if (!victoryActive)
        {
            if (victoryAttemptTick == round.RoundEndTick) return;
            victoryAttemptTick = round.RoundEndTick;
            BeginVictoryPresentation(round.RoundEndTick);
        }
        if (!victoryActive) return;
        // Use the same controller, clip, loop, speed and authoritative round clock as the NPCs.
        float time = Mathf.Max(0f, (Runner.Tick.Raw - victoryEndTick) * Runner.DeltaTime)
            * deathMap.NpcResultPlaybackSpeed;
        float length = deathMap.NpcVictoryClip.length;
        time = deathMap.LoopNpcVictory ? Mathf.Repeat(time, length) : Mathf.Min(time, length);
        victoryAnimator.Play(VictoryAnimationState, 0, time / length);
    }

    void BeginVictoryPresentation(int endTick)
    {
        victoryAnimator = deathAnimationRoot.GetComponent<Animator>();
        victoryRig = deathAnimationRoot.GetComponent<RigBuilder>();
        if (victoryAnimator == null || victoryRig == null || !victoryRig.enabled
            || targets == null || !targets.IsConfigured) return;
        // The VR targets live under its remote TrackingSpace; the existing NPC clip binds these exact
        // model-relative paths instead. Move the same visual targets temporarily, preserving IK references.
        var danceParents = new[] { deathAnimationRoot.Find("HeadRig"),
            deathAnimationRoot.Find("ArmRig L/ArmMover"), deathAnimationRoot.Find("ArmRig R/ArmMover") };
        victoryTargets = new[] { targets.HeadTarget, targets.LeftTarget, targets.RightTarget };
        var targetNames = new[] { "Target", "Target L", "TargetR" };
        for (int i = 0; i < 3; i++)
            if (danceParents[i] == null || victoryTargets[i].name != targetNames[i]
                || (danceParents[i].Find(targetNames[i]) != null
                    && danceParents[i].Find(targetNames[i]) != victoryTargets[i])) return;
        victoryTransforms = deathAnimationRoot.GetComponentsInChildren<Transform>(true);
        victoryPositions = new Vector3[victoryTransforms.Length];
        victoryRotations = new Quaternion[victoryTransforms.Length];
        for (int i = 0; i < victoryTransforms.Length; i++)
        {
            victoryPositions[i] = victoryTransforms[i].localPosition;
            victoryRotations[i] = victoryTransforms[i].localRotation;
        }
        previousVictoryController = victoryAnimator.runtimeAnimatorController;
        previousVictorySpeed = victoryAnimator.speed;
        previousVictoryEnabled = victoryAnimator.enabled;
        previousVictoryRootMotion = victoryAnimator.applyRootMotion;
        victoryEndTick = endTick;
        victoryActive = true;
        DisableForVictory(targets);
        victoryTargetParents = new Transform[3];
        victoryTargetSiblingIndices = new int[3];
        victoryTargetPositions = new Vector3[3];
        victoryTargetScales = new Vector3[3];
        victoryTargetRotations = new Quaternion[3];
        for (int i = 0; i < 3; i++)
        {
            var target = victoryTargets[i];
            victoryTargetParents[i] = target.parent;
            victoryTargetSiblingIndices[i] = target.GetSiblingIndex();
            victoryTargetPositions[i] = target.localPosition;
            victoryTargetRotations[i] = target.localRotation;
            victoryTargetScales[i] = target.localScale;
            target.SetParent(danceParents[i], true);
        }
        foreach (var behaviour in deathAnimationRoot.GetComponentsInChildren<UnityEngine.Behaviour>(true))
            if (behaviour is VRRecordingTargetPlayer or VRLiveTargets or SheepVrAnchorDriver
                or SheepAnimationOverlay or AnimalMotionController
                or Ursaanimation.CubicFarmAnimals.AnimationController)
                DisableForVictory(behaviour);
        victorySkins = deathAnimationRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        victoryOffscreenDefaults = new bool[victorySkins.Length];
        for (int i = 0; i < victorySkins.Length; i++)
        {
            victoryOffscreenDefaults[i] = victorySkins[i].updateWhenOffscreen;
            victorySkins[i].updateWhenOffscreen = true;
        }
        // Animate the remote visual model only. Its existing RigBuilder still solves the three animated
        // targets; neither the network root nor the local tracked XR rig is driven by the dance.
        victoryAnimator.applyRootMotion = false;
        victoryAnimator.runtimeAnimatorController = deathMap.NpcVictoryController;
        victoryAnimator.speed = 0f;
        victoryAnimator.enabled = true;
        // Rebind the existing runtime animation graph after changing the targets' model-relative paths.
        if (!victoryRig.Build()) EndVictoryPresentation();
    }

    void DisableForVictory(UnityEngine.Behaviour behaviour)
    {
        if (behaviour == null || victoryBehaviours.ContainsKey(behaviour)) return;
        victoryBehaviours.Add(behaviour, behaviour.enabled);
        behaviour.enabled = false;
    }

    void EndVictoryPresentation()
    {
        if (!victoryActive) return;
        victoryActive = false;
        for (int i = 0; i < victoryTransforms.Length; i++)
        {
            if (victoryTransforms[i] == null || victoryTransforms[i] == deathAnimationRoot) continue;
            victoryTransforms[i].localPosition = victoryPositions[i];
            victoryTransforms[i].localRotation = victoryRotations[i];
        }
        if (victoryAnimator != null)
        {
            victoryAnimator.runtimeAnimatorController = previousVictoryController;
            victoryAnimator.speed = previousVictorySpeed;
            victoryAnimator.applyRootMotion = previousVictoryRootMotion;
            victoryAnimator.enabled = previousVictoryEnabled;
        }
        for (int i = 0; i < victoryTargets.Length; i++)
        {
            var target = victoryTargets[i];
            if (target == null) continue;
            target.SetParent(victoryTargetParents[i], false);
            target.SetSiblingIndex(victoryTargetSiblingIndices[i]);
            target.localPosition = victoryTargetPositions[i];
            target.localRotation = victoryTargetRotations[i];
            target.localScale = victoryTargetScales[i];
        }
        if (victoryRig != null && victoryRig.isActiveAndEnabled) victoryRig.Build();
        for (int i = 0; i < victorySkins.Length; i++)
            if (victorySkins[i] != null) victorySkins[i].updateWhenOffscreen = victoryOffscreenDefaults[i];
        foreach (var pair in victoryBehaviours)
            if (pair.Key != null) pair.Key.enabled = pair.Value;
        victoryBehaviours.Clear();
    }

    void OnDisable() => EndVictoryPresentation();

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
