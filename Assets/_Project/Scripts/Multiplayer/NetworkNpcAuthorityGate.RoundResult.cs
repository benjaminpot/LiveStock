using System.Collections.Generic;
using LiveStock.MotionRecording;
using UnityEngine;
using UnityEngine.Animations.Rigging;

namespace LiveStock.Multiplayer
{
    // Presentation is local on each peer; only the existing winner and end tick are replicated.
    public sealed partial class NetworkNpcAuthorityGate
    {
        MapNetworkSetup resultMap;
        LobbySessionState resultRound;
        AnimationClip resultClip;
        Animator resultAnimator;
        RuntimeAnimatorController previousController;
        float previousAnimatorSpeed;
        bool previousRootMotion, previousAnimatorEnabled;
        bool presentingResult, resultIsVictory, defeatPoseHeld;
        SkinnedMeshRenderer[] resultSkins;
        bool[] previousOffscreenUpdates;
        int presentingEndTick;
        Transform resultBase;
        Transform[] resultTransforms;
        Vector3[] previousPositions, previousScales;
        Quaternion[] previousRotations;
        readonly Dictionary<Behaviour, bool> resultBehaviourDefaults = new();
        static readonly int VictoryState = Animator.StringToHash("Base Layer.Victory");

        bool HasConfiguredRoundResult()
        {
            if (Object == null || !Object.IsValid || Runner == null) return false;
            resultRound = LobbySessionState.For(Runner);
            if (resultRound == null || resultRound.Phase != LobbySessionState.SessionPhase.Ended) return false;
            if (resultMap == null)
                resultMap = FlowSceneMarker.For(Runner)?.GetComponent<MapNetworkSetup>();
            if (resultMap == null) return false;
            return resultRound.Winner == LobbySessionState.RoundWinner.VRPlayers
                ? resultMap.NpcVictoryClip != null && resultMap.NpcVictoryController != null
                : resultRound.Winner == LobbySessionState.RoundWinner.Hunters && resultMap.NpcDefeatClip != null;
        }

        void Update()
        {
            if (!HasConfiguredRoundResult())
            {
                if (presentingResult) RestoreRoundPresentation();
                return;
            }
            bool victory = resultRound.Winner == LobbySessionState.RoundWinner.VRPlayers;
            if (presentingResult && (presentingEndTick != resultRound.RoundEndTick || victory != resultIsVictory))
                RestoreRoundPresentation();
            if (!presentingResult) BeginRoundPresentation(victory);
            if (!presentingResult || !resultIsVictory) return;

            // The normal Animator/rig update then solves the animated IK targets on every peer.
            float time = ResultTime();
            if (resultMap.LoopNpcVictory) time = Mathf.Repeat(time, resultClip.length);
            else time = Mathf.Min(time, resultClip.length);
            resultAnimator.Play(VictoryState, 0, time / resultClip.length);
        }

        float ResultTime() => Mathf.Max(0f, (Runner.Tick.Raw - presentingEndTick) * Runner.DeltaTime)
            * resultMap.NpcResultPlaybackSpeed;

        void BeginRoundPresentation(bool victory)
        {
            resultAnimator = GetComponent<Animator>();
            resultBase = transform.Find("Base_joint");
            resultClip = victory ? resultMap.NpcVictoryClip : resultMap.NpcDefeatClip;
            if (resultAnimator == null || resultBase == null || resultClip == null || resultClip.length <= 0f) return;
            EndNormalDeathPose();
            CacheReferences();
            CachePresentation();
            resultTransforms = GetComponentsInChildren<Transform>(true);
            previousPositions = new Vector3[resultTransforms.Length];
            previousRotations = new Quaternion[resultTransforms.Length];
            previousScales = new Vector3[resultTransforms.Length];
            for (int i = 0; i < resultTransforms.Length; i++)
            {
                previousPositions[i] = resultTransforms[i].localPosition;
                previousRotations[i] = resultTransforms[i].localRotation;
                previousScales[i] = resultTransforms[i].localScale;
            }
            previousController = resultAnimator.runtimeAnimatorController;
            previousAnimatorSpeed = resultAnimator.speed;
            previousRootMotion = resultAnimator.applyRootMotion;
            previousAnimatorEnabled = resultAnimator.enabled;
            resultSkins = GetComponentsInChildren<SkinnedMeshRenderer>(true);
            previousOffscreenUpdates = new bool[resultSkins.Length];
            for (int i = 0; i < resultSkins.Length; i++)
            {
                previousOffscreenUpdates[i] = resultSkins[i].updateWhenOffscreen;
                resultSkins[i].updateWhenOffscreen = true;
            }
            defeatPoseHeld = false;
            resultIsVictory = victory;
            presentingEndTick = resultRound.RoundEndTick;
            presentingResult = true;

            DisableForResult(animalNpc);
            if (navMeshAgent != null && navMeshAgent.enabled && navMeshAgent.isOnNavMesh)
            {
                navMeshAgent.isStopped = true;
                navMeshAgent.ResetPath();
            }
            DisableForResult(navMeshAgent);
            DisableForResult(motionController);
            DisableForResult(playback);
            DisableForResult(sheepMotion);
            DisableForResult(motionDirector);
            DisableForResult(targetPose);
            foreach (var overlay in GetComponentsInChildren<SheepAnimationOverlay>(true)) DisableForResult(overlay);
            foreach (var collider in colliders) if (collider != null) collider.enabled = false;
            SetHitFlash(false);
            SetRendererVisibility(true); // Includes NPCs temporarily hidden when the round ended.
            if (hitAudioSource != null) hitAudioSource.Stop();
            resultAnimator.applyRootMotion = false;
            if (victory)
            {
                resultAnimator.runtimeAnimatorController = resultMap.NpcVictoryController;
                resultAnimator.speed = 0f;
                resultAnimator.enabled = true;
            }
            else
            {
                // Baked bone poses must not be overwritten by either animation or IK.
                foreach (var rig in GetComponentsInChildren<RigBuilder>(true)) DisableForResult(rig);
                foreach (var solver in GetComponentsInChildren<RootMotion.SolverManager>(true)) DisableForResult(solver);
                resultAnimator.enabled = false;
            }
        }

        void DisableForResult(Behaviour component)
        {
            if (component == null || resultBehaviourDefaults.ContainsKey(component)) return;
            resultBehaviourDefaults.Add(component, component.enabled);
            component.enabled = false;
        }

        void LateUpdate()
        {
            if (!presentingResult)
            {
                SampleNormalDeathPose();
                return;
            }
            if (!presentingResult || resultIsVictory || defeatPoseHeld || Object == null || !Object.IsValid) return;
            // Sample the complete baked pose, then retain this NPC's network root and heading.
            Vector3 position = transform.localPosition, scale = transform.localScale;
            Quaternion rotation = transform.localRotation;
            float time = Mathf.Min(ResultTime(), resultClip.length);
            resultClip.SampleAnimation(gameObject, time);
            Quaternion recordedRotation = transform.localRotation;
            transform.localPosition = position;
            transform.localRotation = rotation;
            transform.localScale = scale;
            resultBase.localPosition = recordedRotation * resultBase.localPosition + resultMap.NpcDefeatOffset;
            resultBase.localRotation = recordedRotation * resultBase.localRotation;
            // No remaining bone writers: retain the last sample without repeatedly evaluating the full clip.
            defeatPoseHeld = time >= resultClip.length;
        }

        void RestoreRoundPresentation()
        {
            presentingResult = false;
            for (int i = 0; i < resultTransforms.Length; i++)
            {
                // Never restore the authoritative root to the place it occupied at round end.
                if (resultTransforms[i] == null || resultTransforms[i] == transform) continue;
                resultTransforms[i].localPosition = previousPositions[i];
                resultTransforms[i].localRotation = previousRotations[i];
                resultTransforms[i].localScale = previousScales[i];
            }
            for (int i = 0; i < resultSkins.Length; i++)
                if (resultSkins[i] != null) resultSkins[i].updateWhenOffscreen = previousOffscreenUpdates[i];
            resultAnimator.runtimeAnimatorController = previousController;
            resultAnimator.speed = previousAnimatorSpeed;
            resultAnimator.applyRootMotion = previousRootMotion;
            resultAnimator.enabled = previousAnimatorEnabled;
            foreach (var pair in resultBehaviourDefaults)
                if (pair.Key != null) pair.Key.enabled = pair.Value;
            resultBehaviourDefaults.Clear();
            ApplyLifeState();
            resultClip = null;
        }
    }
}
