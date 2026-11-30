using UnityEngine;

#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
#endif

namespace LiveStock.MotionRecording
{
    /// <summary>Captures the VR sheep's IK motion as an AnimationClip for a V6 NPC sheep.</summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(9000)]
    public sealed class SheepAnimationRecorder : MonoBehaviour
    {
#if UNITY_EDITOR
        [Flags]
        private enum BodyParts
        {
            Head = 1,
            LeftFrontFoot = 2,
            RightFrontFoot = 4
        }

        private const string NpcPrefabPath = "Assets/_Project/Prefabs/Multiplayer/NPC_sheep_V6.prefab";
        private const string DefaultOutputFolder = "Assets/_Project/Generated/SheepMotion/NewRecordings";
        private static readonly string[] NpcTargetPaths =
        {
            "HeadRig/Target", "ArmRig L/ArmMover/Target L", "ArmRig R/ArmMover/TargetR"
        };

        [Header("VR 來源與 NPC 目標")]
        [SerializeField] private Transform vrSheepRoot;
        [SerializeField] private Transform vrHeadTarget;
        [SerializeField] private Transform vrLeftFrontFootTarget;
        [SerializeField] private Transform vrRightFrontFootTarget;
        [SerializeField, Tooltip("指定 NPC 的 Animator 根節點，用來取得中立姿勢和匯出的 IK 路徑。")]
        private Animator npcAnimator;

        [Header("錄製")]
        [SerializeField] private string clipName = "look_left_01";
        [SerializeField, Tooltip("只有勾選的部位會寫入動畫曲線。")]
        private BodyParts bodyParts = BodyParts.Head;
        [SerializeField, Min(0f), Tooltip("按開始後的準備時間。倒數結束時請保持中立姿勢。")]
        private float countdownSeconds = 3f;
        [SerializeField, Min(0f), Tooltip("錄製秒數。設為 0 時由你手動停止。")]
        private float durationSeconds = 6f;
        [SerializeField, Range(15, 90), Tooltip("輸出曲線的取樣率。")]
        private int samplesPerSecond = 60;

        [Header("匯出")]
        [SerializeField, Tooltip("留空時輸出到 Assets/_Project/Generated/SheepMotion/NewRecordings。")]
        private DefaultAsset outputFolder;
        [SerializeField, Tooltip("要匯出的起訖秒數。終點設為 0 時保留到錄製結束。")]
        private Vector2 exportRange;
        [SerializeField, Tooltip("循環播放。適合首尾姿勢接近的步態或咀嚼片段。")]
        private bool loop;

        private sealed class Track
        {
            public Transform Source;
            public string Path;
            public Vector3 RestPosition;
            public Quaternion RestRotation;
            public Matrix4x4 NpcRootToParent;
            public Quaternion NpcRootRotationInParent;
            public Pose Neutral;
            public readonly List<Pose> Samples = new List<Pose>();
        }

        private readonly List<Track> tracks = new List<Track>(3);
        private readonly List<float> times = new List<float>();
        private Transform captureRoot;
        private double startTime;
        private bool recording;
        private bool takeReady;
        private AnimationClip lastExport;

        private void Reset()
        {
            vrSheepRoot = transform.Find("SK_Sheep_white_V6");
            vrHeadTarget = transform.Find("TrackingSpace/CenterEyeAnchor/Target");
            vrLeftFrontFootTarget = transform.Find("TrackingSpace/LeftHandAnchor/Target L");
            vrRightFrontFootTarget = transform.Find("TrackingSpace/RightHandAnchor/TargetR");
            npcAnimator = AssetDatabase.LoadAssetAtPath<GameObject>(NpcPrefabPath)?.GetComponent<Animator>();
        }

        /// <summary>Validates the selected rig targets and starts the countdown in Play Mode.</summary>
        [ContextMenu("開始錄製")]
        public void StartCapture()
        {
            if (!Application.isPlaying || recording) return;
            if (vrSheepRoot == null || npcAnimator == null || bodyParts == 0)
            {
                Debug.LogWarning("請指定 VR 羊根節點、NPC Animator，並勾選至少一個要錄製的部位。", this);
                return;
            }

            var selectedTracks = new List<Track>(3);
            Transform[] sources = { vrHeadTarget, vrLeftFrontFootTarget, vrRightFrontFootTarget };
            Transform npcRoot = npcAnimator.transform;
            for (int i = 0; i < sources.Length; i++)
            {
                if ((bodyParts & (BodyParts)(1 << i)) == 0) continue;
                Transform destination = npcRoot.Find(NpcTargetPaths[i]);
                if (sources[i] == null || !sources[i].gameObject.activeInHierarchy || destination == null)
                {
                    Debug.LogWarning($"這條軌道缺少啟用中的 VR Target 或 NPC 路徑：{NpcTargetPaths[i]}", this);
                    return;
                }

                selectedTracks.Add(new Track
                {
                    Source = sources[i],
                    Path = NpcTargetPaths[i],
                    RestPosition = npcRoot.InverseTransformPoint(destination.position),
                    RestRotation = Quaternion.Inverse(npcRoot.rotation) * destination.rotation,
                    NpcRootToParent = destination.parent.worldToLocalMatrix * npcRoot.localToWorldMatrix,
                    NpcRootRotationInParent = Quaternion.Inverse(destination.parent.rotation) * npcRoot.rotation
                });
            }

            captureRoot = vrSheepRoot;
            tracks.Clear();
            tracks.AddRange(selectedTracks);
            times.Clear();
            takeReady = false;
            recording = true;
            startTime = Time.realtimeSinceStartupAsDouble + countdownSeconds;
        }

        private void LateUpdate()
        {
            if (!recording) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < startTime) return;
            if (times.Count == 0) startTime = now;

            if (captureRoot == null || tracks.Exists(track => track.Source == null || !track.Source.gameObject.activeInHierarchy))
            {
                recording = false;
                Debug.LogWarning("錄製期間失去 VR Target，請確認 Rig 後重新錄製。", this);
                return;
            }

            float time = (float)(now - startTime);
            if (times.Count > 0 && time <= times[times.Count - 1]) return;
            foreach (Track track in tracks)
            {
                var pose = new Pose(captureRoot.InverseTransformPoint(track.Source.position),
                    Quaternion.Inverse(captureRoot.rotation) * track.Source.rotation);
                if (times.Count == 0) track.Neutral = pose;
                track.Samples.Add(new Pose(
                    track.NpcRootToParent.MultiplyPoint3x4(track.RestPosition + pose.position - track.Neutral.position),
                    track.NpcRootRotationInParent * pose.rotation * Quaternion.Inverse(track.Neutral.rotation) * track.RestRotation));
            }
            times.Add(time);

            if (durationSeconds > 0f && time >= durationSeconds) StopAndExport();
        }

        /// <summary>Stops the current take and writes the selected time range as a new .anim file.</summary>
        [ContextMenu("停止並匯出")]
        public void StopAndExport()
        {
            if (!recording) return;
            recording = false;
            takeReady = times.Count >= 2;
            if (takeReady) ExportLastTake();
        }

        /// <summary>Exports another range of the same take until a new capture is started.</summary>
        private void ExportLastTake()
        {
            float recordedEnd = times[times.Count - 1];
            float start = Mathf.Clamp(exportRange.x, 0f, recordedEnd);
            float end = exportRange.y > 0f ? Mathf.Min(exportRange.y, recordedEnd) : recordedEnd;
            if (end <= start)
            {
                Debug.LogWarning("匯出終點必須晚於起點，並包含在這次錄製中。", this);
                return;
            }

            string name = clipName.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                Debug.LogWarning("請輸入有效的動畫名稱。", this);
                return;
            }

            string folder = outputFolder != null ? AssetDatabase.GetAssetPath(outputFolder) : DefaultOutputFolder;
            if (!folder.StartsWith("Assets/", StringComparison.Ordinal) && folder != "Assets")
            {
                Debug.LogWarning("請指定 Assets 底下的匯出資料夾。", this);
                return;
            }
            if (outputFolder == null) Directory.CreateDirectory(folder);
            if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.Refresh();
            if (!AssetDatabase.IsValidFolder(folder))
            {
                Debug.LogWarning("找不到匯出資料夾。", this);
                return;
            }

            var clip = new AnimationClip { name = name, frameRate = samplesPerSecond };
            float length = end - start;
            int frameCount = Mathf.Max(2, Mathf.CeilToInt(length * samplesPerSecond) + 1);
            var outputTimes = new float[frameCount];
            for (int i = 0; i < frameCount; i++)
                outputTimes[i] = length * i / (frameCount - 1);

            foreach (Track track in tracks)
                WriteTrack(clip, track, start, outputTimes);

            clip.EnsureQuaternionContinuity();
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = loop;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            string path = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{name}.anim");
            AssetDatabase.CreateAsset(clip, path);
            AssetDatabase.SaveAssetIfDirty(clip);
            lastExport = clip;
            Debug.Log($"已匯出 {path}，{length:0.00} 秒。", this);
        }

        /// <summary>Resamples real frame timestamps and writes position and rotation curves for one IK Target.</summary>
        private void WriteTrack(AnimationClip clip, Track track, float start, float[] outputTimes)
        {
            var channels = new float[7, outputTimes.Length];
            int right = 1;
            Quaternion previous = Quaternion.identity;
            for (int i = 0; i < outputTimes.Length; i++)
            {
                float time = start + outputTimes[i];
                while (right < times.Count - 1 && times[right] < time) right++;
                float blend = Mathf.InverseLerp(times[right - 1], times[right], time);
                Pose before = track.Samples[right - 1];
                Pose after = track.Samples[right];
                Vector3 position = Vector3.Lerp(before.position, after.position, blend);
                Quaternion rotation = Quaternion.Slerp(before.rotation, after.rotation, blend);
                if (i > 0 && Quaternion.Dot(previous, rotation) < 0f)
                    rotation = new Quaternion(-rotation.x, -rotation.y, -rotation.z, -rotation.w);
                previous = rotation;
                for (int channel = 0; channel < 3; channel++) channels[channel, i] = position[channel];
                for (int channel = 0; channel < 4; channel++) channels[channel + 3, i] = rotation[channel];
            }

            var bindings = new EditorCurveBinding[7];
            var curves = new AnimationCurve[7];
            for (int channel = 0; channel < 7; channel++)
            {
                string property = channel < 3 ? "m_LocalPosition." + "xyz"[channel] : "m_LocalRotation." + "xyzw"[channel - 3];
                bindings[channel] = EditorCurveBinding.FloatCurve(track.Path, typeof(Transform), property);
                var keys = new Keyframe[outputTimes.Length];
                for (int i = 0; i < keys.Length; i++)
                {
                    float incoming = i == 0 ? 0f
                        : (channels[channel, i] - channels[channel, i - 1]) / (outputTimes[i] - outputTimes[i - 1]);
                    float outgoing = i == keys.Length - 1 ? 0f
                        : (channels[channel, i + 1] - channels[channel, i]) / (outputTimes[i + 1] - outputTimes[i]);
                    keys[i] = new Keyframe(outputTimes[i], channels[channel, i], incoming, outgoing);
                }
                curves[channel] = new AnimationCurve(keys);
            }
            AnimationUtility.SetEditorCurves(clip, bindings, curves);
        }

        [CustomEditor(typeof(SheepAnimationRecorder))]
        private sealed class RecorderInspector : UnityEditor.Editor
        {
            public override void OnInspectorGUI()
            {
                var recorder = (SheepAnimationRecorder)target;
                using (new EditorGUI.DisabledScope(recorder.recording))
                    DrawDefaultInspector();

                using (new EditorGUI.DisabledScope(!Application.isPlaying))
                {
                    if (recorder.recording)
                    {
                        double time = Time.realtimeSinceStartupAsDouble - recorder.startTime;
                        EditorGUILayout.LabelField(time < 0 ? $"準備 {-time:0.0} 秒" : $"錄製中 {time:0.0} 秒");
                        if (GUILayout.Button("停止並匯出")) recorder.StopAndExport();
                        Repaint();
                    }
                    else
                    {
                        if (GUILayout.Button("開始錄製")) recorder.StartCapture();
                        if (recorder.takeReady && GUILayout.Button("以目前範圍重新匯出上一段"))
                            recorder.ExportLastTake();
                    }
                }
                if (recorder.lastExport != null && GUILayout.Button("在 Project 顯示剛匯出的動畫"))
                    EditorGUIUtility.PingObject(recorder.lastExport);
            }
        }
#endif
    }
}

