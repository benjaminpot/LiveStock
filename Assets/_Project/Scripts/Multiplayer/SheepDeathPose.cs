using System.Collections.Generic;
using LiveStock.MotionRecording;
using LiveStock.NpcMotion;
using UnityEngine;
using UnityEngine.Animations.Rigging;

namespace LiveStock.Multiplayer
{
    /// <summary>Local baked-pose playback shared by NPC and VR death components. Never moves a camera or network root.</summary>
    internal sealed class SheepDeathPose
    {
        readonly GameObject root;
        readonly Transform skeletonRoot;
        readonly AnimationClip clip;
        readonly Vector3 offset;
        readonly Transform[] transforms;
        readonly Vector3[] positions, scales;
        readonly Quaternion[] rotations;
        readonly Dictionary<Behaviour, bool> behaviours = new();
        readonly SkinnedMeshRenderer[] skins;
        readonly bool[] offscreenDefaults;
        bool holdingFinalPose;

        internal SheepDeathPose(GameObject root, Transform skeletonRoot, AnimationClip clip, Vector3 offset)
        {
            this.root = root;
            this.skeletonRoot = skeletonRoot;
            this.clip = clip;
            this.offset = offset;
            transforms = root.GetComponentsInChildren<Transform>(true);
            positions = new Vector3[transforms.Length];
            scales = new Vector3[transforms.Length];
            rotations = new Quaternion[transforms.Length];
            for (int i = 0; i < transforms.Length; i++)
            {
                positions[i] = transforms[i].localPosition;
                rotations[i] = transforms[i].localRotation;
                scales[i] = transforms[i].localScale;
            }
            Disable<Animator>();
            Disable<RigBuilder>();
            Disable<RootMotion.SolverManager>();
            Disable<NetworkTargetPose>();
            Disable<SheepAnimationOverlay>();
            Disable<VRRecordingTargetPlayer>();
            Disable<SheepNpcMotionPlayer>();
            Disable<SheepRandomMotionDirector>();
            Disable<AnimalMotionController>();
            Disable<Ursaanimation.CubicFarmAnimals.AnimationController>();
            Disable<VRLiveTargets>();
            Disable<SheepVrAnchorDriver>();
            skins = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            offscreenDefaults = new bool[skins.Length];
            for (int i = 0; i < skins.Length; i++)
            {
                offscreenDefaults[i] = skins[i].updateWhenOffscreen;
                skins[i].updateWhenOffscreen = true;
            }
        }

        void Disable<T>() where T : Behaviour
        {
            foreach (var component in root.GetComponentsInChildren<T>(true))
            {
                behaviours[component] = component.enabled;
                component.enabled = false;
            }
        }

        internal void Sample(float time)
        {
            if (holdingFinalPose || root == null || skeletonRoot == null || clip == null) return;
            Transform t = root.transform;
            Vector3 position = t.localPosition, scale = t.localScale;
            Quaternion rotation = t.localRotation;
            Quaternion recordedRotation;
            try
            {
                clip.SampleAnimation(root, Mathf.Clamp(time, 0f, clip.length));
                recordedRotation = t.localRotation;
            }
            finally
            {
                t.localPosition = position;
                t.localRotation = rotation;
                t.localScale = scale;
            }
            skeletonRoot.localPosition = recordedRotation * skeletonRoot.localPosition + offset;
            skeletonRoot.localRotation = recordedRotation * skeletonRoot.localRotation;
            holdingFinalPose = time >= clip.length;
        }

        internal void Restore()
        {
            for (int i = 0; i < transforms.Length; i++)
            {
                if (transforms[i] == null || transforms[i] == root.transform) continue;
                transforms[i].localPosition = positions[i];
                transforms[i].localRotation = rotations[i];
                transforms[i].localScale = scales[i];
            }
            for (int i = 0; i < skins.Length; i++)
                if (skins[i] != null) skins[i].updateWhenOffscreen = offscreenDefaults[i];
            foreach (var pair in behaviours)
                if (pair.Key != null) pair.Key.enabled = pair.Value;
        }
    }
}
