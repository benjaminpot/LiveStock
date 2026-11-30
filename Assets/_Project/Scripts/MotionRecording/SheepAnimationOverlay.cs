using System.Collections.Generic;
using UnityEngine;

#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
#endif

namespace LiveStock.MotionRecording
{
    /// <summary>Plays the checked clips on independent Animator layers without restarting the base motion.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Animator))]
    public sealed class SheepAnimationOverlay : MonoBehaviour
    {
        private const string LayerPrefix = "Sheep Overlay ";
        private const string StateName = "Clip";

#if UNITY_EDITOR
        [SerializeField, Tooltip("Folder containing the .anim assets to add, including subfolders.")]
        private DefaultAsset animationFolder;
#endif

        [SerializeField, Tooltip("Clips available to check. Use clips that animate the targets you want to override.")]
        private List<AnimationClip> clips = new List<AnimationClip>();
        [SerializeField, HideInInspector] private List<AnimationClip> selectedClips = new List<AnimationClip>();
        [SerializeField, Min(0f), Tooltip("Seconds to fade in or out when a clip is checked or unchecked.")]
        private float fadeSeconds = 0.2f;
        [SerializeField, Range(0f, 1f), Tooltip("Maximum weight of each checked clip.")]
        private float layerWeight = 1f;
        [SerializeField, HideInInspector] private RuntimeAnimatorController preparedController;
        [SerializeField, HideInInspector] private List<AnimationClip> preparedClips = new List<AnimationClip>();

        private Animator animator;
        private int[] layers;
        private int[] states;
        private bool[] wasSelected;

        private void OnEnable()
        {
            animator = GetComponent<Animator>();
            if (preparedController == null || animator.runtimeAnimatorController != preparedController)
                return;

            int count = preparedClips.Count;
            layers = new int[count];
            states = new int[count];
            wasSelected = new bool[count];
            for (int i = 0; i < count; i++)
            {
                string layerName = LayerPrefix + i;
                layers[i] = animator.GetLayerIndex(layerName);
                states[i] = Animator.StringToHash(layerName + "." + StateName);
            }
        }

        private void Update()
        {
            if (layers == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController != preparedController)
                return;

            float delta = animator.updateMode == AnimatorUpdateMode.UnscaledTime ? Time.unscaledDeltaTime : Time.deltaTime;
            for (int i = 0; i < layers.Length; i++)
            {
                int layer = layers[i];
                if (layer < 0) continue;

                bool selected = selectedClips.Contains(preparedClips[i]);
                if (selected && !wasSelected[i])
                    animator.Play(states[i], layer, 0f);
                wasSelected[i] = selected;

                float targetWeight = selected ? layerWeight : 0f;
                float weight = animator.GetLayerWeight(layer);
                float next = fadeSeconds > 0f ? Mathf.MoveTowards(weight, targetWeight, delta / fadeSeconds) : targetWeight;
                if (next != weight) animator.SetLayerWeight(layer, next);
            }
        }

        private void OnDisable()
        {
            if (layers == null) return;
            if (animator != null && animator.runtimeAnimatorController == preparedController)
            {
                foreach (int layer in layers)
                    if (layer >= 0) animator.SetLayerWeight(layer, 0f);
            }
            layers = null;
        }

#if UNITY_EDITOR
        [CustomEditor(typeof(SheepAnimationOverlay))]
        private sealed class OverlayInspector : UnityEditor.Editor
        {
            public override void OnInspectorGUI()
            {
                serializedObject.Update();
                var sheep = (SheepAnimationOverlay)target;
                var folder = serializedObject.FindProperty("animationFolder");
                var clipsProperty = serializedObject.FindProperty("clips");
                bool playing = EditorApplication.isPlayingOrWillChangePlaymode;

                using (new EditorGUI.DisabledScope(playing))
                {
                    EditorGUILayout.PropertyField(folder);
                    EditorGUILayout.PropertyField(clipsProperty, true);
                }
                EditorGUILayout.PropertyField(serializedObject.FindProperty("fadeSeconds"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("layerWeight"));
                serializedObject.ApplyModifiedProperties();

                using (new EditorGUI.DisabledScope(playing))
                {
                    string folderPath = AssetDatabase.GetAssetPath(folder.objectReferenceValue);
                    using (new EditorGUI.DisabledScope(!AssetDatabase.IsValidFolder(folderPath)))
                    {
                        if (GUILayout.Button("匯入資料夾內的 .anim"))
                        {
                            ImportFolder(folderPath, clipsProperty);
                            serializedObject.ApplyModifiedProperties();
                            Prepare(sheep);
                            serializedObject.Update();
                        }
                    }

                    if (!IsPrepared(sheep) && GUILayout.Button("更新 Animator 疊加層"))
                    {
                        serializedObject.ApplyModifiedProperties();
                        Prepare(sheep);
                        serializedObject.Update();
                    }
                }

                if (!IsPrepared(sheep))
                    EditorGUILayout.HelpBox("清單變更後，按「更新 Animator 疊加層」讓勾選項目生效。", MessageType.Info);

                EditorGUILayout.Space();
                EditorGUILayout.LabelField("勾選要播放的動畫", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("可複選。同一個部位以清單較下方的動畫優先。", EditorStyles.wordWrappedMiniLabel);
                var selected = serializedObject.FindProperty("selectedClips");
                foreach (var clip in AvailableClips(sheep))
                {
                    int index = IndexOf(selected, clip);
                    bool active = index >= 0;
                    if (EditorGUILayout.ToggleLeft(clip.name, active) == active) continue;
                    if (active)
                        RemoveAt(selected, index);
                    else
                        Append(selected, clip);
                }
                serializedObject.ApplyModifiedProperties();

                var oldPlayer = sheep.GetComponent<VRRecordingTargetPlayer>();
                if (oldPlayer != null && oldPlayer.enabled)
                    EditorGUILayout.HelpBox("舊錄檔播放器也會寫入 IK Target。改用 Animator 的羊應停用舊播放器。", MessageType.Warning);
            }
        }

        /// <summary>Imports authored clips from the folder without duplicating existing references.</summary>
        private static void ImportFolder(string folderPath, SerializedProperty destination)
        {
            var paths = AssetDatabase.FindAssets("t:AnimationClip", new[] { folderPath })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => string.Equals(Path.GetExtension(path), ".anim", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

            foreach (string path in paths)
            {
                var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                if (CanPlay(clip) && IndexOf(destination, clip) < 0) Append(destination, clip);
            }
        }

        private static int IndexOf(SerializedProperty list, AnimationClip clip)
        {
            for (int i = 0; i < list.arraySize; i++)
                if (list.GetArrayElementAtIndex(i).objectReferenceValue == clip) return i;
            return -1;
        }

        private static void Append(SerializedProperty list, AnimationClip clip)
        {
            int index = list.arraySize;
            list.InsertArrayElementAtIndex(index);
            list.GetArrayElementAtIndex(index).objectReferenceValue = clip;
        }

        private static void RemoveAt(SerializedProperty list, int index)
        {
            list.GetArrayElementAtIndex(index).objectReferenceValue = null;
            list.DeleteArrayElementAtIndex(index);
        }

        private static bool CanPlay(AnimationClip clip) => clip != null && !clip.legacy && clip.length > 0f;

        private static IEnumerable<AnimationClip> AvailableClips(SheepAnimationOverlay sheep) =>
            sheep.clips.Where(CanPlay).Distinct();

        private static bool IsPrepared(SheepAnimationOverlay sheep) =>
            sheep.preparedController != null &&
            sheep.GetComponent<Animator>().runtimeAnimatorController == sheep.preparedController &&
            sheep.preparedClips.SequenceEqual(AvailableClips(sheep));

        /// <summary>Builds the layers in a controller copy, preserving the sheep's existing base states.</summary>
        private static void Prepare(SheepAnimationOverlay sheep)
        {
            if (IsPrepared(sheep)) return;
            var animator = sheep.GetComponent<Animator>();
            var assigned = animator.runtimeAnimatorController;
            var existingOverrides = assigned as AnimatorOverrideController;
            var source = (existingOverrides != null ? existingOverrides.runtimeAnimatorController : assigned) as AnimatorController;
            if (source == null)
            {
                Debug.LogWarning("Assign an Animator Controller before preparing the overlays.", sheep);
                return;
            }

            var controller = source;
            RuntimeAnimatorController configured = assigned;
            if (assigned != sheep.preparedController)
            {
                string sourcePath = AssetDatabase.GetAssetPath(source);
                string folder = sourcePath.StartsWith("Assets/", StringComparison.Ordinal)
                    ? Path.GetDirectoryName(sourcePath).Replace('\\', '/') : "Assets";
                string destination = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{sheep.name} Manual Overlay.controller");
                if (!AssetDatabase.CopyAsset(sourcePath, destination))
                {
                    Debug.LogWarning("Could not create the overlay controller copy.", sheep);
                    return;
                }

                controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(destination);
                configured = controller;
                if (existingOverrides != null)
                {
                    var entries = new List<KeyValuePair<AnimationClip, AnimationClip>>(existingOverrides.overridesCount);
                    existingOverrides.GetOverrides(entries);
                    var overrideCopy = new AnimatorOverrideController(controller);
                    overrideCopy.ApplyOverrides(entries);
                    AssetDatabase.CreateAsset(overrideCopy,
                        AssetDatabase.GenerateUniqueAssetPath($"{folder}/{sheep.name} Manual Overlay.overrideController"));
                    configured = overrideCopy;
                }
            }

            for (int i = controller.layers.Length - 1; i > 0; i--)
            {
                string name = controller.layers[i].name;
                if (name == "Sheep Animation Overlay" || name.StartsWith(LayerPrefix, StringComparison.Ordinal))
                    controller.RemoveLayer(i);
            }

            var available = AvailableClips(sheep).ToList();
            for (int i = 0; i < available.Count; i++)
            {
                controller.AddLayer(LayerPrefix + i);
                var layers = controller.layers;
                var layer = layers[layers.Length - 1];
                layer.defaultWeight = 0f;
                var state = layer.stateMachine.AddState(StateName);
                state.motion = available[i];
                state.writeDefaultValues = false;
                layer.stateMachine.defaultState = state;
                controller.layers = layers;
            }

            Undo.RecordObjects(new UnityEngine.Object[] { sheep, animator }, "Prepare Manual Sheep Overlays");
            sheep.preparedController = configured;
            sheep.preparedClips = available;
            sheep.selectedClips.RemoveAll(clip => !available.Contains(clip));
            animator.runtimeAnimatorController = configured;
            PrefabUtility.RecordPrefabInstancePropertyModifications(sheep);
            PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
            AssetDatabase.SaveAssetIfDirty(controller);
            if (configured != controller) AssetDatabase.SaveAssetIfDirty(configured);
        }
#endif
    }
}

