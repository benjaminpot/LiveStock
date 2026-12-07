using System.Collections.Generic;
using UnityEngine;

#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
#endif

namespace LiveStock.NpcMotion
{
    /// <summary>
    /// NPC 羊的分組動畫播放器。頭部與雙手各有一個 Animator 層，
    /// 從目前分組的清單中各自隨機抽動畫，播完再抽下一個，切換時淡入淡出。
    ///
    /// - 決定「播哪一組」不是這裡的工作，由 Director（目前是 SheepRandomMotionDirector）呼叫 PlayGroup。
    /// - 這個元件不依賴 Fusion；網路端由 NetworkNpcAuthorityGate 讀 TryGetChannel 並在 Client 呼叫 ApplyRemote。
    /// - 動畫清單變更後，需在 Inspector 按「建立／更新 Animator」重新產生層與狀態。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Animator))]
    public sealed class SheepNpcMotionPlayer : MonoBehaviour
    {
        public const byte RestClip = byte.MaxValue;
        private const string RestState = "Rest";
        private static readonly string[] LayerNames = { "NPC Motion Head", "NPC Motion Hands" };
        private static readonly string[] StatePrefixes = { "head", "hands" };

        [SerializeField, Tooltip("共用的分組動畫庫。")]
        private SheepMotionLibrary library;
        [SerializeField, Min(0f), Tooltip("切換動畫時的淡入淡出秒數。")]
        private float fadeSeconds = 0.35f;
        [SerializeField, Tooltip("抽到動畫時從隨機時間點開始播，避免每次都從開頭。")]
        private bool randomStartOffset = true;
        [SerializeField, Min(0.5f), Tooltip("隨機起點至少保留這麼多秒可以播。")]
        private float minPlaySeconds = 4f;

        // 以下由「建立／更新 Animator」寫入；Server 與 Client 用同一份清單，網路才能只傳編號。
        [SerializeField, HideInInspector] private RuntimeAnimatorController preparedController;
        [SerializeField, HideInInspector] private List<AnimationClip> preparedHead = new List<AnimationClip>();
        [SerializeField, HideInInspector] private List<AnimationClip> preparedHands = new List<AnimationClip>();

        private struct ChannelState
        {
            public int layer;
            public byte clip;
            public int slot;
            public float time;
            public float length;
            public int serial;
            public int[][] hashes; // [clip][slot]
            public int restHash;
        }

        private Animator animator;
        private readonly ChannelState[] channels = new ChannelState[2];
        private readonly Dictionary<AnimationClip, int>[] clipLookup =
            { new Dictionary<AnimationClip, int>(), new Dictionary<AnimationClip, int>() };
        private bool initialized;
        private bool ready;
        private bool warned;

        /// <summary>true 時自己抽動畫（Server／單機）；網路 Client 設為 false，只照 Server 的結果播放。</summary>
        public bool AutoPick { get; set; } = true;
        public SheepMotionLibrary Library => library;
        public bool IsReady { get { EnsureInitialized(); return ready; } }
        public int CurrentGroupIndex { get; private set; } = -1;
        public string CurrentGroupName => library != null ? library.GetGroup(CurrentGroupIndex)?.name ?? "" : "";

        private void Awake() => EnsureInitialized();

        private void Update()
        {
            if (!IsReady || !animator.isActiveAndEnabled) return;

            float delta = (animator.updateMode == AnimatorUpdateMode.UnscaledTime ? Time.unscaledDeltaTime : Time.deltaTime)
                          * animator.speed;
            for (int ch = 0; ch < channels.Length; ch++)
            {
                if (channels[ch].clip == RestClip) continue;
                channels[ch].time += delta;
                if (AutoPick && channels[ch].time >= channels[ch].length - fadeSeconds)
                    PickNext(ch);
            }
        }

        /// <summary>切換到指定分組；同組再次呼叫不會重抽。回傳是否成功。</summary>
        public bool PlayGroup(string groupName) => library != null && PlayGroup(library.IndexOf(groupName));

        public bool PlayGroup(int groupIndex, bool restartIfSame = false)
        {
            if (!AutoPick || !IsReady || library.GetGroup(groupIndex) == null) return false;
            if (groupIndex == CurrentGroupIndex && !restartIfSame) return true;

            CurrentGroupIndex = groupIndex;
            for (int ch = 0; ch < channels.Length; ch++) PickNext(ch);
            return true;
        }

        /// <summary>給網路同步讀取：目前播放的動畫編號、已播放到的秒數，以及每次換動畫都會遞增的序號。</summary>
        public bool TryGetChannel(SheepMotionChannel channel, out byte clip, out float time, out int serial)
        {
            ChannelState state = channels[(int)channel];
            clip = state.clip;
            time = state.time;
            serial = state.serial;
            return IsReady;
        }

        /// <summary>Client：記錄 Server 目前的分組（只用於顯示與之後的擴充）。</summary>
        public void SetRemoteGroup(int groupIndex) => CurrentGroupIndex = groupIndex;

        /// <summary>Client：照 Server 傳來的動畫編號與秒數播放。</summary>
        public void ApplyRemote(SheepMotionChannel channel, byte clip, float time)
        {
            if (!IsReady) return;
            int ch = (int)channel;
            if (clip != RestClip && clip >= channels[ch].hashes.Length) clip = RestClip;
            StartClip(ch, clip, time);
        }

        public string GetClipName(SheepMotionChannel channel)
        {
            byte clip = channels[(int)channel].clip;
            List<AnimationClip> list = (int)channel == 0 ? preparedHead : preparedHands;
            return clip == RestClip || clip >= list.Count || list[clip] == null ? RestState : list[clip].name;
        }

        private void PickNext(int ch)
        {
            SheepMotionLibrary.Group group = library.GetGroup(CurrentGroupIndex);
            List<AnimationClip> source = group?.Clips((SheepMotionChannel)ch);
            var candidates = new List<int>();
            if (source != null)
                foreach (AnimationClip clip in source)
                    if (clip != null && clipLookup[ch].TryGetValue(clip, out int index) && !candidates.Contains(index))
                        candidates.Add(index);

            if (candidates.Count == 0)
            {
                StartClip(ch, RestClip, 0f);
                return;
            }

            // 有其他選擇時避免連續抽到同一個動畫。
            if (candidates.Count > 1) candidates.Remove(channels[ch].clip);
            int picked = candidates[UnityEngine.Random.Range(0, candidates.Count)];

            float length = ClipList(ch)[picked].length;
            float offset = randomStartOffset && length > minPlaySeconds + fadeSeconds
                ? UnityEngine.Random.Range(0f, length - minPlaySeconds)
                : 0f;
            StartClip(ch, (byte)picked, offset);
        }

        private void StartClip(int ch, byte clip, float time)
        {
            ref ChannelState state = ref channels[ch];
            if (clip == RestClip)
            {
                bool alreadyResting = state.clip == RestClip && state.serial != 0;
                state.clip = RestClip;
                state.time = 0f;
                state.length = float.PositiveInfinity;
                state.serial++;
                if (!alreadyResting)
                    animator.CrossFadeInFixedTime(state.restHash, fadeSeconds, state.layer, 0f);
                return;
            }

            float length = ClipList(ch)[clip].length;
            time = Mathf.Clamp(time, 0f, Mathf.Max(0f, length - 0.01f));
            // 每個動畫有兩個相同的狀態輪流使用，連續抽到同一個動畫時也能正常淡入淡出。
            state.slot ^= 1;
            state.clip = clip;
            state.time = time;
            state.length = length;
            state.serial++;
            animator.CrossFadeInFixedTime(state.hashes[clip][state.slot], fadeSeconds, state.layer, time);
        }

        private List<AnimationClip> ClipList(int ch) => ch == 0 ? preparedHead : preparedHands;

        private void EnsureInitialized()
        {
            if (initialized) return;
            initialized = true;
            animator = GetComponent<Animator>();
            ready = false;

            if (library == null || preparedController == null || animator.runtimeAnimatorController != preparedController)
            {
                Warn("尚未設定動畫庫，或 Animator 不是「建立／更新 Animator」產生的 controller。");
                return;
            }

            for (int ch = 0; ch < channels.Length; ch++)
            {
                string layerName = LayerNames[ch];
                int layer = animator.GetLayerIndex(layerName);
                if (layer < 0)
                {
                    Warn($"Animator 找不到層 {layerName}，請按「建立／更新 Animator」。");
                    return;
                }

                List<AnimationClip> list = ClipList(ch);
                clipLookup[ch].Clear();
                var hashes = new int[list.Count][];
                for (int i = 0; i < list.Count; i++)
                {
                    hashes[i] = new[]
                    {
                        Animator.StringToHash($"{layerName}.{StateName(ch, i, 0)}"),
                        Animator.StringToHash($"{layerName}.{StateName(ch, i, 1)}")
                    };
                    if (list[i] != null && !clipLookup[ch].ContainsKey(list[i])) clipLookup[ch].Add(list[i], i);
                }

                channels[ch] = new ChannelState
                {
                    layer = layer,
                    clip = RestClip,
                    length = float.PositiveInfinity,
                    hashes = hashes,
                    restHash = Animator.StringToHash($"{layerName}.{RestState}")
                };
            }

            ready = true;
        }

        private void Warn(string message)
        {
            if (warned) return;
            warned = true;
            Debug.LogWarning($"[{name}] SheepNpcMotionPlayer：{message}", this);
        }

        private static string StateName(int ch, int clip, int slot) => $"{StatePrefixes[ch]}{clip:000}_{slot}";

#if UNITY_EDITOR
        private const string ControllerFolder = "Assets/_Project/Generated/SheepMotion/NPC";
        private const string RestClipPrefix = "NPC Rest ";

        public bool EditorIsPrepared()
        {
            var assigned = GetComponent<Animator>().runtimeAnimatorController;
            return library != null && preparedController != null && assigned == preparedController &&
                   preparedHead.SequenceEqual(library.CollectClips(SheepMotionChannel.Head)) &&
                   preparedHands.SequenceEqual(library.CollectClips(SheepMotionChannel.Hands));
        }

        /// <summary>
        /// 複製目前的 Animator Controller（保留原本的 Base Layer），
        /// 加上頭部與雙手兩層：每個動畫兩個狀態，加一個回到預設姿勢的 Rest 狀態。
        /// </summary>
        public static bool EditorPrepare(SheepNpcMotionPlayer player)
        {
            if (player.library == null)
            {
                Debug.LogWarning("請先指定 Sheep Motion Library。", player);
                return false;
            }

            var head = player.library.CollectClips(SheepMotionChannel.Head);
            var hands = player.library.CollectClips(SheepMotionChannel.Hands);
            if (head.Count > SheepMotionLibrary.MaxClipsPerChannel || hands.Count > SheepMotionLibrary.MaxClipsPerChannel)
            {
                Debug.LogWarning($"每個頻道最多 {SheepMotionLibrary.MaxClipsPerChannel} 個動畫。", player);
                return false;
            }

            var animator = player.GetComponent<Animator>();
            var source = animator.runtimeAnimatorController as AnimatorController;
            if (source == null)
            {
                Debug.LogWarning("Animator 需要先指定一般的 Animator Controller（不支援 Override Controller）。", player);
                return false;
            }

            AnimatorController controller = source;
            if (source != player.preparedController)
            {
                if (!AssetDatabase.IsValidFolder(ControllerFolder))
                {
                    Directory.CreateDirectory(ControllerFolder);
                    AssetDatabase.Refresh();
                }
                string destination = AssetDatabase.GenerateUniqueAssetPath($"{ControllerFolder}/{player.gameObject.name} NPC Motion.controller");
                if (!AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(source), destination))
                {
                    Debug.LogWarning("無法複製 Animator Controller。", player);
                    return false;
                }
                controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(destination);
            }

            string controllerPath = AssetDatabase.GetAssetPath(controller);
            for (int i = controller.layers.Length - 1; i > 0; i--)
                if (Array.IndexOf(LayerNames, controller.layers[i].name) >= 0)
                    controller.RemoveLayer(i);
            foreach (var old in AssetDatabase.LoadAllAssetsAtPath(controllerPath).OfType<AnimationClip>().ToList())
                if (old.name.StartsWith(RestClipPrefix, StringComparison.Ordinal))
                    UnityEngine.Object.DestroyImmediate(old, true);

            var lists = new[] { head, hands };
            for (int ch = 0; ch < 2; ch++)
            {
                AnimationClip rest = CreateRestClip(animator.transform, lists[ch], RestClipPrefix + StatePrefixes[ch]);
                AssetDatabase.AddObjectToAsset(rest, controller);

                controller.AddLayer(LayerNames[ch]);
                var layers = controller.layers;
                var layer = layers[layers.Length - 1];
                layer.defaultWeight = 1f;
                layer.blendingMode = AnimatorLayerBlendingMode.Override;

                var restState = layer.stateMachine.AddState(RestState, new Vector3(250f, 0f));
                restState.motion = rest;
                restState.writeDefaultValues = false;
                layer.stateMachine.defaultState = restState;

                for (int i = 0; i < lists[ch].Count; i++)
                {
                    for (int slot = 0; slot < 2; slot++)
                    {
                        var state = layer.stateMachine.AddState(StateName(ch, i, slot), new Vector3(250f + slot * 250f, 70f + i * 55f));
                        state.motion = lists[ch][i];
                        state.writeDefaultValues = false;
                    }
                }
                controller.layers = layers;
            }

            Undo.RecordObjects(new UnityEngine.Object[] { player, animator }, "Prepare Sheep NPC Motion");
            player.preparedController = controller;
            player.preparedHead = head;
            player.preparedHands = hands;
            animator.runtimeAnimatorController = controller;
            EditorUtility.SetDirty(player);
            EditorUtility.SetDirty(animator);
            if (PrefabUtility.IsPartOfPrefabInstance(player))
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(player);
                PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
            }
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssetIfDirty(controller);
            return true;
        }

        /// <summary>以 prefab 目前的 Target 位置做一個靜止動畫，讓空清單的頻道回到預設姿勢，而不是停在最後一格。</summary>
        private static AnimationClip CreateRestClip(Transform root, List<AnimationClip> clips, string clipName)
        {
            var clip = new AnimationClip { name = clipName };
            var paths = new HashSet<string>();
            foreach (var source in clips)
                foreach (var binding in AnimationUtility.GetCurveBindings(source))
                    if (binding.type == typeof(Transform)) paths.Add(binding.path);

            foreach (string path in paths)
            {
                Transform target = string.IsNullOrEmpty(path) ? root : root.Find(path);
                if (target == null) continue;
                Vector3 p = target.localPosition;
                Quaternion r = target.localRotation;
                SetConstant(clip, path, "localPosition.x", p.x);
                SetConstant(clip, path, "localPosition.y", p.y);
                SetConstant(clip, path, "localPosition.z", p.z);
                SetConstant(clip, path, "localRotation.x", r.x);
                SetConstant(clip, path, "localRotation.y", r.y);
                SetConstant(clip, path, "localRotation.z", r.z);
                SetConstant(clip, path, "localRotation.w", r.w);
            }
            clip.EnsureQuaternionContinuity();
            return clip;
        }

        private static void SetConstant(AnimationClip clip, string path, string property, float value) =>
            clip.SetCurve(path, typeof(Transform), property, AnimationCurve.Constant(0f, 1f, value));

        [CustomEditor(typeof(SheepNpcMotionPlayer))]
        private sealed class PlayerInspector : UnityEditor.Editor
        {
            public override void OnInspectorGUI()
            {
                var player = (SheepNpcMotionPlayer)target;
                bool playing = EditorApplication.isPlaying;

                serializedObject.Update();
                using (new EditorGUI.DisabledScope(playing))
                    EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(library)));
                EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(fadeSeconds)));
                EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(randomStartOffset)));
                EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(minPlaySeconds)));
                serializedObject.ApplyModifiedProperties();

                if (!playing)
                {
                    bool prepared = player.EditorIsPrepared();
                    if (!prepared)
                        EditorGUILayout.HelpBox("動畫庫或 Animator 尚未同步，請按下方按鈕。", MessageType.Warning);
                    if (GUILayout.Button(prepared ? "重新建立 Animator" : "建立／更新 Animator"))
                        EditorPrepare(player);
                    EditorGUILayout.LabelField($"頭部動畫 {player.preparedHead.Count} 個、雙手動畫 {player.preparedHands.Count} 個",
                        EditorStyles.miniLabel);
                    return;
                }

                EditorGUILayout.Space();
                EditorGUILayout.LabelField("目前播放", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("分組", string.IsNullOrEmpty(player.CurrentGroupName) ? "-" : player.CurrentGroupName);
                EditorGUILayout.LabelField("頭部", player.GetClipName(SheepMotionChannel.Head));
                EditorGUILayout.LabelField("雙手", player.GetClipName(SheepMotionChannel.Hands));

                if (player.library != null && player.AutoPick)
                {
                    EditorGUILayout.LabelField("手動切換分組", EditorStyles.boldLabel);
                    for (int i = 0; i < player.library.GroupCount; i++)
                    {
                        var group = player.library.GetGroup(i);
                        if (group != null && GUILayout.Button(group.name))
                            player.PlayGroup(i, true);
                    }
                }
                Repaint();
            }
        }
#endif
    }
}
